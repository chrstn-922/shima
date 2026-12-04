# Feature Specification: What's New Showcase & Promo Recorder

**Feature Branch**: `005-whats-new-showcase`

**Created**: 2026-12-04

**Status**: Approved

**Input**: User description: "Build a 'What's new with Shima?' window for v1.1.0 with live looping WPF mini-demos (using real Shima controls and theme tokens) plus an automated frame-by-frame MP4/GIF/PNG recorder script for release promos."

## User Scenarios & Testing *(mandatory)*

### User Story 1 - Explore v1.1.0 Highlights in Interactive Window (Priority: P1)

Users upgrading to or installing Shima v1.1.0 see a welcoming "What's new with Shima?" window featuring 6 live visual mini-demos and plain-language explanations, and can step through or dismiss it effortlessly.

**Why this priority**: Directly introduces users to major visual and gesture capabilities that might otherwise remain hidden (pull-to-detach, right-click Hide for now, Aurora + Glow borders, live waveform, Settings preview, and real-time task progress).

**Independent Test**: Open the "What's new with Shima?" window, step across all 6 slides via Next/Back, press `Got it` or `Esc`, and verify every demo renders cleanly without errors and stops all background motion on close.

**Acceptance Scenarios**:

1. **Given** a first-run or upgraded v1.1.0 session, **When** Shima finishes launching the Dynamic Island, **Then** the "What's new with Shima?" window opens once non-blockingly at Slide 1 and records the seen version so subsequent launches do not re-open it for the same version.
2. **Given** the "What's new with Shima?" window is open, **When** the user navigates with `Next` and `Back` across Slides 1–6, **Then** only the active slide animates, progress dots update, Slide 6 displays `Got it`, and pressing `Got it`, the close button, or `Esc` closes the window and halts all animations.
3. **Given** Windows Reduced Motion is enabled or toggled live, **When** viewing any slide, **Then** looping motion pauses immediately and displays that scene's clear static hero frame.

---

### User Story 2 - Reopen What's New Anytime from Settings (Priority: P2)

Users who dismissed the initial tour can reopen "What's new with Shima?" on demand from Settings -> About.

**Why this priority**: Gives users a discoverable, non-intrusive way to revisit gesture tips and visual highlights at their own pace.

**Independent Test**: Open Settings, select About, click `"What's new"`, and verify the showcase window opens or activates cleanly.

**Acceptance Scenarios**:

1. **Given** Settings is open on the About section, **When** the user clicks `"What's new"`, **Then** the "What's new with Shima?" window opens at Slide 1 (or brings an existing open instance to the front).

---

### User Story 3 - Generate Promo Assets Deterministically (Priority: P3)

Maintainers preparing release announcements can run one script to capture crisp 16:9 PNG hero thumbnails, MP4 videos, and palette-optimized GIFs directly from the 6 live demo scenes.

**Why this priority**: Guarantees promotional visuals match the exact shipped UI tokens and controls with zero screen-recording jitter or manual editing.

**Independent Test**: Run the opt-in recorder with `SHIMA_RECORD_WHATSNEW=1` and verify all 6 scenes render deterministic frames and produce non-empty PNGs (plus MP4/GIF when `ffmpeg` is installed, or a clear install hint when absent) while normal test runs skip recording.

**Acceptance Scenarios**:

1. **Given** `SHIMA_RECORD_WHATSNEW` is unset, **When** running the standard test suite, **Then** the recorder runner exits immediately without writing promotional files or slowing down test execution.
2. **Given** `SHIMA_RECORD_WHATSNEW=1`, **When** running the recorder script, **Then** all 6 scenes render at `960x540` across 30 FPS time steps into `artifacts/whats-new/` with `<slug>.png` thumbnails and optional `<slug>.mp4` / `<slug>.gif` encodings.

### Edge Cases

- Upgrading from an older version (e.g., `1.0.2` to `1.1.0`) vs. launching the same `1.1.0` build a second time with a 4-part assembly version (`1.1.0.0` normalized to `1.1.0`).
- Switching slides rapidly or closing the window mid-loop must leave zero active timers or animation clocks running.
- Aurora outer ambient glow inside demo scenes must have generous stage padding so glow halos never clip against container edges.
- Running the promo recorder on a machine without `ffmpeg` installed must preserve generated PNG keyframes and print a clear single-line installation hint rather than failing.

## Requirements *(mandatory)*

### Functional Requirements

- **FR-001**: System MUST provide 6 self-contained showcase scenes covering: (1) Styles & Glowing Borders, (2) Float & Side-Edge Docking, (3) Live Music & Video Bars, (4) Hide for Now & Restore, (5) Cleaner Settings with Live Preview, and (6) Real-Time Task Progress.
- **FR-002**: Every showcase scene MUST support both live looping playback and deterministic time-seeking to any timestamp within its duration, using centralized theme tokens exclusively with zero hardcoded color hex values.
- **FR-003**: Every showcase scene MUST pause live animation and display a clear hero keyframe whenever Reduced Motion is active, and MUST stop all timers immediately when hidden, switched away, or closed.
- **FR-004**: System MUST present a paginated dark-themed "What's new with Shima?" window with a `v1.1.0` version badge, top-right close button, `Esc` shortcut, progress dots, `Back`/`Next` navigation, plain layman's-terms headlines and descriptions, and a `Got it` completion button on the final slide.
- **FR-005**: System MUST persist the last seen What's New version in local user preferences and automatically open the window once after startup when the normalized `Major.Minor.Patch` app version differs from the stored version.
- **FR-006**: System MUST expose a `"What's new"` action in Settings -> About that opens or focuses the showcase window at any time.
- **FR-007**: System MUST provide an opt-in automated capture workflow outputting `960x540` PNG hero frames and (when `ffmpeg` is available) H.264 MP4 and two-pass palette GIF files into git-ignored `artifacts/whats-new/`.

### Key Entities

- **Demo SceneDescriptor / Slide**: Pairs a scene slug, duration, hero keyframe timestamp, layman headline, description copy, and live scene control.
- **User Preference (`LastSeenWhatsNewVersion`)**: Normalized semantic version string (`Major.Minor.Patch`, empty by default) persisted locally in `settings.json`.

## Success Criteria *(mandatory)*

### Measurable Outcomes

- **SC-001**: Users can step through all 6 slides and dismiss the showcase in under 15 seconds with 100% plain-language copy and zero developer jargon.
- **SC-002**: Closing the showcase window or enabling Reduced Motion drops showcase timer/animation CPU activity to 0% immediately.
- **SC-003**: Upgrading to or freshly launching a version triggers automatic display exactly once per normalized `Major.Minor.Patch` release (0 duplicate popups on subsequent launches of the same version).
- **SC-004**: All 6 scenes render deterministically at `960x540` with zero clipped glow edges and zero uncaught errors in automated verification.

## Assumptions

- Automatic startup display occurs non-blockingly after the primary Dynamic Island window has initialized so shell readiness is never delayed.
- Normalized version comparison uses `Major.Minor.Patch` (e.g., `1.1.0`) so build metadata or trailing `.0` file-version segments do not cause repeat popups.
