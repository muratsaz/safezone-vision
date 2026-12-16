from __future__ import annotations

from pathlib import Path

import cv2
import pytest

from app.config import Settings
from app.models import BoundingBox, Detection, PpeStatus
from app.vision.detector import YoloPpeDetector
from app.vision.ppe_evaluator import PersonPpeEvaluator
from app.vision.tracker import PersonTracker

AI_SERVICE_ROOT = Path(__file__).resolve().parent.parent
WEIGHTS_PATH = AI_SERVICE_ROOT / "weights" / "best.pt"
FIXTURES_DIR = AI_SERVICE_ROOT / "tests" / "fixtures" / "real_images"

pytestmark = pytest.mark.skipif(
    not WEIGHTS_PATH.exists(),
    reason=f"Verified YOLO PPE weights not present at {WEIGHTS_PATH}",
)


@pytest.fixture(scope="module")
def real_detector() -> YoloPpeDetector:
    settings = Settings()
    assert settings.confidence_threshold == pytest.approx(0.25)
    detector = YoloPpeDetector(
        weights_path=WEIGHTS_PATH,
        confidence_threshold=settings.confidence_threshold,
    )
    detector.load()
    return detector


def _evaluate_fixture(detector: YoloPpeDetector, filename: str):
    img_path = FIXTURES_DIR / filename
    assert img_path.exists(), f"Missing real image fixture: {img_path}"
    frame = cv2.imread(str(img_path))
    assert frame is not None, f"Failed to decode image: {img_path}"
    frame_h, frame_w = frame.shape[:2]

    detections = detector.detect(frame, frame_index=0)
    person_bboxes = [d.bbox for d in detections if d.canonical_label == "person"]
    tracked = PersonTracker().update(person_bboxes)
    assessments = PersonPpeEvaluator().evaluate(tracked, detections, frame_w, frame_h)
    return detections, assessments


def test_real_image_hardhat_site_no_false_helmet_violations(real_detector: YoloPpeDetector):
    """
    Manual ground truth (`worker_hardhat_site.jpg`):
    All visible workers wear hardhats; foreground workers overlap slightly.
    Expect >= 3 COMPLIANT helmets, ZERO false NoHelmet violations, and UNCERTAIN
    on occluded/ambiguous cases.
    """
    _detections, assessments = _evaluate_fixture(real_detector, "worker_hardhat_site.jpg")
    assert len(assessments) >= 4

    compliant_helmets = [a for a in assessments if a.helmet.status == PpeStatus.COMPLIANT]
    helmet_violations = [a for a in assessments if a.helmet.status == PpeStatus.VIOLATION]
    assert len(compliant_helmets) >= 3
    assert len(helmet_violations) == 0

    # Overlapping workers must trigger UNCERTAIN rather than false violations
    ambiguous_vests = [
        a for a in assessments
        if a.vest.status == PpeStatus.UNCERTAIN and a.vest.reason == "ambiguous_equipment_ownership"
    ]
    assert len(ambiguous_vests) >= 1
    for a in ambiguous_vests:
        assert a.vest.model_score is None
        assert a.vest.model_score_subject is None


def test_real_image_concrete_site_clipped_heads_are_uncertain(real_detector: YoloPpeDetector):
    """
    Manual ground truth (`worker_concrete_site.jpg`):
    Workers clipped by the top frame border must NEVER trigger a NoHelmet violation;
    they must evaluate to UNCERTAIN (head_not_visible_or_clipped).
    The fully visible hardhat worker without a vest must evaluate to Helmet=COMPLIANT, Vest=VIOLATION.
    """
    _detections, assessments = _evaluate_fixture(real_detector, "worker_concrete_site.jpg")
    assert len(assessments) >= 4

    top_clipped = [a for a in assessments if a.bbox.y1 <= 4.0]
    assert len(top_clipped) >= 2
    for person in top_clipped:
        assert person.helmet.status == PpeStatus.UNCERTAIN
        assert person.helmet.reason == "head_not_visible_or_clipped"
        assert person.helmet.model_score is None
        assert person.helmet.model_score_subject is None

    # No person in this image should have a false NoHelmet violation
    assert all(a.helmet.status != PpeStatus.VIOLATION for a in assessments)

    # At least one fully visible worker with hardhat and explicit NO-Safety Vest
    compliant_helmet_no_vest = [
        a for a in assessments
        if a.helmet.status == PpeStatus.COMPLIANT and a.vest.status == PpeStatus.VIOLATION
    ]
    assert len(compliant_helmet_no_vest) >= 1
    w = compliant_helmet_no_vest[0]
    assert w.vest.model_score is not None and 0.0 < w.vest.model_score <= 1.0
    assert w.vest.model_score_subject == "person_torso_NO-Safety Vest"


def test_real_image_no_helmet_worker_triggers_explicit_violations(real_detector: YoloPpeDetector):
    """
    Manual ground truth (`worker_no_helmet_site.jpg`):
    Single fully visible outdoor timber worker with NO hardhat and NO safety vest.
    Expect explicit VIOLATION for both Helmet and Vest with valid scores and subjects.
    """
    _detections, assessments = _evaluate_fixture(real_detector, "worker_no_helmet_site.jpg")
    assert len(assessments) == 1

    worker = assessments[0]
    assert worker.helmet.status == PpeStatus.VIOLATION
    assert worker.helmet.reason == "explicit_no_helmet_detected"
    assert worker.helmet.model_score is not None and 0.0 < worker.helmet.model_score <= 1.0
    assert worker.helmet.model_score_subject == "person_head_NO-Hardhat"

    assert worker.vest.status == PpeStatus.VIOLATION
    assert worker.vest.reason == "explicit_no_vest_detected"
    assert worker.vest.model_score is not None and 0.0 < worker.vest.model_score <= 1.0
    assert worker.vest.model_score_subject == "person_torso_NO-Safety Vest"


def test_real_image_missing_positive_helmet_without_explicit_no_helmet_never_violates(
    real_detector: YoloPpeDetector,
):
    """
    Person-centric safety rule check using real detections from `worker_no_helmet_site.jpg`:
    If explicit `NO-Hardhat` is removed (leaving only `Person` with NO positive `Hardhat`),
    the evaluator MUST return UNCERTAIN — missing positive helmet NEVER triggers a violation.
    """
    img_path = FIXTURES_DIR / "worker_no_helmet_site.jpg"
    frame = cv2.imread(str(img_path))
    assert frame is not None
    frame_h, frame_w = frame.shape[:2]

    detections = real_detector.detect(frame, frame_index=0)
    person_only_detections: list[Detection] = [
        d for d in detections if d.canonical_label == "person"
    ]
    assert len(person_only_detections) == 1

    tracked = PersonTracker().update([d.bbox for d in person_only_detections])
    assessments = PersonPpeEvaluator().evaluate(tracked, person_only_detections, frame_w, frame_h)
    assert len(assessments) == 1
    assert assessments[0].helmet.status == PpeStatus.UNCERTAIN
    assert assessments[0].helmet.model_score is None
    assert assessments[0].vest.status == PpeStatus.UNCERTAIN
    assert assessments[0].vest.model_score is None
