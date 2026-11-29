# Feature Specification: Island Gestures, Edge Docking, Hide-For-Now, and Glassmorphism

**Feature Branch**: `003-island-gestures-dock-glass`
**Created**: 2026-11-29
**Status**: Ready
**Input**: User description: "Upgrade Shima's island shell with four connected features: 1. Pull-to-Detach & Push-to-Dock Gestures, 2. 'Hide for Now' Edge-Swallow & Bump Restore, 3. Horizontal Island at the Edge (Edge-Docking Mode), 4. Glassmorphism Surface Style Option."

## User Scenarios & Testing *(mandatory)*

### User Story 1 - Pull-to-Detach and Push-to-Dock Gestures (Priority: P1)

A user dragging the docked notch downward away from the screen edge pulls it free into a floating pill with smooth radius/ear/shadow morphing, and pushing a floating pill against a screen edge docks it back into notch/edge-docked mode, keeping settings synchronized.

**Why this priority**: Direct manipulation of the island position and form factor is the core physical interaction metaphor of Shima.
**Independent Test**: Drag docked notch past threshold -> morphs to floating pill and updates settings; drag floating pill to edge -> docks back into notch.

**Acceptance Scenarios**:
1. **Given** island in Docked Notch mode and `Lock Position` is disabled, **When** user drags the island away from the docked edge beyond detachment distance threshold, **Then** island breaks free into Floating Pill mode and Settings Island Style reflects Floating Pill.
2. **Given** island in Floating Pill mode and `Lock Position` is disabled, **When** user drags the island within docking snap distance of a screen edge, **Then** island snaps flush to edge and morphs into docked mode.
3. **Given** `Lock Position` is enabled, **When** user attempts to drag the island, **Then** detachment and position drag are prevented.

---

### User Story 2 - "Hide for Now" Edge-Swallow & Bump Restore (Priority: P2)

A user right-clicks the island to open a dark theme-tokenized context menu and clicks "Hide for now", causing the island to smoothly slide into the nearest docked screen edge leaving only a subtle clickable bump. Clicking the bump restores the island without losing state.

**Why this priority**: Users need a non-disruptive way to temporarily get screen space back without exiting or losing active media playback or developer tracking.
**Independent Test**: Right-click island -> select "Hide for now" -> island retracts to bump -> click bump -> island restores to compact state with active session intact.

**Acceptance Scenarios**:
1. **Given** island is visible in any state, **When** user right-clicks the island, **Then** a dark themed context menu opens showing `Hide for now`, `Settings`, `Notifications`, and `Quit Shima`.
2. **Given** context menu is open, **When** user clicks `Hide for now`, **Then** the island retracts flush into the nearest edge, leaving a subtle clickable bump peeking out.
3. **Given** island is swallowed into bump, **When** user clicks the bump, **Then** the island smoothly springs back to compact state with all active widgets intact.

---

### User Story 3 - Horizontal Edge Docking Across All Four Screen Edges (Priority: P3)

The island can be docked flush against Top, Bottom, Left, or Right screen edges while maintaining horizontal capsule orientation, expanding inward toward the screen center to avoid clipping across multi-monitor setups.

**Why this priority**: Supports custom desktop layouts and taskbar configurations on any display edge.
**Independent Test**: Set edge docking to Left/Right/Bottom -> island stays horizontal and docked flush; expanding widgets expand toward screen center without clipping off-screen.

**Acceptance Scenarios**:
1. **Given** edge dock preference set to Bottom, Left, or Right, **When** island renders in compact or collapsed companion mode, **Then** it rests flush against the configured edge horizontally.
2. **Given** island docked at an edge, **When** user expands the island, **Then** expansion animates inward away from the docked edge toward the display center.
3. **Given** island docked at any edge, **When** developer agent is working, **Then** bottom-edge progress sweep and click-through regions function without clipping.

---

### User Story 4 - Glassmorphism Surface Style Option (Priority: P4)

A user selects "Glassmorphism" in Settings, causing the island and context menu surfaces to render with a frosted dark acrylic blur, specular 1px border, and legible contrast, falling back cleanly to translucent tint when DWM blur is disabled.

**Why this priority**: Modern desktop aesthetics and customization while upholding contrast safeguards.
**Independent Test**: Toggle Surface Style in Settings -> live update between Solid Dark and Glassmorphism with contrast checks passing.

**Acceptance Scenarios**:
1. **Given** Settings window Appearance tab, **When** user switches Surface Style between Solid Dark and Glassmorphism, **Then** island immediately reflects frosted blur styling and setting persists.
2. **Given** Windows transparency or DWM blur is unavailable, **When** Glassmorphism is active, **Then** island applies translucent dark tint fallback maintaining AA contrast ratios.

---

### Edge Cases

- Rapid drag release right at the threshold distance must not leave island in indeterminate state.
- Clicking "Hide for now" while expanded must collapse and swallow cleanly.
- Multi-monitor DPI change during swallowed bump state must recalculate bump position on correct monitor edge.
- Reduced motion mode must snap all detach, dock, swallow, and bump restore animations in 0ms.

## Requirements *(mandatory)*

### Functional Requirements

- **FR-001**: System MUST support pull-to-detach from docked edge into floating pill when pull distance exceeds threshold (default 24px) when `Lock Position` is false.
- **FR-002**: System MUST support push-to-dock from floating pill to screen edge when edge proximity is within snap threshold (default 20px) when `Lock Position` is false.
- **FR-003**: System MUST keep `AppPreferences.IslandStyle` synchronized when changed via pull-to-detach or push-to-dock.
- **FR-004**: System MUST disable pull-to-detach and push-to-dock when `Lock Position` is enabled.
- **FR-005**: System MUST provide a right-click context menu on the island with items: `Hide for now`, `Settings`, `Notifications`, `Quit Shima`, styled with theme tokens.
- **FR-006**: System MUST smoothly swallow the island into the docked/nearest edge on `Hide for now`, displaying a small clickable bump handle.
- **FR-007**: System MUST restore the island to compact state upon clicking the swallowed bump handle without terminating or disrupting active widget sessions.
- **FR-008**: System MUST support horizontal island edge docking on Top, Bottom, Left, and Right screen edges.
- **FR-009**: System MUST expand widgets inward toward screen center from any docked edge without off-screen clipping.
- **FR-010**: System MUST provide a `SurfaceStyle` preference (`SolidDark` or `Glassmorphism`) persisted across restarts.
- **FR-011**: System MUST apply frosted backdrop blur and specular border in Glassmorphism mode, falling back to translucent tint when DWM blur is unavailable.
- **FR-012**: System MUST snap all new morphing, swallowing, and restore transitions immediately when `IsReducedMotionEnabled` is true.

### Key Entities

- **SurfaceStyle**: Enumeration (`SolidDark`, `Glassmorphism`) governing island and popup background rendering.
- **ScreenEdge**: Enumeration (`Top`, `Bottom`, `Left`, `Right`) defining the dock anchor edge.
- **SwallowedState**: Shell state indicating island is retracted into edge bump handle.

## Success Criteria *(mandatory)*

### Measurable Outcomes

- **SC-001**: Pull-to-detach and push-to-dock transitions complete within 250ms with 60fps fluidity (or 0ms under reduced motion).
- **SC-002**: Hide-for-now swallow and bump restore retain 100% of media and developer activity state.
- **SC-003**: Island docked on Left/Right/Bottom edges has 0px off-screen clipping across 100%, 125%, 150%, 200% Windows display scaling.
- **SC-004**: Glassmorphism surface maintains at least 4.5:1 text contrast ratio over both #000000 and #FFFFFF backgrounds.

## Assumptions

- Standard Windows 11 DWM composition APIs (`SetWindowCompositionAttribute` / AccentPolicy) or Acrylic brushes are accessible in WPF with HWND interop.
- Left/Right edge docking maintains horizontal island capsule geometry rather than rotating vertically.
- "Hide for now" bump width is approximately 40-56px and 6-8px protrusion from edge for easy click targeting.
