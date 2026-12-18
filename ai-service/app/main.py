from __future__ import annotations

import asyncio
import base64
import hmac
import json
import logging
from contextlib import asynccontextmanager
from pathlib import Path
from uuid import UUID

import cv2
import numpy as np
from fastapi import Depends, FastAPI, File, Form, Header, HTTPException, Query, UploadFile, status
from fastapi.responses import StreamingResponse

from app.config import Settings, get_settings
from app.events.backend_client import BackendIngestClient, SpoolReplayResult
from app.geometry.danger_zone import evaluate_zones
from app.models import (
    CameraStartRequest,
    CameraStatusResponse,
    DangerZoneConfig,
    PpeStatus,
)
from app.pipeline.camera_worker import CameraWorker, FrameDetector
from app.vision.annotator import annotate_frame, encode_jpeg
from app.vision.detector import YoloPpeDetector
from app.vision.model_registry import build_model_info_payload
from app.vision.ppe_evaluator import PersonPpeEvaluator
from app.vision.tracker import PersonTracker

logger = logging.getLogger(__name__)


class AiServiceState:
    """In-memory service state managing the detector, ingest client, camera keys, and active workers."""

    def __init__(
        self,
        settings: Settings,
        detector: FrameDetector | None = None,
        ingest_client: BackendIngestClient | None = None,
    ) -> None:
        self.settings = settings
        self.weights_path = self._resolve_weights_path(settings.model_weights_path)
        self.yolo_detector: YoloPpeDetector | None = None
        if detector is not None:
            self.detector: FrameDetector = detector
        else:
            self.yolo_detector = YoloPpeDetector(
                weights_path=self.weights_path,
                confidence_threshold=settings.confidence_threshold,
                repo_id=settings.model_hf_repo,
                filename=settings.model_hf_filename,
                auto_download=False,
            )
            self.detector = self.yolo_detector

        self.ingest_client = ingest_client or BackendIngestClient(
            backend_base_url=settings.backend_base_url,
            timeout_seconds=settings.http_timeout_seconds,
            max_retry_attempts=settings.max_retry_attempts,
            spool_dir=settings.evidence_spool_dir,
        )
        self.camera_api_keys: dict[UUID, str] = settings.parsed_camera_api_keys()
        self.workers: dict[UUID, CameraWorker] = {}
        self.replayed_delivered_total: int = 0
        self.replayed_delivered_by_camera: dict[UUID, int] = {}
        self.replayed_rejected_total: int = 0
        self.replayed_rejected_by_camera: dict[UUID, int] = {}

    @staticmethod
    def _resolve_weights_path(configured: Path) -> Path:
        if configured.is_absolute():
            return configured
        # Resolve relative to ai-service directory if present, else CWD
        service_root = Path(__file__).resolve().parent.parent
        candidate = service_root / configured
        if candidate.exists():
            return candidate
        return configured

    @property
    def model_loaded(self) -> bool:
        if self.yolo_detector is not None:
            return self.yolo_detector.is_loaded
        return True

    @property
    def runtime_class_names(self) -> dict[int, str] | None:
        if self.yolo_detector is not None:
            return self.yolo_detector.class_names
        return None

    async def run_spool_replay(self) -> SpoolReplayResult:
        """Replay spooled events using known server-side camera API keys and update counters."""
        result = await self.ingest_client.replay_spooled(dict(self.camera_api_keys))
        if result.delivered_count > 0:
            self.replayed_delivered_total += result.delivered_count
            for cam_id, count in result.delivered_by_camera.items():
                self.replayed_delivered_by_camera[cam_id] = (
                    self.replayed_delivered_by_camera.get(cam_id, 0) + count
                )
        if result.permanently_rejected_count > 0:
            self.replayed_rejected_total += result.permanently_rejected_count
            for cam_id, count in result.permanently_rejected_by_camera.items():
                self.replayed_rejected_by_camera[cam_id] = (
                    self.replayed_rejected_by_camera.get(cam_id, 0) + count
                )
        return result

    def camera_status(self, worker: CameraWorker) -> CameraStatusResponse:
        return worker.status(
            replayed_delivered=self.replayed_delivered_by_camera.get(worker.camera_id, 0),
            replayed_rejected=self.replayed_rejected_by_camera.get(worker.camera_id, 0),
        )

    def spool_status_payload(self) -> dict[str, object]:
        rejections = self.ingest_client.permanent_rejections()
        return {
            "pendingCount": self.ingest_client.pending_count(),
            "permanentRejectionCount": len(rejections),
            "permanentRejections": [r.to_api_dict() for r in rejections],
        }

    def health_payload(self) -> dict[str, object]:
        active_cameras = sum(1 for w in self.workers.values() if w.is_running)
        events_generated = sum(w.events_generated for w in self.workers.values())
        events_delivered = (
            sum(w.events_delivered for w in self.workers.values()) + self.replayed_delivered_total
        )
        events_pending = (
            sum(w.queued_event_count for w in self.workers.values())
            + self.ingest_client.pending_count()
        )
        rejected_on_disk = len(self.ingest_client.permanent_rejections())
        events_permanently_rejected = max(
            sum(w.events_permanently_rejected for w in self.workers.values())
            + self.replayed_rejected_total,
            rejected_on_disk,
        )
        return {
            "status": "Healthy",
            "activeCameras": active_cameras,
            "modelLoaded": self.model_loaded,
            "events_generated": events_generated,
            "events_delivered": events_delivered,
            "events_pending": events_pending,
            "events_permanently_rejected": events_permanently_rejected,
        }


def create_app(
    settings: Settings | None = None,
    detector: FrameDetector | None = None,
    ingest_client: BackendIngestClient | None = None,
    load_model_on_startup: bool = False,
) -> FastAPI:
    resolved_settings = settings or get_settings()
    state = AiServiceState(
        settings=resolved_settings,
        detector=detector,
        ingest_client=ingest_client,
    )

    @asynccontextmanager
    async def lifespan(app: FastAPI):
        if load_model_on_startup and state.yolo_detector is not None and state.weights_path.exists():
            try:
                await asyncio.to_thread(state.yolo_detector.load)
            except Exception:
                logger.exception("Failed to eagerly load YOLO PPE weights on startup")

        # Immediately recover any events spooled prior to restart
        try:
            await state.run_spool_replay()
        except Exception:
            logger.exception("Initial startup spool replay failed")

        spool_stop_event = asyncio.Event()

        async def _spool_replay_loop() -> None:
            interval = state.settings.spool_replay_interval_seconds
            while not spool_stop_event.is_set():
                try:
                    await asyncio.wait_for(spool_stop_event.wait(), timeout=interval)
                    break
                except asyncio.TimeoutError:
                    pass
                try:
                    await state.run_spool_replay()
                except Exception:
                    logger.exception("Periodic spool replay cycle failed")

        spool_task = asyncio.create_task(_spool_replay_loop(), name="spool-replay-loop")
        try:
            yield
        finally:
            spool_stop_event.set()
            spool_task.cancel()
            try:
                await spool_task
            except asyncio.CancelledError:
                pass
            for worker in list(state.workers.values()):
                await worker.stop()

    app = FastAPI(
        title="SafeZone Vision AI Service",
        version="0.3.1",
        lifespan=lifespan,
    )
    app.state.service = state

    def verify_stream_token(
        x_stream_token: str | None = Header(default=None, alias="X-Stream-Token"),
        authorization: str | None = Header(default=None, alias="Authorization"),
        token: str | None = Query(default=None),
    ) -> None:
        expected = (state.settings.stream_api_token or "").strip()
        if not expected:
            if state.settings.require_auth:
                raise HTTPException(
                    status_code=status.HTTP_503_SERVICE_UNAVAILABLE,
                    detail="AI service authentication is required but STREAM_API_TOKEN is not configured.",
                )
            return

        bearer_token: str | None = None
        if authorization and authorization.lower().startswith("bearer "):
            bearer_token = authorization[7:].strip()

        provided = x_stream_token or bearer_token or token
        if not provided or not hmac.compare_digest(provided, expected):
            raise HTTPException(
                status_code=status.HTTP_401_UNAUTHORIZED,
                detail="Invalid or missing stream API token.",
            )

    @app.get("/health")
    async def health():
        return state.health_payload()

    @app.get("/model/info")
    async def model_info():
        return build_model_info_payload(
            weights_path=state.weights_path,
            loaded=state.model_loaded,
            runtime_class_names=state.runtime_class_names,
        )

    @app.get("/spool/status")
    async def spool_status(_auth: None = Depends(verify_stream_token)):
        return state.spool_status_payload()

    @app.post("/spool/replay")
    async def spool_replay(_auth: None = Depends(verify_stream_token)):
        result = await state.run_spool_replay()
        payload = state.spool_status_payload()
        payload["replayedDeliveredCount"] = result.delivered_count
        payload["replayedPermanentlyRejectedCount"] = result.permanently_rejected_count
        return payload

    @app.get("/cameras", response_model=list[CameraStatusResponse])
    async def list_cameras(_auth: None = Depends(verify_stream_token)):
        return [state.camera_status(worker) for worker in state.workers.values()]

    @app.post("/cameras/{camera_id}/start", response_model=CameraStatusResponse)
    async def start_camera(
        camera_id: UUID,
        request: CameraStartRequest,
        _auth: None = Depends(verify_stream_token),
    ):
        provided_key = request.camera_api_key.strip() if request.camera_api_key else ""
        resolved_api_key = provided_key or state.camera_api_keys.get(camera_id, "")
        if not resolved_api_key:
            raise HTTPException(
                status_code=status.HTTP_400_BAD_REQUEST,
                detail=(
                    f"No camera API key provided in request or configured in CAMERA_API_KEYS_JSON "
                    f"for camera '{camera_id}'."
                ),
            )

        state.camera_api_keys[camera_id] = resolved_api_key

        existing = state.workers.get(camera_id)
        if existing is not None:
            await existing.stop()

        worker = CameraWorker(
            camera_id=camera_id,
            source_type=request.source_type,
            source_uri=request.source_uri,
            camera_api_key=resolved_api_key,
            zones=request.zones,
            detector=state.detector,
            ingest_client=state.ingest_client,
            grace_period_seconds=state.settings.grace_period_seconds,
            jpeg_quality=state.settings.jpeg_quality,
            fps_override=request.fps_override,
            loop_video=request.loop_video,
            reconnect_delay_seconds=state.settings.rtsp_reconnect_delay_seconds,
        )
        state.workers[camera_id] = worker
        await worker.start()
        return state.camera_status(worker)

    @app.post("/cameras/{camera_id}/stop", response_model=CameraStatusResponse)
    async def stop_camera(
        camera_id: UUID,
        _auth: None = Depends(verify_stream_token),
    ):
        worker = state.workers.get(camera_id)
        if worker is None:
            raise HTTPException(
                status_code=status.HTTP_404_NOT_FOUND,
                detail=f"Camera '{camera_id}' is not registered.",
            )
        await worker.stop()
        return state.camera_status(worker)

    @app.put("/cameras/{camera_id}/zones", response_model=CameraStatusResponse)
    async def update_camera_zones(
        camera_id: UUID,
        zones: list[DangerZoneConfig],
        _auth: None = Depends(verify_stream_token),
    ):
        worker = state.workers.get(camera_id)
        if worker is None:
            raise HTTPException(
                status_code=status.HTTP_404_NOT_FOUND,
                detail=f"Camera '{camera_id}' is not registered.",
            )
        worker.update_zones(zones)
        return state.camera_status(worker)

    @app.get("/streams/{camera_id}/mjpeg")
    async def stream_mjpeg(
        camera_id: UUID,
        max_frames: int | None = Query(default=None, ge=1),
        _auth: None = Depends(verify_stream_token),
    ):
        worker = state.workers.get(camera_id)
        if worker is None:
            raise HTTPException(
                status_code=status.HTTP_404_NOT_FOUND,
                detail=f"Camera '{camera_id}' is not registered.",
            )
        return StreamingResponse(
            worker.mjpeg_frames(max_frames=max_frames),
            media_type="multipart/x-mixed-replace; boundary=frame",
        )

    @app.post("/analyze/image")
    async def analyze_image(
        image: UploadFile = File(...),
        zones_json: str = Form(default="[]"),
        _auth: None = Depends(verify_stream_token),
    ):
        raw_bytes = await image.read()
        if not raw_bytes or len(raw_bytes) > 10 * 1024 * 1024:
            raise HTTPException(
                status_code=status.HTTP_400_BAD_REQUEST,
                detail="Image file must be non-empty and at most 10 MB.",
            )

        try:
            raw_zones = json.loads(zones_json or "[]")
            zones = [DangerZoneConfig.model_validate(z) for z in raw_zones]
        except Exception as exc:
            raise HTTPException(
                status_code=status.HTTP_400_BAD_REQUEST,
                detail=f"Invalid zones_json payload: {exc}",
            ) from exc

        def _run_analysis() -> dict:
            arr = np.frombuffer(raw_bytes, dtype=np.uint8)
            frame = cv2.imdecode(arr, cv2.IMREAD_COLOR)
            if frame is None:
                raise ValueError("Uploaded bytes could not be decoded as a valid image.")

            frame_h, frame_w = frame.shape[:2]
            detections = state.detector.detect(frame, frame_index=0)
            person_bboxes = [d.bbox for d in detections if d.canonical_label == "person"]
            tracker = PersonTracker()
            tracked_persons = tracker.update(person_bboxes)
            evaluator = PersonPpeEvaluator()
            assessments = evaluator.evaluate(
                tracked_persons=tracked_persons,
                detections=detections,
                frame_w=frame_w,
                frame_h=frame_h,
            )

            zone_by_id = {z.id: z.name for z in zones}
            violations: list[dict] = []
            serialized_assessments: list[dict] = []

            for a in assessments:
                violated_zones = evaluate_zones(a.bbox, frame_w, frame_h, zones)
                a.violated_zone_ids = [z.id for z in violated_zones]
                violated_zone_names = [zone_by_id.get(z.id, str(z.id)) for z in violated_zones]

                for z in violated_zones:
                    violations.append(
                        {
                            "trackId": a.track_id,
                            "violationType": "DangerZoneEntry",
                            "dangerZoneName": z.name,
                            "modelScore": None,
                            "modelScoreSubject": None,
                        }
                    )
                if a.helmet.status == PpeStatus.VIOLATION:
                    violations.append(
                        {
                            "trackId": a.track_id,
                            "violationType": "NoHelmet",
                            "dangerZoneName": None,
                            "modelScore": a.helmet.model_score,
                            "modelScoreSubject": a.helmet.model_score_subject,
                        }
                    )
                if a.vest.status == PpeStatus.VIOLATION:
                    violations.append(
                        {
                            "trackId": a.track_id,
                            "violationType": "NoVest",
                            "dangerZoneName": None,
                            "modelScore": a.vest.model_score,
                            "modelScoreSubject": a.vest.model_score_subject,
                        }
                    )

                serialized_assessments.append(
                    {
                        "trackId": a.track_id,
                        "helmet": {
                            "status": a.helmet.status.value,
                            "reason": a.helmet.reason,
                            "modelScore": a.helmet.model_score,
                            "modelScoreSubject": a.helmet.model_score_subject,
                        },
                        "vest": {
                            "status": a.vest.status.value,
                            "reason": a.vest.reason,
                            "modelScore": a.vest.model_score,
                            "modelScoreSubject": a.vest.model_score_subject,
                        },
                        "violatedZoneIds": [str(zid) for zid in a.violated_zone_ids],
                        "violatedZoneNames": violated_zone_names,
                    }
                )

            annotated = annotate_frame(frame, zones, assessments)
            jpeg_bytes = encode_jpeg(annotated, quality=state.settings.jpeg_quality)

            return {
                "annotatedImageBase64": base64.b64encode(jpeg_bytes).decode("ascii"),
                "imageWidth": frame_w,
                "imageHeight": frame_h,
                "personCount": len(assessments),
                "confidenceThreshold": state.settings.confidence_threshold,
                "assessments": serialized_assessments,
                "violations": violations,
            }

        try:
            return await asyncio.to_thread(_run_analysis)
        except ValueError as exc:
            raise HTTPException(
                status_code=status.HTTP_400_BAD_REQUEST,
                detail=str(exc),
            ) from exc

    return app


app = create_app(load_model_on_startup=True)
