using System.Windows.Controls;
using Shima.Presentation.Shell;

namespace Shima.Presentation.WhatsNew.Demos;

public partial class HideForNowDemo : WhatsNewDemoSceneBase
{
    private static readonly IslandVisualSpec NotchSpec = new(188, 34, 12, 16);

    public HideForNowDemo()
    {
        InitializeComponent();
        DockedNotchPath.Data = ConcaveNotchGeometryBuilder.Build(NotchSpec, floatingProgress: 0.0);
        CapsuleContextMenu.Effect = CreateElevationShadowEffect(opacity: 0.55, blur: 18.0, depth: 6.0);
        SeekToTime(HeroKeyframeSeconds);
    }

    public override string Slug => "04-hide-for-now";

    public override double DurationSeconds => 6.0;

    public override double HeroKeyframeSeconds => 1.65;

    protected override void RenderAtTime(double seconds)
    {
        // 0.0 - 0.9s: Right-click docked island
        // 0.9 - 2.3s: Dark capsule menu open, cursor hovers & clicks "Hide for now"
        // 2.3 - 4.2s: Island tucks cleanly into flush top-edge bump
        // 4.2 - 6.0s: Click/swipe bump -> island springs back out
        if (seconds < 0.9)
        {
            Canvas.SetTop(DockedNotchGroup, 0.0);
            DockedNotchGroup.Opacity = 1.0;
            HiddenEdgeBump.Opacity = 0.0;
            CapsuleContextMenu.Opacity = 0.0;
            SetCursor(268.0, 14.0, opacity: 1.0);
            PhaseCaptionText.Text = "Right-click the island anytime";
        }
        else if (seconds < 2.3)
        {
            var menuOpen = EaseOutCubic(SegmentProgress(seconds, 0.9, 1.2));
            var hoverMove = EaseInOutCubic(SegmentProgress(seconds, 1.15, 1.55));
            Canvas.SetTop(DockedNotchGroup, 0.0);
            DockedNotchGroup.Opacity = 1.0;
            HiddenEdgeBump.Opacity = 0.0;

            CapsuleContextMenu.Opacity = menuOpen;
            Canvas.SetTop(CapsuleContextMenu, Lerp(36.0, 42.0, menuOpen));

            HideMenuRow.SetResourceReference(
                Border.BackgroundProperty,
                seconds >= 1.45 ? "SettingsNavSelected" : "HitTestTransparentBrush");

            SetCursor(Lerp(268.0, 260.0, hoverMove), Lerp(14.0, 58.0, hoverMove), opacity: 1.0);
            PhaseCaptionText.Text = "Choose 'Hide for now' from the dark menu";
        }
        else if (seconds < 4.2)
        {
            var tuck = EaseInOutCubic(SegmentProgress(seconds, 2.3, 2.75));
            Canvas.SetTop(DockedNotchGroup, Lerp(0.0, -34.0, tuck));
            DockedNotchGroup.Opacity = 1.0 - tuck;
            HiddenEdgeBump.Opacity = tuck;
            CapsuleContextMenu.Opacity = Math.Max(0.0, 1.0 - SegmentProgress(seconds, 2.3, 2.5));

            var cursorApproach = EaseInOutCubic(SegmentProgress(seconds, 3.3, 4.1));
            SetCursor(260.0, Lerp(84.0, 4.0, cursorApproach), opacity: seconds < 3.1 ? 0.35 : 1.0);
            PhaseCaptionText.Text = "Tucked cleanly at the screen edge";
        }
        else
        {
            var restore = EaseOutCubic(SegmentProgress(seconds, 4.2, 4.7));
            Canvas.SetTop(DockedNotchGroup, Lerp(-34.0, 0.0, restore));
            DockedNotchGroup.Opacity = restore;
            HiddenEdgeBump.Opacity = 1.0 - restore;
            CapsuleContextMenu.Opacity = 0.0;

            var pullY = Lerp(4.0, 26.0, EaseOutCubic(SegmentProgress(seconds, 4.2, 4.65)));
            SetCursor(260.0, pullY, opacity: 1.0 - SegmentProgress(seconds, 5.2, 5.8));
            PhaseCaptionText.Text = "Click or swipe inward to bring it right back";
        }
    }

    private void SetCursor(double left, double top, double opacity)
    {
        Canvas.SetLeft(CursorDot, left);
        Canvas.SetTop(CursorDot, top);
        CursorDot.Opacity = Clamp01(opacity);
    }
}
