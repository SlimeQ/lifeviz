using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;

namespace lifeviz;

public partial class MainWindow
{
    internal bool RunCaptureFitSmoke()
    {
        if (!_renderLoopAttached) InitializeVisualizer();
        _sources.Clear();
        ClearSimulationLayers();
        _aspectRatioLocked = false;
        ApplyDimensions(144, 24, 1.0, persist: false);
        int size = GetReferenceSimulationEngine().Rows;
        var fixture = new Window
        {
            Width = 256, Height = 128, WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize,
            ShowInTaskbar = false, ShowActivated = false, Background = Brushes.Lime, Title = "LifeViz capture fit fixture"
        };
        string video = Path.Combine(Path.GetTempPath(), $"lifeviz-capture-fit-{Guid.NewGuid():N}.mp4");
        try
        {
            fixture.Show();
            Dispatcher.Invoke(() => { }, DispatcherPriority.Background);
            var info = new WindowHandleInfo(new WindowInteropHelper(fixture).Handle, fixture.Title, 256, 128);
            var fitWindow = CaptureSource.CreateWindow(info);
            var fillWindow = CaptureSource.CreateWindow(info);
            fitWindow.FitMode = FitMode.Fit;
            fillWindow.FitMode = FitMode.Fill;

            // Poll the real capture path with two layers sharing one HWND and different fits.
            var windows = new List<CaptureSource> { fitWindow, fillWindow };
            AwaitCapture(windows, fitWindow);
            CheckFraming(fitWindow, "Window Fit with a simultaneous Fill layer");
            CheckFraming(fillWindow, "Window Fill with a simultaneous Fit layer");

            using (var process = FfmpegProcessManager.Shared.Start(new ProcessStartInfo("ffmpeg")
            {
                CreateNoWindow = true,
                Arguments = $"-hide_banner -loglevel error -f lavfi -i color=lime:s=288x144:r=24:d=3 -c:v mpeg4 -threads 1 -y \"{video}\""
            }))
            {
                if (!process.WaitForExit(15000) || process.ExitCode != 0)
                    throw new InvalidOperationException("Could not create the AutoClip fit fixture.");
            }

            using var clip = new FileCaptureService.AutoClipSession([video], 1, 1, 0, 0);
            var autoClip = CaptureSource.CreateAutoClip(clip, 1, 1, 0, 0);
            autoClip.FitMode = FitMode.Fill;
            AwaitCapture([autoClip], autoClip);
            var frame = autoClip.LastFrame;
            CheckFraming(autoClip, "AutoClip Fill");
            autoClip.FitMode = FitMode.Fit;
            CheckFraming(autoClip, "AutoClip Fit on the same decoded frame");
            if (!ReferenceEquals(frame, autoClip.LastFrame))
                throw new InvalidOperationException("AutoClip framing needed a new decoded frame.");
        }
        finally
        {
            fixture.Close();
            if (File.Exists(video)) File.Delete(video);
        }

        Logger.Info("Capture fit smoke passed: duplicate Window layers and same-frame AutoClip edits, CPU/GPU, root and nested.");
        return true;

        void AwaitCapture(List<CaptureSource> layers, CaptureSource source)
        {
            var timeout = Stopwatch.StartNew();
            while (timeout.Elapsed < TimeSpan.FromSeconds(10))
            {
                Dispatcher.Invoke(() => { }, DispatcherPriority.Background);
                bool removed = false;
                CaptureSourceFrames(layers, 0, ref removed);
                if (source.LastFrame != null && layers[^1].LastFrame != null) return;
                Thread.Sleep(15);
            }
            throw new InvalidOperationException($"Capture fixture did not produce a frame for {source.Type}.");
        }

        void CheckFraming(CaptureSource source, string label)
        {
            source.BlendMode = BlendMode.Normal;
            var group = CaptureSource.CreateGroup("Square capture group");
            var guide = CaptureSource.CreateFile("square", "Square aspect guide", size, size);
            guide.BlendMode = BlendMode.Normal;
            guide.LastFrame = new SourceFrame(new byte[4], 1, 1, null, size, size);
            group.Children.AddRange([guide, source]);
            group.BlendMode = BlendMode.Normal;

            foreach (bool nested in new[] { false, true })
            foreach (bool gpu in new[] { false, true })
            {
                byte[]? pixels = null;
                bool injected = false;
                int steps = 0;
                List<CaptureSource> stack = nested ? [group] : [source];
                var frame = gpu
                    ? BuildInlineCompositeFrameGpu(stack, ref pixels, true, 0, 0, ref injected, ref steps, includeCpuReadback: true)
                    : BuildInlineCompositeFrameCpu(stack, ref pixels, true, 0, 0, ref injected, ref steps);
                if (frame == null || (gpu && frame.GpuSurface == null))
                    throw new InvalidOperationException("Capture fit fixture requires a real composite.");

                int width = frame.DownscaledWidth;
                int centerGreen = frame.Downscaled[(size / 2 * width + width / 2) * 4 + 1];
                int topGreen = frame.Downscaled[(4 * width + width / 2) * 4 + 1];
                if (centerGreen < 160 || (source.FitMode == FitMode.Fit ? topGreen > 20 : topGreen < 160))
                    throw new InvalidOperationException($"{label} framing failed (GPU={gpu}, nested={nested}, center={centerGreen}, top={topGreen}).");
            }
        }
    }
}
