from __future__ import annotations

import asyncio
import json
from datetime import datetime, timezone
from pathlib import Path
from uuid import UUID, uuid4

import httpx
import numpy as np
import pytest
from fastapi import FastAPI, File, Form, Header, Response, UploadFile

from app.config import Settings
from app.events.backend_client import BackendIngestClient
from app.main import create_app
from app.models import BoundingBox, Detection
from app.pipeline.camera_worker import CameraWorker
from app.pipeline.video_source import SyntheticVideoSource


class SingleNoHelmetDetector:
    """Emits one bare-headed worker so exactly one NoHelmet event is generated."""

    def detect(self, frame: np.ndarray, frame_index: int = 0) -> list[Detection]:
        return [
            Detection(
                label="Person",
                canonical_label="person",
                confidence=0.95,
                bbox=BoundingBox(x1=120.0, y1=80.0, x2=240.0, y2=320.0),
            ),
            Detection(
                label="NO-Hardhat",
                canonical_label="no_helmet",
                confidence=0.88,
                bbox=BoundingBox(x1=145.0, y1=85.0, x2=215.0, y2=135.0),
            ),
            Detection(
                label="Safety Vest",
                canonical_label="vest",
                confidence=0.91,
                bbox=BoundingBox(x1=140.0, y1=145.0, x2=220.0, y2=235.0),
            ),
        ]


def _make_receiver_app(status_code_override: int | None = None) -> tuple[FastAPI, list[dict]]:
    received: list[dict] = []
    app = FastAPI()

    @app.post("/api/ingest/violations")
    async def ingest(
        response: Response,
        x_api_key: str | None = Header(default=None, alias="X-API-Key"),
        eventId: str = Form(...),
        cameraId: str = Form(...),
        dangerZoneId: str | None = Form(default=None),
        trackId: str = Form(...),
        violationType: str = Form(...),
        occurredAtUtc: str = Form(...),
        modelScore: str | None = Form(default=None),
        modelScoreSubject: str | None = Form(default=None),
        evidenceImage: UploadFile = File(...),
    ):
        img_bytes = await evidenceImage.read()
        received.append(
            {
                "x_api_key": x_api_key,
                "eventId": eventId,
                "cameraId": cameraId,
                "dangerZoneId": dangerZoneId,
                "trackId": trackId,
                "violationType": violationType,
                "occurredAtUtc": occurredAtUtc,
                "modelScore": modelScore,
                "modelScoreSubject": modelScoreSubject,
                "image_bytes": img_bytes,
            }
        )
        if status_code_override is not None:
            response.status_code = status_code_override
            return {"error": f"simulated rejection {status_code_override}"}
        response.status_code = 201
        return {"id": eventId}

    return app, received


@pytest.mark.asyncio
async def test_spool_recovery_across_service_restart_preserves_event_id_and_jpeg(tmp_path: Path):
    camera_id = uuid4()
    camera_api_key = "cam-secret-restart-key"
    stream_token = "stream-admin-token"
    spool_dir = tmp_path / "spool"

    # Phase 1: Backend is DOWN -> worker generates 1 event, delivery fails, event is spooled to disk.
    def backend_down(_request: httpx.Request) -> httpx.Response:
        raise httpx.ConnectError("simulated backend outage")

    down_client = BackendIngestClient(
        backend_base_url="http://127.0.0.1:5080",
        max_retry_attempts=2,
        backoff_base_seconds=0.0,
        spool_dir=spool_dir,
        transport=httpx.MockTransport(backend_down),
    )

    settings_before_restart = Settings(
        evidence_spool_dir=spool_dir,
        spool_replay_interval_seconds=60.0,
        require_auth=True,
        stream_api_token=stream_token,
        camera_api_keys_json=json.dumps({str(camera_id): camera_api_key}),
    )
    app1 = create_app(
        settings=settings_before_restart,
        detector=SingleNoHelmetDetector(),
        ingest_client=down_client,
        load_model_on_startup=False,
    )

    worker = CameraWorker(
        camera_id=camera_id,
        source_type="synthetic",
        source_uri="synthetic://cam1",
        camera_api_key=camera_api_key,
        zones=[],
        detector=SingleNoHelmetDetector(),
        ingest_client=down_client,
        video_source=SyntheticVideoSource(
            num_frames=3,
            fps=5.0,
            start_utc=datetime(2026, 12, 16, 10, 0, 0, tzinfo=timezone.utc),
        ),
    )
    app1.state.service.workers[camera_id] = worker
    await worker.start()
    await worker.wait_until_done()

    auth_headers = {"X-Stream-Token": stream_token}
    async with httpx.AsyncClient(
        transport=httpx.ASGITransport(app=app1),
        base_url="http://ai-service",
    ) as client1:
        health1 = (await client1.get("/health")).json()
        assert health1["events_generated"] == 1
        assert health1["events_delivered"] == 0
        assert health1["events_pending"] == 1
        assert health1["events_permanently_rejected"] == 0

        spool1 = (await client1.get("/spool/status", headers=auth_headers)).json()
        assert spool1["pendingCount"] == 1
        assert spool1["permanentRejectionCount"] == 0

    # Capture the exact spooled eventId and JPEG bytes written to disk before restart
    spooled_meta_files = list(spool_dir.glob("*.json"))
    assert len(spooled_meta_files) == 1
    spooled_meta = json.loads(spooled_meta_files[0].read_text(encoding="utf-8"))
    original_event_id = spooled_meta["event_id"]
    original_jpeg_bytes = spooled_meta_files[0].with_suffix(".jpg").read_bytes()
    assert original_jpeg_bytes[:3] == b"\xff\xd8\xff"

    # Phase 2: Simulate SERVICE RESTART with a brand-new create_app instance pointing to the same spool_dir.
    # Backend is now UP -> lifespan startup replay must automatically deliver the exact same eventId & JPEG.
    receiver_app, received = _make_receiver_app()
    recovered_client = BackendIngestClient(
        backend_base_url="http://127.0.0.1:5080",
        max_retry_attempts=2,
        backoff_base_seconds=0.0,
        spool_dir=spool_dir,
        transport=httpx.ASGITransport(app=receiver_app),
    )
    settings_after_restart = Settings(
        evidence_spool_dir=spool_dir,
        spool_replay_interval_seconds=60.0,
        require_auth=True,
        stream_api_token=stream_token,
        camera_api_keys_json=json.dumps({str(camera_id): camera_api_key}),
    )
    app2 = create_app(
        settings=settings_after_restart,
        detector=SingleNoHelmetDetector(),
        ingest_client=recovered_client,
        load_model_on_startup=False,
    )

    async with app2.router.lifespan_context(app2):
        async with httpx.AsyncClient(
            transport=httpx.ASGITransport(app=app2),
            base_url="http://ai-service",
        ) as client2:
            assert len(received) == 1
            assert received[0]["eventId"] == original_event_id
            assert received[0]["cameraId"] == str(camera_id)
            assert received[0]["x_api_key"] == camera_api_key
            assert received[0]["image_bytes"] == original_jpeg_bytes

            health2 = (await client2.get("/health")).json()
            assert health2["events_delivered"] == 1
            assert health2["events_pending"] == 0
            assert health2["events_permanently_rejected"] == 0

            spool2 = (await client2.get("/spool/status", headers=auth_headers)).json()
            assert spool2["pendingCount"] == 0
            assert spool2["permanentRejectionCount"] == 0
            assert spool2["permanentRejections"] == []
            assert list(spool_dir.glob("*.json")) == []


@pytest.mark.asyncio
async def test_permanent_4xx_rejection_during_replay_is_recorded_and_not_retried(tmp_path: Path):
    camera_id = uuid4()
    camera_api_key = "revoked-camera-key"
    stream_token = "stream-admin-token"
    spool_dir = tmp_path / "spool"

    # First spool an event while backend is unreachable
    def backend_down(_request: httpx.Request) -> httpx.Response:
        raise httpx.ConnectError("down")

    down_client = BackendIngestClient(
        backend_base_url="http://127.0.0.1:5080",
        max_retry_attempts=1,
        backoff_base_seconds=0.0,
        spool_dir=spool_dir,
        transport=httpx.MockTransport(backend_down),
    )
    worker = CameraWorker(
        camera_id=camera_id,
        source_type="synthetic",
        source_uri="synthetic://cam-reject",
        camera_api_key=camera_api_key,
        zones=[],
        detector=SingleNoHelmetDetector(),
        ingest_client=down_client,
        video_source=SyntheticVideoSource(num_frames=2, fps=5.0),
    )
    await worker.start()
    await worker.wait_until_done()
    assert down_client.pending_count(camera_id) == 1

    # Now backend returns permanent 403 Forbidden
    reject_app, received = _make_receiver_app(status_code_override=403)
    reject_client = BackendIngestClient(
        backend_base_url="http://127.0.0.1:5080",
        max_retry_attempts=3,
        backoff_base_seconds=0.0,
        spool_dir=spool_dir,
        transport=httpx.ASGITransport(app=reject_app),
    )
    settings = Settings(
        evidence_spool_dir=spool_dir,
        spool_replay_interval_seconds=60.0,
        require_auth=True,
        stream_api_token=stream_token,
        camera_api_keys_json=json.dumps({str(camera_id): camera_api_key}),
    )
    app = create_app(
        settings=settings,
        detector=SingleNoHelmetDetector(),
        ingest_client=reject_client,
        load_model_on_startup=False,
    )

    auth_headers = {"X-Stream-Token": stream_token}
    async with app.router.lifespan_context(app):
        async with httpx.AsyncClient(
            transport=httpx.ASGITransport(app=app),
            base_url="http://ai-service",
        ) as client:
            # Startup replay attempted once, got 403 -> moved to rejected/, removed from pending
            assert len(received) == 1

            health = (await client.get("/health")).json()
            assert health["events_pending"] == 0
            assert health["events_permanently_rejected"] == 1
            assert health["events_delivered"] == 0

            spool_status = (await client.get("/spool/status", headers=auth_headers)).json()
            assert spool_status["pendingCount"] == 0
            assert spool_status["permanentRejectionCount"] == 1
            assert len(spool_status["permanentRejections"]) == 1
            rec = spool_status["permanentRejections"][0]
            assert rec["cameraId"] == str(camera_id)
            assert rec["statusCode"] == 403
            assert rec["violationType"] == "NoHelmet"
            # Secrets must never leak in spool status
            assert camera_api_key not in json.dumps(spool_status)
            assert stream_token not in json.dumps(spool_status)

            # Manual replay must NOT resend the permanently rejected event
            replay_resp = (await client.post("/spool/replay", headers=auth_headers)).json()
            assert replay_resp["replayedDeliveredCount"] == 0
            assert replay_resp["replayedPermanentlyRejectedCount"] == 0
            assert replay_resp["pendingCount"] == 0
            assert len(received) == 1


@pytest.mark.asyncio
async def test_start_camera_uses_server_side_camera_api_key_or_fails_400():
    configured_cam_id = uuid4()
    unknown_cam_id = uuid4()
    stream_token = "stream-admin-token"

    settings = Settings(
        require_auth=True,
        stream_api_token=stream_token,
        camera_api_keys_json=json.dumps({str(configured_cam_id): "server-side-cam-key"}),
    )
    receiver_app, _received = _make_receiver_app()
    ingest_client = BackendIngestClient(
        backend_base_url="http://127.0.0.1:5080",
        backoff_base_seconds=0.0,
        transport=httpx.ASGITransport(app=receiver_app),
    )
    app = create_app(
        settings=settings,
        detector=SingleNoHelmetDetector(),
        ingest_client=ingest_client,
        load_model_on_startup=False,
    )
    auth_headers = {"Authorization": f"Bearer {stream_token}"}

    async with httpx.AsyncClient(
        transport=httpx.ASGITransport(app=app),
        base_url="http://ai-service",
    ) as client:
        # Unknown camera without camera_api_key -> 400
        resp_missing = await client.post(
            f"/cameras/{unknown_cam_id}/start",
            headers=auth_headers,
            json={"source_type": "synthetic", "source_uri": "synthetic://1"},
        )
        assert resp_missing.status_code == 400

        # Configured camera without camera_api_key in body -> succeeds using CAMERA_API_KEYS_JSON
        resp_ok = await client.post(
            f"/cameras/{configured_cam_id}/start",
            headers=auth_headers,
            json={"source_type": "synthetic", "source_uri": "synthetic://configured"},
        )
        assert resp_ok.status_code == 200
        await asyncio.sleep(0.05)
        stop_resp = await client.post(
            f"/cameras/{configured_cam_id}/stop",
            headers=auth_headers,
        )
        assert stop_resp.status_code == 200
