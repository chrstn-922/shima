using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using FluentAssertions;
using Shima.Presentation.WhatsNew;
using Xunit;
using Xunit.Abstractions;

namespace Shima.UI.Tests;

public sealed class WhatsNewRecorderTests(ITestOutputHelper output)
{
    private const int CaptureWidth = 960;
    private const int CaptureHeight = 540;

    [Fact]
    [Trait("Category", "WhatsNewRecord")]
    public void RecordWhatsNewScenes_WhenOptInEnabled_WritesPngAndOptionalMp4GifAssets()
    {
        if (!string.Equals(Environment.GetEnvironmentVariable("SHIMA_RECORD_WHATSNEW"), "1", StringComparison.Ordinal))
        {
            // Opt-in only so regular dotnet test runs stay fast and side-effect free.
            return;
        }

        var format = (Environment.GetEnvironmentVariable("SHIMA_WHATSNEW_FORMAT") ?? "all").Trim().ToLowerInvariant();
        if (format is not ("mp4" or "gif" or "png" or "all"))
        {
            format = "all";
        }

        var fps = int.TryParse(Environment.GetEnvironmentVariable("SHIMA_WHATSNEW_FPS"), out var parsedFps)
            ? Math.Clamp(parsedFps, 10, 60)
            : 30;

        var outputDir = Environment.GetEnvironmentVariable("SHIMA_WHATSNEW_OUTPUT_DIR");
        if (string.IsNullOrWhiteSpace(outputDir))
        {
            outputDir = Path.Combine(ResolveRepoRoot(), "artifacts", "whats-new");
        }

        Directory.CreateDirectory(outputDir);

        var needsVideoEncoding = format is "mp4" or "gif" or "all";
        var ffmpegPath = needsVideoEncoding ? TryFindFfmpegOnPath() : null;
        if (needsVideoEncoding && ffmpegPath is null)
        {
            output.WriteLine("FFmpeg not found on PATH; saving crisp PNG hero keyframes only. Install FFmpeg via: winget install Gyan.FFmpeg");
        }

        Exception? staException = null;
        var done = new ManualResetEventSlim(false);
        var staThread = new Thread(() =>
        {
            try
            {
                if (Application.Current is null)
                {
                    _ = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
                }

                var slides = WhatsNewSlideCatalog.CreateDefaultSlides();
                foreach (var slide in slides)
                {
                    var scene = slide.CreateScene();
                    scene.StopLiveLoop();
                    scene.SetReducedMotion(false);

                    var element = (FrameworkElement)scene;
                    element.Width = CaptureWidth;
                    element.Height = CaptureHeight;

                    // 1. Always write crisp hero PNG thumbnail
                    scene.SeekToTime(scene.HeroKeyframeSeconds);
                    LayoutElementOffscreen(element);
                    var heroPngPath = Path.Combine(outputDir, $"{slide.Slug}.png");
                    RenderElementToPng(element, heroPngPath);
                    new FileInfo(heroPngPath).Length.Should().BeGreaterThan(0);
                    output.WriteLine($"Saved PNG thumbnail: {heroPngPath}");

                    if (!needsVideoEncoding || ffmpegPath is null)
                    {
                        continue;
                    }

                    // 2. Render deterministic 30 FPS frames for MP4 / palette GIF encoding
                    var tempFramesDir = Path.Combine(Path.GetTempPath(), $"shima-whatsnew-{slide.Slug}-{Guid.NewGuid():N}");
                    Directory.CreateDirectory(tempFramesDir);
                    try
                    {
                        var totalFrames = Math.Max(1, (int)Math.Round(scene.DurationSeconds * fps));
                        for (var frame = 0; frame < totalFrames; frame++)
                        {
                            scene.SeekToTime(frame / (double)fps);
                            LayoutElementOffscreen(element);
                            var framePath = Path.Combine(tempFramesDir, $"frame_{frame:D4}.png");
                            RenderElementToPng(element, framePath);
                        }

                        var inputPattern = Path.Combine(tempFramesDir, "frame_%04d.png");

                        if (format is "mp4" or "all")
                        {
                            var mp4Path = Path.Combine(outputDir, $"{slide.Slug}.mp4");
                            RunFfmpeg(
                                ffmpegPath,
                                $"-y -framerate {fps} -i \"{inputPattern}\" -c:v libx264 -pix_fmt yuv420p -crf 18 -movflags +faststart \"{mp4Path}\"");
                            new FileInfo(mp4Path).Length.Should().BeGreaterThan(0);
                            output.WriteLine($"Saved MP4 video: {mp4Path}");
                        }

                        if (format is "gif" or "all")
                        {
                            var palettePath = Path.Combine(tempFramesDir, "palette.png");
                            var gifPath = Path.Combine(outputDir, $"{slide.Slug}.gif");
                            RunFfmpeg(
                                ffmpegPath,
                                $"-y -framerate {fps} -i \"{inputPattern}\" -vf \"palettegen=stats_mode=diff\" \"{palettePath}\"");
                            RunFfmpeg(
                                ffmpegPath,
                                $"-y -framerate {fps} -i \"{inputPattern}\" -i \"{palettePath}\" -lavfi \"paletteuse=dither=sierra2_4a\" \"{gifPath}\"");
                            new FileInfo(gifPath).Length.Should().BeGreaterThan(0);
                            output.WriteLine($"Saved GIF animation: {gifPath}");
                        }
                    }
                    finally
                    {
                        try
                        {
                            Directory.Delete(tempFramesDir, recursive: true);
                        }
                        catch
                        {
                            // Best-effort temp frame cleanup.
                        }
                    }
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

        staThread.SetApartmentState(ApartmentState.STA);
        staThread.Start();
        done.Wait(TimeSpan.FromMinutes(5)).Should().BeTrue();
        staException.Should().BeNull();
    }

    internal static void LayoutElementOffscreen(FrameworkElement element)
    {
        var size = new Size(CaptureWidth, CaptureHeight);
        element.Measure(size);
        element.Arrange(new Rect(size));
        element.UpdateLayout();
        Dispatcher.CurrentDispatcher.Invoke(DispatcherPriority.Render, static () => { });
    }

    internal static RenderTargetBitmap CaptureBitmap(FrameworkElement element)
    {
        var rtb = new RenderTargetBitmap(CaptureWidth, CaptureHeight, 96.0, 96.0, PixelFormats.Pbgra32);
        rtb.Render(element);
        rtb.Freeze();
        return rtb;
    }

    private static void RenderElementToPng(FrameworkElement element, string destinationPath)
    {
        var bitmap = CaptureBitmap(element);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = File.Create(destinationPath);
        encoder.Save(stream);
    }

    private static string? TryFindFfmpegOnPath()
    {
        var pathEnv = Environment.GetEnvironmentVariable("PATH");
        if (string.IsNullOrWhiteSpace(pathEnv))
        {
            return null;
        }

        foreach (var segment in pathEnv.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            try
            {
                var candidate = Path.Combine(segment.Trim(), "ffmpeg.exe");
                if (File.Exists(candidate))
                {
                    return candidate;
                }
            }
            catch
            {
                // Ignore malformed PATH entries.
            }
        }

        return null;
    }

    private static void RunFfmpeg(string ffmpegPath, string arguments)
    {
        using var proc = new Process
        {
            StartInfo = new ProcessStartInfo
            {
                FileName = ffmpegPath,
                Arguments = arguments,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardError = true,
                RedirectStandardOutput = true
            }
        };

        proc.Start();
        var stderr = proc.StandardError.ReadToEnd();
        proc.WaitForExit();
        if (proc.ExitCode != 0)
        {
            throw new InvalidOperationException($"ffmpeg exited with code {proc.ExitCode}: {stderr}");
        }
    }

    private static string ResolveRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "Shima.sln")))
            {
                return dir.FullName;
            }

            dir = dir.Parent;
        }

        return Directory.GetCurrentDirectory();
    }
}
