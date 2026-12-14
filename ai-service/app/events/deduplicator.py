from __future__ import annotations

from dataclasses import dataclass
from datetime import datetime, timezone
from uuid import UUID, uuid4

from app.models import ViolationEventRecord, ViolationTypeLiteral


EpisodeKey = tuple[UUID, str, ViolationTypeLiteral, UUID | None]


@dataclass(frozen=True)
class ViolationObservation:
    """Raw violation condition observed on a single frame for one tracked person."""

    camera_id: UUID
    track_id: str
    violation_type: ViolationTypeLiteral
    danger_zone_id: UUID | None = None
    model_score: float | None = None
    model_score_subject: str | None = None


@dataclass
class _ActiveEpisode:
    event_id: UUID
    first_seen_seconds: float
    last_seen_seconds: float


class ViolationDeduplicator:
    """
    Stateful episode-based violation deduplicator keyed by
    (camera_id, track_id, violation_type, danger_zone_id).

    Uses an explicit monotonic video/stream `timeline_seconds` clock rather than
    wall-clock time so offline video processing and tests are 100% deterministic.
    """

    def __init__(self, grace_period_seconds: float = 3.0) -> None:
        if grace_period_seconds < 0.0:
            raise ValueError("grace_period_seconds must be >= 0.0")
        self._grace_period_seconds = grace_period_seconds
        self._episodes: dict[EpisodeKey, _ActiveEpisode] = {}

    @property
    def grace_period_seconds(self) -> float:
        return self._grace_period_seconds

    @property
    def active_episode_count(self) -> int:
        return len(self._episodes)

    def reset(self) -> None:
        self._episodes.clear()

    def prune_expired(self, timeline_seconds: float) -> None:
        """Close episodes whose absence has strictly exceeded grace_period_seconds."""
        expired = [
            key
            for key, ep in self._episodes.items()
            if (timeline_seconds - ep.last_seen_seconds) > self._grace_period_seconds
        ]
        for key in expired:
            del self._episodes[key]

    def process_observations(
        self,
        observations: list[ViolationObservation],
        timeline_seconds: float,
        occurred_at_utc: datetime,
        evidence_jpeg: bytes,
    ) -> list[ViolationEventRecord]:
        """
        Process all violation observations for a single frame at `timeline_seconds`
        and return only newly opened episode events.
        """
        self.prune_expired(timeline_seconds)

        utc_ts = (
            occurred_at_utc.replace(tzinfo=timezone.utc)
            if occurred_at_utc.tzinfo is None
            else occurred_at_utc.astimezone(timezone.utc)
        )

        emitted: list[ViolationEventRecord] = []
        seen_in_frame: set[EpisodeKey] = set()

        for obs in observations:
            key: EpisodeKey = (
                obs.camera_id,
                obs.track_id,
                obs.violation_type,
                obs.danger_zone_id,
            )
            if key in seen_in_frame:
                continue
            seen_in_frame.add(key)

            existing = self._episodes.get(key)
            if existing is not None:
                # Continuing episode (either continuous or returned within grace period)
                existing.last_seen_seconds = timeline_seconds
                continue

            # Start a brand new episode and emit 1 ViolationEventRecord
            event_id = uuid4()
            self._episodes[key] = _ActiveEpisode(
                event_id=event_id,
                first_seen_seconds=timeline_seconds,
                last_seen_seconds=timeline_seconds,
            )

            # Enforce Phase 2 contract: DangerZoneEntry never carries modelScore/Subject
            if obs.violation_type == "DangerZoneEntry":
                model_score = None
                model_score_subject = None
            else:
                model_score = obs.model_score
                model_score_subject = obs.model_score_subject

            emitted.append(
                ViolationEventRecord(
                    event_id=event_id,
                    camera_id=obs.camera_id,
                    danger_zone_id=obs.danger_zone_id,
                    track_id=obs.track_id,
                    violation_type=obs.violation_type,
                    occurred_at_utc=utc_ts,
                    model_score=model_score,
                    model_score_subject=model_score_subject,
                    evidence_jpeg=evidence_jpeg,
                )
            )

        return emitted
