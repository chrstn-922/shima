using System.Windows;
using System.Windows.Controls;
using Shima.Core.Contracts;

namespace Shima.Widgets.FocusTimer.Views;

public partial class FocusTimerCompactView : UserControl, IIslandOrientationAware
{
    public FocusTimerCompactView(FocusTimerWidgetViewModel viewModel)
    {
        DataContext = viewModel ?? throw new ArgumentNullException(nameof(viewModel));
        InitializeComponent();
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

        HorizontalLayout.Visibility = isVertical ? Visibility.Collapsed : Visibility.Visible;
        VerticalLayout.Visibility = isVertical ? Visibility.Visible : Visibility.Collapsed;
    }
}
