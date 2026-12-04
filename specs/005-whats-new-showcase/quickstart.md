# Quickstart: What's New Showcase & Promo Recorder

## 1. Build & Run All Automated Tests
```powershell
dotnet build Shima.sln -c Release
dotnet test Shima.sln -c Release --no-build -m:1
```

## 2. Launch What's New Showcase in App
- Launch `Shima.App.exe` on a profile where `LastSeenWhatsNewVersion` differs from `1.1.0` — `"What's new with Shima?"` opens automatically once.
- Or open **Settings -> About** and click **What's new** at any time.

## 3. Record Promotional MP4 / GIF / PNG Assets
```powershell
powershell -ExecutionPolicy Bypass -File .\scripts\record-whats-new.ps1 -Format all -Fps 30
```
Outputs are written to `artifacts/whats-new/`:
- `01-styles-aurora-glass.{png,mp4,gif}`
- `02-dock-and-float.{png,mp4,gif}`
- `03-now-playing-live.{png,mp4,gif}`
- `04-hide-for-now.{png,mp4,gif}`
- `05-settings-redesign.{png,mp4,gif}`
- `06-dev-progress-bar.{png,mp4,gif}`
