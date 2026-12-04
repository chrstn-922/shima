using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using Shima.Core.Appearance;
using Shima.Core.Color;
using Shima.Core.Contracts;
using Shima.Presentation.ColorPicker;
using Shima.Presentation.Shell;
using Shima.Presentation.Theming;
using Shima.Presentation.WhatsNew;

namespace Shima.Presentation.Settings;

/// <summary>
/// 10-section Desktop Settings shell featuring dark Windows 11 DWM chrome, 240px grouped vector-icon navigation,
/// 4-card General settings, live Dynamic Island preview stages (IslandStyle / ScreenEdge / SurfaceStyle),
/// scannable Widgets cards, embedded widget configuration hosts, Appearance token editor, Updates, and License.
/// </summary>
public partial class SettingsWindow : Window
{
    private const int DwmwaUseImmersiveDarkModeLegacy = 19;
    private const int DwmwaUseImmersiveDarkMode = 20;
    private const int DwmwaWindowCornerPreference = 33;
    private const int DwmwaCaptionColor = 35;
    private const int DwmwaTextColor = 36;
    private const int DwmwcpRound = 2;

    private readonly IAppearanceManager _appearanceManager;
    private readonly IPresetManager _presetManager;
    private readonly IColorProcessingService _colorService;
    private readonly IAppPreferencesService _preferencesService;
    private readonly IDiagnosticLogService _diagnosticLogService;
    private readonly IDisplayTopologyMonitor? _displayMonitor;
    private readonly IStartupRegistrationAdapter? _startupAdapter;
    private readonly IWidgetSettingsCoordinator? _widgetCoordinator;
    private readonly IGlobalHotkeyService? _hotkeyService;
    private readonly ThemeRenderer? _themeRenderer;
    private readonly IUpdateService? _updateService;
    private readonly ILicenseService? _licenseService;
    private readonly IPowerAndMotionMonitor? _powerMonitor;
    private Action? _openWhatsNewCallback;
    private WhatsNewWindow? _ownedWhatsNewWindow;

    private static readonly TimeSpan TabAndPreviewTransitionDuration = TimeSpan.FromMilliseconds(140);
    private readonly CubicEase _uiEaseOut = CreateFrozenEase();

    private bool _isLoadingUi;
    private int _savingPreferencesDepth;
    private string? _focusedWidgetSettingsId;
    private string? _activeNavTag;
    private int _tabTransitionGeneration;
    private int _previewTransitionGeneration;
    private (IslandStyle Style, ScreenEdge Edge, SurfaceStyle Surface, IslandBorderStyle Border)? _lastPreviewKey;
    private IslandStyle _selectedIslandStyle = IslandStyle.DockedNotch;
    private ScreenEdge _selectedDockEdge = ScreenEdge.Top;
    private SurfaceStyle _selectedSurfaceStyle = SurfaceStyle.SolidDark;
    private IslandBorderStyle _selectedBorderStyle = IslandBorderStyle.Classic;

    private static CubicEase CreateFrozenEase()
    {
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        ease.Freeze();
        return ease;
    }

    private bool IsReducedMotion => ShimaUiProps.GetIsReducedMotion(this);

    public SettingsWindow(
        IAppearanceManager appearanceManager,
        IPresetManager presetManager,
        IColorProcessingService colorService,
        IAppPreferencesService preferencesService,
        IDiagnosticLogService diagnosticLogService,
        IDisplayTopologyMonitor? displayMonitor = null,
        IStartupRegistrationAdapter? startupAdapter = null,
        IWidgetSettingsCoordinator? widgetCoordinator = null,
        IGlobalHotkeyService? hotkeyService = null,
        ThemeRenderer? themeRenderer = null,
        IUpdateService? updateService = null,
        ILicenseService? licenseService = null,
        IPowerAndMotionMonitor? powerMonitor = null)
    {
        _appearanceManager = appearanceManager ?? throw new ArgumentNullException(nameof(appearanceManager));
        _presetManager = presetManager ?? throw new ArgumentNullException(nameof(presetManager));
        _colorService = colorService ?? throw new ArgumentNullException(nameof(colorService));
        _preferencesService = preferencesService ?? throw new ArgumentNullException(nameof(preferencesService));
        _diagnosticLogService = diagnosticLogService ?? throw new ArgumentNullException(nameof(diagnosticLogService));
        _displayMonitor = displayMonitor;
        _startupAdapter = startupAdapter;
        _widgetCoordinator = widgetCoordinator;
        _hotkeyService = hotkeyService;
        _themeRenderer = themeRenderer;
        _updateService = updateService;
        _licenseService = licenseService;
        _powerMonitor = powerMonitor;

        InitializeComponent();
        BrandIconLoader.AttachWindowIcons(this);

        if (_powerMonitor is not null)
        {
            ShimaUiProps.SetIsReducedMotion(this, _powerMonitor.IsReducedMotionEnabled);
            _powerMonitor.ReducedMotionChanged += OnPowerMonitorReducedMotionChanged;
        }

        _themeRenderer?.AttachFrameworkElement(this);
        _appearanceManager.AppearanceChanged += OnAppearanceChanged;
        _appearanceManager.RenderedAppearanceChanged += OnAppearanceChanged;
        _presetManager.CatalogChanged += OnPresetCatalogChanged;
        _preferencesService.PreferencesChanged += OnPreferencesServiceChanged;
        Closed += OnSettingsClosed;

        NavigationRail.SelectedIndex = 0;
        Loaded += async (_, _) => await RefreshAllAsync().ConfigureAwait(true);
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        ApplyDarkWindowChrome();
    }

    protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
    {
        base.OnDpiChanged(oldDpi, newDpi);
        InvalidateMeasure();
        UpdateLayout();
    }

    internal void SetReducedMotionForTesting(bool isReducedMotion)
    {
        ShimaUiProps.SetIsReducedMotion(this, isReducedMotion);
        if (isReducedMotion)
        {
            SnapTabAndPreviewAnimations();
        }
    }

    public void AttachWhatsNewCallback(Action openWhatsNew) =>
        _openWhatsNewCallback = openWhatsNew;

    public async Task RefreshAllAsync()
    {
        _isLoadingUi = true;
        try
        {
            RefreshPreferencesPanels();
            RefreshAppearancePanel();
            RefreshDiagnosticsPanel();
        }
        finally
        {
            _isLoadingUi = false;
        }

        await RefreshWidgetsPanelAsync().ConfigureAwait(true);
        RefreshClockSettingsHost();
        RefreshFocusTimerSettingsHost();
        RefreshNotificationSettingsHost();
        RefreshClipboardSettingsHost();
        RefreshDeveloperSettingsHost();
    }

    private void ApplyDarkWindowChrome()
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == 0)
        {
            return;
        }

        try
        {
            var dark = 1;
            if (DwmSetWindowAttribute(hwnd, DwmwaUseImmersiveDarkMode, ref dark, sizeof(int)) != 0)
            {
                _ = DwmSetWindowAttribute(hwnd, DwmwaUseImmersiveDarkModeLegacy, ref dark, sizeof(int));
            }

            var cornerPref = DwmwcpRound;
            _ = DwmSetWindowAttribute(hwnd, DwmwaWindowCornerPreference, ref cornerPref, sizeof(int));

            if (TryFindResource("SurfaceSettingsWindowColor") is System.Windows.Media.Color captionBg)
            {
                var captionColorRef = captionBg.R | (captionBg.G << 8) | (captionBg.B << 16);
                _ = DwmSetWindowAttribute(hwnd, DwmwaCaptionColor, ref captionColorRef, sizeof(int));
            }

            if (TryFindResource("SettingsTextPrimaryColor") is System.Windows.Media.Color captionFg)
            {
                var textColorRef = captionFg.R | (captionFg.G << 8) | (captionFg.B << 16);
                _ = DwmSetWindowAttribute(hwnd, DwmwaTextColor, ref textColorRef, sizeof(int));
            }
        }
        catch
        {
            // Graceful fallback on older OS builds where DWM caption attributes are unsupported.
        }
    }

    [DllImport("dwmapi.dll", PreserveSig = true)]
    private static extern int DwmSetWindowAttribute(nint hwnd, int dwAttribute, ref int pvAttribute, int cbAttribute);

    private void RefreshEmbeddedWidgetSettingsHosts()
    {
        NowPlayingSettingsHost.Content = _widgetCoordinator?.CreateSettingsView("shima.music");
        NotesSettingsHost.Content = _widgetCoordinator?.CreateSettingsView("shima.notes");
        VolumeMixerSettingsHost.Content = _widgetCoordinator?.CreateSettingsView("shima.mixer");

        if (!string.IsNullOrWhiteSpace(_focusedWidgetSettingsId)
            && _focusedWidgetSettingsId is not ("shima.music" or "shima.notes" or "shima.mixer" or "shima.clock" or "shima.focus" or "shima.inbox" or "shima.clipboard" or "shima.developer"))
        {
            SelectedWidgetSettingsHost.Content = _widgetCoordinator?.CreateSettingsView(_focusedWidgetSettingsId);
        }
        else
        {
            SelectedWidgetSettingsHost.Content = null;
        }
    }

    private void RefreshDeveloperSettingsHost()
    {
        DeveloperSettingsHost.Content = _widgetCoordinator?.CreateSettingsView("shima.developer");
    }

    private void RefreshFocusTimerSettingsHost()
    {
        var focusSettingsView = _widgetCoordinator?.CreateSettingsView("shima.focus");
        FocusTimerSettingsHost.Content = focusSettingsView;
        FocusSettingsPlaceholderCard.Visibility = focusSettingsView is null
            ? Visibility.Visible
            : Visibility.Collapsed;
    }

    private void RefreshClockSettingsHost()
    {
        var clockSettingsView = _widgetCoordinator?.CreateSettingsView("shima.clock");
        ClockSettingsHost.Content = clockSettingsView;
        ClockSettingsPlaceholderCard.Visibility = clockSettingsView is null
            ? Visibility.Visible
            : Visibility.Collapsed;
    }

    private void RefreshNotificationSettingsHost()
    {
        var inboxSettingsView = _widgetCoordinator?.CreateSettingsView("shima.inbox");
        InboxSettingsHost.Content = inboxSettingsView;
        NotificationExclusionsPlaceholderPanel.Visibility = inboxSettingsView is null
            ? Visibility.Visible
            : Visibility.Collapsed;
    }

    private void RefreshClipboardSettingsHost()
    {
        var clipboardSettingsView = _widgetCoordinator?.CreateSettingsView("shima.clipboard");
        ClipboardSettingsHost.Content = clipboardSettingsView;
    }

    public void SelectSection(string sectionTag)
    {
        if (string.IsNullOrWhiteSpace(sectionTag))
        {
            return;
        }

        var normalizedTag = sectionTag.Trim();
        if (normalizedTag.StartsWith("Widgets:", StringComparison.OrdinalIgnoreCase))
        {
            var widgetId = normalizedTag["Widgets:".Length..].Trim();
            RouteToWidgetConfiguration(widgetId);
            return;
        }

        if (TryMapWidgetIdToSection(normalizedTag, out var mappedSection, out var mappedWidgetId))
        {
            _focusedWidgetSettingsId = mappedWidgetId;
            normalizedTag = mappedSection;
        }

        foreach (var item in NavigationRail.Items.OfType<ListBoxItem>())
        {
            if (string.Equals(item.Tag as string, normalizedTag, StringComparison.OrdinalIgnoreCase))
            {
                NavigationRail.SelectedItem = item;
                break;
            }
        }

        if (string.Equals(normalizedTag, "Widgets", StringComparison.OrdinalIgnoreCase))
        {
            BringFocusedWidgetSettingsIntoView();
        }
    }

    public void RouteToWidgetConfiguration(string widgetId)
    {
        if (string.IsNullOrWhiteSpace(widgetId))
        {
            SelectSection("Widgets");
            return;
        }

        if (TryMapWidgetIdToSection(widgetId, out var targetSection, out var focusedWidgetId))
        {
            _focusedWidgetSettingsId = focusedWidgetId;
            foreach (var item in NavigationRail.Items.OfType<ListBoxItem>())
            {
                if (string.Equals(item.Tag as string, targetSection, StringComparison.OrdinalIgnoreCase))
                {
                    NavigationRail.SelectedItem = item;
                    break;
                }
            }

            if (string.Equals(targetSection, "Widgets", StringComparison.OrdinalIgnoreCase))
            {
                RefreshEmbeddedWidgetSettingsHosts();
                BringFocusedWidgetSettingsIntoView();
            }

            StatusFooterText.Text = $"Opened '{widgetId}'";
            return;
        }

        _focusedWidgetSettingsId = widgetId;
        SelectSection("Widgets");
    }

    private static bool TryMapWidgetIdToSection(string token, out string sectionTag, out string? focusedWidgetId)
    {
        switch (token.Trim().ToLowerInvariant())
        {
            case "shima.clock":
                sectionTag = "Clock";
                focusedWidgetId = null;
                return true;
            case "shima.focus":
            case "focustimer":
                sectionTag = "FocusTimer";
                focusedWidgetId = null;
                return true;
            case "shima.inbox":
            case "inbox":
                sectionTag = "Notifications";
                focusedWidgetId = null;
                return true;
            case "shima.clipboard":
                sectionTag = "Clipboard";
                focusedWidgetId = null;
                return true;
            case "shima.developer":
            case "developer":
                sectionTag = "DeveloperIntegrations";
                focusedWidgetId = null;
                return true;
            case "shima.music":
            case "nowplaying":
            case "now playing":
                sectionTag = "Widgets";
                focusedWidgetId = "shima.music";
                return true;
            case "shima.notes":
            case "notes":
                sectionTag = "Widgets";
                focusedWidgetId = "shima.notes";
                return true;
            case "shima.mixer":
            case "volumemixer":
            case "volume mixer":
                sectionTag = "Widgets";
                focusedWidgetId = "shima.mixer";
                return true;
            default:
                sectionTag = token;
                focusedWidgetId = null;
                return false;
        }
    }

    private void BringFocusedWidgetSettingsIntoView()
    {
        FrameworkElement? host = _focusedWidgetSettingsId switch
        {
            "shima.music" => NowPlayingSettingsHost,
            "shima.notes" => NotesSettingsHost,
            "shima.mixer" => VolumeMixerSettingsHost,
            _ when !string.IsNullOrWhiteSpace(_focusedWidgetSettingsId) => SelectedWidgetSettingsHost,
            _ => null
        };

        host?.BringIntoView();
    }

    private void OnNavigationSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (NavigationRail.SelectedItem is not ListBoxItem { Tag: string tag })
        {
            return;
        }

        var panels = new (string Tag, FrameworkElement Panel)[]
        {
            ("General", PanelGeneral),
            ("Widgets", PanelWidgets),
            ("Notifications", PanelNotifications),
            ("Clipboard", PanelClipboard),
            ("FocusTimer", PanelFocusTimer),
            ("Clock", PanelClock),
            ("DeveloperIntegrations", PanelDeveloperIntegrations),
            ("Appearance", PanelAppearance),
            ("Updates", PanelUpdates),
            ("License", PanelLicense),
            ("About", PanelAbout)
        };

        var previousTag = _activeNavTag;
        _activeNavTag = tag;

        foreach (var (panelTag, panel) in panels)
        {
            panel.Visibility = string.Equals(panelTag, tag, StringComparison.Ordinal)
                ? Visibility.Visible
                : Visibility.Collapsed;
        }

        AnimateTabSwitch(animate: IsLoaded && !IsReducedMotion && !string.IsNullOrEmpty(previousTag) && !string.Equals(previousTag, tag, StringComparison.Ordinal));

        if (string.Equals(tag, "Widgets", StringComparison.Ordinal))
        {
            _ = RefreshWidgetsPanelAsync();
        }
        else if (string.Equals(tag, "Clock", StringComparison.Ordinal))
        {
            RefreshClockSettingsHost();
        }
        else if (string.Equals(tag, "FocusTimer", StringComparison.Ordinal))
        {
            RefreshFocusTimerSettingsHost();
        }
        else if (string.Equals(tag, "Notifications", StringComparison.Ordinal))
        {
            RefreshNotificationSettingsHost();
        }
        else if (string.Equals(tag, "Clipboard", StringComparison.Ordinal))
        {
            RefreshClipboardSettingsHost();
        }
        else if (string.Equals(tag, "DeveloperIntegrations", StringComparison.Ordinal))
        {
            RefreshDeveloperSettingsHost();
        }
        else if (string.Equals(tag, "General", StringComparison.Ordinal))
        {
            RefreshDiagnosticsPanel();
        }
    }

    private void RefreshAppearancePanel()
    {
        var previousSync = _isLoadingUi;
        _isLoadingUi = true;
        try
        {
            var rendered = _appearanceManager.ActiveRendered;
            var targetState = GetSelectedEditTarget(rendered);
            var activePalette = targetState == IslandStateTarget.Collapsed
                ? rendered.CollapsedTokens
                : rendered.ExpandedTokens;

            LinkCollapsedExpandedCheck.IsChecked = rendered.LinkCollapsedAndExpanded;
            UsePerWidgetAccentsCheck.IsChecked = rendered.UsePerWidgetAccents;
            TargetSurfaceSelectorPanel.Visibility = rendered.LinkCollapsedAndExpanded
                ? Visibility.Collapsed
                : Visibility.Visible;

            GlowOpacitySlider.Value = rendered.GlowOpacity;
            BorderThicknessBox.Text = rendered.BorderThicknessDip.ToString("0.##", CultureInfo.InvariantCulture);

            var report = _appearanceManager.CurrentContrastReport;
            if (report.HasWarnings)
            {
                AppearanceContrastBadgeText.Text = $"Contrast advisory · {report.Issues.Count}";
                AppearanceContrastBadgeText.Foreground = TryFindResource("WarningBannerText") as Brush ?? Brushes.Gold;
                var first = report.Issues[0];
                AppearanceContrastDetailText.Text = string.Format(
                    CultureInfo.InvariantCulture,
                    "{0} is {1:0.0}:1 (recommended >= {2:0.0}:1)",
                    first.ElementLabel,
                    first.Ratio,
                    first.RequiredMinimum);
            }
            else
            {
                AppearanceContrastBadgeText.Text = "Contrast pass";
                AppearanceContrastBadgeText.Foreground = TryFindResource("AgentStatusWorkingBrush") as Brush ?? Brushes.LightGreen;
                AppearanceContrastDetailText.Text = "Primary text >= 4.5:1 and secondary icons >= 3.0:1 against active surfaces";
            }

            var presetViewModels = _presetManager.AllPresets
                .Select(p => new PresetTileViewModel(
                    p.PresetId,
                    string.Equals(p.PresetId, rendered.ActivePresetId, StringComparison.OrdinalIgnoreCase)
                        ? $"{p.Name} (Active)"
                        : p.Name,
                    $"Apply theme preset {p.Name}",
                    $"PresetTile_{p.PresetId}",
                    CreateFrozenBrush(p.ExpandedTokens.BackgroundHex),
                    CreateFrozenBrush(p.ExpandedTokens.AccentHex)))
                .ToArray();

            PresetsItemsControl.ItemsSource = presetViewModels;

            var activePreset = _presetManager.FindById(rendered.ActivePresetId);
            if (activePreset is not null && !activePreset.IsBuiltIn)
            {
                CustomPresetActionsPanel.Visibility = Visibility.Visible;
                CustomPresetRenameBox.Text = activePreset.Name;
            }
            else
            {
                CustomPresetActionsPanel.Visibility = Visibility.Collapsed;
                CustomPresetRenameBox.Text = string.Empty;
            }

            var slots = new PaletteSlotViewModel[]
            {
                CreateSlotVm(AppearanceTokenSlot.Background, "Surface background", activePalette.BackgroundHex),
                CreateSlotVm(AppearanceTokenSlot.Accent, "Accent highlight", activePalette.AccentHex),
                CreateSlotVm(AppearanceTokenSlot.Border, "Hairline border", activePalette.BorderHex),
                CreateSlotVm(AppearanceTokenSlot.Glow, "Ambient glow", activePalette.GlowHex),
                CreateSlotVm(AppearanceTokenSlot.PrimaryText, "Primary text", activePalette.PrimaryTextHex),
                CreateSlotVm(AppearanceTokenSlot.SecondaryIcon, "Secondary icon & muted text", activePalette.SecondaryIconHex)
            };

            PaletteSlotsItemsControl.ItemsSource = slots;
            UpdateMiniaturePreviewStages();
        }
        finally
        {
            _isLoadingUi = previousSync;
        }
    }

    private void RefreshPreferencesPanels(bool preserveActiveInputs = false)
    {
        var previousSync = _isLoadingUi;
        _isLoadingUi = true;
        try
        {
            var prefs = _preferencesService.Current;

            _selectedIslandStyle = prefs.IslandStyle;
            _selectedDockEdge = prefs.DockEdge;
            _selectedSurfaceStyle = prefs.SurfaceStyle;
            _selectedBorderStyle = prefs.BorderStyle;

            StartWithWindowsCheck.IsChecked = prefs.StartWithWindows;
            StartupModeStatusText.Text = _startupAdapter?.UsesPackagedStartupTask == true
                ? "Windows packaged StartupTask"
                : "Windows per-user Run key";

            foreach (var item in MonitorModeCombo.Items.OfType<ComboBoxItem>())
            {
                if (Enum.TryParse<MonitorSelectionMode>(item.Tag as string, out var mode) && mode == prefs.MonitorSelectionMode)
                {
                    MonitorModeCombo.SelectedItem = item;
                    break;
                }
            }

            if (_displayMonitor is not null)
            {
                var monitors = _displayMonitor.GetMonitors();
                SpecificMonitorCombo.ItemsSource = monitors.Select(m => m.DeviceName).ToArray();
                SpecificMonitorCombo.SelectedItem = prefs.SpecificMonitorDeviceId ?? monitors.FirstOrDefault()?.DeviceName;
            }

            SpecificMonitorCombo.IsEnabled = prefs.MonitorSelectionMode == MonitorSelectionMode.SpecificMonitorId;

            SyncShellStyleControlsAndPreviews(prefs.LockIslandPosition);

            ExpandOnHoverCheck.IsChecked = prefs.ExpandOnHover;
            FullscreenBreakthroughCheck.IsChecked = prefs.FullscreenBreakthroughAlerts;
            HoverDelayBox.Text = prefs.HoverExpandDelayMs.ToString(CultureInfo.InvariantCulture);
            AutoCollapseDelayBox.Text = prefs.AutoCollapseDelayMs.ToString(CultureInfo.InvariantCulture);

            var syncedHotkey = prefs.GlobalToggleHotkey ?? "Ctrl+Alt+Space";
            var preserveHotkey = preserveActiveInputs
                && (HotkeyBox.IsKeyboardFocusWithin || !string.IsNullOrEmpty(HotkeyBox.Text));
            if (!preserveHotkey)
            {
                HotkeyBox.Text = syncedHotkey;
                UpdateHotkeyKeycapBadges(HotkeyBox.Text);
            }

            SyncActionCenterCheck.IsChecked = prefs.SyncInboxDismissalWithActionCenter;
            InboxRetentionBox.Text = prefs.InboxRetentionDays.ToString(CultureInfo.InvariantCulture);

            ClipboardMaxItemsBox.Text = prefs.ClipboardMaxItems.ToString(CultureInfo.InvariantCulture);
            ClipboardRetentionBox.Text = prefs.ClipboardRetentionDays.ToString(CultureInfo.InvariantCulture);

            ClaudeCodeOptInCheck.IsChecked = prefs.ClaudeCodeOptInEnabled;
            OpenCodeOptInCheck.IsChecked = prefs.OpenCodeOptInEnabled;

            var syncedEndpoint = prefs.OpenCodeEndpointUrl ?? "http://127.0.0.1:4096";
            var preserveEndpoint = preserveActiveInputs
                && (OpenCodeEndpointBox.IsKeyboardFocusWithin || !string.IsNullOrEmpty(OpenCodeEndpointBox.Text));
            if (!preserveEndpoint)
            {
                OpenCodeEndpointBox.Text = syncedEndpoint;
            }

            OpenCodeUrlValidationText.Visibility = Visibility.Collapsed;
            var preserveOpenCodePassword = preserveActiveInputs
                && (OpenCodePasswordBox.IsKeyboardFocusWithin || !string.IsNullOrEmpty(OpenCodePasswordBox.Password));
            if (!preserveOpenCodePassword)
            {
                OpenCodePasswordBox.Password = string.Empty;
            }

            OpenCodePasswordStateText.Text = prefs.HasOpenCodeServerPassword
                ? "Password configured (DPAPI encrypted; enter a new value to replace)"
                : "No password saved";
            ClearOpenCodePasswordButton.IsEnabled = prefs.HasOpenCodeServerPassword;

            UpdatesOfflineModeCheck.IsChecked = prefs.UpdatesOfflineMode;
            var currentVer = _updateService?.CurrentVersion ?? "1.1.0";
            SidebarVersionBadgeText.Text = currentVer.StartsWith("v", StringComparison.OrdinalIgnoreCase) ? currentVer : $"v{currentVer}";
            AboutVersionText.Text = $"Version {currentVer} · Local-first desktop shell";
            InstalledVersionText.Text = _updateService is not null
                ? $"Installed version: {_updateService.CurrentVersion} ({_updateService.CurrentArchitecture})"
                : "Installed version: 1.1.0 (local-first desktop shell)";
            UpdateStatusText.Text = prefs.UpdatesOfflineMode
                ? "Offline mode is enabled — update checks are disabled."
                : _updateService?.StagedUpdate is { } staged
                    ? $"Update {staged.Version} ({staged.Architecture}) staged cleanly."
                    : "Update checks are manual and respect offline mode.";

            var preserveLicenseBox = preserveActiveInputs
                && (LicenseKeyBox.IsKeyboardFocusWithin || !string.IsNullOrEmpty(LicenseKeyBox.Password));
            if (!preserveLicenseBox)
            {
                LicenseKeyBox.Password = string.Empty;
            }

            if (_licenseService is not null)
            {
                var status = _licenseService.GetCachedStatus();
                LicenseStateText.Text = status.Message;
                ClearLicenseKeyButton.IsEnabled = status.State != LicenseStateKind.CommunityOffline || prefs.HasLicenseKey;
            }
            else
            {
                LicenseStateText.Text = prefs.HasLicenseKey
                    ? "License key configured (DPAPI encrypted)"
                    : "Community offline edition — no license key stored";
                ClearLicenseKeyButton.IsEnabled = prefs.HasLicenseKey;
            }
        }
        finally
        {
            _isLoadingUi = previousSync;
        }
    }

    private void SyncShellStyleControlsAndPreviews(bool lockIslandPosition)
    {
        var previousSync = _isLoadingUi;
        _isLoadingUi = true;
        try
        {
            foreach (var item in IslandStyleCombo.Items.OfType<ComboBoxItem>())
            {
                if (Enum.TryParse<IslandStyle>(item.Tag as string, out var style) && style == _selectedIslandStyle)
                {
                    IslandStyleCombo.SelectedItem = item;
                    break;
                }
            }

            IslandStyleDockedRadio.IsChecked = _selectedIslandStyle == IslandStyle.DockedNotch;
            IslandStyleFloatingRadio.IsChecked = _selectedIslandStyle == IslandStyle.FloatingPill;
            IslandStyleEdgeRadio.IsChecked = _selectedIslandStyle == IslandStyle.EdgeDock;

            AppearanceStyleDockedRadio.IsChecked = _selectedIslandStyle == IslandStyle.DockedNotch;
            AppearanceStyleFloatingRadio.IsChecked = _selectedIslandStyle == IslandStyle.FloatingPill;
            AppearanceStyleEdgeRadio.IsChecked = _selectedIslandStyle == IslandStyle.EdgeDock;

            DockEdgeTopRadio.IsChecked = _selectedDockEdge == ScreenEdge.Top;
            DockEdgeBottomRadio.IsChecked = _selectedDockEdge == ScreenEdge.Bottom;
            DockEdgeLeftRadio.IsChecked = _selectedDockEdge == ScreenEdge.Left;
            DockEdgeRightRadio.IsChecked = _selectedDockEdge == ScreenEdge.Right;

            AppearanceEdgeTopRadio.IsChecked = _selectedDockEdge == ScreenEdge.Top;
            AppearanceEdgeBottomRadio.IsChecked = _selectedDockEdge == ScreenEdge.Bottom;
            AppearanceEdgeLeftRadio.IsChecked = _selectedDockEdge == ScreenEdge.Left;
            AppearanceEdgeRightRadio.IsChecked = _selectedDockEdge == ScreenEdge.Right;

            SurfaceStyleSolidRadio.IsChecked = _selectedSurfaceStyle == SurfaceStyle.SolidDark;
            SurfaceStyleGlassRadio.IsChecked = _selectedSurfaceStyle == SurfaceStyle.Glassmorphism;
            AppearanceSurfaceSolidRadio.IsChecked = _selectedSurfaceStyle == SurfaceStyle.SolidDark;
            AppearanceSurfaceGlassRadio.IsChecked = _selectedSurfaceStyle == SurfaceStyle.Glassmorphism;

            AppearanceBorderClassicRadio.IsChecked = _selectedBorderStyle == IslandBorderStyle.Classic;
            AppearanceBorderThinMonoRadio.IsChecked = _selectedBorderStyle == IslandBorderStyle.ThinMono;
            AppearanceBorderAuroraGlowRadio.IsChecked = _selectedBorderStyle == IslandBorderStyle.AuroraGlow;

            LockIslandPositionCheck.IsChecked = lockIslandPosition;
            AppearanceLockPositionCheck.IsChecked = lockIslandPosition;

            UpdateMiniaturePreviewStages();
        }
        finally
        {
            _isLoadingUi = previousSync;
        }
    }

    private void UpdateMiniaturePreviewStages()
    {
        var styleLabel = _selectedIslandStyle switch
        {
            IslandStyle.FloatingPill => "Floating pill",
            IslandStyle.EdgeDock => "Edge dock",
            _ => "Docked notch"
        };
        var edgeLabel = _selectedDockEdge.ToString();
        var isGlass = _selectedSurfaceStyle == SurfaceStyle.Glassmorphism;
        var surfaceLabel = isGlass ? "Glassmorphism" : "Solid dark";
        var borderLabel = _selectedBorderStyle switch
        {
            IslandBorderStyle.ThinMono => "Thin mono",
            IslandBorderStyle.AuroraGlow => "Aurora + glow",
            _ => "Classic"
        };
        var borderBrushKey = _selectedBorderStyle switch
        {
            IslandBorderStyle.ThinMono => "BorderThinMono",
            IslandBorderStyle.AuroraGlow => "BorderAuroraGlow",
            _ => isGlass ? "BorderGlassmorphism" : "BorderHairline"
        };

        GeneralPreviewMetaText.Text = $"{styleLabel} · {edgeLabel}";
        GeneralStageCaptionText.Text = isGlass
            ? "Glassmorphism · SurfaceGlassmorphism"
            : "Solid dark · SurfaceCollapsed";
        AppearanceStageCaptionText.Text = $"{styleLabel} · {edgeLabel} · {surfaceLabel} · {borderLabel}";

        GeneralIslandStageBorder.SetResourceReference(
            Border.BackgroundProperty,
            isGlass ? "SettingsGlassStageBackdropBrush" : "SurfaceSettingsWindow");
        AppearanceIslandStageBorder.SetResourceReference(
            Border.BackgroundProperty,
            isGlass ? "SettingsGlassStageBackdropBrush" : "SurfaceSettingsWindow");

        var generalFillKey = isGlass ? "SurfaceGlassmorphism" : "SurfaceCollapsed";
        var appearanceFillKey = isGlass ? "SurfaceGlassmorphism" : "SurfaceExpanded";
        var showAuroraGlow = _selectedBorderStyle == IslandBorderStyle.AuroraGlow;
        var isSideEdgeDock = _selectedIslandStyle != IslandStyle.FloatingPill
            && _selectedDockEdge is ScreenEdge.Left or ScreenEdge.Right;
        var previewKey = (_selectedIslandStyle, _selectedDockEdge, _selectedSurfaceStyle, _selectedBorderStyle);
        var shouldAnimatePreview = IsLoaded
            && !IsReducedMotion
            && _lastPreviewKey is { } prevKey
            && (prevKey.Style != previewKey.Item1 || prevKey.Edge != previewKey.Item2 || prevKey.Border != previewKey.Item4);
        _lastPreviewKey = previewKey;

        ApplyStageCapsuleAlignment(
            GeneralIslandStageBorder,
            GeneralMiniIslandBorder,
            GeneralStageCaptionText,
            GeneralMiniGlowBorder,
            GeneralMiniSideShapePath,
            GeneralMiniSideGlowPath,
            GeneralMiniHorizontalContent,
            GeneralMiniVerticalContent,
            generalFillKey,
            borderBrushKey,
            showAuroraGlow,
            isSideEdgeDock,
            new IslandVisualSpec(40, 102, 10, 14),
            defaultWidth: 248,
            defaultHeight: double.NaN,
            defaultPadding: new Thickness(16, 8, 16, 10));

        ApplyStageCapsuleAlignment(
            AppearanceIslandStageBorder,
            MiniIslandPreviewSurface,
            AppearanceStageCaptionText,
            MiniIslandGlowBorder,
            MiniIslandSideShapePath,
            MiniIslandSideGlowPath,
            AppearanceMiniHorizontalContent,
            AppearanceMiniVerticalContent,
            appearanceFillKey,
            borderBrushKey,
            showAuroraGlow,
            isSideEdgeDock,
            new IslandVisualSpec(44, 114, 11, 16),
            defaultWidth: 300,
            defaultHeight: 84,
            defaultPadding: new Thickness(16, 12, 16, 12));

        AnimateMiniaturePreviewStages(shouldAnimatePreview);
    }

    private void AnimateTabSwitch(bool animate)
    {
        var gen = ++_tabTransitionGeneration;
        SettingsContentStack.BeginAnimation(OpacityProperty, null);
        SettingsContentTranslateTransform.BeginAnimation(TranslateTransform.YProperty, null);

        if (!animate)
        {
            SettingsContentStack.Opacity = 1.0;
            SettingsContentTranslateTransform.Y = 0.0;
            return;
        }

        SettingsContentStack.Opacity = 0.0;
        SettingsContentTranslateTransform.Y = 4.0;
        var fade = new DoubleAnimation(0.0, 1.0, TabAndPreviewTransitionDuration) { EasingFunction = _uiEaseOut };
        var slide = new DoubleAnimation(4.0, 0.0, TabAndPreviewTransitionDuration) { EasingFunction = _uiEaseOut };
        fade.Completed += (_, _) =>
        {
            if (_tabTransitionGeneration != gen)
            {
                return;
            }

            SettingsContentStack.BeginAnimation(OpacityProperty, null);
            SettingsContentTranslateTransform.BeginAnimation(TranslateTransform.YProperty, null);
            SettingsContentStack.Opacity = 1.0;
            SettingsContentTranslateTransform.Y = 0.0;
        };

        SettingsContentStack.BeginAnimation(OpacityProperty, fade);
        SettingsContentTranslateTransform.BeginAnimation(TranslateTransform.YProperty, slide);
    }

    private void AnimateMiniaturePreviewStages(bool animate)
    {
        var gen = ++_previewTransitionGeneration;
        ResetPreviewStage(GeneralMiniStageRoot, GeneralMiniScaleTransform);
        ResetPreviewStage(AppearanceMiniStageRoot, AppearanceMiniScaleTransform);

        if (!animate)
        {
            return;
        }

        AnimateSinglePreviewStage(GeneralMiniStageRoot, GeneralMiniScaleTransform, gen);
        AnimateSinglePreviewStage(AppearanceMiniStageRoot, AppearanceMiniScaleTransform, gen);
    }

    private void AnimateSinglePreviewStage(FrameworkElement stageRoot, ScaleTransform scale, int gen)
    {
        stageRoot.Opacity = 0.35;
        scale.ScaleX = 0.96;
        scale.ScaleY = 0.96;

        var fade = new DoubleAnimation(0.35, 1.0, TabAndPreviewTransitionDuration) { EasingFunction = _uiEaseOut };
        var sx = new DoubleAnimation(0.96, 1.0, TabAndPreviewTransitionDuration) { EasingFunction = _uiEaseOut };
        var sy = new DoubleAnimation(0.96, 1.0, TabAndPreviewTransitionDuration) { EasingFunction = _uiEaseOut };
        fade.Completed += (_, _) =>
        {
            if (_previewTransitionGeneration != gen)
            {
                return;
            }

            ResetPreviewStage(stageRoot, scale);
        };

        stageRoot.BeginAnimation(OpacityProperty, fade);
        scale.BeginAnimation(ScaleTransform.ScaleXProperty, sx);
        scale.BeginAnimation(ScaleTransform.ScaleYProperty, sy);
    }

    private static void ResetPreviewStage(FrameworkElement stageRoot, ScaleTransform scale)
    {
        stageRoot.BeginAnimation(OpacityProperty, null);
        scale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
        scale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
        stageRoot.Opacity = 1.0;
        scale.ScaleX = 1.0;
        scale.ScaleY = 1.0;
    }

    private void SnapTabAndPreviewAnimations()
    {
        _tabTransitionGeneration++;
        SettingsContentStack.BeginAnimation(OpacityProperty, null);
        SettingsContentTranslateTransform.BeginAnimation(TranslateTransform.YProperty, null);
        SettingsContentStack.Opacity = 1.0;
        SettingsContentTranslateTransform.Y = 0.0;

        _previewTransitionGeneration++;
        ResetPreviewStage(GeneralMiniStageRoot, GeneralMiniScaleTransform);
        ResetPreviewStage(AppearanceMiniStageRoot, AppearanceMiniScaleTransform);
    }

    private void ApplyStageCapsuleAlignment(
        Border stageBorder,
        Border capsuleBorder,
        TextBlock caption,
        Border glowBorder,
        System.Windows.Shapes.Path sideShapePath,
        System.Windows.Shapes.Path sideGlowPath,
        FrameworkElement horizontalContent,
        FrameworkElement verticalContent,
        string surfaceBrushKey,
        string borderBrushKey,
        bool showAuroraGlow,
        bool isSideEdgeDock,
        IslandVisualSpec sidePreviewSpec,
        double defaultWidth,
        double defaultHeight,
        Thickness defaultPadding)
    {
        var strokeWeight = _selectedBorderStyle == IslandBorderStyle.AuroraGlow ? 1.5 : 1.0;

        if (isSideEdgeDock)
        {
            var isLeft = _selectedDockEdge == ScreenEdge.Left;
            stageBorder.Padding = isLeft ? new Thickness(0, 14, 14, 14) : new Thickness(14, 14, 0, 14);
            capsuleBorder.HorizontalAlignment = isLeft ? HorizontalAlignment.Left : HorizontalAlignment.Right;
            capsuleBorder.VerticalAlignment = VerticalAlignment.Center;
            capsuleBorder.Width = sidePreviewSpec.WidthDip;
            capsuleBorder.Height = sidePreviewSpec.HeightDip;
            capsuleBorder.Padding = new Thickness(0);
            capsuleBorder.CornerRadius = new CornerRadius(0);
            capsuleBorder.BorderThickness = new Thickness(0);
            capsuleBorder.Background = Brushes.Transparent;
            capsuleBorder.BorderBrush = Brushes.Transparent;

            glowBorder.Visibility = Visibility.Collapsed;
            horizontalContent.Visibility = Visibility.Collapsed;
            verticalContent.Visibility = Visibility.Visible;

            var sideGeom = ConcaveNotchGeometryBuilder.BuildSideEdge(sidePreviewSpec, _selectedDockEdge);
            sideShapePath.Data = sideGeom;
            sideShapePath.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, surfaceBrushKey);
            sideShapePath.SetResourceReference(System.Windows.Shapes.Shape.StrokeProperty, borderBrushKey);
            sideShapePath.StrokeThickness = strokeWeight;
            sideShapePath.Visibility = Visibility.Visible;

            sideGlowPath.Data = sideGeom;
            if (showAuroraGlow)
            {
                var haloBounds = new RectangleGeometry(new Rect(-24, -24, sidePreviewSpec.WidthDip + 48, sidePreviewSpec.HeightDip + 48));
                var outerClip = new CombinedGeometry(GeometryCombineMode.Exclude, haloBounds, sideGeom);
                outerClip.Freeze();
                sideGlowPath.Clip = outerClip;
                sideGlowPath.Visibility = Visibility.Visible;
            }
            else
            {
                sideGlowPath.Clip = null;
                sideGlowPath.Visibility = Visibility.Collapsed;
            }

            caption.VerticalAlignment = VerticalAlignment.Bottom;
            caption.HorizontalAlignment = isLeft ? HorizontalAlignment.Right : HorizontalAlignment.Left;
            return;
        }

        sideShapePath.Visibility = Visibility.Collapsed;
        sideGlowPath.Visibility = Visibility.Collapsed;
        sideGlowPath.Clip = null;
        horizontalContent.Visibility = Visibility.Visible;
        verticalContent.Visibility = Visibility.Collapsed;

        capsuleBorder.Width = defaultWidth;
        capsuleBorder.Height = defaultHeight;
        capsuleBorder.Padding = defaultPadding;
        capsuleBorder.SetResourceReference(Border.BackgroundProperty, surfaceBrushKey);
        capsuleBorder.SetResourceReference(Border.BorderBrushProperty, borderBrushKey);
        glowBorder.Visibility = showAuroraGlow ? Visibility.Visible : Visibility.Collapsed;
        caption.HorizontalAlignment = HorizontalAlignment.Right;

        if (_selectedIslandStyle == IslandStyle.FloatingPill)
        {
            stageBorder.Padding = new Thickness(12);
            capsuleBorder.HorizontalAlignment = HorizontalAlignment.Center;
            capsuleBorder.VerticalAlignment = VerticalAlignment.Center;
            capsuleBorder.CornerRadius = new CornerRadius(18);
            capsuleBorder.BorderThickness = new Thickness(strokeWeight);
            glowBorder.HorizontalAlignment = HorizontalAlignment.Center;
            glowBorder.VerticalAlignment = VerticalAlignment.Center;
            glowBorder.CornerRadius = new CornerRadius(18);
            glowBorder.BorderThickness = new Thickness(3);
            caption.VerticalAlignment = VerticalAlignment.Bottom;
            return;
        }

        switch (_selectedDockEdge)
        {
            case ScreenEdge.Bottom:
                stageBorder.Padding = new Thickness(12, 12, 12, 0);
                capsuleBorder.HorizontalAlignment = HorizontalAlignment.Center;
                capsuleBorder.VerticalAlignment = VerticalAlignment.Bottom;
                capsuleBorder.CornerRadius = new CornerRadius(18, 18, 0, 0);
                capsuleBorder.BorderThickness = new Thickness(strokeWeight, strokeWeight, strokeWeight, 0);
                glowBorder.HorizontalAlignment = HorizontalAlignment.Center;
                glowBorder.VerticalAlignment = VerticalAlignment.Bottom;
                glowBorder.CornerRadius = new CornerRadius(18, 18, 0, 0);
                glowBorder.BorderThickness = new Thickness(3, 3, 3, 0);
                caption.VerticalAlignment = VerticalAlignment.Top;
                break;
            default:
                stageBorder.Padding = new Thickness(12, 0, 12, 12);
                capsuleBorder.HorizontalAlignment = HorizontalAlignment.Center;
                capsuleBorder.VerticalAlignment = VerticalAlignment.Top;
                capsuleBorder.CornerRadius = new CornerRadius(0, 0, 18, 18);
                capsuleBorder.BorderThickness = new Thickness(strokeWeight, 0, strokeWeight, strokeWeight);
                glowBorder.HorizontalAlignment = HorizontalAlignment.Center;
                glowBorder.VerticalAlignment = VerticalAlignment.Top;
                glowBorder.CornerRadius = new CornerRadius(0, 0, 18, 18);
                glowBorder.BorderThickness = new Thickness(3, 0, 3, 3);
                caption.VerticalAlignment = VerticalAlignment.Bottom;
                break;
        }
    }

    private void UpdateHotkeyKeycapBadges(string? rawHotkey)
    {
        var text = string.IsNullOrWhiteSpace(rawHotkey) ? "Ctrl+Alt+Space" : rawHotkey;
        var parts = text
            .Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Take(4)
            .ToArray();
        HotkeyKeycapsItemsControl.ItemsSource = parts;
    }

    private void OnHotkeyTextChanged(object sender, TextChangedEventArgs e) =>
        UpdateHotkeyKeycapBadges(HotkeyBox.Text);

    private async Task RefreshWidgetsPanelAsync()
    {
        if (_widgetCoordinator is null)
        {
            WidgetsItemsControl.ItemsSource = Array.Empty<WidgetRowViewModel>();
            NoWidgetsText.Visibility = Visibility.Visible;
            return;
        }

        var items = (await _widgetCoordinator.GetWidgetsAsync().ConfigureAwait(true))
            .OrderBy(i => i.SortOrder)
            .ToArray();

        var vms = items
            .Select((item, idx) => new WidgetRowViewModel(
                item.WidgetId,
                item.DisplayName,
                item.IsFaulted
                    ? "Faulted — reload or reset settings"
                    : item.IsEnabled ? "Enabled in Dynamic Island carousel" : "Disabled",
                item.IsEnabled ? $"Disable {item.DisplayName}" : $"Enable {item.DisplayName}",
                item.IsEnabled,
                item.IsEnabled && !item.IsFaulted,
                idx > 0,
                idx < items.Length - 1,
                idx == 0 ? new Thickness(0) : new Thickness(0, 1, 0, 0),
                ResolveWidgetIconGeometry(item.WidgetId),
                $"Configure {item.DisplayName} settings",
                $"ConfigureWidgetButton_{item.WidgetId}",
                $"ToggleWidgetSwitch_{item.WidgetId}",
                $"Move {item.DisplayName} up",
                $"Move {item.DisplayName} down"))
            .ToArray();

        WidgetsItemsControl.ItemsSource = vms;
        NoWidgetsText.Visibility = vms.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        RefreshEmbeddedWidgetSettingsHosts();
    }

    private Geometry? ResolveWidgetIconGeometry(string widgetId)
    {
        var key = widgetId.ToLowerInvariant() switch
        {
            "shima.music" => "IconMusic",
            "shima.developer" => "IconCode",
            "shima.focus" => "IconTimer",
            "shima.clock" => "IconClock",
            "shima.notes" => "IconNotes",
            "shima.inbox" => "IconBell",
            "shima.mixer" => "IconVolume",
            "shima.clipboard" => "IconClipboard",
            _ => "IconGrid"
        };
        return TryFindResource(key) as Geometry;
    }

    private void RefreshDiagnosticsPanel()
    {
        LogDirectoryPathText.Text = _diagnosticLogService.LogDirectoryPath;
        var lines = _diagnosticLogService.GetRecentSanitizedLines(200);
        DiagnosticsLogViewer.Text = lines.Count == 0
            ? "No log entries recorded in this session yet."
            : string.Join(Environment.NewLine, lines);
    }

    private async void OnIslandStyleRadioChecked(object sender, RoutedEventArgs e)
    {
        if (!IsLoaded || _isLoadingUi || sender is not RadioButton { Tag: string tag }
            || !Enum.TryParse<IslandStyle>(tag, out var parsed))
        {
            return;
        }

        _selectedIslandStyle = parsed;
        if (_selectedIslandStyle == IslandStyle.DockedNotch)
        {
            _selectedDockEdge = ScreenEdge.Top;
        }

        SyncShellStyleControlsAndPreviews(LockIslandPositionCheck.IsChecked == true);
        await SavePreferencesFromControlsAsync().ConfigureAwait(true);
    }

    private async void OnDockEdgeRadioChecked(object sender, RoutedEventArgs e)
    {
        if (!IsLoaded || _isLoadingUi || sender is not RadioButton { Tag: string tag }
            || !Enum.TryParse<ScreenEdge>(tag, out var parsed))
        {
            return;
        }

        _selectedDockEdge = parsed;
        if (_selectedIslandStyle == IslandStyle.DockedNotch && _selectedDockEdge != ScreenEdge.Top)
        {
            _selectedIslandStyle = IslandStyle.EdgeDock;
        }

        SyncShellStyleControlsAndPreviews(LockIslandPositionCheck.IsChecked == true);
        await SavePreferencesFromControlsAsync().ConfigureAwait(true);
    }

    private async void OnSurfaceStyleRadioChecked(object sender, RoutedEventArgs e)
    {
        if (!IsLoaded || _isLoadingUi || sender is not RadioButton { Tag: string tag }
            || !Enum.TryParse<SurfaceStyle>(tag, out var parsed))
        {
            return;
        }

        _selectedSurfaceStyle = parsed;
        SyncShellStyleControlsAndPreviews(LockIslandPositionCheck.IsChecked == true);
        await SavePreferencesFromControlsAsync().ConfigureAwait(true);
    }

    private async void OnBorderStyleRadioChecked(object sender, RoutedEventArgs e)
    {
        if (!IsLoaded || _isLoadingUi || sender is not RadioButton { Tag: string tag }
            || !Enum.TryParse<IslandBorderStyle>(tag, out var parsed))
        {
            return;
        }

        _selectedBorderStyle = parsed;
        SyncShellStyleControlsAndPreviews(LockIslandPositionCheck.IsChecked == true);
        await SavePreferencesFromControlsAsync().ConfigureAwait(true);
    }

    private async void OnAppearanceLockPositionChanged(object sender, RoutedEventArgs e)
    {
        if (!IsLoaded || _isLoadingUi)
        {
            return;
        }

        SyncShellStyleControlsAndPreviews(AppearanceLockPositionCheck.IsChecked == true);
        await SavePreferencesFromControlsAsync().ConfigureAwait(true);
    }

    private async void OnGeneralCheckChanged(object sender, RoutedEventArgs e)
    {
        if (!IsLoaded || _isLoadingUi)
        {
            return;
        }

        var startWithWindows = StartWithWindowsCheck.IsChecked == true;
        try
        {
            if (_startupAdapter is not null)
            {
                var appliedState = await _startupAdapter.SetEnabledAsync(startWithWindows).ConfigureAwait(true);
                if (startWithWindows && !appliedState)
                {
                    RevertStartupCheck(enabled: false, "Startup blocked by Windows settings or policy", "Could not enable launch at sign-in");
                    return;
                }
            }

            StartupModeStatusText.Text = _startupAdapter?.UsesPackagedStartupTask == true
                ? "Windows packaged StartupTask"
                : "Windows per-user Run key";
            await SavePreferencesFromControlsAsync().ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            RevertStartupCheck(
                _preferencesService.Current.StartWithWindows,
                $"Startup update failed: {ex.Message}",
                "Failed to update Windows startup setting");
        }
    }

    private void RevertStartupCheck(bool enabled, string modeStatus, string footerStatus)
    {
        var previousSync = _isLoadingUi;
        _isLoadingUi = true;
        try
        {
            StartWithWindowsCheck.IsChecked = enabled;
        }
        finally
        {
            _isLoadingUi = previousSync;
        }

        StartupModeStatusText.Text = modeStatus;
        StatusFooterText.Text = footerStatus;
    }

    private async void OnPresetTileClicked(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string presetId })
        {
            return;
        }

        await _appearanceManager.ApplyPresetAsync(presetId).ConfigureAwait(true);
        StatusFooterText.Text = $"Applied '{_presetManager.FindById(presetId)?.Name ?? presetId}'";
    }

    private async void OnDuplicatePresetClicked(object sender, RoutedEventArgs e)
    {
        var activeId = _appearanceManager.CurrentCommitted.ActivePresetId;
        var duplicated = await _presetManager.DuplicatePresetAsync(activeId).ConfigureAwait(true);
        await _appearanceManager.ApplyPresetAsync(duplicated.PresetId).ConfigureAwait(true);
        StatusFooterText.Text = $"Created '{duplicated.Name}'";
    }

    private async void OnSaveNewPresetClicked(object sender, RoutedEventArgs e)
    {
        var current = _appearanceManager.CurrentCommitted;
        var created = await _presetManager.CreateCustomPresetAsync(
            "Custom Theme",
            current.CollapsedTokens,
            current.ExpandedTokens).ConfigureAwait(true);
        await _appearanceManager.ApplyPresetAsync(created.PresetId).ConfigureAwait(true);
        StatusFooterText.Text = $"Saved '{created.Name}'";
    }

    private async void OnRenameCustomPresetClicked(object sender, RoutedEventArgs e)
    {
        var activeId = _appearanceManager.CurrentCommitted.ActivePresetId;
        var nextName = CustomPresetRenameBox.Text?.Trim();
        if (string.IsNullOrWhiteSpace(nextName))
        {
            return;
        }

        try
        {
            var renamed = await _presetManager.RenameCustomPresetAsync(activeId, nextName).ConfigureAwait(true);
            RefreshAppearancePanel();
            StatusFooterText.Text = $"Renamed to '{renamed.Name}'";
        }
        catch (InvalidOperationException ex)
        {
            StatusFooterText.Text = ex.Message;
        }
    }

    private async void OnDeleteCustomPresetClicked(object sender, RoutedEventArgs e)
    {
        var activeId = _appearanceManager.CurrentCommitted.ActivePresetId;
        try
        {
            await _presetManager.DeleteCustomPresetAsync(activeId).ConfigureAwait(true);
            await _appearanceManager.ApplyPresetAsync(AppearanceConfiguration.DefaultPresetId).ConfigureAwait(true);
            StatusFooterText.Text = "Restored Midnight preset";
        }
        catch (InvalidOperationException ex)
        {
            StatusFooterText.Text = ex.Message;
        }
    }

    private async void OnLinkBackgroundsChanged(object sender, RoutedEventArgs e)
    {
        if (!IsLoaded || _isLoadingUi)
        {
            return;
        }

        await _appearanceManager.SetLinkCollapsedAndExpandedAsync(LinkCollapsedExpandedCheck.IsChecked == true).ConfigureAwait(true);
        StatusFooterText.Text = LinkCollapsedExpandedCheck.IsChecked == true
            ? "Surfaces linked"
            : "Surfaces unlinked";
    }

    private async void OnPerWidgetAccentsChanged(object sender, RoutedEventArgs e)
    {
        if (!IsLoaded || _isLoadingUi)
        {
            return;
        }

        await _appearanceManager.SetUsePerWidgetAccentsAsync(UsePerWidgetAccentsCheck.IsChecked == true).ConfigureAwait(true);
    }

    private void OnTargetSurfaceChanged(object sender, RoutedEventArgs e)
    {
        if (IsLoaded && !_isLoadingUi)
        {
            RefreshAppearancePanel();
        }
    }

    private async void OnGlowOpacityChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!IsLoaded || _isLoadingUi)
        {
            return;
        }

        await _appearanceManager.SetGlowOpacityAsync(e.NewValue).ConfigureAwait(true);
    }

    private async void OnBorderThicknessLostFocus(object sender, RoutedEventArgs e)
    {
        if (!IsLoaded || _isLoadingUi)
        {
            return;
        }

        if (double.TryParse(BorderThicknessBox.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out var thickness))
        {
            await _appearanceManager.SetBorderThicknessAsync(thickness).ConfigureAwait(true);
        }
    }

    private void OnEditPaletteSlotClicked(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: AppearanceTokenSlot slot })
        {
            return;
        }

        var current = _appearanceManager.CurrentCommitted;
        var targetState = GetSelectedEditTarget(current);
        var palette = targetState == IslandStateTarget.Collapsed ? current.CollapsedTokens : current.ExpandedTokens;
        var initialHex = palette.GetSlotHex(slot);
        var initialPreview = targetState == IslandStateTarget.Collapsed
            ? PreviewTargetState.Collapsed
            : PreviewTargetState.Expanded;

        var request = new ColorPickerRequest(
            slot,
            targetState,
            GetDisplayNameForSlot(slot),
            initialHex,
            initialPreview);

        var dialog = new ColorPickerDialog(_appearanceManager, _colorService, request, _presetManager)
        {
            Owner = this
        };

        dialog.ShowDialog();
        RefreshAppearancePanel();
        StatusFooterText.Text = dialog.Result?.Confirmed == true
            ? $"Updated {request.DisplayName}"
            : "Canceled color edit";
    }

    private async void OnResetAllAppearanceClicked(object sender, RoutedEventArgs e)
    {
        await _appearanceManager.ResetAllToDefaultsAsync().ConfigureAwait(true);
        StatusFooterText.Text = "Restored Midnight tokens";
    }

    private async void OnBehaviorSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!IsLoaded || _isLoadingUi)
        {
            return;
        }

        if (ReferenceEquals(sender, IslandStyleCombo)
            && IslandStyleCombo.SelectedItem is ComboBoxItem { Tag: string styleTag }
            && Enum.TryParse<IslandStyle>(styleTag, out var parsedStyle))
        {
            _selectedIslandStyle = parsedStyle;
            SyncShellStyleControlsAndPreviews(LockIslandPositionCheck.IsChecked == true);
        }

        await SavePreferencesFromControlsAsync().ConfigureAwait(true);
    }

    private async void OnBehaviorCheckChanged(object sender, RoutedEventArgs e)
    {
        if (IsLoaded && !_isLoadingUi)
        {
            if (ReferenceEquals(sender, LockIslandPositionCheck))
            {
                SyncShellStyleControlsAndPreviews(LockIslandPositionCheck.IsChecked == true);
            }

            await SavePreferencesFromControlsAsync().ConfigureAwait(true);
            if (ReferenceEquals(sender, UpdatesOfflineModeCheck))
            {
                UpdateStatusText.Text = UpdatesOfflineModeCheck.IsChecked == true
                    ? "Offline mode is enabled — update checks are disabled."
                    : "Update checks are manual and respect offline mode.";
            }
        }
    }

    private async void OnBehaviorTextLostFocus(object sender, RoutedEventArgs e)
    {
        if (IsLoaded && !_isLoadingUi)
        {
            await SavePreferencesFromControlsAsync().ConfigureAwait(true);
        }
    }

    private async void OnResetIslandPositionClicked(object sender, RoutedEventArgs e)
    {
        var next = _preferencesService.Current with
        {
            IslandOffsetXDip = 0.0,
            IslandFloatingTopOffsetDip = null
        };
        await _preferencesService.SaveAsync(next).ConfigureAwait(true);
        StatusFooterText.Text = "Reset island position";
    }

    private async void OnSaveHotkeyClicked(object sender, RoutedEventArgs e)
    {
        await SavePreferencesFromControlsAsync().ConfigureAwait(true);
        StatusFooterText.Text = _hotkeyService is null
            ? "Saved global hotkey"
            : "Saved hotkey";
    }

    private void OnConfigureWidgetClicked(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string widgetId })
        {
            return;
        }

        RouteToWidgetConfiguration(widgetId);
    }

    private async void OnMoveWidgetUpClicked(object sender, RoutedEventArgs e) =>
        await MoveWidgetAsync(sender, delta: -1).ConfigureAwait(true);

    private async void OnMoveWidgetDownClicked(object sender, RoutedEventArgs e) =>
        await MoveWidgetAsync(sender, delta: +1).ConfigureAwait(true);

    private async Task MoveWidgetAsync(object sender, int delta)
    {
        if (_widgetCoordinator is null || sender is not Button { Tag: string widgetId })
        {
            return;
        }

        var ordered = (await _widgetCoordinator.GetWidgetsAsync().ConfigureAwait(true))
            .OrderBy(w => w.SortOrder)
            .Select(w => w.WidgetId)
            .ToList();

        var index = ordered.FindIndex(id => string.Equals(id, widgetId, StringComparison.Ordinal));
        var nextIndex = index + delta;
        if (index < 0 || nextIndex < 0 || nextIndex >= ordered.Count)
        {
            return;
        }

        (ordered[index], ordered[nextIndex]) = (ordered[nextIndex], ordered[index]);
        await _widgetCoordinator.UpdateOrderAsync(ordered).ConfigureAwait(true);
        await RefreshWidgetsPanelAsync().ConfigureAwait(true);
        StatusFooterText.Text = $"Reordered '{widgetId}'";
    }

    private async void OnToggleWidgetSwitchClicked(object sender, RoutedEventArgs e)
    {
        if (_widgetCoordinator is null || sender is not CheckBox { Tag: string widgetId })
        {
            return;
        }

        var current = (await _widgetCoordinator.GetWidgetsAsync().ConfigureAwait(true))
            .FirstOrDefault(w => string.Equals(w.WidgetId, widgetId, StringComparison.Ordinal));
        if (current is not null)
        {
            await _widgetCoordinator.SetEnabledAsync(widgetId, !current.IsEnabled).ConfigureAwait(true);
            await RefreshWidgetsPanelAsync().ConfigureAwait(true);
        }
    }

    private async void OnResetWidgetClicked(object sender, RoutedEventArgs e)
    {
        if (_widgetCoordinator is null || sender is not Button { Tag: string widgetId })
        {
            return;
        }

        await _widgetCoordinator.ResetSettingsAsync(widgetId).ConfigureAwait(true);
        await RefreshWidgetsPanelAsync().ConfigureAwait(true);
        StatusFooterText.Text = $"Reset '{widgetId}'";
    }

    private async void OnResetPreferencesClicked(object sender, RoutedEventArgs e)
    {
        await _preferencesService.ResetToDefaultsAsync().ConfigureAwait(true);
        RefreshPreferencesPanels();
        StatusFooterText.Text = "Reset preferences";
    }

    private async void OnDeveloperChanged(object sender, RoutedEventArgs e)
    {
        if (IsLoaded && !_isLoadingUi)
        {
            await SavePreferencesFromControlsAsync().ConfigureAwait(true);
        }
    }

    private async void OnSaveDeveloperClicked(object sender, RoutedEventArgs e)
    {
        var rawUrl = OpenCodeEndpointBox.Text?.Trim();
        if (!string.IsNullOrWhiteSpace(rawUrl) && !IsValidLoopbackEndpoint(rawUrl))
        {
            OpenCodeUrlValidationText.Text = "Endpoint URL must use http://localhost:* or http://127.0.0.1:* for local-only security";
            OpenCodeUrlValidationText.Visibility = Visibility.Visible;
            return;
        }

        OpenCodeUrlValidationText.Visibility = Visibility.Collapsed;
        var newPassword = OpenCodePasswordBox.Password;
        await SavePreferencesFromControlsAsync(
            newOpenCodePassword: string.IsNullOrEmpty(newPassword) ? null : newPassword).ConfigureAwait(true);
        OpenCodePasswordBox.Password = string.Empty;
        RefreshPreferencesPanels();
        StatusFooterText.Text = string.IsNullOrEmpty(newPassword)
            ? "Saved developer settings"
            : "Saved DPAPI password";
    }

    private async void OnClearOpenCodePasswordClicked(object sender, RoutedEventArgs e)
    {
        await SavePreferencesFromControlsAsync(clearOpenCodePassword: true).ConfigureAwait(true);
        OpenCodePasswordBox.Password = string.Empty;
        RefreshPreferencesPanels();
        StatusFooterText.Text = "Cleared OpenCode password";
    }

    private async void OnCheckForUpdatesClicked(object sender, RoutedEventArgs e)
    {
        if (_updateService is null)
        {
            UpdateStatusText.Text = UpdatesOfflineModeCheck.IsChecked == true
                ? "Offline mode is enabled — update checks are disabled."
                : "No remote update feed configured.";
            return;
        }

        CheckForUpdatesButton.IsEnabled = false;
        try
        {
            var result = await _updateService.CheckForUpdatesAsync().ConfigureAwait(true);
            var statusMessage = string.IsNullOrWhiteSpace(result.Message)
                ? $"Update status: {result.Outcome}"
                : result.Message;
            UpdateStatusText.Text = statusMessage;
            StatusFooterText.Text = statusMessage;
        }
        finally
        {
            CheckForUpdatesButton.IsEnabled = true;
        }
    }

    private async void OnSaveLicenseClicked(object sender, RoutedEventArgs e)
    {
        var key = LicenseKeyBox.Password?.Trim();
        if (string.IsNullOrEmpty(key))
        {
            return;
        }

        if (_licenseService is not null)
        {
            var status = await _licenseService.ActivateLicenseAsync(key).ConfigureAwait(true);
            if (status.IsValid)
            {
                LicenseKeyBox.Password = string.Empty;
            }

            RefreshPreferencesPanels();
            LicenseStateText.Text = status.Message;
            StatusFooterText.Text = status.Message;
            return;
        }

        await SavePreferencesFromControlsAsync(newLicenseKey: key).ConfigureAwait(true);
        LicenseKeyBox.Password = string.Empty;
        RefreshPreferencesPanels();
        StatusFooterText.Text = "Saved license key";
    }

    private async void OnClearLicenseClicked(object sender, RoutedEventArgs e)
    {
        if (_licenseService is not null)
        {
            await _licenseService.DeactivateLocalLicenseAsync().ConfigureAwait(true);
            LicenseKeyBox.Password = string.Empty;
            RefreshPreferencesPanels();
            StatusFooterText.Text = _licenseService.GetCachedStatus().Message;
            return;
        }

        await SavePreferencesFromControlsAsync(clearLicenseKey: true).ConfigureAwait(true);
        LicenseKeyBox.Password = string.Empty;
        RefreshPreferencesPanels();
        StatusFooterText.Text = "Cleared license key";
    }

    private void OnRefreshLogsClicked(object sender, RoutedEventArgs e)
    {
        RefreshDiagnosticsPanel();
        StatusFooterText.Text = "Refreshed logs";
    }

    private void OnClearLogsClicked(object sender, RoutedEventArgs e)
    {
        _diagnosticLogService.ClearLogs();
        RefreshDiagnosticsPanel();
        StatusFooterText.Text = "Cleared logs";
    }

    private void OnExportDiagnosticsClicked(object sender, RoutedEventArgs e)
    {
        try
        {
            var exportDir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "Shima",
                "diagnostics");
            var bundlePath = _diagnosticLogService.ExportRedactedBundle(exportDir);
            StatusFooterText.Text = $"Exported {Path.GetFileName(bundlePath)}";
        }
        catch (Exception ex)
        {
            StatusFooterText.Text = $"Export failed: {ex.Message}";
        }
    }

    private async Task SavePreferencesFromControlsAsync(
        string? newOpenCodePassword = null,
        bool clearOpenCodePassword = false,
        string? newLicenseKey = null,
        bool clearLicenseKey = false)
    {
        var current = _preferencesService.Current;
        var mode = MonitorSelectionMode.Primary;
        if (MonitorModeCombo.SelectedItem is ComboBoxItem { Tag: string modeTag }
            && Enum.TryParse<MonitorSelectionMode>(modeTag, out var parsedMode))
        {
            mode = parsedMode;
        }

        var endpointText = OpenCodeEndpointBox.Text?.Trim();
        var safeEndpoint = string.IsNullOrWhiteSpace(endpointText)
            ? null
            : IsValidLoopbackEndpoint(endpointText) ? endpointText : current.OpenCodeEndpointUrl;

        var next = current with
        {
            StartWithWindows = StartWithWindowsCheck.IsChecked == true,
            MonitorSelectionMode = mode,
            SpecificMonitorDeviceId = SpecificMonitorCombo.SelectedItem as string ?? current.SpecificMonitorDeviceId,
            IslandStyle = _selectedIslandStyle,
            DockEdge = _selectedDockEdge,
            SurfaceStyle = _selectedSurfaceStyle,
            BorderStyle = _selectedBorderStyle,
            LockIslandPosition = LockIslandPositionCheck.IsChecked == true,
            ExpandOnHover = ExpandOnHoverCheck.IsChecked == true,
            FullscreenBreakthroughAlerts = FullscreenBreakthroughCheck.IsChecked == true,
            HoverExpandDelayMs = ParseIntOrDefault(HoverDelayBox.Text, current.HoverExpandDelayMs),
            AutoCollapseDelayMs = ParseIntOrDefault(AutoCollapseDelayBox.Text, current.AutoCollapseDelayMs),
            SyncInboxDismissalWithActionCenter = SyncActionCenterCheck.IsChecked == true,
            InboxRetentionDays = ParseIntOrDefault(InboxRetentionBox.Text, current.InboxRetentionDays),
            GlobalToggleHotkey = string.IsNullOrWhiteSpace(HotkeyBox.Text) ? current.GlobalToggleHotkey : HotkeyBox.Text.Trim(),
            ClipboardMaxItems = ParseIntOrDefault(ClipboardMaxItemsBox.Text, current.ClipboardMaxItems),
            ClipboardRetentionDays = ParseIntOrDefault(ClipboardRetentionBox.Text, current.ClipboardRetentionDays),
            ClaudeCodeOptInEnabled = ClaudeCodeOptInCheck.IsChecked == true,
            OpenCodeOptInEnabled = OpenCodeOptInCheck.IsChecked == true,
            OpenCodeEndpointUrl = safeEndpoint,
            UpdatesOfflineMode = UpdatesOfflineModeCheck.IsChecked == true
        };

        _savingPreferencesDepth++;
        try
        {
            await _preferencesService.SaveAsync(
                next,
                newOpenCodeServerPassword: newOpenCodePassword,
                clearOpenCodeServerPassword: clearOpenCodePassword,
                newLicenseKey: newLicenseKey,
                clearLicenseKey: clearLicenseKey).ConfigureAwait(true);
        }
        finally
        {
            _savingPreferencesDepth--;
        }

        SpecificMonitorCombo.IsEnabled = mode == MonitorSelectionMode.SpecificMonitorId;
    }

    private IslandStateTarget GetSelectedEditTarget(AppearanceConfiguration config)
    {
        if (config.LinkCollapsedAndExpanded)
        {
            return IslandStateTarget.Both;
        }

        return EditCollapsedSurfaceRadio.IsChecked == true
            ? IslandStateTarget.Collapsed
            : IslandStateTarget.Expanded;
    }

    private static bool IsValidLoopbackEndpoint(string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri)
        && uri.Scheme == Uri.UriSchemeHttp
        && uri.IsLoopback;

    private void OnPowerMonitorReducedMotionChanged(object? sender, bool isReducedMotion)
    {
        void Apply()
        {
            ShimaUiProps.SetIsReducedMotion(this, isReducedMotion);
            if (isReducedMotion)
            {
                SnapTabAndPreviewAnimations();
            }
        }

        if (Dispatcher.CheckAccess())
        {
            Apply();
        }
        else
        {
            Dispatcher.BeginInvoke(Apply);
        }
    }

    private void OnAppearanceChanged(object? sender, AppearanceConfiguration e)
    {
        if (Dispatcher.CheckAccess())
        {
            RefreshAppearancePanel();
        }
        else
        {
            Dispatcher.BeginInvoke(RefreshAppearancePanel);
        }
    }

    private void OnPresetCatalogChanged(object? sender, EventArgs e)
    {
        if (Dispatcher.CheckAccess())
        {
            RefreshAppearancePanel();
        }
        else
        {
            Dispatcher.BeginInvoke(RefreshAppearancePanel);
        }
    }

    private void OnPreferencesServiceChanged(object? sender, AppPreferencesSnapshot e)
    {
        void ApplyPreferencesRefresh()
        {
            if (_isLoadingUi || _savingPreferencesDepth > 0)
            {
                return;
            }

            RefreshPreferencesPanels(preserveActiveInputs: true);
        }

        if (Dispatcher.CheckAccess())
        {
            ApplyPreferencesRefresh();
        }
        else if (!Dispatcher.HasShutdownStarted && !Dispatcher.HasShutdownFinished)
        {
            Dispatcher.BeginInvoke(ApplyPreferencesRefresh);
        }
    }

    private void OnSettingsClosed(object? sender, EventArgs e)
    {
        NowPlayingSettingsHost.Content = null;
        NotesSettingsHost.Content = null;
        VolumeMixerSettingsHost.Content = null;
        SelectedWidgetSettingsHost.Content = null;
        FocusTimerSettingsHost.Content = null;
        ClockSettingsHost.Content = null;
        InboxSettingsHost.Content = null;
        ClipboardSettingsHost.Content = null;
        DeveloperSettingsHost.Content = null;
        if (_powerMonitor is not null)
        {
            _powerMonitor.ReducedMotionChanged -= OnPowerMonitorReducedMotionChanged;
        }

        _appearanceManager.AppearanceChanged -= OnAppearanceChanged;
        _appearanceManager.RenderedAppearanceChanged -= OnAppearanceChanged;
        _presetManager.CatalogChanged -= OnPresetCatalogChanged;
        _preferencesService.PreferencesChanged -= OnPreferencesServiceChanged;

        if (_ownedWhatsNewWindow is { IsLoaded: true })
        {
            _ownedWhatsNewWindow.Close();
        }

        _ownedWhatsNewWindow = null;
    }

    private void OnOpenWhatsNewClicked(object sender, RoutedEventArgs e)
    {
        if (_openWhatsNewCallback is not null)
        {
            _openWhatsNewCallback();
            return;
        }

        if (_ownedWhatsNewWindow is { IsLoaded: true })
        {
            if (_ownedWhatsNewWindow.WindowState == WindowState.Minimized)
            {
                _ownedWhatsNewWindow.WindowState = WindowState.Normal;
            }

            _ownedWhatsNewWindow.Activate();
            return;
        }

        var currentVer = _updateService?.CurrentVersion ?? "1.1.0";
        _ownedWhatsNewWindow = new WhatsNewWindow(_powerMonitor, _themeRenderer, currentVer);
        _ownedWhatsNewWindow.Closed += (_, _) => _ownedWhatsNewWindow = null;
        _ownedWhatsNewWindow.Show();
        _ownedWhatsNewWindow.Activate();
    }

    private static int ParseIntOrDefault(string? text, int fallback) =>
        int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed) ? parsed : fallback;

    private static PaletteSlotViewModel CreateSlotVm(AppearanceTokenSlot slot, string displayName, string hex) =>
        new(
            slot,
            displayName,
            hex,
            CreateFrozenBrush(hex),
            $"Edit {displayName} color",
            $"EditColorButton_{slot}");

    private static string GetDisplayNameForSlot(AppearanceTokenSlot slot) => slot switch
    {
        AppearanceTokenSlot.Background => "Surface background",
        AppearanceTokenSlot.Accent => "Accent highlight",
        AppearanceTokenSlot.Border => "Hairline border",
        AppearanceTokenSlot.Glow => "Ambient glow",
        AppearanceTokenSlot.PrimaryText => "Primary text",
        AppearanceTokenSlot.SecondaryIcon => "Secondary icon & muted text",
        _ => slot.ToString()
    };

    private static SolidColorBrush CreateFrozenBrush(string hex)
    {
        try
        {
            if (ColorConverter.ConvertFromString(hex) is System.Windows.Media.Color parsed)
            {
                var brush = new SolidColorBrush(parsed);
                brush.Freeze();
                return brush;
            }
        }
        catch (FormatException)
        {
        }

        return Brushes.Black;
    }

    public sealed record PresetTileViewModel(
        string Id,
        string DisplayLabel,
        string ActionLabel,
        string AutomationId,
        Brush BackgroundSwatch,
        Brush AccentSwatch);

    public sealed record PaletteSlotViewModel(
        AppearanceTokenSlot Slot,
        string DisplayName,
        string HexValue,
        Brush SwatchBrush,
        string EditActionName,
        string EditButtonAutomationId);

    public sealed record WidgetRowViewModel(
        string WidgetId,
        string DisplayName,
        string StatusDescription,
        string ToggleActionLabel,
        bool IsEnabledSwitch,
        bool CanConfigure,
        bool CanMoveUp,
        bool CanMoveDown,
        Thickness TopDividerThickness,
        Geometry? IconGeometry,
        string ConfigureLabel,
        string ConfigureButtonAutomationId,
        string ToggleSwitchAutomationId,
        string MoveUpLabel,
        string MoveDownLabel);
}
