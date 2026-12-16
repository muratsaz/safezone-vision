from __future__ import annotations

import sys
from pathlib import Path

import cv2

AI_SERVICE_ROOT = Path(__file__).resolve().parent.parent
if str(AI_SERVICE_ROOT) not in sys.path:
    sys.path.insert(0, str(AI_SERVICE_ROOT))

from app.config import Settings
from app.vision.detector import YoloPpeDetector
from app.vision.ppe_evaluator import PersonPpeEvaluator
from app.vision.tracker import PersonTracker


def main() -> int:
    settings = Settings()
    weights_path = AI_SERVICE_ROOT / "weights" / "best.pt"
    fixtures_dir = AI_SERVICE_ROOT / "tests" / "fixtures" / "real_images"

    if not weights_path.exists():
        print(f"ERROR: Weights file not found at {weights_path}")
        return 1

    image_paths = sorted(fixtures_dir.glob("*.jpg"))
    if not image_paths:
        print(f"ERROR: No .jpg fixture images found in {fixtures_dir}")
        return 1

    detector = YoloPpeDetector(
        weights_path=weights_path,
        confidence_threshold=settings.confidence_threshold,
    )
    detector.load()
    evaluator = PersonPpeEvaluator()

    print(f"Loaded verified YOLO PPE model: {weights_path}")
    print(f"Confidence threshold (from Settings): {settings.confidence_threshold}")
    print(f"Classes: {detector.class_names}")
    print("=" * 80)

    for img_path in image_paths:
        frame = cv2.imread(str(img_path))
        if frame is None:
            print(f"ERROR: Could not read {img_path}")
            return 1

        frame_h, frame_w = frame.shape[:2]
        detections = detector.detect(frame, frame_index=0)
        tracker = PersonTracker()
        person_bboxes = [d.bbox for d in detections if d.canonical_label == "person"]
        tracked_persons = tracker.update(person_bboxes)
        assessments = evaluator.evaluate(tracked_persons, detections, frame_w, frame_h)

        print(f"\nIMAGE: {img_path.name} ({frame_w}x{frame_h})")
        print(f"Raw YOLO detections ({len(detections)}):")
        for det in detections:
            b = det.bbox
            print(
                f"  - label={det.label!r} canonical={det.canonical_label!r} "
                f"conf={det.confidence:.4f} bbox=({b.x1:.1f}, {b.y1:.1f}, {b.x2:.1f}, {b.y2:.1f})"
            )

        print(f"PersonPpeEvaluator decisions ({len(assessments)} tracked persons):")
        for a in assessments:
            b = a.bbox
            print(f"  [{a.track_id}] bbox=({b.x1:.1f}, {b.y1:.1f}, {b.x2:.1f}, {b.y2:.1f})")
            print(
                f"    Helmet: status={a.helmet.status.value} reason={a.helmet.reason} "
                f"score={a.helmet.model_score} subject={a.helmet.model_score_subject}"
            )
            print(
                f"    Vest:   status={a.vest.status.value} reason={a.vest.reason} "
                f"score={a.vest.model_score} subject={a.vest.model_score_subject}"
            )

    print("\n" + "=" * 80)
    print("Real-image PPE verification completed.")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
