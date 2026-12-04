# Research: What's New Showcase & Promo Recorder

## Decision 1: Unified Deterministic `SeekToTime(double seconds)` Driving Both Live Loops and Frame Capture
- **Decision**: Implement a shared `WhatsNewDemoSceneBase` (`UserControl` implementing `IWhatsNewDemoScene` and `IReducedMotionAware`) where each of the 6 scenes implements pure time-indexed state evaluation in `SeekToTime(double seconds)`. Live playback uses a single `DispatcherTimer` (~60 FPS) advancing elapsed seconds modulo `DurationSeconds` ONLY while the scene is active, visible, and `IsReducedMotionEnabled == false`.
- **Rationale**: Eliminates drift between live WPF Storyboards and offline frame capture, guarantees instant 0% idle CPU when paused/closed by stopping a single timer, and enables jitter-free off-screen `RenderTargetBitmap` stepping at 30 FPS without requiring an HWND media clock.
- **Alternatives considered**: Separate WPF Storyboards for live playback and manual property setters for video capture (rejected due to duplicated logic and off-screen Storyboard clock nondeterminism).

## Decision 2: Embedding Real `AudioWaveformVisualizer` in `NowPlayingLiveDemo`
- **Decision**: Reference `Shima.Widgets.NowPlaying` from `Shima.Presentation` (one-way dependency; `Shima.Widgets.NowPlaying` depends only on `Shima.Core`) and add `ApplyDeterministicSampleTime(double seconds)` to `AudioWaveformVisualizer` using its exact `BarSpecs` sine curves.
- **Rationale**: Reuses the genuine shipped `AudioWaveformVisualizer` control and `WaveformAuroraBrush` / glow tokens with zero code duplication and zero circular dependencies.
- **Alternatives considered**: Duplicating a mock 5-bar waveform inside `Shima.Presentation` (rejected; violates DRY and could visually diverge).

## Decision 3: Normalized `Major.Minor.Patch` Version Gate (`LastSeenWhatsNewVersion`)
- **Decision**: Add `LastSeenWhatsNewVersion` (`string`, default `""`) to `AppPreferencesSnapshot`, `AppPreferences`, `AppPreferencesStore`, and `AppPreferencesService`, plus a helper `WhatsNewVersionGate.NormalizeVersion` / `ShouldShowWhatsNew(currentVersion, lastSeenVersion)`.
- **Rationale**: Assembly versions often carry 4 components (`1.1.0.0`) while release tags use 3 (`1.1.0`); normalizing to `Major.Minor.Patch` guarantees deterministic single-trigger behavior across portable, installer, and MSIX builds.
- **Alternatives considered**: Boolean `HasSeenV110WhatsNew` flag (rejected; would require new schema fields on every future release).

## Decision 4: Opt-In Off-Screen `RenderTargetBitmap` + `ffmpeg` Two-Pass Encoding
- **Decision**: Gate `WhatsNewRecorderTests` behind `SHIMA_RECORD_WHATSNEW=1` (`[Trait("Category", "WhatsNewRecord")]`), render `960x540` frames into PNGs, always write `<slug>.png` hero thumbnails at `HeroKeyframeSeconds`, and invoke `ffmpeg` when available on `PATH` for `libx264` (`yuv420p`, `-crf 18`, `+faststart`) MP4s and two-pass `palettegen`/`paletteuse` GIFs.
- **Rationale**: Keeps `dotnet test` fast, adds zero NuGet dependencies, produces crisp Aurora gradients without GIF banding, and degrades gracefully with a clear `winget install Gyan.FFmpeg` hint if `ffmpeg` is absent.
- **Alternatives considered**: Bundling a third-party .NET video encoding package (rejected per Constitution Principle I minimal-dependency rule).
