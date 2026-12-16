from __future__ import annotations

from datetime import datetime, timezone
from uuid import uuid4

import cv2
import httpx
import numpy as np
import pytest
from fastapi import FastAPI, File, Form, Header, Response, UploadFile

from app.config import Settings
from app.events.backend_client import BackendIngestClient
from app.main import create_app
from app.models import BoundingBox, DangerZoneConfig, Detection, NormalizedPoint
from app.pipeline.camera_worker import CameraWorker
from app.pipeline.video_source import SyntheticVideoSource, mask_source_uri


class DeterministicScenarioDetector:
    """
    Deterministic multi-frame detector simulating 2 workers on a 640x480 frame:
    - Worker 1 (track-1): moves into Forklift Danger Zone at frame 2..14, wearing NO-Hardhat + Safety Vest.
    - Worker 2 (track-2): moves into Forklift Danger Zone at frame 6..14, wearing Hardhat + Safety Vest.
    """

    def detect(self, frame: np.ndarray, frame_index: int = 0) -> list[Detection]:
        detections: list[Detection] = []

        # Worker 1 walks smoothly down into the zone (y2 > 288 = 0.60 * 480) from frame 2..14
        step = min(frame_index, 4)
        p1_y1 = 80.0 + step * 25.0
        p1_y2 = 240.0 + step * 25.0
        p1_box = BoundingBox(x1=120.0, y1=p1_y1, x2=220.0, y2=p1_y2)
        detections.extend(
            [
                Detection(label="Person", canonical_label="person", confidence=0.96, bbox=p1_box),
                Detection(
                    label="NO-Hardhat",
                    canonical_label="no_helmet",
                    confidence=0.89,
                    bbox=BoundingBox(x1=140.0, y1=p1_y1 + 5.0, x2=200.0, y2=p1_y1 + 45.0),
                ),
                Detection(
                    label="Safety Vest",
                    canonical_label="vest",
                    confidence=0.91,
                    bbox=BoundingBox(x1=135.0, y1=p1_y1 + 55.0, x2=205.0, y2=p1_y1 + 125.0),
                ),
            ]
        )

        # Worker 2 enters at frame 6..14, compliant PPE, enters danger zone
        if frame_index >= 6:
            p2_box = BoundingBox(x1=360.0, y1=180.0, x2=460.0, y2=390.0)
            detections.extend(
                [
                    Detection(label="Person", canonical_label="person", confidence=0.95, bbox=p2_box),
                    Detection(
                        label="Hardhat",
                        canonical_label="helmet",
                        confidence=0.93,
                        bbox=BoundingBox(x1=380.0, y1=185.0, x2=440.0, y2=225.0),
                    ),
                    Detection(
                        label="Safety Vest",
                        canonical_label="vest",
                        confidence=0.90,
                        bbox=BoundingBox(x1=375.0, y1=235.0, x2=445.0, y2=310.0),
                    ),
                ]
            )

        return detections


def _create_phase2_mock_backend() -> tuple[FastAPI, list[dict]]:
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
        assert img_bytes[:3] == b"\xff\xd8\xff", "Evidence must be valid JPEG magic bytes"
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
                "evidence_jpeg": img_bytes,
            }
        )
        response.status_code = 201
        return {"id": eventId}

    return app, received


@pytest.mark.asyncio
async def test_end_to_end_synthetic_pipeline_and_mjpeg_stream():
    backend_app, received = _create_phase2_mock_backend()
    ingest_client = BackendIngestClient(
        backend_base_url="http://phase2-backend",
        backoff_base_seconds=0.0,
        transport=httpx.ASGITransport(app=backend_app),
    )

    camera_id = uuid4()
    zone_id = uuid4()
    zone = DangerZoneConfig(
        id=zone_id,
        name="Forklift Zone",
        polygon=[
            NormalizedPoint(x=0.10, y=0.60),
            NormalizedPoint(x=0.90, y=0.60),
            NormalizedPoint(x=0.90, y=0.95),
            NormalizedPoint(x=0.10, y=0.95),
        ],
        is_active=True,
    )

    detector = DeterministicScenarioDetector()
    source = SyntheticVideoSource(
        num_frames=15,
        fps=5.0,
        width=640,
        height=480,
        start_utc=datetime(2026, 12, 14, 12, 0, 0, tzinfo=timezone.utc),
    )

    worker = CameraWorker(
        camera_id=camera_id,
        source_type="synthetic",
        source_uri="rtsp://admin:supersecret@10.0.0.25:554/stream1",
        camera_api_key="cam-ingest-api-key",
        zones=[zone],
        detector=detector,
        ingest_client=ingest_client,
        grace_period_seconds=3.0,
        jpeg_quality=85,
        video_source=source,
    )

    # Verify RTSP credential masking
    assert "supersecret" not in worker.masked_source_uri
    assert worker.masked_source_uri == "rtsp://***:***@10.0.0.25:554/stream1"
    assert mask_source_uri("C:/videos/demo.mp4") == "C:/videos/demo.mp4"

    await worker.start()
    await worker.wait_until_done()

    assert worker.status().frames_processed == 15
    assert worker.latest_jpeg is not None
    assert worker.latest_jpeg[:3] == b"\xff\xd8\xff"

    # Decode JPEG with OpenCV to confirm valid annotated image
    decoded = cv2.imdecode(np.frombuffer(worker.latest_jpeg, dtype=np.uint8), cv2.IMREAD_COLOR)
    assert decoded is not None
    assert decoded.shape == (480, 640, 3)

    # Expected deduplicated events across 15 frames (3.0s):
    # 1. track-1 NoHelmet (at frame 0)
    # 2. track-1 DangerZoneEntry (at frame 2)
    # 3. track-2 DangerZoneEntry (at frame 6)
    assert len(received) == 3

    by_type_track = {(e["violationType"], e["trackId"]): e for e in received}
    assert ("NoHelmet", "track-1") in by_type_track
    assert ("DangerZoneEntry", "track-1") in by_type_track
    assert ("DangerZoneEntry", "track-2") in by_type_track

    no_helmet_evt = by_type_track[("NoHelmet", "track-1")]
    assert no_helmet_evt["x_api_key"] == "cam-ingest-api-key"
    assert no_helmet_evt["dangerZoneId"] is None
    assert no_helmet_evt["modelScore"] == "0.890000"
    assert no_helmet_evt["modelScoreSubject"] == "person_head_NO-Hardhat"

    dz1_evt = by_type_track[("DangerZoneEntry", "track-1")]
    assert dz1_evt["dangerZoneId"] == str(zone_id)
    assert dz1_evt["modelScore"] is None
    assert dz1_evt["modelScoreSubject"] is None

    # Verify FastAPI endpoints: /health, /model/info, /cameras, and /streams/{camera_id}/mjpeg
    ai_app = create_app(
        settings=Settings(require_auth=True, stream_api_token="test-stream-token"),
        detector=detector,
        ingest_client=ingest_client,
        load_model_on_startup=False,
    )
    ai_app.state.service.workers[camera_id] = worker
    auth_headers = {"X-Stream-Token": "test-stream-token"}

    async with httpx.AsyncClient(
        transport=httpx.ASGITransport(app=ai_app),
        base_url="http://ai-service",
    ) as client:
        health_resp = await client.get("/health")
        assert health_resp.status_code == 200
        health_json = health_resp.json()
        assert health_json["status"] == "Healthy"
        assert health_json["events_generated"] == 3
        assert health_json["events_delivered"] == 3
        assert health_json["events_pending"] == 0
        assert health_json["events_permanently_rejected"] == 0

        model_resp = await client.get("/model/info")
        assert model_resp.status_code == 200
        model_json = model_resp.json()
        assert model_json["repoId"] == "Hansung-Cho/yolov8-ppe-detection"
        assert model_json["license"] == "MIT"
        assert model_json["checksumVerified"] is True
        assert model_json["classNames"]["2"] == "NO-Hardhat"
        assert model_json["classNames"]["5"] == "Person"

        cams_resp = await client.get("/cameras", headers=auth_headers)
        assert cams_resp.status_code == 200
        cams = cams_resp.json()
        assert len(cams) == 1
        assert "supersecret" not in cams[0]["source_uri"]
        assert cams[0]["events_generated"] == 3
        assert cams[0]["events_delivered"] == 3
        assert cams[0]["events_pending"] == 0
        assert cams[0]["events_permanently_rejected"] == 0

        mjpeg_resp = await client.get(
            f"/streams/{camera_id}/mjpeg?max_frames=1",
            headers=auth_headers,
        )
        assert mjpeg_resp.status_code == 200
        assert "multipart/x-mixed-replace; boundary=frame" in mjpeg_resp.headers["content-type"]
        body = mjpeg_resp.content
        assert b"--frame\r\n" in body
        assert b"Content-Type: image/jpeg\r\n" in body
        assert b"\xff\xd8\xff" in body
