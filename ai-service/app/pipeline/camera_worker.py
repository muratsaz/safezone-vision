from __future__ import annotations

import asyncio
import logging
from typing import Protocol
from uuid import UUID

import numpy as np

from app.events.backend_client import BackendIngestClient, DeliveryResult
from app.events.deduplicator import ViolationDeduplicator, ViolationObservation
from app.geometry.danger_zone import evaluate_zones
from app.models import (
    CameraStatusResponse,
    DangerZoneConfig,
    Detection,
    PersonAssessment,
    PpeStatus,
    ViolationEventRecord,
)
from app.pipeline.video_source import (
    BaseVideoSource,
    OpenCvVideoSource,
    SyntheticVideoSource,
    VideoFrame,
    mask_source_uri,
)
from app.vision.annotator import annotate_frame, encode_jpeg
from app.vision.ppe_evaluator import PersonPpeEvaluator
from app.vision.tracker import PersonTracker

logger = logging.getLogger(__name__)


class FrameDetector(Protocol):
    """Protocol satisfied by YoloPpeDetector and deterministic test detectors."""

    def detect(self, frame: np.ndarray, frame_index: int = 0) -> list[Detection]:
        ...


class CameraWorker:
    """
    Manages the end-to-end analysis loop for a single camera:
    VideoSource -> Detector -> Tracker -> PersonPpeEvaluator + DangerZone ->
    Annotator -> Deduplicator -> BackendIngestClient + MJPEG frame buffer.
    """

    def __init__(
        self,
        camera_id: UUID,
        source_type: str,
        source_uri: str,
        camera_api_key: str,
        zones: list[DangerZoneConfig],
        detector: FrameDetector,
        ingest_client: BackendIngestClient,
        grace_period_seconds: float = 3.0,
        jpeg_quality: int = 85,
        fps_override: float | None = None,
        loop_video: bool = False,
        video_source: BaseVideoSource | None = None,
        frame_delay_seconds: float = 0.0,
    ) -> None:
        self.camera_id = camera_id
        self.source_type = source_type
        self.source_uri = source_uri
        self._camera_api_key = camera_api_key
        self._zones: list[DangerZoneConfig] = list(zones)
        self._detector = detector
        self._ingest_client = ingest_client
        self._jpeg_quality = jpeg_quality
        self._fps_override = fps_override
        self._loop_video = loop_video
        self._custom_source = video_source
        self._frame_delay_seconds = frame_delay_seconds

        self._tracker = PersonTracker()
        self._ppe_evaluator = PersonPpeEvaluator()
        self._deduplicator = ViolationDeduplicator(grace_period_seconds=grace_period_seconds)

        self._task: asyncio.Task[None] | None = None
        self._stop_event = asyncio.Event()
        self._running = False
        self._frames_processed = 0
        self._events_emitted = 0
        self._last_error: str | None = None

        self._latest_jpeg: bytes | None = None
        self._frame_seq: int = 0
        self._frame_condition = asyncio.Condition()

    @property
    def masked_source_uri(self) -> str:
        return mask_source_uri(self.source_uri)

    @property
    def is_running(self) -> bool:
        return self._running

    @property
    def latest_jpeg(self) -> bytes | None:
        return self._latest_jpeg

    def update_zones(self, zones: list[DangerZoneConfig]) -> None:
        self._zones = list(zones)

    def status(self) -> CameraStatusResponse:
        return CameraStatusResponse(
            camera_id=self.camera_id,
            source_type=self.source_type,
            source_uri=self.masked_source_uri,
            running=self._running,
            frames_processed=self._frames_processed,
            events_emitted=self._events_emitted,
            active_zones=sum(1 for z in self._zones if z.is_active),
            last_error=self._last_error,
        )

    def _build_source(self) -> BaseVideoSource:
        if self._custom_source is not None:
            return self._custom_source
        if self.source_type == "synthetic":
            return SyntheticVideoSource()
        return OpenCvVideoSource(
            source_type=self.source_type,
            source_uri=self.source_uri,
            fps_override=self._fps_override,
            loop_video=self._loop_video,
        )

    async def start(self) -> None:
        if self._running:
            return
        self._stop_event.clear()
        self._last_error = None
        self._running = True
        self._task = asyncio.create_task(self._run_loop(), name=f"camera-worker-{self.camera_id}")

    async def stop(self) -> None:
        self._stop_event.set()
        if self._task is not None:
            try:
                await self._task
            except asyncio.CancelledError:
                pass
            self._task = None
        self._running = False
        async with self._frame_condition:
            self._frame_condition.notify_all()

    async def wait_until_done(self) -> None:
        if self._task is not None:
            await self._task

    async def process_frame(
        self,
        video_frame: VideoFrame,
    ) -> tuple[list[PersonAssessment], list[ViolationEventRecord], list[DeliveryResult]]:
        """Process a single VideoFrame through detection, tracking, PPE/zone evaluation, annotation, and ingest."""
        frame_h, frame_w = video_frame.image.shape[:2]
        detections = self._detector.detect(video_frame.image, frame_index=video_frame.frame_index)

        person_bboxes = [d.bbox for d in detections if d.canonical_label == "person"]
        tracked_persons = self._tracker.update(person_bboxes)

        assessments = self._ppe_evaluator.evaluate(
            tracked_persons=tracked_persons,
            detections=detections,
            frame_w=frame_w,
            frame_h=frame_h,
        )

        observations: list[ViolationObservation] = []
        current_zones = list(self._zones)

        for assessment in assessments:
            violated_zones = evaluate_zones(assessment.bbox, frame_w, frame_h, current_zones)
            assessment.violated_zone_ids = [z.id for z in violated_zones]

            for zone in violated_zones:
                observations.append(
                    ViolationObservation(
                        camera_id=self.camera_id,
                        track_id=assessment.track_id,
                        violation_type="DangerZoneEntry",
                        danger_zone_id=zone.id,
                    )
                )

            if assessment.helmet.status == PpeStatus.VIOLATION:
                observations.append(
                    ViolationObservation(
                        camera_id=self.camera_id,
                        track_id=assessment.track_id,
                        violation_type="NoHelmet",
                        danger_zone_id=None,
                        model_score=assessment.helmet.model_score,
                        model_score_subject=assessment.helmet.model_score_subject,
                    )
                )

            if assessment.vest.status == PpeStatus.VIOLATION:
                observations.append(
                    ViolationObservation(
                        camera_id=self.camera_id,
                        track_id=assessment.track_id,
                        violation_type="NoVest",
                        danger_zone_id=None,
                        model_score=assessment.vest.model_score,
                        model_score_subject=assessment.vest.model_score_subject,
                    )
                )

        annotated = annotate_frame(video_frame.image, current_zones, assessments)
        jpeg_bytes = encode_jpeg(annotated, quality=self._jpeg_quality)

        async with self._frame_condition:
            self._latest_jpeg = jpeg_bytes
            self._frame_seq += 1
            self._frame_condition.notify_all()

        events = self._deduplicator.process_observations(
            observations=observations,
            timeline_seconds=video_frame.timeline_seconds,
            occurred_at_utc=video_frame.occurred_at_utc,
            evidence_jpeg=jpeg_bytes,
        )

        deliveries: list[DeliveryResult] = []
        for event in events:
            result = await self._ingest_client.send_violation(event, self._camera_api_key)
            deliveries.append(result)
            self._events_emitted += 1

        self._frames_processed += 1
        return assessments, events, deliveries

    async def _run_loop(self) -> None:
        source = self._build_source()
        logger.info(
            "Starting camera worker %s (%s: %s)",
            self.camera_id,
            self.source_type,
            self.masked_source_uri,
        )
        try:
            for video_frame in source.frames():
                if self._stop_event.is_set():
                    break
                await self.process_frame(video_frame)
                if self._frame_delay_seconds > 0:
                    await asyncio.sleep(self._frame_delay_seconds)
                else:
                    await asyncio.sleep(0)
        except Exception as exc:
            self._last_error = f"{type(exc).__name__}: {exc}"
            logger.exception(
                "Camera worker %s (%s) stopped with error",
                self.camera_id,
                self.masked_source_uri,
            )
        finally:
            source.close()
            self._running = False
            async with self._frame_condition:
                self._frame_condition.notify_all()

    async def mjpeg_frames(self, max_frames: int | None = None):
        """Async generator yielding multipart MJPEG chunks for FastAPI StreamingResponse."""
        sent = 0
        last_seq = -1

        while True:
            if max_frames is not None and sent >= max_frames:
                break

            async with self._frame_condition:
                if self._latest_jpeg is not None and self._frame_seq != last_seq:
                    frame_bytes = self._latest_jpeg
                    last_seq = self._frame_seq
                elif not self._running:
                    if self._latest_jpeg is not None and sent == 0:
                        frame_bytes = self._latest_jpeg
                        last_seq = self._frame_seq
                    else:
                        break
                else:
                    try:
                        await asyncio.wait_for(self._frame_condition.wait(), timeout=2.0)
                    except asyncio.TimeoutError:
                        continue
                    if self._latest_jpeg is None or self._frame_seq == last_seq:
                        if not self._running:
                            break
                        continue
                    frame_bytes = self._latest_jpeg
                    last_seq = self._frame_seq

            yield (
                b"--frame\r\n"
                b"Content-Type: image/jpeg\r\n"
                + f"Content-Length: {len(frame_bytes)}\r\n\r\n".encode("ascii")
                + frame_bytes
                + b"\r\n"
            )
            sent += 1
            if not self._running and sent >= 1 and last_seq == self._frame_seq:
                break
