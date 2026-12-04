using System.Diagnostics;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Threading;
using Shima.Core.Contracts;
using Shima.Core.Shell;

namespace Shima.Presentation.Shell;

public sealed record IslandPositionCommittedEventArgs(
    double OffsetXDip,
    double? FloatingTopOffsetDip,
    IslandStyle? NewStyle = null,
    ScreenEdge? NewDockEdge = null);

public partial class IslandWindow : Window
{
    private const int ClickThroughDurationMs = 3000;
    private const int WmTimeChange = 0x001E;
    private const int WmNcHitTest = 0x0084;
    private const nint HtTransparent = -1;
    private const nint HtClient = 1;

    private const double FloatingPadSideDip = 14.0;
    private const double FloatingPadTopDip = 10.0;
    private const double FloatingPadBottomDip = 16.0;
    private const double GlowPadSideDip = 16.0;
    private const double GlowPadTopDip = 14.0;
    private const double GlowPadBottomDip = 16.0;
    private const double SideEdgeGlowPadVerticalDip = 18.0;
    private const double AuroraShimmerDurationSeconds = 7.0;
    private const double FloatingHoverLiftScale = 1.02;
    private const double DragLiftScale = 1.03;
    private const double FloatingRestingShadowOpacity = 0.34;
    private const double FloatingHoverShadowOpacity = 0.44;
    private const double DragShadowOpacity = 0.52;
    private const double DragOverscrollCapDip = 18.0;
    private const double DragOverscrollDamping = 0.25;

    private const double StyleMorphDurationMs = 220.0;
    private const double LiftDurationMs = 150.0;
    private const double PositionGlideDurationMs = 190.0;
    private const double CompanionEnterDurationMs = 180.0;
    private const double CompanionExitDurationMs = 160.0;

    private readonly IIslandStateManager _stateManager;
    private readonly IOverlayPinController _pinController;
    private readonly IOverlayWindowAdapter _overlayWindowAdapter;
    private readonly IDisplayTopologyMonitor _displayTopologyMonitor;
    private readonly IFullscreenDetector _fullscreenDetector;
    private readonly IGlobalHotkeyService _globalHotkeyService;
    private readonly IPowerAndMotionMonitor _powerAndMotionMonitor;
    private readonly IEventDispatcher? _eventDispatcher;
    private readonly ILogger? _logger;

    private readonly DispatcherTimer _hoverExpandTimer;
    private readonly DispatcherTimer _autoCollapseTimer;
    private readonly DispatcherTimer _clickThroughRestoreTimer;
    private readonly DispatcherTimer _notificationPeekTimer;
    private readonly List<Func<int, nint, nint, bool>> _extraMessageHooks = [];
    private readonly Pen _hitTestStrokePen = new(Brushes.Transparent, 2.0);
    private readonly CubicEase _cubicEaseOut = new() { EasingMode = EasingMode.EaseOut };

    private DropShadowEffect? _surfaceDropShadow;

    private HwndSource? _hwndSource;
    private IDisposable? _inputFocusSubscription;
    private IDisposable? _notificationPeekContentSubscription;
    private IDisposable? _notificationPeekDismissSubscription;
    private string? _activeNotificationWidgetId;
    private string? _activeNotificationItemId;
    private NotificationPeekAction? _primaryPeekAction;
    private NotificationPeekAction? _secondaryPeekAction;
    private MonitorInfo _currentMonitor;
    private MonitorSelectionMode _monitorSelectionMode = MonitorSelectionMode.Primary;
    private string? _specificMonitorDeviceId;
    private ScreenEdge _dockEdge = ScreenEdge.Top;
    private SurfaceStyle _surfaceStyle = SurfaceStyle.SolidDark;
    private IslandBorderStyle _borderStyle = IslandBorderStyle.Classic;
    private IslandStyle _islandStyle = IslandStyle.DockedNotch;
    private LinearGradientBrush? _auroraBorderBrush;
    private RotateTransform? _auroraGradientRotateTransform;
    private BlurEffect? _auroraBlurEffect;
    private bool _isAuroraShimmerActive;
    private const double BumpSwipeRestoreThresholdDip = 12.0;
    private const long PostBumpRestoreHoverCooldownMs = 800;
    private bool _isSwallowed;
    private double _preSwallowOffsetXDip;
    private double _preSwallowTopOffsetDip;
    private bool _bumpSwipeArmed;
    private Point _bumpSwipeStartScreenPx;
    private bool _suppressNextWindowMouseLeftButtonUp;
    private long _suppressHoverExpandUntilTickMs;
    private Action? _requestOpenSettings;
    private Action? _requestQuit;
    private bool _lockIslandPosition;
    private double _persistedOffsetXDip;
    private double? _persistedFloatingTopOffsetDip;
    private bool _expandOnHover = true;
    private int _hoverExpandDelayMs = 350;
    private int _autoCollapseDelayMs = 450;
    private bool _isClickThroughActive;
    private bool _interactiveInputActive;
    private bool _isPointerHoveringSurface;
    private IslandShellState _renderedState = IslandShellState.Collapsed;
    private IslandVisualSpec _currentVisualSpec = ConcaveNotchGeometryBuilder.CollapsedSpec;

    // Companion bottom-edge slim bar state
    private object? _targetCompanionContent;
    private bool _isCompanionRenderedVisible;
    private bool _isCompanionAnimatingExit;
    private long _companionTransitionGeneration;

    // Unified VSync motion tracks (Stopwatch-backed; 0% idle CPU when detached)
    private bool _motionHookAttached;

    private double _floatingProgress;
    private bool _styleMorphActive;
    private double _styleMorphStart;
    private double _styleMorphTarget;
    private long _styleMorphStartTimestamp;

    private bool _stateMorphActive;
    private DipRect _stateStartVisualRect;
    private DipRect _stateTargetVisualRect;
    private double _stateMorphDurationMs = 200.0;
    private long _stateMorphStartTimestamp;

    private bool _positionGlideActive;
    private double _liveOffsetXDip;
    private double _liveTopOffsetDip;
    private double _glideStartOffsetXDip;
    private double _glideStartTopOffsetDip;
    private double _glideTargetOffsetXDip;
    private double _glideTargetTopOffsetDip;
    private double _glideDurationMs = PositionGlideDurationMs;
    private long _glideStartTimestamp;

    private double _currentLiftScale = 1.0;
    private double _currentShadowOpacity;
    private double _currentShadowBlur = 12.0;
    private double _currentShadowDepth = 3.0;
    private bool _liftAnimActive;
    private double _liftStartScale = 1.0;
    private double _liftTargetScale = 1.0;
    private double _liftStartShadowOpacity;
    private double _liftTargetShadowOpacity;
    private double _liftStartShadowBlur = 12.0;
    private double _liftTargetShadowBlur = 12.0;
    private double _liftStartShadowDepth = 3.0;
    private double _liftTargetShadowDepth = 3.0;
    private double _liftDurationMs = LiftDurationMs;
    private long _liftStartTimestamp;

    // Interactive drag tracking
    private bool _dragArmed;
    private bool _isDragging;
    private bool _dragHandledClickSuppression;
    private Point _dragStartCursorScreenPx;
    private double _dragStartOffsetXDip;
    private double _dragStartTopOffsetDip;
    private double _liveDragEdgePullDip;

    private DipRect _currentVisualBoundsDip;
    private DipRect _currentWindowBoundsDip;
    private MonitorBounds _currentWindowPixelRect;
    private double _currentPadLeftDip;
    private double _currentPadTopDip;
    private double _currentPadRightDip;
    private double _currentPadBottomDip;
    private nint _hwnd;

    public IslandWindow(
        IIslandStateManager stateManager,
        IOverlayPinController pinController,
        IOverlayWindowAdapter overlayWindowAdapter,
        IDisplayTopologyMonitor displayTopologyMonitor,
        IFullscreenDetector fullscreenDetector,
        IGlobalHotkeyService globalHotkeyService,
        IPowerAndMotionMonitor powerAndMotionMonitor,
        ILogger? logger = null,
        IEventDispatcher? eventDispatcher = null)
    {
        _stateManager = stateManager ?? throw new ArgumentNullException(nameof(stateManager));
        _pinController = pinController ?? throw new ArgumentNullException(nameof(pinController));
        _overlayWindowAdapter = overlayWindowAdapter ?? throw new ArgumentNullException(nameof(overlayWindowAdapter));
        _displayTopologyMonitor = displayTopologyMonitor ?? throw new ArgumentNullException(nameof(displayTopologyMonitor));
        _fullscreenDetector = fullscreenDetector ?? throw new ArgumentNullException(nameof(fullscreenDetector));
        _globalHotkeyService = globalHotkeyService ?? throw new ArgumentNullException(nameof(globalHotkeyService));
        _powerAndMotionMonitor = powerAndMotionMonitor ?? throw new ArgumentNullException(nameof(powerAndMotionMonitor));
        _logger = logger;
        _eventDispatcher = eventDispatcher;

        _hitTestStrokePen.Freeze();
        _cubicEaseOut.Freeze();

        InitializeComponent();

        _currentMonitor = _displayTopologyMonitor.ResolveTargetMonitor(_monitorSelectionMode, _specificMonitorDeviceId);

        _hoverExpandTimer = CreateOneShotTimer(TimeSpan.FromMilliseconds(_hoverExpandDelayMs), OnHoverExpandTimerTick);
        _autoCollapseTimer = CreateOneShotTimer(TimeSpan.FromMilliseconds(_autoCollapseDelayMs), OnAutoCollapseTimerTick);
        _clickThroughRestoreTimer = CreateOneShotTimer(
            TimeSpan.FromMilliseconds(ClickThroughDurationMs),
            OnClickThroughRestoreTimerTick);
        _notificationPeekTimer = CreateOneShotTimer(TimeSpan.FromSeconds(5), OnNotificationPeekTimerTick);

        _stateManager.StateChanged += OnShellStateChanged;
        _stateManager.CompactPillUpdated += OnCompactPillUpdated;
        _displayTopologyMonitor.MonitorChanged += OnMonitorChanged;
        _displayTopologyMonitor.DpiChanged += OnDpiChanged;
        _fullscreenDetector.FullscreenStateChanged += OnFullscreenStateChanged;
        _powerAndMotionMonitor.PowerProfileChanged += OnPowerProfileChanged;
        _powerAndMotionMonitor.ReducedMotionChanged += OnReducedMotionChanged;
        _powerAndMotionMonitor.SessionLockChanged += OnSessionLockChanged;
        _globalHotkeyService.HotkeyPressed += OnGlobalHotkeyPressed;

        ExpandedLayer.AddHandler(UIElement.PreviewMouseLeftButtonDownEvent, new MouseButtonEventHandler(OnExpandedLayerPreviewMouseDown), handledEventsToo: true);
        ExpandedLayer.AddHandler(Keyboard.GotKeyboardFocusEvent, new KeyboardFocusChangedEventHandler(OnExpandedLayerGotKeyboardFocus), handledEventsToo: true);
        ExpandedLayer.AddHandler(Keyboard.LostKeyboardFocusEvent, new KeyboardFocusChangedEventHandler(OnExpandedLayerLostKeyboardFocus), handledEventsToo: true);
        IslandContextMenu.Opened += OnIslandContextMenuOpened;
        IslandContextMenu.Closed += OnIslandContextMenuClosed;

        if (_eventDispatcher is not null)
        {
            _inputFocusSubscription = _eventDispatcher.Subscribe<IslandInputFocusRequestedEvent>(
                evt => Dispatcher.BeginInvoke(() =>
                {
                    if (evt.IsActive)
                    {
                        BeginInteractiveInput();
                    }
                    else
                    {
                        EndInteractiveInput();
                    }
                }));

            _notificationPeekContentSubscription = _eventDispatcher.Subscribe<NotificationPeekContentEvent>(
                evt => Dispatcher.BeginInvoke(() =>
                {
                    _activeNotificationWidgetId = evt.WidgetId;
                    _activeNotificationItemId = evt.ItemId;
                    SetNotificationContent(evt.Title, evt.Body, evt.PrimaryAction, evt.SecondaryAction);
                }));

            _notificationPeekDismissSubscription = _eventDispatcher.Subscribe<NotificationPeekDismissRequestedEvent>(
                evt => Dispatcher.BeginInvoke(() =>
                {
                    if (string.Equals(_activeNotificationWidgetId, evt.WidgetId, StringComparison.Ordinal)
                        && (evt.ItemId is null || string.Equals(_activeNotificationItemId, evt.ItemId, StringComparison.Ordinal)))
                    {
                        _notificationPeekTimer.Stop();
                        _stateManager.ClearNotificationPeek();
                    }
                }));
        }
    }

    public nint WindowHandle => _hwnd;

    public WidgetHost WidgetHost => WidgetHostControl;

    public IslandStyle CurrentIslandStyle => _islandStyle;

    public ScreenEdge CurrentDockEdge => _dockEdge;

    public SurfaceStyle CurrentSurfaceStyle => _surfaceStyle;

    public IslandBorderStyle CurrentBorderStyle => _borderStyle;

    public bool IsAuroraShimmerActive => _isAuroraShimmerActive;

    public Thickness CurrentPaddingDip => ResolveCurrentPadding(_currentVisualSpec);

    public bool IsPositionLocked => _lockIslandPosition;

    public double CurrentOffsetXDip => _persistedOffsetXDip;

    public double? CurrentFloatingTopOffsetDip => _persistedFloatingTopOffsetDip;

    public double CurrentFloatingProgress => _floatingProgress;

    public double CurrentShadowOpacity => _currentShadowOpacity;

    public double CurrentLiftScale => _currentLiftScale;

    public DipRect CurrentVisualBoundsDip => _currentVisualBoundsDip;

    public bool IsDraggingIsland => _isDragging;

    public bool IsMotionAnimationActive => _motionHookAttached;

    public event EventHandler<IslandPositionCommittedEventArgs>? PositionCommitted;

    public void SetWindowMessageHook(Func<int, nint, nint, bool>? messageHook)
    {
        _extraMessageHooks.Clear();
        if (messageHook is not null)
        {
            _extraMessageHooks.Add(messageHook);
        }
    }

    public void AddWindowMessageHook(Func<int, nint, nint, bool> messageHook)
    {
        ArgumentNullException.ThrowIfNull(messageHook);
        if (!_extraMessageHooks.Contains(messageHook))
        {
            _extraMessageHooks.Add(messageHook);
        }
    }

    public void RemoveWindowMessageHook(Func<int, nint, nint, bool> messageHook)
    {
        ArgumentNullException.ThrowIfNull(messageHook);
        _extraMessageHooks.Remove(messageHook);
    }

    public void SetWidgetSlots(IReadOnlyList<WidgetSlotItem> slots, string? selectedWidgetId = null) =>
        WidgetHostControl.SetSlots(slots, selectedWidgetId);

    public void SetCompactActiveContent(object? content)
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(() => SetCompactActiveContent(content));
            return;
        }

        if (content is FrameworkElement { Parent: ContentPresenter existingParent } && !ReferenceEquals(existingParent, ActiveCustomContentPresenter))
        {
            existingParent.Content = null;
        }

        ActiveCustomContentPresenter.Content = content;
        ActiveCustomContentPresenter.Visibility = content is not null ? Visibility.Visible : Visibility.Collapsed;
        ActiveCustomContentPresenter.IsHitTestVisible = content is not null;
        ActiveDefaultBadgePanel.Visibility = content is null ? Visibility.Visible : Visibility.Collapsed;
        if (content is IReducedMotionAware motionAware)
        {
            motionAware.SetReducedMotion(_powerAndMotionMonitor.IsReducedMotionEnabled);
        }

        if (content is IIslandBorderStyleAware borderAware)
        {
            borderAware.SetIslandBorderStyle(_borderStyle);
        }

        if (content is IIslandOrientationAware orientationAware)
        {
            orientationAware.SetIslandPlacement(_islandStyle, _dockEdge);
        }

        NotifyPrimaryCompactCompanionChanged(isActive: false);
    }

    public void SetCompactCompanionContent(object? content)
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(() => SetCompactCompanionContent(content));
            return;
        }

        var hadContent = _targetCompanionContent is not null;
        _targetCompanionContent = content;

        if (content is IReducedMotionAware motionAware)
        {
            motionAware.SetReducedMotion(_powerAndMotionMonitor.IsReducedMotionEnabled);
        }

        if (content is IIslandBorderStyleAware borderAware)
        {
            borderAware.SetIslandBorderStyle(_borderStyle);
        }

        if (content is IIslandOrientationAware orientationAware)
        {
            orientationAware.SetIslandPlacement(_islandStyle, _dockEdge);
        }

        if (content is not null && hadContent && ReferenceEquals(ActiveCompanionContentPresenter.Content, content))
        {
            if (_stateManager.CurrentState == IslandShellState.Active
                && (_renderedState == IslandShellState.Active || _isCompanionAnimatingExit))
            {
                AnimateCompanionEnter(immediate: _powerAndMotionMonitor.IsReducedMotionEnabled);
            }

            return;
        }

        if (content is FrameworkElement { Parent: ContentPresenter oldParent }
            && !ReferenceEquals(oldParent, ActiveCompanionContentPresenter))
        {
            oldParent.Content = null;
        }

        if (content is not null)
        {
            ActiveCompanionContentPresenter.Content = content;
            if (_stateManager.CurrentState == IslandShellState.Active && _renderedState == IslandShellState.Active)
            {
                AnimateCompanionEnter(immediate: _powerAndMotionMonitor.IsReducedMotionEnabled);
            }
            else if (ActiveCompanionHost.Visibility == Visibility.Visible)
            {
                AnimateCompanionExit(clearContentOnComplete: false, immediate: _powerAndMotionMonitor.IsReducedMotionEnabled);
            }

            return;
        }

        if (ActiveCompanionHost.Visibility == Visibility.Visible || _isCompanionRenderedVisible || _isCompanionAnimatingExit)
        {
            AnimateCompanionExit(
                clearContentOnComplete: true,
                immediate: _powerAndMotionMonitor.IsReducedMotionEnabled || _renderedState != IslandShellState.Active);
        }
        else
        {
            ActiveCompanionContentPresenter.Content = null;
        }
    }

    private void NotifyPrimaryCompactCompanionChanged(bool isActive)
    {
        if (ActiveCustomContentPresenter.Content is ICompactCompanionAware aware)
        {
            aware.SetCompanionActive(isActive);
        }
    }

    public void SetCollapsedStatusContent(object? content)
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(() => SetCollapsedStatusContent(content));
            return;
        }

        if (content is IReducedMotionAware motionAware)
        {
            motionAware.SetReducedMotion(_powerAndMotionMonitor.IsReducedMotionEnabled);
        }

        if (content is IIslandOrientationAware orientationAware)
        {
            orientationAware.SetIslandPlacement(_islandStyle, _dockEdge);
        }

        CollapsedOverlayContentPresenter.Content = content;
        UpdateCollapsedOverlayVisibility(_renderedState);
    }

    public void SetNotificationContent(
        string title,
        string body,
        NotificationPeekAction? primaryAction = null,
        NotificationPeekAction? secondaryAction = null)
    {
        NotificationTitleText.Text = string.IsNullOrWhiteSpace(title) ? "Notification" : title;
        NotificationBodyText.Text = body ?? string.Empty;

        _primaryPeekAction = primaryAction;
        _secondaryPeekAction = secondaryAction;

        ConfigurePeekActionButton(NotificationPrimaryActionButton, primaryAction);
        ConfigurePeekActionButton(NotificationSecondaryActionButton, secondaryAction);
    }

    public void ApplyBehaviorPreferences(
        MonitorSelectionMode monitorSelectionMode,
        string? specificMonitorDeviceId,
        bool expandOnHover,
        int hoverExpandDelayMs,
        int autoCollapseDelayMs,
        bool fullscreenBreakthroughAlerts) =>
        ApplyBehaviorPreferences(
            monitorSelectionMode,
            specificMonitorDeviceId,
            expandOnHover,
            hoverExpandDelayMs,
            autoCollapseDelayMs,
            fullscreenBreakthroughAlerts,
            _islandStyle,
            _lockIslandPosition,
            _persistedOffsetXDip,
            _persistedFloatingTopOffsetDip);

    public void ApplyBehaviorPreferences(
        MonitorSelectionMode monitorSelectionMode,
        string? specificMonitorDeviceId,
        bool expandOnHover,
        int hoverExpandDelayMs,
        int autoCollapseDelayMs,
        bool fullscreenBreakthroughAlerts,
        IslandStyle islandStyle,
        bool lockIslandPosition,
        double islandOffsetXDip,
        double? islandFloatingTopOffsetDip) =>
        ApplyBehaviorPreferences(
            monitorSelectionMode,
            specificMonitorDeviceId,
            expandOnHover,
            hoverExpandDelayMs,
            autoCollapseDelayMs,
            fullscreenBreakthroughAlerts,
            islandStyle,
            lockIslandPosition,
            islandOffsetXDip,
            islandFloatingTopOffsetDip,
            ScreenEdge.Top,
            SurfaceStyle.SolidDark,
            _borderStyle);

    public void ApplyBehaviorPreferences(
        MonitorSelectionMode monitorSelectionMode,
        string? specificMonitorDeviceId,
        bool expandOnHover,
        int hoverExpandDelayMs,
        int autoCollapseDelayMs,
        bool fullscreenBreakthroughAlerts,
        IslandStyle islandStyle,
        bool lockIslandPosition,
        double islandOffsetXDip,
        double? islandFloatingTopOffsetDip,
        ScreenEdge dockEdge,
        SurfaceStyle surfaceStyle) =>
        ApplyBehaviorPreferences(
            monitorSelectionMode,
            specificMonitorDeviceId,
            expandOnHover,
            hoverExpandDelayMs,
            autoCollapseDelayMs,
            fullscreenBreakthroughAlerts,
            islandStyle,
            lockIslandPosition,
            islandOffsetXDip,
            islandFloatingTopOffsetDip,
            dockEdge,
            surfaceStyle,
            _borderStyle);

    public void ApplyBehaviorPreferences(
        MonitorSelectionMode monitorSelectionMode,
        string? specificMonitorDeviceId,
        bool expandOnHover,
        int hoverExpandDelayMs,
        int autoCollapseDelayMs,
        bool fullscreenBreakthroughAlerts,
        IslandStyle islandStyle,
        bool lockIslandPosition,
        double islandOffsetXDip,
        double? islandFloatingTopOffsetDip,
        ScreenEdge dockEdge,
        SurfaceStyle surfaceStyle,
        IslandBorderStyle borderStyle)
    {
        var previousMonitorMode = _monitorSelectionMode;
        var previousDeviceId = _specificMonitorDeviceId;
        var previousStyle = _islandStyle;
        var previousEdge = _dockEdge;
        var previousSurfaceStyle = _surfaceStyle;
        var previousBorderStyle = _borderStyle;
        var previousOffsetX = _persistedOffsetXDip;
        var previousFloatingTop = _persistedFloatingTopOffsetDip;

        _monitorSelectionMode = monitorSelectionMode;
        _specificMonitorDeviceId = specificMonitorDeviceId;
        _expandOnHover = expandOnHover;
        _hoverExpandDelayMs = Math.Clamp(hoverExpandDelayMs, 100, 1500);
        _autoCollapseDelayMs = Math.Clamp(autoCollapseDelayMs, 200, 3000);
        _stateManager.FullscreenBreakthroughAlerts = fullscreenBreakthroughAlerts;

        _islandStyle = Enum.IsDefined(islandStyle) ? islandStyle : IslandStyle.DockedNotch;
        _dockEdge = Enum.IsDefined(dockEdge) ? dockEdge : ScreenEdge.Top;
        UpdateSwallowedBumpPlacement();
        _surfaceStyle = Enum.IsDefined(surfaceStyle) ? surfaceStyle : SurfaceStyle.SolidDark;
        _borderStyle = Enum.IsDefined(borderStyle) ? borderStyle : IslandBorderStyle.Classic;
        _lockIslandPosition = lockIslandPosition;
        if (_lockIslandPosition && (_isDragging || _dragArmed))
        {
            FinishArmedOrActiveDrag(commit: false);
        }

        _persistedOffsetXDip = double.IsFinite(islandOffsetXDip) ? islandOffsetXDip : 0.0;
        _persistedFloatingTopOffsetDip = islandFloatingTopOffsetDip is { } floatingTop && double.IsFinite(floatingTop)
            ? Math.Max(0.0, floatingTop)
            : null;

        _hoverExpandTimer.Interval = TimeSpan.FromMilliseconds(_hoverExpandDelayMs);
        _autoCollapseTimer.Interval = TimeSpan.FromMilliseconds(_autoCollapseDelayMs);

        var nextMonitor = _displayTopologyMonitor.ResolveTargetMonitor(_monitorSelectionMode, _specificMonitorDeviceId);
        var monitorChanged = previousMonitorMode != _monitorSelectionMode
            || !string.Equals(previousDeviceId, _specificMonitorDeviceId, StringComparison.OrdinalIgnoreCase)
            || nextMonitor.Handle != _currentMonitor.Handle;

        _currentMonitor = nextMonitor;
        SyncFullscreenForCurrentMonitor();

        var styleChanged = previousStyle != _islandStyle
            || previousEdge != _dockEdge
            || previousSurfaceStyle != _surfaceStyle
            || previousBorderStyle != _borderStyle;
        var positionChanged = Math.Abs(previousOffsetX - _persistedOffsetXDip) > 0.25
            || Math.Abs((previousFloatingTop ?? IslandPositionMath.DefaultFloatingTopMarginDip)
                        - (_persistedFloatingTopOffsetDip ?? IslandPositionMath.DefaultFloatingTopMarginDip)) > 0.25;

        ApplySurfaceStyleTheme();
        _currentVisualSpec = GetSpecForCurrentPlacement(_renderedState);
        ApplyOrientationAwareShellChrome(_renderedState);
        NotifyOrientationAwareContent();

        var immediate = _hwnd == 0 || monitorChanged || _powerAndMotionMonitor.IsReducedMotionEnabled;

        if (styleChanged || positionChanged || monitorChanged)
        {
            TransitionStyleAndPosition(immediate);
        }
        else if (_hwnd != 0)
        {
            ApplyResolvedPlacementFrame();
        }
    }

    public void ResetPosition()
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(ResetPosition);
            return;
        }

        if (_isDragging || _dragArmed)
        {
            FinishArmedOrActiveDrag(commit: false);
        }

        _persistedOffsetXDip = 0.0;
        _persistedFloatingTopOffsetDip = null;

        var immediate = _hwnd == 0 || _powerAndMotionMonitor.IsReducedMotionEnabled;
        StartPositionGlide(
            0.0,
            IslandPositionMath.ResolveEffectiveTopOffsetDip(_islandStyle, null),
            PositionGlideDurationMs,
            immediate);
        UpdateLiftTarget(immediate);

        PositionCommitted?.Invoke(this, new IslandPositionCommittedEventArgs(0.0, null));
    }

    public bool IsSwallowed => _isSwallowed;

    public void AttachShellActionCallbacks(Action requestOpenSettings, Action requestQuit)
    {
        _requestOpenSettings = requestOpenSettings;
        _requestQuit = requestQuit;
    }

    public void HideForNow(bool immediate = false)
    {
        if (_isSwallowed)
        {
            return;
        }

        _preSwallowOffsetXDip = _liveOffsetXDip;
        _preSwallowTopOffsetDip = _liveTopOffsetDip;
        _positionGlideActive = false;
        _isSwallowed = true;
        _bumpSwipeArmed = false;
        _suppressNextWindowMouseLeftButtonUp = false;
        FinishArmedOrActiveDrag(commit: false);
        _hoverExpandTimer.Stop();
        _autoCollapseTimer.Stop();
        SetPointerHoveringSurface(false);
        UpdateSwallowedBumpPlacement();
        SyncAuroraShimmerState();
        var reduced = immediate || _powerAndMotionMonitor.IsReducedMotionEnabled;

        if (reduced)
        {
            MainIslandSurfaceHost.Visibility = Visibility.Collapsed;
            SwallowedBumpHitTarget.Visibility = Visibility.Visible;
            SwallowedBumpHandle.Visibility = Visibility.Visible;
            SwallowedBumpHandle.Opacity = 1.0;
            ApplyResolvedPlacementFrame();
        }
        else
        {
            var anim = new DoubleAnimation(1.0, 0.0, TimeSpan.FromMilliseconds(160))
            {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
            };
            anim.Completed += (_, _) =>
            {
                if (_isSwallowed)
                {
                    MainIslandSurfaceHost.Visibility = Visibility.Collapsed;
                    SwallowedBumpHitTarget.Visibility = Visibility.Visible;
                    SwallowedBumpHandle.Visibility = Visibility.Visible;
                    ApplyResolvedPlacementFrame();
                    var bumpAnim = new DoubleAnimation(0.0, 1.0, TimeSpan.FromMilliseconds(120))
                    {
                        EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
                    };
                    SwallowedBumpHandle.BeginAnimation(OpacityProperty, bumpAnim);
                }
            };
            MainIslandSurfaceHost.BeginAnimation(OpacityProperty, anim);
        }
    }

    public void RestoreFromSwallowed(bool immediate = false)
    {
        if (!_isSwallowed)
        {
            return;
        }

        _isSwallowed = false;
        _bumpSwipeArmed = false;
        _hoverExpandTimer.Stop();
        _suppressHoverExpandUntilTickMs = Environment.TickCount64 + PostBumpRestoreHoverCooldownMs;
        if (SwallowedBumpHitTarget.IsMouseCaptured)
        {
            SwallowedBumpHitTarget.ReleaseMouseCapture();
        }

        if (_stateManager.CurrentState is IslandShellState.Expanded or IslandShellState.Notification)
        {
            _stateManager.ClearNotificationPeek();
            _stateManager.RequestUserCollapse();
        }

        var reduced = immediate || _powerAndMotionMonitor.IsReducedMotionEnabled;

        SwallowedBumpHandle.Visibility = Visibility.Collapsed;
        SwallowedBumpHitTarget.Visibility = Visibility.Collapsed;
        MainIslandSurfaceHost.Visibility = Visibility.Visible;
        SyncAuroraShimmerState();

        _liveOffsetXDip = _preSwallowOffsetXDip;
        _liveTopOffsetDip = _preSwallowTopOffsetDip;
        if (reduced)
        {
            MainIslandSurfaceHost.Opacity = 1.0;
            ApplyResolvedPlacementFrame();
        }
        else
        {
            var anim = new DoubleAnimation(0.0, 1.0, TimeSpan.FromMilliseconds(180))
            {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
            };
            MainIslandSurfaceHost.BeginAnimation(OpacityProperty, anim);
            StartPositionGlide(_preSwallowOffsetXDip, _preSwallowTopOffsetDip, PositionGlideDurationMs, immediate: false);
        }
    }

    private IslandVisualSpec GetSpecForCurrentPlacement(IslandShellState state) =>
        ConcaveNotchGeometryBuilder.GetSpecForState(state, _islandStyle, _dockEdge);

    private bool IsVerticalSideCapsule(IslandShellState? explicitState = null) =>
        ConcaveNotchGeometryBuilder.IsVerticalSideEdgeState(
            explicitState ?? _renderedState,
            _islandStyle,
            _dockEdge);

    private (double OriginX, double OriginY) GetMorphTransformOrigin()
    {
        if (!IsEffectiveEdgeDock)
        {
            return (0.5, 0.0);
        }

        return _dockEdge switch
        {
            ScreenEdge.Left => (0.0, 0.5),
            ScreenEdge.Right => (1.0, 0.5),
            ScreenEdge.Bottom => (0.5, 1.0),
            _ => (0.5, 0.0)
        };
    }

    private void ApplyOrientationAwareShellChrome(IslandShellState state)
    {
        if (IsSideEdgeDock)
        {
            var sideExpanded = ConcaveNotchGeometryBuilder.ExpandedSideSpec;
            var earClearance = ConcaveNotchGeometryBuilder.StrokeInsetDip + sideExpanded.EarRadiusDip;
            ExpandedLayer.Margin = new Thickness(36, earClearance + 17.0, 34, earClearance + 17.0);
        }
        else
        {
            ExpandedLayer.SetResourceReference(FrameworkElement.MarginProperty, "IslandExpandedPadding");
        }

        var isVertical = IsVerticalSideCapsule(state);
        if (isVertical)
        {
            ActiveLayer.Margin = _dockEdge == ScreenEdge.Left
                ? new Thickness(4, 14, 9, 14)
                : new Thickness(9, 14, 4, 14);
            ActiveDefaultBadgePanel.Orientation = Orientation.Vertical;
            ActiveBadgeText.Visibility = Visibility.Collapsed;

            CollapsedOverlayContentPresenter.Margin = new Thickness(0, 14, 0, 14);
            CollapsedOverlayContentPresenter.VerticalAlignment = VerticalAlignment.Stretch;
            CollapsedOverlayContentPresenter.HorizontalAlignment = HorizontalAlignment.Center;

            ActiveCompanionHost.Width = 4.0;
            ActiveCompanionHost.Height = double.NaN;
            ActiveCompanionHost.VerticalAlignment = VerticalAlignment.Stretch;
            ActiveCompanionHost.HorizontalAlignment = _dockEdge == ScreenEdge.Left
                ? HorizontalAlignment.Right
                : HorizontalAlignment.Left;
            ActiveCompanionHost.Margin = _dockEdge == ScreenEdge.Left
                ? new Thickness(0, 26, 3.5, 26)
                : new Thickness(3.5, 26, 0, 26);
            ActiveCompanionHost.RenderTransformOrigin = _dockEdge == ScreenEdge.Left
                ? new Point(1.0, 0.5)
                : new Point(0.0, 0.5);
        }
        else
        {
            ActiveLayer.SetResourceReference(FrameworkElement.MarginProperty, "IslandActivePillPadding");
            ActiveDefaultBadgePanel.Orientation = Orientation.Horizontal;
            ActiveBadgeText.Visibility = Visibility.Visible;

            CollapsedOverlayContentPresenter.SetResourceReference(FrameworkElement.MarginProperty, "IslandCollapsedOverlayPadding");
            CollapsedOverlayContentPresenter.VerticalAlignment = VerticalAlignment.Bottom;
            CollapsedOverlayContentPresenter.HorizontalAlignment = HorizontalAlignment.Stretch;

            ActiveCompanionHost.Width = double.NaN;
            ActiveCompanionHost.Height = 4.0;
            ActiveCompanionHost.VerticalAlignment = VerticalAlignment.Bottom;
            ActiveCompanionHost.HorizontalAlignment = HorizontalAlignment.Stretch;
            ActiveCompanionHost.Margin = new Thickness(28, 0, 28, 2.5);
            ActiveCompanionHost.RenderTransformOrigin = new Point(0.5, 1.0);
        }
    }

    private bool IsEffectiveEdgeDock =>
        _islandStyle == IslandStyle.EdgeDock
        || (_islandStyle == IslandStyle.DockedNotch && _dockEdge != ScreenEdge.Top);

    private bool IsSideEdgeDock =>
        IsEffectiveEdgeDock && _dockEdge is ScreenEdge.Left or ScreenEdge.Right;

    private (double InsetLeftDip, double VisualWidthDip, double VisualHeightDip) GetCurrentVisualDimensions(
        IslandVisualSpec spec,
        double floatingProgress) =>
        IsSideEdgeDock
            ? (0.0, spec.WidthDip, spec.HeightDip)
            : IslandPositionMath.GetVisualDimensions(spec.WidthDip, spec.HeightDip, spec.EarRadiusDip, floatingProgress);

    private void NotifyOrientationAwareContent()
    {
        if (ActiveCustomContentPresenter.Content is IIslandOrientationAware compactOrientation)
        {
            compactOrientation.SetIslandPlacement(_islandStyle, _dockEdge);
        }

        if (ActiveCompanionContentPresenter.Content is IIslandOrientationAware companionOrientation)
        {
            companionOrientation.SetIslandPlacement(_islandStyle, _dockEdge);
        }

        if (CollapsedOverlayContentPresenter.Content is IIslandOrientationAware collapsedOrientation)
        {
            collapsedOrientation.SetIslandPlacement(_islandStyle, _dockEdge);
        }
    }

    private void OnWindowMouseRightButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (_isClickThroughActive || _isSwallowed || _isDragging)
        {
            return;
        }

        _hoverExpandTimer.Stop();
        _autoCollapseTimer.Stop();
        ConfigureContextMenuPlacement();
        IslandContextMenu.IsOpen = true;
        e.Handled = true;
    }

    private void OnWindowContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        if (_isClickThroughActive || _isSwallowed || _isDragging)
        {
            e.Handled = true;
            return;
        }

        _hoverExpandTimer.Stop();
        _autoCollapseTimer.Stop();
        ConfigureContextMenuPlacement();
    }

    private int _contextMenuAnimGeneration;

    private void OnIslandContextMenuOpened(object sender, RoutedEventArgs e)
    {
        var gen = ++_contextMenuAnimGeneration;
        IslandContextMenu.ApplyTemplate();
        if (IslandContextMenu.Template?.FindName("MenuRootBorder", IslandContextMenu) is not Border menuRoot
            || IslandContextMenu.Template?.FindName("MenuOpenScaleTransform", IslandContextMenu) is not ScaleTransform scale)
        {
            return;
        }

        menuRoot.BeginAnimation(OpacityProperty, null);
        scale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
        scale.BeginAnimation(ScaleTransform.ScaleYProperty, null);

        if (_powerAndMotionMonitor.IsReducedMotionEnabled)
        {
            menuRoot.Opacity = 1.0;
            scale.ScaleX = 1.0;
            scale.ScaleY = 1.0;
            return;
        }

        var duration = TimeSpan.FromMilliseconds(150);
        menuRoot.Opacity = 0.0;
        scale.ScaleX = 0.96;
        scale.ScaleY = 0.96;

        var fade = new DoubleAnimation(0.0, 1.0, duration) { EasingFunction = _cubicEaseOut };
        var sx = new DoubleAnimation(0.96, 1.0, duration) { EasingFunction = _cubicEaseOut };
        var sy = new DoubleAnimation(0.96, 1.0, duration) { EasingFunction = _cubicEaseOut };
        fade.Completed += (_, _) =>
        {
            if (_contextMenuAnimGeneration != gen)
            {
                return;
            }

            menuRoot.BeginAnimation(OpacityProperty, null);
            scale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
            scale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
            menuRoot.Opacity = 1.0;
            scale.ScaleX = 1.0;
            scale.ScaleY = 1.0;
        };

        menuRoot.BeginAnimation(OpacityProperty, fade);
        scale.BeginAnimation(ScaleTransform.ScaleXProperty, sx);
        scale.BeginAnimation(ScaleTransform.ScaleYProperty, sy);
    }

    private void OnIslandContextMenuClosed(object sender, RoutedEventArgs e)
    {
        _contextMenuAnimGeneration++;
        if (IslandContextMenu.Template?.FindName("MenuRootBorder", IslandContextMenu) is Border menuRoot
            && IslandContextMenu.Template?.FindName("MenuOpenScaleTransform", IslandContextMenu) is ScaleTransform scale)
        {
            menuRoot.BeginAnimation(OpacityProperty, null);
            scale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
            scale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
            menuRoot.Opacity = 1.0;
            scale.ScaleX = 1.0;
            scale.ScaleY = 1.0;
        }
    }

    internal void ConfigureContextMenuPlacement()
    {
        var (insetLeft, visualW, visualH) = GetCurrentVisualDimensions(_currentVisualSpec, _floatingProgress);

        IslandContextMenu.PlacementTarget = MainIslandSurfaceHost;
        IslandContextMenu.PlacementRectangle = new Rect(insetLeft, 0.0, visualW, visualH);

        const double menuGapDip = 8.0;
        if (IsEffectiveEdgeDock)
        {
            switch (_dockEdge)
            {
                case ScreenEdge.Left:
                    IslandContextMenu.Placement = PlacementMode.Right;
                    IslandContextMenu.HorizontalOffset = menuGapDip;
                    IslandContextMenu.VerticalOffset = 0.0;
                    return;
                case ScreenEdge.Right:
                    IslandContextMenu.Placement = PlacementMode.Left;
                    IslandContextMenu.HorizontalOffset = -menuGapDip;
                    IslandContextMenu.VerticalOffset = 0.0;
                    return;
                case ScreenEdge.Bottom:
                    IslandContextMenu.Placement = PlacementMode.Top;
                    IslandContextMenu.HorizontalOffset = 0.0;
                    IslandContextMenu.VerticalOffset = -menuGapDip;
                    return;
            }
        }

        var workArea = IslandPositionMath.GetEffectiveWorkArea(_currentMonitor);
        var scale = IslandPositionMath.GetEffectiveDpiScale(_currentMonitor.DpiScale);
        var workBottomDip = (workArea.Top + workArea.Height) / scale;
        var bottomClearanceDip = workBottomDip - _currentVisualBoundsDip.Bottom;

        if (_islandStyle == IslandStyle.FloatingPill && bottomClearanceDip < 170.0)
        {
            IslandContextMenu.Placement = PlacementMode.Top;
            IslandContextMenu.HorizontalOffset = 0.0;
            IslandContextMenu.VerticalOffset = -menuGapDip;
        }
        else
        {
            IslandContextMenu.Placement = PlacementMode.Bottom;
            IslandContextMenu.HorizontalOffset = 0.0;
            IslandContextMenu.VerticalOffset = menuGapDip;
        }
    }

    private void OnHideForNowClicked(object sender, RoutedEventArgs e) => HideForNow();

    private void OnMenuSettingsClicked(object sender, RoutedEventArgs e) => _requestOpenSettings?.Invoke();

    private void OnMenuNotificationsClicked(object sender, RoutedEventArgs e)
    {
        _stateManager.IsNotificationsPaused = !_stateManager.IsNotificationsPaused;
    }

    private void OnMenuQuitClicked(object sender, RoutedEventArgs e) => _requestQuit?.Invoke();

    internal bool IsBumpSwipeArmedForTesting => _bumpSwipeArmed;

    internal bool IsMainDragArmedForTesting => _dragArmed || _isDragging;

    private void OnSwallowedBumpPreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (!_isSwallowed || e.ChangedButton != MouseButton.Left)
        {
            return;
        }

        _bumpSwipeArmed = true;
        _bumpSwipeStartScreenPx = SampleCursorScreenPosition(e.GetPosition(this));
        _hoverExpandTimer.Stop();
        if (e.LeftButton == MouseButtonState.Pressed)
        {
            SwallowedBumpHitTarget.CaptureMouse();
        }

        e.Handled = true;
    }

    private void OnSwallowedBumpPreviewMouseMove(object sender, MouseEventArgs e)
    {
        if (!_bumpSwipeArmed || !_isSwallowed)
        {
            return;
        }

        if (e.LeftButton != MouseButtonState.Pressed)
        {
            _bumpSwipeArmed = false;
            if (SwallowedBumpHitTarget.IsMouseCaptured)
            {
                SwallowedBumpHitTarget.ReleaseMouseCapture();
            }

            return;
        }

        var currentScreenPx = SampleCursorScreenPosition(e.GetPosition(this));
        var scale = IslandPositionMath.GetEffectiveDpiScale(_currentMonitor.DpiScale);
        var dxDip = (currentScreenPx.X - _bumpSwipeStartScreenPx.X) / scale;
        var dyDip = (currentScreenPx.Y - _bumpSwipeStartScreenPx.Y) / scale;

        TryRestoreFromBumpSwipeDelta(dxDip, dyDip, triggeredBySwipe: true);
        e.Handled = true;
    }

    private void OnSwallowedBumpPreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (!_bumpSwipeArmed)
        {
            if (_isSwallowed && e.ChangedButton == MouseButton.Left)
            {
                e.Handled = true;
            }

            return;
        }

        _bumpSwipeArmed = false;
        _suppressNextWindowMouseLeftButtonUp = false;
        if (SwallowedBumpHitTarget.IsMouseCaptured)
        {
            SwallowedBumpHitTarget.ReleaseMouseCapture();
        }

        RestoreFromSwallowed();
        e.Handled = true;
    }

    private void OnSwallowedBumpLostMouseCapture(object sender, MouseEventArgs e)
    {
        _bumpSwipeArmed = false;
    }

    internal bool SimulateBumpSwipeForTesting(double dxDip, double dyDip)
    {
        if (!_isSwallowed)
        {
            return false;
        }

        _bumpSwipeArmed = true;
        return TryRestoreFromBumpSwipeDelta(dxDip, dyDip, triggeredBySwipe: true);
    }

    private ScreenEdge ResolveSwallowedEdge() =>
        _islandStyle == IslandStyle.EdgeDock || (_islandStyle == IslandStyle.DockedNotch && _dockEdge != ScreenEdge.Top)
            ? _dockEdge
            : ScreenEdge.Top;

    private bool TryRestoreFromBumpSwipeDelta(double dxDip, double dyDip, bool triggeredBySwipe)
    {
        var inwardDip = ResolveSwallowedEdge() switch
        {
            ScreenEdge.Bottom => -dyDip,
            ScreenEdge.Left => dxDip,
            ScreenEdge.Right => -dxDip,
            _ => dyDip
        };

        if (inwardDip < BumpSwipeRestoreThresholdDip)
        {
            return false;
        }

        _bumpSwipeArmed = false;
        _suppressNextWindowMouseLeftButtonUp = triggeredBySwipe;
        RestoreFromSwallowed();
        return true;
    }

    private void UpdateSwallowedBumpPlacement()
    {
        switch (ResolveSwallowedEdge())
        {
            case ScreenEdge.Bottom:
                SwallowedBumpHitTarget.Width = 80;
                SwallowedBumpHitTarget.Height = 24;
                SwallowedBumpHitTarget.HorizontalAlignment = HorizontalAlignment.Center;
                SwallowedBumpHitTarget.VerticalAlignment = VerticalAlignment.Bottom;
                SwallowedBumpHandle.Width = 48;
                SwallowedBumpHandle.Height = 8;
                SwallowedBumpHandle.CornerRadius = new CornerRadius(6, 6, 0, 0);
                SwallowedBumpHandle.BorderThickness = new Thickness(1, 1, 1, 0);
                SwallowedBumpHandle.HorizontalAlignment = HorizontalAlignment.Center;
                SwallowedBumpHandle.VerticalAlignment = VerticalAlignment.Bottom;
                break;
            case ScreenEdge.Left:
                SwallowedBumpHitTarget.Width = 24;
                SwallowedBumpHitTarget.Height = 80;
                SwallowedBumpHitTarget.HorizontalAlignment = HorizontalAlignment.Left;
                SwallowedBumpHitTarget.VerticalAlignment = VerticalAlignment.Center;
                SwallowedBumpHandle.Width = 8;
                SwallowedBumpHandle.Height = 24;
                SwallowedBumpHandle.CornerRadius = new CornerRadius(0, 6, 6, 0);
                SwallowedBumpHandle.BorderThickness = new Thickness(0, 1, 1, 1);
                SwallowedBumpHandle.HorizontalAlignment = HorizontalAlignment.Left;
                SwallowedBumpHandle.VerticalAlignment = VerticalAlignment.Center;
                break;
            case ScreenEdge.Right:
                SwallowedBumpHitTarget.Width = 24;
                SwallowedBumpHitTarget.Height = 80;
                SwallowedBumpHitTarget.HorizontalAlignment = HorizontalAlignment.Right;
                SwallowedBumpHitTarget.VerticalAlignment = VerticalAlignment.Center;
                SwallowedBumpHandle.Width = 8;
                SwallowedBumpHandle.Height = 24;
                SwallowedBumpHandle.CornerRadius = new CornerRadius(6, 0, 0, 6);
                SwallowedBumpHandle.BorderThickness = new Thickness(1, 1, 0, 1);
                SwallowedBumpHandle.HorizontalAlignment = HorizontalAlignment.Right;
                SwallowedBumpHandle.VerticalAlignment = VerticalAlignment.Center;
                break;
            default:
                SwallowedBumpHitTarget.Width = 80;
                SwallowedBumpHitTarget.Height = 24;
                SwallowedBumpHitTarget.HorizontalAlignment = HorizontalAlignment.Center;
                SwallowedBumpHitTarget.VerticalAlignment = VerticalAlignment.Top;
                SwallowedBumpHandle.Width = 48;
                SwallowedBumpHandle.Height = 8;
                SwallowedBumpHandle.CornerRadius = new CornerRadius(0, 0, 6, 6);
                SwallowedBumpHandle.BorderThickness = new Thickness(1, 0, 1, 1);
                SwallowedBumpHandle.HorizontalAlignment = HorizontalAlignment.Center;
                SwallowedBumpHandle.VerticalAlignment = VerticalAlignment.Top;
                break;
        }
    }

    public void ReanchorToPrimaryMonitor()
    {
        _currentMonitor = _displayTopologyMonitor.GetPrimaryMonitor();
        _persistedOffsetXDip = 0.0;
        _persistedFloatingTopOffsetDip = null;
        _liveOffsetXDip = 0.0;
        _liveTopOffsetDip = IslandPositionMath.ResolveEffectiveTopOffsetDip(_islandStyle, null);
        ReanchorCurrentSpec();
        SyncFullscreenForCurrentMonitor();
        PositionCommitted?.Invoke(this, new IslandPositionCommittedEventArgs(0.0, null));
    }

    public void ReanchorToTargetMonitor()
    {
        _currentMonitor = _displayTopologyMonitor.ResolveTargetMonitor(_monitorSelectionMode, _specificMonitorDeviceId);
        ReanchorCurrentSpec();
        SyncFullscreenForCurrentMonitor();
    }

    public void BeginInteractiveInput()
    {
        if (_interactiveInputActive)
        {
            return;
        }

        _interactiveInputActive = true;
        _stateManager.SetInputFocusActive(true);
        if (_hwnd != 0)
        {
            _overlayWindowAdapter.SetInteractiveFocusMode(_hwnd, allowFocus: true);
        }
    }

    public void EndInteractiveInput()
    {
        if (!_interactiveInputActive)
        {
            return;
        }

        _interactiveInputActive = false;
        _stateManager.SetInputFocusActive(false);
        if (_hwnd != 0)
        {
            _overlayWindowAdapter.SetInteractiveFocusMode(_hwnd, allowFocus: false);
        }
    }

    internal bool HitTestInteractiveSurfaceDip(Point windowDipPoint)
    {
        if (_isClickThroughActive)
        {
            return false;
        }

        if (_isSwallowed)
        {
            if (SwallowedBumpHitTarget.IsVisible)
            {
                try
                {
                    var ptInBump = TranslatePoint(windowDipPoint, SwallowedBumpHitTarget);
                    var hitW = SwallowedBumpHitTarget.ActualWidth > 0 ? SwallowedBumpHitTarget.ActualWidth : SwallowedBumpHitTarget.Width;
                    var hitH = SwallowedBumpHitTarget.ActualHeight > 0 ? SwallowedBumpHitTarget.ActualHeight : SwallowedBumpHitTarget.Height;
                    if (ptInBump.X >= 0 && ptInBump.X <= hitW && ptInBump.Y >= 0 && ptInBump.Y <= hitH)
                    {
                        return true;
                    }
                }
                catch (InvalidOperationException)
                {
                }
            }

            return false;
        }

        if (NotchSurfacePath.IsVisible && NotchSurfacePath.Data is Geometry surfaceGeometry)
        {
            try
            {
                var ptInPath = TranslatePoint(windowDipPoint, NotchSurfacePath);
                if (surfaceGeometry.FillContains(ptInPath)
                    || surfaceGeometry.StrokeContains(_hitTestStrokePen, ptInPath))
                {
                    return true;
                }
            }
            catch (InvalidOperationException)
            {
            }
        }

        return false;
    }

    internal void SetHoveringForTesting(bool overSurface) =>
        UpdatePointerSurfaceHoverState(overSurface);

    internal void SimulateDragGestureForTesting(double deltaXDip, double deltaYDip, bool completeDrop = true)
    {
        if (_lockIslandPosition)
        {
            return;
        }

        _dragArmed = true;
        _isDragging = false;
        _dragHandledClickSuppression = false;
        _dragStartOffsetXDip = _liveOffsetXDip;
        _dragStartTopOffsetDip = _islandStyle == IslandStyle.FloatingPill ? _liveTopOffsetDip : 0.0;
        _liveDragEdgePullDip = 0.0;
        ApplyDragDeltaDip(deltaXDip, deltaYDip, capturePointer: false);

        if (completeDrop)
        {
            FinishArmedOrActiveDrag(commit: true);
        }
    }

    internal void ForceCompleteActiveMotionForTesting()
    {
        if (!_motionHookAttached)
        {
            return;
        }

        if (_styleMorphActive)
        {
            _floatingProgress = _styleMorphTarget;
            _styleMorphActive = false;
        }

        if (_stateMorphActive)
        {
            _stateMorphActive = false;
            MorphScaleTransform.ScaleX = 1.0;
            MorphScaleTransform.ScaleY = 1.0;
        }

        if (_positionGlideActive)
        {
            _liveOffsetXDip = _glideTargetOffsetXDip;
            _liveTopOffsetDip = _glideTargetTopOffsetDip;
            _positionGlideActive = false;
        }

        if (_liftAnimActive)
        {
            _currentLiftScale = _liftTargetScale;
            _currentShadowOpacity = _liftTargetShadowOpacity;
            _currentShadowBlur = _liftTargetShadowBlur;
            _currentShadowDepth = _liftTargetShadowDepth;
            _liftAnimActive = false;
        }

        ApplyResolvedPlacementFrame();
        UpdateShadowAndScaleVisuals();
        DetachMotionLoopIfIdle();
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);

        _hwnd = new WindowInteropHelper(this).Handle;
        _hwndSource = HwndSource.FromHwnd(_hwnd);
        _hwndSource?.AddHook(WndProc);

        _overlayWindowAdapter.ApplyNonActivatingStyles(_hwnd);
        _powerAndMotionMonitor.Attach(_hwnd);
        _fullscreenDetector.Attach(_hwnd);
        WidgetHostControl.SetReducedMotion(_powerAndMotionMonitor.IsReducedMotionEnabled);

        _floatingProgress = !IsSideEdgeDock && _islandStyle is IslandStyle.FloatingPill or IslandStyle.EdgeDock ? 1.0 : 0.0;
        _styleMorphTarget = _floatingProgress;
        _liveOffsetXDip = _persistedOffsetXDip;
        _liveTopOffsetDip = IslandPositionMath.ResolveEffectiveTopOffsetDip(_islandStyle, _persistedFloatingTopOffsetDip);

        UpdateLiftTarget(immediate: true);
        ReanchorToTargetMonitor();
        ApplyVisualState(_stateManager.CurrentState, immediate: true);
    }

    protected override void OnClosed(EventArgs e)
    {
        DetachMotionLoop();
        StopAuroraShimmer();
        StopAllTransientTimers();

        _inputFocusSubscription?.Dispose();
        _inputFocusSubscription = null;
        _notificationPeekContentSubscription?.Dispose();
        _notificationPeekContentSubscription = null;
        _notificationPeekDismissSubscription?.Dispose();
        _notificationPeekDismissSubscription = null;

        _stateManager.StateChanged -= OnShellStateChanged;
        _stateManager.CompactPillUpdated -= OnCompactPillUpdated;
        _displayTopologyMonitor.MonitorChanged -= OnMonitorChanged;
        _displayTopologyMonitor.DpiChanged -= OnDpiChanged;
        _fullscreenDetector.FullscreenStateChanged -= OnFullscreenStateChanged;
        _powerAndMotionMonitor.PowerProfileChanged -= OnPowerProfileChanged;
        _powerAndMotionMonitor.ReducedMotionChanged -= OnReducedMotionChanged;
        _powerAndMotionMonitor.SessionLockChanged -= OnSessionLockChanged;
        _globalHotkeyService.HotkeyPressed -= OnGlobalHotkeyPressed;

        _extraMessageHooks.Clear();
        _hwndSource?.RemoveHook(WndProc);
        _hwndSource = null;

        base.OnClosed(e);
    }

    private static DispatcherTimer CreateOneShotTimer(TimeSpan interval, EventHandler handler)
    {
        var timer = new DispatcherTimer(DispatcherPriority.Normal)
        {
            Interval = interval
        };
        timer.Tick += handler;
        return timer;
    }

    private void OnShellStateChanged(object? sender, IslandStateChangedEventArgs e)
    {
        if (Dispatcher.CheckAccess())
        {
            ApplyVisualState(e.NewState, immediate: false);
        }
        else
        {
            Dispatcher.BeginInvoke(() => ApplyVisualState(e.NewState, immediate: false));
        }
    }

    private void OnCompactPillUpdated(object? sender, EventArgs e)
    {
        void SyncBadge() => ActiveBadgeText.Text = _stateManager.CompactPillBadgeText ?? "Active";

        if (Dispatcher.CheckAccess())
        {
            SyncBadge();
        }
        else
        {
            Dispatcher.BeginInvoke(SyncBadge);
        }
    }

    private void OnMonitorChanged(object? sender, MonitorInfo monitor)
    {
        Dispatcher.BeginInvoke(() =>
        {
            _currentMonitor = _displayTopologyMonitor.ResolveTargetMonitor(_monitorSelectionMode, _specificMonitorDeviceId);
            ReanchorCurrentSpec();
            SyncFullscreenForCurrentMonitor();
        });
    }

    private void OnDpiChanged(object? sender, double scale)
    {
        Dispatcher.BeginInvoke(() =>
        {
            _currentMonitor = _currentMonitor with { DpiScale = scale };
            ReanchorCurrentSpec();
        });
    }

    private void OnFullscreenStateChanged(object? sender, FullscreenStateChangedEventArgs e)
    {
        if (e.MonitorHandle == _currentMonitor.Handle)
        {
            _stateManager.SetFullscreenOnHostMonitor(e.IsFullscreen);
        }
    }

    private void OnPowerProfileChanged(object? sender, PowerProfile profile) => EvaluateSystemSuspension();

    private void OnSessionLockChanged(object? sender, bool isLocked) => EvaluateSystemSuspension();

    private void OnReducedMotionChanged(object? sender, bool isReducedMotion)
    {
        void SyncMotion()
        {
            if (ActiveCustomContentPresenter.Content is IReducedMotionAware primaryAware)
            {
                primaryAware.SetReducedMotion(isReducedMotion);
            }

            if (ActiveCompanionContentPresenter.Content is IReducedMotionAware aware)
            {
                aware.SetReducedMotion(isReducedMotion);
            }

            if (CollapsedOverlayContentPresenter.Content is IReducedMotionAware collapsedAware)
            {
                collapsedAware.SetReducedMotion(isReducedMotion);
            }

            WidgetHostControl.SetReducedMotion(isReducedMotion);

            if (isReducedMotion)
            {
                ForceCompleteActiveMotionForTesting();
                if (_isCompanionAnimatingExit)
                {
                    FinalizeCompanionExit(clearContent: _targetCompanionContent is null);
                }
                else if (_stateManager.CurrentState == IslandShellState.Active && _targetCompanionContent is not null)
                {
                    AnimateCompanionEnter(immediate: true);
                }
            }

            SyncAuroraShimmerState();
        }

        if (Dispatcher.CheckAccess())
        {
            SyncMotion();
        }
        else
        {
            Dispatcher.BeginInvoke(SyncMotion);
        }
    }

    private void EvaluateSystemSuspension()
    {
        var suspended = _powerAndMotionMonitor.CurrentPowerProfile == PowerProfile.DisplayOff
            || _powerAndMotionMonitor.IsSessionLocked;
        _stateManager.SetSystemSuspended(suspended);
    }

    private void OnGlobalHotkeyPressed(object? sender, EventArgs e)
    {
        if (Dispatcher.CheckAccess())
        {
            _stateManager.ToggleHotkeySummon();
        }
        else
        {
            Dispatcher.BeginInvoke(() => _stateManager.ToggleHotkeySummon());
        }
    }

    private void ApplyVisualState(IslandShellState nextState, bool immediate)
    {
        if (nextState != IslandShellState.Expanded)
        {
            EndInteractiveInput();
        }

        if (nextState is IslandShellState.Fullscreen or IslandShellState.Suspended)
        {
            StopAllTransientTimers();
            _styleMorphActive = false;
            _stateMorphActive = false;
            _positionGlideActive = false;
            _liftAnimActive = false;
            DetachMotionLoop();
            StopAuroraShimmer();
            RestoreClickThroughImmediate();

            if (_targetCompanionContent is null || ActiveCompanionHost.Visibility == Visibility.Visible)
            {
                FinalizeCompanionExit(clearContent: _targetCompanionContent is null);
            }

            if (_hwnd != 0)
            {
                _overlayWindowAdapter.HideOverlay(_hwnd);
            }

            _renderedState = nextState;
        SyncAuroraShimmerState();
            return;
        }

        if (nextState == IslandShellState.Notification)
        {
            _notificationPeekTimer.Stop();
            _notificationPeekTimer.Interval = _stateManager.CurrentNotificationTtl;
            _notificationPeekTimer.Start();
        }
        else
        {
            _notificationPeekTimer.Stop();
        }

        var reducedMotion = immediate || _powerAndMotionMonitor.IsReducedMotionEnabled;
        var previousSpec = _currentVisualSpec;
        var previousVisualRect = _currentVisualBoundsDip.Width > 0
            ? _currentVisualBoundsDip
            : ResolveTargetPlacementForSpec(previousSpec, _floatingProgress).VisualRectDip;

        var targetSpec = GetSpecForCurrentPlacement(nextState);
        var isExpanding = (targetSpec.WidthDip * targetSpec.HeightDip) >= (previousSpec.WidthDip * previousSpec.HeightDip);
        _currentVisualSpec = targetSpec;

        if (_hwnd != 0)
        {
            _overlayWindowAdapter.ShowOverlay(_hwnd);
        }

        ApplyOrientationAwareShellChrome(nextState);
        NotifyOrientationAwareContent();
        UpdateLayerVisibility(nextState);

        // Update bottom-edge companion slim bar cleanly for target shell state
        if (nextState == IslandShellState.Active && _targetCompanionContent is not null)
        {
            AnimateCompanionEnter(reducedMotion);
        }
        else if (ActiveCompanionHost.Visibility == Visibility.Visible || _isCompanionRenderedVisible || _isCompanionAnimatingExit)
        {
            AnimateCompanionExit(
                clearContentOnComplete: _targetCompanionContent is null,
                immediate: reducedMotion);
        }

        _renderedState = nextState;
        SyncAuroraShimmerState();

        var targetPlacement = ResolveTargetPlacementForSpec(targetSpec, _floatingProgress);

        if (reducedMotion || previousSpec == targetSpec)
        {
            _stateMorphActive = false;
            MorphScaleTransform.ScaleX = 1.0;
            MorphScaleTransform.ScaleY = 1.0;
            ApplyResolvedPlacementFrame();
            DetachMotionLoopIfIdle();
        }
        else
        {
            _stateStartVisualRect = previousVisualRect;
            _stateTargetVisualRect = targetPlacement.VisualRectDip;
            _stateMorphDurationMs = isExpanding ? 220.0 : 180.0;
            _stateMorphStartTimestamp = Stopwatch.GetTimestamp();
            _stateMorphActive = true;

            ApplyStateTransitionFrame(0.0);
            EnsureMotionLoopAttached();
        }

        UpdateLiftTarget(immediate: reducedMotion);
        _logger?.Debug($"Island rendered state {nextState} ({targetSpec.WidthDip}x{targetSpec.HeightDip} DIP).");
    }

    private void TransitionStyleAndPosition(bool immediate)
    {
        var targetFloating = !IsSideEdgeDock && _islandStyle is IslandStyle.FloatingPill or IslandStyle.EdgeDock ? 1.0 : 0.0;
        var targetTopOffset = IslandPositionMath.ResolveEffectiveTopOffsetDip(_islandStyle, _persistedFloatingTopOffsetDip);

        if (immediate || _powerAndMotionMonitor.IsReducedMotionEnabled)
        {
            _styleMorphActive = false;
            _floatingProgress = targetFloating;
            _styleMorphTarget = targetFloating;

            _positionGlideActive = false;
            _liveOffsetXDip = _persistedOffsetXDip;
            _liveTopOffsetDip = targetTopOffset;

            UpdateLiftTarget(immediate: true);
            ApplyResolvedPlacementFrame();
            DetachMotionLoopIfIdle();
            return;
        }

        if (Math.Abs(_floatingProgress - targetFloating) > 0.001)
        {
            _styleMorphStart = _floatingProgress;
            _styleMorphTarget = targetFloating;
            _styleMorphStartTimestamp = Stopwatch.GetTimestamp();
            _styleMorphActive = true;
        }
        else
        {
            _styleMorphActive = false;
            _floatingProgress = targetFloating;
            _styleMorphTarget = targetFloating;
        }

        StartPositionGlide(_persistedOffsetXDip, targetTopOffset, StyleMorphDurationMs, immediate: false);
        UpdateLiftTarget(immediate: false);
        EnsureMotionLoopAttached();
    }

    private void StartPositionGlide(double targetOffsetXDip, double targetTopOffsetDip, double durationMs, bool immediate)
    {
        if (immediate || _powerAndMotionMonitor.IsReducedMotionEnabled)
        {
            _positionGlideActive = false;
            _liveOffsetXDip = targetOffsetXDip;
            _liveTopOffsetDip = targetTopOffsetDip;
            ApplyResolvedPlacementFrame();
            DetachMotionLoopIfIdle();
            return;
        }

        if (Math.Abs(_liveOffsetXDip - targetOffsetXDip) <= 0.25
            && Math.Abs(_liveTopOffsetDip - targetTopOffsetDip) <= 0.25)
        {
            _positionGlideActive = false;
            _liveOffsetXDip = targetOffsetXDip;
            _liveTopOffsetDip = targetTopOffsetDip;
            ApplyResolvedPlacementFrame();
            DetachMotionLoopIfIdle();
            return;
        }

        _glideStartOffsetXDip = _liveOffsetXDip;
        _glideStartTopOffsetDip = _liveTopOffsetDip;
        _glideTargetOffsetXDip = targetOffsetXDip;
        _glideTargetTopOffsetDip = targetTopOffsetDip;
        _glideDurationMs = Math.Max(1.0, durationMs);
        _glideStartTimestamp = Stopwatch.GetTimestamp();
        _positionGlideActive = true;

        EnsureMotionLoopAttached();
    }

    private void UpdateLiftTarget(bool immediate)
    {
        double targetScale;
        double targetShadowOpacity;
        double targetBlur;
        double targetDepth;

        if (_isDragging)
        {
            targetScale = DragLiftScale;
            targetShadowOpacity = _islandStyle == IslandStyle.FloatingPill ? DragShadowOpacity : 0.30;
            targetBlur = 16.0;
            targetDepth = 5.0;
        }
        else if (_islandStyle == IslandStyle.FloatingPill
                 || (_styleMorphActive ? _styleMorphTarget > 0.05 : _floatingProgress > 0.05))
        {
            targetScale = _isPointerHoveringSurface ? FloatingHoverLiftScale : 1.0;
            targetShadowOpacity = _isPointerHoveringSurface ? FloatingHoverShadowOpacity : FloatingRestingShadowOpacity;
            targetBlur = _isPointerHoveringSurface ? 15.0 : 12.0;
            targetDepth = _isPointerHoveringSurface ? 4.0 : 3.0;
        }
        else
        {
            targetScale = 1.0;
            targetShadowOpacity = 0.0;
            targetBlur = 12.0;
            targetDepth = 3.0;
        }

        if (immediate || _powerAndMotionMonitor.IsReducedMotionEnabled)
        {
            _liftAnimActive = false;
            _currentLiftScale = targetScale;
            _currentShadowOpacity = targetShadowOpacity;
            _currentShadowBlur = targetBlur;
            _currentShadowDepth = targetDepth;
            _liftTargetScale = targetScale;
            _liftTargetShadowOpacity = targetShadowOpacity;
            _liftTargetShadowBlur = targetBlur;
            _liftTargetShadowDepth = targetDepth;
            UpdateShadowAndScaleVisuals();
            ApplyResolvedPlacementFrame();
            DetachMotionLoopIfIdle();
            return;
        }

        if (Math.Abs(_currentLiftScale - targetScale) <= 0.0005
            && Math.Abs(_currentShadowOpacity - targetShadowOpacity) <= 0.002)
        {
            _liftAnimActive = false;
            _liftTargetScale = targetScale;
            _liftTargetShadowOpacity = targetShadowOpacity;
            _liftTargetShadowBlur = targetBlur;
            _liftTargetShadowDepth = targetDepth;
            return;
        }

        _liftStartScale = _currentLiftScale;
        _liftStartShadowOpacity = _currentShadowOpacity;
        _liftStartShadowBlur = _currentShadowBlur;
        _liftStartShadowDepth = _currentShadowDepth;

        _liftTargetScale = targetScale;
        _liftTargetShadowOpacity = targetShadowOpacity;
        _liftTargetShadowBlur = targetBlur;
        _liftTargetShadowDepth = targetDepth;

        _liftDurationMs = _isDragging ? 120.0 : LiftDurationMs;
        _liftStartTimestamp = Stopwatch.GetTimestamp();
        _liftAnimActive = true;

        EnsureMotionLoopAttached();
    }

    private void AnimateCompanionEnter(bool immediate)
    {
        var generation = ++_companionTransitionGeneration;
        _isCompanionAnimatingExit = false;
        _isCompanionRenderedVisible = true;

        var isVertical = IsVerticalSideCapsule(IslandShellState.Active);
        var scaleProp = isVertical ? ScaleTransform.ScaleXProperty : ScaleTransform.ScaleYProperty;
        var currentScale = isVertical ? ActiveCompanionScaleTransform.ScaleX : ActiveCompanionScaleTransform.ScaleY;
        var currentlyVisible = ActiveCompanionHost.Visibility == Visibility.Visible && ActiveCompanionHost.Opacity > 0.01;
        var fromOpacity = currentlyVisible ? ActiveCompanionHost.Opacity : 0.0;
        var fromScale = currentlyVisible ? currentScale : 0.2;

        ActiveCompanionHost.BeginAnimation(OpacityProperty, null);
        ActiveCompanionScaleTransform.BeginAnimation(ScaleTransform.ScaleXProperty, null);
        ActiveCompanionScaleTransform.BeginAnimation(ScaleTransform.ScaleYProperty, null);

        ActiveCompanionHost.Visibility = Visibility.Visible;

        if (immediate)
        {
            ActiveCompanionHost.Opacity = 1.0;
            ActiveCompanionScaleTransform.ScaleX = 1.0;
            ActiveCompanionScaleTransform.ScaleY = 1.0;
            return;
        }

        ActiveCompanionHost.Opacity = fromOpacity;
        if (isVertical)
        {
            ActiveCompanionScaleTransform.ScaleX = fromScale;
            ActiveCompanionScaleTransform.ScaleY = 1.0;
        }
        else
        {
            ActiveCompanionScaleTransform.ScaleX = 1.0;
            ActiveCompanionScaleTransform.ScaleY = fromScale;
        }

        var duration = TimeSpan.FromMilliseconds(CompanionEnterDurationMs);
        var fadeAnim = new DoubleAnimation(fromOpacity, 1.0, duration) { EasingFunction = _cubicEaseOut };
        var scaleAnim = new DoubleAnimation(fromScale, 1.0, duration) { EasingFunction = _cubicEaseOut };

        fadeAnim.Completed += (_, _) =>
        {
            if (_companionTransitionGeneration != generation || !_isCompanionRenderedVisible)
            {
                return;
            }

            ActiveCompanionHost.BeginAnimation(OpacityProperty, null);
            ActiveCompanionScaleTransform.BeginAnimation(ScaleTransform.ScaleXProperty, null);
            ActiveCompanionScaleTransform.BeginAnimation(ScaleTransform.ScaleYProperty, null);
            ActiveCompanionHost.Opacity = 1.0;
            ActiveCompanionScaleTransform.ScaleX = 1.0;
            ActiveCompanionScaleTransform.ScaleY = 1.0;
        };

        ActiveCompanionHost.BeginAnimation(OpacityProperty, fadeAnim);
        ActiveCompanionScaleTransform.BeginAnimation(scaleProp, scaleAnim);
    }

    private void AnimateCompanionExit(bool clearContentOnComplete, bool immediate)
    {
        var generation = ++_companionTransitionGeneration;
        _isCompanionRenderedVisible = false;

        if (immediate || ActiveCompanionHost.Visibility != Visibility.Visible || ActiveCompanionHost.Opacity <= 0.01)
        {
            FinalizeCompanionExit(clearContentOnComplete);
            return;
        }

        _isCompanionAnimatingExit = true;

        var isVertical = IsVerticalSideCapsule(IslandShellState.Active);
        var scaleProp = isVertical ? ScaleTransform.ScaleXProperty : ScaleTransform.ScaleYProperty;
        var fromOpacity = ActiveCompanionHost.Opacity;
        var fromScale = isVertical ? ActiveCompanionScaleTransform.ScaleX : ActiveCompanionScaleTransform.ScaleY;

        ActiveCompanionHost.BeginAnimation(OpacityProperty, null);
        ActiveCompanionScaleTransform.BeginAnimation(ScaleTransform.ScaleXProperty, null);
        ActiveCompanionScaleTransform.BeginAnimation(ScaleTransform.ScaleYProperty, null);

        ActiveCompanionHost.Opacity = fromOpacity;
        if (isVertical)
        {
            ActiveCompanionScaleTransform.ScaleX = fromScale;
            ActiveCompanionScaleTransform.ScaleY = 1.0;
        }
        else
        {
            ActiveCompanionScaleTransform.ScaleX = 1.0;
            ActiveCompanionScaleTransform.ScaleY = fromScale;
        }

        var duration = TimeSpan.FromMilliseconds(CompanionExitDurationMs);
        var fadeAnim = new DoubleAnimation(fromOpacity, 0.0, duration) { EasingFunction = _cubicEaseOut };
        var scaleAnim = new DoubleAnimation(fromScale, 0.2, duration) { EasingFunction = _cubicEaseOut };

        fadeAnim.Completed += (_, _) =>
        {
            if (_companionTransitionGeneration != generation || _isCompanionRenderedVisible)
            {
                return;
            }

            FinalizeCompanionExit(clearContentOnComplete);
        };

        ActiveCompanionHost.BeginAnimation(OpacityProperty, fadeAnim);
        ActiveCompanionScaleTransform.BeginAnimation(scaleProp, scaleAnim);
    }

    private void FinalizeCompanionExit(bool clearContent)
    {
        _isCompanionAnimatingExit = false;
        _isCompanionRenderedVisible = false;

        ActiveCompanionHost.BeginAnimation(OpacityProperty, null);
        ActiveCompanionScaleTransform.BeginAnimation(ScaleTransform.ScaleXProperty, null);
        ActiveCompanionScaleTransform.BeginAnimation(ScaleTransform.ScaleYProperty, null);

        var isVertical = IsVerticalSideCapsule(IslandShellState.Active);
        ActiveCompanionHost.Visibility = Visibility.Collapsed;
        ActiveCompanionHost.Opacity = 0.0;
        ActiveCompanionScaleTransform.ScaleX = isVertical ? 0.2 : 1.0;
        ActiveCompanionScaleTransform.ScaleY = isVertical ? 1.0 : 0.2;

        if (clearContent)
        {
            ActiveCompanionContentPresenter.Content = null;
        }
    }

    private void EnsureMotionLoopAttached()
    {
        if (_motionHookAttached)
        {
            return;
        }

        _motionHookAttached = true;
        CompositionTarget.Rendering += OnCompositionTargetRendering;
    }

    private void DetachMotionLoopIfIdle()
    {
        if (!_styleMorphActive && !_stateMorphActive && !_positionGlideActive && !_liftAnimActive)
        {
            DetachMotionLoop();
        }
    }

    private void DetachMotionLoop()
    {
        if (!_motionHookAttached)
        {
            return;
        }

        _motionHookAttached = false;
        CompositionTarget.Rendering -= OnCompositionTargetRendering;
    }

    private void OnCompositionTargetRendering(object? sender, EventArgs e)
    {
        var now = Stopwatch.GetTimestamp();

        if (_styleMorphActive)
        {
            var elapsedMs = Stopwatch.GetElapsedTime(_styleMorphStartTimestamp, now).TotalMilliseconds;
            var rawT = Math.Clamp(elapsedMs / StyleMorphDurationMs, 0.0, 1.0);
            var eased = _cubicEaseOut.Ease(rawT);
            _floatingProgress = IslandPositionMath.Lerp(_styleMorphStart, _styleMorphTarget, eased);
            if (rawT >= 1.0)
            {
                _floatingProgress = _styleMorphTarget;
                _styleMorphActive = false;
            }
        }

        if (_positionGlideActive)
        {
            var elapsedMs = Stopwatch.GetElapsedTime(_glideStartTimestamp, now).TotalMilliseconds;
            var rawT = Math.Clamp(elapsedMs / _glideDurationMs, 0.0, 1.0);
            var eased = _cubicEaseOut.Ease(rawT);
            _liveOffsetXDip = IslandPositionMath.Lerp(_glideStartOffsetXDip, _glideTargetOffsetXDip, eased);
            _liveTopOffsetDip = IslandPositionMath.Lerp(_glideStartTopOffsetDip, _glideTargetTopOffsetDip, eased);
            if (rawT >= 1.0)
            {
                _liveOffsetXDip = _glideTargetOffsetXDip;
                _liveTopOffsetDip = _glideTargetTopOffsetDip;
                _positionGlideActive = false;
            }
        }

        if (_liftAnimActive)
        {
            var elapsedMs = Stopwatch.GetElapsedTime(_liftStartTimestamp, now).TotalMilliseconds;
            var rawT = Math.Clamp(elapsedMs / _liftDurationMs, 0.0, 1.0);
            var eased = _cubicEaseOut.Ease(rawT);
            _currentLiftScale = IslandPositionMath.Lerp(_liftStartScale, _liftTargetScale, eased);
            _currentShadowOpacity = IslandPositionMath.Lerp(_liftStartShadowOpacity, _liftTargetShadowOpacity, eased);
            _currentShadowBlur = IslandPositionMath.Lerp(_liftStartShadowBlur, _liftTargetShadowBlur, eased);
            _currentShadowDepth = IslandPositionMath.Lerp(_liftStartShadowDepth, _liftTargetShadowDepth, eased);
            if (rawT >= 1.0)
            {
                _currentLiftScale = _liftTargetScale;
                _currentShadowOpacity = _liftTargetShadowOpacity;
                _currentShadowBlur = _liftTargetShadowBlur;
                _currentShadowDepth = _liftTargetShadowDepth;
                _liftAnimActive = false;
            }
        }

        UpdateShadowAndScaleVisuals();

        if (_stateMorphActive)
        {
            var elapsedMs = Stopwatch.GetElapsedTime(_stateMorphStartTimestamp, now).TotalMilliseconds;
            var rawT = Math.Clamp(elapsedMs / _stateMorphDurationMs, 0.0, 1.0);
            var eased = _cubicEaseOut.Ease(rawT);
            ApplyStateTransitionFrame(eased);
            if (rawT >= 1.0)
            {
                _stateMorphActive = false;
                MorphScaleTransform.ScaleX = 1.0;
                MorphScaleTransform.ScaleY = 1.0;
                ApplyResolvedPlacementFrame();
            }
        }
        else
        {
            ApplyResolvedPlacementFrame();
        }

        DetachMotionLoopIfIdle();
    }

    private void ApplyStateTransitionFrame(double easedProgress)
    {
        var spec = _currentVisualSpec;
        UpdateSurfaceGeometry(spec);

        var padding = ResolveCurrentPadding(spec);
        var targetPlacement = ResolveTargetPlacementForSpec(spec, _floatingProgress);
        _stateTargetVisualRect = targetPlacement.VisualRectDip;

        var fromScaleX = Math.Clamp(_stateStartVisualRect.Width / Math.Max(1.0, _stateTargetVisualRect.Width), 0.05, 16.0);
        var fromScaleY = Math.Clamp(_stateStartVisualRect.Height / Math.Max(1.0, _stateTargetVisualRect.Height), 0.05, 16.0);
        var scaleX = IslandPositionMath.Lerp(fromScaleX, 1.0, easedProgress);
        var scaleY = IslandPositionMath.Lerp(fromScaleY, 1.0, easedProgress);

        var (originX, originY) = GetMorphTransformOrigin();
        MorphScaleTransform.CenterX = spec.WidthDip * originX;
        MorphScaleTransform.CenterY = spec.HeightDip * originY;
        MorphScaleTransform.ScaleX = scaleX;
        MorphScaleTransform.ScaleY = scaleY;

        var (earInset, _, _) = GetCurrentVisualDimensions(spec, _floatingProgress);

        var windowW = spec.WidthDip + padding.Left + padding.Right;
        var windowH = spec.HeightDip + padding.Top + padding.Bottom;

        var frameWindowRect = IslandPositionMath.InterpolateSurfaceTransitionWindowRect(
            _stateStartVisualRect,
            _stateTargetVisualRect,
            spec.WidthDip,
            spec.HeightDip,
            earInset,
            padding.Left,
            padding.Top,
            windowW,
            windowH,
            transformOriginX: originX,
            transformOriginY: originY,
            easedProgress);

        _currentVisualBoundsDip = new DipRect(
            IslandPositionMath.Lerp(_stateStartVisualRect.Left, _stateTargetVisualRect.Left, easedProgress),
            IslandPositionMath.Lerp(_stateStartVisualRect.Top, _stateTargetVisualRect.Top, easedProgress),
            IslandPositionMath.Lerp(_stateStartVisualRect.Width, _stateTargetVisualRect.Width, easedProgress),
            IslandPositionMath.Lerp(_stateStartVisualRect.Height, _stateTargetVisualRect.Height, easedProgress));

        CommitWindowLayoutAndPixelRect(spec, padding, frameWindowRect, precomputedPixelRect: null);
    }

    private void ApplyResolvedPlacementFrame(bool allowOverscrollDuringDrag = false)
    {
        var spec = _currentVisualSpec;
        UpdateSurfaceGeometry(spec);

        var padding = ResolveCurrentPadding(spec);
        var workArea = IslandPositionMath.GetEffectiveWorkArea(_currentMonitor);
        var scale = IslandPositionMath.GetEffectiveDpiScale(_currentMonitor.DpiScale);

        IslandWorkAreaPlacement placement;
        if (_isSwallowed)
        {
            var swallowedEdge = ResolveSwallowedEdge();
            var offsetAlongEdge = _islandStyle == IslandStyle.EdgeDock
                || swallowedEdge is ScreenEdge.Top or ScreenEdge.Bottom
                ? _liveOffsetXDip
                : 0.0;
            var visualRect = IslandPositionMath.CalculateEdgeDockedVisualRect(
                workArea,
                scale,
                spec.WidthDip,
                spec.HeightDip,
                swallowedEdge,
                offsetAlongEdge);
            var windowRect = new DipRect(
                visualRect.Left,
                visualRect.Top,
                spec.WidthDip,
                spec.HeightDip);
            placement = new IslandWorkAreaPlacement(
                visualRect,
                windowRect,
                IslandPositionMath.DipRectToPixelRect(windowRect, scale),
                _liveOffsetXDip,
                0.0);
        }
        else if (allowOverscrollDuringDrag || (_isDragging && IsEffectiveEdgeDock))
        {
            var (insetLeft, visualW, visualH) = GetCurrentVisualDimensions(spec, _floatingProgress);

            var workLeftDip = workArea.Left / scale;
            var workTopDip = workArea.Top / scale;
            var workWidthDip = workArea.Width / scale;
            var workHeightDip = workArea.Height / scale;
            var workCenterX = workLeftDip + workWidthDip / 2.0;
            var workCenterY = workTopDip + workHeightDip / 2.0;

            double visualLeft;
            double visualTop;
            if (IsSideEdgeDock)
            {
                visualLeft = _dockEdge == ScreenEdge.Left
                    ? workLeftDip + _liveDragEdgePullDip
                    : workLeftDip + workWidthDip - visualW - _liveDragEdgePullDip;
                visualTop = workCenterY + _liveOffsetXDip - visualH / 2.0;
            }
            else if (IsEffectiveEdgeDock && _dockEdge == ScreenEdge.Bottom)
            {
                visualLeft = workCenterX + _liveOffsetXDip - visualW / 2.0;
                visualTop = workTopDip + workHeightDip - visualH - _liveDragEdgePullDip;
            }
            else
            {
                visualLeft = workCenterX + _liveOffsetXDip - visualW / 2.0;
                visualTop = workTopDip + (_islandStyle == IslandStyle.DockedNotch ? 0.0 : _liveTopOffsetDip);
            }

            var windowRect = new DipRect(
                visualLeft - insetLeft - padding.Left,
                visualTop - padding.Top,
                spec.WidthDip + padding.Left + padding.Right,
                spec.HeightDip + padding.Top + padding.Bottom);
            placement = new IslandWorkAreaPlacement(
                new DipRect(visualLeft, visualTop, visualW, visualH),
                windowRect,
                IslandPositionMath.DipRectToPixelRect(windowRect, scale),
                _liveOffsetXDip,
                _liveTopOffsetDip);
        }
        else if (_islandStyle == IslandStyle.EdgeDock
                 || (_islandStyle == IslandStyle.DockedNotch && _dockEdge != ScreenEdge.Top))
        {
            placement = BuildEdgeDockedPlacement(workArea, scale, spec, _floatingProgress, padding);
        }
        else
        {
            var extraBottom = GetExtraCompanionWorkAreaClearanceDip(spec);
            placement = IslandPositionMath.CalculatePlacement(
                workArea,
                scale,
                spec.WidthDip,
                spec.HeightDip,
                spec.EarRadiusDip,
                _floatingProgress,
                _liveOffsetXDip,
                _islandStyle == IslandStyle.DockedNotch ? 0.0 : _liveTopOffsetDip,
                padding.Left,
                padding.Top,
                padding.Right,
                padding.Bottom,
                extraBottom);
        }

        _currentVisualBoundsDip = placement.VisualRectDip;
        CommitWindowLayoutAndPixelRect(
            spec,
            padding,
            placement.WindowRectDip,
            allowOverscrollDuringDrag ? null : placement.PixelRect);
    }

    private IslandWorkAreaPlacement ResolveTargetPlacementForSpec(IslandVisualSpec spec, double floatingProgress)
    {
        var workArea = IslandPositionMath.GetEffectiveWorkArea(_currentMonitor);
        var padding = ResolveCurrentPadding(spec);

        if (_islandStyle == IslandStyle.EdgeDock
            || (_islandStyle == IslandStyle.DockedNotch && _dockEdge != ScreenEdge.Top))
        {
            return BuildEdgeDockedPlacement(workArea, _currentMonitor.DpiScale, spec, floatingProgress, padding);
        }

        var extraBottom = GetExtraCompanionWorkAreaClearanceDip(spec);

        return IslandPositionMath.CalculatePlacement(
            workArea,
            _currentMonitor.DpiScale,
            spec.WidthDip,
            spec.HeightDip,
            spec.EarRadiusDip,
            floatingProgress,
            _liveOffsetXDip,
            _islandStyle == IslandStyle.DockedNotch ? 0.0 : _liveTopOffsetDip,
            padding.Left,
            padding.Top,
            padding.Right,
            padding.Bottom,
            extraBottom);
    }

    private IslandWorkAreaPlacement BuildEdgeDockedPlacement(
        MonitorBounds workAreaPx,
        double dpiScale,
        IslandVisualSpec spec,
        double floatingProgress,
        Thickness padding)
    {
        var scale = IslandPositionMath.GetEffectiveDpiScale(dpiScale);
        var (insetLeft, visualW, visualH) = GetCurrentVisualDimensions(spec, floatingProgress);
        var visualRect = IslandPositionMath.CalculateEdgeDockedVisualRect(
            workAreaPx,
            scale,
            visualW,
            visualH,
            _dockEdge,
            _liveOffsetXDip);

        var windowRect = new DipRect(
            visualRect.Left - insetLeft - padding.Left,
            visualRect.Top - padding.Top,
            spec.WidthDip + padding.Left + padding.Right,
            spec.HeightDip + padding.Top + padding.Bottom);
        var workLeftDip = workAreaPx.Left / scale;
        var workTopDip = workAreaPx.Top / scale;
        var workCenterX = workLeftDip + (workAreaPx.Width / scale) / 2.0;

        return new IslandWorkAreaPlacement(
            visualRect,
            windowRect,
            IslandPositionMath.DipRectToPixelRect(windowRect, scale),
            (visualRect.Left + visualW / 2.0) - workCenterX,
            visualRect.Top - workTopDip);
    }

    private double GetExtraCompanionWorkAreaClearanceDip(IslandVisualSpec spec) => 0.0;

    private Thickness ResolveCurrentPadding(IslandVisualSpec spec)
    {
        if (_isSwallowed)
        {
            return new Thickness(0);
        }

        var needsShadowPad = _islandStyle == IslandStyle.FloatingPill
            || _floatingProgress > 0.001
            || _styleMorphActive
            || _isDragging
            || _currentShadowOpacity > 0.002
            || _liftAnimActive;
        var needsGlowPad = _borderStyle == IslandBorderStyle.AuroraGlow;

        if (!needsShadowPad && !needsGlowPad)
        {
            return new Thickness(0);
        }

        var padLeft = needsGlowPad ? Math.Max(FloatingPadSideDip, GlowPadSideDip) : FloatingPadSideDip;
        var padRight = needsGlowPad ? Math.Max(FloatingPadSideDip, GlowPadSideDip) : FloatingPadSideDip;
        var padBottom = needsGlowPad
            ? Math.Max(FloatingPadBottomDip, IsSideEdgeDock ? Math.Max(GlowPadBottomDip, SideEdgeGlowPadVerticalDip) : GlowPadBottomDip)
            : FloatingPadBottomDip;
        var padTop = (needsShadowPad || _dockEdge != ScreenEdge.Top)
            ? (needsGlowPad
                ? Math.Max(FloatingPadTopDip, IsSideEdgeDock ? Math.Max(GlowPadTopDip, SideEdgeGlowPadVerticalDip) : GlowPadTopDip)
                : FloatingPadTopDip)
            : 0.0;

        return new Thickness(padLeft, padTop, padRight, padBottom);
    }

    private void UpdateSurfaceGeometry(IslandVisualSpec spec)
    {
        var geometry = IsSideEdgeDock
            ? ConcaveNotchGeometryBuilder.BuildSideEdge(spec, _dockEdge)
            : ConcaveNotchGeometryBuilder.Build(spec, _floatingProgress);
        NotchSurfacePath.Data = geometry;
        IslandShadowPath.Data = geometry;
        AuroraGlowPath.Data = geometry;
        UpdateShadowAndGlowInteriorClip(spec, geometry);
    }

    private void UpdateShadowAndGlowInteriorClip(IslandVisualSpec spec, Geometry? capsuleGeometry)
    {
        if (capsuleGeometry is null)
        {
            IslandShadowHost.Clip = null;
            AuroraGlowHost.Clip = null;
            return;
        }

        var needsGlassClip = _surfaceStyle == SurfaceStyle.Glassmorphism;
        var needsGlowClip = _borderStyle == IslandBorderStyle.AuroraGlow;
        if (!needsGlassClip && !needsGlowClip)
        {
            IslandShadowHost.Clip = null;
            AuroraGlowHost.Clip = null;
            return;
        }

        var padLeft = Math.Max(FloatingPadSideDip, GlowPadSideDip) + 16.0;
        var baseGlowTop = IsSideEdgeDock ? Math.Max(GlowPadTopDip, SideEdgeGlowPadVerticalDip) : GlowPadTopDip;
        var baseGlowBottom = IsSideEdgeDock ? Math.Max(GlowPadBottomDip, SideEdgeGlowPadVerticalDip) : GlowPadBottomDip;
        var padTop = Math.Max(FloatingPadTopDip, baseGlowTop) + 16.0;
        var padBottom = Math.Max(FloatingPadBottomDip, baseGlowBottom) + 16.0;
        var outerBounds = new RectangleGeometry(new Rect(
            -padLeft,
            -padTop,
            spec.WidthDip + padLeft * 2.0,
            spec.HeightDip + padTop + padBottom));
        var outerHaloClip = new CombinedGeometry(GeometryCombineMode.Exclude, outerBounds, capsuleGeometry);
        outerHaloClip.Freeze();

        IslandShadowHost.Clip = needsGlassClip ? outerHaloClip : null;
        AuroraGlowHost.Clip = needsGlowClip ? outerHaloClip : null;
    }

    private void UpdateShadowAndScaleVisuals()
    {
        var (originX, originY) = GetMorphTransformOrigin();
        MorphScaleTransform.CenterX = _currentVisualSpec.WidthDip * originX;
        MorphScaleTransform.CenterY = _currentVisualSpec.HeightDip * originY;

        LiftScaleTransform.CenterX = _currentVisualSpec.WidthDip * 0.5;
        LiftScaleTransform.CenterY = _currentVisualSpec.HeightDip * 0.5;
        LiftScaleTransform.ScaleX = _currentLiftScale;
        LiftScaleTransform.ScaleY = _currentLiftScale;

        if (_currentShadowOpacity <= 0.002 && !_liftAnimActive && !_styleMorphActive && !_isDragging && (_islandStyle == IslandStyle.DockedNotch || IsSideEdgeDock))
        {
            IslandShadowPath.Effect = null;
            IslandShadowPath.Visibility = Visibility.Collapsed;
            IslandShadowPath.Opacity = 0.0;
        }
        else
        {
            _surfaceDropShadow ??= CreateThemeDropShadow(_currentShadowOpacity, _currentShadowBlur, _currentShadowDepth);
            _surfaceDropShadow.Opacity = Math.Clamp(_currentShadowOpacity, 0.0, 1.0);
            _surfaceDropShadow.BlurRadius = _currentShadowBlur;
            _surfaceDropShadow.ShadowDepth = _currentShadowDepth;
            if (!ReferenceEquals(IslandShadowPath.Effect, _surfaceDropShadow))
            {
                IslandShadowPath.Effect = _surfaceDropShadow;
            }

            IslandShadowPath.Opacity = 1.0;
            IslandShadowPath.Visibility = Visibility.Visible;
        }
    }

    private DropShadowEffect CreateThemeDropShadow(double opacity, double blur, double depth)
    {
        var shadowColor = TryFindResource("DropShadowColor") is Color tokenColor
            ? tokenColor
            : Colors.Black;

        return new DropShadowEffect
        {
            Color = shadowColor,
            Direction = 270,
            ShadowDepth = depth,
            BlurRadius = blur,
            Opacity = Math.Clamp(opacity, 0.0, 1.0)
        };
    }

    private void CommitWindowLayoutAndPixelRect(
        IslandVisualSpec spec,
        Thickness padding,
        DipRect windowRectDip,
        MonitorBounds? precomputedPixelRect)
    {
        _currentPadLeftDip = padding.Left;
        _currentPadTopDip = padding.Top;
        _currentPadRightDip = padding.Right;
        _currentPadBottomDip = padding.Bottom;
        _currentWindowBoundsDip = windowRectDip;

        if (Math.Abs(RootContainer.Margin.Left - padding.Left) > 0.01
            || Math.Abs(RootContainer.Margin.Top - padding.Top) > 0.01
            || Math.Abs(RootContainer.Margin.Right - padding.Right) > 0.01)
        {
            RootContainer.Margin = new Thickness(padding.Left, padding.Top, padding.Right, 0);
        }

        if (Math.Abs(RootContainer.Width - spec.WidthDip) > 0.01)
        {
            RootContainer.Width = spec.WidthDip;
        }

        if (Math.Abs(RootContainer.Height - spec.HeightDip) > 0.01)
        {
            RootContainer.Height = spec.HeightDip;
        }

        if (Math.Abs(MainIslandSurfaceHost.Width - spec.WidthDip) > 0.01)
        {
            MainIslandSurfaceHost.Width = spec.WidthDip;
        }

        if (Math.Abs(MainIslandSurfaceHost.Height - spec.HeightDip) > 0.01)
        {
            MainIslandSurfaceHost.Height = spec.HeightDip;
        }

        if (Math.Abs(Width - windowRectDip.Width) > 0.01)
        {
            Width = windowRectDip.Width;
        }

        if (Math.Abs(Height - windowRectDip.Height) > 0.01)
        {
            Height = windowRectDip.Height;
        }

        var pixelRect = precomputedPixelRect ?? IslandPositionMath.DipRectToPixelRect(
            windowRectDip,
            _currentMonitor.DpiScale);
        _currentWindowPixelRect = pixelRect;

        if (_hwnd != 0)
        {
            _overlayWindowAdapter.SetPixelRect(_hwnd, pixelRect);
        }
    }

    private void UpdateLayerVisibility(IslandShellState state)
    {
        ActiveBadgeText.Text = _stateManager.CompactPillBadgeText ?? "Active";

        ActiveLayer.Visibility = state == IslandShellState.Active ? Visibility.Visible : Visibility.Collapsed;
        NotificationLayer.Visibility = state == IslandShellState.Notification ? Visibility.Visible : Visibility.Collapsed;
        ExpandedLayer.Visibility = state == IslandShellState.Expanded ? Visibility.Visible : Visibility.Collapsed;
        UpdateCollapsedOverlayVisibility(state);

        var surfaceBrushKey = state is IslandShellState.Expanded or IslandShellState.Notification
            ? "SurfaceExpanded"
            : "SurfaceCollapsed";
        IslandShadowPath.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, surfaceBrushKey);
        ApplySurfaceStyleTheme(state);
    }

    private void ApplySurfaceStyleTheme(IslandShellState? explicitState = null)
    {
        var state = explicitState ?? _renderedState;
        if (_surfaceStyle == SurfaceStyle.Glassmorphism)
        {
            NotchSurfacePath.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, "SurfaceGlassmorphism");
        }
        else
        {
            var surfaceBrushKey = state is IslandShellState.Expanded or IslandShellState.Notification
                ? "SurfaceExpanded"
                : "SurfaceCollapsed";
            NotchSurfacePath.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, surfaceBrushKey);
        }

        switch (_borderStyle)
        {
            case IslandBorderStyle.ThinMono:
                AuroraGlowHost.Visibility = Visibility.Collapsed;
                StopAuroraShimmer();
                NotchSurfacePath.SetResourceReference(System.Windows.Shapes.Shape.StrokeProperty, "BorderThinMono");
                NotchSurfacePath.SetResourceReference(System.Windows.Shapes.Shape.StrokeThicknessProperty, "BorderThinMonoStrokeThickness");
                break;

            case IslandBorderStyle.AuroraGlow:
                EnsureAuroraVisualResources();
                NotchSurfacePath.Stroke = _auroraBorderBrush;
                AuroraGlowPath.Stroke = _auroraBorderBrush;
                NotchSurfacePath.SetResourceReference(System.Windows.Shapes.Shape.StrokeThicknessProperty, "BorderAuroraGlowStrokeThickness");
                AuroraGlowHost.Visibility = Visibility.Visible;
                SyncAuroraShimmerState();
                break;

            case IslandBorderStyle.Classic:
            default:
                AuroraGlowHost.Visibility = Visibility.Collapsed;
                StopAuroraShimmer();
                NotchSurfacePath.SetResourceReference(
                    System.Windows.Shapes.Shape.StrokeProperty,
                    _surfaceStyle == SurfaceStyle.Glassmorphism ? "BorderGlassmorphism" : "BorderHairline");
                NotchSurfacePath.SetResourceReference(System.Windows.Shapes.Shape.StrokeThicknessProperty, "BorderClassicStrokeThickness");
                break;
        }

        UpdateShadowAndGlowInteriorClip(_currentVisualSpec, NotchSurfacePath.Data);

        if (ActiveCustomContentPresenter.Content is IIslandBorderStyleAware compactBorderAware)
        {
            compactBorderAware.SetIslandBorderStyle(_borderStyle);
        }

        WidgetHostControl.SetIslandBorderStyle(_borderStyle);
    }

    private void EnsureAuroraVisualResources()
    {
        if (_auroraBorderBrush is null)
        {
            _auroraGradientRotateTransform = new RotateTransform(0.0, 0.5, 0.5);
            _auroraBorderBrush = new LinearGradientBrush
            {
                StartPoint = new Point(0, 0),
                EndPoint = new Point(1, 1),
                RelativeTransform = _auroraGradientRotateTransform
            };
            _auroraBorderBrush.GradientStops.Add(new GradientStop(ResolveTokenColor("AuroraGlowTealColor", Colors.MediumTurquoise), 0.0));
            _auroraBorderBrush.GradientStops.Add(new GradientStop(ResolveTokenColor("AuroraGlowCyanColor", Colors.Cyan), 0.25));
            _auroraBorderBrush.GradientStops.Add(new GradientStop(ResolveTokenColor("AuroraGlowBlueColor", Colors.DodgerBlue), 0.50));
            _auroraBorderBrush.GradientStops.Add(new GradientStop(ResolveTokenColor("AuroraGlowMagentaColor", Colors.Magenta), 0.75));
            _auroraBorderBrush.GradientStops.Add(new GradientStop(ResolveTokenColor("AuroraGlowAmberColor", Colors.Orange), 1.0));
        }

        if (_auroraBlurEffect is null)
        {
            var blurRadius = TryFindResource("AuroraAmbientGlowBlurRadius") is double r && double.IsFinite(r)
                ? r
                : 10.0;
            _auroraBlurEffect = new BlurEffect
            {
                Radius = blurRadius,
                KernelType = KernelType.Gaussian
            };
        }

        if (!ReferenceEquals(AuroraGlowPath.Effect, _auroraBlurEffect))
        {
            AuroraGlowPath.Effect = _auroraBlurEffect;
        }
    }

    private Color ResolveTokenColor(string resourceKey, Color fallback) =>
        TryFindResource(resourceKey) is Color tokenColor ? tokenColor : fallback;

    private void SyncAuroraShimmerState()
    {
        var shouldRun = _borderStyle == IslandBorderStyle.AuroraGlow
            && !_powerAndMotionMonitor.IsReducedMotionEnabled
            && !_isSwallowed
            && _renderedState is not (IslandShellState.Fullscreen or IslandShellState.Suspended);

        if (!shouldRun)
        {
            StopAuroraShimmer();
            return;
        }

        EnsureAuroraVisualResources();
        if (_auroraGradientRotateTransform is null || _isAuroraShimmerActive)
        {
            return;
        }

        var anim = new DoubleAnimation(0.0, 360.0, TimeSpan.FromSeconds(AuroraShimmerDurationSeconds))
        {
            RepeatBehavior = RepeatBehavior.Forever
        };
        _auroraGradientRotateTransform.BeginAnimation(RotateTransform.AngleProperty, anim);
        _isAuroraShimmerActive = true;
    }

    private void StopAuroraShimmer()
    {
        if (_auroraGradientRotateTransform is not null)
        {
            _auroraGradientRotateTransform.BeginAnimation(RotateTransform.AngleProperty, null);
            _auroraGradientRotateTransform.Angle = 0.0;
        }

        _isAuroraShimmerActive = false;
    }
    private void UpdateCollapsedOverlayVisibility(IslandShellState state)
    {
        CollapsedOverlayContentPresenter.Visibility = state == IslandShellState.Collapsed
            && CollapsedOverlayContentPresenter.Content is not null
            ? Visibility.Visible
            : Visibility.Collapsed;
    }

    private static void ConfigurePeekActionButton(System.Windows.Controls.Button button, NotificationPeekAction? action)
    {
        if (action is null)
        {
            button.Visibility = Visibility.Collapsed;
            button.Content = null;
            button.IsEnabled = true;
            return;
        }

        button.Content = action.Label;
        AutomationProperties.SetName(button, action.AutomationName);
        button.IsEnabled = true;
        button.Visibility = Visibility.Visible;
    }

    private void ReanchorCurrentSpec()
    {
        if (_renderedState is IslandShellState.Fullscreen or IslandShellState.Suspended)
        {
            return;
        }

        ApplyResolvedPlacementFrame();
    }

    private void SyncFullscreenForCurrentMonitor() =>
        _stateManager.SetFullscreenOnHostMonitor(_fullscreenDetector.IsMonitorFullscreen(_currentMonitor.Handle));

    private void OnWindowMouseEnter(object sender, MouseEventArgs e)
    {
        if (_isDragging)
        {
            return;
        }

        UpdatePointerSurfaceHoverState(IsPointOverVisibleSurface(e.GetPosition(this)));
    }

    private void OnWindowMouseMove(object sender, MouseEventArgs e)
    {
        if (_isDragging)
        {
            return;
        }

        var overSurface = IsPointOverVisibleSurface(e.GetPosition(this));
        UpdatePointerSurfaceHoverState(overSurface);

        if (overSurface && TryActivateAltClickThrough())
        {
            _hoverExpandTimer.Stop();
        }
    }

    private void OnWindowMouseLeave(object sender, MouseEventArgs e)
    {
        _hoverExpandTimer.Stop();
        _suppressHoverExpandUntilTickMs = 0;
        UpdatePointerSurfaceHoverState(overSurface: false);

        if (_isDragging)
        {
            return;
        }

        if (_stateManager.CurrentState is IslandShellState.Expanded or IslandShellState.Notification
            && !_pinController.IsPinned)
        {
            _autoCollapseTimer.Stop();
            _autoCollapseTimer.Interval = TimeSpan.FromMilliseconds(_autoCollapseDelayMs);
            _autoCollapseTimer.Start();
        }
    }

    private void UpdatePointerSurfaceHoverState(bool overSurface)
    {
        if (!overSurface || _isSwallowed)
        {
            _hoverExpandTimer.Stop();
            SetPointerHoveringSurface(false);
            return;
        }

        _autoCollapseTimer.Stop();

        if (TryActivateAltClickThrough())
        {
            SetPointerHoveringSurface(false);
            return;
        }

        var newlyEntered = !_isPointerHoveringSurface;
        SetPointerHoveringSurface(true);

        if (newlyEntered && _stateManager.CurrentState is IslandShellState.Collapsed or IslandShellState.Active)
        {
            _eventDispatcher?.Publish(new IslandCollapsedHoveredEvent(DateTimeOffset.UtcNow));
        }

        if (newlyEntered
            && _expandOnHover
            && Environment.TickCount64 >= _suppressHoverExpandUntilTickMs
            && _stateManager.CurrentState is IslandShellState.Collapsed or IslandShellState.Active)
        {
            _hoverExpandTimer.Stop();
            _hoverExpandTimer.Interval = TimeSpan.FromMilliseconds(_hoverExpandDelayMs);
            _hoverExpandTimer.Start();
        }
    }

    private void SetPointerHoveringSurface(bool hovering)
    {
        if (_isPointerHoveringSurface == hovering)
        {
            return;
        }

        _isPointerHoveringSurface = hovering;
        UpdateLiftTarget(immediate: _powerAndMotionMonitor.IsReducedMotionEnabled);
    }

    private void OnWindowPreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        _dragHandledClickSuppression = false;
        if (_isSwallowed)
        {
            return;
        }

        _suppressNextWindowMouseLeftButtonUp = false;
        if (e.ChangedButton != MouseButton.Left
            || _lockIslandPosition
            || _isClickThroughActive
            || (Keyboard.Modifiers & ModifierKeys.Alt) != 0)
        {
            return;
        }

        if (!IsPointOverVisibleSurface(e.GetPosition(this)) || !CanInitiateDragFromSource(e.OriginalSource))
        {
            return;
        }

        if (_positionGlideActive)
        {
            _positionGlideActive = false;
            _persistedOffsetXDip = _liveOffsetXDip;
            _persistedFloatingTopOffsetDip = _islandStyle == IslandStyle.FloatingPill ? _liveTopOffsetDip : _persistedFloatingTopOffsetDip;
        }

        _dragArmed = true;
        _isDragging = false;
        _dragStartCursorScreenPx = SampleCursorScreenPosition(e.GetPosition(this));
        _dragStartOffsetXDip = _liveOffsetXDip;
        _dragStartTopOffsetDip = _islandStyle == IslandStyle.FloatingPill
            ? _liveTopOffsetDip
            : 0.0;
        _liveDragEdgePullDip = 0.0;

        if (_renderedState is IslandShellState.Collapsed or IslandShellState.Active)
        {
            CaptureMouse();
        }
    }

    private void OnWindowPreviewMouseMove(object sender, MouseEventArgs e)
    {
        if (_isSwallowed || !_dragArmed)
        {
            return;
        }

        if (e.LeftButton != MouseButtonState.Pressed)
        {
            FinishArmedOrActiveDrag(commit: _isDragging);
            return;
        }

        var currentScreenPx = SampleCursorScreenPosition(e.GetPosition(this));
        var scale = IslandPositionMath.GetEffectiveDpiScale(_currentMonitor.DpiScale);
        var dxDip = (currentScreenPx.X - _dragStartCursorScreenPx.X) / scale;
        var dyDip = (currentScreenPx.Y - _dragStartCursorScreenPx.Y) / scale;

        ApplyDragDeltaDip(dxDip, dyDip);
        if (_isDragging)
        {
            e.Handled = true;
        }
    }

    private void OnWindowPreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (!_dragArmed && !_isDragging)
        {
            return;
        }

        var wasDragging = _isDragging;
        FinishArmedOrActiveDrag(commit: wasDragging);
        if (wasDragging)
        {
            _dragHandledClickSuppression = true;
            e.Handled = true;
        }
    }

    private void OnWindowLostMouseCapture(object sender, MouseEventArgs e)
    {
        if (_dragArmed || _isDragging)
        {
            FinishArmedOrActiveDrag(commit: _isDragging);
        }
    }

    private void ApplyDragDeltaDip(double dxDip, double dyDip, bool capturePointer = true)
    {
        var newlyStartedDragging = false;
        if (!_isDragging)
        {
            var distance = Math.Sqrt(dxDip * dxDip + dyDip * dyDip);
            if (distance < IslandPositionMath.DragThresholdDip)
            {
                return;
            }

            _isDragging = true;
            newlyStartedDragging = true;
            _hoverExpandTimer.Stop();
            _autoCollapseTimer.Stop();
            UpdateLiftTarget(immediate: _powerAndMotionMonitor.IsReducedMotionEnabled);
        }

        var workArea = IslandPositionMath.GetEffectiveWorkArea(_currentMonitor);
        var scale = IslandPositionMath.GetEffectiveDpiScale(_currentMonitor.DpiScale);
        var (_, visualW, visualH) = GetCurrentVisualDimensions(_currentVisualSpec, _floatingProgress);

        var workWidthDip = Math.Max(visualW, workArea.Width / scale);
        var workHeightDip = Math.Max(visualH, workArea.Height / scale);
        var extraBottom = GetExtraCompanionWorkAreaClearanceDip(_currentVisualSpec);

        var maxOffsetX = Math.Max(0.0, (workWidthDip - visualW) * 0.5);
        var minOffsetX = -maxOffsetX;

        if (IsSideEdgeDock)
        {
            var maxOffsetY = Math.Max(0.0, (workHeightDip - visualH) * 0.5);
            _liveOffsetXDip = ApplySoftEdgeClamp(_dragStartOffsetXDip + dyDip, -maxOffsetY, maxOffsetY);

            var rawPull = _dockEdge == ScreenEdge.Left ? dxDip : -dxDip;
            var maxPull = Math.Max(0.0, workWidthDip - visualW);
            _liveDragEdgePullDip = rawPull > 0.0
                ? ApplySoftEdgeClamp(rawPull, 0.0, maxPull)
                : 0.0;
            _liveTopOffsetDip = 0.0;
        }
        else if (IsEffectiveEdgeDock && _dockEdge == ScreenEdge.Bottom)
        {
            _liveOffsetXDip = ApplySoftEdgeClamp(_dragStartOffsetXDip + dxDip, minOffsetX, maxOffsetX);
            var rawPull = -dyDip;
            var maxPull = Math.Max(0.0, workHeightDip - visualH);
            _liveDragEdgePullDip = rawPull > 0.0
                ? ApplySoftEdgeClamp(rawPull, 0.0, maxPull)
                : 0.0;
            _liveTopOffsetDip = 0.0;
        }
        else
        {
            var rawOffsetX = _dragStartOffsetXDip + dxDip;
            _liveOffsetXDip = ApplySoftEdgeClamp(rawOffsetX, minOffsetX, maxOffsetX);
            _liveDragEdgePullDip = 0.0;

            if (_islandStyle == IslandStyle.FloatingPill)
            {
                var maxTop = Math.Max(0.0, workHeightDip - visualH - extraBottom);
                var rawTop = _dragStartTopOffsetDip + dyDip;
                _liveTopOffsetDip = ApplySoftEdgeClamp(rawTop, 0.0, maxTop);
            }
            else
            {
                // In DockedNotch / Top EdgeDock, allow pulling down past threshold to trigger detachment
                if (dyDip > 0.0)
                {
                    _liveTopOffsetDip = ApplySoftEdgeClamp(dyDip, 0.0, workHeightDip - visualH);
                    _liveDragEdgePullDip = _liveTopOffsetDip;
                }
                else
                {
                    _liveTopOffsetDip = 0.0;
                }
            }
        }

        ApplyResolvedPlacementFrame(allowOverscrollDuringDrag: !_powerAndMotionMonitor.IsReducedMotionEnabled);

        if (newlyStartedDragging && capturePointer && !IsMouseCaptured)
        {
            CaptureMouse();
        }
    }

    private double ApplySoftEdgeClamp(double rawValue, double minValue, double maxValue)
    {
        if (_powerAndMotionMonitor.IsReducedMotionEnabled)
        {
            return Math.Clamp(rawValue, minValue, maxValue);
        }

        if (rawValue < minValue)
        {
            var overscroll = Math.Min(DragOverscrollCapDip, (minValue - rawValue) * DragOverscrollDamping);
            return minValue - overscroll;
        }

        if (rawValue > maxValue)
        {
            var overscroll = Math.Min(DragOverscrollCapDip, (rawValue - maxValue) * DragOverscrollDamping);
            return maxValue + overscroll;
        }

        return rawValue;
    }

    private void FinishArmedOrActiveDrag(bool commit)
    {
        var shouldCommit = commit && _isDragging;

        // Clear drag flags before releasing capture so synchronous LostMouseCapture
        // never re-enters FinishArmedOrActiveDrag or emits a duplicate PositionCommitted.
        _dragArmed = false;
        _isDragging = false;

        if (IsMouseCaptured)
        {
            ReleaseMouseCapture();
        }

        if (shouldCommit)
        {
            CompleteDrag(commitAndGlide: true);
        }
    }

    private void CompleteDrag(bool commitAndGlide)
    {
        _isDragging = false;
        var reducedMotion = _powerAndMotionMonitor.IsReducedMotionEnabled;
        UpdateLiftTarget(immediate: reducedMotion);

        if (!commitAndGlide)
        {
            return;
        }

        var workArea = IslandPositionMath.GetEffectiveWorkArea(_currentMonitor);
        var scale = IslandPositionMath.GetEffectiveDpiScale(_currentMonitor.DpiScale);
        var extraBottom = GetExtraCompanionWorkAreaClearanceDip(_currentVisualSpec);
        var (_, visualW, visualH) = GetCurrentVisualDimensions(_currentVisualSpec, _floatingProgress);
        var workLeftDip = workArea.Left / scale;
        var workTopDip = workArea.Top / scale;
        var workWidthDip = workArea.Width / scale;
        var workCenterX = workLeftDip + workWidthDip * 0.5;
        var liveVisualRect = _currentVisualBoundsDip.Width > 0 && _currentVisualBoundsDip.Height > 0
            ? _currentVisualBoundsDip
            : ResolveTargetPlacementForSpec(_currentVisualSpec, _floatingProgress).VisualRectDip;

        IslandStyle? switchedStyle = null;
        ScreenEdge? switchedDockEdge = null;
        var edgePullDistance = _liveDragEdgePullDip;
        _liveDragEdgePullDip = 0.0;

        // Pull-to-detach check: DockedNotch or EdgeDock pulled past detach threshold -> FloatingPill
        if (_islandStyle is IslandStyle.DockedNotch or IslandStyle.EdgeDock
            && IslandPositionMath.ShouldDetachFromDock(_islandStyle, edgePullDistance))
        {
            var previousEdge = _dockEdge;
            var wasTopDockedNotch = _islandStyle == IslandStyle.DockedNotch && previousEdge == ScreenEdge.Top;
            _islandStyle = IslandStyle.FloatingPill;
            switchedStyle = IslandStyle.FloatingPill;
            _currentVisualSpec = GetSpecForCurrentPlacement(_renderedState);
            (_, visualW, visualH) = IslandPositionMath.GetVisualDimensions(
                _currentVisualSpec.WidthDip,
                _currentVisualSpec.HeightDip,
                _currentVisualSpec.EarRadiusDip,
                1.0);

            if (!wasTopDockedNotch)
            {
                var detachedLeft = previousEdge == ScreenEdge.Right
                    ? liveVisualRect.Right - visualW
                    : liveVisualRect.Left;
                var detachedTop = previousEdge is ScreenEdge.Left or ScreenEdge.Right
                    ? liveVisualRect.Top + (liveVisualRect.Height - visualH) * 0.5
                    : liveVisualRect.Top;
                _liveOffsetXDip = (detachedLeft + visualW * 0.5) - workCenterX;
                _liveTopOffsetDip = Math.Max(0.0, detachedTop - workTopDip);
            }

            _persistedFloatingTopOffsetDip = _liveTopOffsetDip;
            UpdateSwallowedBumpPlacement();
            ApplyOrientationAwareShellChrome(_renderedState);
            NotifyOrientationAwareContent();
        }
        // Push-to-dock check: FloatingPill pushed near Top, Left, or Right monitor edge -> snap cleanly
        else if (_islandStyle == IslandStyle.FloatingPill
            && IslandPositionMath.ResolveFloatingSnapEdge(workArea, _currentMonitor.DpiScale, liveVisualRect) is { } snapEdge)
        {
            if (snapEdge == ScreenEdge.Top)
            {
                _islandStyle = IslandStyle.DockedNotch;
                switchedStyle = IslandStyle.DockedNotch;
                if (_dockEdge != ScreenEdge.Top)
                {
                    _dockEdge = ScreenEdge.Top;
                    switchedDockEdge = ScreenEdge.Top;
                }

                _currentVisualSpec = GetSpecForCurrentPlacement(_renderedState);
                (_, visualW, visualH) = IslandPositionMath.GetVisualDimensions(
                    _currentVisualSpec.WidthDip,
                    _currentVisualSpec.HeightDip,
                    _currentVisualSpec.EarRadiusDip,
                    0.0);

                _persistedFloatingTopOffsetDip = null;
                _liveTopOffsetDip = 0.0;
            }
            else
            {
                _islandStyle = IslandStyle.EdgeDock;
                switchedStyle = IslandStyle.EdgeDock;
                if (_dockEdge != snapEdge)
                {
                    _dockEdge = snapEdge;
                    switchedDockEdge = snapEdge;
                }

                _currentVisualSpec = GetSpecForCurrentPlacement(_renderedState);
                (_, visualW, visualH) = GetCurrentVisualDimensions(_currentVisualSpec, 0.0);

                _persistedFloatingTopOffsetDip = null;
                _liveTopOffsetDip = 0.0;
                _liveOffsetXDip = IslandPositionMath.CalculateEdgeDockOffsetForVisualRect(
                    workArea,
                    _currentMonitor.DpiScale,
                    liveVisualRect,
                    snapEdge);
            }

            UpdateSwallowedBumpPlacement();
            ApplyOrientationAwareShellChrome(_renderedState);
            NotifyOrientationAwareContent();
        }

        double resolvedOffsetX;
        double? resolvedFloatingTop;
        if (IsEffectiveEdgeDock)
        {
            resolvedOffsetX = IslandPositionMath.ResolveEdgeDockDropOffset(
                workArea,
                _currentMonitor.DpiScale,
                visualW,
                visualH,
                _dockEdge,
                _liveOffsetXDip);
            resolvedFloatingTop = null;
        }
        else
        {
            (resolvedOffsetX, resolvedFloatingTop, _) = IslandPositionMath.ResolveDropTarget(
                workArea,
                _currentMonitor.DpiScale,
                _currentVisualSpec.WidthDip,
                _currentVisualSpec.HeightDip,
                _currentVisualSpec.EarRadiusDip,
                _islandStyle,
                _liveOffsetXDip,
                _liveTopOffsetDip,
                extraBottom);
        }

        _persistedOffsetXDip = resolvedOffsetX;
        _persistedFloatingTopOffsetDip = _islandStyle == IslandStyle.FloatingPill ? resolvedFloatingTop : null;

        if (switchedStyle is not null || switchedDockEdge is not null)
        {
            TransitionStyleAndPosition(immediate: reducedMotion);
        }
        else
        {
            var targetTop = IslandPositionMath.ResolveEffectiveTopOffsetDip(_islandStyle, _persistedFloatingTopOffsetDip);
            StartPositionGlide(resolvedOffsetX, targetTop, PositionGlideDurationMs, immediate: reducedMotion);
        }

        PositionCommitted?.Invoke(
            this,
            new IslandPositionCommittedEventArgs(
                _persistedOffsetXDip,
                _persistedFloatingTopOffsetDip,
                switchedStyle,
                switchedDockEdge));
    }

    private Point SampleCursorScreenPosition(Point windowDipPoint)
    {
        if (_overlayWindowAdapter.TryGetCursorScreenPosition(out var px, out var py))
        {
            return new Point(px, py);
        }

        var scale = IslandPositionMath.GetEffectiveDpiScale(_currentMonitor.DpiScale);
        return new Point(
            _currentWindowPixelRect.Left + windowDipPoint.X * scale,
            _currentWindowPixelRect.Top + windowDipPoint.Y * scale);
    }

    private bool IsPointOverVisibleSurface(Point windowDipPoint)
    {
        if (_currentVisualSpec.WidthDip <= 0 || _currentVisualSpec.HeightDip <= 0)
        {
            return false;
        }

        if (_isSwallowed)
        {
            return HitTestInteractiveSurfaceDip(windowDipPoint);
        }

        if (HitTestInteractiveSurfaceDip(windowDipPoint))
        {
            return true;
        }

        // Fallback before first Measure/Arrange render completes
        var xInMain = windowDipPoint.X - _currentPadLeftDip;
        var yInMain = windowDipPoint.Y - _currentPadTopDip;
        var (inset, visualW, visualH) = GetCurrentVisualDimensions(_currentVisualSpec, _floatingProgress);
        return xInMain >= inset && xInMain <= inset + visualW && yInMain >= 0 && yInMain <= visualH;
    }

    private static bool CanInitiateDragFromSource(object? originalSource)
    {
        for (var current = originalSource as DependencyObject; current is not null;)
        {
            if (current is ButtonBase
                or TextBoxBase
                or PasswordBox
                or RangeBase
                or Thumb
                or Selector
                or ScrollBar)
            {
                return false;
            }

            current = current is Visual
                ? VisualTreeHelper.GetParent(current)
                : LogicalTreeHelper.GetParent(current);
        }

        return true;
    }

    private void OnWindowMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (_isClickThroughActive || _isSwallowed)
        {
            return;
        }

        if (_suppressNextWindowMouseLeftButtonUp)
        {
            _suppressNextWindowMouseLeftButtonUp = false;
            e.Handled = true;
            return;
        }

        if (_dragHandledClickSuppression)
        {
            _dragHandledClickSuppression = false;
            e.Handled = true;
            return;
        }

        if (!IsPointOverVisibleSurface(e.GetPosition(this)))
        {
            return;
        }

        if (_stateManager.CurrentState == IslandShellState.Notification)
        {
            _notificationPeekTimer.Stop();
            _stateManager.ClearNotificationPeek();
            _stateManager.RequestUserExpand();
            if (!string.IsNullOrWhiteSpace(_activeNotificationWidgetId))
            {
                WidgetHostControl.SelectWidget(_activeNotificationWidgetId);
            }

            return;
        }

        if (_stateManager.CurrentState is IslandShellState.Collapsed or IslandShellState.Active)
        {
            _hoverExpandTimer.Stop();
            _stateManager.RequestUserExpand();
        }
    }

    private void OnExpandedLayerPreviewMouseDown(object sender, MouseButtonEventArgs e)
    {
        var textInput = FindAncestorTextBox(e.OriginalSource);
        if (textInput is not null)
        {
            BeginInteractiveInput();
            if (!textInput.IsKeyboardFocused)
            {
                textInput.Focus();
            }
        }
        else if (_interactiveInputActive)
        {
            EndInteractiveInput();
        }
    }

    private void OnExpandedLayerGotKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        if (FindAncestorTextBox(e.NewFocus) is not null)
        {
            BeginInteractiveInput();
        }
    }

    private void OnExpandedLayerLostKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        if (FindAncestorTextBox(e.NewFocus) is null)
        {
            EndInteractiveInput();
        }
    }

    private static TextBoxBase? FindAncestorTextBox(object? source)
    {
        for (var current = source as DependencyObject; current is not null;)
        {
            if (current is TextBoxBase textBox)
            {
                return textBox;
            }

            current = current is Visual
                ? VisualTreeHelper.GetParent(current)
                : LogicalTreeHelper.GetParent(current);
        }

        return null;
    }

    private void OnWindowPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            EndInteractiveInput();
            _stateManager.RequestUserCollapse(force: true);
            e.Handled = true;
        }
    }

    private void OnDismissNotificationClicked(object sender, RoutedEventArgs e)
    {
        _notificationPeekTimer.Stop();
        _stateManager.ClearNotificationPeek();
        e.Handled = true;
    }

    private async void OnNotificationPrimaryActionClicked(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        await ExecuteNotificationPeekActionAsync(_primaryPeekAction).ConfigureAwait(true);
    }

    private async void OnNotificationSecondaryActionClicked(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        await ExecuteNotificationPeekActionAsync(_secondaryPeekAction).ConfigureAwait(true);
    }

    private async Task ExecuteNotificationPeekActionAsync(NotificationPeekAction? action)
    {
        if (action is null)
        {
            return;
        }

        NotificationPrimaryActionButton.IsEnabled = false;
        NotificationSecondaryActionButton.IsEnabled = false;
        try
        {
            await action.ExecuteAsync().ConfigureAwait(true);
        }
        finally
        {
            NotificationPrimaryActionButton.IsEnabled = true;
            NotificationSecondaryActionButton.IsEnabled = true;
        }
    }

    private bool TryActivateAltClickThrough()
    {
        if (_hwnd == 0
            || _stateManager.CurrentState is not (IslandShellState.Collapsed or IslandShellState.Active)
            || (Keyboard.Modifiers & ModifierKeys.Alt) == 0)
        {
            return false;
        }

        if (!_isClickThroughActive)
        {
            _isClickThroughActive = true;
            RootContainer.Opacity = 0.25;
            _overlayWindowAdapter.SetClickThrough(_hwnd, transparent: true);
        }

        _clickThroughRestoreTimer.Stop();
        _clickThroughRestoreTimer.Start();
        return true;
    }

    private void RestoreClickThroughImmediate()
    {
        _clickThroughRestoreTimer.Stop();
        if (_isClickThroughActive)
        {
            _isClickThroughActive = false;
            RootContainer.Opacity = 1.0;
            if (_hwnd != 0)
            {
                _overlayWindowAdapter.SetClickThrough(_hwnd, transparent: false);
            }
        }
    }

    private void OnHoverExpandTimerTick(object? sender, EventArgs e)
    {
        _hoverExpandTimer.Stop();
        if (_isSwallowed
            || _isClickThroughActive
            || _isDragging
            || Environment.TickCount64 < _suppressHoverExpandUntilTickMs
            || (Keyboard.Modifiers & ModifierKeys.Alt) != 0)
        {
            return;
        }

        _stateManager.RequestUserExpand();
    }

    private void OnAutoCollapseTimerTick(object? sender, EventArgs e)
    {
        _autoCollapseTimer.Stop();
        if (!_isDragging)
        {
            _stateManager.RequestUserCollapse();
        }
    }

    private void OnClickThroughRestoreTimerTick(object? sender, EventArgs e) => RestoreClickThroughImmediate();

    private void OnNotificationPeekTimerTick(object? sender, EventArgs e)
    {
        _notificationPeekTimer.Stop();
        _stateManager.ClearNotificationPeek();
    }

    private void StopAllTransientTimers()
    {
        _hoverExpandTimer.Stop();
        _autoCollapseTimer.Stop();
        _clickThroughRestoreTimer.Stop();
        _notificationPeekTimer.Stop();
    }

    private nint WndProc(nint hwnd, int msg, nint wParam, nint lParam, ref bool handled)
    {
        if (_extraMessageHooks.Count > 0)
        {
            foreach (var hook in _extraMessageHooks.ToArray())
            {
                if (hook(msg, wParam, lParam))
                {
                    handled = true;
                    return 0;
                }
            }
        }

        if (msg == WmNcHitTest)
        {
            var raw = lParam.ToInt64();
            var screenX = unchecked((short)(raw & 0xFFFF));
            var screenY = unchecked((short)((raw >> 16) & 0xFFFF));
            var scale = IslandPositionMath.GetEffectiveDpiScale(_currentMonitor.DpiScale);
            var dipX = (screenX - _currentWindowPixelRect.Left) / scale;
            var dipY = (screenY - _currentWindowPixelRect.Top) / scale;

            if (!HitTestInteractiveSurfaceDip(new Point(dipX, dipY)))
            {
                handled = true;
                return HtTransparent;
            }
        }

        _displayTopologyMonitor.HandleWindowMessage(msg, wParam, lParam, hwnd);
        _powerAndMotionMonitor.HandleWindowMessage(msg, wParam, lParam);

        if (msg == WmTimeChange)
        {
            _eventDispatcher?.Publish(new SystemTimeChangedEvent(DateTimeOffset.UtcNow));
        }

        if (_globalHotkeyService.HandleWindowMessage(msg, wParam))
        {
            handled = true;
        }

        return 0;
    }
}
