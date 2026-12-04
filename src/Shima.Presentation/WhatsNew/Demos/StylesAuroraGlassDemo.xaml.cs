using System.Windows;
using System.Windows.Controls;

namespace Shima.Presentation.WhatsNew.Demos;

public partial class StylesAuroraGlassDemo : WhatsNewDemoSceneBase
{
    public StylesAuroraGlassDemo()
    {
        InitializeComponent();
        AuroraOuterHalo.Effect = CreateAuroraOuterGlowEffect(1.0);
        IslandCapsule.Effect = CreateElevationShadowEffect(opacity: 0.45, blur: 18.0, depth: 6.0);
        SeekToTime(HeroKeyframeSeconds);
    }

    public override string Slug => "01-styles-aurora-glass";

    public override double DurationSeconds => 6.0;

    public override double HeroKeyframeSeconds => 4.6;

    protected override void OnReducedMotionUpdated(bool isReducedMotion)
    {
        PreviewWaveform.IsReducedMotionEnabled = isReducedMotion;
    }

    protected override void RenderAtTime(double seconds)
    {
        PreviewWaveform.IsReducedMotionEnabled = IsReducedMotionEnabled;

        // 0.0-1.4s: Solid Dark · Classic
        // 1.4-2.8s: Frosted Glass · Classic
        // 2.8-4.1s: Frosted Glass · Thin Mono
        // 4.1-6.0s: Frosted Glass · Aurora + Glow (rotating gradient shimmer)
        int activeStage;
        if (seconds < 1.4)
        {
            activeStage = 0;
            IslandCapsule.SetResourceReference(Border.BackgroundProperty, "SurfaceCollapsed");
            IslandCapsule.SetResourceReference(Border.BorderBrushProperty, "BorderHairline");
            IslandCapsule.BorderThickness = new Thickness(1.0);
            AuroraOuterHalo.Opacity = 0.0;
            PreviewWaveform.IsAuroraGlowActive = false;
            SubtitleLabel.Text = "Solid dark · Classic border";
            BackdropOrbLeft.Opacity = 0.14;
            BackdropOrbRight.Opacity = 0.12;
        }
        else if (seconds < 2.8)
        {
            activeStage = 1;
            IslandCapsule.SetResourceReference(Border.BackgroundProperty, "SurfaceGlassmorphism");
            IslandCapsule.SetResourceReference(Border.BorderBrushProperty, "BorderGlassmorphism");
            IslandCapsule.BorderThickness = new Thickness(1.0);
            AuroraOuterHalo.Opacity = 0.0;
            PreviewWaveform.IsAuroraGlowActive = false;
            SubtitleLabel.Text = "Frosted glass · Full-rim highlight";
            BackdropOrbLeft.Opacity = 0.34;
            BackdropOrbRight.Opacity = 0.30;
        }
        else if (seconds < 4.1)
        {
            activeStage = 2;
            IslandCapsule.SetResourceReference(Border.BackgroundProperty, "SurfaceGlassmorphism");
            IslandCapsule.SetResourceReference(Border.BorderBrushProperty, "BorderThinMono");
            IslandCapsule.BorderThickness = new Thickness(1.0);
            AuroraOuterHalo.Opacity = 0.0;
            PreviewWaveform.IsAuroraGlowActive = false;
            SubtitleLabel.Text = "Frosted glass · Thin mono border";
            BackdropOrbLeft.Opacity = 0.30;
            BackdropOrbRight.Opacity = 0.28;
        }
        else
        {
            activeStage = 3;
            var auroraProgress = SegmentProgress(seconds, 4.1, 6.0);
            var glowFade = EaseOutCubic(SegmentProgress(seconds, 4.1, 4.45));
            var angle = IsReducedMotionEnabled ? 28.0 : auroraProgress * 360.0;
            var rotatedAurora = CreateRotatedAuroraBrush(this, angle);

            IslandCapsule.SetResourceReference(Border.BackgroundProperty, "SurfaceGlassmorphism");
            IslandCapsule.BorderBrush = rotatedAurora;
            IslandCapsule.BorderThickness = new Thickness(1.5);
            AuroraOuterHalo.BorderBrush = rotatedAurora;
            AuroraOuterHalo.Opacity = 0.78 * glowFade;
            PreviewWaveform.IsAuroraGlowActive = true;
            SubtitleLabel.Text = "Frosted glass · Aurora + glow";
            BackdropOrbLeft.Opacity = 0.32;
            BackdropOrbRight.Opacity = 0.30;
        }

        ApplyChipHighlight(ChipSolid, activeStage == 0);
        ApplyChipHighlight(ChipGlass, activeStage == 1);
        ApplyChipHighlight(ChipThin, activeStage == 2);
        ApplyChipHighlight(ChipAurora, activeStage == 3);

        PreviewWaveform.ApplyDeterministicSampleTime(seconds);
    }

    private static void ApplyChipHighlight(Border chip, bool isSelected)
    {
        chip.SetResourceReference(
            Border.BackgroundProperty,
            isSelected ? "SettingsPrimaryButton" : "SurfaceSettingsCard");
        chip.SetResourceReference(
            Border.BorderBrushProperty,
            isSelected ? "SettingsPrimaryButton" : "SettingsBorderSubtle");

        if (chip.Child is TextBlock label)
        {
            label.SetResourceReference(
                TextBlock.ForegroundProperty,
                isSelected ? "SettingsPrimaryButtonText" : "SettingsTextMuted");
        }
    }
}
