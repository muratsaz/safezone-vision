from uuid import uuid4

from app.geometry.danger_zone import evaluate_zones, is_point_in_zone
from app.models import BoundingBox, DangerZoneConfig, NormalizedPoint


def _rect_zone(name: str, x1: float, y1: float, x2: float, y2: float, is_active: bool = True) -> DangerZoneConfig:
    return DangerZoneConfig(
        id=uuid4(),
        name=name,
        polygon=[
            NormalizedPoint(x=x1, y=y1),
            NormalizedPoint(x=x2, y=y1),
            NormalizedPoint(x=x2, y=y2),
            NormalizedPoint(x=x1, y=y2),
        ],
        is_active=is_active,
    )


def test_bottom_center_point_inside_zone():
    zone = _rect_zone("Forklift Lane", 0.2, 0.5, 0.8, 0.9)
    # Person bbox bottom-center: x = (300+400)/2 / 1000 = 0.35, y = 700 / 1000 = 0.70 -> inside
    bbox = BoundingBox(x1=300, y1=400, x2=400, y2=700)
    violated = evaluate_zones(bbox, frame_w=1000, frame_h=1000, zones=[zone])
    assert [z.id for z in violated] == [zone.id]


def test_person_head_in_zone_but_feet_outside_is_not_violation():
    zone = _rect_zone("Upper Zone", 0.2, 0.1, 0.8, 0.4)
    # Top of bbox is inside zone (y1=0.2), but bottom-center ground position is y2=0.6 -> outside
    bbox = BoundingBox(x1=300, y1=200, x2=400, y2=600)
    violated = evaluate_zones(bbox, frame_w=1000, frame_h=1000, zones=[zone])
    assert violated == []


def test_boundary_point_is_counted_as_inside():
    zone = _rect_zone("Boundary Zone", 0.25, 0.50, 0.75, 0.90)
    assert is_point_in_zone(0.25, 0.50, zone) is True
    assert is_point_in_zone(0.50, 0.90, zone) is True
    assert is_point_in_zone(0.249, 0.50, zone) is False


def test_multiple_active_zones_on_same_camera():
    zone_a = _rect_zone("Zone A", 0.1, 0.4, 0.6, 0.9, is_active=True)
    zone_b = _rect_zone("Zone B", 0.4, 0.4, 0.9, 0.9, is_active=True)
    zone_inactive = _rect_zone("Zone Inactive", 0.0, 0.0, 1.0, 1.0, is_active=False)

    # Bottom-center at (0.5, 0.7) -> inside both Zone A and Zone B, ignores inactive zone
    bbox = BoundingBox(x1=450, y1=300, x2=550, y2=700)
    violated = evaluate_zones(bbox, frame_w=1000, frame_h=1000, zones=[zone_a, zone_b, zone_inactive])
    assert [z.id for z in violated] == [zone_a.id, zone_b.id]
