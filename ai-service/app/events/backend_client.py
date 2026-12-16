from __future__ import annotations

import asyncio
import json
import logging
from dataclasses import dataclass, field
from datetime import datetime, timezone
from pathlib import Path
from uuid import UUID

import httpx

from app.models import ViolationEventRecord

logger = logging.getLogger(__name__)

PERMANENT_REJECTION_STATUS_CODES = frozenset({400, 401, 403, 404, 409, 422})
RETRYABLE_4XX_STATUS_CODES = frozenset({408, 429})


def format_utc_iso8601(dt: datetime) -> str:
    """Format a datetime as an ISO-8601 UTC timestamp with trailing 'Z'."""
    utc = dt.replace(tzinfo=timezone.utc) if dt.tzinfo is None else dt.astimezone(timezone.utc)
    return utc.strftime("%Y-%m-%dT%H:%M:%S.%fZ")


@dataclass(frozen=True)
class DeliveryResult:
    delivered: bool
    status_code: int | None
    attempts: int
    spooled: bool = False
    permanently_rejected: bool = False
    error: str | None = None


@dataclass(frozen=True)
class PermanentRejectionRecord:
    event_id: UUID
    camera_id: UUID
    violation_type: str
    status_code: int
    reason: str
    rejected_at_utc: datetime

    def to_api_dict(self) -> dict[str, object]:
        return {
            "eventId": str(self.event_id),
            "cameraId": str(self.camera_id),
            "violationType": self.violation_type,
            "statusCode": self.status_code,
            "reason": self.reason,
            "rejectedAtUtc": format_utc_iso8601(self.rejected_at_utc),
        }


@dataclass(frozen=True)
class SpoolReplayResult:
    delivered_count: int = 0
    delivered_by_camera: dict[UUID, int] = field(default_factory=dict)
    permanently_rejected_count: int = 0
    permanently_rejected_by_camera: dict[UUID, int] = field(default_factory=dict)
    remaining_pending_count: int = 0


def _is_permanent_rejection(status_code: int) -> bool:
    if status_code in PERMANENT_REJECTION_STATUS_CODES:
        return True
    if 400 <= status_code < 500 and status_code not in RETRYABLE_4XX_STATUS_CODES:
        return True
    return False


class BackendIngestClient:
    """
    Async HTTP client for Phase 2 backend's `POST /api/ingest/violations`.

    Guarantees:
    - Uses `X-API-Key` header per camera.
    - Sends exact `multipart/form-data` contract (omits `modelScore`/`modelScoreSubject`
      for `DangerZoneEntry`; omits `dangerZoneId` when None).
    - Retries on `httpx.TransportError`, `5xx`, `408`, and `429` with exponential backoff
      using the EXACT SAME `eventId`.
    - Treats both `201 Created` and `200 OK` (idempotent replay) as delivered.
    - Distinguishes permanent `4xx` rejections (`400`, `401`, `403`, `404`, `409`, `422`)
      from transient failures and records permanent rejections under `spool_dir/rejected/`.
    - Spools transiently failed events to `spool_dir/` for later replay with the exact same `eventId`.
    """

    def __init__(
        self,
        backend_base_url: str,
        timeout_seconds: float = 10.0,
        max_retry_attempts: int = 4,
        backoff_base_seconds: float = 0.25,
        spool_dir: Path | None = None,
        transport: httpx.AsyncBaseTransport | None = None,
    ) -> None:
        self._base_url = backend_base_url.rstrip("/")
        self._timeout_seconds = timeout_seconds
        self._max_retry_attempts = max(1, max_retry_attempts)
        self._backoff_base_seconds = max(0.0, backoff_base_seconds)
        self._spool_dir = spool_dir
        self._transport = transport
        self._replay_lock = asyncio.Lock()

    @property
    def spool_dir(self) -> Path | None:
        return self._spool_dir

    def _rejected_dir(self) -> Path | None:
        if self._spool_dir is None:
            return None
        return self._spool_dir / "rejected"

    def _build_multipart(
        self, event: ViolationEventRecord
    ) -> tuple[dict[str, str], dict[str, tuple[str, bytes, str]]]:
        data: dict[str, str] = {
            "eventId": str(event.event_id),
            "cameraId": str(event.camera_id),
            "trackId": event.track_id,
            "violationType": event.violation_type,
            "occurredAtUtc": format_utc_iso8601(event.occurred_at_utc),
        }

        if event.danger_zone_id is not None:
            data["dangerZoneId"] = str(event.danger_zone_id)

        if event.violation_type != "DangerZoneEntry":
            if event.model_score is not None:
                # Invariant '.' decimal separator
                data["modelScore"] = f"{float(event.model_score):.6f}"
            if event.model_score_subject is not None:
                subject = event.model_score_subject.strip()
                if subject:
                    data["modelScoreSubject"] = subject

        files = {
            "evidenceImage": ("evidence.jpg", event.evidence_jpeg, "image/jpeg"),
        }
        return data, files

    @staticmethod
    def _extract_rejection_reason(response: httpx.Response) -> str:
        fallback = f"Backend rejected event with HTTP {response.status_code}"
        try:
            body_text = response.text.strip()
        except Exception:
            return fallback
        if not body_text:
            return fallback
        return body_text[:500]

    async def send_violation(
        self,
        event: ViolationEventRecord,
        camera_api_key: str,
        spool_on_failure: bool = True,
        record_permanent_rejection: bool = True,
    ) -> DeliveryResult:
        url = f"{self._base_url}/api/ingest/violations"
        headers = {"X-API-Key": camera_api_key}
        data, files = self._build_multipart(event)

        last_status: int | None = None
        last_error: str | None = None

        async with httpx.AsyncClient(
            timeout=self._timeout_seconds,
            transport=self._transport,
        ) as client:
            for attempt in range(1, self._max_retry_attempts + 1):
                try:
                    response = await client.post(
                        url,
                        headers=headers,
                        data=data,
                        files=files,
                    )
                    last_status = response.status_code

                    if response.status_code in (200, 201):
                        return DeliveryResult(
                            delivered=True,
                            status_code=response.status_code,
                            attempts=attempt,
                        )

                    if _is_permanent_rejection(response.status_code):
                        reason = self._extract_rejection_reason(response)
                        last_error = f"Backend permanently rejected event with HTTP {response.status_code}: {reason}"
                        logger.error(
                            "Ingest permanently rejected HTTP %s for event %s",
                            response.status_code,
                            event.event_id,
                        )
                        if record_permanent_rejection and self._spool_dir is not None:
                            self._write_permanent_rejection(
                                event_id=event.event_id,
                                camera_id=event.camera_id,
                                violation_type=event.violation_type,
                                status_code=response.status_code,
                                reason=reason,
                            )
                        return DeliveryResult(
                            delivered=False,
                            status_code=response.status_code,
                            attempts=attempt,
                            spooled=False,
                            permanently_rejected=True,
                            error=last_error,
                        )

                    # Retryable 5xx / 408 / 429
                    last_error = f"Backend returned HTTP {response.status_code}"
                    logger.warning(
                        "Ingest retryable %s for event %s (attempt %d/%d)",
                        response.status_code,
                        event.event_id,
                        attempt,
                        self._max_retry_attempts,
                    )
                except httpx.TransportError as exc:
                    last_status = None
                    last_error = f"{type(exc).__name__}: {exc}"
                    logger.warning(
                        "Ingest transport error for event %s (attempt %d/%d): %s",
                        event.event_id,
                        attempt,
                        self._max_retry_attempts,
                        last_error,
                    )

                if attempt < self._max_retry_attempts and self._backoff_base_seconds > 0:
                    delay = self._backoff_base_seconds * (2 ** (attempt - 1))
                    await asyncio.sleep(delay)

        spooled = False
        if spool_on_failure and self._spool_dir is not None:
            self._write_to_spool(event)
            spooled = True

        return DeliveryResult(
            delivered=False,
            status_code=last_status,
            attempts=self._max_retry_attempts,
            spooled=spooled,
            permanently_rejected=False,
            error=last_error,
        )

    def spool_event(self, event: ViolationEventRecord) -> bool:
        """Persist an undelivered event to the local spool directory for later replay."""
        if self._spool_dir is None:
            return False
        self._write_to_spool(event)
        return True

    def _write_to_spool(self, event: ViolationEventRecord) -> None:
        assert self._spool_dir is not None
        self._spool_dir.mkdir(parents=True, exist_ok=True)
        meta_path = self._spool_dir / f"{event.event_id}.json"
        img_path = self._spool_dir / f"{event.event_id}.jpg"
        tmp_meta_path = self._spool_dir / f"{event.event_id}.json.tmp"

        metadata = {
            "event_id": str(event.event_id),
            "camera_id": str(event.camera_id),
            "danger_zone_id": str(event.danger_zone_id) if event.danger_zone_id else None,
            "track_id": event.track_id,
            "violation_type": event.violation_type,
            "occurred_at_utc": format_utc_iso8601(event.occurred_at_utc),
            "model_score": event.model_score,
            "model_score_subject": event.model_score_subject,
        }
        img_path.write_bytes(event.evidence_jpeg)
        tmp_meta_path.write_text(json.dumps(metadata, indent=2), encoding="utf-8")
        tmp_meta_path.replace(meta_path)

    def _write_permanent_rejection(
        self,
        event_id: UUID,
        camera_id: UUID,
        violation_type: str,
        status_code: int,
        reason: str,
    ) -> None:
        rejected_dir = self._rejected_dir()
        if rejected_dir is None:
            return
        rejected_dir.mkdir(parents=True, exist_ok=True)
        rejected_path = rejected_dir / f"{event_id}.json"
        tmp_path = rejected_dir / f"{event_id}.json.tmp"
        payload = {
            "event_id": str(event_id),
            "camera_id": str(camera_id),
            "violation_type": violation_type,
            "status_code": status_code,
            "reason": reason,
            "rejected_at_utc": format_utc_iso8601(datetime.now(timezone.utc)),
        }
        tmp_path.write_text(json.dumps(payload, indent=2), encoding="utf-8")
        tmp_path.replace(rejected_path)

    def pending_count(self, camera_id: UUID | None = None) -> int:
        """Return the number of pending spooled events (optionally filtered by camera_id)."""
        if self._spool_dir is None or not self._spool_dir.exists():
            return 0

        count = 0
        for meta_path in self._spool_dir.glob("*.json"):
            if not meta_path.with_suffix(".jpg").exists():
                continue
            if camera_id is None:
                count += 1
                continue
            try:
                raw = json.loads(meta_path.read_text(encoding="utf-8"))
                if UUID(raw["camera_id"]) == camera_id:
                    count += 1
            except Exception:
                logger.warning("Skipping unreadable spool metadata file: %s", meta_path.name)
        return count

    def permanent_rejections(self, camera_id: UUID | None = None) -> list[PermanentRejectionRecord]:
        """Return permanently rejected event records (optionally filtered by camera_id)."""
        rejected_dir = self._rejected_dir()
        if rejected_dir is None or not rejected_dir.exists():
            return []

        records: list[PermanentRejectionRecord] = []
        for path in sorted(rejected_dir.glob("*.json")):
            try:
                raw = json.loads(path.read_text(encoding="utf-8"))
                rec = PermanentRejectionRecord(
                    event_id=UUID(raw["event_id"]),
                    camera_id=UUID(raw["camera_id"]),
                    violation_type=str(raw["violation_type"]),
                    status_code=int(raw["status_code"]),
                    reason=str(raw["reason"]),
                    rejected_at_utc=datetime.fromisoformat(
                        str(raw["rejected_at_utc"]).replace("Z", "+00:00")
                    ),
                )
            except Exception:
                logger.warning("Skipping unreadable permanent rejection file: %s", path.name)
                continue

            if camera_id is None or rec.camera_id == camera_id:
                records.append(rec)

        records.sort(key=lambda r: r.rejected_at_utc)
        return records

    async def replay_spooled(self, camera_api_keys: dict[UUID, str]) -> SpoolReplayResult:
        """
        Replay pending spooled events using their original eventId and JPEG bytes.

        Serialized with an asyncio.Lock so concurrent replay triggers never double-send.
        Permanent 4xx rejections are moved to `spool_dir/rejected/{event_id}.json` and
        removed from pending spool so they are never retried endlessly.
        """
        async with self._replay_lock:
            if self._spool_dir is None or not self._spool_dir.exists():
                return SpoolReplayResult()

            delivered_count = 0
            delivered_by_camera: dict[UUID, int] = {}
            permanently_rejected_count = 0
            permanently_rejected_by_camera: dict[UUID, int] = {}

            for meta_path in sorted(self._spool_dir.glob("*.json")):
                img_path = meta_path.with_suffix(".jpg")
                if not img_path.exists():
                    continue

                try:
                    raw = json.loads(meta_path.read_text(encoding="utf-8"))
                    camera_id = UUID(raw["camera_id"])
                except Exception:
                    logger.warning("Skipping malformed spool file: %s", meta_path.name)
                    continue

                api_key = camera_api_keys.get(camera_id)
                if not api_key:
                    continue

                record = ViolationEventRecord(
                    event_id=UUID(raw["event_id"]),
                    camera_id=camera_id,
                    danger_zone_id=UUID(raw["danger_zone_id"]) if raw.get("danger_zone_id") else None,
                    track_id=raw["track_id"],
                    violation_type=raw["violation_type"],
                    occurred_at_utc=datetime.fromisoformat(raw["occurred_at_utc"].replace("Z", "+00:00")),
                    model_score=raw.get("model_score"),
                    model_score_subject=raw.get("model_score_subject"),
                    evidence_jpeg=img_path.read_bytes(),
                )

                result = await self.send_violation(
                    record,
                    api_key,
                    spool_on_failure=False,
                    record_permanent_rejection=False,
                )
                if result.delivered:
                    meta_path.unlink(missing_ok=True)
                    img_path.unlink(missing_ok=True)
                    delivered_count += 1
                    delivered_by_camera[camera_id] = delivered_by_camera.get(camera_id, 0) + 1
                elif result.permanently_rejected:
                    self._write_permanent_rejection(
                        event_id=record.event_id,
                        camera_id=record.camera_id,
                        violation_type=record.violation_type,
                        status_code=result.status_code or 400,
                        reason=result.error or f"HTTP {result.status_code}",
                    )
                    meta_path.unlink(missing_ok=True)
                    img_path.unlink(missing_ok=True)
                    permanently_rejected_count += 1
                    permanently_rejected_by_camera[camera_id] = (
                        permanently_rejected_by_camera.get(camera_id, 0) + 1
                    )

            return SpoolReplayResult(
                delivered_count=delivered_count,
                delivered_by_camera=delivered_by_camera,
                permanently_rejected_count=permanently_rejected_count,
                permanently_rejected_by_camera=permanently_rejected_by_camera,
                remaining_pending_count=self.pending_count(),
            )
