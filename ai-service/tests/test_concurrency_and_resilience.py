from __future__ import annotations

import asyncio
import threading
import time
from concurrent.futures import ThreadPoolExecutor
from datetime import datetime, timezone
from pathlib import Path
from uuid import uuid4

import cv2
import httpx
import numpy as np
import pytest

from app.config import Settings
from app.events.backend_client import BackendIngestClient
from app.main import create_app
from app.models import BoundingBox, Detection
from app.pipeline.camera_worker import CameraWorker
from app.pipeline.video_source import OpenCvVideoSource, SyntheticVideoSource
from app.vision.detector import YoloPpeDetector


class SlowBlockingDetector:
    """Simulates a slow CPU/GPU inference call (blocking time.sleep inside detect)."""

    def __init__(self, sleep_seconds: float = 0.35) -> None:
        self.sleep_seconds = sleep_seconds
        self.started_event = threading.Event()

    def detect(self, frame: np.ndarray, frame_index: int = 0) -> list[Detection]:
        self.started_event.set()
        time.sleep(self.sleep_seconds)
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
                confidence=0.87,
                bbox=BoundingBox(x1=145.0, y1=85.0, x2=215.0, y2=135.0),
            ),
        ]


class FastViolationDetector:
    def detect(self, frame: np.ndarray, frame_index: int = 0) -> list[Detection]:
        return [
            Detection(
                label="Person",
                canonical_label="person",
                confidence=0.94,
                bbox=BoundingBox(x1=100.0, y1=80.0, x2=220.0, y2=320.0),
            ),
            Detection(
                label="NO-Hardhat",
                canonical_label="no_helmet",
                confidence=0.90,
                bbox=BoundingBox(x1=125.0, y1=85.0, x2=195.0, y2=135.0),
            ),
        ]


@pytest.mark.asyncio
async def test_slow_detector_does_not_block_health_or_cameras_endpoints_and_stops_promptly(tmp_path: Path):
    camera_id = uuid4()
    stream_token = "resilience-token"
    slow_detector = SlowBlockingDetector(sleep_seconds=0.35)

    def ok_handler(_request: httpx.Request) -> httpx.Response:
        return httpx.Response(201, json={"status": "created"})

    ingest_client = BackendIngestClient(
        backend_base_url="http://127.0.0.1:5080",
        backoff_base_seconds=0.0,
        spool_dir=tmp_path / "spool",
        transport=httpx.MockTransport(ok_handler),
    )
    settings = Settings(
        evidence_spool_dir=tmp_path / "spool",
        require_auth=True,
        stream_api_token=stream_token,
    )
    app = create_app(
        settings=settings,
        detector=slow_detector,
        ingest_client=ingest_client,
        load_model_on_startup=False,
    )

    worker = CameraWorker(
        camera_id=camera_id,
        source_type="synthetic",
        source_uri="synthetic://slow",
        camera_api_key="cam-key",
        zones=[],
        detector=slow_detector,
        ingest_client=ingest_client,
        video_source=SyntheticVideoSource(num_frames=20, fps=10.0),
    )
    app.state.service.workers[camera_id] = worker
    await worker.start()

    # Wait until the blocking detector is actively sleeping inside a worker thread
    for _ in range(50):
        if slow_detector.started_event.is_set():
            break
        await asyncio.sleep(0.01)
    assert slow_detector.started_event.is_set()

    auth_headers = {"X-Stream-Token": stream_token}
    async with httpx.AsyncClient(
        transport=httpx.ASGITransport(app=app),
        base_url="http://ai-service",
    ) as client:
        # /health must respond in < 0.15s even while 0.35s blocking inference is in progress
        t0 = time.perf_counter()
        health_resp = await client.get("/health")
        elapsed_health = time.perf_counter() - t0
        assert health_resp.status_code == 200
        assert elapsed_health < 0.15, f"/health blocked for {elapsed_health:.3f}s"

        t1 = time.perf_counter()
        cams_resp = await client.get("/cameras", headers=auth_headers)
        elapsed_cams = time.perf_counter() - t1
        assert cams_resp.status_code == 200
        assert elapsed_cams < 0.15, f"/cameras blocked for {elapsed_cams:.3f}s"

        # Clean POST /cameras/{id}/stop must succeed promptly
        t_stop = time.perf_counter()
        stop_resp = await client.post(f"/cameras/{camera_id}/stop", headers=auth_headers)
        elapsed_stop = time.perf_counter() - t_stop
        assert stop_resp.status_code == 200
        assert stop_resp.json()["running"] is False
        assert elapsed_stop < 1.0, f"stop took too long: {elapsed_stop:.3f}s"


@pytest.mark.asyncio
async def test_slow_backend_outage_does_not_freeze_mjpeg_or_stop(tmp_path: Path):
    camera_id = uuid4()
    stream_token = "mjpeg-token"
    spool_dir = tmp_path / "spool"

    async def slow_failing_handler(_request: httpx.Request) -> httpx.Response:
        # Simulate a slow backend outage (each attempt takes 1.5s then fails)
        await asyncio.sleep(1.5)
        raise httpx.ConnectError("slow backend timeout")

    ingest_client = BackendIngestClient(
        backend_base_url="http://127.0.0.1:5080",
        max_retry_attempts=4,
        backoff_base_seconds=1.0,
        spool_dir=spool_dir,
        transport=httpx.MockTransport(slow_failing_handler),
    )

    worker = CameraWorker(
        camera_id=camera_id,
        source_type="synthetic",
        source_uri="synthetic://outage",
        camera_api_key="cam-key",
        zones=[],
        detector=FastViolationDetector(),
        ingest_client=ingest_client,
        video_source=SyntheticVideoSource(num_frames=30, fps=10.0),
        frame_delay_seconds=0.01,
    )
    await worker.start()

    # Wait briefly: frames must keep progressing quickly even though HTTP delivery is stalled for seconds
    await asyncio.sleep(0.25)
    assert worker.frames_processed >= 3
    assert worker.latest_jpeg is not None
    assert worker.latest_jpeg[:3] == b"\xff\xd8\xff"
    assert worker.events_generated >= 1
    assert worker.events_delivered == 0

    # Stop must return promptly (cancelling in-flight slow HTTP retry and spooling the event!)
    t0 = time.perf_counter()
    await worker.stop()
    stop_elapsed = time.perf_counter() - t0
    assert stop_elapsed < 0.5, f"worker.stop() blocked by slow HTTP retry ({stop_elapsed:.3f}s)"
    assert ingest_client.pending_count(camera_id) >= 1


def test_shared_yolo_detector_lock_serializes_concurrent_calls(tmp_path: Path):
    """
    Verify YoloPpeDetector._lock prevents concurrent overlap inside model.predict(...)
    when multiple camera worker threads share a single detector instance.
    """
    active_calls = 0
    max_concurrent = 0
    counter_lock = threading.Lock()

    class FakeModel:
        names = {5: "Person"}

        def predict(self, source, conf, verbose=False):
            nonlocal active_calls, max_concurrent
            with counter_lock:
                active_calls += 1
                max_concurrent = max(max_concurrent, active_calls)
            time.sleep(0.05)
            with counter_lock:
                active_calls -= 1
            return []

    detector = YoloPpeDetector(weights_path=tmp_path / "dummy.pt", confidence_threshold=0.25)
    detector._model = FakeModel()  # type: ignore[assignment]
    detector._class_names = {5: "Person"}

    dummy_frame = np.zeros((120, 160, 3), dtype=np.uint8)
    with ThreadPoolExecutor(max_workers=4) as pool:
        futures = [pool.submit(detector.detect, dummy_frame, i) for i in range(8)]
        results = [f.result() for f in futures]

    assert len(results) == 8
    assert max_concurrent == 1, f"Expected serialized predict calls, observed concurrency={max_concurrent}"


def test_opencv_video_source_recorded_vs_live_clock_behavior(tmp_path: Path):
    """
    Verify OpenCvVideoSource clock rules:
    - `video_file`: deterministic timeline = frame_index / fps, occurred_at_utc = start_utc + timeline
    - `rtsp` / `webcam` (live): monotonic elapsed timeline and real UTC timestamps
    """
    video_path = tmp_path / "sample.avi"
    writer = cv2.VideoWriter(
        str(video_path),
        cv2.VideoWriter_fourcc(*"MJPG"),
        10.0,
        (160, 120),
    )
    assert writer.isOpened()
    for i in range(4):
        frame = np.full((120, 160, 3), i * 40, dtype=np.uint8)
        writer.write(frame)
    writer.release()

    # 1. Recorded video_file -> deterministic start_utc + frame_index / fps
    fixed_start = datetime(2026, 1, 1, 0, 0, 0, tzinfo=timezone.utc)
    file_source = OpenCvVideoSource(
        source_type="video_file",
        source_uri=str(video_path),
        fps_override=10.0,
        start_utc=fixed_start,
    )
    f0 = file_source.next_frame()
    time.sleep(0.05)
    f1 = file_source.next_frame()
    file_source.close()

    assert f0 is not None and f1 is not None
    assert f0.timeline_seconds == pytest.approx(0.0)
    assert f1.timeline_seconds == pytest.approx(0.1)
    assert f0.occurred_at_utc == fixed_start
    assert (f1.occurred_at_utc - f0.occurred_at_utc).total_seconds() == pytest.approx(0.1)

    # 2. Live rtsp -> real monotonic elapsed time & real UTC now (not fixed_start!)
    before_utc = datetime.now(timezone.utc)
    live_source = OpenCvVideoSource(
        source_type="rtsp",
        source_uri=str(video_path),
        fps_override=10.0,
        start_utc=fixed_start,
    )
    lf0 = live_source.next_frame()
    time.sleep(0.06)
    lf1 = live_source.next_frame()
    live_source.close()

    assert lf0 is not None and lf1 is not None
    assert lf0.occurred_at_utc >= before_utc
    assert lf1.occurred_at_utc >= lf0.occurred_at_utc
    assert (lf1.timeline_seconds - lf0.timeline_seconds) >= 0.04


@pytest.mark.asyncio
async def test_auth_required_enforces_401_and_fails_closed_503_when_token_unset():
    camera_id = uuid4()

    # 1. require_auth=True with stream_api_token configured -> missing/wrong token returns 401
    app_with_token = create_app(
        settings=Settings(require_auth=True, stream_api_token="top-secret-token"),
        detector=FastViolationDetector(),
        load_model_on_startup=False,
    )
    async with httpx.AsyncClient(
        transport=httpx.ASGITransport(app=app_with_token),
        base_url="http://ai-service",
    ) as client:
        assert (await client.get("/health")).status_code == 200
        assert (await client.get("/cameras")).status_code == 401
        assert (await client.get("/cameras", headers={"X-Stream-Token": "wrong"})).status_code == 401
        assert (await client.get("/spool/status")).status_code == 401
        assert (await client.post("/spool/replay")).status_code == 401
        assert (await client.get(f"/streams/{camera_id}/mjpeg")).status_code == 401

        # Valid X-Stream-Token or Bearer token succeeds
        assert (
            await client.get("/cameras", headers={"X-Stream-Token": "top-secret-token"})
        ).status_code == 200
        assert (
            await client.get(
                "/spool/status",
                headers={"Authorization": "Bearer top-secret-token"},
            )
        ).status_code == 200

    # 2. require_auth=True with stream_api_token UNSET -> fails closed with 503 Service Unavailable
    app_no_token = create_app(
        settings=Settings(require_auth=True, stream_api_token=None),
        detector=FastViolationDetector(),
        load_model_on_startup=False,
    )
    async with httpx.AsyncClient(
        transport=httpx.ASGITransport(app=app_no_token),
        base_url="http://ai-service",
    ) as client:
        assert (await client.get("/cameras")).status_code == 503
        assert (await client.get("/spool/status")).status_code == 503
        assert (await client.get(f"/streams/{camera_id}/mjpeg")).status_code == 503
