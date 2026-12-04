# Implementation Plan: Island Frame / Border Style Presets

**Branch**: `004-island-border-style` | **Date**: 2026-12-04 | **Spec**: [spec.md](file:///C:/Users/chris/Projects/shima/specs/004-island-border-style/spec.md)

## Summary
Add `IslandBorderStyle` (`Classic`, `ThinMono`, `AuroraGlow`) end-to-end across Core contracts, atomic JSON preferences, `ThemeTokens.xaml`, `IslandWindow` capsule + outer glow + reduced-motion shimmer, `SettingsWindow` Appearance UI + live preview stage, and automated Core/UI tests.

## Technical Context
- **Language/Framework**: C# (.NET 8), WPF (`net8.0-windows10.0.22621.0`), xUnit + FluentAssertions + FlaUI/STA harness
- **Primary Files**:
  - `src/Shima.Core/Contracts/ISettingsServices.cs`
  - `src/Shima.Infrastructure/Configuration/AppPreferencesStore.cs` & `SettingsServices.cs`
  - `src/Shima.App/App.xaml.cs`
  - `src/Shima.Presentation/Theming/ThemeTokens.xaml`
  - `src/Shima.Presentation/Shell/IslandWindow.xaml` & `IslandWindow.xaml.cs`
  - `src/Shima.Presentation/Settings/SettingsWindow.xaml` & `SettingsWindow.xaml.cs`
  - `tests/Shima.Infrastructure.Tests/AppearancePersistenceTests.cs` (or Core/Infra persistence test)
  - `tests/Shima.UI.Tests/IslandShellUiTests.cs`

## Constitution Check
- **Architecture & Theme Tokens**: All colors/gradients/thickness tokens live solely in `ThemeTokens.xaml`; Core/Infra remain WPF-free.
- **Performance & Motion**: Aurora gradient shimmer uses a single WPF Storyboard when active and pauses immediately under `IsReducedMotionEnabled`, swallowed, fullscreen, or suspended states.
- **Windows Integration**: Glow outer padding expands transparent layered window bounds (`Pad >= 14/16 DIP`) while `WM_NCHITTEST` uses `NotchSurfacePath.Data` strictly, preserving desktop click-through in the glow halo.

## Project Structure
- Contracts & preferences -> `Shima.Core`, `Shima.Infrastructure`, `Shima.App`
- Tokens, Shell rendering, Settings UI & Preview -> `Shima.Presentation`
- Tests -> `Shima.Infrastructure.Tests`, `Shima.UI.Tests`
