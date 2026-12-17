from __future__ import annotations

import time
from dataclasses import dataclass
from datetime import datetime, timedelta, timezone
from typing import Callable, Iterator
from urllib.parse import urlsplit, urlunsplit

import cv2
import numpy as np


def mask_source_uri(uri: str) -> str:
    """Mask embedded credentials in RTSP/HTTP/RTMP URIs for safe logging and API responses."""
    try:
        parts = urlsplit(uri)
    except ValueError:
        return uri

    if not parts.scheme or "@" not in parts.netloc:
        return uri

    _userinfo, hostport = parts.netloc.rsplit("@", 1)
    masked_netloc = f"***:***@{hostport}"
    return urlunsplit((parts.scheme, masked_netloc, parts.path, parts.query, parts.fragment))


@dataclass(frozen=True)
class VideoFrame:
    """Single video frame paired with its timeline timestamp and UTC event timestamp."""

    frame_index: int
    timeline_seconds: float
    occurred_at_utc: datetime
    image: np.ndarray


class LiveStreamReadError(RuntimeError):
    """Raised when a live RTSP or webcam source fails to open or transiently fails to read a frame."""


class BaseVideoSource:
    """Frame source interface supporting both blocking step reads (`next_frame`) and iteration (`frames`)."""

    def __init__(self) -> None:
        self._iter: Iterator[VideoFrame] | None = None

    def next_frame(self) -> VideoFrame | None:
        """Read the next frame synchronously (suitable for `asyncio.to_thread`), or None on EOF."""
        if self._iter is None:
            self._iter = iter(self.frames())
        return next(self._iter, None)

    def frames(self) -> Iterator[VideoFrame]:
        raise NotImplementedError

    def close(self) -> None:
        self._iter = None


class OpenCvVideoSource(BaseVideoSource):
    """
    OpenCV-backed source supporting local video files, webcams, and RTSP streams.

    Clock rules:
    - `video_file`: deterministic video timeline (`frame_index / fps`) and
      `occurred_at_utc = start_utc + timedelta(seconds=timeline_seconds)`.
    - `webcam` / `rtsp` (live): real elapsed monotonic time (`time.monotonic() - start_monotonic`)
      and real UTC timestamp (`datetime.now(timezone.utc)`).
    """

    def __init__(
        self,
        source_type: str,
        source_uri: str,
        fps_override: float | None = None,
        loop_video: bool = False,
        start_utc: datetime | None = None,
    ) -> None:
        super().__init__()
        self._source_type = source_type
        self._source_uri = source_uri
        self._fps_override = fps_override
        self._loop_video = loop_video
        self._start_utc = start_utc or datetime.now(timezone.utc)
        self._cap: cv2.VideoCapture | None = None
        self._fps: float = 25.0
        self._frame_index: int = 0
        self._start_monotonic: float | None = None
        self._opened: bool = False

    @property
    def is_live(self) -> bool:
        return self._source_type in ("rtsp", "webcam")

    def _open_capture(self) -> cv2.VideoCapture:
        if self._source_type == "webcam":
            target: int | str = int(self._source_uri) if self._source_uri.isdigit() else self._source_uri
        else:
            target = self._source_uri

        cap = cv2.VideoCapture(target)
        if not cap.isOpened():
            masked = mask_source_uri(self._source_uri)
            if self.is_live:
                raise LiveStreamReadError(f"Failed to open live {self._source_type} source '{masked}'.")
            raise RuntimeError(f"Failed to open {self._source_type} source '{masked}'.")
        return cap

    def next_frame(self) -> VideoFrame | None:
        if not self._opened:
            self._cap = self._open_capture()
            raw_fps = float(self._cap.get(cv2.CAP_PROP_FPS) or 0.0)
            self._fps = self._fps_override or (raw_fps if raw_fps > 0.1 else 25.0)
            if self._start_monotonic is None:
                self._start_monotonic = time.monotonic()
            if not self.is_live:
                self._frame_index = 0
            self._opened = True

        if self._cap is None:
            if self.is_live:
                masked = mask_source_uri(self._source_uri)
                raise LiveStreamReadError(f"Live {self._source_type} capture is closed for '{masked}'.")
            return None

        ok, frame = self._cap.read()
        if not ok or frame is None:
            if self._source_type == "video_file" and self._loop_video:
                self._cap.set(cv2.CAP_PROP_POS_FRAMES, 0)
                ok, frame = self._cap.read()
                if not ok or frame is None:
                    return None
            elif self.is_live:
                masked = mask_source_uri(self._source_uri)
                raise LiveStreamReadError(f"Transient read failure from live {self._source_type} source '{masked}'.")
            else:
                return None

        if self._source_type == "video_file":
            timeline_seconds = self._frame_index / self._fps
            occurred_at_utc = self._start_utc + timedelta(seconds=timeline_seconds)
        else:
            assert self._start_monotonic is not None
            timeline_seconds = max(0.0, time.monotonic() - self._start_monotonic)
            occurred_at_utc = datetime.now(timezone.utc)

        vf = VideoFrame(
            frame_index=self._frame_index,
            timeline_seconds=timeline_seconds,
            occurred_at_utc=occurred_at_utc,
            image=frame,
        )
        self._frame_index += 1
        return vf

    def frames(self) -> Iterator[VideoFrame]:
        try:
            while True:
                vf = self.next_frame()
                if vf is None:
                    break
                yield vf
        finally:
            self.close()

    def close(self) -> None:
        if self._cap is not None:
            self._cap.release()
            self._cap = None
        self._opened = False


class SyntheticVideoSource(BaseVideoSource):
    """
    Deterministic synthetic OpenCV frame source for testing and demos.
    Computes timeline strictly from `frame_index / fps`.
    """

    def __init__(
        self,
        num_frames: int = 30,
        fps: float = 10.0,
        width: int = 640,
        height: int = 480,
        start_utc: datetime | None = None,
        frame_renderer: Callable[[int, np.ndarray], None] | None = None,
    ) -> None:
        super().__init__()
        self._num_frames = num_frames
        self._fps = fps
        self._width = width
        self._height = height
        self._start_utc = start_utc or datetime(2026, 12, 14, 12, 0, 0, tzinfo=timezone.utc)
        self._frame_renderer = frame_renderer
        self._next_idx = 0

    def next_frame(self) -> VideoFrame | None:
        if self._next_idx >= self._num_frames:
            return None
        idx = self._next_idx
        self._next_idx += 1

        img = np.zeros((self._height, self._width, 3), dtype=np.uint8)
        img[:] = (30, 35, 42)
        if self._frame_renderer is not None:
            self._frame_renderer(idx, img)
        else:
            cv2.putText(
                img,
                f"SafeZone Synthetic Frame {idx}",
                (20, 40),
                cv2.FONT_HERSHEY_SIMPLEX,
                0.8,
                (200, 220, 240),
                2,
                cv2.LINE_AA,
            )
        timeline_seconds = idx / self._fps
        occurred_at_utc = self._start_utc + timedelta(seconds=timeline_seconds)
        return VideoFrame(
            frame_index=idx,
            timeline_seconds=timeline_seconds,
            occurred_at_utc=occurred_at_utc,
            image=img,
        )

    def frames(self) -> Iterator[VideoFrame]:
        self._next_idx = 0
        while True:
            vf = self.next_frame()
            if vf is None:
                break
            yield vf
