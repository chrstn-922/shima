# Tasks: What's New Showcase & Promo Recorder

## Phase 1: Version Gate & Preferences Persistence
- [X] T001 Add `WhatsNewVersionGate` (`NormalizeVersion`, `ShouldShowWhatsNew`) in `src/Shima.Core/Shell/WhatsNewVersionGate.cs` and `LastSeenWhatsNewVersion` to `AppPreferencesSnapshot` in `src/Shima.Core/Contracts/ISettingsServices.cs`
- [X] T002 Persist and normalize `LastSeenWhatsNewVersion` in `src/Shima.Infrastructure/Configuration/AppPreferencesStore.cs` and `src/Shima.Infrastructure/Configuration/SettingsServices.cs`

## Phase 2: Shared Scene Infrastructure & 6 Deterministic Live Demos
- [X] T003 Add `ApplyDeterministicSampleTime(double)` to `AudioWaveformVisualizer`, add `IconInfo` / `IconSparkles` vector geometries in `ThemeTokens.xaml`, and reference `Shima.Widgets.NowPlaying` from `Shima.Presentation.csproj`
- [X] T004 Create `IWhatsNewDemoScene` and `WhatsNewDemoSceneBase` in `src/Shima.Presentation/WhatsNew/Demos/`
- [X] T005 [P] Implement `StylesAuroraGlassDemo`, `DockAndFloatDemo`, and `NowPlayingLiveDemo` in `src/Shima.Presentation/WhatsNew/Demos/`
- [X] T006 [P] Implement `HideForNowDemo`, `SettingsRedesignDemo`, and `DevProgressBarDemo` in `src/Shima.Presentation/WhatsNew/Demos/`

## Phase 3: What's New Window, Startup Trigger & Settings -> About Integration
- [X] T007 Build `WhatsNewSlideCatalog` and `WhatsNewWindow.xaml` / `.xaml.cs` with dark theme tokens, `v1.1.0` badge, `Esc` close, progress dots, `Back`/`Next`/`Got it`, and live `IReducedMotionAware` forwarding
- [X] T008 Add `About` section with `"What's new"` button in `src/Shima.Presentation/Settings/SettingsWindow.xaml` & `.xaml.cs`, and wire first-run/upgrade single-trigger + reopen callback in `src/Shima.App/App.xaml.cs`

## Phase 4: Automated Promo Recorder & Test Suite Verification
- [X] T009 Add opt-in `WhatsNewRecorderTests.cs` (`[Trait("Category", "WhatsNewRecord")]`) and `scripts/record-whats-new.ps1` (`-Format mp4|gif|png|all`, `-Fps 30`)
- [X] T010 Add Core/Infrastructure tests for `LastSeenWhatsNewVersion` + version gating and UI tests in `tests/Shima.UI.Tests/WhatsNewUiTests.cs` covering all 6 scenes, navigation, close cleanup, Reduced Motion, and `RenderTargetBitmap` determinism
- [X] T011 Run `dotnet build Shima.sln -c Release` and `dotnet test Shima.sln -c Release --no-build -m:1`, verify 0 failures, and mark all tasks `[X]`
