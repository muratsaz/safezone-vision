from __future__ import annotations

from app.models import (
    BoundingBox,
    Detection,
    PersonAssessment,
    PpeItemDecision,
    PpeStatus,
)
from app.vision.tracker import TrackedPerson


def _intersection_area(a: BoundingBox, b: BoundingBox) -> float:
    ix1 = max(a.x1, b.x1)
    iy1 = max(a.y1, b.y1)
    ix2 = min(a.x2, b.x2)
    iy2 = min(a.y2, b.y2)
    return max(0.0, ix2 - ix1) * max(0.0, iy2 - iy1)


def _contains_point(box: BoundingBox, x: float, y: float) -> bool:
    return box.x1 <= x <= box.x2 and box.y1 <= y <= box.y2


def _head_region(person: BoundingBox) -> BoundingBox:
    """Top 35% of the person bounding box."""
    return BoundingBox(
        x1=person.x1,
        y1=person.y1,
        x2=person.x2,
        y2=person.y1 + 0.35 * person.height,
    )


def _torso_region(person: BoundingBox) -> BoundingBox:
    """22% to 72% vertical span of the person bounding box."""
    return BoundingBox(
        x1=person.x1,
        y1=person.y1 + 0.22 * person.height,
        x2=person.x2,
        y2=person.y1 + 0.72 * person.height,
    )


class PersonPpeEvaluator:
    """
    Person-centric PPE decision engine.

    Core safety invariants:
    1. Evaluates each tracked person independently for Helmet (head) and Vest (torso).
    2. Clipped or too-small head/torso regions -> UNCERTAIN (never a false violation).
    3. Equipment overlapping multiple persons without a clear dominant owner -> UNCERTAIN.
    4. Missing positive AND missing negative detection alone -> UNCERTAIN (never a violation).
    5. Only an explicit negative class (`no_helmet` / `no_vest`) clearly owned by a visible
       region produces `VIOLATION` with `model_score` and `model_score_subject`.
    """

    def __init__(
        self,
        border_margin_px: float = 4.0,
        min_region_px: float = 16.0,
        min_overlap_ratio: float = 0.20,
        dominance_ratio: float = 1.8,
    ) -> None:
        self._border_margin_px = border_margin_px
        self._min_region_px = min_region_px
        self._min_overlap_ratio = min_overlap_ratio
        self._dominance_ratio = dominance_ratio

    def evaluate(
        self,
        tracked_persons: list[TrackedPerson],
        detections: list[Detection],
        frame_w: int,
        frame_h: int,
    ) -> list[PersonAssessment]:
        if not tracked_persons:
            return []

        head_regions = {p.track_id: _head_region(p.bbox) for p in tracked_persons}
        torso_regions = {p.track_id: _torso_region(p.bbox) for p in tracked_persons}

        helmet_dets = [d for d in detections if d.canonical_label in ("helmet", "no_helmet")]
        vest_dets = [d for d in detections if d.canonical_label in ("vest", "no_vest")]

        helmet_owned, helmet_ambiguous = self._assign_equipment(head_regions, helmet_dets)
        vest_owned, vest_ambiguous = self._assign_equipment(torso_regions, vest_dets)

        assessments: list[PersonAssessment] = []
        for person in tracked_persons:
            tid = person.track_id
            head_box = head_regions[tid]
            torso_box = torso_regions[tid]

            helmet_decision = self._decide_helmet(
                person_box=person.bbox,
                head_box=head_box,
                frame_w=frame_w,
                frame_h=frame_h,
                owned=helmet_owned[tid],
                is_ambiguous=tid in helmet_ambiguous,
            )
            vest_decision = self._decide_vest(
                person_box=person.bbox,
                torso_box=torso_box,
                frame_w=frame_w,
                frame_h=frame_h,
                owned=vest_owned[tid],
                is_ambiguous=tid in vest_ambiguous,
            )

            assessments.append(
                PersonAssessment(
                    track_id=tid,
                    bbox=person.bbox,
                    helmet=helmet_decision,
                    vest=vest_decision,
                    violated_zone_ids=[],
                )
            )
        return assessments

    def _assign_equipment(
        self,
        regions: dict[str, BoundingBox],
        equipment_dets: list[Detection],
    ) -> tuple[dict[str, list[Detection]], set[str]]:
        """
        Assign each equipment detection to a unique owner region or flag ambiguity.

        Returns:
            owned: mapping track_id -> clearly owned detections
            ambiguous_tracks: set of track_ids involved in an ambiguous equipment overlap
        """
        owned: dict[str, list[Detection]] = {tid: [] for tid in regions}
        ambiguous_tracks: set[str] = set()

        for det in equipment_dets:
            det_area = max(det.bbox.area, 1e-6)
            cx, cy = det.bbox.center

            candidates: list[tuple[float, str]] = []
            for tid, region in regions.items():
                inter = _intersection_area(det.bbox, region)
                overlap_ratio = inter / det_area
                center_inside = _contains_point(region, cx, cy)
                if overlap_ratio >= self._min_overlap_ratio or center_inside:
                    # Combine overlap ratio with a small tie-breaker if center is inside
                    score = overlap_ratio + (0.05 if center_inside else 0.0)
                    candidates.append((score, tid))

            if not candidates:
                continue

            if len(candidates) == 1:
                owned[candidates[0][1]].append(det)
                continue

            # Multiple persons overlap with this equipment item -> check for clear dominant owner
            candidates.sort(key=lambda item: (-item[0], item[1]))
            best_score, best_tid = candidates[0]
            second_score, _second_tid = candidates[1]

            if second_score > 0.0 and (best_score / second_score) >= self._dominance_ratio and best_score >= 0.55:
                owned[best_tid].append(det)
            else:
                for _score, tid in candidates:
                    ambiguous_tracks.add(tid)

        return owned, ambiguous_tracks

    def _decide_helmet(
        self,
        person_box: BoundingBox,
        head_box: BoundingBox,
        frame_w: int,
        frame_h: int,
        owned: list[Detection],
        is_ambiguous: bool,
    ) -> PpeItemDecision:
        # 1. Visibility check: top border clipping or too small head region
        if (
            person_box.y1 <= self._border_margin_px
            or head_box.height < self._min_region_px
            or head_box.width < self._min_region_px
            or person_box.x1 <= self._border_margin_px
            or person_box.x2 >= frame_w - self._border_margin_px
        ):
            return PpeItemDecision(
                status=PpeStatus.UNCERTAIN,
                reason="head_not_visible_or_clipped",
                model_score=None,
                model_score_subject=None,
            )

        # 2. Ambiguous ownership check
        if is_ambiguous:
            return PpeItemDecision(
                status=PpeStatus.UNCERTAIN,
                reason="ambiguous_equipment_ownership",
                model_score=None,
                model_score_subject=None,
            )

        positives = [d for d in owned if d.canonical_label == "helmet"]
        negatives = [d for d in owned if d.canonical_label == "no_helmet"]

        # 3. Conflicting detections on the same head -> UNCERTAIN
        if positives and negatives:
            return PpeItemDecision(
                status=PpeStatus.UNCERTAIN,
                reason="conflicting_head_detections",
                model_score=None,
                model_score_subject=None,
            )

        # 4. Positive helmet evidence -> COMPLIANT
        if positives:
            best = max(positives, key=lambda d: d.confidence)
            return PpeItemDecision(
                status=PpeStatus.COMPLIANT,
                reason="helmet_detected",
                model_score=best.confidence,
                model_score_subject=f"person_head_{best.label}",
            )

        # 5. Explicit negative evidence -> VIOLATION
        if negatives:
            best = max(negatives, key=lambda d: d.confidence)
            return PpeItemDecision(
                status=PpeStatus.VIOLATION,
                reason="explicit_no_helmet_detected",
                model_score=best.confidence,
                model_score_subject=f"person_head_{best.label}",
            )

        # 6. Missing detection alone is NEVER a violation -> UNCERTAIN
        return PpeItemDecision(
            status=PpeStatus.UNCERTAIN,
            reason="no_positive_or_negative_head_evidence",
            model_score=None,
            model_score_subject=None,
        )

    def _decide_vest(
        self,
        person_box: BoundingBox,
        torso_box: BoundingBox,
        frame_w: int,
        frame_h: int,
        owned: list[Detection],
        is_ambiguous: bool,
    ) -> PpeItemDecision:
        # 1. Visibility check: bottom/side border clipping or too small torso region
        if (
            person_box.y2 >= frame_h - self._border_margin_px
            or torso_box.y2 >= frame_h - self._border_margin_px
            or person_box.x1 <= self._border_margin_px
            or person_box.x2 >= frame_w - self._border_margin_px
            or torso_box.height < self._min_region_px
            or torso_box.width < self._min_region_px
        ):
            return PpeItemDecision(
                status=PpeStatus.UNCERTAIN,
                reason="torso_not_visible_or_clipped",
                model_score=None,
                model_score_subject=None,
            )

        # 2. Ambiguous ownership check
        if is_ambiguous:
            return PpeItemDecision(
                status=PpeStatus.UNCERTAIN,
                reason="ambiguous_equipment_ownership",
                model_score=None,
                model_score_subject=None,
            )

        positives = [d for d in owned if d.canonical_label == "vest"]
        negatives = [d for d in owned if d.canonical_label == "no_vest"]

        # 3. Conflicting detections on the same torso -> UNCERTAIN
        if positives and negatives:
            return PpeItemDecision(
                status=PpeStatus.UNCERTAIN,
                reason="conflicting_torso_detections",
                model_score=None,
                model_score_subject=None,
            )

        # 4. Positive vest evidence -> COMPLIANT
        if positives:
            best = max(positives, key=lambda d: d.confidence)
            return PpeItemDecision(
                status=PpeStatus.COMPLIANT,
                reason="vest_detected",
                model_score=best.confidence,
                model_score_subject=f"person_torso_{best.label}",
            )

        # 5. Explicit negative evidence -> VIOLATION
        if negatives:
            best = max(negatives, key=lambda d: d.confidence)
            return PpeItemDecision(
                status=PpeStatus.VIOLATION,
                reason="explicit_no_vest_detected",
                model_score=best.confidence,
                model_score_subject=f"person_torso_{best.label}",
            )

        # 6. Missing detection alone is NEVER a violation -> UNCERTAIN
        return PpeItemDecision(
            status=PpeStatus.UNCERTAIN,
            reason="no_positive_or_negative_torso_evidence",
            model_score=None,
            model_score_subject=None,
        )
