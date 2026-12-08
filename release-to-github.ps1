# ==============================================================================
# Script Otomatis Rilis GitHub untuk SIAP-Print-Tailscale (100% C# .NET)
# ==============================================================================
$ErrorActionPreference = "Stop"

$repoDir = "C:\Repo\SIAP-Print-Tailscale"
Set-Location $repoDir

$ghExe = "C:\Users\user\AppData\Local\GitHubCLI\bin\gh.exe"
if (-not (Test-Path $ghExe)) {
    $ghExe = "gh"
}

Write-Host "==========================================================" -ForegroundColor Cyan
Write-Host " 🚀 MEMULAI PROSES RILIS GITHUB: SIAP-PRINT-TAILSCALE" -ForegroundColor Cyan
Write-Host "==========================================================" -ForegroundColor Cyan

# 1. Cek Autentikasi GitHub
Write-Host "[1/4] Memeriksa status login GitHub CLI..." -ForegroundColor Yellow
$authStatus = & $ghExe auth status 2>&1
if ($LASTEXITCODE -ne 0) {
    Write-Host "⚠️ Anda belum login ke GitHub CLI. Membuka jendela login di browser..." -ForegroundColor Yellow
    & $ghExe auth login --web -h github.com -p https
}

# 2. Cek apakah repositori sudah ada di GitHub
Write-Host "[2/4] Sinkronisasi repositori ke GitHub..." -ForegroundColor Yellow
$repoCheck = & $ghExe repo view "fiqri1010/SIAP-Print-Tailscale" 2>&1
if ($LASTEXITCODE -ne 0) {
    Write-Host "Mendaftarkan repositori publik baru 'SIAP-Print-Tailscale' di GitHub..." -ForegroundColor Green
    & $ghExe repo create "SIAP-Print-Tailscale" --public --source=. --remote=origin --push
}
else {
    Write-Host "Mendorong commit terbaru ke GitHub..." -ForegroundColor Green
    git push -u origin master
}

# 3. Dapatkan Versi dari Project C# .NET
$csprojPath = Join-Path $repoDir "src-csharp\SIAP-Print-Tailscale.csproj"
$version = "2.3.6"
if (Test-Path $csprojPath) {
    [xml]$xml = Get-Content $csprojPath
    $verNode = $xml.SelectSingleNode("//Version")
    if ($verNode) {
        $version = $verNode.InnerText.Trim()
    }
}
$tag = "v$version"
$dateStr = Get-Date -Format "dd MMMM yyyy, HH:mm:ss"
$gitHash = (git rev-parse --short HEAD)

$releaseNotes = @"
# 🖨️ SIAP Print Tailscale $tag — Production Release

> **Waktu Rilis:** $dateStr (WIB)  
> **Platform Target:** Windows 10 / Windows 11 (x64)  
> **Arsitektur:** 100% C# .NET 8 Standalone (Ultra-Low Memory Edition)  
> **Commit Hash:** $gitHash  
> **Distribusi:** Windows Setup Installer & Portable Standalone Single-File

---

## 🚀 Ringkasan Fitur & Pembaruan Rilis $tag

### 1. 📱 QR Code Pengaturan Jaringan Mobile (1x Scan)
- Menambahkan tombol **QR Setting Mobile** di kartu **Koneksi & Jaringan (SIAP NEO)** serta menu System Tray.
- Menghasilkan QR Code standar **ISO/IEC 18004** (zero-dependency) yang menyandikan seluruh konfigurasi jaringan & printer (`funnelUrl`, `tailscaleIp`, `lanIp`, `port`, `printerName`, `hostname`, `mode`) dalam format JSON `siap-print-config` v1.
- Dilengkapi tombol **Salin JSON Setting** dan **Segarkan QR** untuk memudahkan penyalinan ke perangkat mobile SIAP NEO maupun Android Print Service.

### 2. ⬇️ Pembaruan Aplikasi Otomatis via Patch (In-App Auto-Updater)
- Menambahkan tombol **Cek Update** di header kanan atas dan menu System Tray (**Periksa Pembaruan...**).
- Memeriksa rilis terbaru secara otomatis di latar belakang dari GitHub Releases dan menyorot tombol bila versi baru tersedia.
- Mengunduh patch executable langsung di dalam aplikasi (dengan progress bar & validasi berkas PE), menimpa executable lama secara aman, lalu menyalakan ulang aplikasi secara otomatis.

### 3. 🛡️ Stabilitas & Perbaikan Sebelumnya
- Mempertahankan seluruh peningkatan v2.3.x: sinkronisasi riwayat cetak real-time, Named Mutex lintas-proses, isolasi port 1234 eksklusif, dan deteksi status printer real-time.

---

## 📦 Berkas Rilis
- **SIAP-Print-Tailscale-$tag-Setup.exe** (Installer Resmi Windows, otomatis buat pintasan, Boot Task, dan kelola proses lama)
- **SIAP-Print-Tailscale-$tag-windows-x64.exe** (Single Portable Executable, langsung pakai tanpa instalasi)

---
*KPU Bea dan Cukai Tipe A Tanjung Priok • SIAP NEO Ecosystem*
"@

$notesFile = "$env:TEMP\siap_release_notes.md"
$releaseNotes | Out-File -FilePath $notesFile -Encoding utf8

# 4. Buat Rilis di GitHub beserta File Executable
Write-Host "[3/4] Menerbitkan Rilis $tag ke GitHub Releases..." -ForegroundColor Yellow

$releaseFiles = @()
$setupExe = Join-Path $repoDir "SIAP-Print-Tailscale-$tag-Setup.exe"
if (Test-Path $setupExe) {
    $releaseFiles += $setupExe
}

$portableExe = Join-Path $repoDir "SIAP-Print-Tailscale-$tag-windows-x64.exe"
if (Test-Path $portableExe) {
    $releaseFiles += $portableExe
}

if ($releaseFiles.Count -eq 0) {
    $releaseFiles += (Join-Path $repoDir "SIAP-Print-Tailscale.exe")
}

& $ghExe release create $tag $releaseFiles `
    --repo "fiqri1010/SIAP-Print-Tailscale" `
    --title "SIAP Print Tailscale $tag - Production Release" `
    --notes-file $notesFile

Remove-Item $notesFile -Force -ErrorAction SilentlyContinue

Write-Host "==========================================================" -ForegroundColor Green
Write-Host " ✅ RILIS GITHUB BERHASIL DITERBITKAN!" -ForegroundColor Green
Write-Host " Link: https://github.com/fiqri1010/SIAP-Print-Tailscale/releases/tag/$tag" -ForegroundColor Green
Write-Host "==========================================================" -ForegroundColor Green
