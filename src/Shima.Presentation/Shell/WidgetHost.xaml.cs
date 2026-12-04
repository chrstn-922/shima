using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using Shima.Core.Contracts;

namespace Shima.Presentation.Shell;

public sealed record WidgetSlotItem(
    string WidgetId,
    string DisplayName,
    object? Content = null,
    Func<object?>? ContentFactory = null);

public sealed record WidgetDotViewModel(
    string WidgetId,
    string DisplayName,
    bool IsSelected,
    double DotOpacity,
    string SwitchActionLabel,
    string DotAutomationId);

public partial class WidgetHost : UserControl, IReducedMotionAware, IIslandBorderStyleAware
{
    public const int MaxVisibleDots = 8;
    private const double WidgetSwitchSlideDip = 7.0;
    private static readonly TimeSpan WidgetSwitchDuration = TimeSpan.FromMilliseconds(150);

    private readonly List<WidgetSlotItem> _slots = [];
    private readonly Dictionary<string, object?> _resolvedContents = new(StringComparer.Ordinal);
    private readonly CubicEase _switchEase = CreateSwitchEase();
    private string? _selectedWidgetId;
    private string? _lastAnimatedWidgetId;
    private int _transitionGeneration;
    private bool _isReducedMotionEnabled;
    private IslandBorderStyle _borderStyle = IslandBorderStyle.Classic;

    private static CubicEase CreateSwitchEase()
    {
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        ease.Freeze();
        return ease;
    }

    public WidgetHost()
    {
        InitializeComponent();
        IsVisibleChanged += (_, _) =>
        {
            if (IsVisible)
            {
                RefreshView();
            }
        };
    }

    public string? SelectedWidgetId => _selectedWidgetId;

    public event EventHandler<string>? SelectedWidgetChanged;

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

        _isReducedMotionEnabled = isReducedMotion;
        if (isReducedMotion)
        {
            CancelWidgetSwitchAnimation();
        }

        if (ActiveWidgetContentPresenter.Content is IReducedMotionAware activeAware)
        {
            activeAware.SetReducedMotion(isReducedMotion);
        }

        foreach (var cachedContent in _resolvedContents.Values)
        {
            if (cachedContent is IReducedMotionAware cachedAware
                && !ReferenceEquals(cachedContent, ActiveWidgetContentPresenter.Content))
            {
                cachedAware.SetReducedMotion(isReducedMotion);
            }
        }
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

        _borderStyle = borderStyle;

        if (ActiveWidgetContentPresenter.Content is IIslandBorderStyleAware activeAware)
        {
            activeAware.SetIslandBorderStyle(borderStyle);
        }

        foreach (var cachedContent in _resolvedContents.Values)
        {
            if (cachedContent is IIslandBorderStyleAware cachedAware
                && !ReferenceEquals(cachedContent, ActiveWidgetContentPresenter.Content))
            {
                cachedAware.SetIslandBorderStyle(borderStyle);
            }
        }
    }

    public void SetSlots(IReadOnlyList<WidgetSlotItem> slots, string? selectedWidgetId = null)
    {
        ArgumentNullException.ThrowIfNull(slots);

        _slots.Clear();
        _resolvedContents.Clear();
        for (var i = 0; i < Math.Min(slots.Count, MaxVisibleDots); i++)
        {
            _slots.Add(slots[i]);
        }

        if (_slots.Count == 0)
        {
            _selectedWidgetId = null;
            RefreshView();
            return;
        }

        var nextId = selectedWidgetId;
        if (string.IsNullOrWhiteSpace(nextId)
            || !_slots.Any(slot => string.Equals(slot.WidgetId, nextId, StringComparison.Ordinal)))
        {
            nextId = _slots.Any(slot => string.Equals(slot.WidgetId, _selectedWidgetId, StringComparison.Ordinal))
                ? _selectedWidgetId
                : _slots[0].WidgetId;
        }

        _selectedWidgetId = nextId;
        RefreshView();
    }

    public void SelectWidget(string widgetId) => SelectWidgetInternal(widgetId, explicitDirection: null);

    private void SelectWidgetInternal(string widgetId, int? explicitDirection)
    {
        if (string.IsNullOrWhiteSpace(widgetId))
        {
            return;
        }

        var nextIndex = _slots.FindIndex(slot => string.Equals(slot.WidgetId, widgetId, StringComparison.Ordinal));
        if (nextIndex < 0)
        {
            return;
        }

        if (string.Equals(_selectedWidgetId, widgetId, StringComparison.Ordinal))
        {
            return;
        }

        var prevIndex = _slots.FindIndex(slot => string.Equals(slot.WidgetId, _selectedWidgetId, StringComparison.Ordinal));
        var direction = explicitDirection ?? (prevIndex >= 0 && nextIndex < prevIndex ? -1 : 1);

        _selectedWidgetId = widgetId;
        RefreshView(direction);
        SelectedWidgetChanged?.Invoke(this, widgetId);
    }

    public void StepSelection(int delta)
    {
        if (_slots.Count <= 1 || delta == 0)
        {
            return;
        }

        var currentIndex = _slots.FindIndex(
            slot => string.Equals(slot.WidgetId, _selectedWidgetId, StringComparison.Ordinal));
        if (currentIndex < 0)
        {
            currentIndex = 0;
        }

        var nextIndex = (currentIndex + delta) % _slots.Count;
        if (nextIndex < 0)
        {
            nextIndex += _slots.Count;
        }

        SelectWidgetInternal(_slots[nextIndex].WidgetId, delta > 0 ? 1 : -1);
    }

    private void CancelWidgetSwitchAnimation()
    {
        _transitionGeneration++;
        ActiveWidgetContentPresenter.BeginAnimation(OpacityProperty, null);
        ActiveWidgetTranslateTransform.BeginAnimation(TranslateTransform.YProperty, null);
        ActiveWidgetContentPresenter.Opacity = 1.0;
        ActiveWidgetTranslateTransform.Y = 0.0;
    }

    private void RefreshView(int? slideDirection = null)
    {
        var activeSlot = _slots.FirstOrDefault(
            slot => string.Equals(slot.WidgetId, _selectedWidgetId, StringComparison.Ordinal));

        if (activeSlot is null)
        {
            _lastAnimatedWidgetId = null;
            CancelWidgetSwitchAnimation();
            ActiveWidgetContentPresenter.Content = null;
            ActiveWidgetContentPresenter.Visibility = Visibility.Collapsed;
            EmptyStatePanel.Visibility = Visibility.Visible;
            ActiveWidgetStatusText.Text = "No active widget modules loaded";
            AutomationProperties.SetName(
                ActiveWidgetStatusText,
                "Active widget status: No active widget modules loaded");
            PagerItemsControl.ItemsSource = Array.Empty<WidgetDotViewModel>();
            PagerItemsControl.Visibility = Visibility.Collapsed;
            return;
        }

        object? content = activeSlot.Content;
        if (content is null && activeSlot.ContentFactory is not null)
        {
            if (_resolvedContents.TryGetValue(activeSlot.WidgetId, out var cached))
            {
                content = cached;
            }
            else if (IsVisible)
            {
                content = activeSlot.ContentFactory();
                _resolvedContents[activeSlot.WidgetId] = content;
            }
        }

        if (content is not null)
        {
            if (content is IReducedMotionAware motionAware)
            {
                motionAware.SetReducedMotion(_isReducedMotionEnabled);
            }

            if (content is IIslandBorderStyleAware borderAware)
            {
                borderAware.SetIslandBorderStyle(_borderStyle);
            }

            var isWidgetSwitch = _lastAnimatedWidgetId is not null
                && !string.Equals(_lastAnimatedWidgetId, activeSlot.WidgetId, StringComparison.Ordinal);
            _lastAnimatedWidgetId = activeSlot.WidgetId;

            ActiveWidgetContentPresenter.Content = content;
            ActiveWidgetContentPresenter.Visibility = Visibility.Visible;
            EmptyStatePanel.Visibility = Visibility.Collapsed;

            CancelWidgetSwitchAnimation();
            if (isWidgetSwitch && !_isReducedMotionEnabled && IsVisible && slideDirection.HasValue)
            {
                var gen = _transitionGeneration;
                var fromY = (slideDirection.Value >= 0 ? 1 : -1) * WidgetSwitchSlideDip;
                ActiveWidgetContentPresenter.Opacity = 0.0;
                ActiveWidgetTranslateTransform.Y = fromY;

                var fadeAnim = new DoubleAnimation(0.0, 1.0, WidgetSwitchDuration) { EasingFunction = _switchEase };
                var slideAnim = new DoubleAnimation(fromY, 0.0, WidgetSwitchDuration) { EasingFunction = _switchEase };
                fadeAnim.Completed += (_, _) =>
                {
                    if (_transitionGeneration != gen)
                    {
                        return;
                    }

                    ActiveWidgetContentPresenter.BeginAnimation(OpacityProperty, null);
                    ActiveWidgetTranslateTransform.BeginAnimation(TranslateTransform.YProperty, null);
                    ActiveWidgetContentPresenter.Opacity = 1.0;
                    ActiveWidgetTranslateTransform.Y = 0.0;
                };

                ActiveWidgetContentPresenter.BeginAnimation(OpacityProperty, fadeAnim);
                ActiveWidgetTranslateTransform.BeginAnimation(TranslateTransform.YProperty, slideAnim);
            }
        }
        else
        {
            _lastAnimatedWidgetId = null;
            CancelWidgetSwitchAnimation();
            ActiveWidgetContentPresenter.Content = null;
            ActiveWidgetContentPresenter.Visibility = Visibility.Collapsed;
            EmptyStatePanel.Visibility = Visibility.Visible;
            ActiveWidgetStatusText.Text = $"Active widget: {activeSlot.DisplayName}";
            AutomationProperties.SetName(ActiveWidgetStatusText, $"Active widget: {activeSlot.DisplayName}");
        }

        var dots = _slots
            .Select(slot =>
            {
                var isSelected = string.Equals(slot.WidgetId, activeSlot.WidgetId, StringComparison.Ordinal);
                return new WidgetDotViewModel(
                    slot.WidgetId,
                    slot.DisplayName,
                    isSelected,
                    isSelected ? 1.0 : 0.30,
                    $"Switch to {slot.DisplayName} widget",
                    $"WidgetDot_{slot.WidgetId}");
            })
            .ToArray();

        PagerItemsControl.ItemsSource = dots;
        PagerItemsControl.Visibility = Visibility.Visible;
    }

    private void OnDotClicked(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string widgetId })
        {
            SelectWidget(widgetId);
        }
    }

    private void OnPreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (_slots.Count <= 1 || e.Delta == 0 || ShouldSuppressWheelWidgetSwitch(e.OriginalSource))
        {
            return;
        }

        StepSelection(e.Delta < 0 ? 1 : -1);
        e.Handled = true;
    }

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (IsTextInputFocused(e.OriginalSource))
        {
            return;
        }

        switch (e.Key)
        {
            case Key.Right:
            case Key.Down:
            case Key.PageDown:
                StepSelection(1);
                e.Handled = true;
                break;

            case Key.Left:
            case Key.Up:
            case Key.PageUp:
                StepSelection(-1);
                e.Handled = true;
                break;
        }
    }

    private static bool IsTextInputFocused(object? originalSource)
    {
        if (Keyboard.FocusedElement is TextBoxBase)
        {
            return true;
        }

        for (var current = originalSource as DependencyObject; current is not null;)
        {
            if (current is TextBoxBase)
            {
                return true;
            }

            current = current is Visual
                ? VisualTreeHelper.GetParent(current)
                : LogicalTreeHelper.GetParent(current);
        }

        return false;
    }

    private bool ShouldSuppressWheelWidgetSwitch(object? originalSource)
    {
        for (var current = originalSource as DependencyObject; current is not null;)
        {
            if (ReferenceEquals(current, PagerItemsControl))
            {
                return false;
            }

            if (current is ScrollViewer { ScrollableHeight: > 0 })
            {
                return true;
            }

            current = current is Visual
                ? VisualTreeHelper.GetParent(current)
                : LogicalTreeHelper.GetParent(current);
        }

        return false;
    }
}
