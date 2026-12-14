from pathlib import Path
from pydantic import Field
from pydantic_settings import BaseSettings, SettingsConfigDict


class Settings(BaseSettings):
    """Runtime settings for SafeZone Vision AI Service loaded from environment variables."""

    model_config = SettingsConfigDict(
        env_file=".env",
        env_file_encoding="utf-8",
        extra="ignore",
    )

    backend_base_url: str = Field(
        default="http://localhost:5155",
        description="Base URL of Phase 2 .NET SafeZone Vision backend API.",
    )
    evidence_spool_dir: Path = Field(
        default=Path("spool"),
        description="Local spool directory for failed violation events awaiting replay.",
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
        default=0.35,
        ge=0.01,
        le=0.99,
        description="Minimum YOLO detection confidence threshold.",
    )
    grace_period_seconds: float = Field(
        default=3.0,
        ge=0.0,
        description="Episode deduplication grace period in seconds.",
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
    stream_api_token: str | None = Field(
        default=None,
        description="Optional token required on stream/management endpoints when configured.",
    )


def get_settings() -> Settings:
    return Settings()
