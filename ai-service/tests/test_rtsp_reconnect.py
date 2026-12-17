from __future__ import annotations

import asyncio
import time
from datetime import datetime, timezone
from pathlib import Path
from unittest.mock import patch
from uuid import uuid4

import cv2
import httpx
import numpy as np
import pytest

from app.events.backend_client import BackendIngestClient
from app.models import Detection
from app.pipeline.camera_worker import CameraWorker
from app.pipeline.video_source import (
    BaseVideoSource,
    LiveStreamReadError,
    OpenCvVideoSource,
    VideoFrame,
)


class _EmptyDetector:
    def detect(self, frame: np.ndarray, frame_index: int = 0) -> list[Detection]:
        return []


def _make_frame(frame_index: int, color_bgr: tuple[int, int, int]) -> VideoFrame:
    img = np.zeros((120, 160, 3), dtype=np.uint8)
    img[:] = color_bgr
    cv2.putText(
        img,
        f"F{frame_index}",
        (10, 60),
        cv2.FONT_HERSHEY_SIMPLEX,
        1.0,
        (255, 255, 255),
        2,
    )
    return VideoFrame(
        frame_index=frame_index,
        timeline_seconds=float(frame_index),
        occurred_at_utc=datetime.now(timezone.utc),
        image=img,
    )


class _TransientRtspSource(BaseVideoSource):
    """
    Deterministic live RTSP source:
    - Read #1: returns frame 0 (blue)
    - Read #2: raises LiveStreamReadError (transient drop)
    - Read #3+: returns frame 1+ (green) until stopped
    """

    def __init__(self) -> None:
        super().__init__()
        self.calls = 0
        self.close_calls = 0
        self.frame1_delivered = asyncio.Event()
        self.error_raised = asyncio.Event()
        self.frame2_delivered = asyncio.Event()
        self._loop: asyncio.AbstractEventLoop | None = None

    def bind_loop(self, loop: asyncio.AbstractEventLoop) -> None:
        self._loop = loop

    def _signal(self, ev: asyncio.Event) -> None:
        if self._loop is not None:
            self._loop.call_soon_threadsafe(ev.set)

    def next_frame(self) -> VideoFrame | None:
        self.calls += 1
        if self.calls == 1:
            self._signal(self.frame1_delivered)
            return _make_frame(0, (180, 40, 20))
        if self.calls == 2:
            self._signal(self.error_raised)
            raise LiveStreamReadError("Simulated RTSP packet loss / stream drop")
        self._signal(self.frame2_delivered)
        return _make_frame(self.calls - 2, (30, 190, 40))

    def close(self) -> None:
        self.close_calls += 1


class _AlwaysFailingRtspSource(BaseVideoSource):
    def __init__(self) -> None:
        super().__init__()
        self.attempts = 0
        self.first_error = asyncio.Event()
        self._loop: asyncio.AbstractEventLoop | None = None

    def bind_loop(self, loop: asyncio.AbstractEventLoop) -> None:
        self._loop = loop

    def next_frame(self) -> VideoFrame | None:
        self.attempts += 1
        if self._loop is not None:
            self._loop.call_soon_threadsafe(self.first_error.set)
        raise LiveStreamReadError("RTSP server unreachable")


class _TwoFrameVideoFileSource(BaseVideoSource):
    def __init__(self) -> None:
        super().__init__()
        self._idx = 0

    def next_frame(self) -> VideoFrame | None:
        if self._idx >= 2:
            return None
        vf = _make_frame(self._idx, (50, 50, 150))
        self._idx += 1
        return vf


@pytest.mark.asyncio
async def test_rtsp_transient_read_error_reconnects_updates_status_and_mjpeg() -> None:
    """
    Scenario:
    1) First RTSP frame succeeds -> connection_state == 'connected', MJPEG populated.
    2) Transient read error -> connection_state == 'reconnecting', last_error set, reconnect_attempts == 1.
    3) Stream recovers -> second frame processed -> connection_state == 'connected',
       last_error cleared, MJPEG JPEG updated.
    """
    loop = asyncio.get_running_loop()
    source = _TransientRtspSource()
    source.bind_loop(loop)

    transport = httpx.MockTransport(lambda req: httpx.Response(201, json={"ok": True}))
    client = BackendIngestClient(backend_base_url="http://127.0.0.1:5080", transport=transport)

    worker = CameraWorker(
        camera_id=uuid4(),
        source_type="rtsp",
        source_uri="rtsp://user:secret@10.0.0.5:554/stream1",
        camera_api_key="szk_test",
        zones=[],
        detector=_EmptyDetector(),
        ingest_client=client,
        video_source=source,
        frame_delay_seconds=0.05,
        reconnect_delay_seconds=0.25,
    )

    await worker.start()
    try:
        # 1) Wait for first successful frame
        await asyncio.wait_for(source.frame1_delivered.wait(), timeout=2.0)
        deadline = time.monotonic() + 2.0
        while worker.frames_processed < 1 and time.monotonic() < deadline:
            await asyncio.sleep(0.01)

        st1 = worker.status()
        assert st1.running is True
        assert st1.connection_state == "connected"
        assert st1.last_error is None
        assert st1.reconnect_attempts == 0
        assert st1.frames_processed >= 1
        assert "secret" not in st1.source_uri
        jpeg_before = worker.latest_jpeg
        assert jpeg_before is not None and jpeg_before[:3] == b"\xff\xd8\xff"

        # 2) Wait for transient read error -> status must reflect reconnecting
        await asyncio.wait_for(source.error_raised.wait(), timeout=2.0)
        deadline = time.monotonic() + 2.0
        while worker.status().connection_state != "reconnecting" and time.monotonic() < deadline:
            await asyncio.sleep(0.01)

        st_reconnecting = worker.status()
        assert st_reconnecting.running is True
        assert st_reconnecting.connection_state == "reconnecting"
        assert st_reconnecting.reconnect_attempts >= 1
        assert st_reconnecting.last_error is not None
        assert "Simulated RTSP" in st_reconnecting.last_error
        assert source.close_calls >= 1

        # 3) Wait for recovery frame -> status returns to connected & MJPEG updates
        await asyncio.wait_for(source.frame2_delivered.wait(), timeout=2.0)
        deadline = time.monotonic() + 2.0
        while (
            worker.frames_processed < 2 or worker.status().connection_state != "connected"
        ) and time.monotonic() < deadline:
            await asyncio.sleep(0.01)

        st_recovered = worker.status()
        assert st_recovered.running is True
        assert st_recovered.connection_state == "connected"
        assert st_recovered.last_error is None
        assert st_recovered.reconnect_attempts >= 1
        assert st_recovered.frames_processed >= 2
        jpeg_after = worker.latest_jpeg
        assert jpeg_after is not None and jpeg_after[:3] == b"\xff\xd8\xff"
        assert jpeg_after != jpeg_before
    finally:
        await worker.stop()

    st_stopped = worker.status()
    assert st_stopped.running is False
    assert st_stopped.connection_state == "stopped"


@pytest.mark.asyncio
async def test_stop_terminates_rtsp_reconnect_loop_promptly() -> None:
    loop = asyncio.get_running_loop()
    source = _AlwaysFailingRtspSource()
    source.bind_loop(loop)

    transport = httpx.MockTransport(lambda req: httpx.Response(201, json={"ok": True}))
    client = BackendIngestClient(backend_base_url="http://127.0.0.1:5080", transport=transport)

    worker = CameraWorker(
        camera_id=uuid4(),
        source_type="rtsp",
        source_uri="rtsp://10.0.0.5:554/stream2",
        camera_api_key="szk_test",
        zones=[],
        detector=_EmptyDetector(),
        ingest_client=client,
        video_source=source,
        reconnect_delay_seconds=10.0,  # Long backoff to verify stop interrupts immediately
    )

    await worker.start()
    await asyncio.wait_for(source.first_error.wait(), timeout=2.0)
    deadline = time.monotonic() + 2.0
    while worker.status().connection_state != "reconnecting" and time.monotonic() < deadline:
        await asyncio.sleep(0.01)

    assert worker.status().connection_state == "reconnecting"

    t0 = time.monotonic()
    await worker.stop()
    elapsed = time.monotonic() - t0

    assert elapsed < 1.0, f"stop() took too long during reconnect backoff: {elapsed:.2f}s"
    st = worker.status()
    assert st.running is False
    assert st.connection_state == "stopped"


@pytest.mark.asyncio
async def test_video_file_normal_eof_stops_cleanly_without_reconnect() -> None:
    source = _TwoFrameVideoFileSource()
    transport = httpx.MockTransport(lambda req: httpx.Response(201, json={"ok": True}))
    client = BackendIngestClient(backend_base_url="http://127.0.0.1:5080", transport=transport)

    worker = CameraWorker(
        camera_id=uuid4(),
        source_type="video_file",
        source_uri="samples/test.mp4",
        camera_api_key="szk_test",
        zones=[],
        detector=_EmptyDetector(),
        ingest_client=client,
        video_source=source,
    )

    await worker.start()
    await worker.wait_until_done()

    st = worker.status()
    assert st.running is False
    assert st.connection_state == "stopped"
    assert st.reconnect_attempts == 0
    assert st.frames_processed == 2
    assert st.last_error is None


def test_opencv_video_source_distinguishes_rtsp_read_failure_from_video_file_eof(tmp_path: Path) -> None:
    # 1) Real 2-frame mp4 video_file -> returns None cleanly at EOF
    video_path = tmp_path / "short.mp4"
    writer = cv2.VideoWriter(str(video_path), cv2.VideoWriter_fourcc(*"mp4v"), 5.0, (160, 120))
    for i in range(2):
        writer.write(np.full((120, 160, 3), i * 80, dtype=np.uint8))
    writer.release()

    file_src = OpenCvVideoSource(source_type="video_file", source_uri=str(video_path))
    assert file_src.next_frame() is not None
    assert file_src.next_frame() is not None
    assert file_src.next_frame() is None  # Normal EOF
    file_src.close()

    # 2) Live rtsp source -> failed read() raises LiveStreamReadError instead of returning None
    class _FakeRtspCap:
        def __init__(self) -> None:
            self.reads = 0

        def isOpened(self) -> bool:
            return True

        def get(self, prop: int) -> float:
            return 25.0

        def read(self):
            self.reads += 1
            if self.reads == 1:
                return True, np.zeros((120, 160, 3), dtype=np.uint8)
            return False, None

        def release(self) -> None:
            pass

    with patch("cv2.VideoCapture", return_value=_FakeRtspCap()):
        rtsp_src = OpenCvVideoSource(source_type="rtsp", source_uri="rtsp://user:pass@10.0.0.1/live")
        assert rtsp_src.next_frame() is not None
        with pytest.raises(LiveStreamReadError) as exc_info:
            rtsp_src.next_frame()
        assert "pass" not in str(exc_info.value)
        rtsp_src.close()
