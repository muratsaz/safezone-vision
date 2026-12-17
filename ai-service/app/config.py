import json
from pathlib import Path
from uuid import UUID

from pydantic import Field
from pydantic_settings import BaseSettings, SettingsConfigDict


class Settings(BaseSettings):
    """Runtime settings for SafeZone Vision AI Service loaded from environment variables."""

    model_config = SettingsConfigDict(
        env_file=".env",
        env_file_encoding="utf-8",
        extra="ignore",
    )

    ai_service_host: str = Field(
        default="127.0.0.1",
        description="Bind host for the SafeZone Vision AI Service.",
    )
    ai_service_port: int = Field(
        default=8001,
        ge=1,
        le=65535,
        description="Bind port for the SafeZone Vision AI Service.",
    )
    backend_base_url: str = Field(
        default="http://127.0.0.1:5080",
        description="Base URL of Phase 2 .NET SafeZone Vision backend API.",
    )
    evidence_spool_dir: Path = Field(
        default=Path("spool"),
        description="Local spool directory for failed violation events awaiting replay.",
    )
    spool_replay_interval_seconds: float = Field(
        default=5.0,
        gt=0.0,
        description="Background interval in seconds for replaying spooled violation events.",
    )
    camera_api_keys_json: str | None = Field(
        default=None,
        description="Optional JSON object mapping camera UUID strings to camera-scoped backend API keys.",
    )
    model_weights_path: Path = Field(
        default=Path("weights/best.pt"),
        description="Local filesystem path to the verified YOLO PPE .pt weights file.",
    )
    model_hf_repo: str = Field(
        default="Hansung-Cho/yolov8-ppe-detection",
        description="Verified Hugging Face Hub repository ID for the PPE model.",
    )
    model_hf_filename: str = Field(
        default="best.pt",
        description="Model weight filename inside the Hugging Face repository.",
    )
    confidence_threshold: float = Field(
        default=0.25,
        ge=0.01,
        le=0.99,
        description="Minimum YOLO detection confidence threshold.",
    )
    grace_period_seconds: float = Field(
        default=3.0,
        ge=0.0,
        description="Episode deduplication grace period in seconds.",
    )
    rtsp_reconnect_delay_seconds: float = Field(
        default=2.0,
        gt=0.0,
        description="Delay in seconds before attempting to reconnect a live RTSP/webcam stream after a transient read failure.",
    )
    jpeg_quality: int = Field(
        default=85,
        ge=30,
        le=100,
        description="JPEG encoding quality for annotated evidence images and MJPEG frames.",
    )
    http_timeout_seconds: float = Field(
        default=10.0,
        gt=0.0,
        description="HTTP request timeout in seconds for backend ingest calls.",
    )
    max_retry_attempts: int = Field(
        default=4,
        ge=1,
        description="Maximum delivery attempts (initial + retries) for backend ingest.",
    )
    require_auth: bool = Field(
        default=True,
        description="When True, management (/cameras*, /spool*) and /streams/*/mjpeg require STREAM_API_TOKEN.",
    )
    stream_api_token: str | None = Field(
        default=None,
        description="Token required on management and stream endpoints when authentication is enabled.",
    )

    def parsed_camera_api_keys(self) -> dict[UUID, str]:
        """Parse CAMERA_API_KEYS_JSON into a {UUID: api_key} mapping."""
        if not self.camera_api_keys_json or not self.camera_api_keys_json.strip():
            return {}
        try:
            raw = json.loads(self.camera_api_keys_json)
        except json.JSONDecodeError as exc:
            raise ValueError("CAMERA_API_KEYS_JSON must be a valid JSON object.") from exc

        if not isinstance(raw, dict):
            raise ValueError("CAMERA_API_KEYS_JSON must be a JSON object mapping camera UUID to API key.")

        parsed: dict[UUID, str] = {}
        for key, value in raw.items():
            if not isinstance(key, str) or not isinstance(value, str) or not value.strip():
                raise ValueError("CAMERA_API_KEYS_JSON entries must map UUID strings to non-empty string keys.")
            parsed[UUID(key.strip())] = value.strip()
        return parsed


def get_settings() -> Settings:
    return Settings()
