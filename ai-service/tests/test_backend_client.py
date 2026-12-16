from datetime import datetime, timezone
from uuid import uuid4

import httpx
import pytest
from fastapi import FastAPI, File, Form, Header, Response, UploadFile

from app.events.backend_client import BackendIngestClient
from app.models import ViolationEventRecord


VALID_JPEG = b"\xff\xd8\xff\xe0\x00\x10JFIF\x00\x01\x01\x00\x00\x01\x00\x01\x00\x00\xff\xd9"


def _make_receiver_app() -> tuple[FastAPI, list[dict]]:
    received: list[dict] = []
    seen_event_ids: set[str] = set()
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
        payload = {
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
            "image_content_type": evidenceImage.content_type,
        }
        received.append(payload)

        if eventId in seen_event_ids:
            response.status_code = 200
            return {"status": "idempotent_replay", "eventId": eventId}

        seen_event_ids.add(eventId)
        response.status_code = 201
        return {"status": "created", "eventId": eventId}

    return app, received


@pytest.mark.asyncio
async def test_multipart_contract_danger_zone_vs_no_helmet():
    app, received = _make_receiver_app()
    transport = httpx.ASGITransport(app=app)
    client = BackendIngestClient(
        backend_base_url="http://test-backend",
        backoff_base_seconds=0.0,
        transport=transport,
    )

    camera_id = uuid4()
    zone_id = uuid4()
    now = datetime(2026, 12, 14, 11, 0, 0, tzinfo=timezone.utc)

    # 1. DangerZoneEntry must omit modelScore and modelScoreSubject
    dz_event = ViolationEventRecord(
        event_id=uuid4(),
        camera_id=camera_id,
        danger_zone_id=zone_id,
        track_id="track-1",
        violation_type="DangerZoneEntry",
        occurred_at_utc=now,
        model_score=None,
        model_score_subject=None,
        evidence_jpeg=VALID_JPEG,
    )
    res1 = await client.send_violation(dz_event, camera_api_key="cam-secret-key")
    assert res1.delivered is True
    assert res1.status_code == 201

    # 2. NoHelmet must send modelScore and modelScoreSubject, and omit dangerZoneId
    ppe_event = ViolationEventRecord(
        event_id=uuid4(),
        camera_id=camera_id,
        danger_zone_id=None,
        track_id="track-2",
        violation_type="NoHelmet",
        occurred_at_utc=now,
        model_score=0.9125,
        model_score_subject="person_head_NO-Hardhat",
        evidence_jpeg=VALID_JPEG,
    )
    res2 = await client.send_violation(ppe_event, camera_api_key="cam-secret-key")
    assert res2.delivered is True
    assert res2.status_code == 201

    assert len(received) == 2

    r_dz = received[0]
    assert r_dz["x_api_key"] == "cam-secret-key"
    assert r_dz["eventId"] == str(dz_event.event_id)
    assert r_dz["cameraId"] == str(camera_id)
    assert r_dz["dangerZoneId"] == str(zone_id)
    assert r_dz["violationType"] == "DangerZoneEntry"
    assert r_dz["occurredAtUtc"].endswith("Z")
    assert r_dz["modelScore"] is None
    assert r_dz["modelScoreSubject"] is None
    assert r_dz["image_bytes"][:3] == b"\xff\xd8\xff"
    assert r_dz["image_content_type"] == "image/jpeg"

    r_ppe = received[1]
    assert r_ppe["x_api_key"] == "cam-secret-key"
    assert r_ppe["eventId"] == str(ppe_event.event_id)
    assert r_ppe["dangerZoneId"] is None
    assert r_ppe["violationType"] == "NoHelmet"
    assert r_ppe["modelScore"] == "0.912500"
    assert r_ppe["modelScoreSubject"] == "person_head_NO-Hardhat"


@pytest.mark.asyncio
async def test_retry_on_network_error_and_5xx_uses_exact_same_event_id_and_accepts_200():
    seen_event_ids_per_attempt: list[str] = []
    call_count = 0

    def handler(request: httpx.Request) -> httpx.Response:
        nonlocal call_count
        call_count += 1
        body = request.content.decode("latin-1")
        # Extract eventId value from multipart body
        marker = 'name="eventId"\r\n\r\n'
        start = body.index(marker) + len(marker)
        end = body.index("\r\n", start)
        seen_event_ids_per_attempt.append(body[start:end])

        if call_count == 1:
            raise httpx.ConnectError("simulated network drop")
        if call_count == 2:
            return httpx.Response(503, json={"detail": "transient backend error"})
        # 3rd attempt succeeds with 200 OK (idempotent replay)
        return httpx.Response(200, json={"status": "idempotent_ok"})

    client = BackendIngestClient(
        backend_base_url="http://test-backend",
        max_retry_attempts=4,
        backoff_base_seconds=0.0,
        transport=httpx.MockTransport(handler),
    )

    event = ViolationEventRecord(
        event_id=uuid4(),
        camera_id=uuid4(),
        danger_zone_id=uuid4(),
        track_id="track-7",
        violation_type="DangerZoneEntry",
        occurred_at_utc=datetime(2026, 12, 14, 11, 5, 0, tzinfo=timezone.utc),
        model_score=None,
        model_score_subject=None,
        evidence_jpeg=VALID_JPEG,
    )

    result = await client.send_violation(event, camera_api_key="cam-key")
    assert result.delivered is True
    assert result.status_code == 200
    assert result.attempts == 3
    assert len(seen_event_ids_per_attempt) == 3
    assert all(eid == str(event.event_id) for eid in seen_event_ids_per_attempt)


@pytest.mark.asyncio
async def test_spool_and_replay_preserves_event_id(tmp_path):
    camera_id = uuid4()
    event = ViolationEventRecord(
        event_id=uuid4(),
        camera_id=camera_id,
        danger_zone_id=uuid4(),
        track_id="track-9",
        violation_type="DangerZoneEntry",
        occurred_at_utc=datetime(2026, 12, 14, 11, 10, 0, tzinfo=timezone.utc),
        evidence_jpeg=VALID_JPEG,
    )

    # First client always fails -> spools to disk
    def failing_handler(_request: httpx.Request) -> httpx.Response:
        raise httpx.ConnectError("backend down")

    failing_client = BackendIngestClient(
        backend_base_url="http://test-backend",
        max_retry_attempts=2,
        backoff_base_seconds=0.0,
        spool_dir=tmp_path,
        transport=httpx.MockTransport(failing_handler),
    )
    res = await failing_client.send_violation(event, camera_api_key="cam-key")
    assert res.delivered is False
    assert res.spooled is True
    assert (tmp_path / f"{event.event_id}.json").exists()
    assert (tmp_path / f"{event.event_id}.jpg").exists()

    # Replay client connects to healthy receiver -> delivers exact same eventId and cleans up spool
    app, received = _make_receiver_app()
    replay_client = BackendIngestClient(
        backend_base_url="http://test-backend",
        backoff_base_seconds=0.0,
        spool_dir=tmp_path,
        transport=httpx.ASGITransport(app=app),
    )
    replayed = await replay_client.replay_spooled({camera_id: "cam-key"})
    assert replayed.delivered_count == 1
    assert replayed.remaining_pending_count == 0
    assert len(received) == 1
    assert received[0]["eventId"] == str(event.event_id)
    assert not (tmp_path / f"{event.event_id}.json").exists()
