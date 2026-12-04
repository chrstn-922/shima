# Data Model: What's New Showcase & Promo Recorder

## 1. `AppPreferences` / `AppPreferencesSnapshot` Addition
- **Field**: `LastSeenWhatsNewVersion` (`string`, default `""`, never null after normalization).
- **Normalization**: Trimmed string; invalid or whitespace values normalize to `""`.
- **Version Comparison (`WhatsNewVersionGate`)**:
  - `NormalizeVersion(string? raw)` extracts `Major.Minor.Patch` (e.g., `"v1.1.0.0"` -> `"1.1.0"`).
  - `ShouldShowWhatsNew(string? runningVersion, string? lastSeenVersion)` returns `true` when normalized `runningVersion` is non-empty and differs ordinally from normalized `lastSeenVersion`.

## 2. `IWhatsNewDemoScene` Contract (`Shima.Presentation.WhatsNew.Demos`)
- `string Slug { get; }` — URL/filename-safe identifier (e.g., `"01-styles-aurora-glass"`).
- `double DurationSeconds { get; }` — Loop cycle length in seconds (`> 0`).
- `double HeroKeyframeSeconds { get; }` — Timestamp rendered statically when `IsReducedMotionEnabled == true` and exported as `<slug>.png`.
- `bool IsLiveLoopRunning { get; }` — True only while live playback timer is active.
- `void SetReducedMotion(bool isReducedMotion)` — Pauses live loop and snaps to `HeroKeyframeSeconds` when `true`; resumes live loop if active when `false`.
- `void StartLiveLoop()` — Starts live loop (or renders `HeroKeyframeSeconds` if Reduced Motion is enabled).
- `void StopLiveLoop()` — Stops live timer immediately (0% idle CPU).
- `void SeekToTime(double seconds)` — Deterministically updates all visual properties for timestamp `seconds` (`[0, DurationSeconds)`).

## 3. `WhatsNewSlideDescriptor` (`Shima.Presentation.WhatsNew`)
- `int Index` (`0..5`)
- `string Slug`
- `string Title`
- `string Description`
- `Func<IWhatsNewDemoScene> SceneFactory`
