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

- **Safety Decision Design**:
  - **Confidence Threshold**: `CONFIDENCE_THRESHOLD=0.25` (aligned across `Settings`, `YoloPpeDetector`, real-image verification script, and tests).
  - **Person-Centric PPE Evaluation (`app/vision/ppe_evaluator.py`)**:
    - Evaluates each tracked person independently for Helmet (top 35% head region) and Vest (22%–72% torso region).
    - Frame-border clipping or too-small regions return `UNCERTAIN` (`model_score=None`).
    - Ambiguous overlapping equipment between crowded workers returns `UNCERTAIN` (`model_score=None`).
    - Missing positive detection alone NEVER triggers a violation (`UNCERTAIN`). Only an explicit `NO-Hardhat` or `NO-Safety Vest` detection clearly owned by a visible region emits `VIOLATION`.
- **Danger Zone Geometry (`app/geometry/danger_zone.py`)**:
  - Uses normalized `[0, 1]` polygons (top-left origin, X right, Y down) via `shapely`.
  - Evaluates the person's ground position using bounding box **bottom-center** `((x1 + x2) / 2 / frame_w, y2 / frame_h)`.
- **Episode Deduplication (`app/events/deduplicator.py`)**:
  - Keyed by `(camera_id, track_id, violation_type, danger_zone_id)` with configurable `grace_period_seconds` (default `3.0s`).
  - Video files (`video_file`) use deterministic video timeline (`frame_index / fps`); live cameras (`webcam`, `rtsp`) use real monotonic elapsed time and real UTC timestamps.
- **Phase 2 Backend Contract & Spool Recovery (`app/events/backend_client.py`)**:
  - Default backend URL: `http://127.0.0.1:5080`, AI service bind: `http://127.0.0.1:8001`.
  - Sends `POST /api/ingest/violations` with `X-API-Key` header and `multipart/form-data`.
  - Omits `modelScore` and `modelScoreSubject` for `DangerZoneEntry`; includes them for `NoHelmet`/`NoVest`.
  - Retries on network errors and `5xx` with exponential backoff using the **exact same `eventId`**, accepting `201 Created` and `200 OK` (idempotent replay).
  - Spools transiently failed events to `EVIDENCE_SPOOL_DIR` and automatically replays them on startup and every `SPOOL_REPLAY_INTERVAL_SECONDS` (default `5.0s`) using `CAMERA_API_KEYS_JSON` or camera keys registered via `/cameras/{id}/start`.
  - Permanent `4xx` rejections (`400`, `401`, `403`, `404`, `409`, `422`) are moved to `spool/rejected/{event_id}.json` (never retried endlessly) and exposed via `GET /spool/status` and `POST /spool/replay`.
- **Authentication**:
  - `REQUIRE_AUTH=true` by default: management (`/cameras*`, `/spool*`) and `/streams/{camera_id}/mjpeg` require `STREAM_API_TOKEN` via `X-Stream-Token` header, `Authorization: Bearer <token>`, or `?token=` query parameter (for MJPEG `<img>` tags). If `REQUIRE_AUTH=true` and `STREAM_API_TOKEN` is unset, protected endpoints fail closed with `503 Service Unavailable`.

## Local Setup (Windows PowerShell 5.1)

```powershell
py -3.12 -m venv ai-service\.venv
ai-service\.venv\Scripts\python.exe -m pip install torch torchvision --index-url https://download.pytorch.org/whl/cpu
ai-service\.venv\Scripts\python.exe -m pip install -r ai-service\requirements.txt
```

## Run Server

```powershell
Set-Location ai-service
$env:BACKEND_BASE_URL = "http://127.0.0.1:5080"
$env:CONFIDENCE_THRESHOLD = "0.25"
$env:STREAM_API_TOKEN = "<SET_STRONG_STREAM_API_TOKEN>"
$env:CAMERA_API_KEYS_JSON = '{"<CAMERA_ID_UUID>":"<CAMERA_API_KEY>"}'
.\.venv\Scripts\uvicorn.exe app.main:app --host 127.0.0.1 --port 8001
```

## Run Tests & Real-Image Verification

```powershell
ai-service\.venv\Scripts\python.exe -m pytest ai-service/tests -v
ai-service\.venv\Scripts\python.exe ai-service/scripts/verify_real_images.py
```
