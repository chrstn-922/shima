using System.Windows.Controls;
using Shima.Core.Contracts;

namespace Shima.Widgets.Developer.Views;

public partial class DeveloperCompactView : UserControl, IReducedMotionAware, IIslandOrientationAware
{
    private readonly DeveloperStatusBarAnimator _animator;

    public DeveloperCompactView(DeveloperWidgetViewModel viewModel)
    {
        ArgumentNullException.ThrowIfNull(viewModel);
        InitializeComponent();
        viewModel.AttachUiDispatcher(DispatchToUi);
        DataContext = viewModel;
        _animator = new DeveloperStatusBarAnimator(this, CompactProgressBar, viewModel, DispatchToUi);
    }

    public bool IsWorkingFillActive => _animator.IsWorkingFillActive;
    public bool IsFinishedBlinkActive => _animator.IsFinishedBlinkActive;
    public bool IsFinishedCollapsingActive => _animator.IsFinishedCollapsingActive;

    public void SetReducedMotion(bool isReducedMotion) =>
        _animator.SetReducedMotion(isReducedMotion);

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

        _animator.SetIslandPlacement(islandStyle, dockEdge);

        var isVertical = dockEdge is ScreenEdge.Left or ScreenEdge.Right
            && (islandStyle == IslandStyle.EdgeDock
                || (islandStyle == IslandStyle.DockedNotch && dockEdge != ScreenEdge.Top));

        if (isVertical)
        {
            AgentLabelText.FontSize = 9.5;
            AgentLabelText.Text = "Dev";
            SpacerColumn.Width = new System.Windows.GridLength(0);
            Grid.SetRow(CompactProgressBar, 1);
            Grid.SetColumn(CompactProgressBar, 0);
            Grid.SetColumnSpan(CompactProgressBar, 3);
            CompactProgressBar.HorizontalAlignment = System.Windows.HorizontalAlignment.Center;
            CompactProgressBar.Margin = new System.Windows.Thickness(0, 8, 0, 0);
        }
        else
        {
            AgentLabelText.FontSize = 11;
            AgentLabelText.Text = "Agent";
            SpacerColumn.Width = new System.Windows.GridLength(10);
            Grid.SetRow(CompactProgressBar, 0);
            Grid.SetColumn(CompactProgressBar, 2);
            Grid.SetColumnSpan(CompactProgressBar, 1);
            CompactProgressBar.HorizontalAlignment = System.Windows.HorizontalAlignment.Stretch;
            CompactProgressBar.Margin = new System.Windows.Thickness(0);
        }
    }

    private void DispatchToUi(Action action)
    {
        if (Dispatcher.CheckAccess())
        {
            action();
        }
        else
        {
            Dispatcher.BeginInvoke(action);
        }
    }
}
