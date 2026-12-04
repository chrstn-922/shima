using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Shima.Core.Contracts;
using Shima.Presentation.Shell;

namespace Shima.Presentation.WhatsNew.Demos;

public partial class DockAndFloatDemo : WhatsNewDemoSceneBase
{
    private static readonly IslandVisualSpec DemoSpec = new(180, 34, 12, 16);
    private static readonly IslandVisualSpec SideDemoSpec = ConcaveNotchGeometryBuilder.CollapsedSideSpec;

    public DockAndFloatDemo()
    {
        InitializeComponent();
        IslandGlowPath.Effect = CreateAuroraOuterGlowEffect(0.85);
        IslandShapePath.Effect = CreateElevationShadowEffect(opacity: 0.42, blur: 14.0, depth: 5.0);

        var sideGeom = ConcaveNotchGeometryBuilder.BuildSideEdge(SideDemoSpec, ScreenEdge.Left);
        SideEdgeShapePath.Data = sideGeom;
        SideEdgeGlowPath.Data = sideGeom;
        SideEdgeGlowPath.Effect = CreateAuroraOuterGlowEffect(0.75);

        var haloBounds = new RectangleGeometry(new Rect(-24, -24, SideDemoSpec.WidthDip + 48, SideDemoSpec.HeightDip + 48));
        var outerClip = new CombinedGeometry(GeometryCombineMode.Exclude, haloBounds, sideGeom);
        outerClip.Freeze();
        SideEdgeGlowPath.Clip = outerClip;

        SeekToTime(HeroKeyframeSeconds);
    }

    public override string Slug => "02-dock-and-float";

    public override double DurationSeconds => 6.0;

    public override double HeroKeyframeSeconds => 1.9;

    protected override void RenderAtTime(double seconds)
    {
        // 0.0 - 0.9s: Top docked notch
        // 0.9 - 2.4s: Pull down into Floating Pill
        // 2.4 - 3.8s: Push back up to Docked Notch
        // 3.8 - 6.0s: Snap cleanly to Left screen edge
        if (seconds < 0.9)
        {
            ApplyHorizontalIsland(left: 180.0, top: 0.0, floatingProgress: 0.0, glowOpacity: 0.0, text: "Docked");
            SideEdgeCapsule.Opacity = 0.0;
            Canvas.SetLeft(SideEdgeCapsule, 0.0);
            SetCursor(left: 261.0, top: 14.0, opacity: EaseOutCubic(SegmentProgress(seconds, 0.3, 0.85)));
            GesturePhaseLabel.Text = "Docked flush at top screen edge";
        }
        else if (seconds < 2.4)
        {
            var p = EaseInOutCubic(SegmentProgress(seconds, 0.9, 1.85));
            var left = Lerp(180.0, 224.0, p);
            var top = Lerp(0.0, 74.0, p);
            ApplyHorizontalIsland(left, top, floatingProgress: p, glowOpacity: 0.82 * p, text: "Floating");
            SideEdgeCapsule.Opacity = 0.0;
            Canvas.SetLeft(SideEdgeCapsule, 0.0);
            SetCursor(left + 82.0, top + 16.0, opacity: 1.0);
            GesturePhaseLabel.Text = "Pull down to detach and float anywhere";
        }
        else if (seconds < 3.8)
        {
            var p = EaseInOutCubic(SegmentProgress(seconds, 2.4, 3.35));
            var left = Lerp(224.0, 180.0, p);
            var top = Lerp(74.0, 0.0, p);
            var floatAmt = 1.0 - p;
            ApplyHorizontalIsland(left, top, floatingProgress: floatAmt, glowOpacity: 0.82 * floatAmt, text: p > 0.7 ? "Docked" : "Snapping");
            SideEdgeCapsule.Opacity = 0.0;
            Canvas.SetLeft(SideEdgeCapsule, 0.0);
            SetCursor(left + 82.0, top + 15.0, opacity: 1.0);
            GesturePhaseLabel.Text = "Push back to top edge to dock";
        }
        else
        {
            var moveP = EaseInOutCubic(SegmentProgress(seconds, 3.8, 4.7));
            if (moveP < 0.82)
            {
                var sub = moveP / 0.82;
                var left = Lerp(180.0, 14.0, sub);
                var top = Lerp(0.0, 88.0, sub);
                ApplyHorizontalIsland(left, top, floatingProgress: 1.0, glowOpacity: 0.75, text: "Edge dock");
                IslandMover.Opacity = 1.0 - SegmentProgress(sub, 0.7, 1.0);
                SideEdgeCapsule.Opacity = SegmentProgress(sub, 0.65, 1.0);
                Canvas.SetLeft(SideEdgeCapsule, 0.0);
                SetCursor(left + 44.0, top + 16.0, opacity: 1.0);
            }
            else
            {
                IslandMover.Opacity = 0.0;
                SideEdgeCapsule.Opacity = 1.0;
                var settle = EaseOutCubic(SegmentProgress(seconds, 4.7, 5.2));
                Canvas.SetLeft(SideEdgeCapsule, Lerp(6.0, 0.0, settle));
                SetCursor(22.0, 118.0, opacity: 1.0 - SegmentProgress(seconds, 5.2, 5.8));
            }

            GesturePhaseLabel.Text = "Snap to left or right screen edges";
        }
    }

    private void ApplyHorizontalIsland(double left, double top, double floatingProgress, double glowOpacity, string text)
    {
        IslandMover.Opacity = 1.0;
        Canvas.SetLeft(IslandMover, left);
        Canvas.SetTop(IslandMover, top);

        var geom = ConcaveNotchGeometryBuilder.Build(DemoSpec, floatingProgress);
        IslandShapePath.Data = geom;
        IslandGlowPath.Data = geom;
        IslandGlowPath.Opacity = glowOpacity;
        CapsuleText.Text = text;
    }

    private void SetCursor(double left, double top, double opacity)
    {
        Canvas.SetLeft(CursorPointer, left);
        Canvas.SetTop(CursorPointer, top);
        CursorPointer.Opacity = Clamp01(opacity);
    }
}
