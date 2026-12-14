from __future__ import annotations

from dataclasses import dataclass

from app.models import BoundingBox


def compute_iou(a: BoundingBox, b: BoundingBox) -> float:
    """Compute Intersection-over-Union between two pixel bounding boxes."""
    ix1 = max(a.x1, b.x1)
    iy1 = max(a.y1, b.y1)
    ix2 = min(a.x2, b.x2)
    iy2 = min(a.y2, b.y2)

    inter_w = max(0.0, ix2 - ix1)
    inter_h = max(0.0, iy2 - iy1)
    inter_area = inter_w * inter_h
    if inter_area <= 0.0:
        return 0.0

    union_area = a.area + b.area - inter_area
    if union_area <= 0.0:
        return 0.0
    return inter_area / union_area


@dataclass
class _TrackState:
    track_id: str
    bbox: BoundingBox
    missed_frames: int = 0


@dataclass(frozen=True)
class TrackedPerson:
    track_id: str
    bbox: BoundingBox


class PersonTracker:
    """Deterministic greedy IoU multi-object tracker for persons."""

    def __init__(
        self,
        iou_threshold: float = 0.3,
        max_missed_frames: int = 15,
    ) -> None:
        self._iou_threshold = iou_threshold
        self._max_missed_frames = max_missed_frames
        self._next_id = 1
        self._tracks: dict[str, _TrackState] = {}

    def reset(self) -> None:
        self._next_id = 1
        self._tracks.clear()

    def update(self, person_bboxes: list[BoundingBox]) -> list[TrackedPerson]:
        """Match incoming person detections to existing tracks and return active tracked persons."""
        if not self._tracks:
            results: list[TrackedPerson] = []
            for bbox in person_bboxes:
                tid = self._allocate_id()
                self._tracks[tid] = _TrackState(track_id=tid, bbox=bbox, missed_frames=0)
                results.append(TrackedPerson(track_id=tid, bbox=bbox))
            return results

        # Compute all candidate (iou, track_id, det_index) pairs deterministically
        candidates: list[tuple[float, str, int]] = []
        for tid in sorted(self._tracks.keys()):
            track = self._tracks[tid]
            for det_idx, bbox in enumerate(person_bboxes):
                iou = compute_iou(track.bbox, bbox)
                if iou >= self._iou_threshold:
                    candidates.append((iou, tid, det_idx))

        # Sort highest IoU first; break ties deterministically by track_id then det_idx
        candidates.sort(key=lambda item: (-item[0], item[1], item[2]))

        matched_tracks: set[str] = set()
        matched_dets: set[int] = set()
        results: list[TrackedPerson] = []

        for _iou, tid, det_idx in candidates:
            if tid in matched_tracks or det_idx in matched_dets:
                continue
            matched_tracks.add(tid)
            matched_dets.add(det_idx)
            bbox = person_bboxes[det_idx]
            self._tracks[tid].bbox = bbox
            self._tracks[tid].missed_frames = 0
            results.append(TrackedPerson(track_id=tid, bbox=bbox))

        # Age unmatched tracks and prune expired ones
        expired_ids: list[str] = []
        for tid, state in self._tracks.items():
            if tid not in matched_tracks:
                state.missed_frames += 1
                if state.missed_frames > self._max_missed_frames:
                    expired_ids.append(tid)
        for tid in expired_ids:
            del self._tracks[tid]

        # Create new tracks for unmatched detections
        for det_idx, bbox in enumerate(person_bboxes):
            if det_idx not in matched_dets:
                tid = self._allocate_id()
                self._tracks[tid] = _TrackState(track_id=tid, bbox=bbox, missed_frames=0)
                results.append(TrackedPerson(track_id=tid, bbox=bbox))

        # Sort output deterministically by track_id
        results.sort(key=lambda item: int(item.track_id.split("-")[1]))
        return results

    def _allocate_id(self) -> str:
        tid = f"track-{self._next_id}"
        self._next_id += 1
        return tid
