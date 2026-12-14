from __future__ import annotations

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
    """Single video frame paired with its deterministic timeline timestamp."""

    frame_index: int
    timeline_seconds: float
    occurred_at_utc: datetime
    image: np.ndarray


class BaseVideoSource:
    """Iterator interface yielding VideoFrame instances."""

    def frames(self) -> Iterator[VideoFrame]:
        raise NotImplementedError

    def close(self) -> None:
        pass


class OpenCvVideoSource(BaseVideoSource):
    """OpenCV-backed source supporting local video files, webcams, and RTSP streams."""

    def __init__(
        self,
        source_type: str,
        source_uri: str,
        fps_override: float | None = None,
        loop_video: bool = False,
        start_utc: datetime | None = None,
    ) -> None:
        self._source_type = source_type
        self._source_uri = source_uri
        self._fps_override = fps_override
        self._loop_video = loop_video
        self._start_utc = start_utc or datetime.now(timezone.utc)
        self._cap: cv2.VideoCapture | None = None

    def _open_capture(self) -> cv2.VideoCapture:
        if self._source_type == "webcam":
            target: int | str = int(self._source_uri) if self._source_uri.isdigit() else self._source_uri
        else:
            target = self._source_uri

        cap = cv2.VideoCapture(target)
        if not cap.isOpened():
            masked = mask_source_uri(self._source_uri)
            raise RuntimeError(f"Failed to open {self._source_type} source '{masked}'.")
        return cap

    def frames(self) -> Iterator[VideoFrame]:
        self._cap = self._open_capture()
        raw_fps = float(self._cap.get(cv2.CAP_PROP_FPS) or 0.0)
        fps = self._fps_override or (raw_fps if raw_fps > 0.1 else 25.0)

        frame_index = 0
        try:
            while True:
                ok, frame = self._cap.read()
                if not ok or frame is None:
                    if self._source_type == "video_file" and self._loop_video:
                        self._cap.set(cv2.CAP_PROP_POS_FRAMES, 0)
                        ok, frame = self._cap.read()
                        if not ok or frame is None:
                            break
                    else:
                        break

                # For video files (and deterministic frame indexing), timeline is strictly frame_index / fps
                timeline_seconds = frame_index / fps
                occurred_at_utc = self._start_utc + timedelta(seconds=timeline_seconds)
                yield VideoFrame(
                    frame_index=frame_index,
                    timeline_seconds=timeline_seconds,
                    occurred_at_utc=occurred_at_utc,
                    image=frame,
                )
                frame_index += 1
        finally:
            self.close()

    def close(self) -> None:
        if self._cap is not None:
            self._cap.release()
            self._cap = None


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
        self._num_frames = num_frames
        self._fps = fps
        self._width = width
        self._height = height
        self._start_utc = start_utc or datetime(2026, 12, 14, 12, 0, 0, tzinfo=timezone.utc)
        self._frame_renderer = frame_renderer

    def frames(self) -> Iterator[VideoFrame]:
        for idx in range(self._num_frames):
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
            yield VideoFrame(
                frame_index=idx,
                timeline_seconds=timeline_seconds,
                occurred_at_utc=occurred_at_utc,
                image=img,
            )
