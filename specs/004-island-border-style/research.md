# Research: Island Frame / Border Style Presets

## Decision 1: Theme-Tokenized Aurora Gradient & Outer Multicolor Glow
- **Decision**: Define `BorderThinMono*`, `AuroraGlow*Color` (`Teal`, `Cyan`, `Blue`, `Magenta`, `Amber`), `BorderAuroraGlow`, and stroke-width tokens (`BorderThinMonoStrokeThickness`, `BorderAuroraGlowStrokeThickness`) in `ThemeTokens.xaml`. Render the `AuroraGlow` outer halo on a non-hit-testable `AuroraGlowPath` (`Fill="Transparent"`, `Stroke` synced to animated aurora brush, `BlurEffect` radius `10`) inside `AuroraGlowHost` behind `NotchSurfacePath`.
- **Rationale**: WPF `DropShadowEffect` only supports a single flat monochrome color, whereas `BlurEffect` on a thickened transparent-fill stroke casts a true multicolor aurora ambient halo around the exact capsule perimeter (matching `Teal -> Cyan -> Blue -> Magenta -> Amber`). Excluding the capsule interior via `AuroraGlowHost.Clip` prevents darkening `Glassmorphism` surfaces.
- **Alternatives Considered**: Single-color `DropShadowEffect` (rejected: loses spectrum halo), shader effects (rejected: extra asset/pipeline complexity).

## Decision 2: Shimmer Rotation & Reduced Motion
- **Decision**: Animate a `RotateTransform` (`CenterX = 0.5, CenterY = 0.5`) on `RelativeTransform` of `IslandWindow`'s cloned aurora `LinearGradientBrush` via GPU-accelerated `Storyboard` (`0 -> 360`, 7s repeat forever). Pause/stop and reset `Angle = 0` immediately when `IsReducedMotionEnabled` is true, `BorderStyle != AuroraGlow`, `_isSwallowed`, or `_renderedState` is `Fullscreen`/`Suspended`.
- **Rationale**: Zero C# per-frame timers, leaves `IsMotionAnimationActive` (`_motionHookAttached`) intact for shell morphs, and guarantees zero idle GPU work when hidden/reduced-motion.

## Decision 3: Layered Window Glow Padding & `WM_NCHITTEST`
- **Decision**: Expand `ResolveCurrentPadding` (`GlowPadSideDip = 16`, `GlowPadBottomDip = 16`, `GlowPadTopDip = 14` when floating/edge-docked or non-top edge, `0` top when Top `DockedNotch`) whenever `_borderStyle == IslandBorderStyle.AuroraGlow` (`!_isSwallowed`). Keep `AuroraGlowHost.IsHitTestVisible = false` and `HitTestInteractiveSurfaceDip` checking `NotchSurfacePath.Data` only.
- **Rationale**: Prevents `BlurEffect` clipping at layered window bounds while preserving `HTTRANSPARENT` click-through outside the actual capsule contour.
