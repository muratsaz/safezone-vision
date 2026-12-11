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

`.env` dosyası henüz yoksa `.env.example` dosyasından oluşturun ve kendi güçlü yerel geliştirme parolalarınızı `.env` içine girin (`.env` dosyası `.gitignore` ile hariç tutulmuştur; mevcut `.env` dosyanızın üzerine yazılmaz):

```powershell
if (-not (Test-Path .env)) {
    Copy-Item .env.example .env
}
```

`.env` içinde `MSSQL_SA_PASSWORD` ve `ConnectionStrings__DefaultConnection` içindeki `Password` alanını doldurduktan sonra değerleri mevcut PowerShell oturumuna yükleyin:

```powershell
Get-Content .env | ForEach-Object {
    if ($_ -match '^\s*([^#][^=]+)=(.*)$') {
        [System.Environment]::SetEnvironmentVariable($matches[1].Trim(), $matches[2].Trim(), "Process")
    }
}
```

### 2. SQL Server Konteynerini Başlatma

Depo kök dizininden çalıştırın (SQL Server varsayılan olarak yalnızca `127.0.0.1:${MSSQL_PORT:-14333}` üzerinde yayımlanır):

```powershell
docker compose up -d
```

Konteynerin sağlık durumunun (`healthy`) olmasını doğrulayın:

```powershell
docker compose ps
```

### 3. Veritabanı Migration İşlemini Uygulama

`backend` dizinine geçin, yerel `dotnet-ef` aracını geri yükleyin ve migration'ları uygulayın:

```powershell
Push-Location backend
dotnet tool restore
dotnet ef database update --project SafeZoneVision.Infrastructure --startup-project SafeZoneVision.API
Pop-Location
```

### 4. Backend API'yi Çalıştırma

Depo **kök dizininden** API'yi başlatın:

```powershell
dotnet run --project backend/SafeZoneVision.API --urls http://localhost:5080
```

*(Alternatif olarak `backend` dizini içindeyseniz `dotnet run --project SafeZoneVision.API --urls http://localhost:5080` komutunu kullanabilirsiniz.)*

### 5. Sağlık Kontrolü (`/health`)

Yeni bir PowerShell penceresinde API'nin ayakta olduğunu ve veritabanına bağlanabildiğini doğrulayın:

```powershell
Invoke-RestMethod http://localhost:5080/health
```
