from __future__ import annotations

from datetime import datetime
from enum import Enum
from typing import Literal
from uuid import UUID

from pydantic import BaseModel, Field, field_validator


class NormalizedPoint(BaseModel):
    """Normalized 2D coordinate in [0, 1] with top-left origin (X right, Y down)."""

    x: float = Field(..., ge=0.0, le=1.0)
    y: float = Field(..., ge=0.0, le=1.0)


class DangerZoneConfig(BaseModel):
    """Danger zone polygon definition matching Phase 2 backend coordinates."""

    id: UUID
    name: str = Field(..., min_length=1, max_length=120)
    polygon: list[NormalizedPoint] = Field(..., min_length=3)
    is_active: bool = True


class BoundingBox(BaseModel):
    """Axis-aligned pixel bounding box (x1 <= x2, y1 <= y2)."""

    x1: float
    y1: float
    x2: float
    y2: float

    @field_validator("x2")
    @classmethod
    def _validate_x2(cls, v: float, info) -> float:
        x1 = info.data.get("x1")
        if x1 is not None and v < x1:
            raise ValueError("x2 must be >= x1")
        return v

    @field_validator("y2")
    @classmethod
    def _validate_y2(cls, v: float, info) -> float:
        y1 = info.data.get("y1")
        if y1 is not None and v < y1:
            raise ValueError("y2 must be >= y1")
        return v

    @property
    def width(self) -> float:
        return max(0.0, self.x2 - self.x1)

    @property
    def height(self) -> float:
        return max(0.0, self.y2 - self.y1)

    @property
    def area(self) -> float:
        return self.width * self.height

    @property
    def center(self) -> tuple[float, float]:
        return ((self.x1 + self.x2) / 2.0, (self.y1 + self.y2) / 2.0)

    def bottom_center_normalized(self, frame_w: int, frame_h: int) -> NormalizedPoint:
        """Compute normalized ground position ((x1+x2)/2 / frame_w, y2 / frame_h)."""
        if frame_w <= 0 or frame_h <= 0:
            raise ValueError("frame_w and frame_h must be positive integers.")
        nx = ((self.x1 + self.x2) / 2.0) / float(frame_w)
        ny = self.y2 / float(frame_h)
        nx = min(1.0, max(0.0, nx))
        ny = min(1.0, max(0.0, ny))
        return NormalizedPoint(x=nx, y=ny)


class Detection(BaseModel):
    """Single object detection emitted by the YOLO detector."""

    label: str
    canonical_label: str
    confidence: float = Field(..., ge=0.0, le=1.0)
    bbox: BoundingBox


class PpeStatus(str, Enum):
    COMPLIANT = "COMPLIANT"
    VIOLATION = "VIOLATION"
    UNCERTAIN = "UNCERTAIN"


class PpeItemDecision(BaseModel):
    """Decision for a single PPE category (helmet or vest) for one person."""

    status: PpeStatus
    reason: str
    model_score: float | None = Field(default=None, ge=0.0, le=1.0)
    model_score_subject: str | None = None


class PersonAssessment(BaseModel):
    """Complete per-person PPE and danger zone evaluation on a frame."""

    track_id: str
    bbox: BoundingBox
    helmet: PpeItemDecision
    vest: PpeItemDecision
    violated_zone_ids: list[UUID] = Field(default_factory=list)


ViolationTypeLiteral = Literal["NoHelmet", "NoVest", "DangerZoneEntry"]


class ViolationEventRecord(BaseModel):
    """Deduplicated violation event ready for Phase 2 backend ingestion."""

    event_id: UUID
    camera_id: UUID
    danger_zone_id: UUID | None = None
    track_id: str
    violation_type: ViolationTypeLiteral
    occurred_at_utc: datetime
    model_score: float | None = Field(default=None, ge=0.0, le=1.0)
    model_score_subject: str | None = None
    evidence_jpeg: bytes


class CameraStartRequest(BaseModel):
    """Request payload to start a camera analysis worker."""

    source_type: Literal["video_file", "webcam", "rtsp", "synthetic"]
    source_uri: str = Field(..., min_length=1)
    camera_api_key: str | None = Field(default=None, min_length=1)
    zones: list[DangerZoneConfig] = Field(default_factory=list)
    fps_override: float | None = Field(default=None, gt=0.0)
    loop_video: bool = False


class CameraStatusResponse(BaseModel):
    """Public camera worker status (with masked source URI)."""

    camera_id: UUID
    source_type: str
    source_uri: str
    running: bool
    connection_state: Literal["idle", "connected", "reconnecting", "disconnected", "stopped"] = "idle"
    reconnect_attempts: int = 0
    frames_processed: int
    events_generated: int
    events_delivered: int
    events_pending: int
    events_permanently_rejected: int
    active_zones: int
    last_error: str | None = None
