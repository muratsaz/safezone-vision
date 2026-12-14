from __future__ import annotations

import cv2
import numpy as np

from app.models import DangerZoneConfig, PersonAssessment, PpeStatus


_STATUS_SHORT = {
    PpeStatus.COMPLIANT: "OK",
    PpeStatus.VIOLATION: "VIOLATION",
    PpeStatus.UNCERTAIN: "UNCERTAIN",
}


def annotate_frame(
    frame: np.ndarray,
    zones: list[DangerZoneConfig],
    assessments: list[PersonAssessment],
) -> np.ndarray:
    """
    Draw danger zone polygons, person bounding boxes, track IDs, PPE statuses,
    and bottom-center ground points on a copy of the frame.
    """
    annotated = frame.copy()
    frame_h, frame_w = annotated.shape[:2]

    # 1. Draw active danger zones with translucent red/amber fill
    overlay = annotated.copy()
    for zone in zones:
        if not zone.is_active or len(zone.polygon) < 3:
            continue
        pts = np.array(
            [[int(round(p.x * frame_w)), int(round(p.y * frame_h))] for p in zone.polygon],
            dtype=np.int32,
        )
        cv2.fillPoly(overlay, [pts], color=(0, 60, 220))
        cv2.polylines(annotated, [pts], isClosed=True, color=(0, 140, 255), thickness=2)

        label_pt = (int(pts[0][0]) + 4, max(18, int(pts[0][1]) + 18))
        cv2.putText(
            annotated,
            zone.name,
            label_pt,
            cv2.FONT_HERSHEY_SIMPLEX,
            0.55,
            (0, 200, 255),
            2,
            cv2.LINE_AA,
        )

    cv2.addWeighted(overlay, 0.25, annotated, 0.75, 0.0, dst=annotated)

    # 2. Draw person bounding boxes, ground points, and PPE labels
    for person in assessments:
        has_violation = (
            person.helmet.status == PpeStatus.VIOLATION
            or person.vest.status == PpeStatus.VIOLATION
            or len(person.violated_zone_ids) > 0
        )
        has_uncertain = (
            person.helmet.status == PpeStatus.UNCERTAIN
            or person.vest.status == PpeStatus.UNCERTAIN
        )

        if has_violation:
            box_color = (0, 0, 255)  # Red (BGR)
        elif has_uncertain:
            box_color = (0, 200, 255)  # Amber (BGR)
        else:
            box_color = (0, 200, 0)  # Green (BGR)

        x1 = int(round(person.bbox.x1))
        y1 = int(round(person.bbox.y1))
        x2 = int(round(person.bbox.x2))
        y2 = int(round(person.bbox.y2))

        cv2.rectangle(annotated, (x1, y1), (x2, y2), box_color, 2)

        # Bottom-center ground point
        gx = int(round((person.bbox.x1 + person.bbox.x2) / 2.0))
        gy = int(round(person.bbox.y2))
        cv2.circle(annotated, (gx, gy), 5, (255, 255, 0), -1)

        label_line1 = f"{person.track_id}"
        if person.violated_zone_ids:
            label_line1 += " [DANGER ZONE]"
        label_line2 = (
            f"Helmet: {_STATUS_SHORT[person.helmet.status]} | "
            f"Vest: {_STATUS_SHORT[person.vest.status]}"
        )

        text_y1 = max(16, y1 - 22)
        text_y2 = max(32, y1 - 6)
        cv2.putText(
            annotated,
            label_line1,
            (max(4, x1), text_y1),
            cv2.FONT_HERSHEY_SIMPLEX,
            0.5,
            box_color,
            2,
            cv2.LINE_AA,
        )
        cv2.putText(
            annotated,
            label_line2,
            (max(4, x1), text_y2),
            cv2.FONT_HERSHEY_SIMPLEX,
            0.45,
            (255, 255, 255),
            1,
            cv2.LINE_AA,
        )

    return annotated


def encode_jpeg(frame: np.ndarray, quality: int = 85) -> bytes:
    """Encode a BGR OpenCV frame to valid JPEG bytes (starts with FF D8 FF)."""
    ok, buf = cv2.imencode(".jpg", frame, [int(cv2.IMWRITE_JPEG_QUALITY), int(quality)])
    if not ok:
        raise RuntimeError("Failed to encode frame to JPEG.")
    return buf.tobytes()
