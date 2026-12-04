using System.Windows.Controls;
using Shima.Core.Contracts;

namespace Shima.Widgets.Developer.Views;

public partial class DeveloperCollapsedBarView : UserControl, IReducedMotionAware, IIslandOrientationAware
{
    private readonly DeveloperStatusBarAnimator _animator;

    public DeveloperCollapsedBarView(DeveloperWidgetViewModel viewModel)
    {
        ArgumentNullException.ThrowIfNull(viewModel);
        InitializeComponent();
        viewModel.AttachUiDispatcher(DispatchToUi);
        DataContext = viewModel;
        _animator = new DeveloperStatusBarAnimator(this, CollapsedProgressBar, viewModel, DispatchToUi);
    }

    public bool IsWorkingFillActive => _animator.IsWorkingFillActive;
    public bool IsWorkingPipPulseActive => _animator.IsWorkingPipPulseActive;
    public bool IsFinishedBlinkActive => _animator.IsFinishedBlinkActive;
    public bool IsFinishedCollapsingActive => _animator.IsFinishedCollapsingActive;

    public void SetReducedMotion(bool isReducedMotion) =>
        _animator.SetReducedMotion(isReducedMotion);

    public void SetIslandPlacement(IslandStyle islandStyle, ScreenEdge dockEdge) =>
        _animator.SetIslandPlacement(islandStyle, dockEdge);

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
