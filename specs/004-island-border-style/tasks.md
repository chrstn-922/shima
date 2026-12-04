# Tasks: Island Frame / Border Style Presets

## Phase 1: Contracts, Persistence & Theme Tokens
- [X] T001 Add `IslandBorderStyle` enum (`Classic`, `ThinMono`, `AuroraGlow`) and `BorderStyle` property to `AppPreferencesSnapshot` in `src/Shima.Core/Contracts/ISettingsServices.cs`
- [X] T002 Wire `BorderStyle` + `IslandBorderStyleJsonConverter` + normalization/mapping in `src/Shima.Infrastructure/Configuration/AppPreferencesStore.cs`, `SettingsServices.cs`, and `src/Shima.App/App.xaml.cs`
- [X] T003 Define `ThinMono` and `AuroraGlow` color, gradient, stroke-thickness, and glow tokens in `src/Shima.Presentation/Theming/ThemeTokens.xaml`

## Phase 2: Island Shell Rendering & Shimmer Lifecycle
- [X] T004 Add `AuroraGlowHost` / `AuroraGlowPath` visual glow layer to `src/Shima.Presentation/Shell/IslandWindow.xaml`
- [X] T005 Update `IslandWindow.xaml.cs` to accept/apply `IslandBorderStyle`, add glow padding in `ResolveCurrentPadding`, preserve `Glassmorphism` interior clip and `WM_NCHITTEST` bounds, and manage `AuroraGlow` shimmer vs `IsReducedMotionEnabled` / occluded states

## Phase 3: Settings UI & Miniature Preview
- [X] T006 Add `Border style` segmented selector (`Classic`, `Thin mono`, `Aurora + glow`) to Appearance section in `src/Shima.Presentation/Settings/SettingsWindow.xaml`
- [X] T007 Wire `SettingsWindow.xaml.cs` border style state, live save, and `MiniIslandPreviewSurface` preview updates (brush, thickness, ambient glow)

## Phase 4: Tests & Final Verification
- [X] T008 Add preference persistence round-trip/normalization test and comprehensive UI tests for `IslandWindow` & `SettingsWindow` border styles, glow padding, `WM_NCHITTEST`, and `IsReducedMotionEnabled`
- [X] T009 Run `dotnet build Shima.sln -c Release` and `dotnet test Shima.sln -c Release`, verify all tests pass, and mark tasks complete
