# SafeZone Vision

SafeZone Vision, iş güvenliği izleme (KKD/PPE: baret ve yelek tespiti) ve tehlikeli bölge ihlal tespiti için geliştirilen çok katmanlı bir monorepo projesidir.

## Proje Yapısı ve Varsayılan Adresler

- `/backend`: .NET 9 Web API (`SafeZoneVision.API`), EF Core + SQL Server 2022, JWT & kamera bazlı `X-API-Key` ingest (`POST /api/ingest/violations`).
  - Varsayılan adres: `http://127.0.0.1:5080`
- `/ai-service`: Python 3.12 + FastAPI + Ultralytics YOLOv8 + OpenCV + Shapely görüntü işleme servisi.
  - Varsayılan adres: `http://127.0.0.1:8001`
  - Doğrulanmış açık kaynak PPE modeli: `Hansung-Cho/yolov8-ppe-detection` (`best.pt`, MIT lisansı, `CONFIDENCE_THRESHOLD=0.25`)
- `/frontend`: Web arayüzü dizini (Faz 4).
- `docker-compose.yml`: Yerel geliştirme için SQL Server 2022 (`127.0.0.1:14333`).

---

## Yerel Kurulum ve Çalıştırma (Windows PowerShell 5.1)

Aşağıdaki komutları depo kök dizininde **Windows PowerShell** üzerinde sırayla çalıştırın.

### 1. `.env` Dosyasını Hazırlama (Mevcut `.env` Üzerine Yazmadan)

`.env` dosyası henüz yoksa `.env.example` dosyasından oluşturun ve kendi güçlü yerel geliştirme parolalarınızı / gizli anahtarlarınızı girin (`.env` `.gitignore` ile hariç tutulmuştur):

```powershell
if (-not (Test-Path .env)) {
    Copy-Item .env.example .env
}
```

`.env` içinde `MSSQL_SA_PASSWORD`, `ConnectionStrings__DefaultConnection`, `SAFEZONE_SEED_ADMIN_PASSWORD` ve en az 32 karakterlik `Jwt__SigningKey` alanlarını doldurduktan sonra değişkenleri mevcut PowerShell oturumuna yükleyin:

```powershell
Get-Content .env | ForEach-Object {
    if ($_ -match '^\s*([^#][^=]+)=(.*)$') {
        [System.Environment]::SetEnvironmentVariable($matches[1].Trim(), $matches[2].Trim(), "Process")
    }
}
```

### 2. Docker SQL Server Konteynerini Başlatma (`127.0.0.1:14333`)

```powershell
docker compose up -d
docker compose ps
```

Konteynerin `healthy` durumuna gelmesini doğrulayın.

### 3. EF Core Migration ve Başlangıç Seed İşlemi (`--seed-only`)

```powershell
Push-Location backend
dotnet tool restore
dotnet ef database update --project SafeZoneVision.Infrastructure --startup-project SafeZoneVision.API
Pop-Location

dotnet run --project backend/SafeZoneVision.API -- --seed-only
```

### 4. Backend API'yi Başlatma (`http://127.0.0.1:5080`)

```powershell
dotnet run --project backend/SafeZoneVision.API --urls http://127.0.0.1:5080
```

Yeni bir PowerShell penceresinde sağlık kontrolünü doğrulayın:

```powershell
Invoke-RestMethod http://127.0.0.1:5080/health
```

### 5. Giriş Yapma, Kamera Oluşturma/Listeleme ve Kamera Bazlı AI API Anahtarı Üretme

Yeni bir PowerShell penceresinde (admin hesabıyla giriş yaparak):

```powershell
$backend = "http://127.0.0.1:5080"

# 5.1 Giriş yap (JWT access token al)
$loginBody = @{
    email    = $env:SAFEZONE_SEED_ADMIN_EMAIL
    password = $env:SAFEZONE_SEED_ADMIN_PASSWORD
} | ConvertTo-Json

$login = Invoke-RestMethod -Method Post -Uri "$backend/api/auth/login" -ContentType "application/json" -Body $loginBody
$authHeaders = @{ Authorization = "Bearer $($login.accessToken)" }

# 5.2 Mevcut kameraları listele (veya yeni kamera oluştur)
$cameras = Invoke-RestMethod -Method Get -Uri "$backend/api/cameras" -Headers $authHeaders
$cameras

# Yeni kamera oluşturmak için örnek:
$newCameraBody = @{
    name       = "Saha Giris Kamerasi 1"
    location   = "Ana Giris"
    sourceType = "VideoFile"
    sourceUri  = "C:/videos/site_demo.mp4"
    isActive   = $true
} | ConvertTo-Json
$createdCamera = Invoke-RestMethod -Method Post -Uri "$backend/api/cameras" -Headers $authHeaders -ContentType "application/json" -Body $newCameraBody
$cameraId = $createdCamera.id

# 5.3 Kamera bazlı AI servisi API anahtarı oluştur (dönen ham anahtarı yalnızca bir kez görebilirsiniz!)
$keyBody = @{
    name     = "AI Worker - Camera 1"
    cameraId = $cameraId
} | ConvertTo-Json
$serviceKey = Invoke-RestMethod -Method Post -Uri "$backend/api/service-api-keys" -Headers $authHeaders -ContentType "application/json" -Body $keyBody
$cameraApiKey = $serviceKey.apiKey
```

### 6. AI Service Kurulumu ve YOLO PPE Model Ağırlıklarını Hazırlama / Doğrulama

```powershell
# Python 3.12 sanal ortamı oluştur ve bağımlılıkları kur
py -3.12 -m venv ai-service\.venv
ai-service\.venv\Scripts\python.exe -m pip install torch torchvision --index-url https://download.pytorch.org/whl/cpu
ai-service\.venv\Scripts\python.exe -m pip install -r ai-service\requirements.txt

# Doğrulanmış açık kaynak YOLO PPE modelini (Hansung-Cho/yolov8-ppe-detection -> best.pt) indir
ai-service\.venv\Scripts\python.exe -c "from pathlib import Path; from app.vision.model_registry import ensure_model_weights; ensure_model_weights(Path('ai-service/weights/best.pt'))"

# Gerçek saha görselleri üzerinde CONFIDENCE_THRESHOLD=0.25 ile doğrula
ai-service\.venv\Scripts\python.exe ai-service/scripts/verify_real_images.py
```

### 7. AI Service'i Başlatma (`http://127.0.0.1:8001`), Kamera Worker Başlatma ve Yetkili MJPEG Akışı

AI Service varsayılan olarak `REQUIRE_AUTH=true` ile çalışır. `STREAM_API_TOKEN` ve (yeniden başlatmalar arası spool kurtarma için) `CAMERA_API_KEYS_JSON` ortam değişkenlerini ayarlayarak başlatın:

```powershell
$env:BACKEND_BASE_URL = "http://127.0.0.1:5080"
$env:CONFIDENCE_THRESHOLD = "0.25"
$env:REQUIRE_AUTH = "true"
$env:STREAM_API_TOKEN = "<SET_STRONG_STREAM_API_TOKEN>"
$env:CAMERA_API_KEYS_JSON = "{`"$cameraId`":`"$cameraApiKey`"}"

Push-Location ai-service
.\.venv\Scripts\uvicorn.exe app.main:app --host 127.0.0.1 --port 8001
Pop-Location
```

Başka bir PowerShell penceresinde AI Service sağlık kontrolünü yapın, yerel bir video dosyası ile kamera worker'ı başlatın ve yetkili MJPEG akışını test edin:

```powershell
$aiBase = "http://127.0.0.1:8001"
$aiHeaders = @{ "X-Stream-Token" = $env:STREAM_API_TOKEN }

# Sağlık kontrolü ve model bilgisi
Invoke-RestMethod "$aiBase/health"
Invoke-RestMethod "$aiBase/model/info"

# Yerel video dosyası ile kamera worker başlat (camera_api_key CAMERA_API_KEYS_JSON üzerinden de okunabilir)
$startBody = @{
    source_type = "video_file"
    source_uri  = "C:/videos/site_demo.mp4"
    loop_video  = $true
    zones       = @()
} | ConvertTo-Json -Depth 5

Invoke-RestMethod -Method Post -Uri "$aiBase/cameras/$cameraId/start" -Headers $aiHeaders -ContentType "application/json" -Body $startBody

# Spool ve teslimat durumunu görüntüle
Invoke-RestMethod -Method Get -Uri "$aiBase/spool/status" -Headers $aiHeaders

# Yetkili MJPEG akışı (tarayıcı <img> etiketi için ?token= veya sunucu proxy'si için X-Stream-Token header)
Write-Host "MJPEG Stream URL: $aiBase/streams/$cameraId/mjpeg?token=$($env:STREAM_API_TOKEN)"
```

## Testleri Çalıştırma

```powershell
# Backend testleri
dotnet test backend/SafeZoneVision.slnx

# AI Service testleri
ai-service\.venv\Scripts\python.exe -m pytest ai-service/tests -v
```
