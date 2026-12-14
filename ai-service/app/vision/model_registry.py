from __future__ import annotations

import hashlib
from dataclasses import dataclass
from pathlib import Path
from typing import Any

from huggingface_hub import hf_hub_download


@dataclass(frozen=True)
class VerifiedModelMetadata:
    repo_id: str
    source_url: str
    download_url: str
    filename: str
    license: str
    sha256: str
    size_bytes: int
    architecture: str
    task: str
    verified_class_names: dict[int, str]
    canonical_class_map: dict[str, str]


# Directly verified by downloading best.pt from Hugging Face and inspecting YOLO("best.pt").names
VERIFIED_PPE_MODEL = VerifiedModelMetadata(
    repo_id="Hansung-Cho/yolov8-ppe-detection",
    source_url="https://huggingface.co/Hansung-Cho/yolov8-ppe-detection",
    download_url="https://huggingface.co/Hansung-Cho/yolov8-ppe-detection/resolve/main/best.pt",
    filename="best.pt",
    license="MIT",
    sha256="2419700bbe3b8d38f9000655d9cf952a4bc93ef6c143baf8b49a0abde5d0760f",
    size_bytes=6250090,
    architecture="YOLOv8n (Ultralytics)",
    task="detect",
    verified_class_names={
        0: "Hardhat",
        1: "Mask",
        2: "NO-Hardhat",
        3: "NO-Mask",
        4: "NO-Safety Vest",
        5: "Person",
        6: "Safety Cone",
        7: "Safety Vest",
        8: "machinery",
        9: "vehicle",
    },
    canonical_class_map={
        "Person": "person",
        "Hardhat": "helmet",
        "NO-Hardhat": "no_helmet",
        "Safety Vest": "vest",
        "NO-Safety Vest": "no_vest",
    },
)

# Normalized lookup table supporting the verified model's exact names and common aliases
_NORMALIZED_CANONICAL_LOOKUP: dict[str, str] = {
    "person": "person",
    "worker": "person",
    "hardhat": "helmet",
    "helmet": "helmet",
    "no-hardhat": "no_helmet",
    "no_hardhat": "no_helmet",
    "no-helmet": "no_helmet",
    "no_helmet": "no_helmet",
    "safety vest": "vest",
    "safety_vest": "vest",
    "vest": "vest",
    "no-safety vest": "no_vest",
    "no_safety_vest": "no_vest",
    "no-vest": "no_vest",
    "no_vest": "no_vest",
}


def map_to_canonical_label(raw_label: str) -> str:
    """Map a model class label to a canonical internal label or return normalized raw label."""
    if raw_label in VERIFIED_PPE_MODEL.canonical_class_map:
        return VERIFIED_PPE_MODEL.canonical_class_map[raw_label]
    key = raw_label.strip().lower()
    return _NORMALIZED_CANONICAL_LOOKUP.get(key, key)


def compute_sha256(file_path: Path) -> str:
    """Compute lowercase hexadecimal SHA-256 checksum of a file."""
    hasher = hashlib.sha256()
    with file_path.open("rb") as fh:
        for chunk in iter(lambda: fh.read(1024 * 1024), b""):
            hasher.update(chunk)
    return hasher.hexdigest().lower()


def ensure_model_weights(
    weights_path: Path,
    repo_id: str = VERIFIED_PPE_MODEL.repo_id,
    filename: str = VERIFIED_PPE_MODEL.filename,
) -> Path:
    """Ensure the .pt weights exist locally, downloading from Hugging Face Hub if absent."""
    if weights_path.exists() and weights_path.stat().st_size > 0:
        return weights_path

    weights_path.parent.mkdir(parents=True, exist_ok=True)
    cached_path = Path(hf_hub_download(repo_id=repo_id, filename=filename))
    weights_path.write_bytes(cached_path.read_bytes())
    return weights_path


def build_model_info_payload(
    weights_path: Path,
    loaded: bool,
    runtime_class_names: dict[int, str] | None = None,
) -> dict[str, Any]:
    """Build the JSON payload exposed by `GET /model/info`."""
    exists = weights_path.exists()
    actual_sha256 = compute_sha256(weights_path) if exists else None
    classes = runtime_class_names or VERIFIED_PPE_MODEL.verified_class_names

    return {
        "repoId": VERIFIED_PPE_MODEL.repo_id,
        "sourceUrl": VERIFIED_PPE_MODEL.source_url,
        "downloadUrl": VERIFIED_PPE_MODEL.download_url,
        "filename": VERIFIED_PPE_MODEL.filename,
        "license": VERIFIED_PPE_MODEL.license,
        "architecture": VERIFIED_PPE_MODEL.architecture,
        "task": VERIFIED_PPE_MODEL.task,
        "verifiedSha256": VERIFIED_PPE_MODEL.sha256,
        "localSha256": actual_sha256,
        "checksumVerified": actual_sha256 == VERIFIED_PPE_MODEL.sha256 if actual_sha256 else False,
        "weightsPresent": exists,
        "modelLoaded": loaded,
        "classNames": {str(k): v for k, v in classes.items()},
        "canonicalClassMap": VERIFIED_PPE_MODEL.canonical_class_map,
    }
