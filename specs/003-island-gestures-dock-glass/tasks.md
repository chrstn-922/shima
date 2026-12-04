# Tasks: Island Gestures, Edge Docking, Hide-For-Now, Glassmorphism, and Unslop Settings UI

## Phase 1: Setup & Contracts
- [X] T001 Define `ScreenEdge` and `SurfaceStyle` enums (plus `IslandStyle.EdgeDock`) in `src/Shima.Core/Contracts/ISettingsServices.cs`.
- [X] T002 Update `AppPreferencesSnapshot` with `DockEdge` and `SurfaceStyle` fields.

## Phase 2: Foundational Core Geometry & Theming
- [X] T003 Update `IslandPositionMath.cs` to support edge clamping, pull-to-detach thresholds, push-to-dock snapping, and multi-edge inward expansion.
- [X] T004 Add Glassmorphism color and brush definitions to `src/Shima.Presentation/Theming/ThemeTokens.xaml`.

## Phase 3: Gestures & Morphing (US1)
- [X] T005 Implement pull-to-detach and push-to-dock drag tracking in `IslandWindow.xaml.cs`.
- [X] T006 Sync `AppPreferences.IslandStyle` on gesture completion and enforce `LockIslandPosition`.

## Phase 4: Hide-for-now & Bump Restore (US2)
- [X] T007 Add dark context menu (`Hide for now`, `Settings`, `Notifications`, `Quit Shima`) to `IslandWindow.xaml`.
- [X] T008 Implement edge swallow animation and bump handle restore trigger in `IslandWindow.xaml.cs`.

## Phase 5: Horizontal Edge Docking Across Edges (US3)
- [X] T009 Implement flush horizontal edge docking on Top, Bottom, Left, and Right in `IslandWindow.xaml.cs`.
- [X] T010 Align bottom-edge developer progress sweep and click-through hit-testing across all edges.

## Phase 6: Glassmorphism Surface Style (US4)
- [X] T011 Implement DWM acrylic/backdrop blur application and live toggle in `IslandWindow.xaml.cs` and `ThemeTokens.xaml`.
- [X] T012 Add translucent fallback when transparency is disabled.

## Phase 7: Core & Shell Verification
- [X] T013 Update `IslandPositionMathTests.cs` and `IslandShellUiTests.cs` for gestures, bump swallow/restore, edge docking, and surface style.
- [X] T014 Run `dotnet build Shima.sln -c Release` and `dotnet test Shima.sln -c Release`.

## Phase 8: Port Verified Unslop HTML Reference into WPF Settings UI
- [X] T015 Add `IslandStyle.EdgeDock` support in `ISettingsServices.cs`, `AppPreferencesStore.cs`, and `IslandWindow.xaml.cs`.
- [X] T016 Map `:root` tokens, nested radii, typography, `ShimaMotion` reduced-motion helper, and reusable WPF control styles in `src/Shima.Presentation/Theming/ThemeTokens.xaml`.
- [X] T017 Rebuild `src/Shima.Presentation/Settings/SettingsWindow.xaml` and `.xaml.cs` with dark DWM chrome, `240px` grouped icon sidebar, 4-card General, live Appearance preview stage, and scannable Widgets cards while preserving all hosts and routing.
- [X] T018 [P] Unify embedded widget settings views (`NowPlaying`, `Developer`, `Inbox`, `Notes`, `Clipboard`, `VolumeMixer`, `FocusTimer`, `Clock`) with shared card and control styles.
- [X] T019 Add/update UI tests in `tests/Shima.UI.Tests` for section navigation, live `IslandStyle` / `ScreenEdge` / `SurfaceStyle` updates, widget configuration routing, and `IsReducedMotionEnabled` snapping.
- [X] T020 Run `dotnet build Shima.sln -c Release` and `dotnet test Shima.sln -c Release` until green.
