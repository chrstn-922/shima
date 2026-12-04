# Feature Specification: Island Frame / Border Style Presets

**Feature Branch**: `004-island-border-style`  
**Created**: 2026-12-04  
**Status**: Approved  
**Input**: User description: "Add Island Frame / Border Style presets (Classic, ThinMono, AuroraGlow) across Shima's island shell, theme tokens, and Settings UI."

## User Scenarios & Testing *(mandatory)*

### User Story 1 - Switch and Persist Island Border Styles (Priority: P1)

Users can choose between `Classic`, `Thin mono`, and `Aurora + glow` frame styles for the Dynamic Island in Settings and have their choice apply live and persist across restarts.

**Why this priority**: Border preset selection and persistence form the core user-facing capability.

**Independent Test**: Persist each `IslandBorderStyle` value, reload preferences, and verify `AppPreferencesSnapshot` and live shell theme updates match.

**Acceptance Scenarios**:

1. **Given** a fresh Shima configuration, **When** preferences load, **Then** `BorderStyle` defaults to `Classic` and preserves existing `SolidDark` hairline / `Glassmorphism` full-perimeter specular rim behavior.
2. **Given** Settings Appearance is open, **When** the user selects `Thin mono` or `Aurora + glow`, **Then** the preference saves immediately and updates both the live miniature preview and the active desktop island shell.

---

### User Story 2 - Render Full-Perimeter Thin Mono & Animated Aurora + Glow Across All Shell Modes (Priority: P1)

The island shell renders crisp `1px` monochrome outlines (`ThinMono`) or a multi-stop aurora spectrum border with outer ambient glow (`AuroraGlow`) across Docked Notch, Floating Pill, Edge Dock (all 4 screen edges), collapsed, active, notification, and expanded states—without clipping glow, blocking click-through outside the capsule, or breaking existing gestures.

**Why this priority**: Visual fidelity, click-through hit-testing accuracy, and gesture safety across shell geometries are essential for desktop usability.

**Independent Test**: Render `IslandWindow` across Docked Notch, Floating Pill, Edge Dock, Collapsed, and Expanded under both `SolidDark` and `Glassmorphism`, inspecting border stroke, outer glow bounds/padding, `WM_NCHITTEST` pass-through outside the capsule, and reduced-motion behavior.

**Acceptance Scenarios**:

1. **Given** `ThinMono` is selected, **When** the island is collapsed or expanded in `SolidDark` or `Glassmorphism`, **Then** a crisp high-contrast `1px` monochrome border outlines the capsule without opaque interior darkening.
2. **Given** `AuroraGlow` is selected under normal motion, **When** the island is visible on screen, **Then** a teal/cyan/blue/magenta/warm-amber gradient rim and soft outer ambient glow render without clipping at the layered window edge, with smooth gradient rotation/shimmer, while points outside the capsule remain `HTTRANSPARENT`.
3. **Given** `AuroraGlow` is selected and `IsReducedMotionEnabled` is enabled, **When** the island renders or reduced motion toggles live, **Then** shimmer stops cleanly and the border stays a static aurora gradient.

---

### User Story 3 - Live Miniature Preview in Settings Appearance (Priority: P2)

Switching `Border style` (`Classic`, `Thin mono`, `Aurora + glow`) in Settings -> Appearance updates the miniature Dynamic Island preview stage immediately alongside `Island style`, `Screen edge`, and `Surface style`.

**Why this priority**: Instant visual feedback in Settings avoids trial-and-error tuning on the desktop shell.

**Independent Test**: Toggle border style radios in Settings and assert preview capsule stroke/glow/metadata update immediately without lag or disk errors.

**Acceptance Scenarios**:

1. **Given** Settings -> Appearance is visible, **When** selecting `Classic`, `Thin mono`, or `Aurora + glow`, **Then** the miniature capsule updates its border brush, stroke thickness, and ambient glow effect while preserving alignment for the chosen `IslandStyle`, `ScreenEdge`, and `SurfaceStyle`.

---

### Edge Cases

- Switching between `SolidDark` and `Glassmorphism` while `ThinMono` or `AuroraGlow` is active must keep Glassmorphism translucent (outer glow clip excludes capsule interior).
- Switching back from `ThinMono` or `AuroraGlow` to `Classic` must restore `BorderGlassmorphism` under Glassmorphism and `BorderHairline` under Solid Dark.
- Entering swallowed bump state (`Hide for now`) hides the outer glow cleanly and snaps `SwallowedBumpHandle` flush to the monitor edge (`Padding = 0`) with swipe-to-restore intact.
- Window occlusion (`Fullscreen`, `Suspended`, or swallowed) suspends `AuroraGlow` shimmer animations cleanly.
- Corrupted/out-of-range JSON values for `BorderStyle` normalize deterministically to `Classic`.

## Requirements *(mandatory)*

### Functional Requirements

- **FR-001**: System MUST define an `IslandBorderStyle` enum (`Classic = 0`, `ThinMono = 1`, `AuroraGlow = 2`) defaulting to `Classic` on `AppPreferencesSnapshot` and persisted `AppPreferences`.
- **FR-002**: System MUST normalize invalid serialized `BorderStyle` values to `Classic` on load/save.
- **FR-003**: Presentation theming MUST define all colors, brushes, stroke widths, and glow tokens in `ThemeTokens.xaml` with zero hardcoded hex colors in C# or other XAML files.
- **FR-004**: `IslandWindow` MUST apply `IslandBorderStyle` live across `DockedNotch`, `FloatingPill`, `EdgeDock`, collapsed, active, notification, and expanded states under both `SolidDark` and `Glassmorphism`.
- **FR-005**: `IslandWindow` MUST reserve sufficient outer window padding when `AuroraGlow` is active so the ambient glow never clips at the layered window bounds, while keeping `WM_NCHITTEST` `HTTRANSPARENT` outside the capsule path.
- **FR-006**: `AuroraGlow` MUST animate a subtle border gradient rotation/shimmer when motion is allowed, and freeze as a static aurora gradient when `IsReducedMotionEnabled` is true or when hidden/suspended.
- **FR-007**: Settings -> Appearance MUST expose a `Border style` segmented selector (`Classic`, `Thin mono`, `Aurora + glow`) updating `MiniIslandPreviewSurface` live and persisting via `IAppPreferencesService`.

### Key Entities

- **`IslandBorderStyle`**: Enumeration (`Classic`, `ThinMono`, `AuroraGlow`) representing capsule border visual preset.
- **`AppPreferencesSnapshot` / `AppPreferences`**: Persisted configuration model carrying `BorderStyle`.

## Success Criteria *(mandatory)*

### Measurable Outcomes

- **SC-001**: Preferences serialization round-trips all 3 `IslandBorderStyle` values and normalizes invalid tokens cleanly.
- **SC-002**: `IslandWindow` UI tests confirm distinct strokes across `Classic`, `ThinMono`, and `AuroraGlow`, non-clipped outer glow padding in `DockedNotch`/`FloatingPill`/`EdgeDock`, `HTTRANSPARENT` click-through outside the capsule, Glassmorphism non-darkening interior clip, and static aurora under `IsReducedMotionEnabled`.
- **SC-003**: Settings UI tests verify switching `Classic`, `Thin mono`, and `Aurora + glow` updates live preview and persists immediately.
- **SC-004**: Full solution builds (`Release`) with 0 warnings/errors and passes 100% of unit and UI tests.

## Assumptions

- Built-in color presets continue customizing `Classic` (`BorderHairline`); `ThinMono` and `AuroraGlow` layer cleanly on top of `SolidDark` and `Glassmorphism` surfaces.
