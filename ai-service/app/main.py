from __future__ import annotations

import logging
from contextlib import asynccontextmanager
from pathlib import Path
from uuid import UUID

from fastapi import Depends, FastAPI, Header, HTTPException, Query, status
from fastapi.responses import StreamingResponse

from app.config import Settings, get_settings
from app.events.backend_client import BackendIngestClient
from app.models import (
    CameraStartRequest,
    CameraStatusResponse,
    DangerZoneConfig,
)
from app.pipeline.camera_worker import CameraWorker, FrameDetector
from app.vision.detector import YoloPpeDetector
from app.vision.model_registry import build_model_info_payload

logger = logging.getLogger(__name__)


class AiServiceState:
    """In-memory service state managing the detector, ingest client, and active camera workers."""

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
        self.workers: dict[UUID, CameraWorker] = {}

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
                state.yolo_detector.load()
            except Exception:
                logger.exception("Failed to eagerly load YOLO PPE weights on startup")
        yield
        for worker in list(state.workers.values()):
            await worker.stop()

    app = FastAPI(
        title="SafeZone Vision AI Service",
        version="0.3.0",
        lifespan=lifespan,
    )
    app.state.service = state

    def verify_stream_token(
        x_stream_token: str | None = Header(default=None, alias="X-Stream-Token"),
        token: str | None = Query(default=None),
    ) -> None:
        expected = state.settings.stream_api_token
        if not expected:
            return
        provided = x_stream_token or token
        if provided != expected:
            raise HTTPException(
                status_code=status.HTTP_401_UNAUTHORIZED,
                detail="Invalid or missing stream API token.",
            )

    @app.get("/health")
    async def health():
        active_cameras = sum(1 for w in state.workers.values() if w.is_running)
        return {
            "status": "Healthy",
            "activeCameras": active_cameras,
            "modelLoaded": state.model_loaded,
        }

    @app.get("/model/info")
    async def model_info():
        return build_model_info_payload(
            weights_path=state.weights_path,
            loaded=state.model_loaded,
            runtime_class_names=state.runtime_class_names,
        )

    @app.get("/cameras", response_model=list[CameraStatusResponse])
    async def list_cameras(_auth: None = Depends(verify_stream_token)):
        return [worker.status() for worker in state.workers.values()]

    @app.post("/cameras/{camera_id}/start", response_model=CameraStatusResponse)
    async def start_camera(
        camera_id: UUID,
        request: CameraStartRequest,
        _auth: None = Depends(verify_stream_token),
    ):
        existing = state.workers.get(camera_id)
        if existing is not None:
            await existing.stop()

        worker = CameraWorker(
            camera_id=camera_id,
            source_type=request.source_type,
            source_uri=request.source_uri,
            camera_api_key=request.camera_api_key,
            zones=request.zones,
            detector=state.detector,
            ingest_client=state.ingest_client,
            grace_period_seconds=state.settings.grace_period_seconds,
            jpeg_quality=state.settings.jpeg_quality,
            fps_override=request.fps_override,
            loop_video=request.loop_video,
        )
        state.workers[camera_id] = worker
        await worker.start()
        return worker.status()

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
        return worker.status()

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
        return worker.status()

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

    return app


app = create_app(load_model_on_startup=True)
