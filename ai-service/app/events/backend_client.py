from __future__ import annotations

import asyncio
import json
import logging
from dataclasses import dataclass
from datetime import datetime, timezone
from pathlib import Path
from uuid import UUID

import httpx

from app.models import ViolationEventRecord

logger = logging.getLogger(__name__)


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
    error: str | None = None


class BackendIngestClient:
    """
    Async HTTP client for Phase 2 backend's `POST /api/ingest/violations`.

    Guarantees:
    - Uses `X-API-Key` header per camera.
    - Sends exact `multipart/form-data` contract (omits `modelScore`/`modelScoreSubject`
      for `DangerZoneEntry`; omits `dangerZoneId` when None).
    - Retries on `httpx.TransportError` and `5xx` with exponential backoff using the
      EXACT SAME `eventId`.
    - Treats both `201 Created` and `200 OK` (idempotent replay) as delivered.
    - Optionally spools undelivered events to local disk for later replay with the same `eventId`.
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

    async def send_violation(
        self,
        event: ViolationEventRecord,
        camera_api_key: str,
        spool_on_failure: bool = True,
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

                    if 500 <= response.status_code < 600:
                        last_error = f"Backend returned HTTP {response.status_code}"
                        logger.warning(
                            "Ingest retryable %s for event %s (attempt %d/%d)",
                            response.status_code,
                            event.event_id,
                            attempt,
                            self._max_retry_attempts,
                        )
                    else:
                        # 4xx client/validation/auth error -> do not retry
                        last_error = f"Backend rejected event with HTTP {response.status_code}"
                        logger.error(
                            "Ingest non-retryable HTTP %s for event %s",
                            response.status_code,
                            event.event_id,
                        )
                        return DeliveryResult(
                            delivered=False,
                            status_code=response.status_code,
                            attempts=attempt,
                            error=last_error,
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
            error=last_error,
        )

    def _write_to_spool(self, event: ViolationEventRecord) -> None:
        assert self._spool_dir is not None
        self._spool_dir.mkdir(parents=True, exist_ok=True)
        meta_path = self._spool_dir / f"{event.event_id}.json"
        img_path = self._spool_dir / f"{event.event_id}.jpg"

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
        meta_path.write_text(json.dumps(metadata, indent=2), encoding="utf-8")

    async def replay_spooled(self, camera_api_keys: dict[UUID, str]) -> int:
        """Replay spooled events using their original eventId; returns count delivered."""
        if self._spool_dir is None or not self._spool_dir.exists():
            return 0

        delivered_count = 0
        for meta_path in sorted(self._spool_dir.glob("*.json")):
            img_path = meta_path.with_suffix(".jpg")
            if not img_path.exists():
                continue

            raw = json.loads(meta_path.read_text(encoding="utf-8"))
            camera_id = UUID(raw["camera_id"])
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

            result = await self.send_violation(record, api_key, spool_on_failure=False)
            if result.delivered:
                meta_path.unlink(missing_ok=True)
                img_path.unlink(missing_ok=True)
                delivered_count += 1

        return delivered_count
