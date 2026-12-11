# SafeZone Vision

SafeZone Vision, iş güvenliği izleme ve ihlal tespiti için geliştirilen çok katmanlı bir monorepo projesidir.

## Faz 1 Kapsamı

Bu depo şu anda **Faz 1 (Temel Altyapı ve Backend Çekirdeği)** aşamasındadır:

- `/backend`: .NET tabanlı çekirdek API, EF Core veritabanı katmanı, migration ve sağlık kontrolü (`/health`).
- `/ai-service`: Yapay zeka servisi için ayrılmış dizin (Faz 2+ kapsamında geliştirilecektir).
- `/frontend`: Web arayüzü için ayrılmış dizin (Faz 2+ kapsamında geliştirilecektir).
- `docker-compose.yml`: Yerel geliştirme için SQL Server 2022 konteyner yapılandırması.

> **Not:** Faz 2 ve sonrası özellikler (AI görüntü işleme servisi, React arayüzü, gerçek zamanlı bildirimler vb.) henüz uygulanmamıştır.

## Yerel Çalıştırma (Windows PowerShell)

Aşağıdaki komutları depo kök dizininde **Windows PowerShell** üzerinde çalıştırın.

### 1. Ortam Değişkenlerini Hazırlama

`.env.example` dosyasını `.env` olarak kopyalayın ve yerel geliştirme şifrelerinizi `.env` içine girin (`.env` dosyası `.gitignore` ile hariç tutulmuştur):

```powershell
Copy-Item .env.example .env
```

Ardından `.env` içindeki değerleri mevcut PowerShell oturumuna yükleyin:

```powershell
Get-Content .env | ForEach-Object {
    if ($_ -match '^\s*([^#][^=]+)=(.*)$') {
        [System.Environment]::SetEnvironmentVariable($matches[1].Trim(), $matches[2].Trim(), "Process")
    }
}
```

### 2. SQL Server Konteynerini Başlatma

```powershell
docker compose up -d
```

Konteynerin sağlık durumunun (`healthy`) olmasını doğrulayın:

```powershell
docker compose ps
```

### 3. Veritabanı Migration İşlemini Uygulama

```powershell
dotnet ef database update --project backend/SafeZoneVision.Infrastructure --startup-project backend/SafeZoneVision.API
```

### 4. Backend API'yi Çalıştırma

```powershell
dotnet run --project backend/SafeZoneVision.API
```

### 5. Sağlık Kontrolü (`/health`)

Yeni bir PowerShell penceresinde API'nin ayakta olduğunu ve veritabanına bağlanabildiğini doğrulayın:

```powershell
Invoke-RestMethod http://localhost:5080/health
```
