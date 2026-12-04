using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;
using FlaUI.UIA3;
using FluentAssertions;
using NSubstitute;
using Shima.Core.Appearance;
using Shima.Core.Color;
using Shima.Core.Contracts;
using Shima.Core.Shell;
using Shima.Infrastructure.Appearance;
using Shima.Infrastructure.Color;
using Shima.Infrastructure.Configuration;
using Shima.Infrastructure.Storage;
using Shima.Presentation.Settings;
using Shima.Presentation.Shell;
using Shima.Presentation.Theming;
using Shima.Widgets.Clipboard;
using Shima.Widgets.Clipboard.Views;
using Shima.Widgets.Clock;
using Shima.Widgets.Clock.Views;
using Shima.Widgets.Developer;
using Shima.Widgets.Developer.Views;
using Shima.Widgets.NowPlaying;
using Shima.Widgets.NowPlaying.Views;
using Shima.WindowsInterop.Overlay;
using Shima.WindowsInterop.System;
using Xunit;

namespace Shima.UI.Tests;

[CollectionDefinition("IslandShellUi", DisableParallelization = true)]
public sealed class IslandShellUiCollectionDefinition;

[Collection("IslandShellUi")]
public sealed class IslandShellUiTests
{
    private const int GwlExStyle = -20;
    private const int WsExTopmost = 0x00000008;
    private const int WsExToolWindow = 0x00000080;
    private const int WsExNoActivate = 0x08000000;

    [Fact]
    public async Task IslandWindow_AppliesNonActivatingStyles_ExposesUiaTree_AndNeverStealsForegroundFocus()
    {
        using var host = new StaWpfTestHost();
        await using var harness = await host.RunAsync(() => CreateHarness(host));

        await host.RunAsync(() =>
        {
            harness.HostWindow.Show();
            harness.HostWindow.Activate();
            harness.IslandWindow.Show();
        });

        await host.PumpAsync();

        var styles = await host.RunAsync(() =>
        {
            var islandHwnd = harness.IslandWindow.WindowHandle;
            return GetWindowLong(islandHwnd, GwlExStyle);
        });

        (styles & WsExTopmost).Should().NotBe(0);
        (styles & WsExToolWindow).Should().NotBe(0);
        (styles & WsExNoActivate).Should().NotBe(0);

        var (hostHwnd, islandHwnd, initialForeground) = await host.RunAsync(() => (
            new WindowInteropHelper(harness.HostWindow).Handle,
            harness.IslandWindow.WindowHandle,
            GetForegroundWindow()));

        // Verify FlaUI UIA3 exposes the shell automation element and carousel dot buttons
        using var automation = new UIA3Automation();
        var islandElement = automation.FromHandle(islandHwnd);
        islandElement.Should().NotBeNull();
        islandElement.Name.Should().Be("Shima Dynamic Island");

        await host.RunAsync(() => harness.StateManager.RequestUserExpand());
        await host.PumpAsync();

        var afterExpandForeground = GetForegroundWindow();
        afterExpandForeground.Should().NotBe(islandHwnd);
        if (initialForeground == hostHwnd)
        {
            afterExpandForeground.Should().Be(hostHwnd);
        }

        // Verify UIA finds action-verb labeled widget carousel dots once expanded
        var clockDot = islandElement.FindFirstDescendant(cf => cf.ByAutomationId("WidgetDot_shima.clock"));
        clockDot.Should().NotBeNull();
        clockDot!.Name.Should().Be("Switch to Clock widget");

        // Switch active widget via UIA / WidgetHost and collapse
        await host.RunAsync(() => harness.IslandWindow.WidgetHost.SelectWidget("shima.nowplaying"));
        await host.PumpAsync();
        harness.IslandWindow.WidgetHost.SelectedWidgetId.Should().Be("shima.nowplaying");

        var afterWidgetSwitchForeground = GetForegroundWindow();
        afterWidgetSwitchForeground.Should().NotBe(islandHwnd);

        await host.RunAsync(() => harness.StateManager.RequestUserCollapse());
        await host.PumpAsync();
        harness.StateManager.CurrentState.Should().Be(IslandShellState.Collapsed);
    }

    [Fact]
    public async Task IslandWindow_HidesCompletelyOnFullscreen_AndSummonsViaGlobalHotkey()
    {
        using var host = new StaWpfTestHost();
        await using var harness = await host.RunAsync(() => CreateHarness(host));

        await host.RunAsync(() =>
        {
            harness.HostWindow.Show();
            harness.IslandWindow.Show();
        });
        await host.PumpAsync();

        var islandHwnd = await host.RunAsync(() => harness.IslandWindow.WindowHandle);
        IsWindowVisible(islandHwnd).Should().BeTrue();

        // Enter fullscreen on host monitor -> window completely hidden via SW_HIDE (zero Y=0 hit-box)
        await host.RunAsync(() =>
            harness.FullscreenDetector.FullscreenStateChanged += Raise.Event<EventHandler<FullscreenStateChangedEventArgs>>(
                harness.FullscreenDetector,
                new FullscreenStateChangedEventArgs(harness.PrimaryMonitor.Handle, true)));
        await host.PumpAsync();

        harness.StateManager.CurrentState.Should().Be(IslandShellState.Fullscreen);
        IsWindowVisible(islandHwnd).Should().BeFalse();

        // Normal expand attempt remains suppressed while fullscreen is active
        await host.RunAsync(() => harness.StateManager.RequestUserExpand());
        await host.PumpAsync();
        IsWindowVisible(islandHwnd).Should().BeFalse();

        // Global hotkey summons Expanded cleanly over fullscreen without activating overlay
        await host.RunAsync(() =>
            harness.HotkeyService.HotkeyPressed += Raise.Event<EventHandler>(harness.HotkeyService, EventArgs.Empty));
        await host.PumpAsync();

        harness.StateManager.CurrentState.Should().Be(IslandShellState.Expanded);
        IsWindowVisible(islandHwnd).Should().BeTrue();
        GetForegroundWindow().Should().NotBe(islandHwnd);

        // Toggle hotkey again returns immediately to Fullscreen hard hide
        await host.RunAsync(() =>
            harness.HotkeyService.HotkeyPressed += Raise.Event<EventHandler>(harness.HotkeyService, EventArgs.Empty));
        await host.PumpAsync();

        harness.StateManager.CurrentState.Should().Be(IslandShellState.Fullscreen);
        IsWindowVisible(islandHwnd).Should().BeFalse();
    }

    [Fact]
    public async Task IslandWindow_Pinning_BlocksAutoCollapse_AndRestoresOnRelease()
    {
        using var host = new StaWpfTestHost();
        await using var harness = await host.RunAsync(() => CreateHarness(host));

        await host.RunAsync(() => harness.IslandWindow.Show());
        await host.PumpAsync();

        var islandHwnd = await host.RunAsync(() => harness.IslandWindow.WindowHandle);

        var pin = await host.RunAsync(() =>
            harness.PinController.AcquirePin(PinReason.ColorPickerPreview, PreviewTargetState.Expanded));
        await host.PumpAsync();

        harness.StateManager.CurrentState.Should().Be(IslandShellState.Expanded);
        IsWindowVisible(islandHwnd).Should().BeTrue();

        // Simulate cursor leaving island -> must stay Expanded while Color Picker pin is held
        await host.RunAsync(() => harness.StateManager.RequestUserCollapse());
        await host.PumpAsync();
        harness.StateManager.CurrentState.Should().Be(IslandShellState.Expanded);

        // Release pin and collapse cleanly back to 136x28 resting pill
        await host.RunAsync(() =>
        {
            harness.PinController.ReleasePin(pin);
            harness.StateManager.RequestUserCollapse();
        });
        await host.PumpAsync();

        harness.StateManager.CurrentState.Should().Be(IslandShellState.Collapsed);
        var (width, height) = await host.RunAsync(() => (harness.IslandWindow.Width, harness.IslandWindow.Height));
        width.Should().BeApproximately(136, 0.5);
        height.Should().BeApproximately(28, 0.5);
    }

    [Fact]
    public async Task IslandWindow_CompactPillAndCollapsedOverlay_ApplySymmetricConcaveWallInsets()
    {
        using var host = new StaWpfTestHost();
        await using var harness = await host.RunAsync(() => CreateHarness(host));

        await host.RunAsync(() => harness.IslandWindow.Show());
        await host.PumpAsync();

        var (collapsedPadding, activePadding, activeSpec, activeMargin, collapsedPresenterVis) = await host.RunAsync(() =>
        {
            harness.IslandWindow.SetCollapsedStatusContent(null);
            var collapsedVis = ((FrameworkElement)harness.IslandWindow.FindName("CollapsedOverlayContentPresenter")).Visibility;
            harness.StateManager.SetCompactActive("shima.nowplaying", isActive: true, badgeText: "Playing");
            return (
                (Thickness)harness.IslandWindow.FindResource("IslandCollapsedOverlayPadding"),
                (Thickness)harness.IslandWindow.FindResource("IslandActivePillPadding"),
                ConcaveNotchGeometryBuilder.ActiveSpec,
                ((FrameworkElement)harness.IslandWindow.FindName("ActiveLayer")).Margin,
                collapsedVis);
        });
        await host.PumpAsync();

        collapsedPresenterVis.Should().Be(Visibility.Collapsed);
        collapsedPadding.Left.Should().Be(collapsedPadding.Right);
        (collapsedPadding.Left - ConcaveNotchGeometryBuilder.CollapsedSpec.EarRadiusDip).Should().BeGreaterOrEqualTo(10);

        activePadding.Left.Should().Be(activePadding.Right);
        activeMargin.Should().Be(activePadding);
        (activeMargin.Left - activeSpec.EarRadiusDip).Should().BeGreaterOrEqualTo(14);
        activeMargin.Left.Should().BeGreaterOrEqualTo(activeSpec.EarRadiusDip + activeSpec.BottomRadiusDip);

        var (activeW, activeH) = await host.RunAsync(() =>
            (harness.IslandWindow.ActualWidth, harness.IslandWindow.ActualHeight));
        activeW.Should().BeApproximately(activeSpec.WidthDip, 1.0);
        activeH.Should().BeApproximately(activeSpec.HeightDip, 1.0);
    }

    [Fact]
    public async Task IslandWindow_MediaWithActiveDeveloperAgent_RendersBottomEdgeCompanionBarAcrossModesAndStates()
    {
        using var host = new StaWpfTestHost();
        await using var harness = await host.RunAsync(() => CreateHarness(host, reducedMotion: false));
        await using var compHarness = await CreateMediaAndDeveloperHarnessAsync(harness);

        await host.RunAsync(() => harness.IslandWindow.Show());
        await host.PumpAsync();

        // 1. Media playing alone -> NowPlayingCompactView intact, bottom-edge bar collapsed
        compHarness.EmitMediaPlaying("Midnight City", "M83");
        await host.PumpAsync();

        harness.StateManager.CurrentState.Should().Be(IslandShellState.Active);
        harness.StateManager.CompactActiveWidgetId.Should().Be(NowPlayingWidgetModule.Id);
        harness.StateManager.CompactCompanionWidgetId.Should().BeNull();

        var (mediaOnlyWidth, initialDotVis, initialCompVis) = await host.RunAsync(() =>
        {
            var activePresenter = (ContentPresenter)harness.IslandWindow.FindName("ActiveCustomContentPresenter");
            var nowPlayingView = (NowPlayingCompactView)activePresenter.Content;
            var dot = (FrameworkElement)nowPlayingView.FindName("PlayingAccentDot");
            var compHost = (FrameworkElement)harness.IslandWindow.FindName("ActiveCompanionHost");
            return (nowPlayingView.ActualWidth, dot.Visibility, compHost.Visibility);
        });
        initialDotVis.Should().Be(Visibility.Visible);
        initialCompVis.Should().Be(Visibility.Collapsed);

        // 2. Working -> green slim bar tucked along bottom edge inside pill, Now Playing intact, zero extra text, sweep active
        compHarness.EmitDeveloperSession(AgentStatus.Working, isFatalError: false);
        await Task.Delay(260);
        await host.PumpAsync();

        harness.StateManager.CompactActiveWidgetId.Should().Be(NowPlayingWidgetModule.Id);
        harness.StateManager.CompactCompanionWidgetId.Should().Be(DeveloperWidgetModule.Id);

        var (mediaWithCompWidth, activeDotVis, compVis, compOpacity, compRectInMain, mainSize, compTextCount, isWorkingFill, workingBarValue) =
            await host.RunAsync(() =>
            {
                harness.IslandWindow.UpdateLayout();
                var mainHost = (FrameworkElement)harness.IslandWindow.FindName("MainIslandSurfaceHost");
                var activePresenter = (ContentPresenter)harness.IslandWindow.FindName("ActiveCustomContentPresenter");
                var nowPlayingView = (NowPlayingCompactView)activePresenter.Content;
                var dot = (FrameworkElement)nowPlayingView.FindName("PlayingAccentDot");
                var compHost = (FrameworkElement)harness.IslandWindow.FindName("ActiveCompanionHost");
                var compPresenter = (ContentPresenter)harness.IslandWindow.FindName("ActiveCompanionContentPresenter");
                var compView = (DeveloperCompactCompanionView)compPresenter.Content;
                var bar = (ProgressBar)compView.FindName("CompanionProgressBar");

                var topLeft = compHost.TranslatePoint(new Point(0, 0), mainHost);
                var bottomRight = compHost.TranslatePoint(new Point(compHost.ActualWidth, compHost.ActualHeight), mainHost);
                return (
                    nowPlayingView.ActualWidth,
                    dot.Visibility,
                    compHost.Visibility,
                    compHost.Opacity,
                    new Rect(topLeft, bottomRight),
                    new Size(mainHost.ActualWidth, mainHost.ActualHeight),
                    CountDescendants<TextBlock>(compView),
                    compView.IsWorkingFillActive,
                    bar.Value);
            });

        activeDotVis.Should().Be(Visibility.Visible);
        mediaWithCompWidth.Should().BeApproximately(mediaOnlyWidth, 1.0);
        compVis.Should().Be(Visibility.Visible);
        compOpacity.Should().BeApproximately(1.0, 0.05);
        compRectInMain.Left.Should().BeApproximately(28.0, 1.0);
        compRectInMain.Width.Should().BeApproximately(208.0, 1.0);
        compRectInMain.Bottom.Should().BeLessOrEqualTo(mainSize.Height - 1.5);
        compRectInMain.Bottom.Should().BeGreaterOrEqualTo(mainSize.Height - 5.0);
        compTextCount.Should().Be(0);
        isWorkingFill.Should().BeFalse();
        workingBarValue.Should().Be(0.0);
        compHarness.DeveloperModule.ViewModel.BarVisualState.Should().Be(DeveloperBarVisualState.Working);
        compHarness.DeveloperModule.ViewModel.BarFillBrushKey.Should().Be("AgentStatusWorkingBrush");

        // Switch to Floating Pill mode -> bottom-edge bar stays cleanly inside rounded floating capsule bounds
        await host.RunAsync(() => harness.IslandWindow.ApplyBehaviorPreferences(
            MonitorSelectionMode.Primary, null, false, 350, 600, false,
            IslandStyle.FloatingPill, lockIslandPosition: false, 0.0, null));
        await Task.Delay(260);
        await host.PumpAsync();

        (await host.RunAsync(() =>
        {
            var compHost = (FrameworkElement)harness.IslandWindow.FindName("ActiveCompanionHost");
            return compHost.Visibility;
        })).Should().Be(Visibility.Visible);

        // 3. Expanding hides bar smoothly; collapsing back restores it
        await host.RunAsync(() => harness.StateManager.RequestUserExpand());
        await Task.Delay(240);
        await host.PumpAsync();

        (await host.RunAsync(() => ((FrameworkElement)harness.IslandWindow.FindName("ActiveCompanionHost")).Visibility))
            .Should().Be(Visibility.Collapsed);

        await host.RunAsync(() => harness.StateManager.RequestUserCollapse());
        await Task.Delay(240);
        await host.PumpAsync();

        (await host.RunAsync(() => ((FrameworkElement)harness.IslandWindow.FindName("ActiveCompanionHost")).Visibility))
            .Should().Be(Visibility.Visible);

        // 4. Finished completes smoothly to 100% solid green pill alongside Now Playing until dismissed
        compHarness.EmitDeveloperSession(AgentStatus.Finished, isFatalError: false);
        await Task.Delay(320);
        await host.PumpAsync();

        harness.StateManager.CurrentState.Should().Be(IslandShellState.Active);
        harness.StateManager.CompactActiveWidgetId.Should().Be(NowPlayingWidgetModule.Id);
        harness.StateManager.CompactCompanionWidgetId.Should().Be(DeveloperWidgetModule.Id);
        compHarness.DeveloperModule.ViewModel.BarVisualState.Should().Be(DeveloperBarVisualState.Finished);

        var (finishedVis, finishedDotVis, finishedBarValue, finishedBrushKey, finishedColorHex) = await host.RunAsync(() =>
        {
            var activePresenter = (ContentPresenter)harness.IslandWindow.FindName("ActiveCustomContentPresenter");
            var nowPlayingView = (NowPlayingCompactView)activePresenter.Content;
            var dot = (FrameworkElement)nowPlayingView.FindName("PlayingAccentDot");
            var compHost = (FrameworkElement)harness.IslandWindow.FindName("ActiveCompanionHost");
            var compPresenter = (ContentPresenter)harness.IslandWindow.FindName("ActiveCompanionContentPresenter");
            var compView = (DeveloperCompactCompanionView)compPresenter.Content;
            var bar = (ProgressBar)compView.FindName("CompanionProgressBar");
            var brush = (System.Windows.Media.SolidColorBrush)bar.Foreground;
            return (compHost.Visibility, dot.Visibility, bar.Value, compHarness.DeveloperModule.ViewModel.BarFillBrushKey, brush.Color.ToString());
        });
        finishedVis.Should().Be(Visibility.Visible);
        finishedDotVis.Should().Be(Visibility.Visible);
        finishedBarValue.Should().BeApproximately(100.0, 0.5);
        finishedBrushKey.Should().Be("AgentStatusFinishedBrush");
        finishedColorHex.Should().Be("#FF10B981");

        // Dismissing finished session collapses the bottom bar cleanly
        compHarness.DeveloperModule.ViewModel.DismissSession("opencode:ui-1");
        await Task.Delay(240);
        await host.PumpAsync();

        harness.StateManager.CompactCompanionWidgetId.Should().BeNull();
        compHarness.DeveloperModule.ViewModel.BarVisualState.Should().Be(DeveloperBarVisualState.Idle);

        var (dismissedVis, dismissedContent, dismissedDotVis) = await host.RunAsync(() =>
        {
            var activePresenter = (ContentPresenter)harness.IslandWindow.FindName("ActiveCustomContentPresenter");
            var nowPlayingView = (NowPlayingCompactView)activePresenter.Content;
            var dot = (FrameworkElement)nowPlayingView.FindName("PlayingAccentDot");
            var compHost = (FrameworkElement)harness.IslandWindow.FindName("ActiveCompanionHost");
            var compPresenter = (ContentPresenter)harness.IslandWindow.FindName("ActiveCompanionContentPresenter");
            return (compHost.Visibility, compPresenter.Content, dot.Visibility);
        });
        dismissedVis.Should().Be(Visibility.Collapsed);
        dismissedContent.Should().BeNull();
        dismissedDotVis.Should().Be(Visibility.Visible);

        // 5. NeedsAttention / AwaitingApproval holds static amber bar alongside Now Playing (no fill animation) until Developer viewed
        compHarness.EmitDeveloperSession(AgentStatus.AwaitingApproval, isFatalError: false);
        await Task.Delay(240);
        await host.PumpAsync();

        await host.RunAsync(() => harness.StateManager.ClearNotificationPeek());
        await host.PumpAsync();

        harness.StateManager.CompactActiveWidgetId.Should().Be(NowPlayingWidgetModule.Id);
        harness.StateManager.CompactCompanionWidgetId.Should().Be(DeveloperWidgetModule.Id);
        var (attnVis, attnFill, attnBrushKey, attnColorHex) = await host.RunAsync(() =>
        {
            var compHost = (FrameworkElement)harness.IslandWindow.FindName("ActiveCompanionHost");
            var compPresenter = (ContentPresenter)harness.IslandWindow.FindName("ActiveCompanionContentPresenter");
            var compView = (DeveloperCompactCompanionView)compPresenter.Content;
            var bar = (ProgressBar)compView.FindName("CompanionProgressBar");
            var brush = (System.Windows.Media.SolidColorBrush)bar.Foreground;
            return (compHost.Visibility, compView.IsWorkingFillActive, compHarness.DeveloperModule.ViewModel.BarFillBrushKey, brush.Color.ToString());
        });
        attnVis.Should().Be(Visibility.Visible);
        attnFill.Should().BeFalse();
        attnBrushKey.Should().Be("AgentStatusAttentionBrush");
        attnColorHex.Should().Be("#FFF59E0B");

        // Viewing Developer Activity (ActivateAsync) clears the alert hold immediately
        await compHarness.DeveloperModule.ActivateAsync(WidgetActivationReason.UserSelection);
        await Task.Delay(240);
        await host.PumpAsync();

        harness.StateManager.CompactCompanionWidgetId.Should().BeNull();
        (await host.RunAsync(() => ((FrameworkElement)harness.IslandWindow.FindName("ActiveCompanionHost")).Visibility))
            .Should().Be(Visibility.Collapsed);

        // 6. ErrorFailed holds static red bar alongside Now Playing until fallback timeout expires
        compHarness.EmitDeveloperSession(AgentStatus.NeedsAttention, isFatalError: true);
        await Task.Delay(240);
        await host.PumpAsync();

        var (errVis, errFill, errBrushKey) = await host.RunAsync(() =>
        {
            var compHost = (FrameworkElement)harness.IslandWindow.FindName("ActiveCompanionHost");
            var compPresenter = (ContentPresenter)harness.IslandWindow.FindName("ActiveCompanionContentPresenter");
            var compView = (DeveloperCompactCompanionView)compPresenter.Content;
            return (compHost.Visibility, compView.IsWorkingFillActive, compHarness.DeveloperModule.ViewModel.BarFillBrushKey);
        });
        errVis.Should().Be(Visibility.Visible);
        errFill.Should().BeFalse();
        errBrushKey.Should().Be("AgentStatusErrorBrush");

        compHarness.DeveloperModule.ViewModel.TriggerAlertTimeoutExpiredForTesting();
        await Task.Delay(240);
        await host.PumpAsync();

        harness.StateManager.CompactCompanionWidgetId.Should().BeNull();
        (await host.RunAsync(() => ((FrameworkElement)harness.IslandWindow.FindName("ActiveCompanionHost")).Visibility))
            .Should().Be(Visibility.Collapsed);
    }

    [Fact]
    public async Task IslandWindow_ReducedMotionEnabled_SnapsCompanionOpenAndIdleRevertImmediately()
    {
        using var host = new StaWpfTestHost();
        await using var harness = await host.RunAsync(() => CreateHarness(host, reducedMotion: true));
        await using var compHarness = await CreateMediaAndDeveloperHarnessAsync(harness);

        await host.RunAsync(() => harness.IslandWindow.Show());
        await host.PumpAsync();

        compHarness.EmitMediaPlaying("Starlight", "Muse");
        compHarness.EmitDeveloperSession(AgentStatus.Working, isFatalError: false);
        await host.PumpAsync();

        var (openVis, openOpacity, openDotVis, fillActive, staticBarValue) = await host.RunAsync(() =>
        {
            var activePresenter = (ContentPresenter)harness.IslandWindow.FindName("ActiveCustomContentPresenter");
            var nowPlayingView = (NowPlayingCompactView)activePresenter.Content;
            var dot = (FrameworkElement)nowPlayingView.FindName("PlayingAccentDot");
            var compHost = (FrameworkElement)harness.IslandWindow.FindName("ActiveCompanionHost");
            var compView = (DeveloperCompactCompanionView)((ContentPresenter)harness.IslandWindow.FindName("ActiveCompanionContentPresenter")).Content;
            var bar = (ProgressBar)compView.FindName("CompanionProgressBar");
            return (compHost.Visibility, compHost.Opacity, dot.Visibility, compView.IsWorkingFillActive, bar.Value);
        });

        openVis.Should().Be(Visibility.Visible);
        openOpacity.Should().Be(1.0);
        openDotVis.Should().Be(Visibility.Visible);
        fillActive.Should().BeFalse();
        staticBarValue.Should().Be(0.0);

        // Real numeric progress snaps immediately under Reduced Motion
        compHarness.EmitDeveloperSession(AgentStatus.Working, isFatalError: false, progressRatio: 0.60);
        await host.PumpAsync();

        (await host.RunAsync(() =>
        {
            var compView = (DeveloperCompactCompanionView)((ContentPresenter)harness.IslandWindow.FindName("ActiveCompanionContentPresenter")).Content;
            return ((ProgressBar)compView.FindName("CompanionProgressBar")).Value;
        })).Should().BeApproximately(60.0, 0.5);

        // Finished snaps immediately to 100% solid green pill under Reduced Motion
        compHarness.EmitDeveloperSession(AgentStatus.Finished, isFatalError: false);
        await host.PumpAsync();

        var (finishedVis, finishedFillActive, finishedBarValue) = await host.RunAsync(() =>
        {
            var compHost = (FrameworkElement)harness.IslandWindow.FindName("ActiveCompanionHost");
            var compView = (DeveloperCompactCompanionView)((ContentPresenter)harness.IslandWindow.FindName("ActiveCompanionContentPresenter")).Content;
            var bar = (ProgressBar)compView.FindName("CompanionProgressBar");
            return (compHost.Visibility, compView.IsWorkingFillActive, bar.Value);
        });
        finishedVis.Should().Be(Visibility.Visible);
        finishedFillActive.Should().BeFalse();
        finishedBarValue.Should().Be(100.0);

        // Dismissing finished session collapses immediately in zero duration
        compHarness.DeveloperModule.ViewModel.DismissSession("opencode:ui-1");
        await host.PumpAsync();

        var (closedVis, closedContent, closedDotVis) = await host.RunAsync(() =>
        {
            var activePresenter = (ContentPresenter)harness.IslandWindow.FindName("ActiveCustomContentPresenter");
            var nowPlayingView = (NowPlayingCompactView)activePresenter.Content;
            var dot = (FrameworkElement)nowPlayingView.FindName("PlayingAccentDot");
            var compHost = (FrameworkElement)harness.IslandWindow.FindName("ActiveCompanionHost");
            var compPresenter = (ContentPresenter)harness.IslandWindow.FindName("ActiveCompanionContentPresenter");
            return (compHost.Visibility, compPresenter.Content, dot.Visibility);
        });

        closedVis.Should().Be(Visibility.Collapsed);
        closedContent.Should().BeNull();
        closedDotVis.Should().Be(Visibility.Visible);
    }

    [Fact]
    public async Task DeveloperCompactCompanionView_WorkingFillsSmoothlyCompletesOnFinishResetsOnRestartAndHonorsReducedMotion()
    {
        using var host = new StaWpfTestHost();
        await using var harness = await host.RunAsync(() => CreateHarness(host, reducedMotion: false));
        await using var compHarness = await CreateMediaAndDeveloperHarnessAsync(harness);

        await host.RunAsync(() => harness.IslandWindow.Show());
        await host.PumpAsync();

        compHarness.EmitMediaPlaying("Starlight", "Muse");
        compHarness.EmitDeveloperSession(AgentStatus.Working, isFatalError: false);
        await Task.Delay(220);
        await host.PumpAsync();

        // Running with no reported progress stays strictly at 0% (no sweep, no fake fill)
        var (workingFill, initialBarValue) = await host.RunAsync(() =>
        {
            var compView = (DeveloperCompactCompanionView)((ContentPresenter)harness.IslandWindow.FindName("ActiveCompanionContentPresenter")).Content;
            var bar = (ProgressBar)compView.FindName("CompanionProgressBar");
            return (compView.IsWorkingFillActive, bar.Value);
        });

        workingFill.Should().BeFalse();
        initialBarValue.Should().Be(0.0);

        await Task.Delay(200);
        await host.PumpAsync();

        (await host.RunAsync(() =>
        {
            var compView = (DeveloperCompactCompanionView)((ContentPresenter)harness.IslandWindow.FindName("ActiveCompanionContentPresenter")).Content;
            return ((ProgressBar)compView.FindName("CompanionProgressBar")).Value;
        })).Should().Be(0.0);

        // Real progress updates (0.25 -> 0.75) animate accurately along track
        compHarness.EmitDeveloperSession(AgentStatus.Working, isFatalError: false, progressRatio: 0.25);
        await Task.Delay(280);
        await host.PumpAsync();

        (await host.RunAsync(() =>
        {
            var compView = (DeveloperCompactCompanionView)((ContentPresenter)harness.IslandWindow.FindName("ActiveCompanionContentPresenter")).Content;
            return ((ProgressBar)compView.FindName("CompanionProgressBar")).Value;
        })).Should().BeApproximately(25.0, 2.0);

        compHarness.EmitDeveloperSession(AgentStatus.Working, isFatalError: false, progressRatio: 0.75);
        await Task.Delay(280);
        await host.PumpAsync();

        (await host.RunAsync(() =>
        {
            var compView = (DeveloperCompactCompanionView)((ContentPresenter)harness.IslandWindow.FindName("ActiveCompanionContentPresenter")).Content;
            return ((ProgressBar)compView.FindName("CompanionProgressBar")).Value;
        })).Should().BeApproximately(75.0, 2.0);

        // Toggle Reduced Motion on while Working -> holds real reported % with zero animation
        await host.RunAsync(() =>
        {
            var compView = (DeveloperCompactCompanionView)((ContentPresenter)harness.IslandWindow.FindName("ActiveCompanionContentPresenter")).Content;
            compView.SetReducedMotion(true);
        });
        await host.PumpAsync();

        var (rmFill, rmBarValue) = await host.RunAsync(() =>
        {
            var compView = (DeveloperCompactCompanionView)((ContentPresenter)harness.IslandWindow.FindName("ActiveCompanionContentPresenter")).Content;
            var bar = (ProgressBar)compView.FindName("CompanionProgressBar");
            return (compView.IsWorkingFillActive, bar.Value);
        });

        rmFill.Should().BeFalse();
        rmBarValue.Should().BeApproximately(75.0, 0.5);

        // Toggle Reduced Motion off and finish task -> completes to 100% solid green pill & arms 10s hold
        await host.RunAsync(() =>
        {
            var compView = (DeveloperCompactCompanionView)((ContentPresenter)harness.IslandWindow.FindName("ActiveCompanionContentPresenter")).Content;
            compView.SetReducedMotion(false);
        });
        compHarness.EmitDeveloperSession(AgentStatus.Finished, isFatalError: false);
        await Task.Delay(320);
        await host.PumpAsync();

        var finishedBarValue = await host.RunAsync(() =>
        {
            var compView = (DeveloperCompactCompanionView)((ContentPresenter)harness.IslandWindow.FindName("ActiveCompanionContentPresenter")).Content;
            return ((ProgressBar)compView.FindName("CompanionProgressBar")).Value;
        });
        finishedBarValue.Should().BeApproximately(100.0, 0.5);
        compHarness.DeveloperModule.ViewModel.BarVisualState.Should().Be(DeveloperBarVisualState.Finished);

        // Starting a new task during 10s Finished hold cancels timer and resets cleanly to 0%
        compHarness.EmitDeveloperSession(AgentStatus.Working, isFatalError: false);
        await Task.Delay(180);
        await host.PumpAsync();

        var (restartedFill, restartedValue) = await host.RunAsync(() =>
        {
            var compView = (DeveloperCompactCompanionView)((ContentPresenter)harness.IslandWindow.FindName("ActiveCompanionContentPresenter")).Content;
            var bar = (ProgressBar)compView.FindName("CompanionProgressBar");
            return (compView.IsWorkingFillActive, bar.Value);
        });
        restartedFill.Should().BeFalse();
        restartedValue.Should().Be(0.0);

        // Finish again and trigger 10s hold expiry -> auto-hides companion bar cleanly
        compHarness.EmitDeveloperSession(AgentStatus.Finished, isFatalError: false);
        await Task.Delay(320);
        await host.PumpAsync();

        (await host.RunAsync(() => ((FrameworkElement)harness.IslandWindow.FindName("ActiveCompanionHost")).Visibility))
            .Should().Be(Visibility.Visible);

        compHarness.DeveloperModule.ViewModel.TriggerFinishedHoldExpiredForTesting();
        await Task.Delay(240);
        await host.PumpAsync();

        (await host.RunAsync(() => ((FrameworkElement)harness.IslandWindow.FindName("ActiveCompanionHost")).Visibility))
            .Should().Be(Visibility.Collapsed);
    }

    [Fact]
    public async Task IslandWindow_IdleCollapsedStatusBar_HoldsFinishedGreenUntilDismissedAcrossModesAndEdges()
    {
        using var host = new StaWpfTestHost();
        await using var harness = await host.RunAsync(() => CreateHarness(host, reducedMotion: false));
        await using var compHarness = await CreateMediaAndDeveloperHarnessAsync(harness);

        await host.RunAsync(() => harness.IslandWindow.Show());
        await host.PumpAsync();

        // Finish a session with no media active -> island stays Collapsed and shows 100% solid green pill in CollapsedOverlayContentPresenter
        compHarness.EmitDeveloperSession(AgentStatus.Finished, isFatalError: false);
        await host.PumpAsync();

        harness.StateManager.CurrentState.Should().Be(IslandShellState.Collapsed);
        compHarness.DeveloperModule.ViewModel.BarVisualState.Should().Be(DeveloperBarVisualState.Finished);
        compHarness.DeveloperModule.ViewModel.FinishedPhase.Should().Be(FinishedHoldPhase.Steady);

        var (collapsedVis, barVal, brushHex, rectInMain, mainSize) = await host.RunAsync(() =>
        {
            harness.IslandWindow.UpdateLayout();
            var mainHost = (FrameworkElement)harness.IslandWindow.FindName("MainIslandSurfaceHost");
            var presenter = (ContentPresenter)harness.IslandWindow.FindName("CollapsedOverlayContentPresenter");
            var barView = (DeveloperCollapsedBarView)presenter.Content;
            var bar = (ProgressBar)barView.FindName("CollapsedProgressBar");
            var brush = (System.Windows.Media.SolidColorBrush)bar.Foreground;
            var topLeft = presenter.TranslatePoint(new Point(0, 0), mainHost);
            var bottomRight = presenter.TranslatePoint(new Point(presenter.ActualWidth, presenter.ActualHeight), mainHost);
            return (presenter.Visibility, bar.Value, brush.Color.ToString(), new Rect(topLeft, bottomRight), new Size(mainHost.ActualWidth, mainHost.ActualHeight));
        });

        collapsedVis.Should().Be(Visibility.Visible);
        barVal.Should().Be(100.0);
        brushHex.Should().Be("#FF10B981");
        rectInMain.Left.Should().BeApproximately(24.0, 1.0);
        rectInMain.Width.Should().BeApproximately(mainSize.Width - 48.0, 1.0);
        rectInMain.Bottom.Should().BeLessOrEqualTo(mainSize.Height - 5.0);

        // Last 3 seconds -> Blinking activates smoothly on collapsed pill
        compHarness.FinishedTimer.Fire();
        await Task.Delay(240);
        await host.PumpAsync();

        var (blinkActive, blinkOpacity) = await host.RunAsync(() =>
        {
            var presenter = (ContentPresenter)harness.IslandWindow.FindName("CollapsedOverlayContentPresenter");
            var barView = (DeveloperCollapsedBarView)presenter.Content;
            var bar = (ProgressBar)barView.FindName("CollapsedProgressBar");
            return (barView.IsFinishedBlinkActive, bar.Opacity);
        });
        blinkActive.Should().BeTrue();
        blinkOpacity.Should().BeLessThan(1.0);

        // Verify alignment & vertical center-collapse (ScaleY -> 0) under AuroraGlow + Glassmorphism + EdgeDock Left
        await host.RunAsync(() => harness.IslandWindow.ApplyBehaviorPreferences(
            MonitorSelectionMode.Primary, null, false, 350, 600, false,
            IslandStyle.EdgeDock, lockIslandPosition: false, 0.0, null,
            ScreenEdge.Left, SurfaceStyle.Glassmorphism, IslandBorderStyle.AuroraGlow));
        await Task.Delay(80);
        await host.PumpAsync();

        compHarness.FinishedTimer.Fire(); // -> Collapsing (240ms)
        await Task.Delay(90);
        await host.PumpAsync();

        var (verticalCollapseActive, verticalOrigin, verticalScaleY, verticalScaleX) = await host.RunAsync(() =>
        {
            var presenter = (ContentPresenter)harness.IslandWindow.FindName("CollapsedOverlayContentPresenter");
            var barView = (DeveloperCollapsedBarView)presenter.Content;
            var bar = (ProgressBar)barView.FindName("CollapsedProgressBar");
            var st = (System.Windows.Media.ScaleTransform)bar.RenderTransform;
            return (barView.IsFinishedCollapsingActive, bar.RenderTransformOrigin, st.ScaleY, st.ScaleX);
        });
        verticalCollapseActive.Should().BeTrue();
        verticalOrigin.Should().Be(new Point(0.5, 0.5));
        verticalScaleY.Should().BeLessThan(1.0);
        verticalScaleX.Should().Be(1.0);

        // Dismiss via × mid-collapse cancels animations cleanly & resets transforms
        compHarness.DeveloperModule.ViewModel.DismissSession("opencode:ui-1");
        await host.PumpAsync();

        var (afterDismissVis, afterDismissContent) = await host.RunAsync(() =>
        {
            var presenter = (ContentPresenter)harness.IslandWindow.FindName("CollapsedOverlayContentPresenter");
            return (presenter.Visibility, presenter.Content);
        });
        afterDismissVis.Should().Be(Visibility.Collapsed);
        afterDismissContent.Should().BeNull();

        // Top Docked horizontal center-collapse (ScaleX -> 0) -> hides & resets cleanly for next task
        await host.RunAsync(() => harness.IslandWindow.ApplyBehaviorPreferences(
            MonitorSelectionMode.Primary, null, false, 350, 600, false,
            IslandStyle.DockedNotch, lockIslandPosition: false, 0.0, null,
            ScreenEdge.Top, SurfaceStyle.SolidDark, IslandBorderStyle.Classic));
        await host.PumpAsync();

        compHarness.EmitDeveloperSession(AgentStatus.Finished, isFatalError: false);
        await host.PumpAsync();
        compHarness.FinishedTimer.Fire(); // Steady -> Blinking
        compHarness.FinishedTimer.Fire(); // Blinking -> Collapsing
        await Task.Delay(90);
        await host.PumpAsync();

        var (horizCollapseActive, horizOrigin, horizScaleX) = await host.RunAsync(() =>
        {
            var presenter = (ContentPresenter)harness.IslandWindow.FindName("CollapsedOverlayContentPresenter");
            var barView = (DeveloperCollapsedBarView)presenter.Content;
            var bar = (ProgressBar)barView.FindName("CollapsedProgressBar");
            var st = (System.Windows.Media.ScaleTransform)bar.RenderTransform;
            return (barView.IsFinishedCollapsingActive, bar.RenderTransformOrigin, st.ScaleX);
        });
        horizCollapseActive.Should().BeTrue();
        horizOrigin.Should().Be(new Point(0.5, 0.5));
        horizScaleX.Should().BeLessThan(1.0);

        // Wait for 240ms collapse completion and fire collapse timer -> hidden & ready for new task at 0%
        await Task.Delay(220);
        compHarness.FinishedTimer.Fire();
        await host.PumpAsync();

        (await host.RunAsync(() => ((FrameworkElement)harness.IslandWindow.FindName("CollapsedOverlayContentPresenter")).Visibility))
            .Should().Be(Visibility.Collapsed);

        compHarness.EmitDeveloperSession(AgentStatus.Working, isFatalError: false);
        await host.PumpAsync();

        var (nextShellState, activeDevVis, nextVal, nextOpacity, nextScaleX, nextScaleY, nextOrigin, collapsedBarVal, collapsedScaleX, collapsedOpacity) = await host.RunAsync(() =>
        {
            var activePresenter = (ContentPresenter)harness.IslandWindow.FindName("ActiveCustomContentPresenter");
            var compactDevView = (DeveloperCompactView)activePresenter.Content;
            var compactBar = (ProgressBar)compactDevView.FindName("CompactProgressBar");
            var compactTransform = (System.Windows.Media.ScaleTransform)compactBar.RenderTransform;

            var collapsedPresenter = (ContentPresenter)harness.IslandWindow.FindName("CollapsedOverlayContentPresenter");
            var barView = (DeveloperCollapsedBarView)collapsedPresenter.Content;
            var collapsedBar = (ProgressBar)barView.FindName("CollapsedProgressBar");
            var collapsedTransform = (System.Windows.Media.ScaleTransform)collapsedBar.RenderTransform;
            return (
                harness.StateManager.CurrentState,
                compactBar.Visibility,
                compactBar.Value,
                compactBar.Opacity,
                compactTransform.ScaleX,
                compactTransform.ScaleY,
                compactBar.RenderTransformOrigin,
                collapsedBar.Value,
                collapsedTransform.ScaleX,
                collapsedBar.Opacity);
        });
        nextShellState.Should().Be(IslandShellState.Active);
        activeDevVis.Should().Be(Visibility.Visible);
        nextVal.Should().Be(0.0);
        nextOpacity.Should().Be(1.0);
        nextScaleX.Should().Be(1.0);
        nextScaleY.Should().Be(1.0);
        nextOrigin.Should().Be(new Point(0, 0));
        collapsedBarVal.Should().Be(0.0);
        collapsedScaleX.Should().Be(1.0);
        collapsedOpacity.Should().Be(1.0);
    }

    [Fact]
    public async Task DeveloperCompanionBar_ReducedMotion_SkipsBlinkAndCenterCollapseAndHidesImmediatelyAtTimeout()
    {
        using var host = new StaWpfTestHost();
        await using var harness = await host.RunAsync(() => CreateHarness(host, reducedMotion: true));
        await using var compHarness = await CreateMediaAndDeveloperHarnessAsync(harness);

        await host.RunAsync(() => harness.IslandWindow.Show());
        await host.PumpAsync();

        compHarness.EmitMediaPlaying("Starlight", "Muse");
        compHarness.EmitDeveloperSession(AgentStatus.Finished, isFatalError: false);
        await host.PumpAsync();

        // Advance from 0..7s steady into 7..10s window: blink must NOT animate under Reduced Motion
        compHarness.FinishedTimer.Fire();
        await Task.Delay(120);
        await host.PumpAsync();

        var (rmBlinkActive, rmOpacity, rmCollapseActive, rmScaleX) = await host.RunAsync(() =>
        {
            var compView = (DeveloperCompactCompanionView)((ContentPresenter)harness.IslandWindow.FindName("ActiveCompanionContentPresenter")).Content;
            var bar = (ProgressBar)compView.FindName("CompanionProgressBar");
            var st = (System.Windows.Media.ScaleTransform)bar.RenderTransform;
            return (compView.IsFinishedBlinkActive, bar.Opacity, compView.IsFinishedCollapsingActive, st.ScaleX);
        });
        rmBlinkActive.Should().BeFalse();
        rmOpacity.Should().Be(1.0);
        rmCollapseActive.Should().BeFalse();
        rmScaleX.Should().Be(1.0);

        // At 10s timeout -> skips Collapsing phase and hides immediately
        compHarness.FinishedTimer.Fire();
        await host.PumpAsync();

        compHarness.DeveloperModule.ViewModel.BarVisualState.Should().Be(DeveloperBarVisualState.Idle);
        compHarness.DeveloperModule.ViewModel.FinishedPhase.Should().Be(FinishedHoldPhase.None);
        (await host.RunAsync(() => ((FrameworkElement)harness.IslandWindow.FindName("ActiveCompanionHost")).Visibility))
            .Should().Be(Visibility.Collapsed);
    }

    [Fact]
    public async Task DeveloperCompanionBar_MidBlinkRestartAndMidCollapseRestart_CancelAnimationsCleanlyAndResetToZero()
    {
        using var host = new StaWpfTestHost();
        await using var harness = await host.RunAsync(() => CreateHarness(host, reducedMotion: false));
        await using var compHarness = await CreateMediaAndDeveloperHarnessAsync(harness);

        await host.RunAsync(() => harness.IslandWindow.Show());
        await host.PumpAsync();

        compHarness.EmitMediaPlaying("Starlight", "Muse");
        compHarness.EmitDeveloperSession(AgentStatus.Finished, isFatalError: false);
        await host.PumpAsync();

        // Start a new task mid-blink -> cancels blink animation & resets to 0%
        compHarness.FinishedTimer.Fire(); // Steady -> Blinking
        await Task.Delay(180);
        await host.PumpAsync();

        (await host.RunAsync(() =>
        {
            var compView = (DeveloperCompactCompanionView)((ContentPresenter)harness.IslandWindow.FindName("ActiveCompanionContentPresenter")).Content;
            return compView.IsFinishedBlinkActive;
        })).Should().BeTrue();

        compHarness.EmitDeveloperSession(AgentStatus.Working, isFatalError: false);
        await host.PumpAsync();

        var (midBlinkWorkingVal, midBlinkFlag, midBlinkOpacity) = await host.RunAsync(() =>
        {
            var compView = (DeveloperCompactCompanionView)((ContentPresenter)harness.IslandWindow.FindName("ActiveCompanionContentPresenter")).Content;
            var bar = (ProgressBar)compView.FindName("CompanionProgressBar");
            return (bar.Value, compView.IsFinishedBlinkActive, bar.Opacity);
        });
        midBlinkFlag.Should().BeFalse();
        midBlinkOpacity.Should().Be(1.0);
        midBlinkWorkingVal.Should().Be(0.0);
        compHarness.FinishedTimer.IsPending.Should().BeFalse();

        // Finish again -> advance to Collapsing -> start new task mid-collapse -> cancels collapse & resets transforms + 0%
        compHarness.EmitDeveloperSession(AgentStatus.Finished, isFatalError: false);
        await host.PumpAsync();
        compHarness.FinishedTimer.Fire(); // -> Blinking
        compHarness.FinishedTimer.Fire(); // -> Collapsing
        await Task.Delay(80);
        await host.PumpAsync();

        (await host.RunAsync(() =>
        {
            var compView = (DeveloperCompactCompanionView)((ContentPresenter)harness.IslandWindow.FindName("ActiveCompanionContentPresenter")).Content;
            return compView.IsFinishedCollapsingActive;
        })).Should().BeTrue();

        compHarness.EmitDeveloperSession(AgentStatus.Working, isFatalError: false);
        await host.PumpAsync();

        var (postResetVal, postCollapseFlag, postOpacity, postScaleX, postScaleY, postOrigin) = await host.RunAsync(() =>
        {
            var compView = (DeveloperCompactCompanionView)((ContentPresenter)harness.IslandWindow.FindName("ActiveCompanionContentPresenter")).Content;
            var bar = (ProgressBar)compView.FindName("CompanionProgressBar");
            var st = (System.Windows.Media.ScaleTransform)bar.RenderTransform;
            return (bar.Value, compView.IsFinishedCollapsingActive, bar.Opacity, st.ScaleX, st.ScaleY, bar.RenderTransformOrigin);
        });
        postCollapseFlag.Should().BeFalse();
        postOpacity.Should().Be(1.0);
        postScaleX.Should().Be(1.0);
        postScaleY.Should().Be(1.0);
        postOrigin.Should().Be(new Point(0, 0));
        postResetVal.Should().Be(0.0);
        compHarness.FinishedTimer.IsPending.Should().BeFalse();
    }

    [Fact]
    public async Task IslandWindow_StyleSwitchHoverLiftAndSettings_MorphsSmoothlyAndSnapsUnderReducedMotion()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "shima-style-ui-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);

        try
        {
            using var host = new StaWpfTestHost();
            var reducedMotion = false;
            await using var harness = await host.RunAsync(() =>
            {
                var h = CreateHarness(host, reducedMotion: false);
                h.PowerMonitor.IsReducedMotionEnabled.Returns(_ => reducedMotion);
                return h;
            });

            var prefsStore = new AppPreferencesStore(new AtomicConfigStore<AppPreferences>(tempDir));
            var prefsService = new AppPreferencesService(prefsStore, new DpapiSecretStore());
            await prefsService.InitializeAsync();

            var settingsWindow = await host.RunAsync(() =>
            {
                prefsService.PreferencesChanged += (_, updated) => harness.IslandWindow.Dispatcher.BeginInvoke(() =>
                    harness.IslandWindow.ApplyBehaviorPreferences(
                        updated.MonitorSelectionMode,
                        updated.SpecificMonitorDeviceId,
                        updated.ExpandOnHover,
                        updated.HoverExpandDelayMs,
                        updated.AutoCollapseDelayMs,
                        updated.FullscreenBreakthroughAlerts,
                        updated.IslandStyle,
                        updated.LockIslandPosition,
                        updated.IslandOffsetXDip,
                        updated.IslandFloatingTopOffsetDip,
                        updated.DockEdge,
                        updated.SurfaceStyle));

                var colorService = new ColorProcessingService();
                var appearanceRepo = new AtomicAppearanceConfigRepository(new AtomicConfigStore<AppearanceConfiguration>(tempDir));
                var presetRepo = new AtomicPresetCatalogRepository(new AtomicConfigStore<PresetCatalog>(tempDir));
                var presets = new PresetManager(presetRepo, colorService);
                var themeManager = new AppearanceManager(appearanceRepo, presets, colorService, harness.PinController);
                var sw = new SettingsWindow(
                    themeManager,
                    presets,
                    colorService,
                    prefsService,
                    new DiagnosticLogService(Path.Combine(tempDir, "logs")));

                harness.IslandWindow.Show();
                sw.Show();
                return sw;
            });
            await host.PumpAsync();

            try
            {
                // Initial Docked Notch: Y flush with WorkArea.Top, floatingProgress = 0, no shadow
                var initialVisual = await host.RunAsync(() => (
                    harness.IslandWindow.CurrentIslandStyle,
                    harness.IslandWindow.CurrentFloatingProgress,
                    harness.IslandWindow.CurrentShadowOpacity,
                    harness.IslandWindow.CurrentVisualBoundsDip));
                initialVisual.CurrentIslandStyle.Should().Be(IslandStyle.DockedNotch);
                initialVisual.CurrentFloatingProgress.Should().Be(0.0);
                initialVisual.CurrentShadowOpacity.Should().Be(0.0);
                initialVisual.CurrentVisualBoundsDip.Top.Should().BeApproximately(
                    IslandPositionMath.GetEffectiveWorkArea(harness.PrimaryMonitor).Top / harness.PrimaryMonitor.DpiScale,
                    0.5);

                // Toggle to Floating Pill via Settings ComboBox -> live morph completes cleanly
                await host.RunAsync(() =>
                {
                    var styleCombo = (ComboBox)settingsWindow.FindName("IslandStyleCombo");
                    styleCombo.SelectedIndex = 1; // FloatingPill
                });
                await Task.Delay(320);
                await host.PumpAsync();

                prefsService.Current.IslandStyle.Should().Be(IslandStyle.FloatingPill);
                var floatingVisual = await host.RunAsync(() => (
                    harness.IslandWindow.CurrentIslandStyle,
                    harness.IslandWindow.CurrentFloatingProgress,
                    harness.IslandWindow.CurrentShadowOpacity,
                    harness.IslandWindow.CurrentVisualBoundsDip,
                    (System.Windows.Shapes.Path)harness.IslandWindow.FindName("NotchSurfacePath")));

                floatingVisual.CurrentIslandStyle.Should().Be(IslandStyle.FloatingPill);
                floatingVisual.CurrentFloatingProgress.Should().BeApproximately(1.0, 0.01);
                floatingVisual.CurrentShadowOpacity.Should().BeGreaterThan(0.25);
                var workTopDip = IslandPositionMath.GetEffectiveWorkArea(harness.PrimaryMonitor).Top / harness.PrimaryMonitor.DpiScale;
                floatingVisual.CurrentVisualBoundsDip.Top.Should().BeApproximately(
                    workTopDip + IslandPositionMath.DefaultFloatingTopMarginDip,
                    0.5);
                floatingVisual.CurrentVisualBoundsDip.Width.Should().BeApproximately(
                    ConcaveNotchGeometryBuilder.CollapsedSpec.WidthDip - 2 * ConcaveNotchGeometryBuilder.CollapsedSpec.EarRadiusDip,
                    0.5);

                // Verify Floating hover lift elevates on pointer enter and settles on leave
                await host.RunAsync(() => harness.IslandWindow.SetHoveringForTesting(true));
                await Task.Delay(220);
                await host.PumpAsync();

                var hoveredLift = await host.RunAsync(() => (
                    harness.IslandWindow.CurrentLiftScale,
                    harness.IslandWindow.CurrentShadowOpacity));
                hoveredLift.CurrentLiftScale.Should().BeApproximately(1.02, 0.005);
                hoveredLift.CurrentShadowOpacity.Should().BeApproximately(0.44, 0.02);

                await host.RunAsync(() => harness.IslandWindow.SetHoveringForTesting(false));
                await Task.Delay(220);
                await host.PumpAsync();

                (await host.RunAsync(() => harness.IslandWindow.CurrentLiftScale)).Should().BeApproximately(1.0, 0.005);

                // Toggle Lock Position & click Reset Position inside Settings
                await host.RunAsync(() =>
                {
                    var lockCheck = (CheckBox)settingsWindow.FindName("LockIslandPositionCheck");
                    lockCheck.IsChecked = true;
                });
                var lockDeadline = DateTime.UtcNow + TimeSpan.FromSeconds(3);
                while (!prefsService.Current.LockIslandPosition && DateTime.UtcNow < lockDeadline)
                {
                    await Task.Delay(15);
                }
                prefsService.Current.LockIslandPosition.Should().BeTrue();

                // Interrupted morph: Floating -> Docked, then immediately back to Floating mid-flight (0 stuck state)
                await host.RunAsync(() =>
                {
                    var styleCombo = (ComboBox)settingsWindow.FindName("IslandStyleCombo");
                    styleCombo.SelectedIndex = 0; // Docked
                });
                await Task.Delay(60);
                await host.PumpAsync();
                await host.RunAsync(() =>
                {
                    var styleCombo = (ComboBox)settingsWindow.FindName("IslandStyleCombo");
                    styleCombo.SelectedIndex = 1; // Flip back mid-flight
                });
                await Task.Delay(320);
                await host.PumpAsync();

                (await host.RunAsync(() => (
                    harness.IslandWindow.CurrentFloatingProgress,
                    harness.IslandWindow.IsMotionAnimationActive))).Should().Be((1.0, false));

                // Under Reduced Motion, switching Docked <-> Floating snaps immediately with zero transition timer
                reducedMotion = true;
                await host.RunAsync(() =>
                {
                    var styleCombo = (ComboBox)settingsWindow.FindName("IslandStyleCombo");
                    styleCombo.SelectedIndex = 0;
                });
                var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(3);
                while (prefsService.Current.IslandStyle != IslandStyle.DockedNotch && DateTime.UtcNow < deadline)
                {
                    await Task.Delay(15);
                }
                await host.PumpAsync();

                var snappedDocked = await host.RunAsync(() => (
                    harness.IslandWindow.CurrentFloatingProgress,
                    harness.IslandWindow.CurrentShadowOpacity,
                    harness.IslandWindow.IsMotionAnimationActive));
                snappedDocked.CurrentFloatingProgress.Should().Be(0.0);
                snappedDocked.CurrentShadowOpacity.Should().Be(0.0);
                snappedDocked.IsMotionAnimationActive.Should().BeFalse();

                // Direct ApplyBehaviorPreferences also snaps synchronously in 0ms under Reduced Motion
                await host.RunAsync(() =>
                {
                    harness.IslandWindow.ApplyBehaviorPreferences(
                        MonitorSelectionMode.Primary, null, false, 350, 600, false,
                        IslandStyle.FloatingPill, lockIslandPosition: false, 0.0, null);
                    harness.IslandWindow.CurrentFloatingProgress.Should().Be(1.0);
                    harness.IslandWindow.IsMotionAnimationActive.Should().BeFalse();
                });
            }
            finally
            {
                await host.RunAsync(() => settingsWindow.Close());
            }
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                TryDeleteDirectoryWithRetry(tempDir);
            }
        }
    }

    [Fact]
    public async Task IslandWindow_DragClampingMagneticSnapLockAndReset_OperatesCleanlyAcrossModes()
    {
        using var host = new StaWpfTestHost();
        await using var harness = await host.RunAsync(() => CreateHarness(host, reducedMotion: false));

        var committedEvents = new List<IslandPositionCommittedEventArgs>();
        await host.RunAsync(() =>
        {
            harness.IslandWindow.PositionCommitted += (_, pos) => committedEvents.Add(pos);
            harness.IslandWindow.Show();
        });
        await host.PumpAsync();

        // 1. Sub-threshold gesture (< 5 DIP) does NOT move or commit position
        await host.RunAsync(() => harness.IslandWindow.SimulateDragGestureForTesting(3.0, 2.0));
        await host.PumpAsync();
        committedEvents.Should().BeEmpty();

        // 2. Docked Notch drag pulls down past threshold to detach into Floating Pill
        await host.RunAsync(() => harness.IslandWindow.SimulateDragGestureForTesting(140.0, 250.0));
        await Task.Delay(250);
        await host.PumpAsync();

        committedEvents.Should().ContainSingle();
        committedEvents[^1].OffsetXDip.Should().BeApproximately(140.0, 1.0);
        committedEvents[^1].FloatingTopOffsetDip.Should().NotBeNull();
        committedEvents[^1].NewStyle.Should().Be(IslandStyle.FloatingPill);

        // 3. Drop within 16 DIP of center snaps magnetically back to 0.0 with ease-out glide
        await host.RunAsync(() => harness.IslandWindow.SimulateDragGestureForTesting(-130.0, 0.0)); // lands at +10 DIP <= 16
        await Task.Delay(260);
        await host.PumpAsync();
        committedEvents.Should().HaveCount(2);
        committedEvents[^1].OffsetXDip.Should().Be(0.0);

        // 4. Floating Pill allows free X/Y drag inside work area, Lock prevents drag, ResetPosition glides to center
        await host.RunAsync(() => harness.IslandWindow.ApplyBehaviorPreferences(
            MonitorSelectionMode.Primary, null, false, 350, 600, false,
            IslandStyle.FloatingPill, lockIslandPosition: false, 0.0, null));
        await Task.Delay(300);
        await host.PumpAsync();

        await host.RunAsync(() => harness.IslandWindow.SimulateDragGestureForTesting(180.0, 140.0));
        await Task.Delay(260);
        await host.PumpAsync();

        committedEvents.Should().HaveCount(3);
        committedEvents[^1].OffsetXDip.Should().BeApproximately(180.0, 1.0);
        committedEvents[^1].FloatingTopOffsetDip.Should().BeApproximately(IslandPositionMath.DefaultFloatingTopMarginDip + 140.0, 1.0);

        // Lock position ignores subsequent drags
        await host.RunAsync(() => harness.IslandWindow.ApplyBehaviorPreferences(
            MonitorSelectionMode.Primary, null, false, 350, 600, false,
            IslandStyle.FloatingPill, lockIslandPosition: true, committedEvents[^1].OffsetXDip, committedEvents[^1].FloatingTopOffsetDip));
        await host.PumpAsync();
        var countBeforeLocked = committedEvents.Count;
        await host.RunAsync(() => harness.IslandWindow.SimulateDragGestureForTesting(-120.0, -80.0));
        await host.PumpAsync();
        committedEvents.Count.Should().Be(countBeforeLocked);

        // ResetPosition glides cleanly back to default top-center (0, null) and emits exactly once
        await host.RunAsync(() => harness.IslandWindow.ResetPosition());
        await Task.Delay(260);
        await host.PumpAsync();
        committedEvents.Should().HaveCount(4);
        committedEvents[^1].Should().Be(new IslandPositionCommittedEventArgs(0.0, null));

        // 5. Capture-loss release re-entrancy commits PositionCommitted strictly once
        await host.RunAsync(() =>
        {
            harness.IslandWindow.ApplyBehaviorPreferences(
                MonitorSelectionMode.Primary, null, false, 350, 600, false,
                IslandStyle.FloatingPill, lockIslandPosition: false, 0.0, null);
        });
        await Task.Delay(200);
        await host.PumpAsync();
        var countBeforeReentryCheck = committedEvents.Count;
        await host.RunAsync(() =>
        {
            harness.IslandWindow.SimulateDragGestureForTesting(60.0, 40.0, completeDrop: false);
            harness.IslandWindow.CaptureMouse();
            harness.IslandWindow.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left)
            {
                RoutedEvent = UIElement.PreviewMouseLeftButtonUpEvent
            });
        });
        await Task.Delay(240);
        await host.PumpAsync();
        committedEvents.Should().HaveCount(countBeforeReentryCheck + 1);
        committedEvents[^1].OffsetXDip.Should().BeApproximately(60.0, 1.0);
        committedEvents[^1].FloatingTopOffsetDip.Should().BeApproximately(IslandPositionMath.DefaultFloatingTopMarginDip + 40.0, 1.0);

        // 6. Edge/bottom parked Floating Pill expands into safe bounds without clipping off-screen
        await host.RunAsync(() => harness.IslandWindow.SimulateDragGestureForTesting(5000.0, 5000.0));
        await Task.Delay(260);
        await host.PumpAsync();

        await host.RunAsync(() => harness.StateManager.RequestUserExpand());
        await Task.Delay(300);
        await host.PumpAsync();

        var workArea = IslandPositionMath.GetEffectiveWorkArea(harness.PrimaryMonitor);
        var scale = IslandPositionMath.GetEffectiveDpiScale(harness.PrimaryMonitor.DpiScale);
        var expandedRect = await host.RunAsync(() => harness.IslandWindow.CurrentVisualBoundsDip);
        (expandedRect.Left * scale).Should().BeGreaterOrEqualTo(workArea.Left - 1.0);
        (expandedRect.Right * scale).Should().BeLessOrEqualTo(workArea.Right + 1.0);
        (expandedRect.Top * scale).Should().BeGreaterOrEqualTo(workArea.Top - 1.0);
        (expandedRect.Bottom * scale).Should().BeLessOrEqualTo(workArea.Bottom + 1.0);
    }

    [Fact]
    public async Task IslandWindow_HideForNowAndBumpRestore_OperatesCleanlyWithoutStateLoss()
    {
        using var host = new StaWpfTestHost();
        await using var harness = await host.RunAsync(() => CreateHarness(host, reducedMotion: false));
        await using var compHarness = await CreateMediaAndDeveloperHarnessAsync(harness);

        await host.RunAsync(() => harness.IslandWindow.Show());
        await host.PumpAsync();

        compHarness.EmitMediaPlaying("Supermassive Black Hole", "Muse");
        await host.PumpAsync();

        // 1. Hide for now swallows the island into edge bump handle
        await host.RunAsync(() => harness.IslandWindow.HideForNow(immediate: true));
        await host.PumpAsync();

        var (isSwallowed, bumpVis, surfaceVis) = await host.RunAsync(() =>
        {
            var bump = (FrameworkElement)harness.IslandWindow.FindName("SwallowedBumpHandle");
            var surface = (FrameworkElement)harness.IslandWindow.FindName("MainIslandSurfaceHost");
            return (harness.IslandWindow.IsSwallowed, bump.Visibility, surface.Visibility);
        });

        isSwallowed.Should().BeTrue();
        bumpVis.Should().Be(Visibility.Visible);
        surfaceVis.Should().Be(Visibility.Collapsed);

        // 2. Clicking bump restores island with media still playing
        await host.RunAsync(() => harness.IslandWindow.RestoreFromSwallowed(immediate: true));
        await host.PumpAsync();

        var (isRestored, restoredBumpVis, restoredSurfaceVis) = await host.RunAsync(() =>
        {
            var bump = (FrameworkElement)harness.IslandWindow.FindName("SwallowedBumpHandle");
            var surface = (FrameworkElement)harness.IslandWindow.FindName("MainIslandSurfaceHost");
            return (harness.IslandWindow.IsSwallowed, bump.Visibility, surface.Visibility);
        });

        isRestored.Should().BeFalse();
        restoredBumpVis.Should().Be(Visibility.Collapsed);
        restoredSurfaceVis.Should().Be(Visibility.Visible);
        harness.StateManager.CompactActiveWidgetId.Should().Be(NowPlayingWidgetModule.Id);
    }

    [Fact]
    public async Task SettingsWindow_UnslopControls_SyncLiveIslandStyleScreenEdgeSurfaceStyle_AndHonorReducedMotion()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "shima-unslop-settings-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);

        try
        {
            using var host = new StaWpfTestHost();
            var reducedMotion = false;
            await using var harness = await host.RunAsync(() =>
            {
                var h = CreateHarness(host, reducedMotion: false);
                h.PowerMonitor.IsReducedMotionEnabled.Returns(_ => reducedMotion);
                return h;
            });

            var prefsStore = new AppPreferencesStore(new AtomicConfigStore<AppPreferences>(tempDir));
            var prefsService = new AppPreferencesService(prefsStore, new DpapiSecretStore());
            await prefsService.InitializeAsync();

            var settingsWindow = await host.RunAsync(() =>
            {
                prefsService.PreferencesChanged += (_, updated) => harness.IslandWindow.Dispatcher.BeginInvoke(() =>
                    harness.IslandWindow.ApplyBehaviorPreferences(
                        updated.MonitorSelectionMode,
                        updated.SpecificMonitorDeviceId,
                        updated.ExpandOnHover,
                        updated.HoverExpandDelayMs,
                        updated.AutoCollapseDelayMs,
                        updated.FullscreenBreakthroughAlerts,
                        updated.IslandStyle,
                        updated.LockIslandPosition,
                        updated.IslandOffsetXDip,
                        updated.IslandFloatingTopOffsetDip,
                        updated.DockEdge,
                        updated.SurfaceStyle));

                var colorService = new ColorProcessingService();
                var appearanceRepo = new AtomicAppearanceConfigRepository(new AtomicConfigStore<AppearanceConfiguration>(tempDir));
                var presetRepo = new AtomicPresetCatalogRepository(new AtomicConfigStore<PresetCatalog>(tempDir));
                var presets = new PresetManager(presetRepo, colorService);
                var themeManager = new AppearanceManager(appearanceRepo, presets, colorService, harness.PinController);
                var sw = new SettingsWindow(
                    themeManager,
                    presets,
                    colorService,
                    prefsService,
                    new DiagnosticLogService(Path.Combine(tempDir, "logs")),
                    powerMonitor: harness.PowerMonitor)
                {
                    Width = 860,
                    Height = 620
                };

                harness.IslandWindow.Show();
                sw.Show();
                sw.UpdateLayout();
                return sw;
            });
            await host.PumpAsync();

            try
            {
                // 1. At 860x620 minimum window size, Export bundle button never clips outside its Diagnostic logs card
                var exportNotClipped = await host.RunAsync(() =>
                {
                    settingsWindow.SelectSection("General");
                    settingsWindow.UpdateLayout();
                    var exportBtn = CountDescendants<Button>(settingsWindow) > 0
                        ? FindDescendantByAutomationId<Button>(settingsWindow, "ExportDiagnosticsButton")
                        : null;
                    if (exportBtn is null)
                    {
                        return false;
                    }

                    DependencyObject? parent = System.Windows.Media.VisualTreeHelper.GetParent(exportBtn);
                    Border? cardBorder = null;
                    while (parent is not null)
                    {
                        if (parent is Border b && b.CornerRadius.TopLeft >= 11.5)
                        {
                            cardBorder = b;
                            break;
                        }

                        parent = System.Windows.Media.VisualTreeHelper.GetParent(parent);
                    }

                    if (cardBorder is null)
                    {
                        return false;
                    }

                    var btnRightInCard = exportBtn.TranslatePoint(new Point(exportBtn.ActualWidth, 0), cardBorder).X;
                    return btnRightInCard <= cardBorder.ActualWidth + 1.0;
                });
                exportNotClipped.Should().BeTrue();

                // 2. Selecting Right edge + Glassmorphism in General promotes IslandStyle to EdgeDock and syncs Appearance + IslandWindow live
                await host.RunAsync(() =>
                {
                    ((RadioButton)settingsWindow.FindName("DockEdgeRightRadio")).IsChecked = true;
                    ((RadioButton)settingsWindow.FindName("SurfaceStyleGlassRadio")).IsChecked = true;
                });
                var syncDeadline = DateTime.UtcNow + TimeSpan.FromSeconds(3);
                while ((prefsService.Current.DockEdge != ScreenEdge.Right || prefsService.Current.SurfaceStyle != SurfaceStyle.Glassmorphism)
                       && DateTime.UtcNow < syncDeadline)
                {
                    await Task.Delay(15);
                }
                await Task.Delay(250);
                await host.PumpAsync();

                prefsService.Current.IslandStyle.Should().Be(IslandStyle.EdgeDock);
                prefsService.Current.DockEdge.Should().Be(ScreenEdge.Right);
                prefsService.Current.SurfaceStyle.Should().Be(SurfaceStyle.Glassmorphism);

                var (shellStyle, shellEdge, shellSurface, shellRightPx, workRightPx, appearanceGlassChecked, appearanceStageCaption, miniPreviewAlign) =
                    await host.RunAsync(() =>
                    {
                        settingsWindow.SelectSection("Appearance");
                        settingsWindow.UpdateLayout();
                        var mini = (Border)settingsWindow.FindName("MiniIslandPreviewSurface");
                        var caption = (TextBlock)settingsWindow.FindName("AppearanceStageCaptionText");
                        var glassRadio = (RadioButton)settingsWindow.FindName("AppearanceSurfaceGlassRadio");
                        var scale = IslandPositionMath.GetEffectiveDpiScale(harness.PrimaryMonitor.DpiScale);
                        var work = IslandPositionMath.GetEffectiveWorkArea(harness.PrimaryMonitor);
                        return (
                            harness.IslandWindow.CurrentIslandStyle,
                            harness.IslandWindow.CurrentDockEdge,
                            harness.IslandWindow.CurrentSurfaceStyle,
                            harness.IslandWindow.CurrentVisualBoundsDip.Right * scale,
                            (double)work.Right,
                            glassRadio.IsChecked == true,
                            caption.Text,
                            mini.HorizontalAlignment);
                    });

                shellStyle.Should().Be(IslandStyle.EdgeDock);
                shellEdge.Should().Be(ScreenEdge.Right);
                shellSurface.Should().Be(SurfaceStyle.Glassmorphism);
                shellRightPx.Should().BeApproximately(workRightPx, 1.5);
                appearanceGlassChecked.Should().BeTrue();
                appearanceStageCaption.Should().Contain("Edge dock").And.Contain("Right").And.Contain("Glassmorphism");
                miniPreviewAlign.Should().Be(HorizontalAlignment.Right);

                // 3. Toggle switch animates under normal motion, and snaps synchronously in 0ms when Reduced Motion is enabled
                var animatedUnderNormalMotion = await host.RunAsync(() =>
                {
                    settingsWindow.SelectSection("General");
                    settingsWindow.UpdateLayout();
                    var lockToggle = (CheckBox)settingsWindow.FindName("LockIslandPositionCheck");
                    lockToggle.ApplyTemplate();
                    var knob = (System.Windows.Media.TranslateTransform)lockToggle.Template.FindName("KnobTranslate", lockToggle);
                    lockToggle.IsChecked = true;
                    return knob.HasAnimatedProperties;
                });
                animatedUnderNormalMotion.Should().BeTrue();

                reducedMotion = true;
                var (snappedKnobX, hasAnimUnderReducedMotion) = await host.RunAsync(() =>
                {
                    settingsWindow.SetReducedMotionForTesting(true);
                    var lockToggle = (CheckBox)settingsWindow.FindName("LockIslandPositionCheck");
                    lockToggle.IsChecked = false;
                    lockToggle.IsChecked = true;
                    var knob = (System.Windows.Media.TranslateTransform)lockToggle.Template.FindName("KnobTranslate", lockToggle);
                    return (knob.X, knob.HasAnimatedProperties);
                });
                snappedKnobX.Should().Be(18.0);
                hasAnimUnderReducedMotion.Should().BeFalse();
            }
            finally
            {
                await host.RunAsync(() => settingsWindow.Close());
            }
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                TryDeleteDirectoryWithRetry(tempDir);
            }
        }
    }

    [Fact]
    public async Task WidgetSettingsViews_PreserveOneWayToggleBindings_ClockHandlesOffThreadSync_AndDeveloperKeepsPrimaryDispatcher()
    {
        using var host = new StaWpfTestHost();

        var clipRepo = Substitute.For<IClipboardRepository>();
        clipRepo.GetHistoryAsync(Arg.Any<string?>(), Arg.Any<int>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<IReadOnlyList<ClipboardEntry>>([]));
        var clipAdapter = Substitute.For<IClipboardMonitorAdapter>();
        using var clipVm = new ClipboardWidgetViewModel(clipAdapter, clipRepo);

        var clockRepo = Substitute.For<IClockRepository>();
        var clockVm = new ClockWidgetViewModel(clockRepo);

        var devPrefs = Substitute.For<IAppPreferencesService>();
        devPrefs.Current.Returns(new AppPreferencesSnapshot());
        using var devVm = new DeveloperWidgetViewModel(
            Array.Empty<ICodingAgentAdapter>(),
            Substitute.For<IAgentSessionLogRepository>(),
            devPrefs);

        var primaryDispatchCount = 0;
        await host.RunAsync(() =>
        {
            devVm.AttachUiDispatcher(action =>
            {
                Interlocked.Increment(ref primaryDispatchCount);
                action();
            });
        });

        var (containerWindow, clipView, clockView) = await host.RunAsync(() =>
        {
            var win = new Window { Width = 680, Height = 560, ShowActivated = false };
            win.Resources.MergedDictionaries.Add(new ResourceDictionary
            {
                Source = new Uri("/Shima.Presentation;component/Theming/ThemeTokens.xaml", UriKind.Relative)
            });

            var cv = new ClipboardSettingsView(clipVm);
            var clk = new ClockSettingsView(clockVm);
            var dv = new DeveloperSettingsView(devVm);
            var stack = new StackPanel();
            stack.Children.Add(cv);
            stack.Children.Add(clk);
            stack.Children.Add(dv);
            win.Content = stack;
            win.Show();
            win.UpdateLayout();
            return (win, cv, clk);
        });
        await host.PumpAsync();

        try
        {
            // 1. ResetToDefaultsAsync runs SettingsChanged -> SyncFromViewModel via SetCurrentValue; OneWay binding stays alive
            await clipVm.ResetToDefaultsAsync();
            await host.PumpAsync();
            await clipVm.SetPausedAsync(true);
            await host.PumpAsync();

            var (pauseChecked, hasLiveBinding) = await host.RunAsync(() =>
            {
                var check = (CheckBox)clipView.FindName("PauseClipboardCheck");
                var expr = BindingOperations.GetBindingExpression(check, ToggleButton.IsCheckedProperty);
                return (check.IsChecked == true, expr is not null);
            });

            pauseChecked.Should().BeTrue();
            hasLiveBinding.Should().BeTrue();

            // 2. ClockSettingsView handles PropertyChanged raised off the UI thread without throwing
            await Task.Run(() => clockVm.SetUse24HourFormatAsync(true));
            await host.PumpAsync();

            var (use24Checked, hasClockBinding) = await host.RunAsync(() =>
            {
                var check = (CheckBox)clockView.FindName("Use24HourCheck");
                var expr = BindingOperations.GetBindingExpression(check, ToggleButton.IsCheckedProperty);
                return (check.IsChecked == true, expr is not null);
            });

            use24Checked.Should().BeTrue();
            hasClockBinding.Should().BeTrue();

            // 3. DeveloperSettingsView never clobbers an already-attached live island dispatcher
            devVm.RefreshTimestamps();
            Volatile.Read(ref primaryDispatchCount).Should().BeGreaterThan(0);
        }
        finally
        {
            await host.RunAsync(() => containerWindow.Close());
            await host.PumpAsync();
        }
    }

    [Fact]
    public async Task SettingsWindow_BackgroundPreferencesChanged_PreservesUnsavedInputs_AndStartupFailureRevertsToggle()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "shima-settings-guards-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);

        try
        {
            using var host = new StaWpfTestHost();
            var prefsStore = new AppPreferencesStore(new AtomicConfigStore<AppPreferences>(tempDir));
            var prefsService = new AppPreferencesService(prefsStore, new DpapiSecretStore());
            await prefsService.InitializeAsync();

            var startupAdapter = Substitute.For<IStartupRegistrationAdapter>();
            startupAdapter.UsesPackagedStartupTask.Returns(false);
            startupAdapter.SetEnabledAsync(true, Arg.Any<CancellationToken>()).Returns(Task.FromResult(false));

            var settingsWindow = await host.RunAsync(() =>
            {
                var colorService = new ColorProcessingService();
                var appearanceRepo = new AtomicAppearanceConfigRepository(new AtomicConfigStore<AppearanceConfiguration>(tempDir));
                var presetRepo = new AtomicPresetCatalogRepository(new AtomicConfigStore<PresetCatalog>(tempDir));
                var presets = new PresetManager(presetRepo, colorService);
                var themeManager = new AppearanceManager(appearanceRepo, presets, colorService, new OverlayPinController());
                var sw = new SettingsWindow(
                    themeManager,
                    presets,
                    colorService,
                    prefsService,
                    new DiagnosticLogService(Path.Combine(tempDir, "logs")),
                    startupAdapter: startupAdapter);
                sw.Show();
                sw.UpdateLayout();
                return sw;
            });
            await host.PumpAsync();

            try
            {
                // 1. Typing unsaved password + hotkey + endpoint and toggling OpenCode opt-in must not wipe entered values
                await host.RunAsync(() =>
                {
                    settingsWindow.SelectSection("DeveloperIntegrations");
                    settingsWindow.UpdateLayout();
                    ((PasswordBox)settingsWindow.FindName("OpenCodePasswordBox")).Password = "draft-opencode-secret";
                    ((TextBox)settingsWindow.FindName("OpenCodeEndpointBox")).Text = "http://127.0.0.1:4099";

                    settingsWindow.SelectSection("License");
                    ((PasswordBox)settingsWindow.FindName("LicenseKeyBox")).Password = "SHIMA-DRAFT-KEY";

                    settingsWindow.SelectSection("General");
                    ((TextBox)settingsWindow.FindName("HotkeyBox")).Text = "Ctrl+Shift+K";

                    settingsWindow.SelectSection("DeveloperIntegrations");
                    ((CheckBox)settingsWindow.FindName("OpenCodeOptInCheck")).IsChecked = true;
                });

                var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(3);
                while (!prefsService.Current.OpenCodeOptInEnabled && DateTime.UtcNow < deadline)
                {
                    await Task.Delay(15);
                }
                await host.PumpAsync();

                // Also simulate an off-thread background PreferencesChanged update (e.g. island drag offset saved)
                await Task.Run(() => prefsService.SaveAsync(prefsService.Current with { IslandOffsetXDip = 48.0 }));
                await Task.Delay(150);
                await host.PumpAsync();

                var (pw, endpoint, license, hotkey) = await host.RunAsync(() => (
                    ((PasswordBox)settingsWindow.FindName("OpenCodePasswordBox")).Password,
                    ((TextBox)settingsWindow.FindName("OpenCodeEndpointBox")).Text,
                    ((PasswordBox)settingsWindow.FindName("LicenseKeyBox")).Password,
                    ((TextBox)settingsWindow.FindName("HotkeyBox")).Text));

                pw.Should().Be("draft-opencode-secret");
                endpoint.Should().Be("http://127.0.0.1:4099");
                license.Should().Be("SHIMA-DRAFT-KEY");
                hotkey.Should().Be("Ctrl+Shift+K");

                // 2. Startup toggle reverts cleanly when SetEnabledAsync returns false without persisting StartWithWindows=true
                await host.RunAsync(() =>
                {
                    settingsWindow.SelectSection("General");
                    settingsWindow.UpdateLayout();
                    ((CheckBox)settingsWindow.FindName("StartWithWindowsCheck")).IsChecked = true;
                });
                await Task.Delay(150);
                await host.PumpAsync();

                var (startupChecked, startupStatus) = await host.RunAsync(() => (
                    ((CheckBox)settingsWindow.FindName("StartWithWindowsCheck")).IsChecked == true,
                    ((TextBlock)settingsWindow.FindName("StartupModeStatusText")).Text));

                startupChecked.Should().BeFalse();
                prefsService.Current.StartWithWindows.Should().BeFalse();
                startupStatus.Should().Contain("blocked");
            }
            finally
            {
                await host.RunAsync(() => settingsWindow.Close());
            }
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                TryDeleteDirectoryWithRetry(tempDir);
            }
        }
    }

    [Fact]
    public async Task IslandWindow_RightClickContextMenu_OpensCleanlyInDockedAndGlassmorphism_AndHideForNowSwallowsIsland()
    {
        using var host = new StaWpfTestHost();
        await using var harness = await host.RunAsync(() => CreateHarness(host, reducedMotion: true));

        await host.RunAsync(() =>
        {
            harness.IslandWindow.ApplyBehaviorPreferences(
                MonitorSelectionMode.Primary,
                null,
                expandOnHover: true,
                hoverExpandDelayMs: 350,
                autoCollapseDelayMs: 450,
                fullscreenBreakthroughAlerts: false,
                IslandStyle.DockedNotch,
                lockIslandPosition: false,
                islandOffsetXDip: 0.0,
                islandFloatingTopOffsetDip: null,
                ScreenEdge.Top,
                SurfaceStyle.SolidDark);
            harness.IslandWindow.Show();
            harness.IslandWindow.UpdateLayout();
        });
        await host.PumpAsync();

        // 1. Right-click in Docked Notch + Solid Dark opens ContextMenu cleanly with custom dark capsule template
        var (dockedMenuOpened, hasCustomMenuStyle, hasCustomRowTemplate) = await host.RunAsync(() =>
        {
            var args = new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Right)
            {
                RoutedEvent = UIElement.MouseRightButtonUpEvent,
                Source = harness.IslandWindow
            };
            harness.IslandWindow.RaiseEvent(args);
            var cm = harness.IslandWindow.ContextMenu;
            var hideItem = cm?.Items.OfType<MenuItem>().FirstOrDefault();
            hideItem?.ApplyTemplate();
            var customRow = hideItem?.Template?.FindName("RowBorder", hideItem) is Border;
            return (
                cm?.IsOpen == true,
                cm is not null && !cm.HasDropShadow && cm.Background is System.Windows.Media.SolidColorBrush { Color.A: 0 },
                customRow);
        });
        await host.PumpAsync();
        dockedMenuOpened.Should().BeTrue();
        hasCustomMenuStyle.Should().BeTrue();
        hasCustomRowTemplate.Should().BeTrue();

        await host.RunAsync(() =>
        {
            if (harness.IslandWindow.ContextMenu is not null)
            {
                harness.IslandWindow.ContextMenu.IsOpen = false;
            }
        });
        await host.PumpAsync();

        // 2. Switch to Floating Pill + Glassmorphism, right-click opens ContextMenu, and "Hide for now" swallows island
        var (glassMenuOpened, isSwallowed) = await host.RunAsync(() =>
        {
            harness.IslandWindow.ApplyBehaviorPreferences(
                MonitorSelectionMode.Primary,
                null,
                expandOnHover: true,
                hoverExpandDelayMs: 350,
                autoCollapseDelayMs: 450,
                fullscreenBreakthroughAlerts: false,
                IslandStyle.FloatingPill,
                lockIslandPosition: false,
                islandOffsetXDip: 0.0,
                islandFloatingTopOffsetDip: 18.0,
                ScreenEdge.Top,
                SurfaceStyle.Glassmorphism);
            harness.IslandWindow.UpdateLayout();

            var args = new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Right)
            {
                RoutedEvent = UIElement.MouseRightButtonUpEvent,
                Source = harness.IslandWindow
            };
            harness.IslandWindow.RaiseEvent(args);
            var opened = harness.IslandWindow.ContextMenu?.IsOpen == true;

            var hideItem = harness.IslandWindow.ContextMenu!.Items
                .OfType<MenuItem>()
                .First(m => Equals(m.Header, "Hide for now"));
            hideItem.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent, hideItem));
            harness.IslandWindow.ContextMenu.IsOpen = false;

            return (opened, harness.IslandWindow.IsSwallowed);
        });
        await host.PumpAsync();

        glassMenuOpened.Should().BeTrue();
        isSwallowed.Should().BeTrue();
    }

    [Fact]
    public async Task IslandWindow_SwallowedBump_HitTestsInteractively_RestoresOnSwipeAcrossAllEdgesEvenWhenLocked_AndRestoresOnClick()
    {
        using var host = new StaWpfTestHost();
        await using var harness = await host.RunAsync(() => CreateHarness(host, reducedMotion: true));

        await host.RunAsync(() =>
        {
            harness.IslandWindow.ApplyBehaviorPreferences(
                MonitorSelectionMode.Primary,
                null,
                expandOnHover: true,
                hoverExpandDelayMs: 350,
                autoCollapseDelayMs: 450,
                fullscreenBreakthroughAlerts: false,
                IslandStyle.EdgeDock,
                lockIslandPosition: true,
                islandOffsetXDip: 0.0,
                islandFloatingTopOffsetDip: null,
                ScreenEdge.Top,
                SurfaceStyle.SolidDark);
            harness.IslandWindow.Show();
            harness.IslandWindow.HideForNow(immediate: true);
            harness.IslandWindow.UpdateLayout();
        });
        await host.PumpAsync();

        // a) Hit-testing returns true over SwallowedBumpHitTarget (even outside visual 48x8 border) and false outside wrapper
        var (hitOverBump, hitOutsideBump) = await host.RunAsync(() =>
        {
            var hitTarget = (FrameworkElement)harness.IslandWindow.FindName("SwallowedBumpHitTarget");
            var centerInWindow = hitTarget.TranslatePoint(new Point(hitTarget.ActualWidth / 2.0, hitTarget.ActualHeight - 4.0), harness.IslandWindow);
            var farLeftInWindow = new Point(2.0, 4.0);
            return (
                harness.IslandWindow.HitTestInteractiveSurfaceDip(centerInWindow),
                harness.IslandWindow.HitTestInteractiveSurfaceDip(farLeftInWindow));
        });
        hitOverBump.Should().BeTrue();
        hitOutsideBump.Should().BeFalse();

        // b) Swiping inward from each edge (Top->down, Bottom->up, Left->right, Right->left) restores even with LockIslandPosition=true and without MouseUp
        var swipeCases = new (ScreenEdge Edge, double Dx, double Dy)[]
        {
            (ScreenEdge.Top, 0.0, 16.0),
            (ScreenEdge.Bottom, 0.0, -16.0),
            (ScreenEdge.Left, 16.0, 0.0),
            (ScreenEdge.Right, -16.0, 0.0)
        };

        foreach (var (edge, dx, dy) in swipeCases)
        {
            var restoredBySwipe = await host.RunAsync(() =>
            {
                harness.IslandWindow.ApplyBehaviorPreferences(
                    MonitorSelectionMode.Primary,
                    null,
                    expandOnHover: true,
                    hoverExpandDelayMs: 350,
                    autoCollapseDelayMs: 450,
                    fullscreenBreakthroughAlerts: false,
                    IslandStyle.EdgeDock,
                    lockIslandPosition: true,
                    islandOffsetXDip: 0.0,
                    islandFloatingTopOffsetDip: null,
                    edge,
                    SurfaceStyle.SolidDark);
                harness.IslandWindow.HideForNow(immediate: true);
                harness.IslandWindow.UpdateLayout();

                // Outward or sub-threshold motion must NOT restore
                harness.IslandWindow.SimulateBumpSwipeForTesting(-dx, -dy).Should().BeFalse();
                harness.IslandWindow.IsSwallowed.Should().BeTrue();

                // Inward swipe well outside bump bounds (e.g. 48 DIP) restores to compact state without MouseUp,
                // and a trailing MouseLeftButtonUp over the newly-visible surface must not expand it
                var triggered = harness.IslandWindow.SimulateBumpSwipeForTesting(dx * 3.0, dy * 3.0);
                harness.IslandWindow.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left)
                {
                    RoutedEvent = Mouse.MouseUpEvent,
                    Source = harness.IslandWindow
                });
                return triggered
                    && !harness.IslandWindow.IsSwallowed
                    && harness.StateManager.CurrentState is IslandShellState.Collapsed or IslandShellState.Active;
            });
            await host.PumpAsync();
            restoredBySwipe.Should().BeTrue($"inward swipe on {edge} edge must restore hidden island to compact state");
        }

        // c) Unlocked IslandWindow drag must NOT steal capture on PreviewMouseLeftButtonDown while swallowed,
        //    and single-clicking the bump restores to compact state (not expanded) even after trailing MouseLeftButtonUp
        var (bumpArmed, mainDragArmed, windowCaptured, restoredCompactByClick) = await host.RunAsync(() =>
        {
            harness.IslandWindow.ApplyBehaviorPreferences(
                MonitorSelectionMode.Primary,
                null,
                expandOnHover: true,
                hoverExpandDelayMs: 50,
                autoCollapseDelayMs: 450,
                fullscreenBreakthroughAlerts: false,
                IslandStyle.DockedNotch,
                lockIslandPosition: false,
                islandOffsetXDip: 0.0,
                islandFloatingTopOffsetDip: null,
                ScreenEdge.Top,
                SurfaceStyle.SolidDark);
            harness.IslandWindow.HideForNow(immediate: true);
            harness.IslandWindow.UpdateLayout();

            var bumpVisual = (FrameworkElement)harness.IslandWindow.FindName("SwallowedBumpHandle");
            bumpVisual.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left)
            {
                RoutedEvent = Mouse.PreviewMouseDownEvent,
                Source = bumpVisual
            });

            var isBumpArmed = harness.IslandWindow.IsBumpSwipeArmedForTesting;
            var isMainDragArmed = harness.IslandWindow.IsMainDragArmedForTesting;
            var isWindowCaptured = harness.IslandWindow.IsMouseCaptured;

            bumpVisual.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left)
            {
                RoutedEvent = Mouse.PreviewMouseUpEvent,
                Source = bumpVisual
            });

            return (
                isBumpArmed,
                isMainDragArmed,
                isWindowCaptured,
                !harness.IslandWindow.IsSwallowed
                    && harness.StateManager.CurrentState is IslandShellState.Collapsed or IslandShellState.Active);
        });
        await Task.Delay(120);
        await host.PumpAsync();

        bumpArmed.Should().BeTrue();
        mainDragArmed.Should().BeFalse();
        windowCaptured.Should().BeFalse();
        restoredCompactByClick.Should().BeTrue();
        var stateAfterCooldownTick = await host.RunAsync(() => harness.StateManager.CurrentState);
        stateAfterCooldownTick.Should().NotBe(IslandShellState.Expanded);
    }

    [Fact]
    public async Task IslandWindow_HideFromFloatingPill_SnapsBumpFlushToTopEdge_AndRestoresToPreviousFloatingPosition()
    {
        using var host = new StaWpfTestHost();
        await using var harness = await host.RunAsync(() => CreateHarness(host, reducedMotion: true));

        var committedCount = 0;
        await host.RunAsync(() =>
        {
            harness.IslandWindow.PositionCommitted += (_, _) => committedCount++;
            harness.IslandWindow.ApplyBehaviorPreferences(
                MonitorSelectionMode.Primary,
                null,
                expandOnHover: true,
                hoverExpandDelayMs: 350,
                autoCollapseDelayMs: 450,
                fullscreenBreakthroughAlerts: false,
                IslandStyle.FloatingPill,
                lockIslandPosition: false,
                islandOffsetXDip: 120.0,
                islandFloatingTopOffsetDip: 200.0,
                ScreenEdge.Top,
                SurfaceStyle.SolidDark);
            harness.IslandWindow.Show();
            harness.IslandWindow.UpdateLayout();
        });
        await host.PumpAsync();

        var initialVisualBounds = await host.RunAsync(() => harness.IslandWindow.CurrentVisualBoundsDip);
        initialVisualBounds.Top.Should().BeApproximately(200.0, 1.5);

        // Hide -> bump must snap flush against monitor/work-area top edge with zero top padding gap
        var (bumpTopScreenPx, workTopPx, rootMarginTop, bumpCornerRadius, hitTargetBgAlpha) = await host.RunAsync(() =>
        {
            harness.IslandWindow.HideForNow(immediate: true);
            harness.IslandWindow.UpdateLayout();

            var bump = (Border)harness.IslandWindow.FindName("SwallowedBumpHandle");
            var hitTarget = (Grid)harness.IslandWindow.FindName("SwallowedBumpHitTarget");
            var root = (FrameworkElement)harness.IslandWindow.FindName("RootContainer");
            var scale = IslandPositionMath.GetEffectiveDpiScale(harness.PrimaryMonitor.DpiScale);
            var bumpTopPx = harness.IslandWindow.CurrentVisualBoundsDip.Top * scale + root.Margin.Top * scale;
            var work = IslandPositionMath.GetEffectiveWorkArea(harness.PrimaryMonitor);
            var bgAlpha = (hitTarget.Background as System.Windows.Media.SolidColorBrush)?.Color.A ?? 255;

            return (bumpTopPx, (double)work.Top, root.Margin.Top, bump.CornerRadius, bgAlpha);
        });
        await host.PumpAsync();

        bumpTopScreenPx.Should().BeApproximately(workTopPx, 1.5);
        rootMarginTop.Should().Be(0.0);
        bumpCornerRadius.Should().Be(new CornerRadius(0, 0, 6, 6));
        hitTargetBgAlpha.Should().Be(0);

        // Swipe down on top bump restores Floating Pill back to its pre-hide (120, 200) position without overwriting saved preference
        var restoredVisualBounds = await host.RunAsync(() =>
        {
            harness.IslandWindow.SimulateBumpSwipeForTesting(0.0, 18.0).Should().BeTrue();
            harness.IslandWindow.UpdateLayout();
            return harness.IslandWindow.CurrentVisualBoundsDip;
        });
        await host.PumpAsync();

        harness.IslandWindow.IsSwallowed.Should().BeFalse();
        harness.IslandWindow.CurrentIslandStyle.Should().Be(IslandStyle.FloatingPill);
        restoredVisualBounds.Top.Should().BeApproximately(initialVisualBounds.Top, 1.5);
        restoredVisualBounds.Left.Should().BeApproximately(initialVisualBounds.Left, 1.5);
        committedCount.Should().Be(0);
    }

    [Fact]
    public async Task NowPlayingCompactView_AudioWaveformVisualizer_AnimatesWhenAlreadyPlayingBeforeLoad_RestartsOnVisibilityToggle_AndHonorsReducedMotion()
    {
        using var host = new StaWpfTestHost();

        var mediaAdapter = Substitute.For<IMediaSessionAdapter>();
        var vm = new NowPlayingWidgetViewModel(mediaAdapter);
        var now = DateTimeOffset.UtcNow;

        // Set IsPlaying = true BEFORE NowPlayingCompactView is constructed or loaded
        vm.ApplySession(
            new MediaSessionSnapshot
            {
                SourceAppId = "Spotify.exe",
                Title = "Starlight",
                Artist = "Muse",
                PlaybackState = MediaPlaybackState.Playing,
                CanPlayPause = true,
                LastUpdatedUtc = now
            },
            now);
        vm.IsPlaying.Should().BeTrue();

        var (win, compactView, waveform) = await host.RunAsync(() =>
        {
            var container = new Window { Width = 280, Height = 64, ShowActivated = false };
            container.Resources.MergedDictionaries.Add(new ResourceDictionary
            {
                Source = new Uri("/Shima.Presentation;component/Theming/ThemeTokens.xaml", UriKind.Relative)
            });

            var view = new NowPlayingCompactView(vm);
            container.Content = view;
            container.Show();
            container.UpdateLayout();

            var viz = (AudioWaveformVisualizer)view.FindName("PlayingAccentDot");
            return (container, view, viz);
        });
        await host.PumpAsync();

        try
        {
            // 1. All 5 bars animate immediately on load even when IsPlaying was already true before Load
            var (initialAnimating, initialHasAnimProps, sample1) = await host.RunAsync(() =>
            {
                var scales = Enumerable.Range(0, 5)
                    .Select(i => (System.Windows.Media.ScaleTransform)waveform.FindName($"BarScale{i}"))
                    .ToArray();
                return (
                    waveform.IsAnimating,
                    scales.All(s => s.HasAnimatedProperties),
                    scales.Select(s => s.ScaleY).ToArray());
            });

            initialAnimating.Should().BeTrue();
            initialHasAnimProps.Should().BeTrue();

            await Task.Delay(180);
            await host.PumpAsync();

            var sample2 = await host.RunAsync(() =>
                Enumerable.Range(0, 5)
                    .Select(i => ((System.Windows.Media.ScaleTransform)waveform.FindName($"BarScale{i}")).ScaleY)
                    .ToArray());

            sample2.Zip(sample1, (a, b) => Math.Abs(a - b)).Max().Should().BeGreaterThan(0.02);

            // 2. Visibility Collapsed stops animations; Visible restarts them cleanly
            var (stoppedWhileHidden, restartedWhenShown) = await host.RunAsync(() =>
            {
                compactView.Visibility = Visibility.Collapsed;
                win.UpdateLayout();
                var scales = Enumerable.Range(0, 5)
                    .Select(i => (System.Windows.Media.ScaleTransform)waveform.FindName($"BarScale{i}"))
                    .ToArray();
                var hiddenStopped = !waveform.IsAnimating && scales.All(s => !s.HasAnimatedProperties);

                compactView.Visibility = Visibility.Visible;
                win.UpdateLayout();
                var shownRunning = waveform.IsAnimating && scales.All(s => s.HasAnimatedProperties);
                return (hiddenStopped, shownRunning);
            });

            stoppedWhileHidden.Should().BeTrue();
            restartedWhenShown.Should().BeTrue();

            // 3. Reduced Motion stops repeating animations without crashing; pausing settles all bars to 0.25
            var (reducedStopped, pausedSettled) = await host.RunAsync(() =>
            {
                compactView.SetReducedMotion(true);
                var scales = Enumerable.Range(0, 5)
                    .Select(i => (System.Windows.Media.ScaleTransform)waveform.FindName($"BarScale{i}"))
                    .ToArray();
                var reduced = !waveform.IsAnimating && scales.All(s => !s.HasAnimatedProperties);

                compactView.SetReducedMotion(false);
                vm.ApplySession(
                    new MediaSessionSnapshot
                    {
                        SourceAppId = "Spotify.exe",
                        Title = "Starlight",
                        Artist = "Muse",
                        PlaybackState = MediaPlaybackState.Paused,
                        CanPlayPause = true,
                        LastUpdatedUtc = now.AddSeconds(1)
                    },
                    now.AddSeconds(1));
                var paused = !waveform.IsAnimating
                    && scales.All(s => !s.HasAnimatedProperties && Math.Abs(s.ScaleY - 0.25) < 0.01);
                return (reduced, paused);
            });

            reducedStopped.Should().BeTrue();
            pausedSettled.Should().BeTrue();
        }
        finally
        {
            await host.RunAsync(() => win.Close());
            await host.PumpAsync();
        }
    }

    [Fact]
    public async Task NowPlayingView_DisplaysResolvedMediaSourceName_InsteadOfPlaying_AndShowsPausedSourceWithRestingWaveform()
    {
        using var host = new StaWpfTestHost();

        var mediaAdapter = Substitute.For<IMediaSessionAdapter>();
        var now = DateTimeOffset.UtcNow;
        var initialSession = new MediaSessionSnapshot
        {
            SourceAppId = "Spotify.exe",
            Title = "Midnight City",
            Artist = "M83",
            PlaybackState = MediaPlaybackState.Playing,
            CanPlayPause = true,
            LastUpdatedUtc = now
        };
        mediaAdapter.CurrentSession.Returns(initialSession);
        var vm = new NowPlayingWidgetViewModel(mediaAdapter);
        vm.ApplySession(initialSession, now);

        var (win, view, waveform, sourceText) = await host.RunAsync(() =>
        {
            var container = new Window { Width = 360, Height = 240, ShowActivated = false };
            container.Resources.MergedDictionaries.Add(new ResourceDictionary
            {
                Source = new Uri("/Shima.Presentation;component/Theming/ThemeTokens.xaml", UriKind.Relative)
            });

            var expandedView = new NowPlayingView(vm);
            container.Content = expandedView;
            container.Show();
            container.UpdateLayout();

            var viz = (AudioWaveformVisualizer)expandedView.FindName("ExpandedWaveformVisualizer");
            var label = (TextBlock)expandedView.FindName("MediaSourceLabelText");
            return (container, expandedView, viz, label);
        });
        await host.PumpAsync();

        try
        {
            var (playingLabel, playingVizVisible, playingAnimating) = await host.RunAsync(() =>
                (sourceText.Text, waveform.Visibility, waveform.IsAnimating));
            playingLabel.Should().Be("Spotify");
            playingVizVisible.Should().Be(Visibility.Visible);
            playingAnimating.Should().BeTrue();

            var (pausedLabel, pausedVizVisible, pausedAnimating) = await host.RunAsync(() =>
            {
                vm.ApplySession(
                    new MediaSessionSnapshot
                    {
                        SourceAppId = "chrome.exe",
                        SourceWindowTitle = "Track - YouTube Music - Google Chrome",
                        Title = "Resonance",
                        Artist = "HOME",
                        PlaybackState = MediaPlaybackState.Paused,
                        CanPlayPause = true,
                        LastUpdatedUtc = now.AddSeconds(1)
                    },
                    now.AddSeconds(1));
                win.UpdateLayout();
                return (sourceText.Text, waveform.Visibility, waveform.IsAnimating);
            });
            pausedLabel.Should().Be("YouTube Music · Paused");
            pausedVizVisible.Should().Be(Visibility.Visible);
            pausedAnimating.Should().BeFalse();

            var (fallbackPlaying, fallbackPaused) = await host.RunAsync(() =>
            {
                vm.ApplySession(
                    new MediaSessionSnapshot
                    {
                        SourceAppId = string.Empty,
                        Title = "Stream",
                        PlaybackState = MediaPlaybackState.Playing,
                        LastUpdatedUtc = now.AddSeconds(2)
                    },
                    now.AddSeconds(2));
                var p1 = sourceText.Text;

                vm.ApplySession(
                    new MediaSessionSnapshot
                    {
                        SourceAppId = string.Empty,
                        Title = "Stream",
                        PlaybackState = MediaPlaybackState.Paused,
                        LastUpdatedUtc = now.AddSeconds(3)
                    },
                    now.AddSeconds(3));
                var p2 = sourceText.Text;
                return (p1, p2);
            });
            fallbackPlaying.Should().Be("Playing");
            fallbackPaused.Should().Be("Paused");
        }
        finally
        {
            await host.RunAsync(() => win.Close());
            await host.PumpAsync();
        }
    }

    [Fact]
    public async Task IslandWindow_Glassmorphism_PreservesFullPerimeterBorder_WithoutBottomClippingOrShadowDarkening_AcrossAllModes()
    {
        using var host = new StaWpfTestHost();
        await using var harness = await host.RunAsync(() => CreateHarness(host, reducedMotion: true));

        await host.RunAsync(() => harness.IslandWindow.Show());
        await host.PumpAsync();

        void ApplyMode(IslandStyle style, ScreenEdge edge, SurfaceStyle surface)
        {
            harness.IslandWindow.ApplyBehaviorPreferences(
                MonitorSelectionMode.Primary,
                null,
                expandOnHover: true,
                hoverExpandDelayMs: 350,
                autoCollapseDelayMs: 450,
                fullscreenBreakthroughAlerts: false,
                style,
                lockIslandPosition: false,
                islandOffsetXDip: 0.0,
                islandFloatingTopOffsetDip: 12.0,
                edge,
                surface);
            harness.IslandWindow.UpdateLayout();
        }

        (System.Windows.Media.Color FillColor,
         byte MinBorderStopAlpha,
         double BottomClearanceDip,
         double TopBoundDip,
         bool ShadowClipExcludesCenter,
         bool ShadowClipKeepsOuterHalo) InspectGlassGeometry()
        {
            var mainHost = (FrameworkElement)harness.IslandWindow.FindName("MainIslandSurfaceHost");
            var shadowHost = (FrameworkElement)harness.IslandWindow.FindName("IslandShadowHost");
            var notchPath = (System.Windows.Shapes.Path)harness.IslandWindow.FindName("NotchSurfacePath");

            var fillColor = ((System.Windows.Media.SolidColorBrush)notchPath.Fill).Color;
            var borderBrush = notchPath.Stroke.Should().BeOfType<System.Windows.Media.LinearGradientBrush>().Subject;
            var minAlpha = borderBrush.GradientStops.Min(s => s.Color.A);

            var dataBounds = notchPath.Data.Bounds;
            var bottomClearance = mainHost.ActualHeight - dataBounds.Bottom;
            var clip = shadowHost.Clip;
            var center = new Point(mainHost.ActualWidth * 0.5, mainHost.ActualHeight * 0.5);
            var outer = new Point(-4.0, mainHost.ActualHeight * 0.5);

            return (
                fillColor,
                minAlpha,
                bottomClearance,
                dataBounds.Top,
                clip is not null && !clip.FillContains(center),
                clip is not null && clip.FillContains(outer));
        }

        // 1. Docked Notch (Collapsed + Expanded) -> translucent fill, full non-zero bottom rim, >= 1 DIP bottom stroke clearance
        var dockedCollapsed = await host.RunAsync(() =>
        {
            ApplyMode(IslandStyle.DockedNotch, ScreenEdge.Top, SurfaceStyle.Glassmorphism);
            return InspectGlassGeometry();
        });
        dockedCollapsed.FillColor.A.Should().BeLessThan(255);
        dockedCollapsed.MinBorderStopAlpha.Should().BeGreaterOrEqualTo(0x30);
        dockedCollapsed.BottomClearanceDip.Should().BeGreaterOrEqualTo(1.0);
        dockedCollapsed.ShadowClipExcludesCenter.Should().BeTrue();
        dockedCollapsed.ShadowClipKeepsOuterHalo.Should().BeTrue();

        var dockedExpanded = await host.RunAsync(() =>
        {
            harness.StateManager.RequestUserExpand();
            harness.IslandWindow.UpdateLayout();
            return InspectGlassGeometry();
        });
        dockedExpanded.FillColor.Should().Be(dockedCollapsed.FillColor);
        dockedExpanded.BottomClearanceDip.Should().BeGreaterOrEqualTo(1.0);
        dockedExpanded.ShadowClipExcludesCenter.Should().BeTrue();

        // 2. Floating Pill -> exact same translucent glass fill + exterior shadow clip + inset top/bottom rim
        var floatingExpanded = await host.RunAsync(() =>
        {
            ApplyMode(IslandStyle.FloatingPill, ScreenEdge.Top, SurfaceStyle.Glassmorphism);
            return InspectGlassGeometry();
        });
        floatingExpanded.FillColor.Should().Be(dockedCollapsed.FillColor);
        floatingExpanded.MinBorderStopAlpha.Should().BeGreaterOrEqualTo(0x30);
        floatingExpanded.BottomClearanceDip.Should().BeGreaterOrEqualTo(1.0);
        floatingExpanded.TopBoundDip.Should().BeGreaterOrEqualTo(1.0);
        floatingExpanded.ShadowClipExcludesCenter.Should().BeTrue();
        floatingExpanded.ShadowClipKeepsOuterHalo.Should().BeTrue();

        // 3. Edge Dock (Bottom / Right) -> exact same translucent fill, unclipped full-perimeter rim, exterior shadow clip
        var edgeDockBottom = await host.RunAsync(() =>
        {
            harness.StateManager.RequestUserCollapse();
            ApplyMode(IslandStyle.EdgeDock, ScreenEdge.Bottom, SurfaceStyle.Glassmorphism);
            return InspectGlassGeometry();
        });
        edgeDockBottom.FillColor.Should().Be(dockedCollapsed.FillColor);
        edgeDockBottom.BottomClearanceDip.Should().BeGreaterOrEqualTo(1.0);
        edgeDockBottom.TopBoundDip.Should().BeGreaterOrEqualTo(1.0);
        edgeDockBottom.ShadowClipExcludesCenter.Should().BeTrue();

        // 4. Switching back to Solid Dark restores opaque surface and clears shadow interior clip
        var solidDarkState = await host.RunAsync(() =>
        {
            ApplyMode(IslandStyle.FloatingPill, ScreenEdge.Top, SurfaceStyle.SolidDark);
            var shadowHost = (FrameworkElement)harness.IslandWindow.FindName("IslandShadowHost");
            var notchPath = (System.Windows.Shapes.Path)harness.IslandWindow.FindName("NotchSurfacePath");
            return (((System.Windows.Media.SolidColorBrush)notchPath.Fill).Color.A, notchPath.Stroke is System.Windows.Media.SolidColorBrush, shadowHost.Clip is null);
        });
        solidDarkState.Should().Be((255, true, true));
    }

    [Fact]
    public async Task IslandWindow_BorderStyle_RendersClassicThinMonoAndAuroraGlowAcrossModes_WithGlowPadding_ClickThrough_AndReducedMotionFreeze()
    {
        using var host = new StaWpfTestHost();
        var reducedMotion = false;
        await using var harness = await host.RunAsync(() =>
        {
            var h = CreateHarness(host, reducedMotion: false);
            h.PowerMonitor.IsReducedMotionEnabled.Returns(_ => reducedMotion);
            return h;
        });

        await host.RunAsync(() => harness.IslandWindow.Show());
        await host.PumpAsync();

        void Apply(IslandStyle style, ScreenEdge edge, SurfaceStyle surface, IslandBorderStyle border)
        {
            harness.IslandWindow.ApplyBehaviorPreferences(
                MonitorSelectionMode.Primary,
                null,
                expandOnHover: true,
                hoverExpandDelayMs: 350,
                autoCollapseDelayMs: 450,
                fullscreenBreakthroughAlerts: false,
                style,
                lockIslandPosition: false,
                islandOffsetXDip: 0.0,
                islandFloatingTopOffsetDip: 12.0,
                edge,
                surface,
                border);
            harness.IslandWindow.UpdateLayout();
        }

        // 1. ThinMono: crisp 1px monochrome outline across Collapsed, Expanded, DockedNotch, FloatingPill, EdgeDock, SolidDark & Glassmorphism
        var thinMonoInfo = await host.RunAsync(() =>
        {
            Apply(IslandStyle.DockedNotch, ScreenEdge.Top, SurfaceStyle.SolidDark, IslandBorderStyle.ThinMono);
            var notchPath = (System.Windows.Shapes.Path)harness.IslandWindow.FindName("NotchSurfacePath");
            var glowHost = (FrameworkElement)harness.IslandWindow.FindName("AuroraGlowHost");
            var expectedMono = ((System.Windows.Media.SolidColorBrush)harness.IslandWindow.FindResource("BorderThinMono")).Color;
            var collapsedColor = ((System.Windows.Media.SolidColorBrush)notchPath.Stroke).Color;
            var collapsedThickness = notchPath.StrokeThickness;

            harness.StateManager.RequestUserExpand();
            harness.IslandWindow.UpdateLayout();
            var expandedColor = ((System.Windows.Media.SolidColorBrush)notchPath.Stroke).Color;

            Apply(IslandStyle.FloatingPill, ScreenEdge.Top, SurfaceStyle.Glassmorphism, IslandBorderStyle.ThinMono);
            var floatingGlassFillA = ((System.Windows.Media.SolidColorBrush)notchPath.Fill).Color.A;
            var floatingGlassStroke = ((System.Windows.Media.SolidColorBrush)notchPath.Stroke).Color;

            return (expectedMono, collapsedColor, collapsedThickness, expandedColor, floatingGlassFillA, floatingGlassStroke, glowHost.Visibility, harness.IslandWindow.IsAuroraShimmerActive);
        });
        thinMonoInfo.collapsedColor.Should().Be(thinMonoInfo.expectedMono);
        thinMonoInfo.collapsedThickness.Should().Be(1.0);
        thinMonoInfo.expandedColor.Should().Be(thinMonoInfo.expectedMono);
        thinMonoInfo.floatingGlassFillA.Should().BeLessThan(255);
        thinMonoInfo.floatingGlassStroke.Should().Be(thinMonoInfo.expectedMono);
        thinMonoInfo.Visibility.Should().Be(Visibility.Collapsed);
        thinMonoInfo.IsAuroraShimmerActive.Should().BeFalse();

        // 2. AuroraGlow in DockedNotch + Glassmorphism: multi-stop spectrum stroke, glow host visible, bottom/side padding >= 16 DIP, WM_NCHITTEST click-through in glow margin
        await host.RunAsync(() =>
        {
            harness.StateManager.RequestUserCollapse();
            Apply(IslandStyle.DockedNotch, ScreenEdge.Top, SurfaceStyle.Glassmorphism, IslandBorderStyle.AuroraGlow);
            harness.IslandWindow.ForceCompleteActiveMotionForTesting();
            harness.IslandWindow.UpdateLayout();
        });
        await host.PumpAsync();

        var auroraDocked = await host.RunAsync(() =>
        {
            var notchPath = (System.Windows.Shapes.Path)harness.IslandWindow.FindName("NotchSurfacePath");
            var glowHost = (FrameworkElement)harness.IslandWindow.FindName("AuroraGlowHost");
            var mainHost = (FrameworkElement)harness.IslandWindow.FindName("MainIslandSurfaceHost");
            var gradient = notchPath.Stroke.Should().BeOfType<System.Windows.Media.LinearGradientBrush>().Subject;
            var scale = IslandPositionMath.GetEffectiveDpiScale(harness.PrimaryMonitor.DpiScale);

            var hwnd = harness.IslandWindow.WindowHandle;
            GetWindowRect(hwnd, out var winRect).Should().BeTrue();
            static nint PackScreenPoint(int x, int y) => unchecked((nint)(((y & 0xFFFF) << 16) | (x & 0xFFFF)));
            const int WmNcHitTest = 0x0084;

            var centerInWindow = mainHost.TranslatePoint(new Point(mainHost.ActualWidth * 0.5, mainHost.ActualHeight * 0.5), harness.IslandWindow);
            var leftGlowPadPoint = new Point(4.0, centerInWindow.Y);
            var bottomGlowPadPoint = new Point(centerInWindow.X, harness.IslandWindow.ActualHeight - 4.0);

            var ncCenter = SendMessageW(hwnd, WmNcHitTest, 0, PackScreenPoint(winRect.Left + (int)Math.Round(centerInWindow.X * scale), winRect.Top + (int)Math.Round(centerInWindow.Y * scale)));
            var ncLeftGlow = SendMessageW(hwnd, WmNcHitTest, 0, PackScreenPoint(winRect.Left + (int)Math.Round(leftGlowPadPoint.X * scale), winRect.Top + (int)Math.Round(leftGlowPadPoint.Y * scale)));
            var ncBottomGlow = SendMessageW(hwnd, WmNcHitTest, 0, PackScreenPoint(winRect.Left + (int)Math.Round(bottomGlowPadPoint.X * scale), winRect.Top + (int)Math.Round(bottomGlowPadPoint.Y * scale)));

            return (
                StopCount: gradient.GradientStops.Count,
                StrokeThickness: notchPath.StrokeThickness,
                GlowVisible: glowHost.Visibility == Visibility.Visible,
                Pad: harness.IslandWindow.CurrentPaddingDip,
                ActualW: harness.IslandWindow.ActualWidth,
                ActualH: harness.IslandWindow.ActualHeight,
                SpecW: ConcaveNotchGeometryBuilder.CollapsedSpec.WidthDip,
                SpecH: ConcaveNotchGeometryBuilder.CollapsedSpec.HeightDip,
                ShimmerActive: harness.IslandWindow.IsAuroraShimmerActive,
                NcCenter: ncCenter,
                NcLeftGlow: ncLeftGlow,
                NcBottomGlow: ncBottomGlow);
        });
        auroraDocked.StopCount.Should().Be(5);
        auroraDocked.StrokeThickness.Should().Be(1.5);
        auroraDocked.GlowVisible.Should().BeTrue();
        auroraDocked.Pad.Left.Should().BeGreaterOrEqualTo(16.0);
        auroraDocked.Pad.Bottom.Should().BeGreaterOrEqualTo(16.0);
        auroraDocked.Pad.Top.Should().Be(0.0);
        auroraDocked.ActualW.Should().BeGreaterOrEqualTo(auroraDocked.SpecW + 32.0);
        auroraDocked.ActualH.Should().BeGreaterOrEqualTo(auroraDocked.SpecH + 16.0);
        auroraDocked.ShimmerActive.Should().BeTrue();
        auroraDocked.NcCenter.Should().Be((nint)1);
        auroraDocked.NcLeftGlow.Should().Be((nint)(-1));
        auroraDocked.NcBottomGlow.Should().Be((nint)(-1));

        // 3. AuroraGlow in EdgeDock & Expanded preserves glow + shimmer; toggling ReducedMotion freezes static aurora gradient at Angle 0
        await host.RunAsync(() =>
        {
            Apply(IslandStyle.EdgeDock, ScreenEdge.Right, SurfaceStyle.SolidDark, IslandBorderStyle.AuroraGlow);
            harness.StateManager.RequestUserExpand();
            harness.IslandWindow.UpdateLayout();
        });
        (await host.RunAsync(() => (harness.IslandWindow.IsAuroraShimmerActive, harness.IslandWindow.CurrentPaddingDip.Top >= 14.0)))
            .Should().Be((true, true));

        await host.RunAsync(() =>
        {
            reducedMotion = true;
            harness.PowerMonitor.ReducedMotionChanged += Raise.Event<EventHandler<bool>>(harness.PowerMonitor, true);
            harness.IslandWindow.UpdateLayout();
        });
        await host.PumpAsync();

        var frozen = await host.RunAsync(() =>
        {
            var notchPath = (System.Windows.Shapes.Path)harness.IslandWindow.FindName("NotchSurfacePath");
            var brush = (System.Windows.Media.LinearGradientBrush)notchPath.Stroke;
            var rotate = (System.Windows.Media.RotateTransform)brush.RelativeTransform;
            return (harness.IslandWindow.IsAuroraShimmerActive, rotate.Angle, notchPath.StrokeThickness);
        });
        frozen.Should().Be((false, 0.0, 1.5));

        // 4. Hide for now collapses glow padding cleanly, and swipe-down restores AuroraGlow intact
        await host.RunAsync(() => harness.IslandWindow.HideForNow(immediate: true));
        await host.PumpAsync();
        (await host.RunAsync(() => harness.IslandWindow.CurrentPaddingDip)).Should().Be(new Thickness(0));

        await host.RunAsync(() => harness.IslandWindow.SimulateBumpSwipeForTesting(-18.0, 0.0));
        await host.PumpAsync();
        (await host.RunAsync(() => (harness.IslandWindow.CurrentBorderStyle, harness.IslandWindow.CurrentPaddingDip.Bottom >= 16.0)))
            .Should().Be((IslandBorderStyle.AuroraGlow, true));
    }

    [Fact]
    public async Task SettingsWindow_BorderStyleSelector_UpdatesMiniaturePreviewLive_AndPersistsAllPresets()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "shima-border-settings-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);

        try
        {
            using var host = new StaWpfTestHost();
            await using var harness = await host.RunAsync(() => CreateHarness(host, reducedMotion: true));

            var prefsStore = new AppPreferencesStore(new AtomicConfigStore<AppPreferences>(tempDir));
            var prefsService = new AppPreferencesService(prefsStore, new DpapiSecretStore());
            await prefsService.InitializeAsync();

            var settingsWindow = await host.RunAsync(() =>
            {
                prefsService.PreferencesChanged += (_, updated) => harness.IslandWindow.Dispatcher.BeginInvoke(() =>
                    harness.IslandWindow.ApplyBehaviorPreferences(
                        updated.MonitorSelectionMode,
                        updated.SpecificMonitorDeviceId,
                        updated.ExpandOnHover,
                        updated.HoverExpandDelayMs,
                        updated.AutoCollapseDelayMs,
                        updated.FullscreenBreakthroughAlerts,
                        updated.IslandStyle,
                        updated.LockIslandPosition,
                        updated.IslandOffsetXDip,
                        updated.IslandFloatingTopOffsetDip,
                        updated.DockEdge,
                        updated.SurfaceStyle,
                        updated.BorderStyle));

                var colorService = new ColorProcessingService();
                var appearanceRepo = new AtomicAppearanceConfigRepository(new AtomicConfigStore<AppearanceConfiguration>(tempDir));
                var presetRepo = new AtomicPresetCatalogRepository(new AtomicConfigStore<PresetCatalog>(tempDir));
                var presets = new PresetManager(presetRepo, colorService);
                var themeManager = new AppearanceManager(appearanceRepo, presets, colorService, harness.PinController);
                var sw = new SettingsWindow(
                    themeManager,
                    presets,
                    colorService,
                    prefsService,
                    new DiagnosticLogService(Path.Combine(tempDir, "logs")),
                    powerMonitor: harness.PowerMonitor)
                {
                    Width = 860,
                    Height = 620
                };
                sw.Show();
                sw.SelectSection("Appearance");
                sw.UpdateLayout();
                return sw;
            });
            await host.PumpAsync();

            try
            {
                // 1. Switch to ThinMono -> updates MiniIslandPreviewSurface + persists + updates live IslandWindow
                await host.RunAsync(() =>
                {
                    ((RadioButton)settingsWindow.FindName("AppearanceBorderThinMonoRadio")).IsChecked = true;
                    settingsWindow.UpdateLayout();
                });

                var monoDeadline = DateTime.UtcNow + TimeSpan.FromSeconds(3);
                while (prefsService.Current.BorderStyle != IslandBorderStyle.ThinMono && DateTime.UtcNow < monoDeadline)
                {
                    await Task.Delay(15);
                }
                await host.PumpAsync();

                prefsService.Current.BorderStyle.Should().Be(IslandBorderStyle.ThinMono);
                var monoPreview = await host.RunAsync(() =>
                {
                    var mini = (Border)settingsWindow.FindName("MiniIslandPreviewSurface");
                    var glow = (Border)settingsWindow.FindName("MiniIslandGlowBorder");
                    var caption = (TextBlock)settingsWindow.FindName("AppearanceStageCaptionText");
                    var expectedMono = ((System.Windows.Media.SolidColorBrush)settingsWindow.FindResource("BorderThinMono")).Color;
                    return (((System.Windows.Media.SolidColorBrush)mini.BorderBrush).Color == expectedMono,
                            glow.Visibility,
                            caption.Text,
                            harness.IslandWindow.CurrentBorderStyle);
                });
                monoPreview.Should().Be((true, Visibility.Collapsed, "Docked notch · Top · Solid dark · Thin mono", IslandBorderStyle.ThinMono));

                // 2. Switch to AuroraGlow -> updates MiniIslandPreviewSurface gradient + 1.5px + glow border visible + persists
                await host.RunAsync(() =>
                {
                    ((RadioButton)settingsWindow.FindName("AppearanceBorderAuroraGlowRadio")).IsChecked = true;
                    settingsWindow.UpdateLayout();
                });

                var auroraDeadline = DateTime.UtcNow + TimeSpan.FromSeconds(3);
                while (prefsService.Current.BorderStyle != IslandBorderStyle.AuroraGlow && DateTime.UtcNow < auroraDeadline)
                {
                    await Task.Delay(15);
                }
                await host.PumpAsync();

                prefsService.Current.BorderStyle.Should().Be(IslandBorderStyle.AuroraGlow);
                var auroraPreview = await host.RunAsync(() =>
                {
                    var mini = (Border)settingsWindow.FindName("MiniIslandPreviewSurface");
                    var glow = (Border)settingsWindow.FindName("MiniIslandGlowBorder");
                    var generalGlow = (Border)settingsWindow.FindName("GeneralMiniGlowBorder");
                    var caption = (TextBlock)settingsWindow.FindName("AppearanceStageCaptionText");
                    return (mini.BorderBrush is System.Windows.Media.LinearGradientBrush,
                            mini.BorderThickness.Bottom,
                            glow.Visibility,
                            generalGlow.Visibility,
                            caption.Text,
                            harness.IslandWindow.CurrentBorderStyle);
                });
                auroraPreview.Should().Be((true, 1.5, Visibility.Visible, Visibility.Visible, "Docked notch · Top · Solid dark · Aurora + glow", IslandBorderStyle.AuroraGlow));

                // 3. Switch back to Classic with Glassmorphism -> preserves full-perimeter BorderGlassmorphism rim
                await host.RunAsync(() =>
                {
                    ((RadioButton)settingsWindow.FindName("AppearanceSurfaceGlassRadio")).IsChecked = true;
                    ((RadioButton)settingsWindow.FindName("AppearanceBorderClassicRadio")).IsChecked = true;
                    settingsWindow.UpdateLayout();
                });

                var classicDeadline = DateTime.UtcNow + TimeSpan.FromSeconds(3);
                while ((prefsService.Current.BorderStyle != IslandBorderStyle.Classic || prefsService.Current.SurfaceStyle != SurfaceStyle.Glassmorphism)
                       && DateTime.UtcNow < classicDeadline)
                {
                    await Task.Delay(15);
                }
                await host.PumpAsync();

                var classicPreview = await host.RunAsync(() =>
                {
                    var mini = (Border)settingsWindow.FindName("MiniIslandPreviewSurface");
                    var glow = (Border)settingsWindow.FindName("MiniIslandGlowBorder");
                    var generalGlow = (Border)settingsWindow.FindName("GeneralMiniGlowBorder");
                    return (ReferenceEquals(mini.BorderBrush, settingsWindow.FindResource("BorderGlassmorphism")),
                            glow.Visibility,
                            generalGlow.Visibility,
                            harness.IslandWindow.CurrentBorderStyle,
                            harness.IslandWindow.CurrentSurfaceStyle);
                });
                classicPreview.Should().Be((true, Visibility.Collapsed, Visibility.Collapsed, IslandBorderStyle.Classic, SurfaceStyle.Glassmorphism));
            }
            finally
            {
                await host.RunAsync(() => settingsWindow.Close());
                await host.PumpAsync();
            }
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                TryDeleteDirectoryWithRetry(tempDir);
            }
        }
    }

    [Fact]
    public async Task IslandWindow_ReducedMotionToggle_PropagatesThroughWidgetHostToExpandedNowPlayingWaveform()
    {
        using var host = new StaWpfTestHost();
        var reducedMotion = false;
        await using var harness = await host.RunAsync(() =>
        {
            var h = CreateHarness(host, reducedMotion: false);
            h.PowerMonitor.IsReducedMotionEnabled.Returns(_ => reducedMotion);
            return h;
        });

        var mediaAdapter = Substitute.For<IMediaSessionAdapter>();
        var now = DateTimeOffset.UtcNow;
        var playingSession = new MediaSessionSnapshot
        {
            SourceAppId = "Spotify.exe",
            Title = "Midnight City",
            Artist = "M83",
            PlaybackState = MediaPlaybackState.Playing,
            CanPlayPause = true,
            LastUpdatedUtc = now
        };
        mediaAdapter.CurrentSession.Returns(playingSession);
        var vm = new NowPlayingWidgetViewModel(mediaAdapter);
        vm.ApplySession(playingSession, now);

        await host.RunAsync(() =>
        {
            harness.IslandWindow.SetWidgetSlots(
                [new WidgetSlotItem(NowPlayingWidgetModule.Id, "Now Playing", ContentFactory: () => new NowPlayingView(vm))],
                NowPlayingWidgetModule.Id);
            harness.IslandWindow.Show();
            harness.StateManager.RequestUserExpand();
            harness.IslandWindow.ForceCompleteActiveMotionForTesting();
            harness.IslandWindow.UpdateLayout();
        });
        await host.PumpAsync();

        var initialState = await host.RunAsync(() =>
        {
            var expandedLayer = (FrameworkElement)harness.IslandWindow.FindName("ExpandedLayer");
            var nowPlayingView = FindVisualDescendant<NowPlayingView>(expandedLayer)!;
            var viz = (AudioWaveformVisualizer)nowPlayingView.FindName("ExpandedWaveformVisualizer");
            return (viz.IsReducedMotionEnabled, viz.IsAnimating);
        });
        initialState.Should().Be((false, true));

        // Live toggle ReducedMotion -> freezes ExpandedWaveformVisualizer through WidgetHost
        await host.RunAsync(() =>
        {
            reducedMotion = true;
            harness.PowerMonitor.ReducedMotionChanged += Raise.Event<EventHandler<bool>>(harness.PowerMonitor, true);
            harness.IslandWindow.UpdateLayout();
        });
        await host.PumpAsync();

        var frozenState = await host.RunAsync(() =>
        {
            var expandedLayer = (FrameworkElement)harness.IslandWindow.FindName("ExpandedLayer");
            var nowPlayingView = FindVisualDescendant<NowPlayingView>(expandedLayer)!;
            var viz = (AudioWaveformVisualizer)nowPlayingView.FindName("ExpandedWaveformVisualizer");
            var anyAnimatedScale = Enumerable.Range(0, 5)
                .Select(i => (System.Windows.Media.ScaleTransform)viz.FindName($"BarScale{i}"))
                .Any(s => s.HasAnimatedProperties);
            return (viz.IsReducedMotionEnabled, viz.IsAnimating, anyAnimatedScale);
        });
        frozenState.Should().Be((true, false, false));

        // Restore normal motion -> waveform resumes animating cleanly
        await host.RunAsync(() =>
        {
            reducedMotion = false;
            harness.PowerMonitor.ReducedMotionChanged += Raise.Event<EventHandler<bool>>(harness.PowerMonitor, false);
            harness.IslandWindow.UpdateLayout();
        });
        await host.PumpAsync();

        var resumedState = await host.RunAsync(() =>
        {
            var expandedLayer = (FrameworkElement)harness.IslandWindow.FindName("ExpandedLayer");
            var nowPlayingView = FindVisualDescendant<NowPlayingView>(expandedLayer)!;
            var viz = (AudioWaveformVisualizer)nowPlayingView.FindName("ExpandedWaveformVisualizer");
            return (viz.IsReducedMotionEnabled, viz.IsAnimating);
        });
        resumedState.Should().Be((false, true));
    }

    [Fact]
    public async Task IslandWindow_BorderStyleAuroraGlow_UpdatesCompactAndExpandedAudioWaveformVisualizer_AndRestoresOnClassicOrThinMono()
    {
        using var host = new StaWpfTestHost();
        var reducedMotion = false;
        await using var harness = await host.RunAsync(() =>
        {
            var h = CreateHarness(host, reducedMotion: false);
            h.PowerMonitor.IsReducedMotionEnabled.Returns(_ => reducedMotion);
            return h;
        });

        var mediaAdapter = Substitute.For<IMediaSessionAdapter>();
        var now = DateTimeOffset.UtcNow;
        var playingSession = new MediaSessionSnapshot
        {
            SourceAppId = "Spotify.exe",
            Title = "Midnight City",
            Artist = "M83",
            PlaybackState = MediaPlaybackState.Playing,
            CanPlayPause = true,
            LastUpdatedUtc = now
        };
        mediaAdapter.CurrentSession.Returns(playingSession);
        var vm = new NowPlayingWidgetViewModel(mediaAdapter);
        vm.ApplySession(playingSession, now);

        await host.RunAsync(() =>
        {
            var compactView = new NowPlayingCompactView(vm);
            harness.IslandWindow.SetCompactActiveContent(compactView);
            harness.IslandWindow.SetWidgetSlots(
                [new WidgetSlotItem(NowPlayingWidgetModule.Id, "Now Playing", ContentFactory: () => new NowPlayingView(vm))],
                NowPlayingWidgetModule.Id);
            harness.StateManager.SetCompactActive(NowPlayingWidgetModule.Id, isActive: true, badgeText: "Midnight City");
            harness.IslandWindow.Show();
            harness.IslandWindow.ForceCompleteActiveMotionForTesting();
            harness.IslandWindow.UpdateLayout();
        });
        await host.PumpAsync();

        void ApplyBorderStyle(IslandBorderStyle borderStyle)
        {
            harness.IslandWindow.ApplyBehaviorPreferences(
                MonitorSelectionMode.Primary,
                null,
                expandOnHover: true,
                hoverExpandDelayMs: 350,
                autoCollapseDelayMs: 450,
                fullscreenBreakthroughAlerts: false,
                IslandStyle.FloatingPill,
                lockIslandPosition: false,
                islandOffsetXDip: 0.0,
                islandFloatingTopOffsetDip: 12.0,
                ScreenEdge.Top,
                SurfaceStyle.SolidDark,
                borderStyle);
            harness.IslandWindow.ForceCompleteActiveMotionForTesting();
            harness.IslandWindow.UpdateLayout();
        }

        (bool IsAurora, bool HasGradientBars, bool HasGlow, double BarsOpacity, bool IsAnimating) InspectVisualizer(AudioWaveformVisualizer viz)
        {
            var panel = (Panel)viz.FindName("BarsPanel");
            var bars = Enumerable.Range(0, 5).Select(i => (Border)viz.FindName($"Bar{i}")).ToArray();
            var expectedGlowColor = (System.Windows.Media.Color)harness.IslandWindow.FindResource("AuroraAmbientGlowColor");
            var hasGradientBars = bars.All(b => b.Background is System.Windows.Media.LinearGradientBrush);
            var hasGlow = panel.Effect is System.Windows.Media.Effects.DropShadowEffect dse
                && dse.Color == expectedGlowColor
                && dse.ShadowDepth == 0;
            return (viz.IsAuroraGlowActive, hasGradientBars, hasGlow, panel.Opacity, viz.IsAnimating);
        }

        // 1. AuroraGlow activates Aurora gradient + outer glow on Compact view while playing
        await host.RunAsync(() => ApplyBorderStyle(IslandBorderStyle.AuroraGlow));
        await host.PumpAsync();

        var compactAurora = await host.RunAsync(() =>
        {
            var presenter = (ContentPresenter)harness.IslandWindow.FindName("ActiveCustomContentPresenter");
            var compactView = (NowPlayingCompactView)presenter.Content;
            var viz = (AudioWaveformVisualizer)compactView.FindName("PlayingAccentDot");
            return InspectVisualizer(viz);
        });
        compactAurora.Should().Be((true, true, true, 1.0, true));

        // 2. Expand -> NowPlayingView ExpandedWaveformVisualizer inherits AuroraGlow cleanly while playing
        await host.RunAsync(() =>
        {
            harness.StateManager.RequestUserExpand();
            harness.IslandWindow.ForceCompleteActiveMotionForTesting();
            harness.IslandWindow.UpdateLayout();
        });
        await host.PumpAsync();

        var expandedPlayingAurora = await host.RunAsync(() =>
        {
            var expandedLayer = (FrameworkElement)harness.IslandWindow.FindName("ExpandedLayer");
            var nowPlayingView = FindVisualDescendant<NowPlayingView>(expandedLayer)!;
            var viz = (AudioWaveformVisualizer)nowPlayingView.FindName("ExpandedWaveformVisualizer");
            return InspectVisualizer(viz);
        });
        expandedPlayingAurora.Should().Be((true, true, true, 1.0, true));

        // 3. Paused state dims bars and keeps Aurora brush + glow without animation
        await host.RunAsync(() =>
        {
            vm.ApplySession(playingSession with { PlaybackState = MediaPlaybackState.Paused }, now.AddSeconds(1));
            harness.IslandWindow.UpdateLayout();
        });
        await host.PumpAsync();

        var expandedPausedAurora = await host.RunAsync(() =>
        {
            var expandedLayer = (FrameworkElement)harness.IslandWindow.FindName("ExpandedLayer");
            var nowPlayingView = FindVisualDescendant<NowPlayingView>(expandedLayer)!;
            var viz = (AudioWaveformVisualizer)nowPlayingView.FindName("ExpandedWaveformVisualizer");
            var bar0Scale = ((System.Windows.Media.ScaleTransform)viz.FindName("BarScale0")).ScaleY;
            return (InspectVisualizer(viz), viz.Visibility, bar0Scale);
        });
        expandedPausedAurora.Item1.Should().Be((true, true, true, 0.45, false));
        expandedPausedAurora.Visibility.Should().Be(Visibility.Visible);
        expandedPausedAurora.bar0Scale.Should().BeApproximately(0.25, 0.01);

        // 4. ReducedMotion keeps playing Aurora waveform static without extra animations
        await host.RunAsync(() =>
        {
            vm.ApplySession(playingSession, now.AddSeconds(2));
            reducedMotion = true;
            harness.PowerMonitor.ReducedMotionChanged += Raise.Event<EventHandler<bool>>(harness.PowerMonitor, true);
            harness.IslandWindow.UpdateLayout();
        });
        await host.PumpAsync();

        var expandedReducedAurora = await host.RunAsync(() =>
        {
            var expandedLayer = (FrameworkElement)harness.IslandWindow.FindName("ExpandedLayer");
            var nowPlayingView = FindVisualDescendant<NowPlayingView>(expandedLayer)!;
            var viz = (AudioWaveformVisualizer)nowPlayingView.FindName("ExpandedWaveformVisualizer");
            return InspectVisualizer(viz);
        });
        expandedReducedAurora.Should().Be((true, true, true, 1.0, false));

        // 5. Switch to ThinMono then Classic -> restores AccentBrush and removes glow on both Compact & Expanded waveforms
        await host.RunAsync(() => ApplyBorderStyle(IslandBorderStyle.ThinMono));
        await host.PumpAsync();

        var expandedThinMono = await host.RunAsync(() =>
        {
            var expandedLayer = (FrameworkElement)harness.IslandWindow.FindName("ExpandedLayer");
            var nowPlayingView = FindVisualDescendant<NowPlayingView>(expandedLayer)!;
            var viz = (AudioWaveformVisualizer)nowPlayingView.FindName("ExpandedWaveformVisualizer");
            var panel = (Panel)viz.FindName("BarsPanel");
            var bar0 = (Border)viz.FindName("Bar0");
            return (viz.IsAuroraGlowActive, bar0.Background is System.Windows.Media.SolidColorBrush, panel.Effect is null);
        });
        expandedThinMono.Should().Be((false, true, true));

        await host.RunAsync(() =>
        {
            ApplyBorderStyle(IslandBorderStyle.Classic);
            harness.StateManager.RequestUserCollapse();
            harness.IslandWindow.ForceCompleteActiveMotionForTesting();
            harness.IslandWindow.UpdateLayout();
        });
        await host.PumpAsync();

        var compactClassic = await host.RunAsync(() =>
        {
            var presenter = (ContentPresenter)harness.IslandWindow.FindName("ActiveCustomContentPresenter");
            var compactView = (NowPlayingCompactView)presenter.Content;
            var viz = (AudioWaveformVisualizer)compactView.FindName("PlayingAccentDot");
            var panel = (Panel)viz.FindName("BarsPanel");
            var bar0 = (Border)viz.FindName("Bar0");
            return (viz.IsAuroraGlowActive, bar0.Background is System.Windows.Media.SolidColorBrush, panel.Effect is null);
        });
        compactClassic.Should().Be((false, true, true));
    }

    private static T? FindVisualDescendant<T>(DependencyObject root) where T : DependencyObject
    {
        for (var i = 0; i < System.Windows.Media.VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = System.Windows.Media.VisualTreeHelper.GetChild(root, i);
            if (child is T match)
            {
                return match;
            }

            var nested = FindVisualDescendant<T>(child);
            if (nested is not null)
            {
                return nested;
            }
        }

        return null;
    }

    [Theory]
    [InlineData(1.0)]
    [InlineData(1.5)]
    [InlineData(2.0)]
    public async Task IslandWindow_HitTestAndNcHitTest_PassClicksAroundFloatingCapsuleAndBelowSubPillAcrossDpi(double dpiScale)
    {
        using var host = new StaWpfTestHost();
        await using var harness = await host.RunAsync(() =>
        {
            var customMonitor = new MonitorInfo(
                0x101,
                @"\\.\DISPLAY1",
                new MonitorBounds(0, 0, 1920, 1080),
                new MonitorBounds(0, 0, 1920, 1032),
                dpiScale,
                true);

            var displayMonitor = Substitute.For<IDisplayTopologyMonitor>();
            displayMonitor.GetMonitors().Returns([customMonitor]);
            displayMonitor.GetPrimaryMonitor().Returns(customMonitor);
            displayMonitor.ResolveTargetMonitor(Arg.Any<MonitorSelectionMode>(), Arg.Any<string?>()).Returns(customMonitor);

            var fullscreenDetector = Substitute.For<IFullscreenDetector>();
            fullscreenDetector.IsMonitorFullscreen(Arg.Any<nint>()).Returns(false);
            var hotkeyService = Substitute.For<IGlobalHotkeyService>();
            var powerMonitor = Substitute.For<IPowerAndMotionMonitor>();
            powerMonitor.CurrentPowerProfile.Returns(PowerProfile.AC);
            powerMonitor.IsReducedMotionEnabled.Returns(true);
            powerMonitor.IsSessionLocked.Returns(false);

            var pinController = new OverlayPinController();
            var stateManager = new IslandStateManager(pinController);
            var islandWindow = new IslandWindow(
                stateManager,
                pinController,
                new OverlayWindowAdapter(),
                displayMonitor,
                fullscreenDetector,
                hotkeyService,
                powerMonitor);
            islandWindow.ApplyBehaviorPreferences(
                MonitorSelectionMode.Primary, null, false, 350, 600, false,
                IslandStyle.FloatingPill, lockIslandPosition: false, 0.0, null);
            return new UiTestHarness(
                host,
                customMonitor,
                pinController,
                stateManager,
                fullscreenDetector,
                hotkeyService,
                powerMonitor,
                islandWindow,
                new Window { Width = 200, Height = 120, ShowInTaskbar = false });
        });
        await using var compHarness = await CreateMediaAndDeveloperHarnessAsync(harness);

        await host.RunAsync(() => harness.IslandWindow.Show());
        compHarness.EmitMediaPlaying("Midnight City", "M83");
        compHarness.EmitDeveloperSession(AgentStatus.Working, isFatalError: false);
        await host.PumpAsync();

        var hitResults = await host.RunAsync(() =>
        {
            harness.IslandWindow.UpdateLayout();
            var mainHost = (FrameworkElement)harness.IslandWindow.FindName("MainIslandSurfaceHost");

            var mainCenter = mainHost.TranslatePoint(new Point(mainHost.ActualWidth * 0.5, mainHost.ActualHeight * 0.5), harness.IslandWindow);
            var bottomBarPoint = mainHost.TranslatePoint(new Point(mainHost.ActualWidth * 0.5, mainHost.ActualHeight - 3.0), harness.IslandWindow);
            var outerShadowLeft = new Point(2.0, mainCenter.Y);
            var outerBottomBelowPill = new Point(mainCenter.X, mainHost.TranslatePoint(new Point(0, mainHost.ActualHeight), harness.IslandWindow).Y + 4.0);

            var hwnd = harness.IslandWindow.WindowHandle;
            var rectOk = GetWindowRect(hwnd, out var winRect);
            rectOk.Should().BeTrue();

            static nint PackScreenPoint(int x, int y) => unchecked((nint)(((y & 0xFFFF) << 16) | (x & 0xFFFF)));
            const int WmNcHitTest = 0x0084;

            var ncOuterBottomResult = SendMessageW(
                hwnd,
                WmNcHitTest,
                0,
                PackScreenPoint(
                    winRect.Left + (int)Math.Round(outerBottomBelowPill.X * dpiScale),
                    winRect.Top + (int)Math.Round(outerBottomBelowPill.Y * dpiScale)));
            var ncMainResult = SendMessageW(
                hwnd,
                WmNcHitTest,
                0,
                PackScreenPoint(
                    winRect.Left + (int)Math.Round(mainCenter.X * dpiScale),
                    winRect.Top + (int)Math.Round(mainCenter.Y * dpiScale)));

            return (
                HitMain: harness.IslandWindow.HitTestInteractiveSurfaceDip(mainCenter),
                HitBottomBarArea: harness.IslandWindow.HitTestInteractiveSurfaceDip(bottomBarPoint),
                HitOuterMargin: harness.IslandWindow.HitTestInteractiveSurfaceDip(outerShadowLeft),
                HitOuterBottom: harness.IslandWindow.HitTestInteractiveSurfaceDip(outerBottomBelowPill),
                NcOuterBottomResult: ncOuterBottomResult,
                NcMainResult: ncMainResult);
        });

        hitResults.HitMain.Should().BeTrue();
        hitResults.HitBottomBarArea.Should().BeTrue();
        hitResults.HitOuterMargin.Should().BeFalse();
        hitResults.HitOuterBottom.Should().BeFalse();
        hitResults.NcOuterBottomResult.Should().Be((nint)(-1)); // HTTRANSPARENT
        hitResults.NcMainResult.Should().NotBe((nint)(-1));
    }

    [Fact]
    public async Task IslandWindow_DragLeftRightEdgeSnapAndPullOff_TransitionsBetweenFloatingAndSideEdgeDocksCleanly()
    {
        using var host = new StaWpfTestHost();
        var reducedMotion = true;
        await using var harness = await host.RunAsync(() =>
        {
            var h = CreateHarness(host, reducedMotion: true);
            h.PowerMonitor.IsReducedMotionEnabled.Returns(_ => reducedMotion);
            return h;
        });

        var committed = new List<IslandPositionCommittedEventArgs>();
        await host.RunAsync(() =>
        {
            harness.IslandWindow.PositionCommitted += (_, e) => committed.Add(e);
            harness.IslandWindow.ApplyBehaviorPreferences(
                MonitorSelectionMode.Primary,
                null,
                expandOnHover: false,
                hoverExpandDelayMs: 350,
                autoCollapseDelayMs: 450,
                fullscreenBreakthroughAlerts: false,
                IslandStyle.FloatingPill,
                lockIslandPosition: false,
                islandOffsetXDip: 0.0,
                islandFloatingTopOffsetDip: 140.0,
                ScreenEdge.Top,
                SurfaceStyle.Glassmorphism,
                IslandBorderStyle.AuroraGlow);
            harness.IslandWindow.Show();
            harness.IslandWindow.UpdateLayout();
        });
        await host.PumpAsync();

        var workArea = IslandPositionMath.GetEffectiveWorkArea(harness.PrimaryMonitor);
        var scale = IslandPositionMath.GetEffectiveDpiScale(harness.PrimaryMonitor.DpiScale);
        var workLeftDip = workArea.Left / scale;
        var workRightDip = (workArea.Left + workArea.Width) / scale;

        // 1. Stop outside Left snap zone (capsule 32 DIP from edge, even though AuroraGlow padding extends further left) -> stays FloatingPill
        await host.RunAsync(() =>
        {
            var bounds = harness.IslandWindow.CurrentVisualBoundsDip;
            var dxToStayFloating = (workLeftDip + 32.0) - bounds.Left;
            harness.IslandWindow.SimulateDragGestureForTesting(dxToStayFloating, 0.0);
        });
        await host.PumpAsync();
        (await host.RunAsync(() => harness.IslandWindow.CurrentIslandStyle)).Should().Be(IslandStyle.FloatingPill);

        // 2. Push into Left snap zone (<= 20 DIP from actual capsule left edge) -> snaps to EdgeDock on ScreenEdge.Left
        await host.RunAsync(() =>
        {
            var bounds = harness.IslandWindow.CurrentVisualBoundsDip;
            var dxToSnapLeft = workLeftDip - bounds.Left;
            harness.IslandWindow.SimulateDragGestureForTesting(dxToSnapLeft, 20.0);
        });
        await host.PumpAsync();

        var afterLeftSnap = await host.RunAsync(() => (
            harness.IslandWindow.CurrentIslandStyle,
            harness.IslandWindow.CurrentDockEdge,
            harness.IslandWindow.CurrentVisualBoundsDip));
        afterLeftSnap.CurrentIslandStyle.Should().Be(IslandStyle.EdgeDock);
        afterLeftSnap.CurrentDockEdge.Should().Be(ScreenEdge.Left);
        afterLeftSnap.CurrentVisualBoundsDip.Left.Should().BeApproximately(workLeftDip, 1.0);
        committed[^1].NewStyle.Should().Be(IslandStyle.EdgeDock);
        committed[^1].NewDockEdge.Should().Be(ScreenEdge.Left);

        // 3. Drag vertically along Left edge without pulling inward -> remains Left EdgeDock
        await host.RunAsync(() => harness.IslandWindow.SimulateDragGestureForTesting(0.0, 90.0));
        await host.PumpAsync();
        (await host.RunAsync(() => (
            harness.IslandWindow.CurrentIslandStyle,
            harness.IslandWindow.CurrentDockEdge,
            harness.IslandWindow.CurrentVisualBoundsDip.Top))).Should().Match<(IslandStyle, ScreenEdge, double)>(x =>
                x.Item1 == IslandStyle.EdgeDock
                && x.Item2 == ScreenEdge.Left
                && x.Item3 > afterLeftSnap.CurrentVisualBoundsDip.Top + 40.0);

        // 4. Pull inward off Left edge (>= 24 DIP) -> detaches cleanly into horizontal FloatingPill
        await host.RunAsync(() => harness.IslandWindow.SimulateDragGestureForTesting(140.0, 0.0));
        await host.PumpAsync();
        (await host.RunAsync(() => harness.IslandWindow.CurrentIslandStyle)).Should().Be(IslandStyle.FloatingPill);
        committed[^1].NewStyle.Should().Be(IslandStyle.FloatingPill);
        committed[^1].FloatingTopOffsetDip.Should().NotBeNull();

        // 5. Drag far right into Right snap zone -> snaps to EdgeDock on ScreenEdge.Right
        await host.RunAsync(() => harness.IslandWindow.SimulateDragGestureForTesting(4000.0, 0.0));
        await host.PumpAsync();
        var afterRightSnap = await host.RunAsync(() => (
            harness.IslandWindow.CurrentIslandStyle,
            harness.IslandWindow.CurrentDockEdge,
            harness.IslandWindow.CurrentVisualBoundsDip));
        afterRightSnap.CurrentIslandStyle.Should().Be(IslandStyle.EdgeDock);
        afterRightSnap.CurrentDockEdge.Should().Be(ScreenEdge.Right);
        afterRightSnap.CurrentVisualBoundsDip.Right.Should().BeApproximately(workRightDip, 1.0);
        committed[^1].NewStyle.Should().Be(IslandStyle.EdgeDock);
        committed[^1].NewDockEdge.Should().Be(ScreenEdge.Right);

        // 6. Pull inward left off Right edge (>= 24 DIP) -> detaches cleanly to FloatingPill
        await host.RunAsync(() => harness.IslandWindow.SimulateDragGestureForTesting(-140.0, 0.0));
        await host.PumpAsync();
        (await host.RunAsync(() => harness.IslandWindow.CurrentIslandStyle)).Should().Be(IslandStyle.FloatingPill);
        committed[^1].NewStyle.Should().Be(IslandStyle.FloatingPill);

        // 7. Push up to Top center -> still snaps cleanly into Top DockedNotch
        await host.RunAsync(() =>
        {
            var bounds = harness.IslandWindow.CurrentVisualBoundsDip;
            var centerX = workLeftDip + (workArea.Width / scale) * 0.5;
            var dxToCenter = centerX - (bounds.Left + bounds.Width * 0.5);
            harness.IslandWindow.SimulateDragGestureForTesting(dxToCenter, -2000.0);
        });
        await host.PumpAsync();
        (await host.RunAsync(() => (
            harness.IslandWindow.CurrentIslandStyle,
            harness.IslandWindow.CurrentDockEdge))).Should().Be((IslandStyle.DockedNotch, ScreenEdge.Top));
    }

    [Fact]
    public async Task IslandWindow_LeftAndRightEdgeDockRightClick_OpensInwardContextMenuCleanly_AndHideForNowTucksVerticalBump()
    {
        using var host = new StaWpfTestHost();
        await using var harness = await host.RunAsync(() => CreateHarness(host, reducedMotion: true));

        await host.RunAsync(() =>
        {
            harness.IslandWindow.ApplyBehaviorPreferences(
                MonitorSelectionMode.Primary,
                null,
                expandOnHover: true,
                hoverExpandDelayMs: 350,
                autoCollapseDelayMs: 450,
                fullscreenBreakthroughAlerts: false,
                IslandStyle.EdgeDock,
                lockIslandPosition: false,
                islandOffsetXDip: 0.0,
                islandFloatingTopOffsetDip: null,
                ScreenEdge.Left,
                SurfaceStyle.Glassmorphism,
                IslandBorderStyle.AuroraGlow);
            harness.IslandWindow.Show();
            harness.IslandWindow.UpdateLayout();
        });
        await host.PumpAsync();

        // 1. Left EdgeDock idle right-click -> opens inward to Right of Left-docked pill
        var leftMenu = await host.RunAsync(() =>
        {
            harness.IslandWindow.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Right)
            {
                RoutedEvent = UIElement.MouseRightButtonUpEvent,
                Source = harness.IslandWindow
            });
            var cm = harness.IslandWindow.ContextMenu!;
            var labels = cm.Items.OfType<MenuItem>().Select(m => m.Header?.ToString()).ToArray();
            return (cm.IsOpen, cm.Placement, cm.HorizontalOffset, ReferenceEquals(cm.PlacementTarget, harness.IslandWindow.FindName("MainIslandSurfaceHost")), labels);
        });
        leftMenu.IsOpen.Should().BeTrue();
        leftMenu.Placement.Should().Be(PlacementMode.Right);
        leftMenu.HorizontalOffset.Should().BeGreaterThan(0);
        leftMenu.Item4.Should().BeTrue();
        leftMenu.labels.Should().BeEquivalentTo(["Hide for now", "Settings", "Notifications", "Quit Shima"]);

        // Hide for now -> tucks vertical 8x24 bump flush against Left monitor edge & swiping right restores cleanly
        var leftBump = await host.RunAsync(() =>
        {
            var cm = harness.IslandWindow.ContextMenu!;
            var hideItem = cm.Items.OfType<MenuItem>().First(m => Equals(m.Header, "Hide for now"));
            hideItem.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent, hideItem));
            cm.IsOpen = false;
            harness.IslandWindow.UpdateLayout();
            var bump = (Border)harness.IslandWindow.FindName("SwallowedBumpHandle");
            return (harness.IslandWindow.IsSwallowed, bump.Width, bump.Height, harness.IslandWindow.CurrentVisualBoundsDip.Left);
        });
        leftBump.IsSwallowed.Should().BeTrue();
        leftBump.Width.Should().Be(8);
        leftBump.Height.Should().Be(24);
        var restoredLeft = await host.RunAsync(() => harness.IslandWindow.SimulateBumpSwipeForTesting(24.0, 0.0) && !harness.IslandWindow.IsSwallowed);
        restoredLeft.Should().BeTrue();

        // 2. Right EdgeDock idle right-click -> opens inward to Left of Right-docked pill (never off-screen)
        await host.RunAsync(() =>
        {
            harness.IslandWindow.ApplyBehaviorPreferences(
                MonitorSelectionMode.Primary,
                null,
                expandOnHover: true,
                hoverExpandDelayMs: 350,
                autoCollapseDelayMs: 450,
                fullscreenBreakthroughAlerts: false,
                IslandStyle.EdgeDock,
                lockIslandPosition: false,
                islandOffsetXDip: 0.0,
                islandFloatingTopOffsetDip: null,
                ScreenEdge.Right,
                SurfaceStyle.SolidDark,
                IslandBorderStyle.Classic);
            harness.IslandWindow.UpdateLayout();
        });
        await host.PumpAsync();

        var rightMenu = await host.RunAsync(() =>
        {
            harness.IslandWindow.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Right)
            {
                RoutedEvent = UIElement.MouseRightButtonUpEvent,
                Source = harness.IslandWindow
            });
            var cm = harness.IslandWindow.ContextMenu!;
            return (cm.IsOpen, cm.Placement, cm.HorizontalOffset, ReferenceEquals(cm.PlacementTarget, harness.IslandWindow.FindName("MainIslandSurfaceHost")));
        });
        rightMenu.IsOpen.Should().BeTrue();
        rightMenu.Placement.Should().Be(PlacementMode.Left);
        rightMenu.HorizontalOffset.Should().BeLessThan(0);
        rightMenu.Item4.Should().BeTrue();

        var rightHideRestore = await host.RunAsync(() =>
        {
            var cm = harness.IslandWindow.ContextMenu!;
            var hideItem = cm.Items.OfType<MenuItem>().First(m => Equals(m.Header, "Hide for now"));
            hideItem.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent, hideItem));
            cm.IsOpen = false;
            harness.IslandWindow.UpdateLayout();
            var bump = (Border)harness.IslandWindow.FindName("SwallowedBumpHandle");
            var wasSwallowed = harness.IslandWindow.IsSwallowed && bump.Width == 8 && bump.Height == 24;
            var restored = harness.IslandWindow.SimulateBumpSwipeForTesting(-24.0, 0.0) && !harness.IslandWindow.IsSwallowed;
            return wasSwallowed && restored;
        });
        rightHideRestore.Should().BeTrue();
    }

    [Fact]
    public async Task NowPlayingView_BorderStyleAuroraGlow_StylesSeekBarWithAuroraAndGlow_AndRestoresOnClassicOrThinMono()
    {
        using var host = new StaWpfTestHost();
        var reducedMotion = false;
        await using var harness = await host.RunAsync(() =>
        {
            var h = CreateHarness(host, reducedMotion: false);
            h.PowerMonitor.IsReducedMotionEnabled.Returns(_ => reducedMotion);
            return h;
        });

        var mediaAdapter = Substitute.For<IMediaSessionAdapter>();
        var vm = new NowPlayingWidgetViewModel(mediaAdapter);
        var now = DateTimeOffset.UtcNow;
        vm.ApplySession(
            new MediaSessionSnapshot
            {
                SourceAppId = "Spotify.exe",
                Title = "Midnight City",
                Artist = "M83",
                PlaybackState = MediaPlaybackState.Playing,
                IsPlaybackPositionEnabled = true,
                Duration = TimeSpan.FromMinutes(4),
                Position = TimeSpan.FromMinutes(1),
                CanPlayPause = true,
                CanSkipNext = true,
                CanSkipPrevious = true,
                LastUpdatedUtc = now
            },
            now);

        await host.RunAsync(() =>
        {
            var view = new NowPlayingView(vm);
            harness.IslandWindow.SetWidgetSlots(
                [new WidgetSlotItem(NowPlayingWidgetModule.Id, "Now Playing", view)],
                NowPlayingWidgetModule.Id);
            harness.IslandWindow.ApplyBehaviorPreferences(
                MonitorSelectionMode.Primary,
                null,
                expandOnHover: false,
                hoverExpandDelayMs: 350,
                autoCollapseDelayMs: 450,
                fullscreenBreakthroughAlerts: false,
                IslandStyle.FloatingPill,
                lockIslandPosition: false,
                0.0,
                12.0,
                ScreenEdge.Top,
                SurfaceStyle.SolidDark,
                IslandBorderStyle.AuroraGlow);
            harness.IslandWindow.Show();
            harness.StateManager.RequestUserExpand();
            harness.IslandWindow.ForceCompleteActiveMotionForTesting();
            harness.IslandWindow.UpdateLayout();
        });
        await host.PumpAsync();

        (bool IsAurora, bool FillIsGradient, bool HasGlow, bool ThumbStrokeIsGradient) InspectSeekBar()
        {
            var expandedLayer = (FrameworkElement)harness.IslandWindow.FindName("ExpandedLayer");
            var view = FindVisualDescendant<NowPlayingView>(expandedLayer)!;
            var slider = (Slider)view.FindName("SeekSlider");
            slider.ApplyTemplate();
            var track = (Track)slider.Template.FindName("PART_Track", slider);
            track.DecreaseRepeatButton.ApplyTemplate();
            var fillBorder = (Border)track.DecreaseRepeatButton.Template.FindName("SeekFillBorder", track.DecreaseRepeatButton);
            track.Thumb.ApplyTemplate();
            var thumbEllipse = (System.Windows.Shapes.Ellipse)track.Thumb.Template.FindName("SeekThumbEllipse", track.Thumb);
            var expectedGlowColor = (System.Windows.Media.Color)harness.IslandWindow.FindResource("AuroraAmbientGlowColor");
            var hasGlow = fillBorder.Effect is System.Windows.Media.Effects.DropShadowEffect dse
                && dse.Color == expectedGlowColor
                && dse.ShadowDepth == 0;
            return (
                view.IsAuroraGlowActive,
                fillBorder.Background is System.Windows.Media.LinearGradientBrush,
                hasGlow,
                thumbEllipse.Stroke is System.Windows.Media.LinearGradientBrush);
        }

        // 1. AuroraGlow activates horizontal Aurora gradient + matching outer glow + Aurora thumb rim
        (await host.RunAsync(InspectSeekBar)).Should().Be((true, true, true, true));

        // 2. Reduced Motion keeps static Aurora gradient + glow without extra shimmer
        await host.RunAsync(() =>
        {
            reducedMotion = true;
            harness.PowerMonitor.ReducedMotionChanged += Raise.Event<EventHandler<bool>>(harness.PowerMonitor, true);
            harness.IslandWindow.UpdateLayout();
        });
        await host.PumpAsync();
        (await host.RunAsync(InspectSeekBar)).Should().Be((true, true, true, true));

        // 3. Switch to ThinMono then Classic -> restores AccentBrush solid fill and clears DropShadowEffect cleanly
        await host.RunAsync(() =>
        {
            harness.IslandWindow.ApplyBehaviorPreferences(
                MonitorSelectionMode.Primary, null, false, 350, 450, false,
                IslandStyle.FloatingPill, false, 0.0, 12.0, ScreenEdge.Top, SurfaceStyle.SolidDark, IslandBorderStyle.ThinMono);
            harness.IslandWindow.UpdateLayout();
        });
        await host.PumpAsync();
        (await host.RunAsync(InspectSeekBar)).Should().Be((false, false, false, false));

        await host.RunAsync(() =>
        {
            harness.IslandWindow.ApplyBehaviorPreferences(
                MonitorSelectionMode.Primary, null, false, 350, 450, false,
                IslandStyle.FloatingPill, false, 0.0, 12.0, ScreenEdge.Top, SurfaceStyle.SolidDark, IslandBorderStyle.Classic);
            harness.IslandWindow.UpdateLayout();
        });
        await host.PumpAsync();
        (await host.RunAsync(InspectSeekBar)).Should().Be((false, false, false, false));
    }

    [Theory]
    [InlineData(ScreenEdge.Left)]
    [InlineData(ScreenEdge.Right)]
    public async Task IslandWindow_SideEdgeDock_RendersVerticalCapsuleWhenCollapsedAndCompact_AndHorizontalWhenExpanded(ScreenEdge edge)
    {
        using var host = new StaWpfTestHost();
        var reducedMotion = false;
        await using var harness = await host.RunAsync(() =>
        {
            var h = CreateHarness(host, reducedMotion: false);
            h.PowerMonitor.IsReducedMotionEnabled.Returns(_ => reducedMotion);
            return h;
        });

        await using var compHarness = await CreateMediaAndDeveloperHarnessAsync(harness);

        var workArea = IslandPositionMath.GetEffectiveWorkArea(harness.PrimaryMonitor);
        var scale = IslandPositionMath.GetEffectiveDpiScale(harness.PrimaryMonitor.DpiScale);
        var workLeftDip = workArea.Left / scale;
        var workRightDip = (workArea.Left + workArea.Width) / scale;

        await host.RunAsync(() =>
        {
            harness.IslandWindow.ApplyBehaviorPreferences(
                MonitorSelectionMode.Primary,
                null,
                expandOnHover: false,
                hoverExpandDelayMs: 350,
                autoCollapseDelayMs: 450,
                fullscreenBreakthroughAlerts: false,
                IslandStyle.EdgeDock,
                lockIslandPosition: false,
                islandOffsetXDip: 0.0,
                islandFloatingTopOffsetDip: null,
                edge,
                SurfaceStyle.Glassmorphism,
                IslandBorderStyle.AuroraGlow);
            harness.IslandWindow.Show();
            harness.IslandWindow.ForceCompleteActiveMotionForTesting();
            harness.IslandWindow.UpdateLayout();
        });
        await host.PumpAsync();

        // a) Idle state on Left/Right edge renders a slim vertical capsule flush to the screen edge
        var idleBounds = await host.RunAsync(() =>
        {
            var mainHost = (FrameworkElement)harness.IslandWindow.FindName("MainIslandSurfaceHost");
            var notchPath = (System.Windows.Shapes.Path)harness.IslandWindow.FindName("NotchSurfacePath");
            return (harness.IslandWindow.CurrentVisualBoundsDip, mainHost.ActualWidth, mainHost.ActualHeight, notchPath.Data.Bounds);
        });
        idleBounds.CurrentVisualBoundsDip.Height.Should().BeGreaterThan(idleBounds.CurrentVisualBoundsDip.Width);
        idleBounds.ActualHeight.Should().BeGreaterThan(idleBounds.ActualWidth);
        idleBounds.Bounds.Top.Should().BeGreaterOrEqualTo(1.0);
        if (edge == ScreenEdge.Left)
        {
            idleBounds.CurrentVisualBoundsDip.Left.Should().BeApproximately(workLeftDip, 1.0);
        }
        else
        {
            idleBounds.CurrentVisualBoundsDip.Right.Should().BeApproximately(workRightDip, 1.0);
        }

        // b) Active Now Playing renders vertical compact pill (artwork + vertical waveform, no wide title strip)
        compHarness.EmitMediaPlaying("Extremely Long Song Title That Must Not Widen Side Capsule", "Artist");
        await Task.Delay(250);
        await host.PumpAsync();

        var activeCompact = await host.RunAsync(() =>
        {
            harness.IslandWindow.ForceCompleteActiveMotionForTesting();
            harness.IslandWindow.UpdateLayout();
            var presenter = (ContentPresenter)harness.IslandWindow.FindName("ActiveCustomContentPresenter");
            var compactView = (NowPlayingCompactView)presenter.Content;
            var horiz = (FrameworkElement)compactView.FindName("HorizontalLayout");
            var vert = (FrameworkElement)compactView.FindName("VerticalLayout");
            var vertWaveform = (AudioWaveformVisualizer)compactView.FindName("VerticalPlayingAccentDot");
            return (
                harness.StateManager.CurrentState,
                harness.IslandWindow.CurrentVisualBoundsDip,
                compactView.IsVerticalOrientation,
                horiz.Visibility,
                vert.Visibility,
                vertWaveform.IsAuroraGlowActive);
        });
        activeCompact.CurrentState.Should().Be(IslandShellState.Active);
        activeCompact.CurrentVisualBoundsDip.Height.Should().BeGreaterThan(activeCompact.CurrentVisualBoundsDip.Width);
        activeCompact.IsVerticalOrientation.Should().BeTrue();
        activeCompact.Item4.Should().Be(Visibility.Collapsed);
        activeCompact.Item5.Should().Be(Visibility.Visible);
        activeCompact.IsAuroraGlowActive.Should().BeTrue();

        // c) Expanding switches to horizontal panel anchored to the docked edge; collapsing returns cleanly to vertical
        await host.RunAsync(() =>
        {
            harness.StateManager.RequestUserExpand();
            harness.IslandWindow.ForceCompleteActiveMotionForTesting();
            harness.IslandWindow.UpdateLayout();
        });
        await host.PumpAsync();

        var expandedBounds = await host.RunAsync(() => harness.IslandWindow.CurrentVisualBoundsDip);
        expandedBounds.Width.Should().BeGreaterThan(expandedBounds.Height);
        if (edge == ScreenEdge.Left)
        {
            expandedBounds.Left.Should().BeApproximately(workLeftDip, 1.0);
        }
        else
        {
            expandedBounds.Right.Should().BeApproximately(workRightDip, 1.0);
        }

        // Animated collapse mid-flight and post-completion never revert to a wide horizontal pill
        await host.RunAsync(() => harness.StateManager.RequestUserCollapse());
        await host.PumpAsync();
        var midCollapseMain = await host.RunAsync(() =>
        {
            var mainHost = (FrameworkElement)harness.IslandWindow.FindName("MainIslandSurfaceHost");
            return (mainHost.Width, mainHost.Height);
        });
        midCollapseMain.Height.Should().BeGreaterThan(midCollapseMain.Width);

        await Task.Delay(250);
        await host.PumpAsync();
        var collapsedBack = await host.RunAsync(() => harness.IslandWindow.CurrentVisualBoundsDip);
        collapsedBack.Height.Should().BeGreaterThan(collapsedBack.Width);
        if (edge == ScreenEdge.Left)
        {
            collapsedBack.Left.Should().BeApproximately(workLeftDip, 1.0);
        }
        else
        {
            collapsedBack.Right.Should().BeApproximately(workRightDip, 1.0);
        }

        // Reduced Motion switches instantaneously between horizontal expanded & vertical compact
        await host.RunAsync(() =>
        {
            reducedMotion = true;
            harness.PowerMonitor.ReducedMotionChanged += Raise.Event<EventHandler<bool>>(harness.PowerMonitor, true);
            harness.StateManager.RequestUserExpand();
            harness.IslandWindow.UpdateLayout();
        });
        await host.PumpAsync();
        (await host.RunAsync(() =>
        {
            var b = harness.IslandWindow.CurrentVisualBoundsDip;
            return b.Width > b.Height;
        })).Should().BeTrue();

        await host.RunAsync(() =>
        {
            harness.StateManager.RequestUserCollapse();
            harness.IslandWindow.UpdateLayout();
        });
        await host.PumpAsync();
        (await host.RunAsync(() =>
        {
            var b = harness.IslandWindow.CurrentVisualBoundsDip;
            return b.Height > b.Width;
        })).Should().BeTrue();
    }

    [Fact]
    public void ConcaveNotchGeometryBuilder_SideEdge_GeneratesValidConcaveShoulderPathsForLeftAndRight_AndPreservesTopAndFloating()
    {
        var strokePen = new System.Windows.Media.Pen(System.Windows.Media.Brushes.White, 1.0);
        strokePen.Freeze();

        // 1. Collapsed vertical capsule (Left & Right)
        var leftCollapsed = ConcaveNotchGeometryBuilder.BuildSideEdge(ConcaveNotchGeometryBuilder.CollapsedSideSpec, ScreenEdge.Left);
        leftCollapsed.IsEmpty().Should().BeFalse();
        leftCollapsed.Bounds.Left.Should().BeApproximately(0.0, 0.01);
        leftCollapsed.Bounds.Right.Should().BeApproximately(27.0, 0.01);
        leftCollapsed.Bounds.Top.Should().BeApproximately(1.0, 0.01);
        leftCollapsed.Bounds.Bottom.Should().BeApproximately(135.0, 0.01);
        leftCollapsed.FillContains(new Point(6.0, 2.0)).Should().BeFalse("top-left concave shoulder cutout must remain outside");
        leftCollapsed.FillContains(new Point(6.0, 134.0)).Should().BeFalse("bottom-left concave shoulder cutout must remain outside");
        leftCollapsed.FillContains(new Point(0.5, 7.0)).Should().BeTrue("flared shoulder near left edge must be filled");
        leftCollapsed.FillContains(new Point(14.0, 68.0)).Should().BeTrue();
        leftCollapsed.FillContains(new Point(26.0, 14.0)).Should().BeFalse("top-right inward corner must be rounded");
        leftCollapsed.StrokeContains(strokePen, new Point(0.0, 68.0)).Should().BeFalse("flush left screen edge must be unstroked");
        leftCollapsed.StrokeContains(strokePen, new Point(27.0, 68.0)).Should().BeTrue("inward edge must be stroked");

        var rightCollapsed = ConcaveNotchGeometryBuilder.BuildSideEdge(ConcaveNotchGeometryBuilder.CollapsedSideSpec, ScreenEdge.Right);
        rightCollapsed.IsEmpty().Should().BeFalse();
        rightCollapsed.Bounds.Left.Should().BeApproximately(1.0, 0.01);
        rightCollapsed.Bounds.Right.Should().BeApproximately(28.0, 0.01);
        rightCollapsed.Bounds.Top.Should().BeApproximately(1.0, 0.01);
        rightCollapsed.Bounds.Bottom.Should().BeApproximately(135.0, 0.01);
        rightCollapsed.FillContains(new Point(22.0, 2.0)).Should().BeFalse("top-right concave shoulder cutout must remain outside");
        rightCollapsed.FillContains(new Point(22.0, 134.0)).Should().BeFalse("bottom-right concave shoulder cutout must remain outside");
        rightCollapsed.FillContains(new Point(27.5, 7.0)).Should().BeTrue("flared shoulder near right edge must be filled");
        rightCollapsed.FillContains(new Point(14.0, 68.0)).Should().BeTrue();
        rightCollapsed.FillContains(new Point(2.0, 14.0)).Should().BeFalse("top-left inward corner must be rounded");
        rightCollapsed.StrokeContains(strokePen, new Point(28.0, 68.0)).Should().BeFalse("flush right screen edge must be unstroked");
        rightCollapsed.StrokeContains(strokePen, new Point(1.0, 68.0)).Should().BeTrue("inward edge must be stroked");

        // 2. Active & Expanded horizontal panels anchored to Left & Right edges
        var leftActive = ConcaveNotchGeometryBuilder.BuildSideEdge(ConcaveNotchGeometryBuilder.ActiveSideSpec, ScreenEdge.Left);
        leftActive.IsEmpty().Should().BeFalse();
        leftActive.FillContains(new Point(6.0, 2.0)).Should().BeFalse();
        leftActive.FillContains(new Point(0.5, 7.0)).Should().BeTrue();

        var leftExpanded = ConcaveNotchGeometryBuilder.BuildSideEdge(ConcaveNotchGeometryBuilder.ExpandedSpec, ScreenEdge.Left);
        leftExpanded.IsEmpty().Should().BeFalse();
        leftExpanded.Bounds.Left.Should().BeApproximately(0.0, 0.01);
        leftExpanded.Bounds.Right.Should().BeApproximately(443.0, 0.01);
        leftExpanded.FillContains(new Point(8.0, 2.0)).Should().BeFalse();
        leftExpanded.FillContains(new Point(0.5, 9.0)).Should().BeTrue();
        leftExpanded.FillContains(new Point(441.0, 18.0)).Should().BeFalse();

        var rightExpanded = ConcaveNotchGeometryBuilder.BuildSideEdge(ConcaveNotchGeometryBuilder.ExpandedSpec, ScreenEdge.Right);
        rightExpanded.IsEmpty().Should().BeFalse();
        rightExpanded.Bounds.Left.Should().BeApproximately(1.0, 0.01);
        rightExpanded.Bounds.Right.Should().BeApproximately(444.0, 0.01);
        rightExpanded.FillContains(new Point(436.0, 2.0)).Should().BeFalse();
        rightExpanded.FillContains(new Point(443.5, 9.0)).Should().BeTrue();
        rightExpanded.FillContains(new Point(3.0, 18.0)).Should().BeFalse();

        // 3. Top DockedNotch & FloatingPill remain unchanged
        var topDocked = ConcaveNotchGeometryBuilder.Build(ConcaveNotchGeometryBuilder.CollapsedSpec, 0.0);
        topDocked.Bounds.Left.Should().BeApproximately(0.0, 0.01);
        topDocked.Bounds.Right.Should().BeApproximately(136.0, 0.01);
        topDocked.Bounds.Top.Should().BeApproximately(0.0, 0.01);
        topDocked.FillContains(new Point(2.0, 6.0)).Should().BeFalse();

        var floating = ConcaveNotchGeometryBuilder.Build(ConcaveNotchGeometryBuilder.CollapsedSpec, 1.0);
        floating.Bounds.Left.Should().BeApproximately(13.0, 0.01);
        floating.Bounds.Right.Should().BeApproximately(123.0, 0.01);
        floating.Bounds.Top.Should().BeApproximately(1.0, 0.01);
    }

    [Theory]
    [InlineData(ScreenEdge.Left)]
    [InlineData(ScreenEdge.Right)]
    public async Task IslandWindow_LeftAndRightEdgeDock_AppliesConcaveNotchGeometry_BorderStyles_AndGlowPadding(ScreenEdge edge)
    {
        using var host = new StaWpfTestHost();
        await using var harness = await host.RunAsync(() => CreateHarness(host, reducedMotion: true));

        var workArea = IslandPositionMath.GetEffectiveWorkArea(harness.PrimaryMonitor);
        var scale = IslandPositionMath.GetEffectiveDpiScale(harness.PrimaryMonitor.DpiScale);
        var workLeftDip = workArea.Left / scale;
        var workRightDip = (workArea.Left + workArea.Width) / scale;

        void Apply(SurfaceStyle surface, IslandBorderStyle border)
        {
            harness.IslandWindow.ApplyBehaviorPreferences(
                MonitorSelectionMode.Primary,
                null,
                expandOnHover: false,
                hoverExpandDelayMs: 350,
                autoCollapseDelayMs: 450,
                fullscreenBreakthroughAlerts: false,
                IslandStyle.EdgeDock,
                lockIslandPosition: false,
                islandOffsetXDip: 0.0,
                islandFloatingTopOffsetDip: null,
                edge,
                surface,
                border);
            harness.IslandWindow.UpdateLayout();
        }

        await host.RunAsync(() =>
        {
            Apply(SurfaceStyle.Glassmorphism, IslandBorderStyle.AuroraGlow);
            harness.IslandWindow.Show();
            harness.IslandWindow.UpdateLayout();
        });
        await host.PumpAsync();

        // 1. Collapsed vertical capsule: concave path on surface/shadow/glow, generous top/bottom glow padding, cutout hit-test transparent
        var collapsedInfo = await host.RunAsync(() =>
        {
            var mainHost = (FrameworkElement)harness.IslandWindow.FindName("MainIslandSurfaceHost");
            var notchPath = (System.Windows.Shapes.Path)harness.IslandWindow.FindName("NotchSurfacePath");
            var shadowPath = (System.Windows.Shapes.Path)harness.IslandWindow.FindName("IslandShadowPath");
            var glowPath = (System.Windows.Shapes.Path)harness.IslandWindow.FindName("AuroraGlowPath");
            var glowHost = (FrameworkElement)harness.IslandWindow.FindName("AuroraGlowHost");
            var shadowHost = (FrameworkElement)harness.IslandWindow.FindName("IslandShadowHost");

            var cutoutX = edge == ScreenEdge.Left ? 6.0 : ConcaveNotchGeometryBuilder.CollapsedSideSpec.WidthDip - 6.0;
            var flareX = edge == ScreenEdge.Left ? 0.5 : ConcaveNotchGeometryBuilder.CollapsedSideSpec.WidthDip - 0.5;
            var cutoutWinPt = mainHost.TranslatePoint(new Point(cutoutX, 2.0), harness.IslandWindow);
            var flareWinPt = mainHost.TranslatePoint(new Point(flareX, 7.0), harness.IslandWindow);
            var centerWinPt = mainHost.TranslatePoint(new Point(mainHost.ActualWidth * 0.5, mainHost.ActualHeight * 0.5), harness.IslandWindow);

            var hwnd = harness.IslandWindow.WindowHandle;
            GetWindowRect(hwnd, out var winRect).Should().BeTrue();
            static nint PackScreenPoint(int x, int y) => unchecked((nint)(((y & 0xFFFF) << 16) | (x & 0xFFFF)));
            const int WmNcHitTest = 0x0084;
            var ncCutout = SendMessageW(hwnd, WmNcHitTest, 0, PackScreenPoint(winRect.Left + (int)Math.Round(cutoutWinPt.X * scale), winRect.Top + (int)Math.Round(cutoutWinPt.Y * scale)));
            var ncCenter = SendMessageW(hwnd, WmNcHitTest, 0, PackScreenPoint(winRect.Left + (int)Math.Round(centerWinPt.X * scale), winRect.Top + (int)Math.Round(centerWinPt.Y * scale)));

            return (
                SameShadowGeom: ReferenceEquals(notchPath.Data, shadowPath.Data),
                SameGlowGeom: ReferenceEquals(notchPath.Data, glowPath.Data),
                GlowVisible: glowHost.Visibility == Visibility.Visible,
                Pad: harness.IslandWindow.CurrentPaddingDip,
                VisualBounds: harness.IslandWindow.CurrentVisualBoundsDip,
                HitCutout: harness.IslandWindow.HitTestInteractiveSurfaceDip(cutoutWinPt),
                HitFlare: harness.IslandWindow.HitTestInteractiveSurfaceDip(flareWinPt),
                HitCenter: harness.IslandWindow.HitTestInteractiveSurfaceDip(centerWinPt),
                NcCutout: ncCutout,
                NcCenter: ncCenter,
                GlowClipKeepsTopHalo: glowHost.Clip is not null && glowHost.Clip.FillContains(new Point(mainHost.ActualWidth * 0.5, -6.0)),
                GlowClipKeepsBottomHalo: glowHost.Clip is not null && glowHost.Clip.FillContains(new Point(mainHost.ActualWidth * 0.5, mainHost.ActualHeight + 6.0)),
                ShadowClipExcludesCenter: shadowHost.Clip is not null && !shadowHost.Clip.FillContains(new Point(mainHost.ActualWidth * 0.5, mainHost.ActualHeight * 0.5)));
        });

        collapsedInfo.SameShadowGeom.Should().BeTrue();
        collapsedInfo.SameGlowGeom.Should().BeTrue();
        collapsedInfo.GlowVisible.Should().BeTrue();
        collapsedInfo.Pad.Top.Should().BeGreaterOrEqualTo(16.0);
        collapsedInfo.Pad.Bottom.Should().BeGreaterOrEqualTo(16.0);
        collapsedInfo.VisualBounds.Width.Should().BeApproximately(ConcaveNotchGeometryBuilder.CollapsedSideSpec.WidthDip, 0.5);
        collapsedInfo.VisualBounds.Height.Should().BeApproximately(ConcaveNotchGeometryBuilder.CollapsedSideSpec.HeightDip, 0.5);
        collapsedInfo.HitCutout.Should().BeFalse();
        collapsedInfo.HitFlare.Should().BeTrue();
        collapsedInfo.HitCenter.Should().BeTrue();
        collapsedInfo.NcCutout.Should().Be((nint)(-1));
        collapsedInfo.NcCenter.Should().Be((nint)1);
        collapsedInfo.GlowClipKeepsTopHalo.Should().BeTrue();
        collapsedInfo.GlowClipKeepsBottomHalo.Should().BeTrue();
        collapsedInfo.ShadowClipExcludesCenter.Should().BeTrue();

        // 2. Classic & ThinMono border styles also apply the concave geometry cleanly
        foreach (var border in new[] { IslandBorderStyle.Classic, IslandBorderStyle.ThinMono })
        {
            var classicOrMono = await host.RunAsync(() =>
            {
                Apply(SurfaceStyle.SolidDark, border);
                var notchPath = (System.Windows.Shapes.Path)harness.IslandWindow.FindName("NotchSurfacePath");
                var cutoutX = edge == ScreenEdge.Left ? 6.0 : ConcaveNotchGeometryBuilder.CollapsedSideSpec.WidthDip - 6.0;
                return (
                    CutoutFilled: notchPath.Data.FillContains(new Point(cutoutX, 2.0)),
                    TopBound: notchPath.Data.Bounds.Top,
                    BottomClearance: ConcaveNotchGeometryBuilder.CollapsedSideSpec.HeightDip - notchPath.Data.Bounds.Bottom);
            });
            classicOrMono.CutoutFilled.Should().BeFalse();
            classicOrMono.TopBound.Should().BeGreaterOrEqualTo(1.0);
            classicOrMono.BottomClearance.Should().BeGreaterOrEqualTo(1.0);
        }

        // 3. Expanded horizontal panel anchored to Left/Right edge also uses concave shoulder geometry
        await host.RunAsync(() =>
        {
            Apply(SurfaceStyle.Glassmorphism, IslandBorderStyle.AuroraGlow);
            harness.StateManager.RequestUserExpand();
            harness.IslandWindow.UpdateLayout();
        });
        await host.PumpAsync();

        var expandedInfo = await host.RunAsync(() =>
        {
            var mainHost = (FrameworkElement)harness.IslandWindow.FindName("MainIslandSurfaceHost");
            var notchPath = (System.Windows.Shapes.Path)harness.IslandWindow.FindName("NotchSurfacePath");
            var glowPath = (System.Windows.Shapes.Path)harness.IslandWindow.FindName("AuroraGlowPath");
            var cutoutX = edge == ScreenEdge.Left ? 8.0 : ConcaveNotchGeometryBuilder.ExpandedSideSpec.WidthDip - 8.0;
            var flareX = edge == ScreenEdge.Left ? 0.5 : ConcaveNotchGeometryBuilder.ExpandedSideSpec.WidthDip - 0.5;
            return (
                Bounds: harness.IslandWindow.CurrentVisualBoundsDip,
                Pad: harness.IslandWindow.CurrentPaddingDip,
                SameGlowGeom: ReferenceEquals(notchPath.Data, glowPath.Data),
                CutoutFilled: notchPath.Data.FillContains(new Point(cutoutX, 2.0)),
                FlareFilled: notchPath.Data.FillContains(new Point(flareX, 9.0)),
                MainW: mainHost.ActualWidth,
                MainH: mainHost.ActualHeight);
        });

        expandedInfo.SameGlowGeom.Should().BeTrue();
        expandedInfo.CutoutFilled.Should().BeFalse();
        expandedInfo.FlareFilled.Should().BeTrue();
        expandedInfo.MainW.Should().BeApproximately(ConcaveNotchGeometryBuilder.ExpandedSideSpec.WidthDip, 0.5);
        expandedInfo.MainH.Should().BeApproximately(ConcaveNotchGeometryBuilder.ExpandedSideSpec.HeightDip, 0.5);
        expandedInfo.Pad.Top.Should().BeGreaterOrEqualTo(16.0);
        expandedInfo.Pad.Bottom.Should().BeGreaterOrEqualTo(16.0);
        if (edge == ScreenEdge.Left)
        {
            expandedInfo.Bounds.Left.Should().BeApproximately(workLeftDip, 1.0);
        }
        else
        {
            expandedInfo.Bounds.Right.Should().BeApproximately(workRightDip, 1.0);
        }
    }

    [Theory]
    [InlineData(ScreenEdge.Left)]
    [InlineData(ScreenEdge.Right)]
    public async Task SettingsWindow_SideEdgePreview_RendersConcaveSideEdgePathsOnAppearanceAndGeneral_AcrossStylesAndBorders(ScreenEdge edge)
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "shima-side-preview-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);

        try
        {
            using var host = new StaWpfTestHost();
            await using var harness = await host.RunAsync(() => CreateHarness(host, reducedMotion: true));

            var prefsStore = new AppPreferencesStore(new AtomicConfigStore<AppPreferences>(tempDir));
            var prefsService = new AppPreferencesService(prefsStore, new DpapiSecretStore());
            await prefsService.InitializeAsync();

            var settingsWindow = await host.RunAsync(() =>
            {
                var colorService = new ColorProcessingService();
                var appearanceRepo = new AtomicAppearanceConfigRepository(new AtomicConfigStore<AppearanceConfiguration>(tempDir));
                var presetRepo = new AtomicPresetCatalogRepository(new AtomicConfigStore<PresetCatalog>(tempDir));
                var presets = new PresetManager(presetRepo, colorService);
                var themeManager = new AppearanceManager(appearanceRepo, presets, colorService, harness.PinController);
                var sw = new SettingsWindow(
                    themeManager,
                    presets,
                    colorService,
                    prefsService,
                    new DiagnosticLogService(Path.Combine(tempDir, "logs")),
                    powerMonitor: harness.PowerMonitor)
                {
                    Width = 860,
                    Height = 620,
                    Left = -20000,
                    Top = -20000
                };
                sw.Show();
                sw.SelectSection("Appearance");
                sw.UpdateLayout();
                return sw;
            });
            await host.PumpAsync();

            try
            {
                await host.RunAsync(() =>
                {
                    ((RadioButton)settingsWindow.FindName("AppearanceStyleEdgeRadio")).IsChecked = true;
                    var edgeRadioName = edge == ScreenEdge.Left ? "AppearanceEdgeLeftRadio" : "AppearanceEdgeRightRadio";
                    ((RadioButton)settingsWindow.FindName(edgeRadioName)).IsChecked = true;
                    ((RadioButton)settingsWindow.FindName("AppearanceSurfaceGlassRadio")).IsChecked = true;
                    ((RadioButton)settingsWindow.FindName("AppearanceBorderAuroraGlowRadio")).IsChecked = true;
                    settingsWindow.UpdateLayout();
                });

                var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(3);
                while ((prefsService.Current.IslandStyle != IslandStyle.EdgeDock
                        || prefsService.Current.DockEdge != edge
                        || prefsService.Current.SurfaceStyle != SurfaceStyle.Glassmorphism
                        || prefsService.Current.BorderStyle != IslandBorderStyle.AuroraGlow)
                       && DateTime.UtcNow < deadline)
                {
                    await Task.Delay(15);
                }
                await host.PumpAsync();

                var auroraSideState = await host.RunAsync(() =>
                {
                    var mini = (Border)settingsWindow.FindName("MiniIslandPreviewSurface");
                    var miniFlatGlow = (Border)settingsWindow.FindName("MiniIslandGlowBorder");
                    var miniSideShape = (System.Windows.Shapes.Path)settingsWindow.FindName("MiniIslandSideShapePath");
                    var miniSideGlow = (System.Windows.Shapes.Path)settingsWindow.FindName("MiniIslandSideGlowPath");
                    var gen = (Border)settingsWindow.FindName("GeneralMiniIslandBorder");
                    var genSideShape = (System.Windows.Shapes.Path)settingsWindow.FindName("GeneralMiniSideShapePath");
                    var genSideGlow = (System.Windows.Shapes.Path)settingsWindow.FindName("GeneralMiniSideGlowPath");

                    var cutoutX = edge == ScreenEdge.Left ? 6.0 : mini.Width - 6.0;
                    var flareX = edge == ScreenEdge.Left ? 0.5 : mini.Width - 0.5;
                    return (
                        MiniAlign: mini.HorizontalAlignment,
                        MiniW: mini.Width,
                        MiniH: mini.Height,
                        FlatGlowVis: miniFlatGlow.Visibility,
                        MiniShapeVis: miniSideShape.Visibility,
                        MiniGlowVis: miniSideGlow.Visibility,
                        MiniCutoutFilled: miniSideShape.Data.FillContains(new Point(cutoutX, 2.0)),
                        MiniFlareFilled: miniSideShape.Data.FillContains(new Point(flareX, 6.0)),
                        MiniGlowExcludesCenter: miniSideGlow.Clip is not null && !miniSideGlow.Clip.FillContains(new Point(mini.Width * 0.5, mini.Height * 0.5)),
                        GenAlign: gen.HorizontalAlignment,
                        GenShapeVis: genSideShape.Visibility,
                        GenGlowVis: genSideGlow.Visibility,
                        GenCutoutFilled: genSideShape.Data.FillContains(new Point(edge == ScreenEdge.Left ? 5.0 : gen.Width - 5.0, 2.0)));
                });

                auroraSideState.MiniAlign.Should().Be(edge == ScreenEdge.Left ? HorizontalAlignment.Left : HorizontalAlignment.Right);
                auroraSideState.MiniH.Should().BeGreaterThan(auroraSideState.MiniW);
                auroraSideState.FlatGlowVis.Should().Be(Visibility.Collapsed);
                auroraSideState.MiniShapeVis.Should().Be(Visibility.Visible);
                auroraSideState.MiniGlowVis.Should().Be(Visibility.Visible);
                auroraSideState.MiniCutoutFilled.Should().BeFalse();
                auroraSideState.MiniFlareFilled.Should().BeTrue();
                auroraSideState.MiniGlowExcludesCenter.Should().BeTrue();
                auroraSideState.GenAlign.Should().Be(edge == ScreenEdge.Left ? HorizontalAlignment.Left : HorizontalAlignment.Right);
                auroraSideState.GenShapeVis.Should().Be(Visibility.Visible);
                auroraSideState.GenGlowVis.Should().Be(Visibility.Visible);
                auroraSideState.GenCutoutFilled.Should().BeFalse();

                // Classic + SolidDark keeps concave shape and hides outer glow
                await host.RunAsync(() =>
                {
                    ((RadioButton)settingsWindow.FindName("AppearanceSurfaceSolidRadio")).IsChecked = true;
                    ((RadioButton)settingsWindow.FindName("AppearanceBorderClassicRadio")).IsChecked = true;
                    settingsWindow.UpdateLayout();
                });
                await host.PumpAsync();

                var classicSideState = await host.RunAsync(() =>
                {
                    var miniSideShape = (System.Windows.Shapes.Path)settingsWindow.FindName("MiniIslandSideShapePath");
                    var miniSideGlow = (System.Windows.Shapes.Path)settingsWindow.FindName("MiniIslandSideGlowPath");
                    return (
                        miniSideShape.Visibility,
                        miniSideGlow.Visibility,
                        ReferenceEquals(miniSideShape.Stroke, settingsWindow.FindResource("BorderHairline")));
                });
                classicSideState.Should().Be((Visibility.Visible, Visibility.Collapsed, true));

                // Switching back to DockedNotch Top restores normal horizontal Border preview
                await host.RunAsync(() =>
                {
                    ((RadioButton)settingsWindow.FindName("AppearanceStyleDockedRadio")).IsChecked = true;
                    ((RadioButton)settingsWindow.FindName("AppearanceEdgeTopRadio")).IsChecked = true;
                    settingsWindow.UpdateLayout();
                });
                await host.PumpAsync();

                var restoredTopState = await host.RunAsync(() =>
                {
                    var mini = (Border)settingsWindow.FindName("MiniIslandPreviewSurface");
                    var miniSideShape = (System.Windows.Shapes.Path)settingsWindow.FindName("MiniIslandSideShapePath");
                    return (miniSideShape.Visibility, mini.Width, mini.Height, mini.HorizontalAlignment);
                });
                restoredTopState.Should().Be((Visibility.Collapsed, 300.0, 84.0, HorizontalAlignment.Center));
            }
            finally
            {
                await host.RunAsync(() => settingsWindow.Close());
                await host.PumpAsync();
            }
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                TryDeleteDirectoryWithRetry(tempDir);
            }
        }
    }

    [Theory]
    [InlineData(ScreenEdge.Left)]
    [InlineData(ScreenEdge.Right)]
    public async Task IslandWindow_SideEdgeDock_WithNowPlayingAndDeveloperActivity_RendersVerticalCompanionBarInsideConcaveBounds(ScreenEdge edge)
    {
        using var host = new StaWpfTestHost();
        await using var harness = await host.RunAsync(() => CreateHarness(host, reducedMotion: false));
        await using var compHarness = await CreateMediaAndDeveloperHarnessAsync(harness);

        await host.RunAsync(() =>
        {
            harness.IslandWindow.ApplyBehaviorPreferences(
                MonitorSelectionMode.Primary,
                null,
                expandOnHover: false,
                hoverExpandDelayMs: 350,
                autoCollapseDelayMs: 450,
                fullscreenBreakthroughAlerts: false,
                IslandStyle.EdgeDock,
                lockIslandPosition: false,
                islandOffsetXDip: 0.0,
                islandFloatingTopOffsetDip: null,
                edge,
                SurfaceStyle.Glassmorphism,
                IslandBorderStyle.AuroraGlow);
            harness.IslandWindow.Show();
            harness.IslandWindow.ForceCompleteActiveMotionForTesting();
            harness.IslandWindow.UpdateLayout();
        });
        await host.PumpAsync();

        // 1. Now Playing active alone on side edge -> vertical companion bar remains collapsed
        compHarness.EmitMediaPlaying("Midnight City", "M83");
        await Task.Delay(120);
        await host.PumpAsync();

        harness.StateManager.CurrentState.Should().Be(IslandShellState.Active);
        harness.StateManager.CompactActiveWidgetId.Should().Be(NowPlayingWidgetModule.Id);
        harness.StateManager.CompactCompanionWidgetId.Should().BeNull();

        (await host.RunAsync(() => ((FrameworkElement)harness.IslandWindow.FindName("ActiveCompanionHost")).Visibility))
            .Should().Be(Visibility.Collapsed);

        // 2. OpenCode Working at 0% (indeterminate) -> vertical companion bar is visible with nonzero height, active origin pip, strictly real Value=0, clear of artwork and concave corners
        compHarness.EmitDeveloperSession(AgentStatus.Working, isFatalError: false, progressRatio: null);
        await Task.Delay(260);
        await host.PumpAsync();

        harness.StateManager.CompactActiveWidgetId.Should().Be(NowPlayingWidgetModule.Id);
        harness.StateManager.CompactCompanionWidgetId.Should().Be(DeveloperWidgetModule.Id);

        var (compVis, compOpacity, compSize, compRect, activeRect, mainSize, orientation, workingValue, isWorkingFill, workingPipVis, compTextCount) =
            await host.RunAsync(() =>
            {
                harness.IslandWindow.ForceCompleteActiveMotionForTesting();
                harness.IslandWindow.UpdateLayout();
                var mainHost = (FrameworkElement)harness.IslandWindow.FindName("MainIslandSurfaceHost");
                var activeLayer = (FrameworkElement)harness.IslandWindow.FindName("ActiveLayer");
                var compHost = (FrameworkElement)harness.IslandWindow.FindName("ActiveCompanionHost");
                var compPresenter = (ContentPresenter)harness.IslandWindow.FindName("ActiveCompanionContentPresenter");
                var compView = (DeveloperCompactCompanionView)compPresenter.Content;
                var bar = (ProgressBar)compView.FindName("CompanionProgressBar");
                bar.ApplyTemplate();
                var pip = (FrameworkElement)bar.Template.FindName("WorkingOriginPip", bar);

                var compTopLeft = compHost.TranslatePoint(new Point(0, 0), mainHost);
                var compBottomRight = compHost.TranslatePoint(new Point(compHost.ActualWidth, compHost.ActualHeight), mainHost);
                var activeTopLeft = activeLayer.TranslatePoint(new Point(0, 0), mainHost);
                var activeBottomRight = activeLayer.TranslatePoint(new Point(activeLayer.ActualWidth, activeLayer.ActualHeight), mainHost);

                return (
                    compHost.Visibility,
                    compHost.Opacity,
                    new Size(compView.ActualWidth, compView.ActualHeight),
                    new Rect(compTopLeft, compBottomRight),
                    new Rect(activeTopLeft, activeBottomRight),
                    new Size(mainHost.ActualWidth, mainHost.ActualHeight),
                    bar.Orientation,
                    bar.Value,
                    compView.IsWorkingFillActive,
                    pip.Visibility,
                    CountDescendants<TextBlock>(compView));
            });

        compVis.Should().Be(Visibility.Visible);
        compOpacity.Should().BeApproximately(1.0, 0.05);
        compSize.Width.Should().BeApproximately(4.0, 0.2);
        compSize.Height.Should().BeGreaterOrEqualTo(80.0);
        orientation.Should().Be(Orientation.Vertical);
        workingValue.Should().Be(0.0);
        isWorkingFill.Should().BeFalse();
        workingPipVis.Should().Be(Visibility.Visible);
        compTextCount.Should().Be(0);

        // Must stay inside ActiveSideSpec (42x142, r=18) inward corner bounds and clear of ActiveLayer
        compRect.Top.Should().BeGreaterOrEqualTo(25.0);
        compRect.Bottom.Should().BeLessOrEqualTo(mainSize.Height - 25.0);
        if (edge == ScreenEdge.Left)
        {
            compRect.Right.Should().BeLessOrEqualTo(mainSize.Width - 3.0);
            compRect.Left.Should().BeGreaterOrEqualTo(activeRect.Right - 0.1);
        }
        else
        {
            compRect.Left.Should().BeGreaterOrEqualTo(3.0);
            compRect.Right.Should().BeLessOrEqualTo(activeRect.Left + 0.1);
        }

        // 3. Determinate progress -> Value animates to 50%, origin pip hides, and vertical PART_Indicator renders half-track height
        compHarness.EmitDeveloperSession(AgentStatus.Working, isFatalError: false, progressRatio: 0.50);
        await Task.Delay(320);
        await host.PumpAsync();

        var (midValue, midPipVis, midIndicatorSize) = await host.RunAsync(() =>
        {
            harness.IslandWindow.UpdateLayout();
            var compPresenter = (ContentPresenter)harness.IslandWindow.FindName("ActiveCompanionContentPresenter");
            var compView = (DeveloperCompactCompanionView)compPresenter.Content;
            var bar = (ProgressBar)compView.FindName("CompanionProgressBar");
            var pip = (FrameworkElement)bar.Template.FindName("WorkingOriginPip", bar);
            var indicator = (FrameworkElement)bar.Template.FindName("PART_Indicator", bar);
            var rect = indicator.TransformToAncestor(compView)
                .TransformBounds(new Rect(0, 0, indicator.ActualWidth, indicator.ActualHeight));
            return (bar.Value, pip.Visibility, rect.Size);
        });
        midValue.Should().BeApproximately(50.0, 1.0);
        midPipVis.Should().Be(Visibility.Collapsed);
        midIndicatorSize.Width.Should().BeApproximately(4.0, 0.3);
        midIndicatorSize.Height.Should().BeGreaterOrEqualTo(compSize.Height * 0.45);

        // 4. Restart at 0% indeterminate and jump straight to Finished -> immediate 100% solid green vertical pill, full rendered height, blink -> center collapse
        compHarness.EmitDeveloperSession(AgentStatus.Working, isFatalError: false, progressRatio: null);
        await host.PumpAsync();
        compHarness.EmitDeveloperSession(AgentStatus.Finished, isFatalError: false, progressRatio: null);
        await host.PumpAsync();

        var (doneValue, doneColorHex, donePipVis, doneIndicatorSize, doneScale) = await host.RunAsync(() =>
        {
            harness.IslandWindow.UpdateLayout();
            var compPresenter = (ContentPresenter)harness.IslandWindow.FindName("ActiveCompanionContentPresenter");
            var compView = (DeveloperCompactCompanionView)compPresenter.Content;
            var bar = (ProgressBar)compView.FindName("CompanionProgressBar");
            var pip = (FrameworkElement)bar.Template.FindName("WorkingOriginPip", bar);
            var indicator = (FrameworkElement)bar.Template.FindName("PART_Indicator", bar);
            var rect = indicator.TransformToAncestor(compView)
                .TransformBounds(new Rect(0, 0, indicator.ActualWidth, indicator.ActualHeight));
            var brush = (System.Windows.Media.SolidColorBrush)bar.Foreground;
            var scale = (System.Windows.Media.ScaleTransform)bar.RenderTransform;
            return (bar.Value, brush.Color.ToString(), pip.Visibility, rect.Size, new Size(scale.ScaleX, scale.ScaleY));
        });
        doneValue.Should().BeApproximately(100.0, 0.5);
        doneColorHex.Should().Be("#FF10B981");
        donePipVis.Should().Be(Visibility.Collapsed);
        doneIndicatorSize.Width.Should().BeApproximately(4.0, 0.3);
        doneIndicatorSize.Height.Should().BeGreaterOrEqualTo(compSize.Height - 1.0);
        doneScale.Width.Should().BeApproximately(1.0, 0.01);
        doneScale.Height.Should().BeApproximately(1.0, 0.01);

        compHarness.FinishedTimer.IsPending.Should().BeTrue();
        compHarness.DeveloperModule.ViewModel.FinishedPhase.Should().Be(FinishedHoldPhase.Steady);

        await host.RunAsync(() => compHarness.FinishedTimer.Fire());
        await Task.Delay(80);
        await host.PumpAsync();
        compHarness.DeveloperModule.ViewModel.FinishedPhase.Should().Be(FinishedHoldPhase.Blinking);
        (await host.RunAsync(() =>
        {
            var compView = (DeveloperCompactCompanionView)((ContentPresenter)harness.IslandWindow.FindName("ActiveCompanionContentPresenter")).Content;
            return compView.IsFinishedBlinkActive;
        })).Should().BeTrue();

        compHarness.FinishedTimer.IsPending.Should().BeTrue();
        await host.RunAsync(() => compHarness.FinishedTimer.Fire());
        await Task.Delay(80);
        await host.PumpAsync();
        compHarness.DeveloperModule.ViewModel.FinishedPhase.Should().Be(FinishedHoldPhase.Collapsing);
        var (isCollapsing, collapseOrigin) = await host.RunAsync(() =>
        {
            var compView = (DeveloperCompactCompanionView)((ContentPresenter)harness.IslandWindow.FindName("ActiveCompanionContentPresenter")).Content;
            var bar = (ProgressBar)compView.FindName("CompanionProgressBar");
            return (compView.IsFinishedCollapsingActive, bar.RenderTransformOrigin);
        });
        isCollapsing.Should().BeTrue();
        collapseOrigin.Should().Be(new Point(0.5, 0.5));

        compHarness.FinishedTimer.IsPending.Should().BeTrue();
        await host.RunAsync(() => compHarness.FinishedTimer.Fire());
        await Task.Delay(320);
        await host.PumpAsync();

        harness.StateManager.CompactCompanionWidgetId.Should().BeNull();
        (await host.RunAsync(() => ((FrameworkElement)harness.IslandWindow.FindName("ActiveCompanionHost")).Visibility))
            .Should().Be(Visibility.Collapsed);
    }

    [Theory]
    [InlineData(ScreenEdge.Left)]
    [InlineData(ScreenEdge.Right)]
    public async Task IslandWindow_SideEdgeExpanded_PreservesInteriorHeightAndClearsConcaveShoulders(ScreenEdge edge)
    {
        using var host = new StaWpfTestHost();
        await using var harness = await host.RunAsync(() => CreateHarness(host, reducedMotion: true));

        // 1. Measure baseline Top DockedNotch expanded usable content area
        await host.RunAsync(() =>
        {
            harness.IslandWindow.ApplyBehaviorPreferences(
                MonitorSelectionMode.Primary,
                null,
                expandOnHover: false,
                hoverExpandDelayMs: 350,
                autoCollapseDelayMs: 450,
                fullscreenBreakthroughAlerts: false,
                IslandStyle.DockedNotch,
                lockIslandPosition: false,
                islandOffsetXDip: 0.0,
                islandFloatingTopOffsetDip: null,
                ScreenEdge.Top,
                SurfaceStyle.Glassmorphism,
                IslandBorderStyle.AuroraGlow);
            harness.IslandWindow.Show();
            harness.StateManager.RequestUserExpand();
            harness.IslandWindow.UpdateLayout();
        });
        await host.PumpAsync();

        var topBaseline = await host.RunAsync(() =>
        {
            harness.IslandWindow.UpdateLayout();
            var mainHost = (FrameworkElement)harness.IslandWindow.FindName("MainIslandSurfaceHost");
            var expandedLayer = (FrameworkElement)harness.IslandWindow.FindName("ExpandedLayer");
            return (
                SurfaceHeight: mainHost.ActualHeight,
                Margin: expandedLayer.Margin,
                ContentSize: new Size(expandedLayer.ActualWidth, expandedLayer.ActualHeight));
        });
        topBaseline.SurfaceHeight.Should().BeApproximately(ConcaveNotchGeometryBuilder.ExpandedSpec.HeightDip, 0.5);
        topBaseline.ContentSize.Height.Should().BeApproximately(140.0, 0.5);

        // 2. Switch to Left/Right EdgeDock -> taller panel compensates for top/bottom concave shoulders and preserves >= usable height
        await host.RunAsync(() =>
        {
            harness.IslandWindow.ApplyBehaviorPreferences(
                MonitorSelectionMode.Primary,
                null,
                expandOnHover: false,
                hoverExpandDelayMs: 350,
                autoCollapseDelayMs: 450,
                fullscreenBreakthroughAlerts: false,
                IslandStyle.EdgeDock,
                lockIslandPosition: false,
                islandOffsetXDip: 0.0,
                islandFloatingTopOffsetDip: null,
                edge,
                SurfaceStyle.Glassmorphism,
                IslandBorderStyle.AuroraGlow);
            harness.IslandWindow.UpdateLayout();
        });
        await host.PumpAsync();

        var sideMetrics = await host.RunAsync(() =>
        {
            harness.IslandWindow.UpdateLayout();
            var mainHost = (FrameworkElement)harness.IslandWindow.FindName("MainIslandSurfaceHost");
            var expandedLayer = (FrameworkElement)harness.IslandWindow.FindName("ExpandedLayer");
            var widgetHost = (WidgetHost)harness.IslandWindow.FindName("WidgetHostControl");
            var pager = (FrameworkElement)widgetHost.FindName("PagerItemsControl");
            var expTopLeft = expandedLayer.TranslatePoint(new Point(0, 0), mainHost);
            var expBottomRight = expandedLayer.TranslatePoint(new Point(expandedLayer.ActualWidth, expandedLayer.ActualHeight), mainHost);
            var pagerTopLeft = pager.TranslatePoint(new Point(0, 0), expandedLayer);
            var pagerCenterY = pagerTopLeft.Y + pager.ActualHeight / 2.0;

            return (
                SurfaceSize: new Size(mainHost.ActualWidth, mainHost.ActualHeight),
                Margin: expandedLayer.Margin,
                ContentSize: new Size(expandedLayer.ActualWidth, expandedLayer.ActualHeight),
                RectInSurface: new Rect(expTopLeft, expBottomRight),
                PagerCenterY: pagerCenterY);
        });

        var expectedEar = ConcaveNotchGeometryBuilder.ExpandedSideSpec.EarRadiusDip;
        var expectedWallInset = ConcaveNotchGeometryBuilder.StrokeInsetDip + expectedEar;

        sideMetrics.SurfaceSize.Width.Should().BeApproximately(ConcaveNotchGeometryBuilder.ExpandedSideSpec.WidthDip, 0.5);
        sideMetrics.SurfaceSize.Height.Should().BeApproximately(ConcaveNotchGeometryBuilder.ExpandedSideSpec.HeightDip, 0.5);
        sideMetrics.Margin.Top.Should().BeGreaterThan(expectedWallInset + 10.0);
        sideMetrics.Margin.Bottom.Should().BeGreaterThan(expectedWallInset + 10.0);
        sideMetrics.RectInSurface.Top.Should().BeGreaterOrEqualTo(expectedWallInset + 15.0);
        sideMetrics.RectInSurface.Bottom.Should().BeLessOrEqualTo(sideMetrics.SurfaceSize.Height - expectedWallInset - 15.0);
        sideMetrics.ContentSize.Height.Should().BeGreaterOrEqualTo(topBaseline.ContentSize.Height);
        sideMetrics.ContentSize.Width.Should().BeGreaterOrEqualTo(topBaseline.ContentSize.Width);
        sideMetrics.PagerCenterY.Should().BeApproximately(sideMetrics.ContentSize.Height / 2.0, 1.5);

        // 3. Restoring FloatingPill restores standard 176 DIP height & (36, 18, 34, 18) margin
        await host.RunAsync(() =>
        {
            harness.IslandWindow.ApplyBehaviorPreferences(
                MonitorSelectionMode.Primary,
                null,
                expandOnHover: false,
                hoverExpandDelayMs: 350,
                autoCollapseDelayMs: 450,
                fullscreenBreakthroughAlerts: false,
                IslandStyle.FloatingPill,
                lockIslandPosition: false,
                islandOffsetXDip: 0.0,
                islandFloatingTopOffsetDip: null,
                edge,
                SurfaceStyle.Glassmorphism,
                IslandBorderStyle.AuroraGlow);
            harness.IslandWindow.UpdateLayout();
        });
        await host.PumpAsync();

        var floatMetrics = await host.RunAsync(() =>
        {
            var mainHost = (FrameworkElement)harness.IslandWindow.FindName("MainIslandSurfaceHost");
            var expandedLayer = (FrameworkElement)harness.IslandWindow.FindName("ExpandedLayer");
            return (mainHost.ActualHeight, expandedLayer.Margin);
        });
        floatMetrics.ActualHeight.Should().BeApproximately(ConcaveNotchGeometryBuilder.ExpandedSpec.HeightDip, 0.5);
        floatMetrics.Margin.Should().Be(topBaseline.Margin);
    }

    [Fact]
    public async Task WidgetHost_PagerSwitch_AnimatesDirectionalSlideAndClearsCleanly_WithReducedMotionSnap()
    {
        using var host = new StaWpfTestHost();
        await using var harness = await host.RunAsync(() => CreateHarness(host, reducedMotion: false));

        await host.RunAsync(() =>
        {
            harness.IslandWindow.SetWidgetSlots(
            [
                new WidgetSlotItem("w.one", "One", Content: new TextBlock { Text = "First" }),
                new WidgetSlotItem("w.two", "Two", Content: new TextBlock { Text = "Second" }),
                new WidgetSlotItem("w.three", "Three", Content: new TextBlock { Text = "Third" })
            ], "w.one");
            harness.IslandWindow.Show();
            harness.StateManager.RequestUserExpand();
            harness.IslandWindow.ForceCompleteActiveMotionForTesting();
            harness.IslandWindow.UpdateLayout();
        });
        await host.PumpAsync();

        // Rapid directional step forward and back settles cleanly to Opacity=1, TranslateY=0
        await host.RunAsync(() =>
        {
            harness.IslandWindow.WidgetHost.StepSelection(1);
            harness.IslandWindow.WidgetHost.StepSelection(1);
            harness.IslandWindow.WidgetHost.StepSelection(-1);
        });
        await Task.Delay(220);
        await host.PumpAsync();

        var settled = await host.RunAsync(() =>
        {
            var presenter = (FrameworkElement)harness.IslandWindow.WidgetHost.FindName("ActiveWidgetContentPresenter");
            var translate = (System.Windows.Media.TranslateTransform)harness.IslandWindow.WidgetHost.FindName("ActiveWidgetTranslateTransform");
            return (harness.IslandWindow.WidgetHost.SelectedWidgetId, presenter.Opacity, translate.Y);
        });
        settled.SelectedWidgetId.Should().Be("w.two");
        settled.Opacity.Should().BeApproximately(1.0, 0.01);
        settled.Y.Should().BeApproximately(0.0, 0.05);

        // Reduced motion snaps immediately with zero residual offset/fade
        await host.RunAsync(() =>
        {
            harness.IslandWindow.WidgetHost.SetReducedMotion(true);
            harness.IslandWindow.WidgetHost.StepSelection(1);
        });
        var snapped = await host.RunAsync(() =>
        {
            var presenter = (FrameworkElement)harness.IslandWindow.WidgetHost.FindName("ActiveWidgetContentPresenter");
            var translate = (System.Windows.Media.TranslateTransform)harness.IslandWindow.WidgetHost.FindName("ActiveWidgetTranslateTransform");
            return (harness.IslandWindow.WidgetHost.SelectedWidgetId, presenter.Opacity, translate.Y);
        });
        snapped.SelectedWidgetId.Should().Be("w.three");
        snapped.Opacity.Should().BeApproximately(1.0, 0.01);
        snapped.Y.Should().BeApproximately(0.0, 0.05);
    }

    [Fact]
    public async Task SettingsAndContextMenu_Transitions_RespectReducedMotionAndLeaveZeroStuckState()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "shima-polish-anim-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);

        try
        {
            using var host = new StaWpfTestHost();
            await using var harness = await host.RunAsync(() => CreateHarness(host, reducedMotion: false));

            var prefsStore = new AppPreferencesStore(new AtomicConfigStore<AppPreferences>(tempDir));
            var prefsService = new AppPreferencesService(prefsStore, new DpapiSecretStore());
            await prefsService.InitializeAsync();

            var settingsWindow = await host.RunAsync(() =>
            {
                var colorService = new ColorProcessingService();
                var appearanceRepo = new AtomicAppearanceConfigRepository(new AtomicConfigStore<AppearanceConfiguration>(tempDir));
                var presetRepo = new AtomicPresetCatalogRepository(new AtomicConfigStore<PresetCatalog>(tempDir));
                var presets = new PresetManager(presetRepo, colorService);
                var themeManager = new AppearanceManager(appearanceRepo, presets, colorService, harness.PinController);
                var sw = new SettingsWindow(
                    themeManager,
                    presets,
                    colorService,
                    prefsService,
                    new DiagnosticLogService(Path.Combine(tempDir, "logs")),
                    powerMonitor: harness.PowerMonitor)
                {
                    Width = 860,
                    Height = 620,
                    Left = -20000,
                    Top = -20000
                };
                sw.Show();
                sw.UpdateLayout();
                return sw;
            });
            await host.PumpAsync();

            try
            {
                // Tab switch + live preview change settle cleanly after 140ms
                await host.RunAsync(() =>
                {
                    settingsWindow.SelectSection("Appearance");
                    ((RadioButton)settingsWindow.FindName("AppearanceStyleEdgeRadio")).IsChecked = true;
                    ((RadioButton)settingsWindow.FindName("AppearanceEdgeRightRadio")).IsChecked = true;
                    ((RadioButton)settingsWindow.FindName("AppearanceBorderAuroraGlowRadio")).IsChecked = true;
                });
                await Task.Delay(220);
                await host.PumpAsync();

                var settledSettings = await host.RunAsync(() =>
                {
                    var stack = (FrameworkElement)settingsWindow.FindName("SettingsContentStack");
                    var trans = (System.Windows.Media.TranslateTransform)settingsWindow.FindName("SettingsContentTranslateTransform");
                    var previewRoot = (FrameworkElement)settingsWindow.FindName("AppearanceMiniStageRoot");
                    var previewScale = (System.Windows.Media.ScaleTransform)settingsWindow.FindName("AppearanceMiniScaleTransform");
                    return (stack.Opacity, trans.Y, previewRoot.Opacity, previewScale.ScaleX, previewScale.ScaleY);
                });
                settledSettings.Should().Be((1.0, 0.0, 1.0, 1.0, 1.0));

                // Reduced motion mid-transition snaps immediately to identity
                await host.RunAsync(() =>
                {
                    settingsWindow.SelectSection("General");
                    settingsWindow.SetReducedMotionForTesting(true);
                    settingsWindow.UpdateLayout();
                });
                await host.PumpAsync();

                var snappedSettings = await host.RunAsync(() =>
                {
                    var stack = (FrameworkElement)settingsWindow.FindName("SettingsContentStack");
                    var trans = (System.Windows.Media.TranslateTransform)settingsWindow.FindName("SettingsContentTranslateTransform");
                    var previewRoot = (FrameworkElement)settingsWindow.FindName("GeneralMiniStageRoot");
                    var previewScale = (System.Windows.Media.ScaleTransform)settingsWindow.FindName("GeneralMiniScaleTransform");
                    return (stack.Opacity, trans.Y, previewRoot.Opacity, previewScale.ScaleX, previewScale.ScaleY);
                });
                snappedSettings.Should().Be((1.0, 0.0, 1.0, 1.0, 1.0));
            }
            finally
            {
                await host.RunAsync(() => settingsWindow.Close());
                await host.PumpAsync();
            }

            // IslandContextMenu open animation settles cleanly and snaps under Reduced Motion
            await host.RunAsync(() =>
            {
                harness.IslandWindow.Show();
                harness.IslandWindow.ConfigureContextMenuPlacement();
                harness.IslandWindow.IslandContextMenu.IsOpen = true;
            });
            await Task.Delay(220);
            await host.PumpAsync();

            var menuSettled = await host.RunAsync(() =>
            {
                var menu = harness.IslandWindow.IslandContextMenu;
                var root = (FrameworkElement)menu.Template.FindName("MenuRootBorder", menu);
                var scale = (System.Windows.Media.ScaleTransform)menu.Template.FindName("MenuOpenScaleTransform", menu);
                menu.IsOpen = false;
                return (root.Opacity, scale.ScaleX, scale.ScaleY);
            });
            menuSettled.Should().Be((1.0, 1.0, 1.0));

            await host.RunAsync(() =>
            {
                harness.PowerMonitor.IsReducedMotionEnabled.Returns(true);
                harness.IslandWindow.IslandContextMenu.IsOpen = true;
            });
            await host.PumpAsync();
            var menuReduced = await host.RunAsync(() =>
            {
                var menu = harness.IslandWindow.IslandContextMenu;
                var root = (FrameworkElement)menu.Template.FindName("MenuRootBorder", menu);
                var scale = (System.Windows.Media.ScaleTransform)menu.Template.FindName("MenuOpenScaleTransform", menu);
                menu.IsOpen = false;
                return (root.Opacity, scale.ScaleX, scale.ScaleY);
            });
            menuReduced.Should().Be((1.0, 1.0, 1.0));
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                TryDeleteDirectoryWithRetry(tempDir);
            }
        }
    }

    private static void TryDeleteDirectoryWithRetry(string path)
    {
        for (var attempt = 0; attempt < 10; attempt++)
        {
            try
            {
                if (!Directory.Exists(path))
                {
                    return;
                }

                Directory.Delete(path, recursive: true);
                return;
            }
            catch (IOException) when (attempt < 9)
            {
                Thread.Sleep(50);
            }
            catch (UnauthorizedAccessException) when (attempt < 9)
            {
                Thread.Sleep(50);
            }
            catch (IOException)
            {
                return;
            }
            catch (UnauthorizedAccessException)
            {
                return;
            }
        }
    }

    private static int CountDescendants<T>(DependencyObject root) where T : DependencyObject
    {
        var count = 0;
        var children = System.Windows.Media.VisualTreeHelper.GetChildrenCount(root);
        for (var i = 0; i < children; i++)
        {
            var child = System.Windows.Media.VisualTreeHelper.GetChild(root, i);
            if (child is T)
            {
                count++;
            }

            count += CountDescendants<T>(child);
        }

        return count;
    }

    private static UiTestHarness CreateHarness(StaWpfTestHost host, bool reducedMotion = true)
    {
        using var realTopology = new DisplayTopologyMonitor();
        var primaryMonitor = realTopology.GetPrimaryMonitor();

        var displayMonitor = Substitute.For<IDisplayTopologyMonitor>();
        displayMonitor.GetMonitors().Returns([primaryMonitor]);
        displayMonitor.GetPrimaryMonitor().Returns(primaryMonitor);
        displayMonitor.ResolveTargetMonitor(Arg.Any<MonitorSelectionMode>(), Arg.Any<string?>()).Returns(primaryMonitor);

        var fullscreenDetector = Substitute.For<IFullscreenDetector>();
        fullscreenDetector.IsMonitorFullscreen(Arg.Any<nint>()).Returns(false);

        var hotkeyService = Substitute.For<IGlobalHotkeyService>();
        var powerMonitor = Substitute.For<IPowerAndMotionMonitor>();
        powerMonitor.CurrentPowerProfile.Returns(PowerProfile.AC);
        powerMonitor.IsReducedMotionEnabled.Returns(reducedMotion);
        powerMonitor.IsSessionLocked.Returns(false);

        var pinController = new OverlayPinController();
        var stateManager = new IslandStateManager(pinController);
        var overlayAdapter = new OverlayWindowAdapter();

        var islandWindow = new IslandWindow(
            stateManager,
            pinController,
            overlayAdapter,
            displayMonitor,
            fullscreenDetector,
            hotkeyService,
            powerMonitor);
        islandWindow.ApplyBehaviorPreferences(
            MonitorSelectionMode.Primary,
            specificMonitorDeviceId: null,
            expandOnHover: false,
            hoverExpandDelayMs: 350,
            autoCollapseDelayMs: 600,
            fullscreenBreakthroughAlerts: false);

        islandWindow.SetWidgetSlots(
        [
            new WidgetSlotItem("shima.clock", "Clock"),
            new WidgetSlotItem("shima.nowplaying", "Now Playing"),
            new WidgetSlotItem("shima.focustimer", "Focus Timer")
        ],
        "shima.clock");

        var hostWindow = new Window
        {
            Title = "TestForegroundHost",
            Width = 320,
            Height = 200,
            Left = 40,
            Top = 260
        };

        return new UiTestHarness(
            host,
            primaryMonitor,
            pinController,
            stateManager,
            fullscreenDetector,
            hotkeyService,
            powerMonitor,
            islandWindow,
            hostWindow);
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern int GetWindowLong(nint hWnd, int nIndex);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindowVisible(nint hWnd);

    [DllImport("user32.dll")]
    private static extern nint GetForegroundWindow();

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetWindowRect(nint hWnd, out RECT lpRect);

    [DllImport("user32.dll", EntryPoint = "SendMessageW")]
    private static extern nint SendMessageW(nint hWnd, int msg, nint wParam, nint lParam);

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    private sealed class UiTestHarness(
        StaWpfTestHost host,
        MonitorInfo primaryMonitor,
        OverlayPinController pinController,
        IslandStateManager stateManager,
        IFullscreenDetector fullscreenDetector,
        IGlobalHotkeyService hotkeyService,
        IPowerAndMotionMonitor powerMonitor,
        IslandWindow islandWindow,
        Window hostWindow) : IAsyncDisposable
    {
        public MonitorInfo PrimaryMonitor { get; } = primaryMonitor;

        public OverlayPinController PinController { get; } = pinController;

        public IslandStateManager StateManager { get; } = stateManager;

        public IFullscreenDetector FullscreenDetector { get; } = fullscreenDetector;

        public IGlobalHotkeyService HotkeyService { get; } = hotkeyService;

        public IPowerAndMotionMonitor PowerMonitor { get; } = powerMonitor;

        public IslandWindow IslandWindow { get; } = islandWindow;

        public Window HostWindow { get; } = hostWindow;

        public async ValueTask DisposeAsync()
        {
            await host.RunAsync(() =>
            {
                IslandWindow.Close();
                HostWindow.Close();
                StateManager.Dispose();
            }).ConfigureAwait(false);
        }
    }

    private static async Task<MediaDeveloperUiHarness> CreateMediaAndDeveloperHarnessAsync(UiTestHarness harness)
    {
        var mediaAdapter = Substitute.For<IMediaSessionAdapter>();
        var timer = Substitute.For<INowPlayingTimer>();
        var nowPlayingModule = new NowPlayingWidgetModule(mediaAdapter, progressTimer: timer);

        var agentAdapter = Substitute.For<ICodingAgentAdapter>();
        agentAdapter.AdapterId.Returns("opencode");
        agentAdapter.DisplayName.Returns("OpenCode");
        agentAdapter.ConnectionState.Returns(AgentConnectionState.Connected);
        agentAdapter.Capabilities.Returns(new AgentCapabilities(true, true, false, true, true, []));
        agentAdapter.CheckHealthAsync(Arg.Any<CancellationToken>())
            .Returns(new AdapterHealthResult(AdapterHealthStatus.Healthy, "Connected"));
        agentAdapter.StartAsync(Arg.Any<CancellationToken>()).Returns(Task.CompletedTask);
        agentAdapter.StopAsync(Arg.Any<CancellationToken>()).Returns(Task.CompletedTask);

        var logRepo = Substitute.For<IAgentSessionLogRepository>();
        logRepo.GetRecentAsync(Arg.Any<int>(), Arg.Any<CancellationToken>()).Returns(Array.Empty<AgentSessionLogEntry>());
        logRepo.PruneFinishedSessionsAsync(Arg.Any<int>(), Arg.Any<CancellationToken>()).Returns(0);

        var prefs = Substitute.For<IAppPreferencesService>();
        prefs.Current.Returns(new AppPreferencesSnapshot { OpenCodeOptInEnabled = true });

        var finishedTimer = new ControllableOneShotTimer();
        var developerModule = new DeveloperWidgetModule(
            [agentAdapter],
            logRepo,
            prefs,
            finishedTimer,
            Substitute.For<IOneShotTimer>(),
            Substitute.For<IOneShotTimer>());

        var eventDispatcher = new InMemoryEventDispatcher();
        var requester = new IslandAttentionRequester(harness.StateManager);
        await nowPlayingModule.InitializeAsync(CreateMockWidgetContext(NowPlayingWidgetModule.Id, requester, eventDispatcher), CancellationToken.None)
            .ConfigureAwait(false);
        await developerModule.InitializeAsync(CreateMockWidgetContext(DeveloperWidgetModule.Id, requester, eventDispatcher), CancellationToken.None)
            .ConfigureAwait(false);

        return new MediaDeveloperUiHarness(
            harness,
            eventDispatcher,
            mediaAdapter,
            agentAdapter,
            nowPlayingModule,
            developerModule,
            finishedTimer);
    }

    private static IWidgetContext CreateMockWidgetContext(
        string widgetId,
        IIslandAttentionRequester requester,
        IEventDispatcher? events = null)
    {
        var context = Substitute.For<IWidgetContext>();
        var settings = Substitute.For<IWidgetSettingsStore>();
        settings.ReadJsonAsync(Arg.Any<CancellationToken>()).Returns("{}");

        context.WidgetId.Returns(widgetId);
        context.Events.Returns(events ?? Substitute.For<IEventDispatcher>());
        context.Settings.Returns(settings);
        context.Island.Returns(requester);
        context.Theme.Returns(Substitute.For<IThemeTokenProvider>());
        context.Logger.Returns(Substitute.For<ILogger>());
        return context;
    }

    private static T? FindDescendantByAutomationId<T>(DependencyObject root, string automationId)
        where T : DependencyObject
    {
        if (root is T match
            && string.Equals(System.Windows.Automation.AutomationProperties.GetAutomationId(root), automationId, StringComparison.Ordinal))
        {
            return match;
        }

        var count = System.Windows.Media.VisualTreeHelper.GetChildrenCount(root);
        for (var i = 0; i < count; i++)
        {
            var found = FindDescendantByAutomationId<T>(System.Windows.Media.VisualTreeHelper.GetChild(root, i), automationId);
            if (found is not null)
            {
                return found;
            }
        }

        return null;
    }

    private sealed class MediaDeveloperUiHarness : IAsyncDisposable
    {
        private readonly UiTestHarness _shellHarness;
        private readonly IEventDispatcher _eventDispatcher;
        private readonly IDisposable _collapsedSub;
        private readonly IMediaSessionAdapter _mediaAdapter;
        private readonly ICodingAgentAdapter _agentAdapter;
        private readonly NowPlayingWidgetModule _nowPlayingModule;
        private readonly Dictionary<string, IWidgetModule> _modulesById;
        private string? _cachedPrimaryId;
        private object? _cachedPrimaryView;
        private string? _cachedCompanionId;
        private object? _cachedCompanionView;

        public MediaDeveloperUiHarness(
            UiTestHarness shellHarness,
            IEventDispatcher eventDispatcher,
            IMediaSessionAdapter mediaAdapter,
            ICodingAgentAdapter agentAdapter,
            NowPlayingWidgetModule nowPlayingModule,
            DeveloperWidgetModule developerModule,
            ControllableOneShotTimer finishedTimer)
        {
            _shellHarness = shellHarness;
            _eventDispatcher = eventDispatcher;
            _mediaAdapter = mediaAdapter;
            _agentAdapter = agentAdapter;
            _nowPlayingModule = nowPlayingModule;
            DeveloperModule = developerModule;
            FinishedTimer = finishedTimer;
            _modulesById = new Dictionary<string, IWidgetModule>(StringComparer.Ordinal)
            {
                [NowPlayingWidgetModule.Id] = _nowPlayingModule,
                [DeveloperWidgetModule.Id] = DeveloperModule
            };

            _collapsedSub = _eventDispatcher.Subscribe<CollapsedStatusIndicatorChangedEvent>(evt =>
                _shellHarness.IslandWindow.Dispatcher.BeginInvoke(() =>
                {
                    if (!evt.IsVisible)
                    {
                        _shellHarness.IslandWindow.SetCollapsedStatusContent(null);
                    }
                    else
                    {
                        _shellHarness.IslandWindow.SetCollapsedStatusContent(DeveloperModule.CreateCollapsedStatusView());
                    }
                }));

            _shellHarness.StateManager.CompactPillUpdated += OnCompactPillUpdated;
            _shellHarness.IslandWindow.Dispatcher.BeginInvoke(SyncCompactViews);
        }

        public DeveloperWidgetModule DeveloperModule { get; }
        public ControllableOneShotTimer FinishedTimer { get; }

        public void EmitMediaPlaying(string title, string artist)
        {
            var snapshot = new MediaSessionSnapshot
            {
                SourceAppId = "Spotify.exe",
                Title = title,
                Artist = artist,
                PlaybackState = MediaPlaybackState.Playing,
                CanPlayPause = true,
                LastUpdatedUtc = DateTimeOffset.UtcNow
            };
            _mediaAdapter.CurrentSession.Returns(snapshot);
            _mediaAdapter.SessionChanged += Raise.Event<EventHandler<MediaSessionSnapshot?>>(_mediaAdapter, snapshot);
        }

        public void EmitDeveloperSession(AgentStatus status, bool isFatalError, double? progressRatio = null)
        {
            var now = DateTimeOffset.UtcNow;
            var snapshot = new AgentSessionSnapshot(
                SessionId: "opencode:ui-1",
                AdapterId: "opencode",
                WorkspaceName: "shima",
                WorkspacePath: @"C:\repos\shima",
                ProcessId: null,
                Status: status,
                IsFatalError: isFatalError,
                ConnectionState: AgentConnectionState.Connected,
                TaskSummary: status == AgentStatus.AwaitingApproval ? "Approve Bash" : "Implementing companion pill",
                PendingToolName: status == AgentStatus.AwaitingApproval ? "Bash" : null,
                PendingActionSummary: status == AgentStatus.AwaitingApproval ? "dotnet test" : null,
                PendingRequestId: status == AgentStatus.AwaitingApproval ? "req_ui_1" : null,
                HasActionablePermissionRequest: status == AgentStatus.AwaitingApproval,
                StartedAtUtc: now.AddMinutes(-1),
                LastUpdatedAtUtc: now,
                ProgressRatio: progressRatio);
            _agentAdapter.SessionUpdated += Raise.Event<EventHandler<AgentSessionSnapshot>>(_agentAdapter, snapshot);
        }

        public async ValueTask DisposeAsync()
        {
            _collapsedSub.Dispose();
            _shellHarness.StateManager.CompactPillUpdated -= OnCompactPillUpdated;
            await _nowPlayingModule.DisposeAsync().ConfigureAwait(false);
            await DeveloperModule.DisposeAsync().ConfigureAwait(false);
        }

        private void OnCompactPillUpdated(object? sender, EventArgs e) =>
            _shellHarness.IslandWindow.Dispatcher.BeginInvoke(SyncCompactViews);

        private void SyncCompactViews()
        {
            var primaryId = _shellHarness.StateManager.CompactActiveWidgetId;
            if (string.IsNullOrWhiteSpace(primaryId) || !_modulesById.TryGetValue(primaryId, out var primaryModule))
            {
                _cachedPrimaryId = null;
                _cachedPrimaryView = null;
                _cachedCompanionId = null;
                _cachedCompanionView = null;
                _shellHarness.IslandWindow.SetCompactActiveContent(null);
                _shellHarness.IslandWindow.SetCompactCompanionContent(null);
                return;
            }

            if (!string.Equals(_cachedPrimaryId, primaryId, StringComparison.Ordinal))
            {
                _cachedPrimaryId = primaryId;
                _cachedPrimaryView = primaryModule.CreateCompactActiveView();
            }

            var companionId = _shellHarness.StateManager.CompactCompanionWidgetId;
            if (string.IsNullOrWhiteSpace(companionId)
                || !_modulesById.TryGetValue(companionId, out var companionModule)
                || companionModule is not ICompactCompanionViewProvider companionProvider)
            {
                _cachedCompanionId = null;
                _cachedCompanionView = null;
            }
            else if (!string.Equals(_cachedCompanionId, companionId, StringComparison.Ordinal))
            {
                _cachedCompanionId = companionId;
                _cachedCompanionView = companionProvider.CreateCompactCompanionView();
            }

            _shellHarness.IslandWindow.SetCompactActiveContent(_cachedPrimaryView);
            _shellHarness.IslandWindow.SetCompactCompanionContent(_cachedCompanionView);
        }
    }

    private sealed class ControllableOneShotTimer : IOneShotTimer
    {
        private Action? _callback;

        public bool IsPending { get; private set; }
        public TimeSpan? LastDelay { get; private set; }

        public void Schedule(TimeSpan delay, Action callback)
        {
            LastDelay = delay;
            _callback = callback;
            IsPending = true;
        }

        public void Cancel()
        {
            IsPending = false;
            _callback = null;
        }

        public void Fire()
        {
            if (!IsPending)
            {
                return;
            }

            var cb = _callback;
            IsPending = false;
            _callback = null;
            cb?.Invoke();
        }

        public void Dispose() => Cancel();
    }

    private sealed class StaWpfTestHost : IDisposable
    {
        private readonly TaskCompletionSource<Dispatcher> _dispatcherReady = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly Thread _thread;

        public StaWpfTestHost()
        {
            _thread = new Thread(() =>
            {
                if (Application.Current is null)
                {
                    _ = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
                }

                var dispatcher = Dispatcher.CurrentDispatcher;
                _dispatcherReady.SetResult(dispatcher);
                Dispatcher.Run();
            })
            {
                IsBackground = true
            };
            _thread.SetApartmentState(ApartmentState.STA);
            _thread.Start();
        }

        public async Task<T> RunAsync<T>(Func<T> func)
        {
            var dispatcher = await _dispatcherReady.Task.ConfigureAwait(false);
            return await dispatcher.InvokeAsync(func).Task.ConfigureAwait(false);
        }

        public async Task RunAsync(Action action)
        {
            var dispatcher = await _dispatcherReady.Task.ConfigureAwait(false);
            await dispatcher.InvokeAsync(action).Task.ConfigureAwait(false);
        }

        public async Task PumpAsync()
        {
            var dispatcher = await _dispatcherReady.Task.ConfigureAwait(false);
            await dispatcher.InvokeAsync(static () => { }, DispatcherPriority.Background).Task.ConfigureAwait(false);
        }

        public void Dispose()
        {
            if (_dispatcherReady.Task.IsCompletedSuccessfully)
            {
                var dispatcher = _dispatcherReady.Task.Result;
                if (!dispatcher.HasShutdownStarted)
                {
                    dispatcher.BeginInvokeShutdown(DispatcherPriority.Background);
                }
            }

            _thread.Join(TimeSpan.FromSeconds(5));
        }
    }
}
