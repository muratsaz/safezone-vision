# SafeZone Vision

SafeZone Vision, iş güvenliği izleme (KKD/PPE: baret ve yelek tespiti) ve tehlikeli bölge ihlal tespiti için geliştirilen çok katmanlı bir monorepo projesidir.

## Proje Yapısı ve Varsayılan Adresler

- `/backend`: .NET 8 Web API (`SafeZoneVision.API`), EF Core + SQL Server 2022, JWT & kamera bazlı `X-API-Key` ingest (`POST /api/ingest/violations`).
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

**Pencere 1 (Backend API)** — Adım 1'de `.env` değişkenleri yüklü olan oturumda (yeni bir pencere açtıysanız `.env` yükleme döngüsünü bu pencerede tekrar çalıştırın):

```powershell
dotnet run --project backend/SafeZoneVision.API --urls http://127.0.0.1:5080
```

Sağlık kontrolünü doğrulayın:

```powershell
Invoke-RestMethod http://127.0.0.1:5080/health
```

### 5. Giriş Yapma, Kamera/Bölge Oluşturma ve Kamera Bazlı AI API Anahtarı Üretme

**Pencere 2 (Yönetim / Kurulum Oturumu)** — Yeni bir PowerShell penceresi açtığınız için önce `.env` içindeki `SAFEZONE_SEED_ADMIN_EMAIL` ve `SAFEZONE_SEED_ADMIN_PASSWORD` değişkenlerini bu oturuma yeniden yükleyin:

```powershell
Get-Content .env | ForEach-Object {
    if ($_ -match '^\s*([^#][^=]+)=(.*)$') {
        [System.Environment]::SetEnvironmentVariable($matches[1].Trim(), $matches[2].Trim(), "Process")
    }
}

$backend = "http://127.0.0.1:5080"

# 5.1 Giriş yap (JWT access token al)
$loginBody = @{
    email    = $env:SAFEZONE_SEED_ADMIN_EMAIL
    password = $env:SAFEZONE_SEED_ADMIN_PASSWORD
} | ConvertTo-Json

$login = Invoke-RestMethod -Method Post -Uri "$backend/api/auth/login" -ContentType "application/json" -Body $loginBody
$authHeaders = @{ Authorization = "Bearer $($login.accessToken)" }

# 5.2 Mevcut tesisleri listele ve geçerli siteId al
$sites = Invoke-RestMethod -Method Get -Uri "$backend/api/sites" -Headers $authHeaders
$siteId = ($sites | Select-Object -First 1).id

# 5.3 Geçerli siteId ile yeni kamera oluştur (veya GET /api/cameras ile mevcut kamerayı seç)
$newCameraBody = @{
    siteId     = $siteId
    name       = "Saha Giris Kamerasi 1"
    sourceType = "VideoFile"
    sourceUri  = "C:/videos/site_demo.mp4"
    isActive   = $true
} | ConvertTo-Json
$createdCamera = Invoke-RestMethod -Method Post -Uri "$backend/api/cameras" -Headers $authHeaders -ContentType "application/json" -Body $newCameraBody
$cameraId = $createdCamera.id

# 5.4 Bu kamera için bir tehlikeli bölge (ROI) oluştur (koordinatlar [0,1], sol-üst başlangıç)
$zoneBody = @{
    name     = "Forklift Giris Bolgesi"
    isActive = $true
    polygon  = @(
        @{ x = 0.10; y = 0.40 },
        @{ x = 0.90; y = 0.40 },
        @{ x = 0.90; y = 0.99 },
        @{ x = 0.10; y = 0.99 }
    )
} | ConvertTo-Json -Depth 5
$createdZone = Invoke-RestMethod -Method Post -Uri "$backend/api/cameras/$cameraId/danger-zones" -Headers $authHeaders -ContentType "application/json" -Body $zoneBody

# 5.5 Kamera kapsamlı AI servisi API anahtarı oluştur (cameraIds dizisi gönderilir; ham anahtar yalnızca bir kez döner!)
$keyBody = @{
    name      = "AI Worker - Camera 1"
    cameraIds = @($cameraId)
} | ConvertTo-Json
$serviceKey = Invoke-RestMethod -Method Post -Uri "$backend/api/service-api-keys" -Headers $authHeaders -ContentType "application/json" -Body $keyBody
if (-not ($serviceKey.key.cameraIds -contains $cameraId)) {
    throw "Olusturulan anahtar key.cameraIds alaninda beklenen cameraId ($cameraId) degerini icermiyor!"
}
$cameraApiKey = $serviceKey.apiKey
Write-Host "CameraId: $cameraId"
Write-Host "ZoneId:   $($createdZone.id)"
Write-Host "ApiKey:   $cameraApiKey"
```

### 6. AI Service Kurulumu ve YOLO PPE Model Ağırlıklarını Hazırlama / Doğrulama

Depo kök dizininden:

```powershell
# Python 3.12 sanal ortamı oluştur ve bağımlılıkları kur
py -3.12 -m venv ai-service\.venv
ai-service\.venv\Scripts\python.exe -m pip install torch torchvision --index-url https://download.pytorch.org/whl/cpu
ai-service\.venv\Scripts\python.exe -m pip install -r ai-service\requirements.txt

# Doğrulanmış açık kaynak YOLO PPE modelini (Hansung-Cho/yolov8-ppe-detection -> best.pt)
# app modülünün bulunabildiği ai-service dizininden indir
Push-Location ai-service
.\.venv\Scripts\python.exe -c "from pathlib import Path; from app.vision.model_registry import ensure_model_weights; ensure_model_weights(Path('weights/best.pt'))"
Pop-Location

# Gerçek saha görselleri üzerinde CONFIDENCE_THRESHOLD=0.25 ile doğrula
ai-service\.venv\Scripts\python.exe ai-service/scripts/verify_real_images.py
```

### 7. AI Service'i Başlatma (`http://127.0.0.1:8001`), ROI ile Kamera Worker Başlatma ve Yetkili MJPEG Akışı

**Pencere 3 (AI Service)** — Yeni bir PowerShell penceresinde Adım 5'te üretilen `$cameraId`, `$cameraApiKey` ve belirlediğiniz güçlü `STREAM_API_TOKEN` değerlerini ayarlayıp AI servisini yalnızca `127.0.0.1` üzerinde başlatın:

```powershell
$cameraId = "<ADIM_5_CAMERA_ID>"
$cameraApiKey = "<ADIM_5_CAMERA_API_KEY>"

$env:BACKEND_BASE_URL = "http://127.0.0.1:5080"
$env:CONFIDENCE_THRESHOLD = "0.25"
$env:REQUIRE_AUTH = "true"
$env:STREAM_API_TOKEN = "<SET_STRONG_STREAM_API_TOKEN>"
$env:CAMERA_API_KEYS_JSON = "{`"$cameraId`":`"$cameraApiKey`"}"

Push-Location ai-service
.\.venv\Scripts\uvicorn.exe app.main:app --host 127.0.0.1 --port 8001
Pop-Location
```

**Pencere 2 (veya yeni bir kontrol penceresinde)** — Yeni pencere açıldıysa `$backend`, `$authHeaders`, `$cameraId` ve `$env:STREAM_API_TOKEN` değerlerini yeniden tanımlayın; backend'den kameranın tehlikeli bölgelerini çekip worker'ı ROI ile başlatın:

```powershell
$aiBase = "http://127.0.0.1:8001"
$env:STREAM_API_TOKEN = "<SET_STRONG_STREAM_API_TOKEN>"
$aiHeaders = @{ "X-Stream-Token" = $env:STREAM_API_TOKEN }

# Sağlık kontrolü ve model bilgisi
Invoke-RestMethod "$aiBase/health"
Invoke-RestMethod "$aiBase/model/info"

# Backend'den kameranın aktif tehlikeli bölgelerini (ROI) al ve AI servisi biçimine dönüştür
$backendZones = Invoke-RestMethod -Method Get -Uri "$backend/api/cameras/$cameraId/danger-zones" -Headers $authHeaders
$aiZones = @($backendZones | Where-Object { $_.isActive } | ForEach-Object {
    @{
        id        = $_.id
        name      = $_.name
        is_active = $_.isActive
        polygon   = @($_.polygon | ForEach-Object { @{ x = $_.x; y = $_.y } })
    }
})

# Yerel video dosyası + backend ROI bölgeleri ile kamera worker başlat (camera_api_key sunucu tarafı CAMERA_API_KEYS_JSON'dan alınır)
$startBody = @{
    source_type = "video_file"
    source_uri  = "C:/videos/site_demo.mp4"
    loop_video  = $false
    zones       = $aiZones
} | ConvertTo-Json -Depth 6

Invoke-RestMethod -Method Post -Uri "$aiBase/cameras/$cameraId/start" -Headers $aiHeaders -ContentType "application/json" -Body $startBody

# Spool/teslimat durumu ve backend arşiv kontrolü
Invoke-RestMethod -Method Get -Uri "$aiBase/spool/status" -Headers $aiHeaders
Invoke-RestMethod -Method Get -Uri "$backend/api/violations?cameraId=$cameraId" -Headers $authHeaders

# Yetkili MJPEG akışı (tarayıcı <img> etiketi için ?token= veya sunucu proxy'si için X-Stream-Token header)
Write-Host "MJPEG Stream URL: $aiBase/streams/$cameraId/mjpeg?token=$($env:STREAM_API_TOKEN)"
```

### 8. Yönetim ve İzleme Panelini Başlatma (`http://127.0.0.1:5173`)

Backend API'nin AI servisine sunucu tarafı geçit üzerinden bağlanabilmesi için **Pencere 1 (Backend API)** oturumunda şu iki değişkenin ayarlı olduğundan emin olun:

```powershell
$env:AiService__BaseUrl = "http://127.0.0.1:8001"
$env:AiService__StreamApiToken = "<SET_STRONG_STREAM_API_TOKEN>"
```

**Pencere 4 (Frontend Paneli)** — Depo kök dizininden:

```powershell
Push-Location frontend
if (-not (Test-Path .env)) {
    Copy-Item .env.example .env
}
npm install
npm run dev
Pop-Location
```

Tarayıcıda `http://127.0.0.1:5173` adresini açın ve giriş yapın. Vite geliştirme sunucusu `/api` ve `/hubs` (WebSocket/SignalR) isteklerini otomatik olarak `http://127.0.0.1:5080` adresine yönlendirir; AI servisi token'ı ve kamera API anahtarları hiçbir zaman tarayıcıya gönderilmez.

## Testleri Çalıştırma

```powershell
# Backend testleri
dotnet test backend/SafeZoneVision.sln

# AI Service testleri
ai-service\.venv\Scripts\python.exe -m pytest ai-service/tests -v

# Frontend tip kontrolü ve üretim derlemesi
Push-Location frontend
npx tsc --noEmit
npm run build
Pop-Location
```
