using System.Windows;
using System.Windows.Controls;
using Shima.Core.Contracts;

namespace Shima.Widgets.NowPlaying.Views;

public partial class NowPlayingCompactView : UserControl, ICompactCompanionAware, IReducedMotionAware, IIslandBorderStyleAware, IIslandOrientationAware
{
    private bool _isVerticalOrientation;
    private bool _isCompanionActive;

    public NowPlayingCompactView(NowPlayingWidgetViewModel viewModel)
    {
        ArgumentNullException.ThrowIfNull(viewModel);
        InitializeComponent();
        DataContext = viewModel;
    }

    public bool IsVerticalOrientation => _isVerticalOrientation;

    public void SetCompanionActive(bool isActive)
    {
        if (!Dispatcher.CheckAccess())
        {
            if (!Dispatcher.HasShutdownStarted && !Dispatcher.HasShutdownFinished)
            {
                Dispatcher.BeginInvoke(() => SetCompanionActive(isActive));
            }

            return;
        }

        _isCompanionActive = isActive;
        PlayingAccentDot.Visibility = isActive ? Visibility.Collapsed : Visibility.Visible;
        VerticalPlayingAccentDot.Visibility = isActive && !_isVerticalOrientation ? Visibility.Collapsed : Visibility.Visible;
    }

    public void SetReducedMotion(bool isReducedMotion)
    {
        if (!Dispatcher.CheckAccess())
        {
            if (!Dispatcher.HasShutdownStarted && !Dispatcher.HasShutdownFinished)
            {
                Dispatcher.BeginInvoke(() => SetReducedMotion(isReducedMotion));
            }

            return;
        }

        PlayingAccentDot.IsReducedMotionEnabled = isReducedMotion;
        VerticalPlayingAccentDot.IsReducedMotionEnabled = isReducedMotion;
    }

    public void SetIslandBorderStyle(IslandBorderStyle borderStyle)
    {
        if (!Dispatcher.CheckAccess())
        {
            if (!Dispatcher.HasShutdownStarted && !Dispatcher.HasShutdownFinished)
            {
                Dispatcher.BeginInvoke(() => SetIslandBorderStyle(borderStyle));
            }

            return;
        }

        var isAurora = borderStyle == IslandBorderStyle.AuroraGlow;
        PlayingAccentDot.IsAuroraGlowActive = isAurora;
        VerticalPlayingAccentDot.IsAuroraGlowActive = isAurora;
    }

    public void SetIslandPlacement(IslandStyle islandStyle, ScreenEdge dockEdge)
    {
        if (!Dispatcher.CheckAccess())
        {
            if (!Dispatcher.HasShutdownStarted && !Dispatcher.HasShutdownFinished)
            {
                Dispatcher.BeginInvoke(() => SetIslandPlacement(islandStyle, dockEdge));
            }

            return;
        }

        var isVertical = dockEdge is ScreenEdge.Left or ScreenEdge.Right
            && (islandStyle == IslandStyle.EdgeDock
                || (islandStyle == IslandStyle.DockedNotch && dockEdge != ScreenEdge.Top));

        _isVerticalOrientation = isVertical;
        HorizontalLayout.Visibility = isVertical ? Visibility.Collapsed : Visibility.Visible;
        VerticalLayout.Visibility = isVertical ? Visibility.Visible : Visibility.Collapsed;
        PlayingAccentDot.Visibility = _isCompanionActive ? Visibility.Collapsed : Visibility.Visible;
        VerticalPlayingAccentDot.Visibility = Visibility.Visible;
    }
}
