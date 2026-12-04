using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Animation;
using Shima.Core.Contracts;

namespace Shima.Widgets.Developer.Views;

/// <summary>
/// Shared controller animating Developer Activity progress bars across collapsed and companion surfaces:
/// strict real-only progress (0% default, smooth animation on real progress updates),
/// smooth completion to 100%, last-3s Finished opacity blink, inward center-collapse exit (ScaleX/ScaleY -> 0),
/// clean cancellation/reset on early dismiss or task restart, and Reduced Motion snap.
/// </summary>
internal sealed class DeveloperStatusBarAnimator
{
    private const double BlinkMinOpacity = 0.35;
    private const double PipPulseMinOpacity = 0.45;
    private static readonly TimeSpan DeterminateStepDuration = TimeSpan.FromMilliseconds(220);
    private static readonly TimeSpan FinishCompleteDuration = TimeSpan.FromMilliseconds(260);
    private static readonly TimeSpan BlinkHalfCycleDuration = TimeSpan.FromMilliseconds(460);
    private static readonly TimeSpan WorkingPipPulseHalfCycleDuration = TimeSpan.FromMilliseconds(900);

    private readonly FrameworkElement _owner;
    private readonly ProgressBar _progressBar;
    private readonly DeveloperWidgetViewModel _viewModel;
    private readonly Action<Action> _dispatchToUi;
    private readonly ScaleTransform _scaleTransform;

    private bool _isReducedMotion;
    private ScreenEdge _dockEdge = ScreenEdge.Top;
    private bool _isWorkingFillActive;
    private bool _isWorkingPipPulseActive;
    private UIElement? _pulsedPipElement;
    private bool _isFinishedBlinkActive;
    private bool _isFinishedCollapsingActive;
    private int _activeCycleId = -1;
    private int _collapseGeneration;
    private double? _activeDeterminateTarget;
    private DeveloperBarVisualState _lastVisualState = DeveloperBarVisualState.Hidden;

    public DeveloperStatusBarAnimator(
        FrameworkElement owner,
        ProgressBar progressBar,
        DeveloperWidgetViewModel viewModel,
        Action<Action> dispatchToUi)
    {
        _owner = owner ?? throw new ArgumentNullException(nameof(owner));
        _progressBar = progressBar ?? throw new ArgumentNullException(nameof(progressBar));
        _viewModel = viewModel ?? throw new ArgumentNullException(nameof(viewModel));
        _dispatchToUi = dispatchToUi ?? throw new ArgumentNullException(nameof(dispatchToUi));

        _scaleTransform = new ScaleTransform(1.0, 1.0);
        _progressBar.RenderTransform = _scaleTransform;

        _owner.Loaded += (_, _) => SyncState();
        _owner.Unloaded += (_, _) => ResetAllAnimationsAndTransforms();
        _owner.IsVisibleChanged += (_, _) => SyncState();
        _viewModel.PropertyChanged += OnViewModelPropertyChanged;
    }

    public bool IsWorkingFillActive => _isWorkingFillActive;
    public bool IsWorkingPipPulseActive => _isWorkingPipPulseActive;
    public bool IsFinishedBlinkActive => _isFinishedBlinkActive;
    public bool IsFinishedCollapsingActive => _isFinishedCollapsingActive;
    public ScaleTransform CollapseScaleTransform => _scaleTransform;

    public void SetIslandPlacement(IslandStyle islandStyle, ScreenEdge dockEdge)
    {
        if (!_owner.Dispatcher.CheckAccess())
        {
            _owner.Dispatcher.BeginInvoke(() => SetIslandPlacement(islandStyle, dockEdge));
            return;
        }

        _dockEdge = Enum.IsDefined(dockEdge) ? dockEdge : ScreenEdge.Top;
        var isVertical = _dockEdge is ScreenEdge.Left or ScreenEdge.Right
            && (islandStyle == IslandStyle.EdgeDock
                || (islandStyle == IslandStyle.DockedNotch && _dockEdge != ScreenEdge.Top));
        _progressBar.Orientation = isVertical ? Orientation.Vertical : Orientation.Horizontal;

        if (_owner.IsVisible)
        {
            SyncState();
        }
    }

    public void SetReducedMotion(bool isReducedMotion)
    {
        if (!_owner.Dispatcher.CheckAccess())
        {
            _owner.Dispatcher.BeginInvoke(() => SetReducedMotion(isReducedMotion));
            return;
        }

        if (_isReducedMotion == isReducedMotion)
        {
            return;
        }

        _isReducedMotion = isReducedMotion;
        _viewModel.SetReducedMotion(isReducedMotion);
        SyncState();
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (string.IsNullOrEmpty(e.PropertyName)
            || e.PropertyName is nameof(DeveloperWidgetViewModel.BarVisualState)
                or nameof(DeveloperWidgetViewModel.FinishedPhase)
                or nameof(DeveloperWidgetViewModel.HasDeterminateProgress)
                or nameof(DeveloperWidgetViewModel.DeterminateProgressPercent)
                or nameof(DeveloperWidgetViewModel.ProgressCycleId))
        {
            _dispatchToUi(SyncState);
        }
    }

    private void SyncState()
    {
        if (!_owner.Dispatcher.CheckAccess())
        {
            _owner.Dispatcher.BeginInvoke(SyncState);
            return;
        }

        var state = _viewModel.BarVisualState;

        if (!_owner.IsVisible || state is DeveloperBarVisualState.Hidden or DeveloperBarVisualState.Idle)
        {
            ResetAllAnimationsAndTransforms();
            RestoreBarVisibilityFromCollapse();
            if (state is DeveloperBarVisualState.Hidden or DeveloperBarVisualState.Idle)
            {
                _lastVisualState = state;
                _activeDeterminateTarget = null;
            }

            return;
        }

        if (_isReducedMotion)
        {
            ResetAllAnimationsAndTransforms();
            RestoreBarVisibilityFromCollapse();
            _lastVisualState = state;
            _activeCycleId = _viewModel.ProgressCycleId;
            _activeDeterminateTarget = _viewModel.DeterminateProgressPercent;
            return;
        }

        switch (state)
        {
            case DeveloperBarVisualState.Working:
                ClearBlinkAndCollapseAnimations();
                RestoreBarVisibilityFromCollapse();
                ApplyWorkingProgress();
                break;

            case DeveloperBarVisualState.Finished:
                ApplyFinishedState();
                break;

            default:
                ResetAllAnimationsAndTransforms();
                RestoreBarVisibilityFromCollapse();
                break;
        }

        _lastVisualState = state;
    }

    private void ApplyWorkingProgress()
    {
        var cycleId = _viewModel.ProgressCycleId;
        var cycleRestarted = _lastVisualState != DeveloperBarVisualState.Working || _activeCycleId != cycleId;

        if (!_viewModel.HasDeterminateProgress || _viewModel.DeterminateProgressPercent is not double targetPercent)
        {
            // Strict real-only progress: keep fill at bound 0% when no real progress value has been reported.
            _isWorkingFillActive = false;
            _activeCycleId = cycleId;
            _activeDeterminateTarget = null;
            _progressBar.BeginAnimation(RangeBase.ValueProperty, null);
            StartWorkingPipPulseIfNeeded();
            return;
        }

        StopWorkingPipPulse();

        var clampedTarget = Math.Clamp(targetPercent, 0.0, 100.0);
        if (!cycleRestarted
            && _isWorkingFillActive
            && _activeDeterminateTarget.HasValue
            && Math.Abs(_activeDeterminateTarget.Value - clampedTarget) < 0.1)
        {
            return;
        }

        var fromPercent = cycleRestarted
            ? 0.0
            : GetSafeCurrentValue(0.0);

        _isWorkingFillActive = true;
        _activeCycleId = cycleId;
        _activeDeterminateTarget = clampedTarget;

        var anim = new DoubleAnimation(fromPercent, clampedTarget, DeterminateStepDuration)
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        };
        _progressBar.BeginAnimation(RangeBase.ValueProperty, anim);
    }

    private void ApplyFinishedState()
    {
        var phase = _viewModel.FinishedPhase;

        StopWorkingPipPulse();
        RestoreBarVisibilityFromCollapse();

        switch (phase)
        {
            case FinishedHoldPhase.Blinking:
                EnsureCollapseClearedPreservingBlink();
                ApplyFinishedValueFill();
                StartBlinkIfNeeded();
                break;

            case FinishedHoldPhase.Collapsing:
                StartCenterCollapseIfNeeded();
                break;

            case FinishedHoldPhase.Steady:
            default:
                ClearBlinkAndCollapseAnimations();
                ApplyFinishedValueFill();
                break;
        }
    }

    private void ApplyFinishedValueFill()
    {
        var wasWorking = _lastVisualState == DeveloperBarVisualState.Working || _isWorkingFillActive;
        var hadDeterminateFill = _isWorkingFillActive;
        _isWorkingFillActive = false;
        _activeDeterminateTarget = null;

        var currentVal = GetSafeCurrentValue(0.0);
        // Snap directly to 100% solid green when completing from Idle or 0% indeterminate progress;
        // smoothly complete from partial real progress (> 0.5% and < 99.9%).
        if (!wasWorking || !hadDeterminateFill || currentVal <= 0.5 || currentVal >= 99.9)
        {
            _progressBar.BeginAnimation(RangeBase.ValueProperty, null);
            return;
        }

        var completeAnim = new DoubleAnimation(currentVal, 100.0, FinishCompleteDuration)
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        };
        _progressBar.BeginAnimation(RangeBase.ValueProperty, completeAnim);
    }

    private void StartBlinkIfNeeded()
    {
        if (_isFinishedBlinkActive)
        {
            return;
        }

        _isFinishedBlinkActive = true;
        var blinkAnim = new DoubleAnimation(1.0, BlinkMinOpacity, BlinkHalfCycleDuration)
        {
            AutoReverse = true,
            RepeatBehavior = RepeatBehavior.Forever,
            EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut }
        };
        _progressBar.BeginAnimation(UIElement.OpacityProperty, blinkAnim);
    }

    private void StartCenterCollapseIfNeeded()
    {
        if (_isFinishedCollapsingActive)
        {
            return;
        }

        var gen = ++_collapseGeneration;
        _isWorkingFillActive = false;
        _isFinishedBlinkActive = false;
        _isFinishedCollapsingActive = true;
        _activeDeterminateTarget = null;

        _progressBar.BeginAnimation(RangeBase.ValueProperty, null);
        _progressBar.BeginAnimation(UIElement.OpacityProperty, null);
        _progressBar.Opacity = 1.0;

        _progressBar.RenderTransformOrigin = new Point(0.5, 0.5);
        _scaleTransform.BeginAnimation(ScaleTransform.ScaleXProperty, null);
        _scaleTransform.BeginAnimation(ScaleTransform.ScaleYProperty, null);
        _scaleTransform.ScaleX = 1.0;
        _scaleTransform.ScaleY = 1.0;

        var duration = _viewModel.FinishedExitCollapseDuration > TimeSpan.Zero
            ? _viewModel.FinishedExitCollapseDuration
            : TimeSpan.FromMilliseconds(240);

        var useVerticalCollapse = _dockEdge is ScreenEdge.Left or ScreenEdge.Right;
        var scaleProp = useVerticalCollapse ? ScaleTransform.ScaleYProperty : ScaleTransform.ScaleXProperty;

        var scaleAnim = new DoubleAnimation(1.0, 0.0, duration)
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseInOut }
        };
        var fadeAnim = new DoubleAnimation(1.0, 0.0, duration)
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        };

        scaleAnim.Completed += (_, _) =>
        {
            if (_collapseGeneration != gen)
            {
                return;
            }

            _isFinishedCollapsingActive = false;
            _progressBar.Visibility = Visibility.Collapsed;
            ClearScaleAndOpacityOnly();
        };

        _scaleTransform.BeginAnimation(scaleProp, scaleAnim);
        _progressBar.BeginAnimation(UIElement.OpacityProperty, fadeAnim);
    }

    private void EnsureCollapseClearedPreservingBlink()
    {
        if (!_isFinishedCollapsingActive)
        {
            return;
        }

        _collapseGeneration++;
        _isFinishedCollapsingActive = false;
        _scaleTransform.BeginAnimation(ScaleTransform.ScaleXProperty, null);
        _scaleTransform.BeginAnimation(ScaleTransform.ScaleYProperty, null);
        _scaleTransform.ScaleX = 1.0;
        _scaleTransform.ScaleY = 1.0;
        _progressBar.RenderTransformOrigin = default;
    }

    private void ClearBlinkAndCollapseAnimations()
    {
        _collapseGeneration++;
        _isFinishedBlinkActive = false;
        _isFinishedCollapsingActive = false;
        ClearScaleAndOpacityOnly();
    }

    private void ClearScaleAndOpacityOnly()
    {
        _progressBar.BeginAnimation(UIElement.OpacityProperty, null);
        _progressBar.Opacity = 1.0;
        _scaleTransform.BeginAnimation(ScaleTransform.ScaleXProperty, null);
        _scaleTransform.BeginAnimation(ScaleTransform.ScaleYProperty, null);
        _scaleTransform.ScaleX = 1.0;
        _scaleTransform.ScaleY = 1.0;
        _progressBar.RenderTransformOrigin = default;
    }

    private void StartWorkingPipPulseIfNeeded()
    {
        if (_isReducedMotion)
        {
            StopWorkingPipPulse();
            return;
        }

        if (_progressBar.Template is null)
        {
            _progressBar.ApplyTemplate();
        }

        var pip = _progressBar.Template?.FindName("WorkingOriginPip", _progressBar) as UIElement;
        if (pip is null)
        {
            return;
        }

        if (_isWorkingPipPulseActive && ReferenceEquals(_pulsedPipElement, pip))
        {
            return;
        }

        StopWorkingPipPulse();
        _isWorkingPipPulseActive = true;
        _pulsedPipElement = pip;
        var pulseAnim = new DoubleAnimation(1.0, PipPulseMinOpacity, WorkingPipPulseHalfCycleDuration)
        {
            AutoReverse = true,
            RepeatBehavior = RepeatBehavior.Forever,
            EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut }
        };
        pip.BeginAnimation(UIElement.OpacityProperty, pulseAnim);
    }

    private void StopWorkingPipPulse()
    {
        if (_pulsedPipElement is not null)
        {
            _pulsedPipElement.BeginAnimation(UIElement.OpacityProperty, null);
            _pulsedPipElement.Opacity = 1.0;
        }

        if (_progressBar.Template?.FindName("WorkingOriginPip", _progressBar) is UIElement currentPip
            && !ReferenceEquals(currentPip, _pulsedPipElement))
        {
            currentPip.BeginAnimation(UIElement.OpacityProperty, null);
            currentPip.Opacity = 1.0;
        }

        _isWorkingPipPulseActive = false;
        _pulsedPipElement = null;
    }

    private void ResetAllAnimationsAndTransforms()
    {
        _isWorkingFillActive = false;
        StopWorkingPipPulse();
        _progressBar.BeginAnimation(RangeBase.ValueProperty, null);
        ClearBlinkAndCollapseAnimations();
    }

    private void RestoreBarVisibilityFromCollapse()
    {
        if (Equals(_progressBar.ReadLocalValue(UIElement.VisibilityProperty), Visibility.Collapsed))
        {
            _progressBar.ClearValue(UIElement.VisibilityProperty);
        }
    }

    private double GetSafeCurrentValue(double fallback) =>
        double.IsFinite(_progressBar.Value)
            ? Math.Clamp(_progressBar.Value, 0.0, 100.0)
            : fallback;
}
