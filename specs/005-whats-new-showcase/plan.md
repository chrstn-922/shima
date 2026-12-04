# Implementation Plan: What's New Showcase & Promo Recorder

**Branch**: `005-whats-new-showcase` | **Date**: 2026-12-04 | **Spec**: [spec.md](spec.md)

## Summary
Deliver a dark-themed `"What's new with Shima?"` showcase window (`v1.1.0`) powered by 6 deterministic, token-styled live WPF mini-demos (`IWhatsNewDemoScene`), single-trigger version gating via `LastSeenWhatsNewVersion`, a reopen button in Settings -> About, and an opt-in 30 FPS `RenderTargetBitmap` + `ffmpeg` promotional MP4/GIF/PNG recorder.

## Technical Context
- **Language/Version**: C# 12 / .NET 8 (`net8.0-windows10.0.22621.0`)
- **Primary Dependencies**: WPF (`PresentationFramework`, `PresentationCore`, `WindowsBase`), existing Shima contracts/controls (`ConcaveNotchGeometryBuilder`, `AudioWaveformVisualizer`, `ThemeTokens.xaml`). Zero new NuGet packages.
- **Storage**: `AppPreferences` JSON (`config/settings.json` via `AppPreferencesStore`) for `LastSeenWhatsNewVersion`.
- **Testing**: xUnit + FluentAssertions + STA WPF test host (`Shima.Core.Tests`, `Shima.Infrastructure.Tests`, `Shima.UI.Tests`).

## Constitution Check
- **I. Architecture & Code Quality**: PASS — `WhatsNewVersionGate` in `Shima.Core`, persistence in `Shima.Infrastructure`, UI/scenes in `Shima.Presentation`, startup wiring in `Shima.App`, zero circular dependencies, zero new external packages.
- **II. Windows Integration**: PASS — Dark DWM window chrome, DPI-clean vector geometry, live OS `ReducedMotionChanged` hook.
- **III. Performance & Resource Efficiency**: PASS — Only active slide runs a single bounded timer; inactive slides, closed window, and Reduced Motion run at 0% CPU.
- **IV. Security & Privacy (Local-First)**: PASS — Strictly offline local JSON version preference; zero network traffic.
- **V. UX & Accessibility**: PASS — 100% `ThemeTokens.xaml` resources (zero raw hex), keyboard navigation (`Esc`, `Tab`, `Back`/`Next`/`Got it`), layman copy, full Reduced Motion support.

## Project Structure
- `src/Shima.Core/Contracts/ISettingsServices.cs` & `src/Shima.Core/Shell/WhatsNewVersionGate.cs`
- `src/Shima.Infrastructure/Configuration/AppPreferencesStore.cs` & `SettingsServices.cs`
- `src/Shima.Widgets/Shima.Widgets.NowPlaying/Views/AudioWaveformVisualizer.xaml.cs`
- `src/Shima.Presentation/Theming/ThemeTokens.xaml`
- `src/Shima.Presentation/WhatsNew/IWhatsNewDemoScene.cs` & `WhatsNewSlideCatalog.cs`
- `src/Shima.Presentation/WhatsNew/Demos/WhatsNewDemoSceneBase.cs` + 6 scene controls
- `src/Shima.Presentation/WhatsNew/WhatsNewWindow.xaml` & `.xaml.cs`
- `src/Shima.Presentation/Settings/SettingsWindow.xaml` & `.xaml.cs`
- `src/Shima.App/App.xaml.cs`
- `tests/Shima.UI.Tests/WhatsNewUiTests.cs` & `WhatsNewRecorderTests.cs`
- `scripts/record-whats-new.ps1`
