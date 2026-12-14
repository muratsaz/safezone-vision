from datetime import datetime, timedelta, timezone
from uuid import uuid4

from app.events.deduplicator import ViolationDeduplicator, ViolationObservation


FAKE_JPEG = b"\xff\xd8\xff\xe0" + b"\x00" * 32


def test_25_second_continuous_stay_emits_exactly_one_event():
    dedup = ViolationDeduplicator(grace_period_seconds=3.0)
    camera_id = uuid4()
    zone_id = uuid4()
    start = datetime(2026, 12, 14, 10, 0, 0, tzinfo=timezone.utc)

    emitted_all = []
    # 25 seconds at 10 fps = 251 frames, using explicit video timeline (not wall clock)
    for frame_idx in range(251):
        t = frame_idx / 10.0
        obs = [
            ViolationObservation(
                camera_id=camera_id,
                track_id="track-1",
                violation_type="DangerZoneEntry",
                danger_zone_id=zone_id,
            )
        ]
        emitted_all.extend(
            dedup.process_observations(
                observations=obs,
                timeline_seconds=t,
                occurred_at_utc=start + timedelta(seconds=t),
                evidence_jpeg=FAKE_JPEG,
            )
        )

    assert len(emitted_all) == 1
    assert emitted_all[0].track_id == "track-1"
    assert emitted_all[0].violation_type == "DangerZoneEntry"
    assert emitted_all[0].danger_zone_id == zone_id
    assert emitted_all[0].model_score is None
    assert emitted_all[0].model_score_subject is None
    assert emitted_all[0].occurred_at_utc == start


def test_second_person_entering_emits_second_event():
    dedup = ViolationDeduplicator(grace_period_seconds=3.0)
    camera_id = uuid4()
    zone_id = uuid4()
    start = datetime(2026, 12, 14, 10, 0, 0, tzinfo=timezone.utc)

    events = []
    # t=0.0..4.0s: track-1 stays continuously inside the danger zone
    for sec in range(5):
        t = float(sec)
        events.extend(
            dedup.process_observations(
                [ViolationObservation(camera_id, "track-1", "DangerZoneEntry", zone_id)],
                timeline_seconds=t,
                occurred_at_utc=start + timedelta(seconds=t),
                evidence_jpeg=FAKE_JPEG,
            )
        )
    # t=5.0s: track-1 still inside, track-2 enters simultaneously
    events.extend(
        dedup.process_observations(
            [
                ViolationObservation(camera_id, "track-1", "DangerZoneEntry", zone_id),
                ViolationObservation(camera_id, "track-2", "DangerZoneEntry", zone_id),
            ],
            timeline_seconds=5.0,
            occurred_at_utc=start + timedelta(seconds=5.0),
            evidence_jpeg=FAKE_JPEG,
        )
    )

    assert len(events) == 2
    assert {e.track_id for e in events} == {"track-1", "track-2"}
    assert events[0].event_id != events[1].event_id


def test_brief_tracking_gap_within_grace_period_stays_same_episode():
    dedup = ViolationDeduplicator(grace_period_seconds=3.0)
    camera_id = uuid4()
    zone_id = uuid4()
    start = datetime(2026, 12, 14, 10, 0, 0, tzinfo=timezone.utc)

    obs = [ViolationObservation(camera_id, "track-1", "DangerZoneEntry", zone_id)]

    # t=0.0 -> enters
    e1 = dedup.process_observations(obs, 0.0, start, FAKE_JPEG)
    assert len(e1) == 1

    # t=1.0, t=2.0 -> brief tracking loss (no observations)
    assert dedup.process_observations([], 1.0, start + timedelta(seconds=1.0), FAKE_JPEG) == []
    assert dedup.process_observations([], 2.0, start + timedelta(seconds=2.0), FAKE_JPEG) == []

    # t=2.5 -> returns within 3.0s grace period -> NO new event
    e2 = dedup.process_observations(obs, 2.5, start + timedelta(seconds=2.5), FAKE_JPEG)
    assert e2 == []


def test_gap_exceeding_grace_period_opens_new_episode_with_new_event_id():
    dedup = ViolationDeduplicator(grace_period_seconds=3.0)
    camera_id = uuid4()
    zone_id = uuid4()
    start = datetime(2026, 12, 14, 10, 0, 0, tzinfo=timezone.utc)

    obs = [ViolationObservation(camera_id, "track-1", "DangerZoneEntry", zone_id)]

    e1 = dedup.process_observations(obs, 0.0, start, FAKE_JPEG)
    assert len(e1) == 1

    # Absence for 3.5 seconds (> 3.0s grace period)
    assert dedup.process_observations([], 3.5, start + timedelta(seconds=3.5), FAKE_JPEG) == []
    assert dedup.active_episode_count == 0

    # Re-entry at t=4.0 -> new episode with new eventId
    e2 = dedup.process_observations(obs, 4.0, start + timedelta(seconds=4.0), FAKE_JPEG)
    assert len(e2) == 1
    assert e2[0].event_id != e1[0].event_id
    assert e2[0].occurred_at_utc == start + timedelta(seconds=4.0)
