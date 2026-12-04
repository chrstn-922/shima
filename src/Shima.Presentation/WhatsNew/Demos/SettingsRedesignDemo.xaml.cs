using System.Windows;
using System.Windows.Controls;

namespace Shima.Presentation.WhatsNew.Demos;

public partial class SettingsRedesignDemo : WhatsNewDemoSceneBase
{
    public SettingsRedesignDemo()
    {
        InitializeComponent();
        MiniPreviewGlow.Effect = CreateAuroraOuterGlowEffect(0.9);
        SeekToTime(HeroKeyframeSeconds);
    }

    public override string Slug => "05-settings-redesign";

    public override double DurationSeconds => 5.5;

    public override double HeroKeyframeSeconds => 3.5;

    protected override void RenderAtTime(double seconds)
    {
        // 0.0 - 1.3s: Solid Dark + Classic
        // 1.3 - 2.8s: Toggle flips ON -> Frosted Glass + Classic
        // 2.8 - 5.5s: Segmented selector switches to Aurora + glow -> Mini preview lights up in sync
        var toggleProgress = EaseOutCubic(SegmentProgress(seconds, 1.3, 1.65));
        var isGlassOn = seconds >= 1.45;

        GlassThumbTransform.X = Lerp(0.0, 20.0, toggleProgress);
        GlassToggleTrack.SetResourceReference(
            Border.BackgroundProperty,
            isGlassOn ? "SettingsPrimaryButton" : "SurfacePillButton");
        GlassToggleTrack.SetResourceReference(
            Border.BorderBrushProperty,
            isGlassOn ? "SettingsPrimaryButton" : "SettingsBorderSubtle");

        var isAurora = seconds >= 2.8;
        ApplySegmentState(SegClassic, !isAurora);
        ApplySegmentState(SegThin, false);
        ApplySegmentState(SegAurora, isAurora);

        MiniPreviewPill.SetResourceReference(
            Border.BackgroundProperty,
            isGlassOn ? "SurfaceGlassmorphism" : "SurfaceCollapsed");

        if (isAurora)
        {
            var glowIn = EaseOutCubic(SegmentProgress(seconds, 2.8, 3.2));
            var angle = IsReducedMotionEnabled ? 30.0 : SegmentProgress(seconds, 2.8, 5.5) * 240.0;
            var auroraBrush = CreateRotatedAuroraBrush(this, angle);

            MiniPreviewPill.BorderBrush = auroraBrush;
            MiniPreviewPill.BorderThickness = new Thickness(1.5);
            MiniPreviewGlow.BorderBrush = auroraBrush;
            MiniPreviewGlow.Opacity = 0.8 * glowIn;
            MiniPreviewLabel.Text = "Glass · Aurora + glow";
        }
        else if (isGlassOn)
        {
            MiniPreviewPill.SetResourceReference(Border.BorderBrushProperty, "BorderGlassmorphism");
            MiniPreviewPill.BorderThickness = new Thickness(1.0);
            MiniPreviewGlow.Opacity = 0.0;
            MiniPreviewLabel.Text = "Glass · Classic";
        }
        else
        {
            MiniPreviewPill.SetResourceReference(Border.BorderBrushProperty, "BorderHairline");
            MiniPreviewPill.BorderThickness = new Thickness(1.0);
            MiniPreviewGlow.Opacity = 0.0;
            MiniPreviewLabel.Text = "Solid · Classic";
        }
    }

    private static void ApplySegmentState(Border segment, bool isSelected)
    {
        segment.SetResourceReference(
            Border.BackgroundProperty,
            isSelected ? "SettingsNavSelected" : "ScrollBarTrackBrush");

        if (segment.Child is TextBlock label)
        {
            label.SetResourceReference(
                TextBlock.ForegroundProperty,
                isSelected ? "SettingsTextPrimary" : "SettingsTextMuted");
        }
    }
}
