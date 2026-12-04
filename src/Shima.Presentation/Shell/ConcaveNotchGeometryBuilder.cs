using System.Windows;
using System.Windows.Media;
using Shima.Core.Contracts;
using Shima.Core.Shell;

namespace Shima.Presentation.Shell;

public readonly record struct IslandVisualSpec(
    double WidthDip,
    double HeightDip,
    double EarRadiusDip,
    double BottomRadiusDip)
{
    public DipSize ToDipSize() => new(WidthDip, HeightDip);
}

/// <summary>
/// Builds continuous C1-smooth top-bezel Dynamic Island contours with concave top ears
/// and convex rounded bottom corners, plus continuous morph contours toward a 4-corner
/// rounded floating capsule pill.
/// </summary>
public static class ConcaveNotchGeometryBuilder
{
    private const double CubicCircleKappa = 0.5522847498;
    // Keep stroked perimeter inset inside window/surface bounds across all DPI scales so bottom/edge rims never clip.
    public const double StrokeInsetDip = 1.0;

    public static readonly IslandVisualSpec CollapsedSpec = new(136, 28, 12, 14);
    public static readonly IslandVisualSpec ActiveSpec = new(264, 34, 12, 16);
    public static readonly IslandVisualSpec CollapsedSideSpec = new(28, 136, 12, 14);
    public static readonly IslandVisualSpec ActiveSideSpec = new(42, 142, 12, 18);
    public static readonly IslandVisualSpec NotificationSpec = new(340, 76, 14, 20);
    public static readonly IslandVisualSpec ExpandedSpec = new(444, 176, 16, 24);
    public static readonly IslandVisualSpec ExpandedSideSpec = new(444, 208, 16, 24);

    public static IslandVisualSpec GetSpecForState(IslandShellState state) => state switch
    {
        IslandShellState.Active => ActiveSpec,
        IslandShellState.Notification => NotificationSpec,
        IslandShellState.Expanded => ExpandedSpec,
        _ => CollapsedSpec
    };

    public static bool IsVerticalSideEdgeState(IslandShellState state, IslandStyle style, ScreenEdge dockEdge) =>
        dockEdge is ScreenEdge.Left or ScreenEdge.Right
        && (style == IslandStyle.EdgeDock || (style == IslandStyle.DockedNotch && dockEdge != ScreenEdge.Top))
        && state is IslandShellState.Collapsed or IslandShellState.Active;

    public static IslandVisualSpec GetSpecForState(IslandShellState state, IslandStyle style, ScreenEdge dockEdge)
    {
        if (IsVerticalSideEdgeState(state, style, dockEdge))
        {
            return state == IslandShellState.Active ? ActiveSideSpec : CollapsedSideSpec;
        }

        if (state == IslandShellState.Expanded
            && dockEdge is ScreenEdge.Left or ScreenEdge.Right
            && (style == IslandStyle.EdgeDock || (style == IslandStyle.DockedNotch && dockEdge != ScreenEdge.Top)))
        {
            return ExpandedSideSpec;
        }

        return GetSpecForState(state);
    }

    public static StreamGeometry BuildSideEdge(IslandVisualSpec spec, ScreenEdge dockEdge)
    {
        var w = Math.Max(4.0, spec.WidthDip);
        var h = Math.Max(4.0, spec.HeightDip);
        var insetX = Math.Min(StrokeInsetDip, w * 0.15);
        var insetY = Math.Min(StrokeInsetDip, h * 0.15);
        var topY = insetY;
        var bottomY = Math.Max(topY + 2.0, h - insetY);
        var effectiveHeight = Math.Max(2.0, bottomY - topY);
        var inwardDepth = Math.Max(2.0, w - insetX);

        var ear = Math.Clamp(spec.EarRadiusDip, 0.0, Math.Min(effectiveHeight / 4.0, inwardDepth / 2.0));
        var bodyHeight = Math.Max(0.0, effectiveHeight - 2.0 * ear);
        var r = Math.Clamp(spec.BottomRadiusDip, 0.0, Math.Min(bodyHeight / 2.0, Math.Max(0.0, inwardDepth - ear)));

        var geometry = new StreamGeometry();
        using (var ctx = geometry.Open())
        {
            if (dockEdge == ScreenEdge.Right)
            {
                var flushX = w;
                var inwardX = Math.Min(flushX - 2.0, insetX);

                // Flush right edge along the monitor bezel (X = w), unstroked
                ctx.BeginFigure(new Point(flushX, topY), isFilled: true, isClosed: true);
                ctx.LineTo(new Point(flushX, bottomY), isStroked: false, isSmoothJoin: true);

                // Bottom-right concave shoulder curving from flush edge into bottom horizontal wall
                if (ear > 0)
                {
                    ctx.ArcTo(
                        new Point(flushX - ear, bottomY - ear),
                        new Size(ear, ear),
                        rotationAngle: 0,
                        isLargeArc: false,
                        SweepDirection.Counterclockwise,
                        isStroked: true,
                        isSmoothJoin: true);
                }

                // Bottom horizontal body wall to bottom-left convex corner
                ctx.LineTo(new Point(inwardX + r, bottomY - ear), isStroked: true, isSmoothJoin: true);

                // Bottom-left convex inward corner
                if (r > 0)
                {
                    ctx.ArcTo(
                        new Point(inwardX, bottomY - ear - r),
                        new Size(r, r),
                        rotationAngle: 0,
                        isLargeArc: false,
                        SweepDirection.Clockwise,
                        isStroked: true,
                        isSmoothJoin: true);
                }

                // Left inward vertical wall up to top-left convex corner
                ctx.LineTo(new Point(inwardX, topY + ear + r), isStroked: true, isSmoothJoin: true);

                // Top-left convex inward corner
                if (r > 0)
                {
                    ctx.ArcTo(
                        new Point(inwardX + r, topY + ear),
                        new Size(r, r),
                        rotationAngle: 0,
                        isLargeArc: false,
                        SweepDirection.Clockwise,
                        isStroked: true,
                        isSmoothJoin: true);
                }

                // Top horizontal body wall to top-right concave shoulder
                ctx.LineTo(new Point(flushX - ear, topY + ear), isStroked: true, isSmoothJoin: true);

                // Top-right concave shoulder flaring smoothly back into X = w
                if (ear > 0)
                {
                    ctx.ArcTo(
                        new Point(flushX, topY),
                        new Size(ear, ear),
                        rotationAngle: 0,
                        isLargeArc: false,
                        SweepDirection.Counterclockwise,
                        isStroked: true,
                        isSmoothJoin: true);
                }
            }
            else
            {
                const double flushX = 0.0;
                var inwardX = Math.Max(flushX + 2.0, w - insetX);

                // Flush left edge along the monitor bezel (X = 0), unstroked
                ctx.BeginFigure(new Point(flushX, bottomY), isFilled: true, isClosed: true);
                ctx.LineTo(new Point(flushX, topY), isStroked: false, isSmoothJoin: true);

                // Top-left concave shoulder curving from flush edge into top horizontal wall
                if (ear > 0)
                {
                    ctx.ArcTo(
                        new Point(flushX + ear, topY + ear),
                        new Size(ear, ear),
                        rotationAngle: 0,
                        isLargeArc: false,
                        SweepDirection.Counterclockwise,
                        isStroked: true,
                        isSmoothJoin: true);
                }

                // Top horizontal body wall to top-right convex corner
                ctx.LineTo(new Point(inwardX - r, topY + ear), isStroked: true, isSmoothJoin: true);

                // Top-right convex inward corner
                if (r > 0)
                {
                    ctx.ArcTo(
                        new Point(inwardX, topY + ear + r),
                        new Size(r, r),
                        rotationAngle: 0,
                        isLargeArc: false,
                        SweepDirection.Clockwise,
                        isStroked: true,
                        isSmoothJoin: true);
                }

                // Right inward vertical wall down to bottom-right convex corner
                ctx.LineTo(new Point(inwardX, bottomY - ear - r), isStroked: true, isSmoothJoin: true);

                // Bottom-right convex inward corner
                if (r > 0)
                {
                    ctx.ArcTo(
                        new Point(inwardX - r, bottomY - ear),
                        new Size(r, r),
                        rotationAngle: 0,
                        isLargeArc: false,
                        SweepDirection.Clockwise,
                        isStroked: true,
                        isSmoothJoin: true);
                }

                // Bottom horizontal body wall to bottom-left concave shoulder
                ctx.LineTo(new Point(flushX + ear, bottomY - ear), isStroked: true, isSmoothJoin: true);

                // Bottom-left concave shoulder flaring smoothly back into X = 0
                if (ear > 0)
                {
                    ctx.ArcTo(
                        new Point(flushX, bottomY),
                        new Size(ear, ear),
                        rotationAngle: 0,
                        isLargeArc: false,
                        SweepDirection.Counterclockwise,
                        isStroked: true,
                        isSmoothJoin: true);
                }
            }
        }

        geometry.Freeze();
        return geometry;
    }

    public static StreamGeometry Build(IslandVisualSpec spec) =>
        Build(spec.WidthDip, spec.HeightDip, spec.EarRadiusDip, spec.BottomRadiusDip);

    public static StreamGeometry Build(IslandVisualSpec spec, double floatingProgress)
    {
        var t = Math.Clamp(double.IsFinite(floatingProgress) ? floatingProgress : 0.0, 0.0, 1.0);
        if (t <= 0.001)
        {
            return Build(spec);
        }

        var w = Math.Max(4.0, spec.WidthDip);
        var h = Math.Max(4.0, spec.HeightDip);
        var ear = Math.Clamp(spec.EarRadiusDip, 0.0, Math.Min(w / 4.0, h / 2.0));
        var bottomInset = Math.Min(StrokeInsetDip, h * 0.15);
        var floatInset = Math.Min(StrokeInsetDip, Math.Min(w, h) * 0.15) * t;
        var topY = floatInset;
        var bottomY = Math.Max(topY + 2.0, h - bottomInset);
        var leftWall = ear + floatInset;
        var rightWall = Math.Max(leftWall + 2.0, w - ear - floatInset);
        var bodyWidth = Math.Max(2.0, rightWall - leftWall);
        var effectiveHeight = Math.Max(2.0, bottomY - topY);

        var dockedBottom = Math.Clamp(spec.BottomRadiusDip, 0.0, Math.Min(bodyWidth / 2.0, Math.Max(0.0, bottomY - ear)));
        var floatingCorner = Math.Min(
            bodyWidth / 2.0,
            effectiveHeight < 48.0 ? effectiveHeight / 2.0 : Math.Max(spec.BottomRadiusDip, effectiveHeight / 6.0));
        var bottom = IslandPositionMath.Lerp(dockedBottom, floatingCorner, t);

        var strokeTop = t > 0.02;

        // Top-right contour endpoints & handles:
        // Docked (t=0): concave quarter circle from (w, 0) -> (rightWall, ear)
        // Floating (t=1): convex quarter circle from (rightWall - floatingCorner, topY) -> (rightWall, topY + floatingCorner)
        var trDockedStartX = w;
        var trDockedC1X = w - CubicCircleKappa * ear;
        var trDockedC2Y = (1.0 - CubicCircleKappa) * ear;
        var trDockedEndY = ear;

        var trFloatStartX = rightWall - floatingCorner;
        var trFloatC1X = rightWall - (1.0 - CubicCircleKappa) * floatingCorner;
        var trFloatC2Y = topY + (1.0 - CubicCircleKappa) * floatingCorner;
        var trFloatEndY = topY + floatingCorner;

        var trStartX = IslandPositionMath.Lerp(trDockedStartX, trFloatStartX, t);
        var trC1X = IslandPositionMath.Lerp(trDockedC1X, trFloatC1X, t);
        var trC2Y = IslandPositionMath.Lerp(trDockedC2Y, trFloatC2Y, t);
        var trEndY = Math.Min(bottomY - bottom, IslandPositionMath.Lerp(trDockedEndY, trFloatEndY, t));

        var tlEndX = w - trStartX;
        var tlC2X = w - trC1X;

        var geometry = new StreamGeometry();
        using (var ctx = geometry.Open())
        {
            ctx.BeginFigure(new Point(tlEndX, topY), isFilled: true, isClosed: true);

            // Top horizontal span
            ctx.LineTo(new Point(trStartX, topY), isStroked: strokeTop, isSmoothJoin: true);

            // Top-right continuous concave-to-convex Bezier corner
            ctx.BezierTo(
                new Point(trC1X, topY),
                new Point(rightWall, trC2Y),
                new Point(rightWall, trEndY),
                isStroked: true,
                isSmoothJoin: true);

            // Right vertical body wall down to bottom-right corner
            ctx.LineTo(new Point(rightWall, Math.Max(trEndY, bottomY - bottom)), isStroked: true, isSmoothJoin: true);

            // Bottom-right convex corner
            if (bottom > 0)
            {
                ctx.ArcTo(
                    new Point(rightWall - bottom, bottomY),
                    new Size(bottom, bottom),
                    rotationAngle: 0,
                    isLargeArc: false,
                    SweepDirection.Clockwise,
                    isStroked: true,
                    isSmoothJoin: true);
            }

            // Bottom horizontal span
            ctx.LineTo(new Point(leftWall + bottom, bottomY), isStroked: true, isSmoothJoin: true);

            // Bottom-left convex corner
            if (bottom > 0)
            {
                ctx.ArcTo(
                    new Point(leftWall, Math.Max(trEndY, bottomY - bottom)),
                    new Size(bottom, bottom),
                    rotationAngle: 0,
                    isLargeArc: false,
                    SweepDirection.Clockwise,
                    isStroked: true,
                    isSmoothJoin: true);
            }

            // Left vertical body wall up to top-left Bezier corner start
            ctx.LineTo(new Point(leftWall, trEndY), isStroked: true, isSmoothJoin: true);

            // Top-left continuous concave-to-convex Bezier corner back to (tlEndX, topY)
            ctx.BezierTo(
                new Point(leftWall, trC2Y),
                new Point(tlC2X, topY),
                new Point(tlEndX, topY),
                isStroked: true,
                isSmoothJoin: true);
        }

        geometry.Freeze();
        return geometry;
    }

    public static StreamGeometry Build(
        double totalWidth,
        double height,
        double earRadius,
        double bottomRadius)
    {
        var w = Math.Max(4.0, totalWidth);
        var h = Math.Max(4.0, height);
        var bottomY = Math.Max(2.0, h - Math.Min(StrokeInsetDip, h * 0.15));
        var ear = Math.Clamp(earRadius, 0.0, Math.Min(w / 4.0, bottomY / 2.0));
        var bodyWidth = Math.Max(0.0, w - 2.0 * ear);
        var bottom = Math.Clamp(bottomRadius, 0.0, Math.Min(bodyWidth / 2.0, Math.Max(0.0, bottomY - ear)));

        var geometry = new StreamGeometry();
        using (var ctx = geometry.Open())
        {
            ctx.BeginFigure(new Point(0, 0), isFilled: true, isClosed: true);

            // Top flush edge along the monitor bezel (Y = 0)
            ctx.LineTo(new Point(w, 0), isStroked: false, isSmoothJoin: true);

            // Top-right concave ear curving downward into the right pill wall
            if (ear > 0)
            {
                ctx.ArcTo(
                    new Point(w - ear, ear),
                    new Size(ear, ear),
                    rotationAngle: 0,
                    isLargeArc: false,
                    SweepDirection.Counterclockwise,
                    isStroked: true,
                    isSmoothJoin: true);
            }

            // Right vertical body wall down to the bottom-right corner
            ctx.LineTo(new Point(w - ear, bottomY - bottom), isStroked: true, isSmoothJoin: true);

            // Bottom-right convex corner
            if (bottom > 0)
            {
                ctx.ArcTo(
                    new Point(w - ear - bottom, bottomY),
                    new Size(bottom, bottom),
                    rotationAngle: 0,
                    isLargeArc: false,
                    SweepDirection.Clockwise,
                    isStroked: true,
                    isSmoothJoin: true);
            }

            // Bottom horizontal edge
            ctx.LineTo(new Point(ear + bottom, bottomY), isStroked: true, isSmoothJoin: true);

            // Bottom-left convex corner
            if (bottom > 0)
            {
                ctx.ArcTo(
                    new Point(ear, bottomY - bottom),
                    new Size(bottom, bottom),
                    rotationAngle: 0,
                    isLargeArc: false,
                    SweepDirection.Clockwise,
                    isStroked: true,
                    isSmoothJoin: true);
            }

            // Left vertical body wall up to the top-left concave ear
            ctx.LineTo(new Point(ear, ear), isStroked: true, isSmoothJoin: true);

            // Top-left concave ear flaring smoothly back into Y = 0
            if (ear > 0)
            {
                ctx.ArcTo(
                    new Point(0, 0),
                    new Size(ear, ear),
                    rotationAngle: 0,
                    isLargeArc: false,
                    SweepDirection.Counterclockwise,
                    isStroked: true,
                    isSmoothJoin: true);
            }
        }

        geometry.Freeze();
        return geometry;
    }
}
