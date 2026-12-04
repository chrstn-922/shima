# Implementation Plan: Island Gestures, Edge Docking, Hide-For-Now, and Glassmorphism

**Branch**: `003-island-gestures-dock-glass` | **Date**: 2026-11-29 | **Spec**: [spec.md](./spec.md)

## Summary
Upgrade Shima with:
1. Pull-to-detach & push-to-dock gestures with continuous morph between DockedNotch and FloatingPill, respecting LockPosition and syncing Settings.
2. Dark theme context menu with "Hide for now" edge-swallow leaving a clickable bump peeking out, restoring without state loss.
3. Edge docking across Top, Bottom, Left, and Right screen edges with inward-expanding widgets and hit-test/progress compatibility.
4. Glassmorphism surface style toggle with backdrop blur/frosted acrylic and translucent fallback.

## Technical Context
- Language: C# 12 / .NET 8 WPF with HWND Interop
- Core math in `IslandPositionMath.cs` and `IslandWindow.xaml.cs`
- Theming in `ThemeTokens.xaml`, `AppearanceManager.cs`, `DefaultThemeTokenProvider.cs`
- Preferences in `AppPreferencesSnapshot`, `IAppPreferencesService`
- Native DWM interop in `Shima.WindowsInterop` / `OverlayWindowAdapter.cs`

## Architecture & Design
- `ScreenEdge` enum: `Top`, `Bottom`, `Left`, `Right`
- `SurfaceStyle` enum: `SolidDark`, `Glassmorphism`
- Gesture recognition in `IslandWindow.xaml.cs` on mouse drag
- Swallowed bump handle container in `IslandWindow.xaml`
- Clamping and placement math updated in `IslandPositionMath.cs` for Top/Bottom/Left/Right inward expansion


## Phase 8 Plan: Port Unslop HTML Reference into WPF Settings UI
- **ThemeTokens.xaml & ShimaMotion**: Add neutral Settings chrome text/hairline tokens (immune to island preset overrides), nested corner radius tokens (`16`/`12`/`8`/`6`/`4`), `ShimaMonoFontFamily`, and reusable styles (`ShimaSettingsCardStyle`, `ShimaToggleSwitchStyle` with `160ms` `CubicEase` slide and `0ms` `IsReducedMotionEnabled` snap, `ShimaSegmentedContainerStyle`, `ShimaSegmentedRadioStyle`, `ShimaComboBoxStyle`, `ShimaInputBoxStyle`, `ShimaPasswordBoxStyle`, `ShimaSliderStyle`, `ShimaActionButtonStyle`, `ShimaPrimaryButtonStyle`, `ShimaDangerButtonStyle`, `ShimaKeycapBorderStyle`).
- **SettingsWindow Chrome & Layout**: Apply Windows 11 dark DWM caption/border/corner attributes + PerMonitorV2 DPI handling; build `240px` grouped vector-icon sidebar (`Shell`, `Modules`, `System`) preserving `NavigationRail` `ListBoxItem` `AutomationId`s; build 4-card `General`, live-preview `Appearance` (`IslandStyle`, `ScreenEdge`, `SurfaceStyle`, `LockIslandPosition`, `ResetPosition`), and icon-row `Widgets` pane.
- **Embedded Widget Settings Views**: Restyle `NowPlaying`, `Developer`, `Inbox`, `Notes`, `Clipboard`, `VolumeMixer`, `FocusTimer`, and `Clock` settings views to consume shared card, row, switch, input, slider, and button tokens/styles.
- **Verification**: Add UI tests in `tests/Shima.UI.Tests` for section navigation, live `IslandStyle`/`ScreenEdge`/`SurfaceStyle` preview & shell updates, widget configuration routing, and `IsReducedMotionEnabled` `0ms` toggle/morph snapping; run `dotnet build Shima.sln -c Release` and `dotnet test Shima.sln -c Release`.
