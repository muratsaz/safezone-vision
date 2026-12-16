from __future__ import annotations

import logging
import threading
from pathlib import Path

import numpy as np
from ultralytics import YOLO

from app.models import BoundingBox, Detection
from app.vision.model_registry import (
    VERIFIED_PPE_MODEL,
    ensure_model_weights,
    map_to_canonical_label,
)

logger = logging.getLogger(__name__)


class YoloPpeDetector:
    """Thread-safe Ultralytics YOLOv8 PPE detector wrapper mapping raw labels to canonical labels."""

    def __init__(
        self,
        weights_path: Path,
        confidence_threshold: float = 0.25,
        repo_id: str = VERIFIED_PPE_MODEL.repo_id,
        filename: str = VERIFIED_PPE_MODEL.filename,
        auto_download: bool = False,
    ) -> None:
        self._weights_path = weights_path
        self._confidence_threshold = confidence_threshold
        self._repo_id = repo_id
        self._filename = filename
        self._auto_download = auto_download
        self._lock = threading.Lock()
        self._model: YOLO | None = None
        self._class_names: dict[int, str] | None = None

    @property
    def is_loaded(self) -> bool:
        return self._model is not None

    @property
    def class_names(self) -> dict[int, str] | None:
        return self._class_names

    def load(self) -> None:
        with self._lock:
            if self._model is not None:
                return
            if not self._weights_path.exists():
                if self._auto_download:
                    ensure_model_weights(self._weights_path, self._repo_id, self._filename)
                else:
                    raise FileNotFoundError(
                        f"YOLO PPE weights not found at '{self._weights_path}'. "
                        f"Download '{self._filename}' from '{self._repo_id}' first."
                    )

            self._model = YOLO(str(self._weights_path))
            self._class_names = {int(k): str(v) for k, v in self._model.names.items()}
            logger.info(
                "Loaded YOLO PPE model from %s with %d classes",
                self._weights_path,
                len(self._class_names),
            )

    def detect(self, frame: np.ndarray, frame_index: int = 0) -> list[Detection]:
        if self._model is None:
            self.load()

        with self._lock:
            assert self._model is not None
            results = self._model.predict(
                source=frame,
                conf=self._confidence_threshold,
                verbose=False,
            )
            if not results:
                return []

            result = results[0]
            names = dict(result.names or self._class_names or {})
            boxes = result.boxes
            if boxes is None or len(boxes) == 0:
                return []

            xyxy_list = boxes.xyxy.cpu().numpy().tolist()
            conf_list = boxes.conf.cpu().numpy().tolist()
            cls_list = boxes.cls.cpu().numpy().tolist()

        detections: list[Detection] = []
        for coords, conf, cls_id in zip(xyxy_list, conf_list, cls_list):
            x1, y1, x2, y2 = (float(c) for c in coords)
            raw_label = str(names.get(int(cls_id), str(int(cls_id))))
            canonical = map_to_canonical_label(raw_label)
            detections.append(
                Detection(
                    label=raw_label,
                    canonical_label=canonical,
                    confidence=float(conf),
                    bbox=BoundingBox(x1=x1, y1=y1, x2=x2, y2=y2),
                )
            )

        return detections
