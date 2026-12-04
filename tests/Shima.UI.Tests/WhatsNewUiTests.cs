using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Threading;
using FluentAssertions;
using NSubstitute;
using Shima.Core.Appearance;
using Shima.Core.Contracts;
using Shima.Core.Shell;
using Shima.Infrastructure.Appearance;
using Shima.Infrastructure.Color;
using Shima.Infrastructure.Storage;
using Shima.Presentation.Settings;
using Shima.Presentation.WhatsNew;
using Shima.Presentation.WhatsNew.Demos;
using Xunit;

namespace Shima.UI.Tests;

public sealed class WhatsNewUiTests
{
    [Fact]
    public void WhatsNewWindow_NavigatesAllSixSlides_HonorsReducedMotion_AndStopsAllLoopsOnClose()
    {
        Exception? staException = null;
        var done = new ManualResetEventSlim(false);
        var thread = new Thread(() =>
        {
            try
            {
                if (Application.Current is null)
                {
                    _ = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
                }

                var powerMonitor = Substitute.For<IPowerAndMotionMonitor>();
                powerMonitor.IsReducedMotionEnabled.Returns(false);

                var window = new WhatsNewWindow(powerMonitor, versionLabel: "1.1.0");
                window.Show();
                PumpDispatcher();
                Thread.Sleep(220);
                PumpDispatcher();

                var rootContainer = (FrameworkElement)window.FindName("WhatsNewRootContainer");
                var rootScale = (System.Windows.Media.ScaleTransform)window.FindName("WhatsNewOpenScaleTransform");
                rootContainer.Opacity.Should().BeApproximately(1.0, 0.01);
                rootScale.ScaleX.Should().BeApproximately(1.0, 0.01);
                rootScale.ScaleY.Should().BeApproximately(1.0, 0.01);

                window.SlideCount.Should().Be(6);
                window.CurrentSlideIndex.Should().Be(0);
                var versionBadge = (TextBlock)window.FindName("VersionBadgeText");
                versionBadge.Text.Should().Be("v1.1.0");

                var backBtn = (Button)window.FindName("BackButton");
                var nextBtn = (Button)window.FindName("NextOrDoneButton");
                var headline = (TextBlock)window.FindName("SlideHeadlineText");
                var body = (TextBlock)window.FindName("SlideBodyText");

                backBtn.IsEnabled.Should().BeFalse();
                nextBtn.Content.Should().Be("Next");
                headline.Text.Should().Be("Fresh Styles & Glowing Borders");
                window.ActiveScene.Should().NotBeNull();
                window.ActiveScene!.IsLiveLoopRunning.Should().BeTrue();

                // Step forward across all 6 slides and verify previous slides stop looping
                var visitedScenes = new List<IWhatsNewDemoScene> { window.ActiveScene! };
                for (var expectedIdx = 1; expectedIdx < 6; expectedIdx++)
                {
                    nextBtn.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent, nextBtn));
                    PumpDispatcher();

                    window.CurrentSlideIndex.Should().Be(expectedIdx);
                    backBtn.IsEnabled.Should().BeTrue();
                    nextBtn.Content.Should().Be(expectedIdx == 5 ? "Got it" : "Next");

                    var currentScene = window.ActiveScene!;
                    currentScene.Should().NotBeNull();
                    currentScene.IsLiveLoopRunning.Should().BeTrue();
                    foreach (var prev in visitedScenes)
                    {
                        prev.IsLiveLoopRunning.Should().BeFalse("switching slides must immediately stop inactive demo loops");
                    }

                    visitedScenes.Add(currentScene);
                    headline.Text.Should().NotBeNullOrWhiteSpace();
                    body.Text.Should().NotBeNullOrWhiteSpace();
                }

                // Navigate Back from slide 6 -> slide 5
                backBtn.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent, backBtn));
                PumpDispatcher();
                window.CurrentSlideIndex.Should().Be(4);
                nextBtn.Content.Should().Be("Next");
                visitedScenes[5].IsLiveLoopRunning.Should().BeFalse();
                visitedScenes[4].IsLiveLoopRunning.Should().BeTrue();

                // Live Reduced Motion toggle pauses active loop and snaps to HeroKeyframeSeconds
                powerMonitor.ReducedMotionChanged += Raise.Event<EventHandler<bool>>(powerMonitor, true);
                PumpDispatcher();
                visitedScenes[4].IsLiveLoopRunning.Should().BeFalse();
                visitedScenes[4].CurrentTimeSeconds.Should().BeApproximately(visitedScenes[4].HeroKeyframeSeconds, 0.01);

                // Toggling Reduced Motion back off resumes live loop on active slide only
                powerMonitor.ReducedMotionChanged += Raise.Event<EventHandler<bool>>(powerMonitor, false);
                PumpDispatcher();
                visitedScenes[4].IsLiveLoopRunning.Should().BeTrue();
                visitedScenes[0].IsLiveLoopRunning.Should().BeFalse();

                // Return to slide 6 and click "Got it" -> closes window and stops all loops
                nextBtn.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent, nextBtn));
                PumpDispatcher();
                nextBtn.Content.Should().Be("Got it");

                nextBtn.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent, nextBtn));
                PumpDispatcher();

                foreach (var scene in visitedScenes)
                {
                    scene.IsLiveLoopRunning.Should().BeFalse("closing WhatsNewWindow must halt every demo loop");
                }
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
        done.Wait(TimeSpan.FromSeconds(20)).Should().BeTrue();
        staException.Should().BeNull();
    }

    [Fact]
    public void DockAndFloatDemo_SideDockPhase_RendersConcaveSideEdgePath_FlushToStageEdge_Deterministically()
    {
        Exception? staException = null;
        var done = new ManualResetEventSlim(false);
        var thread = new Thread(() =>
        {
            try
            {
                if (Application.Current is null)
                {
                    _ = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
                }

                var demo = new DockAndFloatDemo
                {
                    Width = 960,
                    Height = 540
                };
                demo.StopLiveLoop();
                demo.SeekToTime(5.4);
                WhatsNewRecorderTests.LayoutElementOffscreen(demo);

                var sideHost = (FrameworkElement)demo.FindName("SideEdgeCapsule");
                var sideShape = (System.Windows.Shapes.Path)demo.FindName("SideEdgeShapePath");
                var sideGlow = (System.Windows.Shapes.Path)demo.FindName("SideEdgeGlowPath");

                sideHost.Opacity.Should().BeApproximately(1.0, 0.01);
                Canvas.GetLeft(sideHost).Should().BeApproximately(0.0, 0.01);
                Canvas.GetTop(sideHost).Should().BeGreaterOrEqualTo(20.0);

                sideShape.Data.Should().NotBeNull();
                sideShape.Data.IsEmpty().Should().BeFalse();
                ReferenceEquals(sideShape.Data, sideGlow.Data).Should().BeTrue();
                sideShape.Data.FillContains(new Point(6.0, 2.0)).Should().BeFalse("concave shoulder cutout must stay outside");
                sideShape.Data.FillContains(new Point(0.5, 7.0)).Should().BeTrue("flared shoulder near left edge must be filled");
                sideShape.Data.FillContains(new Point(14.0, 68.0)).Should().BeTrue();

                sideGlow.Clip.Should().NotBeNull();
                sideGlow.Clip!.FillContains(new Point(14.0, 68.0)).Should().BeFalse();
                sideGlow.Clip.FillContains(new Point(14.0, -8.0)).Should().BeTrue();

                var bmp1 = WhatsNewRecorderTests.CaptureBitmap(demo);
                demo.SeekToTime(1.2);
                demo.SeekToTime(5.4);
                WhatsNewRecorderTests.LayoutElementOffscreen(demo);
                var bmp2 = WhatsNewRecorderTests.CaptureBitmap(demo);
                ExtractPixelBytes(bmp1).Should().Equal(ExtractPixelBytes(bmp2));

                demo.SetReducedMotion(true);
                demo.CurrentTimeSeconds.Should().BeApproximately(demo.HeroKeyframeSeconds, 0.01);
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
        done.Wait(TimeSpan.FromSeconds(15)).Should().BeTrue();
        staException.Should().BeNull();
    }

    [Fact]
    public void AllSixWhatsNewDemoScenes_SeekToTime_RenderDeterministicFramesViaRenderTargetBitmap()
    {
        Exception? staException = null;
        var done = new ManualResetEventSlim(false);
        var thread = new Thread(() =>
        {
            try
            {
                if (Application.Current is null)
                {
                    _ = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
                }

                var slides = WhatsNewSlideCatalog.CreateDefaultSlides();
                slides.Should().HaveCount(6);

                foreach (var slide in slides)
                {
                    var sceneA = slide.CreateScene();
                    var sceneB = slide.CreateScene();
                    sceneA.StopLiveLoop();
                    sceneB.StopLiveLoop();

                    var elemA = (FrameworkElement)sceneA;
                    var elemB = (FrameworkElement)sceneB;
                    elemA.Width = 960;
                    elemA.Height = 540;
                    elemB.Width = 960;
                    elemB.Height = 540;

                    var sampleT = slide.Index == 2 ? 1.5 : sceneA.DurationSeconds * 0.45;
                    sceneA.SeekToTime(sampleT);
                    sceneB.SeekToTime(sampleT);
                    WhatsNewRecorderTests.LayoutElementOffscreen(elemA);
                    WhatsNewRecorderTests.LayoutElementOffscreen(elemB);

                    var bmpA1 = WhatsNewRecorderTests.CaptureBitmap(elemA);
                    var bmpB1 = WhatsNewRecorderTests.CaptureBitmap(elemB);
                    var bytesA1 = ExtractPixelBytes(bmpA1);
                    var bytesB1 = ExtractPixelBytes(bmpB1);

                    // Non-blank check (contains visible non-zero pixels) and exact frame-for-frame determinism
                    bytesA1.Any(b => b != 0).Should().BeTrue($"scene '{slide.Slug}' must render visible pixels");
                    bytesA1.Should().Equal(bytesB1, $"scene '{slide.Slug}' must render deterministically at t={sampleT:F2}s");

                    // Advancing to a distinct phase produces visibly updated frame content
                    var laterT = (sampleT + (sceneA.DurationSeconds * 0.42)) % sceneA.DurationSeconds;
                    sceneA.SeekToTime(laterT);
                    WhatsNewRecorderTests.LayoutElementOffscreen(elemA);
                    var bytesA2 = ExtractPixelBytes(WhatsNewRecorderTests.CaptureBitmap(elemA));
                    bytesA2.SequenceEqual(bytesA1).Should().BeFalse($"scene '{slide.Slug}' must animate across timeline phases");
                }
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
        done.Wait(TimeSpan.FromSeconds(25)).Should().BeTrue();
        staException.Should().BeNull();
    }

    [Fact]
    public async Task SettingsWindow_AboutSection_ExposesWhatsNewReopenAction()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"shima-whatsnew-about-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempRoot);
        try
        {
            var colorService = new ColorProcessingService();
            var presetManager = new PresetManager(
                new AtomicPresetCatalogRepository(new AtomicConfigStore<PresetCatalog>(tempRoot)),
                colorService);
            var appearanceManager = new AppearanceManager(
                new AtomicAppearanceConfigRepository(new AtomicConfigStore<AppearanceConfiguration>(tempRoot)),
                presetManager,
                colorService,
                new OverlayPinController());
            await appearanceManager.InitializeAsync();

            Exception? staException = null;
            var done = new ManualResetEventSlim(false);
            var thread = new Thread(() =>
            {
                try
                {
                    if (Application.Current is null)
                    {
                        _ = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
                    }

                    var prefs = Substitute.For<IAppPreferencesService>();
                    prefs.Current.Returns(new AppPreferencesSnapshot());
                    var logs = Substitute.For<IDiagnosticLogService>();
                    logs.GetRecentSanitizedLines(Arg.Any<int>()).Returns(Array.Empty<string>());

                    var settings = new SettingsWindow(appearanceManager, presetManager, colorService, prefs, logs);
                    var reopenedCount = 0;
                    settings.AttachWhatsNewCallback(() => reopenedCount++);
                    settings.Show();
                    PumpDispatcher();

                    settings.SelectSection("About");
                    settings.UpdateLayout();
                    PumpDispatcher();

                    var aboutPanel = (FrameworkElement)settings.FindName("PanelAbout");
                    aboutPanel.Visibility.Should().Be(Visibility.Visible);

                    var openBtn = (Button)settings.FindName("OpenWhatsNewButton");
                    openBtn.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent, openBtn));
                    reopenedCount.Should().Be(1);

                    settings.Close();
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
            done.Wait(TimeSpan.FromSeconds(15)).Should().BeTrue();
            staException.Should().BeNull();
        }
        finally
        {
            try
            {
                Directory.Delete(tempRoot, recursive: true);
            }
            catch
            {
            }
        }
    }

    [Fact]
    public void WhatsNewWindow_StepIndicators_AnimateSmoothlyOnSwitch_SupportDirectClick_AndSnapUnderReducedMotion()
    {
        Exception? staException = null;
        var done = new ManualResetEventSlim(false);
        var thread = new Thread(() =>
        {
            try
            {
                if (Application.Current is null)
                {
                    _ = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
                }

                var powerMonitor = Substitute.For<IPowerAndMotionMonitor>();
                powerMonitor.IsReducedMotionEnabled.Returns(false);

                var window = new WhatsNewWindow(powerMonitor, versionLabel: "1.1.0");
                window.Show();
                PumpDispatcher();

                var dotsPanel = (Panel)window.FindName("ProgressDotsPanel");
                var copyPanel = (StackPanel)window.FindName("SlideCopyPanel");
                dotsPanel.Children.Count.Should().Be(6);

                var dot0 = (Border)dotsPanel.Children[0];
                var dot1 = (Border)dotsPanel.Children[1];
                var dot3 = (Border)dotsPanel.Children[3];
                var dot5 = (Border)dotsPanel.Children[5];

                dot0.Width.Should().BeApproximately(WhatsNewWindow.ActiveIndicatorWidthDip, 0.1);
                dot3.Width.Should().BeApproximately(WhatsNewWindow.InactiveIndicatorWidthDip, 0.1);

                // Clicking dot 3 jumps directly to slide 3 and starts smooth morph animation
                dot3.RaiseEvent(new System.Windows.Input.MouseButtonEventArgs(
                    System.Windows.Input.Mouse.PrimaryDevice, 0, System.Windows.Input.MouseButton.Left)
                {
                    RoutedEvent = UIElement.MouseLeftButtonUpEvent,
                    Source = dot3
                });
                PumpDispatcher();

                window.CurrentSlideIndex.Should().Be(3);
                dot3.HasAnimatedProperties.Should().BeTrue();
                copyPanel.HasAnimatedProperties.Should().BeTrue();

                // Wait for morph duration (~220ms) to complete cleanly
                Thread.Sleep(300);
                PumpDispatcher();
                dot3.Width.Should().BeApproximately(WhatsNewWindow.ActiveIndicatorWidthDip, 0.5);
                dot0.Width.Should().BeApproximately(WhatsNewWindow.InactiveIndicatorWidthDip, 0.5);

                // Rapid back-to-back click switches (dot 5 -> dot 1) settle cleanly on dot 1 with no stuck clocks
                dot5.RaiseEvent(new System.Windows.Input.MouseButtonEventArgs(
                    System.Windows.Input.Mouse.PrimaryDevice, 0, System.Windows.Input.MouseButton.Left)
                {
                    RoutedEvent = UIElement.MouseLeftButtonUpEvent,
                    Source = dot5
                });
                dot1.RaiseEvent(new System.Windows.Input.MouseButtonEventArgs(
                    System.Windows.Input.Mouse.PrimaryDevice, 0, System.Windows.Input.MouseButton.Left)
                {
                    RoutedEvent = UIElement.MouseLeftButtonUpEvent,
                    Source = dot1
                });
                PumpDispatcher();
                Thread.Sleep(300);
                PumpDispatcher();

                window.CurrentSlideIndex.Should().Be(1);
                dot1.Width.Should().BeApproximately(WhatsNewWindow.ActiveIndicatorWidthDip, 0.5);
                dot5.Width.Should().BeApproximately(WhatsNewWindow.InactiveIndicatorWidthDip, 0.5);
                dot3.Width.Should().BeApproximately(WhatsNewWindow.InactiveIndicatorWidthDip, 0.5);

                // Reduced motion clears animation clocks and snaps indicator widths immediately
                powerMonitor.ReducedMotionChanged += Raise.Event<EventHandler<bool>>(powerMonitor, true);
                PumpDispatcher();

                dot0.RaiseEvent(new System.Windows.Input.MouseButtonEventArgs(
                    System.Windows.Input.Mouse.PrimaryDevice, 0, System.Windows.Input.MouseButton.Left)
                {
                    RoutedEvent = UIElement.MouseLeftButtonUpEvent,
                    Source = dot0
                });
                PumpDispatcher();

                window.CurrentSlideIndex.Should().Be(0);
                dot0.HasAnimatedProperties.Should().BeFalse();
                dot0.Width.Should().BeApproximately(WhatsNewWindow.ActiveIndicatorWidthDip, 0.01);
                dot1.Width.Should().BeApproximately(WhatsNewWindow.InactiveIndicatorWidthDip, 0.01);
                copyPanel.Opacity.Should().Be(1.0);

                window.Close();
                PumpDispatcher();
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
        done.Wait(TimeSpan.FromSeconds(20)).Should().BeTrue();
        staException.Should().BeNull();
    }

    private static byte[] ExtractPixelBytes(System.Windows.Media.Imaging.BitmapSource bitmap)
    {
        var stride = bitmap.PixelWidth * 4;
        var buffer = new byte[stride * bitmap.PixelHeight];
        bitmap.CopyPixels(buffer, stride, 0);
        return buffer;
    }

    private static void PumpDispatcher() =>
        Dispatcher.CurrentDispatcher.Invoke(DispatcherPriority.Background, static () => { });
}
