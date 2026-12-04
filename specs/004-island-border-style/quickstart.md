# Quickstart Verification: Island Frame / Border Style Presets

1. Build solution: `dotnet build Shima.sln -c Release` (expect 0 warnings, 0 errors).
2. Run all tests: `dotnet test Shima.sln -c Release --no-build`.
3. Key test scenarios:
   - `AppPreferencesStore` & `AppPreferencesService`: round-trip `Classic`, `ThinMono`, `AuroraGlow`, and invalid fallback to `Classic`.
   - `IslandWindow`: verify `Classic`, `ThinMono`, `AuroraGlow` strokes/glow/padding across `DockedNotch`, `FloatingPill`, `EdgeDock`, Collapsed & Expanded, `SolidDark` & `Glassmorphism`, `WM_NCHITTEST` `HTTRANSPARENT` in outer glow pad, shimmer stops under `IsReducedMotionEnabled`, and `Hide for now` bump untouched.
   - `SettingsWindow`: verify Appearance `Border style` segmented radios update `MiniIslandPreviewSurface` and persist preferences cleanly.
