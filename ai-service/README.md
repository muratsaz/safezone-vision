# SafeZone Vision — AI Service (Phase 3)

Python 3.12 + FastAPI + Ultralytics YOLOv8 + OpenCV + Shapely computer vision service for SafeZone Vision.

## Verified Open-Source PPE Model

- **Repository**: `Hansung-Cho/yolov8-ppe-detection`
- **Source URL**: https://huggingface.co/Hansung-Cho/yolov8-ppe-detection
- **Download URL**: https://huggingface.co/Hansung-Cho/yolov8-ppe-detection/resolve/main/best.pt
- **Filename**: `best.pt` (stored locally in `ai-service/weights/best.pt`, gitignored)
- **License**: `MIT` (verified from Hugging Face model metadata and repository card)
- **Architecture**: YOLOv8n (Ultralytics), task `detect`
- **File Size**: `6,250,090` bytes
- **SHA-256**: `2419700bbe3b8d38f9000655d9cf952a4bc93ef6c143baf8b49a0abde5d0760f`

### Verified `model.names` (inspected directly via `ultralytics.YOLO("weights/best.pt").names`)

| Class ID | Raw Label | Canonical Internal Label |
|---|---|---|
| `0` | `Hardhat` | `helmet` |
| `1` | `Mask` | *(ignored for helmet/vest rules)* |
| `2` | `NO-Hardhat` | `no_helmet` |
| `3` | `NO-Mask` | *(ignored for helmet/vest rules)* |
| `4` | `NO-Safety Vest` | `no_vest` |
| `5` | `Person` | `person` |
| `6` | `Safety Cone` | *(ignored)* |
| `7` | `Safety Vest` | `vest` |
| `8` | `machinery` | *(ignored)* |
| `9` | `vehicle` | *(ignored)* |

## Safety Decision Design

- **Person-Centric PPE Evaluation (`app/vision/ppe_evaluator.py`)**:
  - Evaluates each tracked person independently for Helmet (top 35% head region) and Vest (22%–72% torso region).
  - Frame-border clipping or too-small regions return `UNCERTAIN` (`model_score=None`).
  - Ambiguous overlapping equipment between crowded workers returns `UNCERTAIN` (`model_score=None`).
  - Missing positive detection alone NEVER triggers a violation (`UNCERTAIN`). Only an explicit `NO-Hardhat` or `NO-Safety Vest` detection clearly owned by a visible region emits `VIOLATION`.
- **Danger Zone Geometry (`app/geometry/danger_zone.py`)**:
  - Uses normalized `[0, 1]` polygons (top-left origin, X right, Y down) via `shapely`.
  - Evaluates the person's ground position using bounding box **bottom-center** `((x1 + x2) / 2 / frame_w, y2 / frame_h)`.
- **Episode Deduplication (`app/events/deduplicator.py`)**:
  - Keyed by `(camera_id, track_id, violation_type, danger_zone_id)` with configurable `grace_period_seconds` (default `3.0s`) driven by explicit video timeline (`frame_index / fps`).
- **Phase 2 Backend Contract (`app/events/backend_client.py`)**:
  - Sends `POST /api/ingest/violations` with `X-API-Key` header and `multipart/form-data`.
  - Omits `modelScore` and `modelScoreSubject` for `DangerZoneEntry`; includes them for `NoHelmet`/`NoVest`.
  - Retries on network errors and `5xx` with exponential backoff using the **exact same `eventId`**, accepting `201 Created` and `200 OK` (idempotent replay).

## Local Setup (Windows PowerShell 5.1)

```powershell
py -3.12 -m venv ai-service\.venv
ai-service\.venv\Scripts\python.exe -m pip install torch torchvision --index-url https://download.pytorch.org/whl/cpu
ai-service\.venv\Scripts\python.exe -m pip install -r ai-service\requirements.txt
```

## Run Server

```powershell
Set-Location ai-service
.\.venv\Scripts\uvicorn.exe app.main:app --host 0.0.0.0 --port 8000
```

## Run Tests

```powershell
ai-service\.venv\Scripts\python.exe -m pytest ai-service/tests -v
```
