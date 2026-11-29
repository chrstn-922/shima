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
