from __future__ import annotations

import asyncio
import logging
from typing import Protocol
from uuid import UUID

import numpy as np

from app.events.backend_client import BackendIngestClient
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
    LiveStreamReadError,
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
    Manages the non-blocking end-to-end analysis loop for a single camera:
    - Blocking frame reads (`source.next_frame`) and CPU/GPU vision work (detector, tracker,
      PPE/zone evaluation, annotation, JPEG encoding) are offloaded via `asyncio.to_thread`.
    - HTTP delivery is decoupled onto a dedicated per-worker `asyncio.Queue` + `_delivery_loop`
      so slow backend retries/outages never stall MJPEG frame production or FastAPI endpoints.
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
        reconnect_delay_seconds: float = 2.0,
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
        self._reconnect_delay_seconds = max(0.01, reconnect_delay_seconds)

        self._tracker = PersonTracker()
        self._ppe_evaluator = PersonPpeEvaluator()
        self._deduplicator = ViolationDeduplicator(grace_period_seconds=grace_period_seconds)

        self._task: asyncio.Task[None] | None = None
        self._delivery_task: asyncio.Task[None] | None = None
        self._delivery_queue: asyncio.Queue[ViolationEventRecord | None] = asyncio.Queue()
        self._in_flight_event: ViolationEventRecord | None = None
        self._stop_event = asyncio.Event()
        self._running = False
        self._connection_state: str = "idle"
        self._reconnect_attempts: int = 0
        self._frames_processed = 0
        self._events_generated = 0
        self._events_delivered = 0
        self._events_permanently_rejected = 0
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

    @property
    def frames_processed(self) -> int:
        return self._frames_processed

    @property
    def events_generated(self) -> int:
        return self._events_generated

    @property
    def events_delivered(self) -> int:
        return self._events_delivered

    @property
    def events_permanently_rejected(self) -> int:
        return self._events_permanently_rejected

    @property
    def queued_event_count(self) -> int:
        # Exclude sentinel None if present by counting real queued events + in-flight event
        in_flight = 1 if self._in_flight_event is not None else 0
        queued = sum(1 for item in self._delivery_queue._queue if item is not None)
        return queued + in_flight

    def update_zones(self, zones: list[DangerZoneConfig]) -> None:
        self._zones = list(zones)

    def status(
        self,
        replayed_delivered: int = 0,
        replayed_rejected: int = 0,
    ) -> CameraStatusResponse:
        pending_on_disk = self._ingest_client.pending_count(self.camera_id)
        rejected_on_disk = len(self._ingest_client.permanent_rejections(self.camera_id))
        return CameraStatusResponse(
            camera_id=self.camera_id,
            source_type=self.source_type,
            source_uri=self.masked_source_uri,
            running=self._running,
            connection_state=self._connection_state,  # type: ignore[arg-type]
            reconnect_attempts=self._reconnect_attempts,
            frames_processed=self._frames_processed,
            events_generated=self._events_generated,
            events_delivered=self._events_delivered + replayed_delivered,
            events_pending=self.queued_event_count + pending_on_disk,
            events_permanently_rejected=max(
                self._events_permanently_rejected + replayed_rejected,
                rejected_on_disk,
            ),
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
        self._reconnect_attempts = 0
        self._connection_state = "connected"
        self._running = True
        self._delivery_task = asyncio.create_task(
            self._delivery_loop(),
            name=f"camera-delivery-{self.camera_id}",
        )
        self._task = asyncio.create_task(
            self._run_loop(),
            name=f"camera-worker-{self.camera_id}",
        )

    async def stop(self) -> None:
        self._stop_event.set()
        if self._task is not None:
            try:
                await self._task
            except asyncio.CancelledError:
                pass
            self._task = None

        # Promptly cancel delivery loop so slow HTTP retries never block shutdown,
        # and spool any in-flight or queued events to disk so nothing is lost.
        if self._delivery_task is not None:
            if not self._delivery_task.done():
                self._delivery_task.cancel()
            try:
                await self._delivery_task
            except asyncio.CancelledError:
                pass
            self._delivery_task = None

        self._spool_remaining_queue()
        self._running = False
        self._connection_state = "stopped"
        async with self._frame_condition:
            self._frame_condition.notify_all()

    async def wait_until_done(self) -> None:
        if self._task is not None:
            await self._task
        if self._delivery_task is not None:
            await self._delivery_task

    def _spool_remaining_queue(self) -> None:
        while True:
            try:
                item = self._delivery_queue.get_nowait()
            except asyncio.QueueEmpty:
                break
            try:
                if item is not None:
                    self._ingest_client.spool_event(item)
            finally:
                self._delivery_queue.task_done()

    def _process_frame_sync(
        self,
        video_frame: VideoFrame,
        current_zones: list[DangerZoneConfig],
    ) -> tuple[list[PersonAssessment], list[ViolationObservation], bytes]:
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
        return assessments, observations, jpeg_bytes

    async def process_frame(
        self,
        video_frame: VideoFrame,
    ) -> tuple[list[PersonAssessment], list[ViolationEventRecord]]:
        """
        Process a single VideoFrame off the event loop, publish annotated JPEG to MJPEG buffer,
        deduplicate violations, and enqueue new events for asynchronous delivery.
        """
        current_zones = list(self._zones)
        assessments, observations, jpeg_bytes = await asyncio.to_thread(
            self._process_frame_sync,
            video_frame,
            current_zones,
        )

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

        for event in events:
            self._events_generated += 1
            self._delivery_queue.put_nowait(event)

        self._frames_processed += 1
        return assessments, events

    async def _delivery_loop(self) -> None:
        while True:
            event = await self._delivery_queue.get()
            if event is None:
                self._delivery_queue.task_done()
                break

            self._in_flight_event = event
            try:
                result = await self._ingest_client.send_violation(event, self._camera_api_key)
                if result.delivered:
                    self._events_delivered += 1
                elif result.permanently_rejected:
                    self._events_permanently_rejected += 1
            except asyncio.CancelledError:
                if self._in_flight_event is not None:
                    self._ingest_client.spool_event(self._in_flight_event)
                    self._in_flight_event = None
                raise
            except Exception:
                logger.exception("Unexpected error delivering event %s", event.event_id)
                self._ingest_client.spool_event(event)
            finally:
                self._in_flight_event = None
                self._delivery_queue.task_done()

    async def _run_loop(self) -> None:
        source = self._build_source()
        is_live = self.source_type in ("rtsp", "webcam")
        logger.info(
            "Starting camera worker %s (%s: %s)",
            self.camera_id,
            self.source_type,
            self.masked_source_uri,
        )
        try:
            while not self._stop_event.is_set():
                try:
                    video_frame = await asyncio.to_thread(source.next_frame)
                except LiveStreamReadError as exc:
                    if not is_live:
                        raise
                    self._connection_state = "reconnecting"
                    self._reconnect_attempts += 1
                    self._last_error = str(exc)
                    logger.warning(
                        "Live stream interrupted for camera %s (%s); reconnect attempt #%d in %.2fs: %s",
                        self.camera_id,
                        self.masked_source_uri,
                        self._reconnect_attempts,
                        self._reconnect_delay_seconds,
                        exc,
                    )
                    await asyncio.to_thread(source.close)
                    try:
                        await asyncio.wait_for(
                            self._stop_event.wait(),
                            timeout=self._reconnect_delay_seconds,
                        )
                        break
                    except asyncio.TimeoutError:
                        continue

                if video_frame is None:
                    if is_live and not self._stop_event.is_set():
                        self._connection_state = "reconnecting"
                        self._reconnect_attempts += 1
                        self._last_error = f"Live {self.source_type} stream returned no frame; attempting reconnect."
                        logger.warning(
                            "Live stream returned EOF/empty frame for camera %s (%s); reconnect attempt #%d in %.2fs",
                            self.camera_id,
                            self.masked_source_uri,
                            self._reconnect_attempts,
                            self._reconnect_delay_seconds,
                        )
                        await asyncio.to_thread(source.close)
                        try:
                            await asyncio.wait_for(
                                self._stop_event.wait(),
                                timeout=self._reconnect_delay_seconds,
                            )
                            break
                        except asyncio.TimeoutError:
                            continue
                    break

                if self._stop_event.is_set():
                    break

                self._connection_state = "connected"
                self._last_error = None
                await self.process_frame(video_frame)
                if self._frame_delay_seconds > 0:
                    try:
                        await asyncio.wait_for(
                            self._stop_event.wait(),
                            timeout=self._frame_delay_seconds,
                        )
                    except asyncio.TimeoutError:
                        pass
                else:
                    await asyncio.sleep(0)
        except Exception as exc:
            self._connection_state = "disconnected"
            self._last_error = f"{type(exc).__name__}: {exc}"
            logger.exception(
                "Camera worker %s (%s) stopped with error",
                self.camera_id,
                self.masked_source_uri,
            )
        finally:
            await asyncio.to_thread(source.close)
            self._running = False
            if self._connection_state != "disconnected":
                self._connection_state = "stopped"
            # Signal delivery loop to exit after draining already-queued items
            self._delivery_queue.put_nowait(None)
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
