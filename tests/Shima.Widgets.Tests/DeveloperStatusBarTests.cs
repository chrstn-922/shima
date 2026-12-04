using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using FluentAssertions;
using NSubstitute;
using Shima.Core.Contracts;
using Shima.Core.Shell;
using Shima.Widgets.Developer;
using Shima.Widgets.Developer.Views;
using Xunit;

namespace Shima.Widgets.Tests;

public sealed class DeveloperStatusBarTests
{
    [Fact]
    public async Task DeveloperBar_StrictRealProgress_StaysZeroUntilReportedTracksUpdatesAndHoldsFinishedForTenSeconds()
    {
        var now = new DateTimeOffset(2026, 12, 4, 10, 0, 0, TimeSpan.Zero);
        var adapter = Substitute.For<ICodingAgentAdapter>();
        adapter.AdapterId.Returns("opencode");
        adapter.DisplayName.Returns("OpenCode");
        adapter.ConnectionState.Returns(AgentConnectionState.Connected);
        adapter.Capabilities.Returns(new AgentCapabilities(true, true, false, true, true, []));
        adapter.CheckHealthAsync(Arg.Any<CancellationToken>())
            .Returns(new AdapterHealthResult(AdapterHealthStatus.Healthy, "Healthy"));
        adapter.StartAsync(Arg.Any<CancellationToken>()).Returns(Task.CompletedTask);
        adapter.StopAsync(Arg.Any<CancellationToken>()).Returns(Task.CompletedTask);

        var logRepo = Substitute.For<IAgentSessionLogRepository>();
        logRepo.GetRecentAsync(Arg.Any<int>(), Arg.Any<CancellationToken>()).Returns(Array.Empty<AgentSessionLogEntry>());
        logRepo.PruneFinishedSessionsAsync(Arg.Any<int>(), Arg.Any<CancellationToken>()).Returns(0);

        var prefs = Substitute.For<IAppPreferencesService>();
        prefs.Current.Returns(new AppPreferencesSnapshot { OpenCodeOptInEnabled = true });

        var finishedTimer = new TestOneShotTimer();
        var errorTimer = new TestOneShotTimer();
        var retentionTimer = new TestOneShotTimer();

        await using var module = new DeveloperWidgetModule(
            [adapter],
            logRepo,
            prefs,
            finishedTimer,
            errorTimer,
            retentionTimer,
            utcNowProvider: () => now);

        var events = new InMemoryEventDispatcher();
        var stateManager = new IslandStateManager(new OverlayPinController());
        var requester = new IslandAttentionRequester(stateManager);
        await module.InitializeAsync(CreateContext(events, requester), CancellationToken.None);

        // a) Running task with no progress -> stays at 0% (zero fake/indeterminate fill)
        adapter.SessionUpdated += Raise.Event<EventHandler<AgentSessionSnapshot>>(
            adapter,
            BuildSnapshot("opencode:1", AgentStatus.Working, now, progressRatio: null));

        module.ViewModel.BarVisualState.Should().Be(DeveloperBarVisualState.Working);
        module.ViewModel.IsCollapsedBarVisible.Should().BeTrue();
        module.ViewModel.HasDeterminateProgress.Should().BeFalse();
        module.ViewModel.BarFillPercent.Should().Be(0.0);

        // b) Real numeric progress updates (0.25 -> 0.75, clamped out-of-range handled)
        adapter.SessionUpdated += Raise.Event<EventHandler<AgentSessionSnapshot>>(
            adapter,
            BuildSnapshot("opencode:1", AgentStatus.Working, now.AddSeconds(2), progressRatio: 0.25));
        module.ViewModel.HasDeterminateProgress.Should().BeTrue();
        module.ViewModel.BarFillPercent.Should().BeApproximately(25.0, 0.01);

        adapter.SessionUpdated += Raise.Event<EventHandler<AgentSessionSnapshot>>(
            adapter,
            BuildSnapshot("opencode:1", AgentStatus.Working, now.AddSeconds(4), progressRatio: 0.75));
        module.ViewModel.BarFillPercent.Should().BeApproximately(75.0, 0.01);

        // c) Finished -> fills to 100% solid green pill: 7s steady -> 3s blink -> 240ms collapse -> Idle
        adapter.SessionUpdated += Raise.Event<EventHandler<AgentSessionSnapshot>>(
            adapter,
            BuildSnapshot("opencode:1", AgentStatus.Finished, now.AddSeconds(6)));

        module.ViewModel.BarVisualState.Should().Be(DeveloperBarVisualState.Finished);
        module.ViewModel.FinishedPhase.Should().Be(FinishedHoldPhase.Steady);
        module.ViewModel.IsCollapsedBarVisible.Should().BeTrue();
        module.ViewModel.BarFillPercent.Should().Be(100.0);
        module.ViewModel.BarFillBrushKey.Should().Be("AgentStatusFinishedBrush");
        finishedTimer.IsPending.Should().BeTrue();
        finishedTimer.LastDelay.Should().Be(TimeSpan.FromSeconds(7));

        // 7s -> 10s (last 3 seconds): transitions to Blinking phase
        finishedTimer.Fire();
        module.ViewModel.BarVisualState.Should().Be(DeveloperBarVisualState.Finished);
        module.ViewModel.FinishedPhase.Should().Be(FinishedHoldPhase.Blinking);
        finishedTimer.IsPending.Should().BeTrue();
        finishedTimer.LastDelay.Should().Be(TimeSpan.FromSeconds(3));

        // At 10s: enters 240ms Collapsing phase, then hides cleanly while keeping row in list
        finishedTimer.Fire();
        module.ViewModel.BarVisualState.Should().Be(DeveloperBarVisualState.Finished);
        module.ViewModel.FinishedPhase.Should().Be(FinishedHoldPhase.Collapsing);
        finishedTimer.IsPending.Should().BeTrue();
        finishedTimer.LastDelay.Should().Be(DeveloperWidgetViewModel.DefaultFinishedExitCollapseDuration);

        finishedTimer.Fire();
        module.ViewModel.BarVisualState.Should().Be(DeveloperBarVisualState.Idle);
        module.ViewModel.FinishedPhase.Should().Be(FinishedHoldPhase.None);
        module.ViewModel.IsCollapsedBarVisible.Should().BeFalse();
        module.ViewModel.BarFillPercent.Should().Be(0.0);
        module.ViewModel.Sessions.Should().ContainSingle(s => s.SessionId == "opencode:1");

        // d) New task starting during last-3s Blinking cancels timer and resets cleanly to 0%
        adapter.SessionUpdated += Raise.Event<EventHandler<AgentSessionSnapshot>>(
            adapter,
            BuildSnapshot("opencode:2", AgentStatus.Finished, now.AddSeconds(20)));
        finishedTimer.Fire(); // -> Blinking
        module.ViewModel.FinishedPhase.Should().Be(FinishedHoldPhase.Blinking);

        adapter.SessionUpdated += Raise.Event<EventHandler<AgentSessionSnapshot>>(
            adapter,
            BuildSnapshot("opencode:3", AgentStatus.Working, now.AddSeconds(22), progressRatio: null));
        finishedTimer.IsPending.Should().BeFalse();
        module.ViewModel.BarVisualState.Should().Be(DeveloperBarVisualState.Working);
        module.ViewModel.FinishedPhase.Should().Be(FinishedHoldPhase.None);
        module.ViewModel.BarFillPercent.Should().Be(0.0);

        // e) Early manual dismiss (x) during Collapsing cancels timer and hides bar immediately
        adapter.SessionUpdated += Raise.Event<EventHandler<AgentSessionSnapshot>>(
            adapter,
            BuildSnapshot("opencode:3", AgentStatus.Finished, now.AddSeconds(24)));
        finishedTimer.Fire(); // -> Blinking
        finishedTimer.Fire(); // -> Collapsing
        module.ViewModel.FinishedPhase.Should().Be(FinishedHoldPhase.Collapsing);
        finishedTimer.IsPending.Should().BeTrue();

        module.ViewModel.DismissSession("opencode:2");
        module.ViewModel.DismissSession("opencode:3");
        finishedTimer.IsPending.Should().BeFalse();
        module.ViewModel.BarVisualState.Should().Be(DeveloperBarVisualState.Idle);
        module.ViewModel.FinishedPhase.Should().Be(FinishedHoldPhase.None);
        module.ViewModel.IsCollapsedBarVisible.Should().BeFalse();
    }

    [Fact]
    public async Task DeveloperStatusBarViews_StaRender_TrackZeroThenRealProgressThenFinishedAutoHide()
    {
        var now = new DateTimeOffset(2026, 12, 4, 10, 0, 0, TimeSpan.Zero);
        var adapter = Substitute.For<ICodingAgentAdapter>();
        adapter.AdapterId.Returns("opencode");
        adapter.DisplayName.Returns("OpenCode");
        adapter.ConnectionState.Returns(AgentConnectionState.Connected);
        adapter.Capabilities.Returns(new AgentCapabilities(true, true, false, true, true, []));
        adapter.CheckHealthAsync(Arg.Any<CancellationToken>())
            .Returns(new AdapterHealthResult(AdapterHealthStatus.Healthy, "Healthy"));
        adapter.StartAsync(Arg.Any<CancellationToken>()).Returns(Task.CompletedTask);
        adapter.StopAsync(Arg.Any<CancellationToken>()).Returns(Task.CompletedTask);

        var logRepo = Substitute.For<IAgentSessionLogRepository>();
        logRepo.GetRecentAsync(Arg.Any<int>(), Arg.Any<CancellationToken>()).Returns(Array.Empty<AgentSessionLogEntry>());
        logRepo.PruneFinishedSessionsAsync(Arg.Any<int>(), Arg.Any<CancellationToken>()).Returns(0);

        var prefs = Substitute.For<IAppPreferencesService>();
        prefs.Current.Returns(new AppPreferencesSnapshot { OpenCodeOptInEnabled = true });

        var finishedTimer = new TestOneShotTimer();
        using var vm = new DeveloperWidgetViewModel(
            [adapter],
            logRepo,
            prefs,
            finishedTimer,
            new TestOneShotTimer(),
            new TestOneShotTimer(),
            utcNowProvider: () => now);
        await vm.InitializeAsync(CreateContext(new InMemoryEventDispatcher(), Substitute.For<IIslandAttentionRequester>()), CancellationToken.None);

        Exception? staException = null;
        var done = new ManualResetEventSlim(false);
        var thread = new Thread(() =>
        {
            try
            {
                var view = new DeveloperCollapsedBarView(vm);
                view.SetReducedMotion(true);

                adapter.SessionUpdated += Raise.Event<EventHandler<AgentSessionSnapshot>>(
                    adapter,
                    BuildSnapshot("opencode:sta", AgentStatus.Working, now, progressRatio: null));
                Dispatcher.CurrentDispatcher.Invoke(DispatcherPriority.Background, static () => { });

                var bar = (ProgressBar)view.FindName("CollapsedProgressBar");
                bar.Value.Should().Be(0.0);
                view.IsWorkingFillActive.Should().BeFalse();

                adapter.SessionUpdated += Raise.Event<EventHandler<AgentSessionSnapshot>>(
                    adapter,
                    BuildSnapshot("opencode:sta", AgentStatus.Working, now.AddSeconds(1), progressRatio: 0.45));
                Dispatcher.CurrentDispatcher.Invoke(DispatcherPriority.Background, static () => { });
                bar.Value.Should().BeApproximately(45.0, 0.01);

                adapter.SessionUpdated += Raise.Event<EventHandler<AgentSessionSnapshot>>(
                    adapter,
                    BuildSnapshot("opencode:sta", AgentStatus.Finished, now.AddSeconds(2)));
                Dispatcher.CurrentDispatcher.Invoke(DispatcherPriority.Background, static () => { });
                bar.Value.Should().Be(100.0);
                bar.Visibility.Should().Be(Visibility.Visible);

                finishedTimer.Fire(); // Steady -> Blinking
                finishedTimer.Fire(); // Blinking -> Idle immediately (Reduced Motion skips collapse)
                Dispatcher.CurrentDispatcher.Invoke(DispatcherPriority.Background, static () => { });
                bar.Visibility.Should().Be(Visibility.Collapsed);
            }
            catch (Exception ex)
            {
                staException = ex;
            }
            finally
            {
                Dispatcher.CurrentDispatcher.InvokeShutdown();
                done.Set();
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        done.Wait(TimeSpan.FromSeconds(10)).Should().BeTrue();
        staException.Should().BeNull();
    }

    [Theory]
    [InlineData(ScreenEdge.Top)]
    [InlineData(ScreenEdge.Right)]
    public async Task DeveloperStatusBarViews_CompletionFromZero_SnapsToFullGreenHoldsBlinksAndCollapsesToCenter(ScreenEdge dockEdge)
    {
        var now = new DateTimeOffset(2026, 12, 4, 10, 0, 0, TimeSpan.Zero);
        var adapter = Substitute.For<ICodingAgentAdapter>();
        adapter.AdapterId.Returns("opencode");
        adapter.DisplayName.Returns("OpenCode");
        adapter.ConnectionState.Returns(AgentConnectionState.Connected);
        adapter.Capabilities.Returns(new AgentCapabilities(true, true, false, true, true, []));
        adapter.CheckHealthAsync(Arg.Any<CancellationToken>())
            .Returns(new AdapterHealthResult(AdapterHealthStatus.Healthy, "Healthy"));
        adapter.StartAsync(Arg.Any<CancellationToken>()).Returns(Task.CompletedTask);
        adapter.StopAsync(Arg.Any<CancellationToken>()).Returns(Task.CompletedTask);

        var logRepo = Substitute.For<IAgentSessionLogRepository>();
        logRepo.GetRecentAsync(Arg.Any<int>(), Arg.Any<CancellationToken>()).Returns(Array.Empty<AgentSessionLogEntry>());
        logRepo.PruneFinishedSessionsAsync(Arg.Any<int>(), Arg.Any<CancellationToken>()).Returns(0);

        var prefs = Substitute.For<IAppPreferencesService>();
        prefs.Current.Returns(new AppPreferencesSnapshot { OpenCodeOptInEnabled = true });

        var finishedTimer = new TestOneShotTimer();
        using var vm = new DeveloperWidgetViewModel(
            [adapter],
            logRepo,
            prefs,
            finishedTimer,
            new TestOneShotTimer(),
            new TestOneShotTimer(),
            utcNowProvider: () => now);
        await vm.InitializeAsync(CreateContext(new InMemoryEventDispatcher(), Substitute.For<IIslandAttentionRequester>()), CancellationToken.None);

        Exception? staException = null;
        var done = new ManualResetEventSlim(false);
        var thread = new Thread(() =>
        {
            Window? host = null;
            try
            {
                var view = new DeveloperCollapsedBarView(vm);
                view.SetIslandPlacement(IslandStyle.EdgeDock, dockEdge);
                view.SetReducedMotion(false);

                host = new Window
                {
                    Width = dockEdge == ScreenEdge.Top ? 200 : 12,
                    Height = dockEdge == ScreenEdge.Top ? 12 : 90,
                    WindowStyle = WindowStyle.None,
                    ShowInTaskbar = false,
                    AllowsTransparency = true,
                    Background = System.Windows.Media.Brushes.Transparent,
                    Left = -10000,
                    Top = -10000,
                    Content = view
                };
                host.Show();

                // 1. Working at 0% (no determinate progress) -> Value stays 0 and WorkingOriginPip shows
                adapter.SessionUpdated += Raise.Event<EventHandler<AgentSessionSnapshot>>(
                    adapter,
                    BuildSnapshot("opencode:zero-done", AgentStatus.Working, now, progressRatio: null));
                Dispatcher.CurrentDispatcher.Invoke(DispatcherPriority.Background, static () => { });
                host.UpdateLayout();

                var bar = (ProgressBar)view.FindName("CollapsedProgressBar");
                bar.ApplyTemplate();
                var indicator = (FrameworkElement)bar.Template.FindName("PART_Indicator", bar);
                var pip = (FrameworkElement)bar.Template.FindName("WorkingOriginPip", bar);

                bar.Value.Should().Be(0.0);
                view.IsWorkingFillActive.Should().BeFalse();
                view.IsWorkingPipPulseActive.Should().BeTrue();
                pip.Visibility.Should().Be(Visibility.Visible);

                // Toggling Reduced Motion mid-Working stops pulse and keeps pip steady at 1.0
                view.SetReducedMotion(true);
                Dispatcher.CurrentDispatcher.Invoke(DispatcherPriority.Background, static () => { });
                view.IsWorkingPipPulseActive.Should().BeFalse();
                pip.Opacity.Should().BeApproximately(1.0, 0.01);

                view.SetReducedMotion(false);
                Dispatcher.CurrentDispatcher.Invoke(DispatcherPriority.Background, static () => { });
                view.IsWorkingPipPulseActive.Should().BeTrue();

                // 2. Jump straight from 0% to Finished -> snaps immediately to 100% solid green with Scale=1, stops pip pulse, and full rendered indicator size
                adapter.SessionUpdated += Raise.Event<EventHandler<AgentSessionSnapshot>>(
                    adapter,
                    BuildSnapshot("opencode:zero-done", AgentStatus.Finished, now.AddSeconds(1), progressRatio: null));
                Dispatcher.CurrentDispatcher.Invoke(DispatcherPriority.Background, static () => { });
                host.UpdateLayout();

                bar.Value.Should().Be(100.0);
                view.IsWorkingPipPulseActive.Should().BeFalse();
                pip.Opacity.Should().BeApproximately(1.0, 0.01);
                pip.Visibility.Should().Be(Visibility.Collapsed);
                var scale = (System.Windows.Media.ScaleTransform)bar.RenderTransform;
                scale.ScaleX.Should().BeApproximately(1.0, 0.01);
                scale.ScaleY.Should().BeApproximately(1.0, 0.01);

                var indicatorRect = indicator.TransformToAncestor(view)
                    .TransformBounds(new Rect(0, 0, indicator.ActualWidth, indicator.ActualHeight));
                if (dockEdge == ScreenEdge.Top)
                {
                    indicatorRect.Width.Should().BeGreaterOrEqualTo(180.0);
                    indicatorRect.Height.Should().BeApproximately(4.0, 0.2);
                }
                else
                {
                    indicatorRect.Height.Should().BeGreaterOrEqualTo(80.0);
                    indicatorRect.Width.Should().BeApproximately(4.0, 0.2);
                }

                // 3. Steady (7s) -> Blinking (3s) -> Collapsing (center 0.5,0.5) -> Collapsed/Idle
                vm.FinishedPhase.Should().Be(FinishedHoldPhase.Steady);
                finishedTimer.Fire();
                Dispatcher.CurrentDispatcher.Invoke(DispatcherPriority.Background, static () => { });
                vm.FinishedPhase.Should().Be(FinishedHoldPhase.Blinking);
                view.IsFinishedBlinkActive.Should().BeTrue();

                finishedTimer.Fire();
                Dispatcher.CurrentDispatcher.Invoke(DispatcherPriority.Background, static () => { });
                vm.FinishedPhase.Should().Be(FinishedHoldPhase.Collapsing);
                view.IsFinishedCollapsingActive.Should().BeTrue();
                bar.RenderTransformOrigin.Should().Be(new Point(0.5, 0.5));

                finishedTimer.Fire();
                Dispatcher.CurrentDispatcher.Invoke(DispatcherPriority.Background, static () => { });
                vm.BarVisualState.Should().Be(DeveloperBarVisualState.Idle);
                bar.Visibility.Should().Be(Visibility.Collapsed);
            }
            catch (Exception ex)
            {
                staException = ex;
            }
            finally
            {
                host?.Close();
                Dispatcher.CurrentDispatcher.InvokeShutdown();
                done.Set();
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        done.Wait(TimeSpan.FromSeconds(10)).Should().BeTrue();
        staException.Should().BeNull();
    }

    private static AgentSessionSnapshot BuildSnapshot(
        string sessionId,
        AgentStatus status,
        DateTimeOffset now,
        double? progressRatio = null) =>
        new(
            sessionId,
            "opencode",
            "shima",
            @"C:\repos\shima",
            null,
            status,
            false,
            AgentConnectionState.Connected,
            "Build check",
            null,
            null,
            null,
            false,
            now,
            now,
            progressRatio);

    private static IWidgetContext CreateContext(IEventDispatcher events, IIslandAttentionRequester requester)
    {
        var settings = Substitute.For<IWidgetSettingsStore>();
        settings.ReadJsonAsync(Arg.Any<CancellationToken>()).Returns("{}");
        var ctx = Substitute.For<IWidgetContext>();
        ctx.WidgetId.Returns(DeveloperWidgetModule.Id);
        ctx.Events.Returns(events);
        ctx.Settings.Returns(settings);
        ctx.Island.Returns(requester);
        ctx.Theme.Returns(Substitute.For<IThemeTokenProvider>());
        ctx.Logger.Returns(Substitute.For<ILogger>());
        return ctx;
    }

    private sealed class TestOneShotTimer : IOneShotTimer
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
}
