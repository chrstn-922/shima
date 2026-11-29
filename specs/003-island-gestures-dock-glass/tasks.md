# Tasks: Island Gestures, Edge Docking, Hide-For-Now, and Glassmorphism

## Phase 1: Setup & Contracts
- [ ] T001 Define `ScreenEdge` and `SurfaceStyle` enums in `src/Shima.Core/Contracts/ISettingsServices.cs`.
- [ ] T002 Update `AppPreferencesSnapshot` with `ScreenEdge` and `SurfaceStyle` fields.

## Phase 2: Foundational Core Geometry & Theming
- [ ] T003 Update `IslandPositionMath.cs` to support edge clamping, pull-to-detach thresholds, push-to-dock snapping, and multi-edge inward expansion.
- [ ] T004 Add Glassmorphism color and brush definitions to `src/Shima.Presentation/Theming/ThemeTokens.xaml`.

## Phase 3: Gestures & Morphing (US1)
- [ ] T005 Implement pull-to-detach and push-to-dock drag tracking in `IslandWindow.xaml.cs`.
- [ ] T006 Sync `AppPreferences.IslandStyle` on gesture completion and enforce `LockIslandPosition`.

## Phase 4: Hide-for-now & Bump Restore (US2)
- [ ] T007 Add dark context menu (`Hide for now`, `Settings`, `Notifications`, `Quit Shima`) to `IslandWindow.xaml`.
- [ ] T008 Implement edge swallow animation and bump handle restore trigger in `IslandWindow.xaml.cs`.

## Phase 5: Horizontal Edge Docking Across Edges (US3)
- [ ] T009 Implement flush horizontal edge docking on Top, Bottom, Left, and Right in `IslandWindow.xaml.cs`.
- [ ] T010 Align bottom-edge developer progress sweep and click-through hit-testing across all edges.

## Phase 6: Glassmorphism Surface Style (US4)
- [ ] T011 Implement DWM acrylic/backdrop blur application and live toggle in `IslandWindow.xaml.cs` and `ThemeTokens.xaml`.
- [ ] T012 Add translucent fallback when transparency is disabled.

## Phase 7: Verification & Tests
- [ ] T013 Update `IslandPositionMathTests.cs` and `IslandShellUiTests.cs` for gestures, bump swallow/restore, edge docking, and surface style.
- [ ] T014 Run `dotnet build Shima.sln -c Release` and `dotnet test Shima.sln -c Release`.
