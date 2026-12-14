from __future__ import annotations

from shapely.geometry import Point, Polygon

from app.models import BoundingBox, DangerZoneConfig


def is_point_in_zone(nx: float, ny: float, zone: DangerZoneConfig) -> bool:
    """Return True if normalized point (nx, ny) is inside or on the boundary of an active zone."""
    if not zone.is_active or len(zone.polygon) < 3:
        return False

    coords = [(p.x, p.y) for p in zone.polygon]
    polygon = Polygon(coords)
    if not polygon.is_valid:
        polygon = polygon.buffer(0)
    if polygon.is_empty:
        return False

    point = Point(nx, ny)
    return bool(polygon.covers(point))


def evaluate_zones(
    bbox: BoundingBox,
    frame_w: int,
    frame_h: int,
    zones: list[DangerZoneConfig],
) -> list[DangerZoneConfig]:
    """Evaluate all active danger zones for a person's ground position (bbox bottom-center)."""
    ground = bbox.bottom_center_normalized(frame_w, frame_h)
    violated: list[DangerZoneConfig] = []
    for zone in zones:
        if is_point_in_zone(ground.x, ground.y, zone):
            violated.append(zone)
    return violated
