from app.models import BoundingBox, Detection, PpeStatus
from app.vision.ppe_evaluator import PersonPpeEvaluator
from app.vision.tracker import TrackedPerson


FRAME_W = 1000
FRAME_H = 1000


def test_compliant_person_with_helmet_and_vest():
    evaluator = PersonPpeEvaluator()
    person = TrackedPerson(track_id="track-1", bbox=BoundingBox(x1=300, y1=200, x2=420, y2=600))
    detections = [
        Detection(
            label="Hardhat",
            canonical_label="helmet",
            confidence=0.92,
            bbox=BoundingBox(x1=320, y1=205, x2=400, y2=280),
        ),
        Detection(
            label="Safety Vest",
            canonical_label="vest",
            confidence=0.88,
            bbox=BoundingBox(x1=315, y1=310, x2=405, y2=460),
        ),
    ]

    assessments = evaluator.evaluate([person], detections, FRAME_W, FRAME_H)
    assert len(assessments) == 1
    a = assessments[0]
    assert a.helmet.status == PpeStatus.COMPLIANT
    assert a.helmet.model_score == 0.92
    assert a.vest.status == PpeStatus.COMPLIANT
    assert a.vest.model_score == 0.88


def test_explicit_no_helmet_and_no_vest_produce_violation_with_score_and_subject():
    evaluator = PersonPpeEvaluator()
    person = TrackedPerson(track_id="track-1", bbox=BoundingBox(x1=300, y1=200, x2=420, y2=600))
    detections = [
        Detection(
            label="NO-Hardhat",
            canonical_label="no_helmet",
            confidence=0.87,
            bbox=BoundingBox(x1=320, y1=205, x2=400, y2=285),
        ),
        Detection(
            label="NO-Safety Vest",
            canonical_label="no_vest",
            confidence=0.81,
            bbox=BoundingBox(x1=315, y1=310, x2=405, y2=460),
        ),
    ]

    assessments = evaluator.evaluate([person], detections, FRAME_W, FRAME_H)
    a = assessments[0]
    assert a.helmet.status == PpeStatus.VIOLATION
    assert a.helmet.model_score == 0.87
    assert a.helmet.model_score_subject == "person_head_NO-Hardhat"

    assert a.vest.status == PpeStatus.VIOLATION
    assert a.vest.model_score == 0.81
    assert a.vest.model_score_subject == "person_torso_NO-Safety Vest"


def test_head_clipped_at_top_border_is_uncertain_never_violation():
    evaluator = PersonPpeEvaluator()
    # y1=2 <= border_margin_px=4 -> head is clipped by top frame border
    person = TrackedPerson(track_id="track-1", bbox=BoundingBox(x1=300, y1=2, x2=420, y2=450))
    detections = [
        Detection(
            label="NO-Hardhat",
            canonical_label="no_helmet",
            confidence=0.95,
            bbox=BoundingBox(x1=320, y1=5, x2=400, y2=90),
        ),
    ]

    assessments = evaluator.evaluate([person], detections, FRAME_W, FRAME_H)
    a = assessments[0]
    assert a.helmet.status == PpeStatus.UNCERTAIN
    assert a.helmet.reason == "head_not_visible_or_clipped"
    assert a.helmet.model_score is None
    assert a.helmet.model_score_subject is None


def test_torso_clipped_at_bottom_border_is_uncertain_never_violation():
    evaluator = PersonPpeEvaluator()
    # y2=998 >= 1000 - 4 -> torso/lower body clipped by bottom frame border
    person = TrackedPerson(track_id="track-1", bbox=BoundingBox(x1=300, y1=650, x2=420, y2=998))
    detections = [
        Detection(
            label="NO-Safety Vest",
            canonical_label="no_vest",
            confidence=0.91,
            bbox=BoundingBox(x1=315, y1=760, x2=405, y2=900),
        ),
    ]

    assessments = evaluator.evaluate([person], detections, FRAME_W, FRAME_H)
    a = assessments[0]
    assert a.vest.status == PpeStatus.UNCERTAIN
    assert a.vest.reason == "torso_not_visible_or_clipped"
    assert a.vest.model_score is None
    assert a.vest.model_score_subject is None


def test_overlapping_ambiguous_equipment_between_two_people_is_uncertain():
    evaluator = PersonPpeEvaluator()
    # Two overlapping people standing close together
    p1 = TrackedPerson(track_id="track-1", bbox=BoundingBox(x1=300, y1=200, x2=440, y2=600))
    p2 = TrackedPerson(track_id="track-2", bbox=BoundingBox(x1=360, y1=200, x2=500, y2=600))

    # A single NO-Hardhat box right in the shared overlap between p1 and p2 heads
    # and a single NO-Safety Vest box right in the shared overlap between p1 and p2 torsos
    detections = [
        Detection(
            label="NO-Hardhat",
            canonical_label="no_helmet",
            confidence=0.89,
            bbox=BoundingBox(x1=365, y1=210, x2=435, y2=280),
        ),
        Detection(
            label="NO-Safety Vest",
            canonical_label="no_vest",
            confidence=0.84,
            bbox=BoundingBox(x1=365, y1=320, x2=435, y2=450),
        ),
    ]

    assessments = evaluator.evaluate([p1, p2], detections, FRAME_W, FRAME_H)
    assert len(assessments) == 2
    for a in assessments:
        assert a.helmet.status == PpeStatus.UNCERTAIN
        assert a.helmet.reason == "ambiguous_equipment_ownership"
        assert a.helmet.model_score is None

        assert a.vest.status == PpeStatus.UNCERTAIN
        assert a.vest.reason == "ambiguous_equipment_ownership"
        assert a.vest.model_score is None


def test_missing_detection_alone_is_uncertain_never_violation():
    evaluator = PersonPpeEvaluator()
    person = TrackedPerson(track_id="track-1", bbox=BoundingBox(x1=300, y1=200, x2=420, y2=600))
    # No helmet, no_helmet, vest, or no_vest detected at all
    assessments = evaluator.evaluate([person], [], FRAME_W, FRAME_H)
    a = assessments[0]

    assert a.helmet.status == PpeStatus.UNCERTAIN
    assert a.helmet.reason == "no_positive_or_negative_head_evidence"
    assert a.helmet.model_score is None

    assert a.vest.status == PpeStatus.UNCERTAIN
    assert a.vest.reason == "no_positive_or_negative_torso_evidence"
    assert a.vest.model_score is None
