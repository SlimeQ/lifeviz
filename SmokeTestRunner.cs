using System;
using System.Buffers;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace lifeviz;

internal static partial class SmokeTestRunner
{
    private static readonly int[] CurrentScenePresetRows = { 144, 240, 480, 720, 1080, 1440, 2160 };
    private static readonly int[] DefaultRealtimePacingRows = { 144, 240, 480 };

    /// <summary>
    /// Pacing smokes normally walk the low preset ladder. Set
    /// <c>LIFEVIZ_PACING_ROWS</c> to a comma-separated preset list (for example
    /// <c>1080,2160</c>) to benchmark heavier resolutions.
    /// </summary>
    private static readonly int[] RealtimePacingRows = ResolveRealtimePacingRows();

    private static int[] ResolveRealtimePacingRows()
    {
        string? raw = Environment.GetEnvironmentVariable("LIFEVIZ_PACING_ROWS");
        if (string.IsNullOrWhiteSpace(raw))
        {
            return DefaultRealtimePacingRows;
        }

        var rows = raw
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(part => int.TryParse(part, NumberStyles.Integer, CultureInfo.InvariantCulture, out int value) ? value : 0)
            .Where(value => value >= 16 && value <= 4320)
            .ToArray();

        return rows.Length > 0 ? rows : DefaultRealtimePacingRows;
    }
    private static readonly TimeSpan CurrentSceneProfileWarmupDuration = TimeSpan.FromSeconds(4);
    private static readonly TimeSpan CurrentScenePresetProfileDuration = TimeSpan.FromSeconds(6);
    private static readonly TimeSpan RealtimePacingProfileDuration = TimeSpan.FromSeconds(8);
    private const double DefaultRealtimePacingTargetFps = 60.0;

    /// <summary>
    /// Pacing smokes normally validate against a 60 fps budget. Set
    /// <c>LIFEVIZ_PACING_FPS</c> to benchmark the same scenarios against a
    /// different cadence (for example <c>144</c>) without editing the harness.
    /// </summary>
    private static readonly double RealtimePacingTargetFps = ResolveRealtimePacingTargetFps();

    private static double ResolveRealtimePacingTargetFps()
    {
        string? raw = Environment.GetEnvironmentVariable("LIFEVIZ_PACING_FPS");
        if (!string.IsNullOrWhiteSpace(raw) &&
            double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out double parsed) &&
            parsed >= 1.0 &&
            parsed <= 240.0)
        {
            return parsed;
        }

        return DefaultRealtimePacingTargetFps;
    }
    private static readonly string[] CurrentSceneBisectVariants =
    {
        "baseline",
        "no-audio",
        "no-video",
        "no-sim-groups",
        "first-static-only"
    };

    public static bool TryRun(string[] args, out int exitCode)
    {
        exitCode = 0;
        if (args.Length < 2 || !string.Equals(args[0], "--smoke-test", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        Logger.Initialize(testRun: true);
        App.SuppressErrorDialogs = true;
        App.IsSmokeTestMode = true;

        try
        {
            string target = args[1].Trim();
            bool timingOnlyTarget =
                target.StartsWith("profile-", StringComparison.OrdinalIgnoreCase) ||
                target.StartsWith("pacing-", StringComparison.OrdinalIgnoreCase);
            App.CaptureGpuFallbackBuffersInSmokeTest = !timingOnlyTarget;

            // Presented-frame readback exists for pixel-comparison smokes. In timing
            // targets it only distorts the measurement, so keep it off there.
            App.CapturePresentedFramesForValidation = !timingOnlyTarget;
            string? explicitSmokePath = args.Length >= 3 ? args[2] : null;
            string? smokeVideoPath = explicitSmokePath ?? Environment.GetEnvironmentVariable("LIFEVIZ_SMOKE_VIDEO");
            string? smokeGifPath = explicitSmokePath ?? Environment.GetEnvironmentVariable("LIFEVIZ_SMOKE_GIF");
            if (TryRunCurrentScenePresetProfileTarget(target, out exitCode))
            {
                return true;
            }

            exitCode = target.ToLowerInvariant() switch
            {
                "offline-recording" => RunOfflineRecordingSmokeTest(),
                "movie-playlist" => RunMoviePlaylistSmokeTest(),
                "movie-clock" => RunMoviePlaylistSmokeTest(clockOnly: true),
                "offline-render" => RunOfflineRenderSmokeTest(),
                "background-bake" => RunBackgroundBakeSmokeTest(),
                "profile-240" => RunFrameProfileSmokeTest(240, "smoke-mainloop-240p"),
                "profile-480" => RunFrameProfileSmokeTest(480, "smoke-mainloop-480p"),
                "profile-rgb-240" => RunFrameProfileSmokeTest(240, "smoke-mainloop-rgb-240p", rgbMode: true),
                "profile-rgb-480" => RunFrameProfileSmokeTest(480, "smoke-mainloop-rgb-480p", rgbMode: true),
                "profile-file-240" => RunFrameProfileSmokeTest(240, "smoke-mainloop-file-240p", rgbMode: false, smokeVideoPath),
                "profile-file-480" => RunFrameProfileSmokeTest(480, "smoke-mainloop-file-480p", rgbMode: false, smokeVideoPath),
                "profile-file-rgb-240" => RunFrameProfileSmokeTest(240, "smoke-mainloop-file-rgb-240p", rgbMode: true, smokeVideoPath),
                "profile-file-rgb-480" => RunFrameProfileSmokeTest(480, "smoke-mainloop-file-rgb-480p", rgbMode: true, smokeVideoPath),
                "profile-current-scene" => RunCurrentSceneProfileSmokeTest(visibleWindow: false),
                "profile-current-scene-visible" => RunCurrentSceneProfileSmokeTest(visibleWindow: true),
                "profile-current-scene-fullscreen" => RunCurrentSceneProfileSmokeTest(visibleWindow: true, forcedRows: null, fullscreen: true),
                "profile-current-scene-bisect" => RunCurrentSceneBisectSmokeTest(),
                "profile-current-scene-presets" => RunCurrentScenePresetProfileSmokeSuite(visibleWindow: false),
                "profile-current-scene-visible-presets" => RunCurrentScenePresetProfileSmokeSuite(visibleWindow: true),
                "profile-current-scene-fullscreen-presets" => RunCurrentScenePresetProfileSmokeSuite(visibleWindow: true, fullscreen: true),
                "profile-current-scene-interaction" => RunCurrentSceneInteractionProfileSmokeTest(),
                "current-scene-hover-presentation" => RunCurrentSceneHoverPresentationSmokeTest(),
                "pacing-current-scene-visible-presets" => RunCurrentScenePacingSmokeSuite(visibleWindow: true),
                "pacing-current-scene-fullscreen-presets" => RunCurrentScenePacingSmokeSuite(visibleWindow: true, fullscreen: true),
                "pacing-current-scene-interaction" => RunCurrentSceneInteractionPacingSmokeTest(),
                "pacing-current-scene-overlay-fullscreen-144" => RunCurrentSceneOverlayPacingSmokeTest(fullscreen: true, rows: 144),
                "pacing-current-scene-suite" => RunCurrentScenePacingSuite(),
                "frame-pump-thread-safety" => RunFramePumpThreadSafetySmokeTest(),
                "gpu-benchmark" => RunGpuBenchmark(),
                "gpu-handoff" => RunGpuCompositeToSimulationSmokeTest(),
                "gpu-rgb-threshold" => RunGpuCompositeRgbThresholdSmokeTest(),
                "gpu-passthrough-signed-model" => RunGpuPassthroughSignedModelSmokeTest(),
                "passthrough-underlay-only" => RunPassthroughUnderlayOnlySmokeTest(),
                "gpu-frequency-hue" => RunGpuFrequencyHueSmokeTest(),
                "live-vj-input" => LiveVjInputSmoke.Run(),
                "performance-sim-input" => PerformanceSimulationStateSmoke.Run(),
                "simulation-reactive-mappings" => RunSimulationReactiveMappingsSmokeTest(),
                "pixel-sort-reactive-cell-size" => RunPixelSortReactiveCellSizeSmokeTest(),
                "simulation-reactive-persistence" => RunSimulationReactiveMappingsPersistenceSmokeTest(),
                "simulation-reactive-legacy-migration" => RunSimulationReactiveLegacyMigrationSmokeTest(),
                "simulation-reactive-removal" => RunSimulationReactiveRemovalSmokeTest(),
                "simulation-reactive-editor-isolation" => RunSimulationReactiveEditorIsolationSmokeTest(),
                "sim-group-legacy-migration" => RunSimGroupLegacyMigrationSmokeTest(),
                "no-sim-group-renders-composite" => RunNoSimGroupRendersCompositeSmokeTest(),
                "sim-group-removal-clears-runtime" => RunSimGroupRemovalClearsRuntimeSmokeTest(),
                "disabled-sim-group-renders-composite" => RunDisabledSimGroupRendersCompositeSmokeTest(),
                "sim-group-stack-order" => RunSimGroupStackOrderSmokeTest(),
                "sim-group-inline-hue" => RunSimGroupInlineHueSmokeTest(),
                "sim-group-inline-presentation" => RunSimGroupInlinePresentationSmokeTest(),
                "gpu-snapshot-order" => RunGpuSnapshotOrderingSmokeTest(),
                "sim-group-enabled-toggle" => RunSimGroupEnabledToggleSmokeTest(),
                "sim-group-remove-source" => RunSimGroupRemoveSourceSmokeTest(),
                "sim-group-live-edit-selection" => RunSimGroupLiveEditSelectionSmokeTest(),
                "pixel-sort-editor-roundtrip" => RunPixelSortEditorRoundTripSmokeTest(),
                "gpu-bitwise" => RunGpuBitwiseSmokeTest(),
                "gpu-pixel-sort" => RunGpuPixelSortSmokeTest(),
                "datamosh" => RunDatamoshSmokeTest(),
                "audio-capture" => AudioResponseSmoke.RunCapture(),
                "beat-tracking" => BeatTrackingSmoke.Run(),
                "audio-auto-gain" => AudioAutoGainSmoke.Run(),
                "beat-tracking-file" => BeatTrackingSmoke.RunFile(explicitSmokePath),
                "tempo-sync" => TempoSyncSmoke.Run(),
                "tempo-sync-loops" => TempoSyncSmoke.RunRealLoops(explicitSmokePath),
                "tempo-sync-app" => RunTempoSyncAppSmokeTest(),
                "tempo-sync-file" => TempoSyncSmoke.RunFileLayer(explicitSmokePath),
                "profile-current-scene-tempo" => RunCurrentSceneProfileSmokeVariant("tempo-sync-files", visibleWindow: true, forcedRows: null, fullscreen: false),
                "simulation-controls" => RunDatamoshSmokeTest(controls: true),
                "audio-response" => RunDatamoshSmokeTest(audioResponse: true),
                "audio-response-editor" => RunPixelSortEditorRoundTripSmokeTest(audioResponse: true),
                "toy-effects" => RunDatamoshSmokeTest(toys: true),
                "performance-sims" => RunPerformanceSimulationSmokeTest(),
                "toy-effects-editor" => RunPixelSortEditorRoundTripSmokeTest(toys: true),
                "kaleidoscope" => RunDatamoshSmokeTest(kaleidoscope: true),
                "kaleidoscope-editor" => RunPixelSortEditorRoundTripSmokeTest(kaleidoscope: true),
                "mapping-options" => RunPixelSortEditorRoundTripSmokeTest(mappingOptions: true),
                "field-effects" => RunDatamoshSmokeTest(fields: true),
                "field-effects-editor" => RunPixelSortEditorRoundTripSmokeTest(fields: true),
                "datamosh-editor" => RunPixelSortEditorRoundTripSmokeTest(datamosh: true),
                "datamosh-transparency" => RunGroupTransparencySmokeTest(datamosh: true),
                "sim-group-pixel-sort-color" => RunSimGroupPixelSortColorSmokeTest(),
                "group-transparency" => RunGroupTransparencySmokeTest(),
                "capture-fit" => RunCaptureFitSmokeTest(),
                "profile-inline-groups" => RunInlineGroupProfile(),
                "group-canvas" => RunLayerGroupCanvasSmokeTest(),
                "scene-canvas" => RunSceneCanvasSmokeTest(),
                "simulation-blending" => RunSimulationBlendingSmokeTest(),
                "gpu-injection-mode" => RunGpuInjectionModeSmokeTest(),
                "gpu-file-injection-mode" => RunGpuFileInjectionModeSmokeTest(smokeVideoPath),
                "webm-alpha" => RunWebmAlphaSmokeTest(smokeVideoPath),
                "offline-video-audio" => RunOfflineVideoAudioSmokeTest(smokeVideoPath),
                "live-video-audio" => RunLiveVideoAudioSmokeTest(smokeVideoPath),
                "short-alpha-loop-seek" => RunShortAlphaLoopSeekSmokeTest(),
                "autoclip" => RunAutoClipSmokeTest(smokeVideoPath),
                "autoclip-takeover" => RunAutoClipTakeoverSmokeTest(smokeVideoPath),
                "render-failure-cleanup" => RunRenderFailureCleanupSmokeTest(),
                "ffmpeg-lifecycle" => RunFfmpegLifecycleSmokeTest(),
                "ffmpeg-bundle" => RunFfmpegBundleSmokeTest(),
                "gif-source-recovery" => RunGifSourceRecoverySmokeTest(smokeGifPath),
                "layer-transform-controls" => RunLayerTransformControlsSmokeTest(),
                "color-plane" => RunColorPlaneSmokeTest(),
                "projectm" => RunProjectMSmokeTest(),
                "milkdrop3" => RunMilkDrop3SmokeTest(),
                "milkdrop3-live" => RunMilkDrop3SmokeTest(requireVideo: true),
                "chroma-key" => RunChromaKeySmokeTest(),
                "gpu-sim" => RunGpuSimulationSmokeTest(),
                "gpu-source" => RunGpuSourceCompositeSmokeTest(),
                "source-reset" => RunSourceResetSmokeTest(),
                "file-replacement" => RunFileReplacementSmokeTest(),
                "crate-library" => RunCrateLibrarySmokeTest(smokeVideoPath),
                "session-health" => RunSessionHealthSmokeTest(),
                "gpu-render" => RunGpuPresentationSmokeTest(),
                "profile-mainloop" => RunFrameProfileSmokeTest(),
                "profile-mainloop-sim-group" => RunFrameProfileSmokeTest(240, "smoke-mainloop-sim-group", rgbMode: false, smokeVideoPath: null, includeSimGroup: true),
                "dimensions" => RunDimensionChangeSmokeTest(),
                "shutdown" => RunShutdownSmokeTest(),
                "startup" => RunStartupSmokeTest(),
                "starter-project" => RunStartupSmokeTest(testNewProject: true),
                "startup-recovery" => RunStartupRecoverySmokeTest(),
                "config-save-coalescing" => RunConfigSaveCoalescingSmokeTest(),
                "scene-tree" => RunSceneTreeSmokeTest(explicitSmokePath),
                "scene-persistence" => RunScenePersistenceSmokeTest(),
                "scene-package" => RunScenePackageSmokeTest(),
                "webcam-devices" => RunWebcamDevicesSmokeTest(),
                "stream-audio-relay" => RunStreamAudioRelaySmokeTest(),
                "stream-audio-relay-tone" => RunStreamAudioRelayToneHelper(args),
                "webcam-devices-live" => RunWebcamDevicesSmokeTest(liveCamera: true),
                "scene-bank" => RunSceneBankSmokeTest(),
                "all" => RunAllSmokeTests(),
                _ => throw new ArgumentException($"Unknown smoke test target '{target}'. See wiki/Build-and-Install.md for the supported targets, including webm-alpha, autoclip, ffmpeg-lifecycle, gif-source-recovery, color-plane, and chroma-key.")
            };
        }
        catch (Exception ex)
        {
            Logger.Error("Smoke test failed.", ex);
            Console.Error.WriteLine(ex);
            exitCode = 1;
        }
        finally
        {
            Logger.Shutdown();
            App.SuppressErrorDialogs = false;
            App.IsSmokeTestMode = false;
            App.LoadUserConfigInSmokeTest = false;
            App.CaptureGpuFallbackBuffersInSmokeTest = true;
        }

        return true;
    }

    private static int RunAllSmokeTests()
    {
        int gifResult = RunGifSourceRecoverySmokeTest(null);
        if (gifResult != 0)
        {
            return gifResult;
        }

        int gpuResult = RunGpuSimulationSmokeTest();
        if (gpuResult != 0)
        {
            return gpuResult;
        }

        return RunGpuUiSmokeSuite();
    }

    private static bool TryRunCurrentScenePresetProfileTarget(string target, out int exitCode)
    {
        exitCode = 0;
        const string hiddenPrefix = "profile-current-scene-";
        const string visiblePrefix = "profile-current-scene-visible-";
        const string fullscreenPrefix = "profile-current-scene-fullscreen-";

        bool visibleWindow;
        bool fullscreen;
        string? suffix;
        if (target.StartsWith(fullscreenPrefix, StringComparison.OrdinalIgnoreCase))
        {
            visibleWindow = true;
            fullscreen = true;
            suffix = target.Substring(fullscreenPrefix.Length);
        }
        else if (target.StartsWith(visiblePrefix, StringComparison.OrdinalIgnoreCase))
        {
            visibleWindow = true;
            fullscreen = false;
            suffix = target.Substring(visiblePrefix.Length);
        }
        else if (target.StartsWith(hiddenPrefix, StringComparison.OrdinalIgnoreCase))
        {
            visibleWindow = false;
            fullscreen = false;
            suffix = target.Substring(hiddenPrefix.Length);
        }
        else
        {
            return false;
        }

        if (!int.TryParse(suffix, out int rows) || !CurrentScenePresetRows.Contains(rows))
        {
            return false;
        }

        exitCode = RunCurrentSceneProfileSmokeTest(visibleWindow, rows, fullscreen);
        return true;
    }

    private static int RunFramePumpThreadSafetySmokeTest()
    {
        Logger.Info("Running frame pump thread-safety smoke test.");
        var app = new App();
        bool ok = false;
        Exception? capturedException = null;

        app.Startup += (_, _) =>
        {
            var window = new MainWindow();
            try
            {
                window.Show();
                ok = window.RunFramePumpThreadSafetySmoke();
            }
            catch (Exception ex)
            {
                capturedException = ex;
            }
            finally
            {
                if (window.IsVisible)
                {
                    window.Close();
                }

                app.Shutdown();
            }
        };

        app.Run();

        if (capturedException != null)
        {
            throw capturedException;
        }

        if (!ok)
        {
            throw new InvalidOperationException("Frame pump thread-safety smoke test failed.");
        }

        Logger.Info("Frame pump thread-safety smoke test passed.");
        return 0;
    }

    private static int RunGpuSimulationSmokeTest()
    {
        Logger.Info("Running GPU simulation smoke test.");
        using var backend = new GpuSimulationBackend();

        backend.Configure(144, 24, 16d / 9d);
        backend.SetBinningMode(GameOfLifeEngine.BinningMode.Fill);
        backend.SetInjectionMode(GameOfLifeEngine.InjectionMode.Threshold);
        backend.SetMode(GameOfLifeEngine.LifeMode.NaiveGrayscale);

        if (!backend.IsGpuAvailable || !backend.IsGpuActive)
        {
            throw new InvalidOperationException("GPU simulation backend did not activate for Naive Grayscale mode.");
        }

        bool[,] mask = BuildHalfPlaneMask(backend.Rows, backend.Columns);
        backend.InjectFrame(mask);
        for (int i = 0; i < 4; i++)
        {
            backend.Step();
        }

        byte[] fillBuffer = new byte[backend.Columns * backend.Rows * 4];
        backend.FillColorBuffer(fillBuffer);
        ValidateColorBuffer(fillBuffer, "GPU grayscale fill");

        backend.SetBinningMode(GameOfLifeEngine.BinningMode.Binary);
        byte[] binaryBuffer = new byte[backend.Columns * backend.Rows * 4];
        backend.FillColorBuffer(binaryBuffer);
        ValidateColorBuffer(binaryBuffer, "GPU grayscale binary");

        backend.SetMode(GameOfLifeEngine.LifeMode.RgbChannels);
        if (!backend.IsGpuActive)
        {
            throw new InvalidOperationException("GPU simulation backend did not stay active for RGB Channel Bins mode.");
        }

        var (r, g, b) = BuildRgbMasks(backend.Rows, backend.Columns);
        backend.InjectRgbFrame(r, g, b);
        backend.Step();
        byte[] rgbBuffer = new byte[backend.Columns * backend.Rows * 4];
        backend.FillColorBuffer(rgbBuffer);
        ValidateColorBuffer(rgbBuffer, "GPU RGB");

        backend.SetMode(GameOfLifeEngine.LifeMode.NaiveGrayscale);
        if (!backend.IsGpuActive)
        {
            throw new InvalidOperationException("GPU simulation backend did not reactivate after returning to Naive Grayscale.");
        }

        Logger.Info("GPU simulation smoke test passed.");
        return 0;
    }

    private static int RunDatamoshSmokeTest(bool fields = false, bool kaleidoscope = false, bool toys = false, bool audioResponse = false, bool controls = false)
    {
        var window = new MainWindow();
        try { return (controls ? window.RunSimulationControlSmoke() : audioResponse ? window.RunAudioResponseSmoke() : toys ? window.RunToyEffectsSmoke() : kaleidoscope ? window.RunKaleidoscopeSmoke() : fields ? window.RunFieldEffectsSmoke() : window.RunDatamoshSmoke()) ? 0 : 1; }
        finally { window.Close(); }
    }

    private static int RunGpuPixelSortSmokeTest()
    {
        Logger.Info("Running GPU pixel sort smoke test.");
        var window = new MainWindow();
        try
        {
            return window.RunGpuPixelSortSmoke() ? 0 : 1;
        }
        finally
        {
            window.Close();
        }
    }

    private static int RunGpuBitwiseSmokeTest()
    {
        Logger.Info("Running GPU bitwise smoke test.");
        var window = new MainWindow();
        try
        {
            return window.RunGpuBitwiseSmoke() ? 0 : 1;
        }
        finally
        {
            window.Close();
        }
    }

    private static int RunSimulationBlendingSmokeTest()
    {
        var window = new MainWindow();
        try { return window.RunSimulationBlendingSmoke() ? 0 : 1; }
        finally { window.Close(); }
    }

    private static int RunSceneCanvasSmokeTest()
    {
        var window = new MainWindow();
        try { return window.RunSceneCanvasSmoke() ? 0 : 1; }
        finally { window.Close(); }
    }

    private static int RunInlineGroupProfile()
    {
        var window = new MainWindow();
        try { window.ProfileInlineGroups(); return 0; }
        finally { window.Close(); }
    }

    private static int RunLayerGroupCanvasSmokeTest()
    {
        var window = new MainWindow();
        try { return window.RunLayerGroupCanvasSmoke() ? 0 : 1; }
        finally { window.Close(); }
    }

    private static int RunCaptureFitSmokeTest()
    {
        var window = new MainWindow();
        try { return window.RunCaptureFitSmoke() ? 0 : 1; }
        finally { window.Close(); }
    }

    private static int RunGroupTransparencySmokeTest(bool datamosh = false)
    {
        var window = new MainWindow();
        try { return window.RunGroupTransparencySmoke(datamosh) ? 0 : 1; }
        finally { window.Close(); }
    }

    private static int RunSimGroupPixelSortColorSmokeTest()
    {
        Logger.Info("Running sim-group pixel sort color smoke test.");
        var window = new MainWindow();
        try
        {
            return window.RunSimGroupPixelSortColorSmoke() ? 0 : 1;
        }
        finally
        {
            window.Close();
        }
    }

    private static int RunGpuBenchmark()
    {
        Logger.Info("Running GPU benchmark.");

        const int simulationIterations = 180;
        using (var backend = new GpuSimulationBackend())
        {
            backend.Configure(144, 24, 16d / 9d);
            backend.SetBinningMode(GameOfLifeEngine.BinningMode.Fill);
            backend.SetInjectionMode(GameOfLifeEngine.InjectionMode.Threshold);
            backend.SetMode(GameOfLifeEngine.LifeMode.NaiveGrayscale);

            if (!backend.IsGpuAvailable || !backend.IsGpuActive)
            {
                throw new InvalidOperationException("GPU simulation backend did not activate for benchmark.");
            }

            bool[,] mask = BuildHalfPlaneMask(backend.Rows, backend.Columns);
            byte[] colorBuffer = new byte[backend.Columns * backend.Rows * 4];

            for (int i = 0; i < 12; i++)
            {
                backend.InjectFrame(mask);
                backend.Step();
                backend.FillColorBuffer(colorBuffer);
            }

            long injectTicks = 0;
            long stepTicks = 0;
            long fillTicks = 0;
            for (int i = 0; i < simulationIterations; i++)
            {
                long start = Stopwatch.GetTimestamp();
                backend.InjectFrame(mask);
                injectTicks += Stopwatch.GetTimestamp() - start;

                start = Stopwatch.GetTimestamp();
                backend.Step();
                stepTicks += Stopwatch.GetTimestamp() - start;

                start = Stopwatch.GetTimestamp();
                backend.FillColorBuffer(colorBuffer);
                fillTicks += Stopwatch.GetTimestamp() - start;
            }

            double tickScale = 1000.0 / Stopwatch.Frequency;
            Logger.Info(
                $"GPU sim benchmark: {backend.Columns}x{backend.Rows} depth {backend.Depth}, " +
                $"inject {injectTicks * tickScale / simulationIterations:0.###} ms, " +
                $"step {stepTicks * tickScale / simulationIterations:0.###} ms, " +
                $"fill/readback {fillTicks * tickScale / simulationIterations:0.###} ms.");
        }

        Exception? failure = null;
        var app = new App();
        app.InitializeComponent();
        app.ShutdownMode = ShutdownMode.OnExplicitShutdown;
        app.DispatcherUnhandledException += (_, args) =>
        {
            if (!IsKnownSmokeTeardownException(args.Exception))
            {
                failure ??= args.Exception;
            }
            args.Handled = true;
            app.Shutdown(1);
        };

        app.Startup += (_, _) =>
        {
            var window = new MainWindow
            {
                Width = 160,
                Height = 120,
                ShowInTaskbar = false,
                ShowActivated = false,
                WindowStartupLocation = WindowStartupLocation.Manual,
                Left = -10000,
                Top = -10000,
                Opacity = 0.0
            };

            const int compositeIterations = 180;
            var result = window.RunGpuSourceCompositeBenchmark(compositeIterations);
            if (!result.ok || result.buildCount <= 0)
            {
                failure ??= new InvalidOperationException("GPU source composite benchmark did not produce a valid composite.");
                app.Shutdown(1);
                return;
            }

            Logger.Info(
                $"GPU source benchmark: {result.width}x{result.height}, " +
                $"{result.buildCount} builds, {result.passCount} passes, " +
                $"upload {result.uploadMs / result.buildCount:0.###} ms, " +
                $"draw {result.drawMs / result.buildCount:0.###} ms, " +
                $"readback {result.readbackMs / result.buildCount:0.###} ms.");

            var handoff = window.RunGpuCompositeToSimulationBenchmark(compositeIterations);
            if (!handoff.ok || handoff.buildCount <= 0)
            {
                failure ??= new InvalidOperationException("GPU composite-to-simulation benchmark did not produce a valid handoff.");
                app.Shutdown(1);
                return;
            }

            Logger.Info(
                $"GPU handoff benchmark: {handoff.width}x{handoff.height}, " +
                $"{handoff.buildCount} builds, {handoff.passCount} passes, " +
                $"upload {handoff.uploadMs / handoff.buildCount:0.###} ms, " +
                $"draw {handoff.drawMs / handoff.buildCount:0.###} ms, " +
                $"readback {handoff.readbackMs / handoff.buildCount:0.###} ms, " +
                $"inject {handoff.injectMs:0.###} ms, " +
                $"step {handoff.stepMs:0.###} ms, " +
                $"fill/readback {handoff.fillMs:0.###} ms.");
            app.Shutdown(0);
        };

        int exitCode = app.Run();
        if (failure != null)
        {
            throw new InvalidOperationException("GPU benchmark failed.", failure);
        }

        Logger.Info("GPU benchmark completed.");
        return exitCode;
    }


    private static int RunGpuSourceCompositeSmokeTest()
    {
        Logger.Info("Running GPU source composite smoke test.");
        Exception? failure = null;

        var app = new App();
        app.InitializeComponent();
        app.ShutdownMode = ShutdownMode.OnExplicitShutdown;
        app.DispatcherUnhandledException += (_, args) =>
        {
            failure ??= args.Exception;
            args.Handled = true;
            app.Shutdown(1);
        };

        app.Startup += (_, _) =>
        {
            var window = new MainWindow
            {
                Width = 160,
                Height = 120,
                ShowInTaskbar = false,
                ShowActivated = false,
                WindowStartupLocation = WindowStartupLocation.Manual,
                Left = -10000,
                Top = -10000,
                Opacity = 0.0
            };
            bool ok = window.RunGpuSourceCompositeSmoke();
            if (!ok)
            {
                failure ??= new InvalidOperationException("GPU source compositor did not produce a valid composite through MainWindow.");
                app.Shutdown(1);
                return;
            }

            app.Shutdown(0);
        };

        int exitCode = app.Run();
        if (failure != null)
        {
            throw new InvalidOperationException("GPU source composite smoke test failed.", failure);
        }

        Logger.Info("GPU source composite smoke test passed.");
        return exitCode;
    }

    private static int RunRenderFailureCleanupSmokeTest()
    {
        var fatal = new System.Runtime.InteropServices.COMException("Synthetic render-thread failure", unchecked((int)0x88980406));
        if (!App.IsRenderThreadFailure(fatal) || !App.IsRenderThreadFailure(new InvalidOperationException("Wrapper", fatal)) ||
            App.IsRenderThreadFailure(new System.Runtime.InteropServices.COMException("Unrelated COM failure", unchecked((int)0x80004005))))
            throw new InvalidOperationException("Fatal rendering failure classification failed.");
        var app = new App();
        app.InitializeComponent();
        app.ShutdownMode = ShutdownMode.OnExplicitShutdown;
        bool ok = false;
        app.Startup += (_, _) =>
        {
            var window = new MainWindow();
            window.ShutdownResources();
            window.ShutdownResources();
            ok = window.GetShutdownErrorMessage() == null;
            Console.WriteLine($"Render-failure cleanup smoke: classification=True, idempotentCleanup={ok}.");
            app.Shutdown(ok ? 0 : 1);
        };
        int result = app.Run();
        return ok ? result : 1;
    }

    private static int RunAutoClipTakeoverSmokeTest(string? videoPath)
    {
        Logger.Info("Running AutoClip takeover smoke test.");
        bool previousDiagnosticMode = App.IsDiagnosticTestMode;
        App.IsDiagnosticTestMode = true;
        var app = new App();
        app.InitializeComponent();
        app.ShutdownMode = ShutdownMode.OnExplicitShutdown;
        bool ok = false;
        Exception? failure = null;
        app.DispatcherUnhandledException += (_, args) =>
        {
            failure ??= args.Exception;
            args.Handled = true;
            app.Shutdown(1);
        };

        app.Startup += (_, _) =>
        {
            var window = new MainWindow();
            ok = window.RunAutoClipTakeoverSmoke(videoPath ?? throw new ArgumentException("Provide a one-second video fixture."));
            app.Shutdown(ok ? 0 : 1);
        };

        try
        {
            int exitCode = app.Run();
            if (failure != null)
            {
                throw new InvalidOperationException("AutoClip takeover smoke test failed.", failure);
            }
            if (!ok)
            {
                throw new InvalidOperationException("AutoClip takeover smoke failed.");
            }

            Logger.Info("AutoClip takeover smoke test passed.");
            return exitCode;
        }
        finally
        {
            App.IsDiagnosticTestMode = previousDiagnosticMode;
        }
    }

    private static int RunLayerTransformControlsSmokeTest()
    {
        Logger.Info("Running layer transform controls smoke test.");
        bool previousDiagnosticMode = App.IsDiagnosticTestMode;
        App.IsDiagnosticTestMode = true;
        var app = new App();
        app.InitializeComponent();
        app.ShutdownMode = ShutdownMode.OnExplicitShutdown;
        bool ok = false;
        Exception? failure = null;
        app.DispatcherUnhandledException += (_, args) =>
        {
            failure ??= args.Exception;
            args.Handled = true;
            app.Shutdown(1);
        };

        app.Startup += (_, _) =>
        {
            var window = new MainWindow();
            ok = window.RunLayerTransformControlsSmoke();
            app.Shutdown(ok ? 0 : 1);
        };

        try
        {
            int exitCode = app.Run();
            if (failure != null)
            {
                throw new InvalidOperationException("Layer transform controls smoke test failed.", failure);
            }
            if (!ok)
            {
                throw new InvalidOperationException("Layer scale/start-angle transform or persistence smoke failed.");
            }

            Logger.Info("Layer transform controls smoke test passed.");
            return exitCode;
        }
        finally
        {
            App.IsDiagnosticTestMode = previousDiagnosticMode;
        }
    }

    private static int RunColorPlaneSmokeTest()
    {
        Logger.Info("Running color-plane smoke test.");
        bool previousDiagnosticMode = App.IsDiagnosticTestMode;
        App.IsDiagnosticTestMode = true;
        var app = new App();
        app.InitializeComponent();
        app.ShutdownMode = ShutdownMode.OnExplicitShutdown;
        (bool ok, string detail) result = default;
        Exception? failure = null;
        app.DispatcherUnhandledException += (_, args) =>
        {
            failure ??= args.Exception;
            args.Handled = true;
            app.Shutdown(1);
        };

        app.Startup += (_, _) =>
        {
            var window = new MainWindow();
            result = window.RunColorPlaneSmoke();
            app.Shutdown(result.ok ? 0 : 1);
        };

        try
        {
            int exitCode = app.Run();
            if (failure != null)
            {
                throw new InvalidOperationException("Color-plane smoke test failed.", failure);
            }
            if (!result.ok)
            {
                throw new InvalidOperationException($"Color-plane smoke test failed: {result.detail}.");
            }

            Logger.Info($"Color-plane smoke test passed: {result.detail}.");
            return exitCode;
        }
        finally
        {
            App.IsDiagnosticTestMode = previousDiagnosticMode;
        }
    }

    private static int RunChromaKeySmokeTest()
    {
        Logger.Info("Running CPU/GPU chroma-key smoke test.");
        if (!MainWindow.RunChromaKeySmoke())
        {
            throw new InvalidOperationException("CPU chroma-key math smoke test failed.");
        }

        var app = new App();
        app.InitializeComponent();
        app.ShutdownMode = ShutdownMode.OnExplicitShutdown;
        (bool ok, string detail) result = default;
        Exception? failure = null;
        app.DispatcherUnhandledException += (_, args) =>
        {
            failure ??= args.Exception;
            args.Handled = true;
            app.Shutdown(1);
        };

        app.Startup += (_, _) =>
        {
            var window = new MainWindow();
            result = window.RunGpuChromaKeyColorSmoke();
            app.Shutdown(result.ok ? 0 : 1);
        };

        int exitCode = app.Run();
        if (failure != null)
        {
            throw new InvalidOperationException("GPU chroma-key smoke test failed.", failure);
        }
        if (!result.ok)
        {
            throw new InvalidOperationException($"GPU chroma-key smoke test failed: {result.detail}.");
        }

        Logger.Info($"CPU/GPU chroma-key smoke test passed: {result.detail}.");
        return exitCode;
    }

    private static int RunSourceResetSmokeTest()
    {
        Logger.Info("Running source reset smoke test.");
        Exception? failure = null;

        var app = new App();
        app.InitializeComponent();
        app.ShutdownMode = ShutdownMode.OnExplicitShutdown;
        app.DispatcherUnhandledException += (_, args) =>
        {
            failure ??= args.Exception;
            args.Handled = true;
            app.Shutdown(1);
        };

        app.Startup += (_, _) =>
        {
            var window = new MainWindow
            {
                Width = 160,
                Height = 120,
                ShowInTaskbar = false,
                ShowActivated = false,
                WindowStartupLocation = WindowStartupLocation.Manual,
                Left = -10000,
                Top = -10000,
                Opacity = 0.0
            };

            window.Loaded += (_, _) =>
            {
                window.Dispatcher.BeginInvoke(new Action(() =>
                {
                    bool ok = window.RunSourceResetSmoke();
                    if (!ok)
                    {
                        failure ??= new InvalidOperationException("Source reset path did not preserve visible passthrough output.");
                        app.Shutdown(1);
                        return;
                    }

                    window.Close();
                    app.Shutdown(0);
                }), DispatcherPriority.ApplicationIdle);
            };

            window.Show();
        };

        int exitCode = app.Run();
        if (failure != null)
        {
            throw new InvalidOperationException("Source reset smoke test failed.", failure);
        }

        Logger.Info("Source reset smoke test passed.");
        return exitCode;
    }

    private static int RunGpuCompositeToSimulationSmokeTest()
    {
        Logger.Info("Running GPU composite-to-simulation handoff smoke test.");
        Exception? failure = null;

        var app = new App();
        app.InitializeComponent();
        app.ShutdownMode = ShutdownMode.OnExplicitShutdown;
        app.DispatcherUnhandledException += (_, args) =>
        {
            failure ??= args.Exception;
            args.Handled = true;
            app.Shutdown(1);
        };

        app.Startup += (_, _) =>
        {
            var window = new MainWindow
            {
                Width = 160,
                Height = 120,
                ShowInTaskbar = false,
                ShowActivated = false,
                WindowStartupLocation = WindowStartupLocation.Manual,
                Left = -10000,
                Top = -10000,
                Opacity = 0.0
            };
            bool ok = window.RunGpuCompositeToSimulationSmoke();
            if (!ok)
            {
                failure ??= new InvalidOperationException("GPU composite-to-simulation handoff did not complete successfully.");
                app.Shutdown(1);
                return;
            }

            app.Shutdown(0);
        };

        int exitCode = app.Run();
        if (failure != null)
        {
            throw new InvalidOperationException("GPU composite-to-simulation handoff smoke test failed.", failure);
        }

        Logger.Info("GPU composite-to-simulation handoff smoke test passed.");
        return exitCode;
    }

    private static int RunGpuCompositeRgbThresholdSmokeTest()
    {
        Logger.Info("Running GPU RGB threshold smoke test.");
        Exception? failure = null;

        var app = new App();
        app.InitializeComponent();
        app.ShutdownMode = ShutdownMode.OnExplicitShutdown;
        app.DispatcherUnhandledException += (_, args) =>
        {
            failure ??= args.Exception;
            args.Handled = true;
            app.Shutdown(1);
        };

        app.Startup += (_, _) =>
        {
            var window = new MainWindow
            {
                Width = 160,
                Height = 120,
                ShowInTaskbar = false,
                ShowActivated = false,
                WindowStartupLocation = WindowStartupLocation.Manual,
                Left = -10000,
                Top = -10000,
                Opacity = 0.0
            };
            bool ok = window.RunGpuCompositeRgbThresholdSmoke();
            if (!ok)
            {
                failure ??= new InvalidOperationException("GPU RGB threshold smoke did not complete successfully.");
                app.Shutdown(1);
                return;
            }

            app.Shutdown(0);
        };

        int exitCode = app.Run();
        if (failure != null)
        {
            throw new InvalidOperationException("GPU RGB threshold smoke test failed.", failure);
        }

        Logger.Info("GPU RGB threshold smoke test passed.");
        return exitCode;
    }

    private static int RunGpuInjectionModeSmokeTest()
    {
        Logger.Info("Running GPU injection-mode smoke test.");
        Exception? failure = null;

        var app = new App();
        app.InitializeComponent();
        app.ShutdownMode = ShutdownMode.OnExplicitShutdown;
        app.DispatcherUnhandledException += (_, args) =>
        {
            failure ??= args.Exception;
            args.Handled = true;
            app.Shutdown(1);
        };

        app.Startup += (_, _) =>
        {
            var window = new MainWindow
            {
                Width = 160,
                Height = 120,
                ShowInTaskbar = false,
                ShowActivated = false,
                WindowStartupLocation = WindowStartupLocation.Manual,
                Left = -10000,
                Top = -10000,
                Opacity = 0.0
            };
            bool ok = window.RunGpuInjectionModeSmoke();
            if (!ok)
            {
                failure ??= new InvalidOperationException("GPU injection-mode smoke did not complete successfully.");
                app.Shutdown(1);
                return;
            }

            app.Shutdown(0);
        };

        int exitCode = app.Run();
        if (failure != null)
        {
            throw new InvalidOperationException("GPU injection-mode smoke test failed.", failure);
        }

        Logger.Info("GPU injection-mode smoke test passed.");
        return exitCode;
    }

    private static int RunGpuPassthroughSignedModelSmokeTest()
    {
        Logger.Info("Running GPU passthrough signed-model smoke test.");
        Exception? failure = null;

        var app = new App();
        app.InitializeComponent();
        app.ShutdownMode = ShutdownMode.OnExplicitShutdown;
        app.DispatcherUnhandledException += (_, args) =>
        {
            failure ??= args.Exception;
            args.Handled = true;
            app.Shutdown(1);
        };

        app.Startup += (_, _) =>
        {
            var window = new MainWindow
            {
                Width = 160,
                Height = 120,
                ShowInTaskbar = false,
                ShowActivated = false,
                WindowStartupLocation = WindowStartupLocation.Manual,
                Left = -10000,
                Top = -10000,
                Opacity = 0.0
            };
            bool ok = window.RunGpuPassthroughSignedModelSmoke();
            if (!ok)
            {
                failure ??= new InvalidOperationException("GPU passthrough signed-model smoke did not complete successfully.");
                app.Shutdown(1);
                return;
            }

            app.Shutdown(0);
        };

        int exitCode = app.Run();
        if (failure != null)
        {
            throw new InvalidOperationException("GPU passthrough signed-model smoke test failed.", failure);
        }

        Logger.Info("GPU passthrough signed-model smoke test passed.");
        return exitCode;
    }

    private static int RunGpuFrequencyHueSmokeTest()
    {
        Logger.Info("Running GPU frequency-hue smoke test.");
        Exception? failure = null;

        var app = new App();
        app.InitializeComponent();
        app.ShutdownMode = ShutdownMode.OnExplicitShutdown;
        app.DispatcherUnhandledException += (_, args) =>
        {
            failure ??= args.Exception;
            args.Handled = true;
            app.Shutdown(1);
        };

        app.Startup += (_, _) =>
        {
            var window = new MainWindow
            {
                Width = 160,
                Height = 120,
                ShowInTaskbar = false,
                ShowActivated = false,
                WindowStartupLocation = WindowStartupLocation.Manual,
                Left = -10000,
                Top = -10000,
                Opacity = 0.0
            };
            bool ok = window.RunGpuFrequencyHueSmoke();
            if (!ok)
            {
                failure ??= new InvalidOperationException("GPU frequency-hue smoke did not complete successfully.");
                app.Shutdown(1);
                return;
            }

            app.Shutdown(0);
        };

        int exitCode = app.Run();
        if (failure != null)
        {
            throw new InvalidOperationException("GPU frequency-hue smoke test failed.", failure);
        }

        Logger.Info("GPU frequency-hue smoke test passed.");
        return exitCode;
    }

    private static int RunPassthroughUnderlayOnlySmokeTest()
    {
        Logger.Info("Running passthrough underlay-only smoke test.");
        Exception? failure = null;

        var app = new App();
        app.InitializeComponent();
        app.ShutdownMode = ShutdownMode.OnExplicitShutdown;
        app.DispatcherUnhandledException += (_, args) =>
        {
            failure ??= args.Exception;
            args.Handled = true;
            app.Shutdown(1);
        };

        app.Startup += (_, _) =>
        {
            var window = new MainWindow
            {
                Width = 160,
                Height = 120,
                ShowInTaskbar = false,
                ShowActivated = false,
                WindowStartupLocation = WindowStartupLocation.Manual,
                Left = -10000,
                Top = -10000,
                Opacity = 0.0
            };
            bool ok = window.RunPassthroughUnderlayOnlySmoke();
            if (!ok)
            {
                failure ??= new InvalidOperationException("Passthrough underlay-only smoke did not complete successfully.");
                app.Shutdown(1);
                return;
            }

            app.Shutdown(0);
        };

        int exitCode = app.Run();
        if (failure != null)
        {
            throw new InvalidOperationException("Passthrough underlay-only smoke test failed.", failure);
        }

        Logger.Info("Passthrough underlay-only smoke test passed.");
        return exitCode;
    }

    private static int RunSimulationReactiveMappingsSmokeTest()
    {
        int exitCode = 0;
        var thread = new Thread(() =>
        {
            try
            {
                var app = new App();
                app.InitializeComponent();
                var window = new MainWindow();
                bool ok = window.RunSimulationReactiveMappingsSmoke();
                window.Close();
                app.Shutdown();
                exitCode = ok ? 0 : 1;
            }
            catch (Exception ex)
            {
                Logger.Error("Simulation reactive mappings smoke failed.", ex);
                Console.Error.WriteLine(ex);
                exitCode = 1;
            }
        });

        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        return exitCode;
    }

    private static int RunPixelSortReactiveCellSizeSmokeTest()
    {
        int exitCode = 0;
        var thread = new Thread(() =>
        {
            try
            {
                var app = new App();
                app.InitializeComponent();
                var window = new MainWindow();
                bool ok = window.RunPixelSortReactiveCellSizeSmoke();
                window.Close();
                app.Shutdown();
                exitCode = ok ? 0 : 1;
            }
            catch (Exception ex)
            {
                Logger.Error("Pixel sort reactive cell size smoke failed.", ex);
                Console.Error.WriteLine(ex);
                exitCode = 1;
            }
        });

        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        return exitCode;
    }

    private static int RunSimulationReactiveMappingsPersistenceSmokeTest()
    {
        int exitCode = 0;
        var thread = new Thread(() =>
        {
            try
            {
                var app = new App();
                app.InitializeComponent();
                var window = new MainWindow();
                bool ok = window.RunSimulationReactiveMappingsPersistenceSmoke();
                window.Close();
                app.Shutdown();
                exitCode = ok ? 0 : 1;
            }
            catch (Exception ex)
            {
                Logger.Error("Simulation reactive persistence smoke failed.", ex);
                Console.Error.WriteLine(ex);
                exitCode = 1;
            }
        });

        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        return exitCode;
    }

    private static int RunSimulationReactiveLegacyMigrationSmokeTest()
    {
        int exitCode = 0;
        var thread = new Thread(() =>
        {
            try
            {
                var app = new App();
                app.InitializeComponent();
                var window = new MainWindow();
                bool ok = window.RunSimulationReactiveLegacyMigrationSmoke();
                window.Close();
                app.Shutdown();
                exitCode = ok ? 0 : 1;
            }
            catch (Exception ex)
            {
                Logger.Error("Simulation reactive legacy migration smoke failed.", ex);
                Console.Error.WriteLine(ex);
                exitCode = 1;
            }
        });

        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        return exitCode;
    }

    private static int RunSimulationReactiveRemovalSmokeTest()
    {
        int exitCode = 0;
        var thread = new Thread(() =>
        {
            try
            {
                var app = new App();
                app.InitializeComponent();
                var window = new MainWindow();
                bool ok = window.RunSimulationReactiveRemovalSmoke();
                window.Close();
                app.Shutdown();
                exitCode = ok ? 0 : 1;
            }
            catch (Exception ex)
            {
                Logger.Error("Simulation reactive removal smoke failed.", ex);
                Console.Error.WriteLine(ex);
                exitCode = 1;
            }
        });

        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        return exitCode;
    }

    private static int RunSimulationReactiveEditorIsolationSmokeTest()
    {
        int exitCode = 0;
        var thread = new Thread(() =>
        {
            try
            {
                var app = new App();
                app.InitializeComponent();
                var window = new MainWindow();
                window.Show();
                window.Hide();
                var editor = new LayerEditorWindow(window);
                bool ok = editor.RunSimulationLayerReactiveIsolationSmoke();
                editor.Close();
                window.Close();
                app.Shutdown();
                exitCode = ok ? 0 : 1;
            }
            catch (Exception ex)
            {
                Logger.Error("Simulation reactive editor isolation smoke failed.", ex);
                Console.Error.WriteLine(ex);
                exitCode = 1;
            }
        });

        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        return exitCode;
    }

    private static int RunSimGroupLegacyMigrationSmokeTest()
    {
        int exitCode = 0;
        var thread = new Thread(() =>
        {
            try
            {
                var app = new App();
                app.InitializeComponent();
                var window = new MainWindow();
                window.Show();
                window.Hide();
                bool ok = window.RunLegacySimulationGroupSourceMigrationSmoke();
                window.Close();
                app.Shutdown();
                exitCode = ok ? 0 : 1;
            }
            catch (Exception ex)
            {
                Logger.Error("Sim-group legacy migration smoke failed.", ex);
                Console.Error.WriteLine(ex);
                exitCode = 1;
            }
        });

        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        return exitCode;
    }

    private static int RunNoSimGroupRendersCompositeSmokeTest()
    {
        int exitCode = 0;
        var thread = new Thread(() =>
        {
            try
            {
                var app = new App();
                app.InitializeComponent();
                var window = new MainWindow();
                window.Show();
                window.Hide();
                bool ok = window.RunNoSimGroupRendersCompositeSmoke();
                window.Close();
                app.Shutdown();
                exitCode = ok ? 0 : 1;
            }
            catch (Exception ex)
            {
                Logger.Error("No-sim-group composite smoke failed.", ex);
                Console.Error.WriteLine(ex);
                exitCode = 1;
            }
        });

        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        return exitCode;
    }

    private static int RunSimGroupRemovalClearsRuntimeSmokeTest()
    {
        int exitCode = 0;
        var thread = new Thread(() =>
        {
            try
            {
                var app = new App();
                app.InitializeComponent();
                var window = new MainWindow();
                window.Show();
                window.Hide();
                bool ok = window.RunSimGroupRemovalClearsRuntimeSmoke();
                window.Close();
                app.Shutdown();
                exitCode = ok ? 0 : 1;
            }
            catch (Exception ex)
            {
                Logger.Error("Sim-group removal clear-runtime smoke failed.", ex);
                Console.Error.WriteLine(ex);
                exitCode = 1;
            }
        });

        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        return exitCode;
    }

    private static int RunDisabledSimGroupRendersCompositeSmokeTest()
    {
        int exitCode = 0;
        var thread = new Thread(() =>
        {
            try
            {
                var app = new App();
                app.InitializeComponent();
                var window = new MainWindow();
                window.Show();
                window.Hide();
                bool ok = window.RunDisabledSimGroupRendersCompositeSmoke();
                window.Close();
                app.Shutdown();
                exitCode = ok ? 0 : 1;
            }
            catch (Exception ex)
            {
                Logger.Error("Disabled-sim-group composite smoke failed.", ex);
                Console.Error.WriteLine(ex);
                exitCode = 1;
            }
        });

        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        return exitCode;
    }

    private static int RunSimGroupStackOrderSmokeTest()
    {
        int exitCode = 0;
        var thread = new Thread(() =>
        {
            try
            {
                var app = new App();
                app.InitializeComponent();
                var window = new MainWindow();
                window.Show();
                window.Hide();
                bool ok = window.RunSimGroupStackOrderSmoke();
                window.Close();
                app.Shutdown();
                exitCode = ok ? 0 : 1;
            }
            catch (Exception ex)
            {
                Logger.Error("Sim-group stack-order smoke failed.", ex);
                Console.Error.WriteLine(ex);
                exitCode = 1;
            }
        });

        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        return exitCode;
    }

    private static int RunSimGroupInlineHueSmokeTest()
    {
        int exitCode = 0;
        var thread = new Thread(() =>
        {
            try
            {
                var app = new App();
                app.InitializeComponent();
                var window = new MainWindow();
                window.Show();
                window.Hide();
                bool ok = window.RunSimGroupInlineHueSmoke();
                window.Close();
                app.Shutdown();
                exitCode = ok ? 0 : 1;
            }
            catch (Exception ex)
            {
                Logger.Error("Sim-group inline-hue smoke failed.", ex);
                Console.Error.WriteLine(ex);
                exitCode = 1;
            }
        });

        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        return exitCode;
    }

    private static int RunSimGroupInlinePresentationSmokeTest()
    {
        int exitCode = 0;
        var thread = new Thread(() =>
        {
            try
            {
                var app = new App();
                app.InitializeComponent();
                var window = new MainWindow();
                window.Show();
                window.Hide();
                bool ok = window.RunSimGroupInlinePresentationFreshnessSmoke();
                window.Close();
                app.Shutdown();
                exitCode = ok ? 0 : 1;
            }
            catch (Exception ex)
            {
                Logger.Error("Sim-group inline-presentation smoke failed.", ex);
                Console.Error.WriteLine(ex);
                exitCode = 1;
            }
        });

        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        return exitCode;
    }

    private static int RunGpuSnapshotOrderingSmokeTest()
    {
        int exitCode = 0;
        var thread = new Thread(() =>
        {
            try
            {
                var app = new App();
                app.InitializeComponent();
                var window = new MainWindow();
                window.Show();
                window.Hide();
                bool ok = window.RunGpuPresentationSnapshotOrderingSmoke();
                window.Close();
                app.Shutdown();
                exitCode = ok ? 0 : 1;
            }
            catch (Exception ex)
            {
                Logger.Error("GPU snapshot ordering smoke failed.", ex);
                Console.Error.WriteLine(ex);
                exitCode = 1;
            }
        });

        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        return exitCode;
    }

    private static int RunSimGroupEnabledToggleSmokeTest()
    {
        int exitCode = 0;
        var thread = new Thread(() =>
        {
            try
            {
                var app = new App();
                app.InitializeComponent();
                var window = new MainWindow();
                window.Show();
                window.Hide();
                var editor = new LayerEditorWindow(window);
                bool ok = editor.RunSimGroupEnabledToggleSmoke();
                editor.Close();
                window.Close();
                app.Shutdown();
                exitCode = ok ? 0 : 1;
            }
            catch (Exception ex)
            {
                Logger.Error("Sim-group enabled-toggle smoke failed.", ex);
                Console.Error.WriteLine(ex);
                exitCode = 1;
            }
        });

        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        return exitCode;
    }

    private static int RunSimGroupRemoveSourceSmokeTest()
    {
        int exitCode = 0;
        var thread = new Thread(() =>
        {
            try
            {
                var app = new App();
                app.InitializeComponent();
                var window = new MainWindow();
                window.Show();
                window.Hide();
                var editor = new LayerEditorWindow(window);
                bool ok = editor.RunSimGroupRemoveSourceSmoke();
                editor.Close();
                window.Close();
                app.Shutdown();
                exitCode = ok ? 0 : 1;
            }
            catch (Exception ex)
            {
                Logger.Error("Sim-group remove-source smoke failed.", ex);
                Console.Error.WriteLine(ex);
                exitCode = 1;
            }
        });

        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        return exitCode;
    }

    private static int RunSimGroupLiveEditSelectionSmokeTest()
    {
        int exitCode = 0;
        var thread = new Thread(() =>
        {
            try
            {
                var app = new App();
                app.InitializeComponent();
                var window = new MainWindow();
                window.Show();
                window.Hide();
                var editor = new LayerEditorWindow(window);
                bool ok = editor.RunSimGroupLiveEditSelectionSmoke();
                editor.Close();
                window.Close();
                app.Shutdown();
                exitCode = ok ? 0 : 1;
            }
            catch (Exception ex)
            {
                Logger.Error("Sim-group live-edit selection smoke failed.", ex);
                Console.Error.WriteLine(ex);
                exitCode = 1;
            }
        });

        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        return exitCode;
    }

    private static int RunPixelSortEditorRoundTripSmokeTest(bool datamosh = false, bool fields = false, bool kaleidoscope = false, bool mappingOptions = false, bool toys = false, bool audioResponse = false)
    {
        int exitCode = 0;
        var thread = new Thread(() =>
        {
            try
            {
                var app = new App();
                app.InitializeComponent();
                var window = new MainWindow();
                window.Show();
                window.Hide();
                var editor = new LayerEditorWindow(window);
                bool ok = audioResponse ? editor.RunAudioResponseEditorSmoke() : toys ? editor.RunToyEffectsEditorSmoke() : mappingOptions ? editor.RunMappingOptionsSmoke() : kaleidoscope ? editor.RunFieldEffectsEditorSmoke(kaleidoscope: true) : fields ? editor.RunFieldEffectsEditorSmoke() : datamosh ? editor.RunDatamoshEditorSmoke() : editor.RunPixelSortEditorRoundTripSmoke();
                editor.Close();
                window.Close();
                app.Shutdown();
                exitCode = ok ? 0 : 1;
            }
            catch (Exception ex)
            {
                Logger.Error("Pixel-sort editor round-trip smoke failed.", ex);
                Console.Error.WriteLine(ex);
                exitCode = 1;
            }
        });

        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        return exitCode;
    }

    private static int RunGpuFileInjectionModeSmokeTest(string? smokeVideoPath)
    {
        if (string.IsNullOrWhiteSpace(smokeVideoPath))
        {
            throw new ArgumentException("gpu-file-injection-mode requires a video path as the third argument or LIFEVIZ_SMOKE_VIDEO.");
        }

        Logger.Info("Running GPU file injection-mode smoke test.");
        Exception? failure = null;

        var app = new App();
        app.InitializeComponent();
        app.ShutdownMode = ShutdownMode.OnExplicitShutdown;
        app.DispatcherUnhandledException += (_, args) =>
        {
            failure ??= args.Exception;
            args.Handled = true;
            app.Shutdown(1);
        };

        app.Startup += (_, _) =>
        {
            var window = new MainWindow
            {
                Width = 160,
                Height = 120,
                ShowInTaskbar = false,
                ShowActivated = false,
                WindowStartupLocation = WindowStartupLocation.Manual,
                Left = -10000,
                Top = -10000,
                Opacity = 0.0
            };
            bool ok = window.RunGpuFileInjectionModeSmoke(smokeVideoPath);
            if (!ok)
            {
                failure ??= new InvalidOperationException("GPU file injection-mode smoke did not complete successfully.");
                app.Shutdown(1);
                return;
            }

            app.Shutdown(0);
        };

        int exitCode = app.Run();
        if (failure != null)
        {
            throw new InvalidOperationException("GPU file injection-mode smoke test failed.", failure);
        }

        Logger.Info("GPU file injection-mode smoke test passed.");
        return exitCode;
    }

    private static int RunWebmAlphaSmokeTest(string? smokeVideoPath)
    {
        if (string.IsNullOrWhiteSpace(smokeVideoPath))
        {
            throw new ArgumentException("webm-alpha requires a video path as the third argument or LIFEVIZ_SMOKE_VIDEO.");
        }

        string fullPath = Path.GetFullPath(smokeVideoPath);
        if (!File.Exists(fullPath))
        {
            throw new FileNotFoundException("WebM alpha smoke-test video was not found.", fullPath);
        }

        Logger.Info($"Running WebM alpha smoke test with {fullPath}.");

        const string vp9AlphaProbe =
            "  Stream #0:0: Video: vp9 (Profile 0), yuv420p(tv), 426x240, 30 fps\r\n" +
            "    Metadata:\r\n" +
            "      alpha_mode      : 1\r\n";
        const string vp8AlphaProbe =
            "  Stream #0:0: Video: vp8, yuv420p(tv), 426x240, 30 fps\r\n" +
            "    Metadata:\r\n" +
            "      alpha_mode      : 1\r\n";
        const string opaqueVp9Probe =
            "  Stream #0:0: Video: vp9 (Profile 0), yuv420p(tv), 426x240, 30 fps\r\n";
        const string laterAlphaStreamProbe =
            "  Stream #0:0: Video: vp9 (Profile 0), yuv420p(tv), 426x240, 30 fps\r\n" +
            "  Stream #0:1: Video: vp8, yuva420p(tv), 426x240, 30 fps\r\n" +
            "    Metadata:\r\n" +
            "      alpha_mode      : 1\r\n";

        static void AssertProbe(
            string caseName,
            (string codecName, bool hasAlpha, string? preferredDecoder) actual,
            string expectedCodec,
            bool expectedAlpha,
            string? expectedDecoder)
        {
            bool matches = string.Equals(actual.codecName, expectedCodec, StringComparison.OrdinalIgnoreCase) &&
                           actual.hasAlpha == expectedAlpha &&
                           string.Equals(actual.preferredDecoder, expectedDecoder, StringComparison.OrdinalIgnoreCase);
            if (!matches)
            {
                throw new InvalidOperationException(
                    $"{caseName} probe mismatch: expected codec={expectedCodec}, alpha={expectedAlpha}, " +
                    $"decoder={expectedDecoder ?? "<native>"}; actual codec={actual.codecName}, alpha={actual.hasAlpha}, " +
                    $"decoder={actual.preferredDecoder ?? "<native>"}.");
            }
        }

        AssertProbe(
            "First VP9 alpha stream",
            FileCaptureService.ParseVideoAlphaProbeForSmoke(vp9AlphaProbe),
            "vp9",
            expectedAlpha: true,
            "libvpx-vp9");
        AssertProbe(
            "First VP8 alpha stream",
            FileCaptureService.ParseVideoAlphaProbeForSmoke(vp8AlphaProbe),
            "vp8",
            expectedAlpha: true,
            "libvpx");
        AssertProbe(
            "Opaque VP9 stream",
            FileCaptureService.ParseVideoAlphaProbeForSmoke(opaqueVp9Probe),
            "vp9",
            expectedAlpha: false,
            expectedDecoder: null);
        AssertProbe(
            "Later alpha stream isolation",
            FileCaptureService.ParseVideoAlphaProbeForSmoke(laterAlphaStreamProbe),
            "vp9",
            expectedAlpha: false,
            expectedDecoder: null);

        string alphaFitFilter = FileCaptureService.BuildDirectVideoFilterForSmoke(
            FitMode.Fit,
            targetWidth: 320,
            targetHeight: 240,
            preserveAlpha: true);
        bool usesTransparentPadding =
            alphaFitFilter.Contains("pad=320:240", StringComparison.OrdinalIgnoreCase) &&
            alphaFitFilter.Contains("black@0", StringComparison.OrdinalIgnoreCase);
        if (!usesTransparentPadding)
        {
            throw new InvalidOperationException(
                $"Alpha Fit filter does not request transparent padding: {alphaFitFilter}");
        }

        string opaqueFitFilter = FileCaptureService.BuildDirectVideoFilterForSmoke(
            FitMode.Fit,
            targetWidth: 320,
            targetHeight: 240,
            preserveAlpha: false);
        if (!opaqueFitFilter.EndsWith(":black", StringComparison.OrdinalIgnoreCase) ||
            opaqueFitFilter.Contains("black@0", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException(
                $"Opaque Fit filter no longer requests its original opaque padding: {opaqueFitFilter}");
        }

        var actualProbe = FileCaptureService.ProbeVideoAlphaForSmoke(fullPath);
        if (!actualProbe.HasValue)
        {
            throw new InvalidOperationException("The real WebM could not be probed.");
        }

        var realProbe = actualProbe.Value;
        string? realExpectedDecoder = realProbe.codecName.ToLowerInvariant() switch
        {
            "vp9" => "libvpx-vp9",
            "vp8" => "libvpx",
            _ => null
        };
        if (realExpectedDecoder == null)
        {
            throw new InvalidOperationException(
                $"The real WebM uses unsupported alpha codec '{realProbe.codecName}'. Expected VP8 or VP9.");
        }

        AssertProbe(
            "Real WebM",
            realProbe,
            realProbe.codecName,
            expectedAlpha: true,
            realExpectedDecoder);

        const int outputWidth = 160;
        const int outputHeight = 90;
        const int maxFrames = 3;
        int decodedFrames = 0;
        byte minAlpha = byte.MaxValue;
        byte maxAlpha = byte.MinValue;
        long nonOpaquePixels = 0;
        long opaquePixels = 0;

        using (var capture = new FileCaptureService())
        {
            capture.BeginOfflineRender(fps: 30, startTimeSeconds: 0);
            try
            {
                if (!capture.TryGetOrAdd(fullPath, out _, out string? error))
                {
                    throw new InvalidOperationException(error ?? "WebM source could not be opened.");
                }

                for (int frameIndex = 0; frameIndex < maxFrames; frameIndex++)
                {
                    FileCaptureService.FileCaptureFrame? frame = capture.CaptureFrame(
                        fullPath,
                        outputWidth,
                        outputHeight,
                        FitMode.Stretch,
                        includeSource: false);
                    if (!frame.HasValue)
                    {
                        continue;
                    }

                    byte[] bgra = frame.Value.OverlayDownscaled;
                    int expectedLength = checked(frame.Value.DownscaledWidth * frame.Value.DownscaledHeight * 4);
                    if (bgra.Length != expectedLength)
                    {
                        throw new InvalidOperationException(
                            $"Decoded BGRA buffer length mismatch: dimensions={frame.Value.DownscaledWidth}x" +
                            $"{frame.Value.DownscaledHeight}, expected={expectedLength}, actual={bgra.Length}.");
                    }

                    decodedFrames++;
                    for (int offset = 3; offset < bgra.Length; offset += 4)
                    {
                        byte alpha = bgra[offset];
                        minAlpha = Math.Min(minAlpha, alpha);
                        maxAlpha = Math.Max(maxAlpha, alpha);
                        if (alpha == byte.MaxValue)
                        {
                            opaquePixels++;
                        }
                        else
                        {
                            nonOpaquePixels++;
                        }
                    }

                    if (minAlpha <= 8 && maxAlpha >= 247 && nonOpaquePixels > 0 && opaquePixels > 0)
                    {
                        break;
                    }
                }
            }
            finally
            {
                capture.Remove(fullPath);
                capture.EndOfflineRender();
            }
        }

        bool decodedAlphaRange = decodedFrames > 0 &&
                                 minAlpha <= 8 &&
                                 maxAlpha >= 247 &&
                                 nonOpaquePixels > 0 &&
                                 opaquePixels > 0;
        Logger.Info(
            $"WebM alpha smoke: frames={decodedFrames}, alphaMin={minAlpha}, alphaMax={maxAlpha}, " +
            $"nonOpaquePixels={nonOpaquePixels}, opaquePixels={opaquePixels}, filter={alphaFitFilter}, " +
            $"ok={decodedAlphaRange}.");
        if (!decodedAlphaRange)
        {
            throw new InvalidOperationException(
                $"Decoded BGRA alpha was not preserved: frames={decodedFrames}, alphaMin={minAlpha}, " +
                $"alphaMax={maxAlpha}, nonOpaquePixels={nonOpaquePixels}, opaquePixels={opaquePixels}.");
        }

        return 0;
    }

    private static int RunGifSourceRecoverySmokeTest(string? suppliedGifPath)
    {
        const int targetWidth = 1280;
        const int targetHeight = 720;
        Logger.Info("Running bounded GIF source + recovery smoke test.");
        string? normalizedSuppliedGifPath = string.IsNullOrWhiteSpace(suppliedGifPath)
            ? null
            : Path.GetFullPath(suppliedGifPath);
        if (normalizedSuppliedGifPath != null &&
            !string.Equals(Path.GetExtension(normalizedSuppliedGifPath), ".gif", StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException("gif-source-recovery requires a GIF path as the third argument.");
        }

        string tempDirectory = Path.Combine(Path.GetTempPath(), $"lifeviz-gif-smoke-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDirectory);
        string gifPath = normalizedSuppliedGifPath ?? Path.Combine(tempDirectory, "animated-smoke.gif");
        string corruptGifPath = Path.Combine(tempDirectory, "corrupt-smoke.gif");

        try
        {
            if (normalizedSuppliedGifPath == null)
            {
                CreateAnimatedGifSmokeFile(gifPath);
            }

            File.WriteAllBytes(corruptGifPath, "not a gif"u8.ToArray());
            using var capture = new FileCaptureService();
            var setupClock = Stopwatch.StartNew();
            bool added = capture.TryGetOrAdd(gifPath, out var info, out string? error);
            setupClock.Stop();
            if (!added)
            {
                throw new InvalidOperationException(error ?? "GIF source could not be opened.");
            }

            bool setupWasNonblocking = setupClock.Elapsed < TimeSpan.FromSeconds(1);
            bool retainedGifKind = info.Kind == FileCaptureService.FileSourceKind.Gif;
            bool usesStreaming = capture.IsStreamingSource(gifPath);
            bool pendingPauseResumeAccepted = capture.SetVideoPaused(gifPath, paused: true) &&
                                              capture.SetVideoPaused(gifPath, paused: false);
            FileCaptureService.FileCaptureFrame? firstFrame = null;
            FileCaptureService.FileCaptureFrame? advancedFrame = null;
            long firstToken = 0;
            ulong firstSignature = 0;
            ulong advancedSignature = 0;
            var frameClock = Stopwatch.StartNew();
            while (frameClock.Elapsed < TimeSpan.FromSeconds(8))
            {
                FileCaptureService.FileCaptureFrame? candidate =
                    capture.CaptureFrame(gifPath, targetWidth, targetHeight, FitMode.Fill, includeSource: false);
                if (candidate.HasValue)
                {
                    if (!firstFrame.HasValue)
                    {
                        firstFrame = candidate;
                        firstToken = candidate.Value.FrameToken;
                        firstSignature = ComputeGifSmokeFrameSignature(candidate.Value.OverlayDownscaled);
                    }
                    else if (candidate.Value.FrameToken > firstToken &&
                             ComputeGifSmokeFrameSignature(candidate.Value.OverlayDownscaled) != firstSignature)
                    {
                        advancedFrame = candidate;
                        advancedSignature = ComputeGifSmokeFrameSignature(candidate.Value.OverlayDownscaled);
                        break;
                    }
                }

                Thread.Sleep(20);
            }

            int residentBuffers = capture.GetResidentFrameBufferCountForDiagnostics(gifPath) ?? int.MaxValue;
            bool frameReady = firstFrame is { } first &&
                              first.DownscaledWidth > 0 &&
                              first.DownscaledHeight > 0 &&
                              first.OverlayDownscaled.Length == first.DownscaledWidth * first.DownscaledHeight * 4 &&
                              first.SourceWidth > 0 &&
                              first.SourceHeight > 0 &&
                              (normalizedSuppliedGifPath != null ||
                               (first.SourceWidth == 48 &&
                                first.SourceHeight == 32 &&
                                first.DownscaledWidth == 48 &&
                                first.DownscaledHeight == 32));
            bool frameAdvanced = advancedFrame.HasValue;
            bool buffersBounded = residentBuffers <= 10;

            bool activePauseResume = false;
            if (advancedFrame.HasValue)
            {
                bool paused = capture.SetVideoPaused(gifPath, paused: true);
                bool reportsPaused = capture.TryGetVideoPlaybackState(gifPath, out var pausedState) &&
                                     pausedState.IsPaused;
                bool stayedWithoutFrames = true;
                for (int attempt = 0; attempt < 4; attempt++)
                {
                    Thread.Sleep(50);
                    stayedWithoutFrames &= !capture.CaptureFrame(
                        gifPath,
                        targetWidth,
                        targetHeight,
                        FitMode.Fill,
                        includeSource: false).HasValue;
                }

                bool resumed = capture.SetVideoPaused(gifPath, paused: false);
                bool resumedWithDistinctFrame = false;
                var resumeClock = Stopwatch.StartNew();
                while (resumeClock.Elapsed < TimeSpan.FromSeconds(4))
                {
                    FileCaptureService.FileCaptureFrame? candidate = capture.CaptureFrame(
                        gifPath,
                        targetWidth,
                        targetHeight,
                        FitMode.Fill,
                        includeSource: false);
                    if (candidate.HasValue &&
                        ComputeGifSmokeFrameSignature(candidate.Value.OverlayDownscaled) != advancedSignature)
                    {
                        resumedWithDistinctFrame = true;
                        break;
                    }

                    Thread.Sleep(20);
                }

                activePauseResume = paused &&
                                    reportsPaused &&
                                    stayedWithoutFrames &&
                                    resumed &&
                                    resumedWithDistinctFrame;
            }
            bool pauseResumeAccepted = pendingPauseResumeAccepted && activePauseResume;

            var removeClock = Stopwatch.StartNew();
            capture.Remove(gifPath);
            removeClock.Stop();
            bool removedPromptly = removeClock.Elapsed < TimeSpan.FromSeconds(1) &&
                                   capture.GetKind(gifPath) == null &&
                                   !capture.IsStreamingSource(gifPath);

            var corruptSetupClock = Stopwatch.StartNew();
            bool corruptAdded = capture.TryGetOrAdd(corruptGifPath, out var corruptInfo, out _);
            corruptSetupClock.Stop();
            bool corruptRemovable = corruptAdded &&
                                    corruptInfo.Kind == FileCaptureService.FileSourceKind.Gif &&
                                    capture.IsStreamingSource(corruptGifPath) &&
                                    corruptSetupClock.Elapsed < TimeSpan.FromSeconds(1);
            var corruptErrorClock = Stopwatch.StartNew();
            while (capture.GetState(corruptGifPath) == FileCaptureService.FileCaptureState.Pending &&
                   corruptErrorClock.Elapsed < TimeSpan.FromSeconds(18))
            {
                Thread.Sleep(20);
            }
            bool corruptRejected = capture.GetState(corruptGifPath) == FileCaptureService.FileCaptureState.Error;
            capture.Remove(corruptGifPath);
            corruptRemovable &= capture.GetKind(corruptGifPath) == null &&
                                corruptRejected;

            bool ok = setupWasNonblocking &&
                      retainedGifKind &&
                      usesStreaming &&
                      pauseResumeAccepted &&
                      frameReady &&
                      frameAdvanced &&
                      buffersBounded &&
                      removedPromptly &&
                      corruptRemovable;
            Logger.Info(
                $"GIF source recovery smoke: setupMs={setupClock.Elapsed.TotalMilliseconds:F1}, " +
                $"kind={retainedGifKind}, streaming={usesStreaming}, pauseResume={pauseResumeAccepted}, " +
                $"frameReady={frameReady}, " +
                $"frameAdvanced={frameAdvanced}, residentBuffers={residentBuffers}, " +
                $"removedPromptly={removedPromptly}, corruptRejected={corruptRejected}, " +
                $"corruptRemovable={corruptRemovable}, ok={ok}.");
            return ok ? 0 : 1;
        }
        finally
        {
            DeleteGifSmokeDirectory(tempDirectory);
        }
    }

    private static ulong ComputeGifSmokeFrameSignature(byte[] buffer)
    {
        const ulong offsetBasis = 14695981039346656037UL;
        const ulong prime = 1099511628211UL;
        ulong hash = offsetBasis;
        int step = Math.Max(1, buffer.Length / 4096);
        for (int i = 0; i < buffer.Length; i += step)
        {
            hash ^= buffer[i];
            hash *= prime;
        }

        hash ^= (uint)buffer.Length;
        return hash * prime;
    }

    private static void DeleteGifSmokeDirectory(string path)
    {
        for (int attempt = 0; attempt < 10; attempt++)
        {
            try
            {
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
            catch (Exception ex)
            {
                Logger.Warn($"Could not remove GIF smoke directory: {ex.Message}");
                return;
            }
        }
    }

    private static void CreateAnimatedGifSmokeFile(string path)
    {
        const int width = 48;
        const int height = 32;
        const int frameCount = 12;
        var encoder = new GifBitmapEncoder();
        for (int frameIndex = 0; frameIndex < frameCount; frameIndex++)
        {
            var pixels = new byte[width * height * 4];
            for (int y = 0; y < height; y++)
            {
                for (int x = 0; x < width; x++)
                {
                    int offset = ((y * width) + x) * 4;
                    pixels[offset] = (byte)((x * 5 + frameIndex * 17) & 0xFF);
                    pixels[offset + 1] = (byte)((y * 7 + frameIndex * 29) & 0xFF);
                    pixels[offset + 2] = (byte)(((x + y) * 3 + frameIndex * 41) & 0xFF);
                    pixels[offset + 3] = 0xFF;
                }
            }

            BitmapSource bitmap = BitmapSource.Create(
                width,
                height,
                96,
                96,
                PixelFormats.Bgra32,
                null,
                pixels,
                width * 4);
            bitmap.Freeze();
            var metadata = new BitmapMetadata("gif");
            metadata.SetQuery("/grctlext/Delay", (ushort)4);
            metadata.SetQuery("/grctlext/Disposal", (byte)2);
            encoder.Frames.Add(BitmapFrame.Create(bitmap, null, metadata, null));
        }

        using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        encoder.Save(stream);
    }

    private static int RunOfflineVideoAudioSmokeTest(string? smokeVideoPath)
    {
        if (string.IsNullOrWhiteSpace(smokeVideoPath))
        {
            throw new ArgumentException("offline-video-audio requires a video path as the third argument or LIFEVIZ_SMOKE_VIDEO.");
        }

        Logger.Info("Running offline video-audio reactivity smoke test.");
        using var capture = new FileCaptureService();
        using var detector = new AudioBeatDetector();
        if (!capture.TryGetOrAdd(smokeVideoPath, out _, out string? error))
        {
            throw new InvalidOperationException(error ?? "Video source could not be opened.");
        }

        double liveOffsetBeforeRender = capture.GetVideoPlaybackOffsetSecondsForDiagnostics(smokeVideoPath) ?? 0;
        capture.BeginOfflineRender(30, 0);
        capture.SetMasterVideoAudioEnabled(true);
        capture.SetMasterVideoAudioVolume(1.0);
        capture.SetVideoAudioVolume(smokeVideoPath, 1.0);
        var mutedSamples = new float[1600];
        capture.SetVideoAudioEnabled(smokeVideoPath, false);
        bool mutedIgnored = !capture.MixOfflineVideoAudioFrame(smokeVideoPath, mutedSamples) &&
                            mutedSamples.All(sample => Math.Abs(sample) < 0.000001f);
        capture.SetVideoAudioEnabled(smokeVideoPath, true);
        detector.BeginOfflineInput();
        detector.SetAnalysisRequirements(enableSpectrumAnalysis: true, enableDebugHistory: false);

        var samples = new float[1600];
        double peakRms = 0;
        double peakLevel = 0;
        double peakBand = 0;
        bool receivedAudio = false;
        try
        {
            for (int frame = 0; frame < 90; frame++)
            {
                capture.CaptureFrame(smokeVideoPath, 160, 90, FitMode.Fill);
                Array.Clear(samples);
                receivedAudio |= capture.MixOfflineVideoAudioFrame(smokeVideoPath, samples);
                double sumSquares = 0;
                for (int i = 0; i < samples.Length; i++)
                {
                    sumSquares += samples[i] * samples[i];
                }

                peakRms = Math.Max(peakRms, Math.Sqrt(sumSquares / samples.Length));
                detector.ProcessOfflineSamples(samples, frame / 30.0);
                peakLevel = Math.Max(peakLevel, detector.NormalizedEnergy);
                peakBand = Math.Max(peakBand, Math.Max(detector.BassNormalizedLevel,
                    Math.Max(detector.MidNormalizedLevel, detector.HighNormalizedLevel)));
            }
        }
        finally
        {
            detector.EndOfflineInput();
            capture.EndOfflineRender();
        }

        double liveOffsetAfterRender = capture.GetVideoPlaybackBaseOffsetSecondsForDiagnostics(smokeVideoPath) ?? double.MaxValue;
        double previewResumeDrift = Math.Abs(liveOffsetAfterRender - liveOffsetBeforeRender);
        bool previewPositionRestored = previewResumeDrift < 0.1;
        bool ok = mutedIgnored && receivedAudio && peakRms > 0.0001 && peakLevel > 0.01 && peakBand > 0.001 &&
                  previewPositionRestored;
        Logger.Info($"Offline video-audio smoke: mutedIgnored={mutedIgnored}, received={receivedAudio}, peakRms={peakRms:F6}, " +
                    $"peakLevel={peakLevel:F3}, peakBand={peakBand:F3}, previewResumeDrift={previewResumeDrift:F3}s, " +
                    $"previewPositionRestored={previewPositionRestored}, ok={ok}.");
        return ok ? 0 : 1;
    }

    private static int RunLiveVideoAudioSmokeTest(string? smokeVideoPath)
    {
        if (string.IsNullOrWhiteSpace(smokeVideoPath))
        {
            throw new ArgumentException("live-video-audio requires a video path as the third argument or LIFEVIZ_SMOKE_VIDEO.");
        }

        Logger.Info("Running silent live video-stack audio reactivity smoke test.");
        using var capture = new FileCaptureService();
        capture.SetPerformanceSettings(
            lowContentionMode: false,
            decoderThreadLimit: 2,
            videoDecodeFpsLimit: 30);
        using var detector = new AudioBeatDetector();
        var setupStopwatch = Stopwatch.StartNew();
        if (!capture.TryGetOrAdd(smokeVideoPath, out _, out string? error))
        {
            throw new InvalidOperationException(error ?? "Video source could not be opened.");
        }
        setupStopwatch.Stop();
        bool setupWasNonblocking = setupStopwatch.Elapsed < TimeSpan.FromSeconds(1);

        capture.SetMasterVideoAudioEnabled(true);
        capture.SetMasterVideoAudioVolume(1.0);
        capture.SetVideoAudioVolume(smokeVideoPath, 1.0);
        capture.SetLiveVideoAudioAnalysisEnabled(true);
        capture.SetVideoAudioEnabled(smokeVideoPath, false);
        var samples = new float[4096];
        bool mutedIgnored = capture.MixLiveVideoAudioSamples(smokeVideoPath, samples) == 0 &&
                            samples.All(sample => Math.Abs(sample) < 0.000001f);

        FileCaptureService.FileCaptureFrame? initialFrame = null;
        for (int attempt = 0; attempt < 400 && !initialFrame.HasValue; attempt++)
        {
            initialFrame = capture.CaptureFrame(smokeVideoPath, 160, 90, FitMode.Fill);
            if (!initialFrame.HasValue)
            {
                Thread.Sleep(25);
            }
        }

        bool initialPlaybackActivated = initialFrame.HasValue &&
                                        capture.TryGetVideoPlaybackState(
                                            smokeVideoPath,
                                            out FileCaptureService.VideoPlaybackState initialPlaybackState) &&
                                        !initialPlaybackState.IsPaused;
        long initialFrameToken = initialFrame?.FrameToken ?? 0;
        FileCaptureService.VideoPlaybackState pausedState = default;
        bool pauseApplied = capture.SetVideoPaused(smokeVideoPath, paused: true) &&
                            capture.TryGetVideoPlaybackState(
                                smokeVideoPath,
                                out pausedState) &&
                            pausedState.IsPaused;
        Thread.Sleep(300);
        bool pausedClockHeld = capture.TryGetVideoPlaybackState(
                                   smokeVideoPath,
                                   out FileCaptureService.VideoPlaybackState pausedStateAfterWait) &&
                               Math.Abs(pausedStateAfterWait.PositionSeconds - pausedState.PositionSeconds) < 0.05;

        bool resumeApplied = capture.SetVideoPaused(smokeVideoPath, paused: false);
        Thread.Sleep(300);
        bool resumeClockHeldBeforePublication = capture.TryGetVideoPlaybackState(
                                                    smokeVideoPath,
                                                    out FileCaptureService.VideoPlaybackState resumeStateBeforePublication) &&
                                                !resumeStateBeforePublication.IsPaused &&
                                                Math.Abs(
                                                    resumeStateBeforePublication.PositionSeconds -
                                                    pausedState.PositionSeconds) < 0.08;
        FileCaptureService.FileCaptureFrame? resumedFreshFrame = null;
        for (int attempt = 0; attempt < 400 && !resumedFreshFrame.HasValue; attempt++)
        {
            FileCaptureService.FileCaptureFrame? candidate = capture.CaptureFrame(
                smokeVideoPath,
                160,
                90,
                FitMode.Fill);
            if (candidate.HasValue && candidate.Value.FrameToken > initialFrameToken)
            {
                resumedFreshFrame = candidate;
                break;
            }

            Thread.Sleep(25);
        }

        bool resumedStateCaptured = capture.TryGetVideoPlaybackState(
            smokeVideoPath,
            out FileCaptureService.VideoPlaybackState resumedStateAtActivation);
        Thread.Sleep(150);
        bool resumedClockReleased = capture.TryGetVideoPlaybackState(
                                        smokeVideoPath,
                                        out FileCaptureService.VideoPlaybackState resumedStateAfterActivation) &&
                                    resumedStateCaptured &&
                                    resumedStateAfterActivation.PositionSeconds >=
                                        resumedStateAtActivation.PositionSeconds + 0.08 &&
                                    resumedStateAfterActivation.PositionSeconds <=
                                        resumedStateAtActivation.PositionSeconds + 0.5;

        var pacingStall = RunRealtimeStallCatchUpSmoke();
        bool postStallClockRecovered = pacingStall.ok;

        detector.BeginExternalInput();
        detector.SetAnalysisRequirements(enableSpectrumAnalysis: true, enableDebugHistory: false);
        capture.SetVideoAudioEnabled(smokeVideoPath, true);
        bool receivedAudio = false;
        double peakRms = 0;
        double peakLevel = 0;
        double peakBand = 0;
        bool recentAudioBounded = true;
        try
        {
            for (int attempt = 0; attempt < 100; attempt++)
            {
                if (attempt == 40) Thread.Sleep(350); // Analysis must skip obsolete PCM after a stalled render frame.
                Thread.Sleep(40);
                capture.CaptureFrame(smokeVideoPath, 160, 90, FitMode.Fill);
                Array.Clear(samples);
                int sampleCount = capture.MixLiveVideoAudioSamples(smokeVideoPath, samples);
                recentAudioBounded &= sampleCount <= 2048;
                if (sampleCount <= 0)
                {
                    continue;
                }

                receivedAudio = true;
                double sumSquares = 0;
                for (int i = 0; i < sampleCount; i++)
                {
                    sumSquares += samples[i] * samples[i];
                }

                peakRms = Math.Max(peakRms, Math.Sqrt(sumSquares / sampleCount));
                detector.ProcessExternalSamples(samples.AsSpan(0, sampleCount));
                peakLevel = Math.Max(peakLevel, detector.NormalizedEnergy);
                peakBand = Math.Max(peakBand, Math.Max(detector.BassNormalizedLevel,
                    Math.Max(detector.MidNormalizedLevel, detector.HighNormalizedLevel)));
            }
        }
        finally
        {
            capture.SetVideoAudioEnabled(smokeVideoPath, false);
            capture.SetLiveVideoAudioAnalysisEnabled(false);
            detector.EndExternalInput();
        }

        bool resumeGenerationOk = initialPlaybackActivated && pauseApplied && pausedClockHeld &&
                                  resumeApplied && resumeClockHeldBeforePublication &&
                                  resumedFreshFrame.HasValue && resumedClockReleased &&
                                  postStallClockRecovered;
        bool ok = setupWasNonblocking && mutedIgnored && resumeGenerationOk && recentAudioBounded &&
                  receivedAudio && peakRms > 0.0001 && peakLevel > 0.01 && peakBand > 0.001;
        Logger.Info($"Live video-audio smoke: mutedIgnored={mutedIgnored}, received={receivedAudio}, peakRms={peakRms:F6}, " +
                    $"peakLevel={peakLevel:F3}, peakBand={peakBand:F3}, setupMs={setupStopwatch.Elapsed.TotalMilliseconds:F1}, " +
                    $"setupNonblocking={setupWasNonblocking}, resumeGeneration={resumeGenerationOk}, " +
                    $"initialActivated={initialPlaybackActivated}, pauseApplied={pauseApplied}, pausedClockHeld={pausedClockHeld}, " +
                    $"resumeApplied={resumeApplied}, resumeClockHeld={resumeClockHeldBeforePublication}, " +
                    $"freshResumeFrame={resumedFreshFrame.HasValue}, resumedClockReleased={resumedClockReleased}, " +
                    $"stallCatchUpFrames={pacingStall.framesRead}, stallCatchUpSpan={pacingStall.spanSeconds:F3}s, " +
                    $"stallResetWarning={pacingStall.sawResetWarning}, postStallClockRecovered={postStallClockRecovered}, recentAudioBounded={recentAudioBounded}, ok={ok}.");
        return ok ? 0 : 1;
    }

    private static (bool ok, int framesRead, double spanSeconds, bool sawResetWarning) RunRealtimeStallCatchUpSmoke()
    {
        const int width = 64;
        const int height = 64;
        const int warmupFrames = 4;
        const int measuredFrames = 12;
        Process? process = null;
        int sawResetWarning = 0;
        using var manager = FfmpegProcessManager.CreateIsolatedForSmokeTest();
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = "ffmpeg",
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            psi.ArgumentList.Add("-hide_banner");
            psi.ArgumentList.Add("-loglevel");
            psi.ArgumentList.Add("warning");
            psi.ArgumentList.Add("-f");
            psi.ArgumentList.Add("lavfi");
            psi.ArgumentList.Add("-i");
            psi.ArgumentList.Add("testsrc2=size=64x64:rate=30");
            psi.ArgumentList.Add("-vf");
            psi.ArgumentList.Add(FileCaptureService.BuildVideoOutputFilterPlan(false, 30, null));
            psi.ArgumentList.Add("-filter_threads");
            psi.ArgumentList.Add("1");
            psi.ArgumentList.Add("-frames:v");
            psi.ArgumentList.Add("90");
            psi.ArgumentList.Add("-f");
            psi.ArgumentList.Add("rawvideo");
            psi.ArgumentList.Add("-pix_fmt");
            psi.ArgumentList.Add("bgra");
            psi.ArgumentList.Add("-");

            process = manager.Start(psi);
            process.ErrorDataReceived += (_, e) =>
            {
                if (FileCaptureService.IsExpectedRealtimeResetWarning(e.Data))
                {
                    Interlocked.Exchange(ref sawResetWarning, 1);
                }
            };
            process.BeginErrorReadLine();

            Stream stdout = process.StandardOutput.BaseStream;
            var readTask = Task.Run(() =>
            {
                byte[] frame = new byte[width * height * 4];
                for (int i = 0; i < warmupFrames; i++)
                {
                    stdout.ReadExactly(frame);
                }

                long started = Stopwatch.GetTimestamp();
                MainWindow.StallDecoderForSmoke(process, 300);
                int framesRead = 0;
                for (; framesRead < measuredFrames; framesRead++)
                {
                    stdout.ReadExactly(frame);
                }

                return (framesRead, Stopwatch.GetElapsedTime(started).TotalSeconds);
            });

            if (!readTask.Wait(TimeSpan.FromSeconds(5)))
            {
                return (false, 0, 5, Volatile.Read(ref sawResetWarning) != 0);
            }

            var result = readTask.GetAwaiter().GetResult();
            bool resetObserved = Volatile.Read(ref sawResetWarning) != 0;
            // The 300 ms video-only stall belongs inside the original 400 ms
            // movie interval. Rebasing would permanently add the stall to it.
            bool ok = result.framesRead == measuredFrames &&
                      result.TotalSeconds is >= 0.3 and <= 0.65 &&
                      !resetObserved;
            return (ok, result.framesRead, result.TotalSeconds, resetObserved);
        }
        catch (Exception ex)
        {
            Logger.Warn($"Realtime stall catch-up smoke failed: {ex.Message}");
            return (false, 0, 0, Volatile.Read(ref sawResetWarning) != 0);
        }
        finally
        {
            manager.TerminateAndDispose(process, TimeSpan.FromSeconds(2));
        }
    }

    private static int RunAutoClipSmokeTest(string? smokeVideoPath)
    {
        if (string.IsNullOrWhiteSpace(smokeVideoPath))
        {
            throw new ArgumentException("autoclip requires a video path as the third argument or LIFEVIZ_SMOKE_VIDEO.");
        }

        Logger.Info("Running AutoClip scheduler smoke test.");
        const string directScaleFilter = "scale=160:90";
        const string expectedLiveFilter =
            "fps='if(gt(source_fps,0),min(source_fps,30),30)',scale=160:90";
        const string pacedFilterSuffix = "format=bgra,realtime=limit=86400";
        bool realtimeInputSelectionOk =
            !FileCaptureService.ShouldUseInputRealtimeForVideo(
                offlineRender: false,
                paceLiveOutput: true) &&
            FileCaptureService.ShouldUseInputRealtimeForVideo(
                offlineRender: false,
                paceLiveOutput: false) &&
            !FileCaptureService.ShouldUseInputRealtimeForVideo(
                offlineRender: true,
                paceLiveOutput: false) &&
            !FileCaptureService.ShouldUseInputRealtimeForVideo(
                offlineRender: true,
                paceLiveOutput: true);
        string ordinaryLiveFilter = FileCaptureService.BuildVideoOutputFilterPlan(
            offlineRender: false,
            decodeFps: 30,
            directScaleFilter,
            paceLiveOutput: true,
            sourceFrameRate: 30);
        string ordinaryOfflineFilter = FileCaptureService.BuildVideoOutputFilterPlan(
            offlineRender: true,
            decodeFps: 30,
            directScaleFilter);
        string unpacedLiveFilter = FileCaptureService.BuildVideoOutputFilterPlan(
            offlineRender: false,
            decodeFps: 30,
            directScaleFilter,
            paceLiveOutput: false,
            sourceFrameRate: 30);
        string pacedOfflineFilter = FileCaptureService.BuildVideoOutputFilterPlan(
            offlineRender: true,
            decodeFps: 30,
            directScaleFilter,
            paceLiveOutput: true,
            sourceFrameRate: 30);
        string lowFpsLiveFilter = FileCaptureService.BuildVideoOutputFilterPlan(
            offlineRender: false,
            decodeFps: 30,
            directScaleFilter,
            paceLiveOutput: true,
            sourceFrameRate: 2);
        const string representativeProbe =
            "  Stream #0:0: Video: vp9 (Profile 0), yuv420p(tv), 426x240, 30 fps\r\n";
        bool pacedFilterPlansOk =
            string.Equals(ordinaryLiveFilter, $"{expectedLiveFilter},{pacedFilterSuffix}", StringComparison.Ordinal) &&
            string.Equals(ordinaryOfflineFilter, $"{directScaleFilter},fps=30", StringComparison.Ordinal) &&
            string.Equals(pacedOfflineFilter, ordinaryOfflineFilter, StringComparison.Ordinal) &&
            string.Equals(unpacedLiveFilter, expectedLiveFilter, StringComparison.Ordinal) &&
            lowFpsLiveFilter.EndsWith("," + pacedFilterSuffix, StringComparison.Ordinal) &&
            string.Equals(
                FileCaptureService.BuildLiveAudioOutputFilter(),
                "aresample=48000:async=1:first_pts=0,asetnsamples=n=1024:p=1",
                StringComparison.Ordinal) &&
            Math.Abs(FileCaptureService.ParseVideoFrameRateForSmoke(representativeProbe) - 30) < 0.001 &&
            FileCaptureService.IsExpectedRealtimeResetWarning(
                "[Parsed_realtime_3 @ 000001] time discontinuity detected: -150000 us, resetting") &&
            FileCaptureService.IsExpectedRealtimeResetWarning(
                "[Parsed_arealtime_0 @ 000001] time discontinuity detected: -150000 us, resetting") &&
            !FileCaptureService.IsExpectedRealtimeResetWarning("Invalid data found when processing input");

        using var capture = new FileCaptureService();
        if (!capture.TryCreateAutoClip(
                new[] { smokeVideoPath },
                minClipSeconds: 0.6,
                maxClipSeconds: 0.6,
                minDelaySeconds: 0.1,
                maxDelaySeconds: 0.1,
                out var autoClip,
                out string? error))
        {
            throw new InvalidOperationException(error ?? "AutoClip could not be created.");
        }

        var session = autoClip ?? throw new InvalidOperationException("AutoClip session was not returned.");
        using (session)
        {
            session.SetAudioMaster(true, 1.0);
            session.SetAudioVolume(1.0);
            session.SetAudioEnabled(true);
            session.SetOfflineRenderMode(true, 30);
            bool sawClipFrame = false;
            bool sawDelay = false;
            bool delayWasTransparent = true;
            bool clipAudioReceived = false;
            bool delayAudioSilent = true;
            bool sawFadeStart = false;
            bool sawFadePeak = false;
            bool sawFadeOut = false;
            var audioSamples = new float[1600];
            for (int frameIndex = 0; frameIndex < 30; frameIndex++)
            {
                Array.Clear(audioSamples);
                bool mixedAudio = session.MixOfflineAudioFrame(audioSamples);
                FileCaptureService.FileCaptureFrame? frame = session.CaptureFrame(160, 90, FitMode.Fill, includeSource: false);
                if (session.IsDelaying)
                {
                    sawDelay = true;
                    delayWasTransparent &= !frame.HasValue;
                    delayAudioSilent &= !mixedAudio && audioSamples.All(sample => Math.Abs(sample) < 0.000001f);
                }
                else
                {
                    sawClipFrame |= frame.HasValue;
                    clipAudioReceived |= mixedAudio && audioSamples.Any(sample => Math.Abs(sample) > 0.000001f);
                    // At 30 fps, a 100 ms phase can jump directly from the
                    // fade-out shoulder into Delay. Use a long-enough phase and
                    // envelope that the rising edge, peak, and falling edge are
                    // all sampled deterministically.
                    double fadeOpacity = session.GetVisualOpacity(0.12);
                    sawFadeStart |= fadeOpacity <= 0.1;
                    sawFadePeak |= fadeOpacity >= 0.7;
                    sawFadeOut |= sawFadePeak && fadeOpacity < 0.7;
                }
            }

            bool overrideResolutionOk = MainWindow.RunAutoClipVideoOverrideResolutionSmoke(session, smokeVideoPath);
            bool alphaDecoderOk = FileCaptureService.RunWebmAlphaDecoderResolutionSmoke();

            var editorSource = new LayerEditorSource
            {
                Id = Guid.NewGuid(),
                Kind = LayerEditorSourceKind.AutoClip,
                DisplayName = "AutoClip",
                AutoClipMinClipSeconds = 1.25,
                AutoClipMaxClipSeconds = 3.5,
                AutoClipMinDelaySeconds = 0.75,
                AutoClipMaxDelaySeconds = 2.25,
                AutoClipFadeSeconds = 1.25,
                AutoClipLoopSelectedFile = true,
                BlendMode = "Normal",
                KeyEnabled = true,
                KeyColorHex = "#00FF00",
                KeyTolerance = 0.25
            };
            editorSource.AutoClipVideoPaths.Add(smokeVideoPath);
            editorSource.AutoClipVideoOverrides.Add(new LayerEditorAutoClipVideoOverride
            {
                FilePath = smokeVideoPath,
                BlendMode = "Normal",
                KeyMode = "Enabled",
                KeyColorHex = "#0CED07",
                KeyTolerance = 0.7
            });
            var roundTrip = LayerConfigFile.FromEditorSources(
                    new[] { editorSource },
                    Array.Empty<LayerEditorSimulationLayer>(),
                    new LayerEditorProjectSettings())
                .ToEditorSources()
                .FirstOrDefault(source => source.Kind == LayerEditorSourceKind.AutoClip);
            bool persistenceOk = roundTrip != null &&
                                 roundTrip.AutoClipVideoPaths.Count == 1 &&
                                 Math.Abs(roundTrip.AutoClipMinClipSeconds - 1.25) < 0.0001 &&
                                 Math.Abs(roundTrip.AutoClipMaxClipSeconds - 3.5) < 0.0001 &&
                                 Math.Abs(roundTrip.AutoClipMinDelaySeconds - 0.75) < 0.0001 &&
                                 Math.Abs(roundTrip.AutoClipMaxDelaySeconds - 2.25) < 0.0001 &&
                                 Math.Abs(roundTrip.AutoClipFadeSeconds - 1.25) < 0.0001 &&
                                 roundTrip.AutoClipLoopSelectedFile &&
                                 string.Equals(roundTrip.BlendMode, "Normal", StringComparison.OrdinalIgnoreCase) &&
                                 roundTrip.KeyEnabled &&
                                 string.Equals(roundTrip.KeyColorHex, "#00FF00", StringComparison.OrdinalIgnoreCase) &&
                                 Math.Abs(roundTrip.KeyTolerance - 0.25) < 0.0001 &&
                                 roundTrip.AutoClipVideoOverrides.Count == 1 &&
                                 string.Equals(roundTrip.AutoClipVideoOverrides[0].BlendMode, "Normal", StringComparison.OrdinalIgnoreCase) &&
                                 string.Equals(roundTrip.AutoClipVideoOverrides[0].KeyMode, "Enabled", StringComparison.OrdinalIgnoreCase) &&
                                 string.Equals(roundTrip.AutoClipVideoOverrides[0].KeyColorHex, "#0CED07", StringComparison.OrdinalIgnoreCase) &&
                                 Math.Abs(roundTrip.AutoClipVideoOverrides[0].KeyTolerance - 0.7) < 0.0001;
            var fittedWindow = FileCaptureService.AutoClipSession.FitClipWindowToSource(10, 3, 1);
            var oversizedWindow = FileCaptureService.AutoClipSession.FitClipWindowToSource(10, 30, 0.5);
            var loopingWindow = FileCaptureService.AutoClipSession.SelectClipWindow(10, 30, 0.75, loopSelectedFile: true);
            var handoffWindow = FileCaptureService.AutoClipSession.SelectClipWindow(
                10,
                3,
                1,
                loopSelectedFile: false,
                trailingContinuationSeconds: 1.0);
            var shortHandoffWindow = FileCaptureService.AutoClipSession.SelectClipWindow(
                0.6,
                2,
                1,
                loopSelectedFile: false,
                trailingContinuationSeconds: 1.0);
            var nonLoopingDecoderPlan = FileCaptureService.AutoClipSession.GetDecoderPlan(
                loopSelectedFile: false,
                clipSeconds: 10,
                elapsedSeconds: 2);
            var loopingDecoderPlan = FileCaptureService.AutoClipSession.GetDecoderPlan(
                loopSelectedFile: true,
                clipSeconds: 10,
                elapsedSeconds: 2);
            var seamlessHandoffDecoderPlan = FileCaptureService.AutoClipSession.GetDecoderPlan(
                loopSelectedFile: false,
                clipSeconds: 10,
                elapsedSeconds: 2,
                allowSeamlessHandoff: true);
            bool clipWindowsFit = fittedWindow.StartSeconds + fittedWindow.ClipSeconds <= 9.8 + 0.0001 &&
                                  oversizedWindow.StartSeconds + oversizedWindow.ClipSeconds <= 9.8 + 0.0001 &&
                                  oversizedWindow.ClipSeconds < 10 &&
                                  Math.Abs(loopingWindow.StartSeconds) < 0.0001 &&
                                  Math.Abs(loopingWindow.ClipSeconds - 30) < 0.0001 &&
                                  // The continuation tail is additive to the ordinary
                                  // 2% endpoint guard: 10 - 1.0 - 0.2 = 8.8.
                                  handoffWindow.StartSeconds + handoffWindow.ClipSeconds <= 8.8 + 0.0001 &&
                                  // Very short sources cap continuation at 20% while
                                  // preserving the separate endpoint guard:
                                  // 0.6 - 0.12 - 0.012 = 0.468.
                                  shortHandoffWindow.StartSeconds + shortHandoffWindow.ClipSeconds <= 0.468 + 0.0001 &&
                                  shortHandoffWindow.ClipSeconds >= 0.467;
            bool decoderPlansBounded = !nonLoopingDecoderPlan.LoopPlayback &&
                                       loopingDecoderPlan.LoopPlayback &&
                                       nonLoopingDecoderPlan.MaxDecodeDurationSeconds > 8 &&
                                       nonLoopingDecoderPlan.MaxDecodeDurationSeconds <= 8.11 &&
                                       loopingDecoderPlan.MaxDecodeDurationSeconds > 8 &&
                                       loopingDecoderPlan.MaxDecodeDurationSeconds <= 8.11 &&
                                       !seamlessHandoffDecoderPlan.LoopPlayback &&
                                       seamlessHandoffDecoderPlan.MaxDecodeDurationSeconds > 18 &&
                                       seamlessHandoffDecoderPlan.MaxDecodeDurationSeconds <= 18.11;

            session.SetOfflineRenderMode(false, 0);
            session.UpdateSettings(new[] { smokeVideoPath }, 1.2, 1.2, 0, 0);
            session.ResetSequence();
            session.SetPlaybackPaused(false);

            // The first tick queues the already-cached probe and the second promotes
            // it and starts the worker. Do not consume again during the startup pause:
            // even if the worker has a raw frame queued, AutoClip has not published
            // that frame to the UI and its playback clock must remain at the clip base.
            FileCaptureService.FileCaptureFrame? preparationTickFrame = session.CaptureFrame(
                160,
                90,
                FitMode.Fill,
                includeSource: false);
            FileCaptureService.FileCaptureFrame? workerStartTickFrame = session.CaptureFrame(
                160,
                90,
                FitMode.Fill,
                includeSource: false);
            double? startupClockAdvanceAtWorkerStart = session.GetCurrentPlaybackClockAdvanceForSmoke();
            Thread.Sleep(300);
            double? startupClockAdvanceBeforePublication = session.GetCurrentPlaybackClockAdvanceForSmoke();
            bool startupClockHeld =
                !preparationTickFrame.HasValue &&
                !workerStartTickFrame.HasValue &&
                startupClockAdvanceAtWorkerStart.HasValue &&
                startupClockAdvanceBeforePublication.HasValue &&
                Math.Abs(startupClockAdvanceAtWorkerStart.Value) < 0.1 &&
                Math.Abs(startupClockAdvanceBeforePublication.Value) < 0.1;

            // Match the production 10-second startup allowance plus polling
            // overhead; sparse-keyframe alpha VP9 seeks can legitimately exceed
            // three seconds on a busy machine.
            const int startupPollAttempts = 440;
            FileCaptureService.FileCaptureFrame? livePhaseFrame = null;
            for (int attempt = 0; attempt < startupPollAttempts && !livePhaseFrame.HasValue; attempt++)
            {
                livePhaseFrame = session.CaptureFrame(160, 90, FitMode.Fill, includeSource: false);
                if (!livePhaseFrame.HasValue)
                {
                    Thread.Sleep(25);
                }
            }

            bool liveVisiblePhaseArmed = livePhaseFrame.HasValue &&
                                         !session.IsDelaying &&
                                         session.GetVisualOpacity(0) > 0.99;
            Thread.Sleep(120);
            double? activatedClockAdvance = session.GetCurrentPlaybackClockAdvanceForSmoke();
            bool activationClockReleased = activatedClockAdvance.HasValue &&
                                           activatedClockAdvance.Value >= 0.07;

            string? activePathBeforePause = session.CurrentPath;
            long frameTokenBeforePause = livePhaseFrame?.FrameToken ?? 0;
            double? phaseRemainingBeforePause = session.GetCurrentPhaseRemainingForSmoke();
            session.SetPlaybackPaused(true);
            double pausedTimelineBefore = session.GetTimelineSecondsForSmoke();
            Thread.Sleep(750);
            FileCaptureService.FileCaptureFrame? pausedFrame = session.CaptureFrame(160, 90, FitMode.Fill, includeSource: false);
            double pausedTimelineAfter = session.GetTimelineSecondsForSmoke();
            bool activePausedScheduleHeld = livePhaseFrame.HasValue &&
                                            pausedFrame.HasValue &&
                                            !session.IsDelaying &&
                                            string.Equals(activePathBeforePause, session.CurrentPath, StringComparison.OrdinalIgnoreCase) &&
                                            Math.Abs(pausedTimelineAfter - pausedTimelineBefore) < 0.01;
            session.SetPlaybackPaused(false);
            Thread.Sleep(150);
            double? resumeClockBeforePublication = session.GetCurrentPlaybackClockAdvanceForSmoke();
            bool resumeClockHeld = resumeClockBeforePublication.HasValue &&
                                   resumeClockBeforePublication.Value < 0.1;
            // Interrupt the cold resumed decoder before publishing its first fresh
            // frame, then resume again. The discarded generation's warm-up must be
            // accumulated rather than silently shortening the clip/fade window.
            session.SetPlaybackPaused(true);
            double repeatedPauseTimelineBefore = session.GetTimelineSecondsForSmoke();
            Thread.Sleep(150);
            double repeatedPauseTimelineAfter = session.GetTimelineSecondsForSmoke();
            session.SetPlaybackPaused(false);
            Thread.Sleep(150);
            double? repeatedResumeClockBeforePublication = session.GetCurrentPlaybackClockAdvanceForSmoke();
            bool repeatedResumeHeld = repeatedResumeClockBeforePublication.HasValue &&
                                      repeatedResumeClockBeforePublication.Value < 0.1 &&
                                      Math.Abs(repeatedPauseTimelineAfter - repeatedPauseTimelineBefore) < 0.01;
            FileCaptureService.FileCaptureFrame? resumedFreshFrame = null;
            for (int attempt = 0; attempt < startupPollAttempts && !resumedFreshFrame.HasValue; attempt++)
            {
                FileCaptureService.FileCaptureFrame? candidate = session.CaptureFrame(
                    160,
                    90,
                    FitMode.Fill,
                    includeSource: false);
                if (candidate.HasValue && candidate.Value.FrameToken > frameTokenBeforePause)
                {
                    resumedFreshFrame = candidate;
                    break;
                }

                Thread.Sleep(25);
            }

            double? phaseRemainingAfterResume = session.GetCurrentPhaseRemainingForSmoke();
            bool repeatedWarmupPreserved = phaseRemainingBeforePause.HasValue &&
                                           phaseRemainingAfterResume.HasValue &&
                                           phaseRemainingAfterResume.Value >=
                                               phaseRemainingBeforePause.Value - 0.2;
            Thread.Sleep(120);
            double? resumedClockAdvance = session.GetCurrentPlaybackClockAdvanceForSmoke();
            bool freshResumeActivated = resumedFreshFrame.HasValue &&
                                        resumedClockAdvance.HasValue &&
                                        resumedClockAdvance.Value >= 0.07 &&
                                        !session.IsDelaying &&
                                        string.Equals(activePathBeforePause, session.CurrentPath, StringComparison.OrdinalIgnoreCase);
            long frameTokenBeforePerformanceRestart = resumedFreshFrame?.FrameToken ?? frameTokenBeforePause;
            double? phaseRemainingBeforePerformanceRestart = session.GetCurrentPhaseRemainingForSmoke();
            session.SetPerformanceSettings(
                lowContentionMode: true,
                decoderThreadLimit: 1,
                videoDecodeFpsLimit: 30);
            Thread.Sleep(150);
            double? performanceRestartClockBeforePublication = session.GetCurrentPlaybackClockAdvanceForSmoke();
            bool performanceRestartClockHeld = performanceRestartClockBeforePublication.HasValue &&
                                               performanceRestartClockBeforePublication.Value < 0.1;
            FileCaptureService.FileCaptureFrame? performanceRestartFreshFrame = null;
            for (int attempt = 0; attempt < startupPollAttempts && !performanceRestartFreshFrame.HasValue; attempt++)
            {
                FileCaptureService.FileCaptureFrame? candidate = session.CaptureFrame(
                    160,
                    90,
                    FitMode.Fill,
                    includeSource: false);
                if (candidate.HasValue && candidate.Value.FrameToken > frameTokenBeforePerformanceRestart)
                {
                    performanceRestartFreshFrame = candidate;
                    break;
                }

                Thread.Sleep(25);
            }

            double? phaseRemainingAfterPerformanceRestart = session.GetCurrentPhaseRemainingForSmoke();
            bool performanceRestartPhasePreserved = phaseRemainingBeforePerformanceRestart.HasValue &&
                                                    phaseRemainingAfterPerformanceRestart.HasValue &&
                                                    phaseRemainingAfterPerformanceRestart.Value >=
                                                        phaseRemainingBeforePerformanceRestart.Value - 0.2;
            Thread.Sleep(120);
            double? performanceRestartClockAdvance = session.GetCurrentPlaybackClockAdvanceForSmoke();
            bool performanceRestartActivated = performanceRestartFreshFrame.HasValue &&
                                               performanceRestartClockAdvance.HasValue &&
                                               performanceRestartClockAdvance.Value >= 0.07 &&
                                               performanceRestartPhasePreserved;
            bool zeroFadePreparingContinuous = session.GetVisualOpacity(0) > 0.99;

            // Exercise a real zero-delay boundary. Hold promotion of the selected
            // successor for 100 ms after the outgoing session is moved into its
            // one-decoder handoff slot. The old implementation returned the same
            // retained frame for this entire window; the bounded-overlap contract
            // requires fresh outgoing publication timestamps until the incoming
            // decoder produces its first fresh token.
            session.SetAudioEnabled(false);
            session.SetPerformanceSettings(
                lowContentionMode: false,
                decoderThreadLimit: 2,
                videoDecodeFpsLimit: 30);
            session.UpdateSettings(new[] { smokeVideoPath }, 2.0, 2.0, 0, 0);
            session.ResetSequence();
            bool preHandoffDisposalDrained = MediaDisposalQueue.Drain(TimeSpan.FromSeconds(5));
            int[] trackedProcessBaseline = FfmpegProcessManager.Shared.GetTrackedProcessIdsForSmokeTest();
            int CountNewTrackedProcesses() => FfmpegProcessManager.Shared
                .GetTrackedProcessIdsForSmokeTest()
                .Except(trackedProcessBaseline)
                .Count();
            session.ForceNextClipRandomUnitForSmoke(1.0);
            FileCaptureService.FileCaptureFrame? handoffPrimeFrame = null;
            for (int attempt = 0; attempt < startupPollAttempts && !handoffPrimeFrame.HasValue; attempt++)
            {
                handoffPrimeFrame = session.CaptureFrame(160, 90, FitMode.Fill, includeSource: false);
                if (!handoffPrimeFrame.HasValue)
                {
                    Thread.Sleep(25);
                }
            }

            int handoffCompletionBaseline = session.GetHandoffCompletionCountForSmoke();
            session.DelayNextHandoffPromotionForSmoke(100);
            bool sawBoundedHandoff = false;
            bool handoffStayedVisible = handoffPrimeFrame.HasValue;
            int distinctOutgoingPublications = 0;
            int peakOwnedVideoSessions = session.GetOwnedVideoSessionCountForSmoke();
            int peakTrackedHandoffProcesses = Math.Max(
                0,
                CountNewTrackedProcesses());
            long lastOutgoingPublishTimestamp = 0;
            long lastOutgoingPublicationWallTimestamp = 0;
            double maxOutgoingPublicationStaleSeconds = 0;
            FileCaptureService.FileCaptureFrame? activatedSuccessorFrame = null;
            const int requiredConsecutiveHandoffs = 3;
            for (int attempt = 0; attempt < startupPollAttempts * requiredConsecutiveHandoffs; attempt++)
            {
                FileCaptureService.FileCaptureFrame? candidate = session.CaptureFrame(
                    160,
                    90,
                    FitMode.Fill,
                    includeSource: false);
                peakOwnedVideoSessions = Math.Max(
                    peakOwnedVideoSessions,
                    session.GetOwnedVideoSessionCountForSmoke());
                peakTrackedHandoffProcesses = Math.Max(
                    peakTrackedHandoffProcesses,
                    Math.Max(
                        0,
                        CountNewTrackedProcesses()));

                if (session.IsHandoffActiveForSmoke())
                {
                    if (!sawBoundedHandoff)
                    {
                        int ownedBeforeEdit = session.GetOwnedVideoSessionCountForSmoke();
                        string? visibleBeforeEdit = session.CurrentFramePath;
                        session.UpdateSettings(new[] { smokeVideoPath }, 2.1, 2.1, 0, 0);
                        session.SetPlaybackOptions(true, true, false);
                        session.SetPlaybackOptions(false, false, false);
                        if (!session.IsHandoffActiveForSmoke() || session.GetOwnedVideoSessionCountForSmoke() != ownedBeforeEdit ||
                            session.CurrentFramePath != visibleBeforeEdit)
                            throw new InvalidOperationException("AutoClip edit interrupted the live decoder handoff.");
                    }
                    sawBoundedHandoff = true;
                    handoffStayedVisible &= candidate.HasValue && session.GetVisualOpacity(0) > 0.99;
                    if (candidate.HasValue &&
                        candidate.Value.FramePublishTimestamp != 0 &&
                        candidate.Value.FramePublishTimestamp != lastOutgoingPublishTimestamp)
                    {
                        lastOutgoingPublishTimestamp = candidate.Value.FramePublishTimestamp;
                        lastOutgoingPublicationWallTimestamp = Stopwatch.GetTimestamp();
                        distinctOutgoingPublications++;
                    }
                    else
                    {
                        if (lastOutgoingPublicationWallTimestamp == 0)
                        {
                            lastOutgoingPublicationWallTimestamp = Stopwatch.GetTimestamp();
                        }
                        maxOutgoingPublicationStaleSeconds = Math.Max(
                            maxOutgoingPublicationStaleSeconds,
                            Stopwatch.GetElapsedTime(lastOutgoingPublicationWallTimestamp).TotalSeconds);
                    }
                }
                else if (sawBoundedHandoff &&
                         session.GetHandoffCompletionCountForSmoke() > handoffCompletionBaseline)
                {
                    activatedSuccessorFrame ??= candidate;
                    if (session.GetHandoffCompletionCountForSmoke() >=
                        handoffCompletionBaseline + requiredConsecutiveHandoffs)
                    {
                        break;
                    }
                }

                Thread.Sleep(25);
            }

            bool outgoingProcessRetired = MediaDisposalQueue.Drain(TimeSpan.FromSeconds(5)) &&
                                          CountNewTrackedProcesses() <= 1;
            int completedHandoffs = session.GetHandoffCompletionCountForSmoke() -
                                    handoffCompletionBaseline;
            bool movingHandoffCompleted = sawBoundedHandoff &&
                                          handoffStayedVisible &&
                                          distinctOutgoingPublications >= 3 &&
                                          maxOutgoingPublicationStaleSeconds <= 0.3 &&
                                          activatedSuccessorFrame.HasValue &&
                                          completedHandoffs >= requiredConsecutiveHandoffs &&
                                          !session.IsHandoffActiveForSmoke() &&
                                          peakOwnedVideoSessions == 2 &&
                                          session.GetOwnedVideoSessionCountForSmoke() == 1 &&
                                          preHandoffDisposalDrained &&
                                          peakTrackedHandoffProcesses <= 2 &&
                                          outgoingProcessRetired;

            session.UpdateSettings(Array.Empty<string>(), 1, 1, 0, 0);
            bool finalHandoffDisposalDrained = MediaDisposalQueue.Drain(TimeSpan.FromSeconds(5));
            bool emptyIsTransparent = !session.CaptureFrame(160, 90, FitMode.Fill, includeSource: false).HasValue &&
                                      session.IsEmpty &&
                                      session.GetOwnedVideoSessionCountForSmoke() == 0 &&
                                      finalHandoffDisposalDrained &&
                                      CountNewTrackedProcesses() == 0;
            // AutoClip accepts silent video files, so clip audio is observational in
            // this scheduler smoke. The dedicated video-audio smoke owns the positive
            // audio-decode assertion; this target still verifies delay phases stay silent.
            bool ok = sawClipFrame && sawDelay && delayWasTransparent && delayAudioSilent &&
                      sawFadeStart && sawFadePeak && sawFadeOut && emptyIsTransparent && persistenceOk && clipWindowsFit &&
                      decoderPlansBounded && realtimeInputSelectionOk && pacedFilterPlansOk && startupClockHeld &&
                      liveVisiblePhaseArmed && activationClockReleased && activePausedScheduleHeld && resumeClockHeld &&
                      repeatedResumeHeld && repeatedWarmupPreserved && freshResumeActivated &&
                      performanceRestartClockHeld && performanceRestartActivated &&
                      zeroFadePreparingContinuous && movingHandoffCompleted && overrideResolutionOk &&
                      alphaDecoderOk;
            Logger.Info($"AutoClip smoke: sawClipFrame={sawClipFrame}, sawDelay={sawDelay}, " +
                        $"delayTransparent={delayWasTransparent}, clipAudio={clipAudioReceived}, delayAudioSilent={delayAudioSilent}, " +
                        $"fadeStart={sawFadeStart}, fadePeak={sawFadePeak}, fadeOut={sawFadeOut}, " +
                        $"emptyTransparent={emptyIsTransparent}, " +
                        $"persistence={persistenceOk}, clipWindowsFit={clipWindowsFit}, " +
                        $"decoderPlansBounded={decoderPlansBounded}, realtimeInputSelection={realtimeInputSelectionOk}, " +
                        $"pacedFilterPlans={pacedFilterPlansOk}, startupClockHeld={startupClockHeld}, " +
                        $"clockAtStart={startupClockAdvanceAtWorkerStart?.ToString("F3") ?? "<null>"}s, " +
                        $"clockBeforePublication={startupClockAdvanceBeforePublication?.ToString("F3") ?? "<null>"}s, " +
                        $"liveVisiblePhaseArmed={liveVisiblePhaseArmed}, activationClockReleased={activationClockReleased}, " +
                        $"activatedClock={activatedClockAdvance?.ToString("F3") ?? "<null>"}s, " +
                        $"activePausedScheduleHeld={activePausedScheduleHeld}, resumeClockHeld={resumeClockHeld}, " +
                        $"resumeClockBeforePublication={resumeClockBeforePublication?.ToString("F3") ?? "<null>"}s, " +
                        $"repeatedResumeHeld={repeatedResumeHeld}, " +
                        $"repeatedResumeClock={repeatedResumeClockBeforePublication?.ToString("F3") ?? "<null>"}s, " +
                        $"repeatedWarmupPreserved={repeatedWarmupPreserved}, " +
                        $"phaseRemainingBeforePause={phaseRemainingBeforePause?.ToString("F3") ?? "<null>"}s, " +
                        $"phaseRemainingAfterResume={phaseRemainingAfterResume?.ToString("F3") ?? "<null>"}s, " +
                        $"freshResumeActivated={freshResumeActivated}, resumedClock={resumedClockAdvance?.ToString("F3") ?? "<null>"}s, " +
                        $"performanceRestartClockHeld={performanceRestartClockHeld}, " +
                        $"performanceRestartClockBeforePublication={performanceRestartClockBeforePublication?.ToString("F3") ?? "<null>"}s, " +
                        $"performanceRestartActivated={performanceRestartActivated}, " +
                        $"performanceRestartClock={performanceRestartClockAdvance?.ToString("F3") ?? "<null>"}s, " +
                        $"performanceRestartPhasePreserved={performanceRestartPhasePreserved}, " +
                        $"phaseRemainingBeforePerformanceRestart={phaseRemainingBeforePerformanceRestart?.ToString("F3") ?? "<null>"}s, " +
                        $"phaseRemainingAfterPerformanceRestart={phaseRemainingAfterPerformanceRestart?.ToString("F3") ?? "<null>"}s, " +
                        $"zeroFadePreparingContinuous={zeroFadePreparingContinuous}, " +
                        $"movingHandoffCompleted={movingHandoffCompleted}, sawBoundedHandoff={sawBoundedHandoff}, " +
                        $"handoffStayedVisible={handoffStayedVisible}, outgoingPublications={distinctOutgoingPublications}, " +
                        $"maxOutgoingStale={maxOutgoingPublicationStaleSeconds:F3}s, " +
                        $"completedHandoffs={completedHandoffs}, " +
                        $"peakOwnedVideoSessions={peakOwnedVideoSessions}, peakTrackedHandoffProcesses={peakTrackedHandoffProcesses}, " +
                        $"outgoingProcessRetired={outgoingProcessRetired}, " +
                        $"ordinaryLiveFilter={ordinaryLiveFilter}, unpacedLiveFilter={unpacedLiveFilter}, " +
                        $"overrides={overrideResolutionOk}, alphaDecoder={alphaDecoderOk}, ok={ok}.");
            return ok ? 0 : 1;
        }
    }

    private static int RunFfmpegBundleSmokeTest()
    {
        string? originalPath = Environment.GetEnvironmentVariable("PATH");
        try
        {
            // Reproduce an account with no discoverable system FFmpeg, before
            // the process manager's lazy executable resolution runs.
            Environment.SetEnvironmentVariable("PATH", string.Empty);
            string expected = Path.Combine(AppContext.BaseDirectory, "ffmpeg", "ffmpeg.exe");
            string resolved = FfmpegProcessManager.ResolveFfmpegExecutable();
            if (!File.Exists(expected) ||
                !string.Equals(expected, resolved, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException($"Expected bundled FFmpeg at {expected}; resolved {resolved}.");
            }

            Logger.Info($"Testing bundled FFmpeg with PATH cleared: {resolved}");
            // Real encode/decode round trips plus process cleanup, not just -version.
            return RunOfflineRecordingSmokeTest() == 0 && RunFfmpegLifecycleSmokeTest() == 0 ? 0 : 1;
        }
        finally
        {
            Environment.SetEnvironmentVariable("PATH", originalPath);
        }
    }

    private static int RunFfmpegLifecycleSmokeTest()
    {
        Logger.Info("Running FFmpeg lifecycle smoke test.");
        int[] sharedProcessIdsBefore = FfmpegProcessManager.Shared.GetTrackedProcessIdsForSmokeTest();

        bool explicitJobAvailable;
        bool explicitTracked;
        bool explicitTerminationReturned;
        bool explicitProcessExited;
        bool explicitUntracked;
        bool explicitSafeWorkingDirectory;
        using (var manager = FfmpegProcessManager.CreateIsolatedForSmokeTest())
        {
            explicitJobAvailable = manager.UsesKillOnCloseJob;
            Process process = StartLongRunningFfmpegForLifecycleSmoke(manager, out explicitSafeWorkingDirectory);
            int processId = process.Id;
            explicitTracked = manager.GetTrackedProcessIdsForSmokeTest().Contains(processId);
            explicitTerminationReturned = manager.TerminateAndDispose(process, TimeSpan.FromSeconds(3));
            explicitProcessExited = WaitForProcessExit(processId, TimeSpan.FromSeconds(2));
            explicitUntracked = manager.TrackedProcessCount == 0;
        }

        bool disposalJobAvailable;
        bool disposalTracked;
        bool disposalProcessExited;
        bool disposalUntracked;
        bool disposalSafeWorkingDirectory;
        var disposalManager = FfmpegProcessManager.CreateIsolatedForSmokeTest();
        try
        {
            disposalJobAvailable = disposalManager.UsesKillOnCloseJob;
            Process process = StartLongRunningFfmpegForLifecycleSmoke(disposalManager, out disposalSafeWorkingDirectory);
            int processId = process.Id;
            disposalTracked = disposalManager.GetTrackedProcessIdsForSmokeTest().Contains(processId);

            // Dispose the isolated owner while its child is still running. This
            // exercises shutdown plus Job Object kill-on-close without touching
            // the application-wide manager.
            disposalManager.Dispose();
            disposalProcessExited = WaitForProcessExit(processId, TimeSpan.FromSeconds(2));
            disposalUntracked = disposalManager.TrackedProcessCount == 0;
        }
        finally
        {
            disposalManager.Dispose();
        }

        var recordingAbort = RunRecordingAbortLifecycleSmoke(sharedProcessIdsBefore);
        int[] sharedProcessIdsAfter = FfmpegProcessManager.Shared.GetTrackedProcessIdsForSmokeTest();
        bool sharedManagerUntouched = sharedProcessIdsBefore.SequenceEqual(sharedProcessIdsAfter);
        bool jobContainmentAvailable = !OperatingSystem.IsWindows() ||
                                       (explicitJobAvailable && disposalJobAvailable);
        bool ok = jobContainmentAvailable &&
                  explicitTracked &&
                  explicitTerminationReturned &&
                  explicitProcessExited &&
                  explicitUntracked &&
                  explicitSafeWorkingDirectory &&
                  disposalTracked &&
                  disposalProcessExited &&
                  disposalUntracked &&
                  disposalSafeWorkingDirectory &&
                  recordingAbort.FrameQueued &&
                  recordingAbort.ProcessTracked &&
                  recordingAbort.ProcessAliveBeforeAbort &&
                  recordingAbort.AbortWasBounded &&
                  recordingAbort.TrackingRestored &&
                  sharedManagerUntouched;

        Logger.Info(
            $"FFmpeg lifecycle smoke: job={jobContainmentAvailable}, explicitTracked={explicitTracked}, " +
            $"explicitTerminated={explicitTerminationReturned && explicitProcessExited}, " +
            $"explicitUntracked={explicitUntracked}, safeWorkingDirectory={explicitSafeWorkingDirectory && disposalSafeWorkingDirectory}, " +
            $"disposalTracked={disposalTracked}, " +
            $"disposalTerminated={disposalProcessExited}, disposalUntracked={disposalUntracked}, " +
            $"recordingFrameQueued={recordingAbort.FrameQueued}, recordingTracked={recordingAbort.ProcessTracked}, " +
            $"recordingAlive={recordingAbort.ProcessAliveBeforeAbort}, " +
            $"recordingAbortMs={recordingAbort.AbortMilliseconds:0.0}, " +
            $"recordingAbortBounded={recordingAbort.AbortWasBounded}, " +
            $"recordingTrackingRestored={recordingAbort.TrackingRestored}, " +
            $"sharedUntouched={sharedManagerUntouched}, ok={ok}.");
        return ok ? 0 : 1;
    }

    private static (
        bool FrameQueued,
        bool ProcessTracked,
        bool ProcessAliveBeforeAbort,
        bool AbortWasBounded,
        bool TrackingRestored,
        double AbortMilliseconds) RunRecordingAbortLifecycleSmoke(int[] baselineProcessIds)
    {
        const int width = 16;
        const int height = 16;
        const int fps = 1;
        string outputPath = Path.Combine(
            Path.GetTempPath(),
            $"lifeviz-ffmpeg-abort-smoke-{Guid.NewGuid():N}.mkv");
        RecordingSession? session = null;
        bool sessionDisposed = false;

        try
        {
            RecordingSettings settings = RecordingSettings.FromQuality(
                RecordingQuality.Lossless,
                width,
                height,
                fps);
            session = new RecordingSession(outputPath, width, height, fps, settings);

            byte[] frame = ArrayPool<byte>.Shared.Rent(width * height * 4);
            Array.Clear(frame, 0, width * height * 4);
            bool frameQueued = session.TryEnqueue(frame, waitForCapacity: true, failOnSaturation: true);

            bool processTracked = WaitForAdditionalTrackedProcess(
                baselineProcessIds,
                TimeSpan.FromSeconds(3),
                out int processId);
            bool processAliveBeforeAbort = processTracked && IsProcessAlive(processId);

            var abortStopwatch = Stopwatch.StartNew();
            session.Abort();
            session.Dispose();
            sessionDisposed = true;
            abortStopwatch.Stop();

            bool abortWasBounded = abortStopwatch.Elapsed <= TimeSpan.FromSeconds(8);
            bool trackingRestored = WaitForTrackedProcessSnapshot(
                baselineProcessIds,
                TimeSpan.FromSeconds(2));
            return (
                frameQueued,
                processTracked,
                processAliveBeforeAbort,
                abortWasBounded,
                trackingRestored,
                abortStopwatch.Elapsed.TotalMilliseconds);
        }
        finally
        {
            if (!sessionDisposed && session != null)
            {
                try
                {
                    session.Abort();
                    session.Dispose();
                }
                catch
                {
                    // The lifecycle assertions and final process snapshot report
                    // any failed cleanup without hiding the original smoke failure.
                }
            }

            try
            {
                if (File.Exists(outputPath))
                {
                    File.Delete(outputPath);
                }
            }
            catch (Exception ex)
            {
                Logger.Warn($"Could not remove FFmpeg abort smoke output: {ex.Message}");
            }
        }
    }

    private static bool WaitForAdditionalTrackedProcess(
        int[] baselineProcessIds,
        TimeSpan timeout,
        out int processId)
    {
        var baseline = baselineProcessIds.ToHashSet();
        var stopwatch = Stopwatch.StartNew();
        do
        {
            processId = FfmpegProcessManager.Shared
                .GetTrackedProcessIdsForSmokeTest()
                .FirstOrDefault(id => !baseline.Contains(id));
            if (processId > 0)
            {
                return true;
            }

            Thread.Sleep(25);
        }
        while (stopwatch.Elapsed < timeout);

        processId = 0;
        return false;
    }

    private static bool WaitForTrackedProcessSnapshot(int[] expectedProcessIds, TimeSpan timeout)
    {
        var stopwatch = Stopwatch.StartNew();
        do
        {
            if (expectedProcessIds.SequenceEqual(
                    FfmpegProcessManager.Shared.GetTrackedProcessIdsForSmokeTest()))
            {
                return true;
            }

            Thread.Sleep(25);
        }
        while (stopwatch.Elapsed < timeout);

        return false;
    }

    private static bool IsProcessAlive(int processId)
    {
        try
        {
            using Process process = Process.GetProcessById(processId);
            return !process.HasExited;
        }
        catch (ArgumentException)
        {
            return false;
        }
    }

    private static Process StartLongRunningFfmpegForLifecycleSmoke(
        FfmpegProcessManager manager,
        out bool safeWorkingDirectory)
    {
        var startInfo = new ProcessStartInfo
        {
            FileName = "ffmpeg",
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardError = true
        };
        foreach (string argument in new[]
                 {
                     "-hide_banner",
                     "-loglevel", "error",
                     "-nostdin",
                     "-re",
                     "-f", "lavfi",
                     "-i", "color=c=black:s=16x16:r=1",
                     "-f", "null",
                     "-"
                 })
        {
            startInfo.ArgumentList.Add(argument);
        }

        Process process = manager.Start(startInfo);
        safeWorkingDirectory = PathsEqual(startInfo.WorkingDirectory, Path.GetTempPath());
        Thread.Sleep(250);
        if (!process.HasExited)
        {
            return process;
        }

        string error;
        try
        {
            error = process.StandardError.ReadToEnd().Trim();
        }
        catch (Exception ex)
        {
            error = ex.Message;
        }

        manager.TerminateAndDispose(process, TimeSpan.Zero);
        throw new InvalidOperationException(
            $"The FFmpeg lifecycle fixture exited before it could be tested. {error}");
    }

    private static bool PathsEqual(string left, string right)
    {
        try
        {
            return string.Equals(
                Path.TrimEndingDirectorySeparator(Path.GetFullPath(left)),
                Path.TrimEndingDirectorySeparator(Path.GetFullPath(right)),
                OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
        }
        catch
        {
            return false;
        }
    }

    private static bool WaitForProcessExit(int processId, TimeSpan timeout)
    {
        var stopwatch = Stopwatch.StartNew();
        do
        {
            try
            {
                using Process process = Process.GetProcessById(processId);
                if (process.HasExited)
                {
                    return true;
                }
            }
            catch (ArgumentException)
            {
                return true;
            }

            Thread.Sleep(25);
        }
        while (stopwatch.Elapsed < timeout);

        return false;
    }

    private static int RunGpuPresentationSmokeTest()
    {
        Logger.Info("Running GPU presentation smoke test.");
        Exception? failure = null;
        GpuPresentationBackend.ResetSmokeCounters();

        var app = new App();
        app.InitializeComponent();
        app.ShutdownMode = ShutdownMode.OnExplicitShutdown;
        app.DispatcherUnhandledException += (_, args) =>
        {
            failure ??= args.Exception;
            args.Handled = true;
            app.Shutdown(1);
        };

        app.Startup += (_, _) =>
        {
            var window = new MainWindow
            {
                Width = 160,
                Height = 120,
                ShowInTaskbar = false,
                ShowActivated = false,
                WindowStartupLocation = WindowStartupLocation.Manual,
                Left = -10000,
                Top = -10000,
                Opacity = 0.0
            };

            window.Loaded += (_, _) =>
            {
                int attempts = 0;
                var timer = new DispatcherTimer(DispatcherPriority.ApplicationIdle)
                {
                    Interval = TimeSpan.FromMilliseconds(50)
                };
                timer.Tick += (_, _) =>
                {
                    attempts++;

                    if (GpuPresentationBackend.CompositePipelineInitializationCount > 0)
                    {
                        timer.Stop();
                        window.Close();
                        app.Shutdown(0);
                        return;
                    }

                    if (attempts >= 20)
                    {
                        timer.Stop();
                        failure ??= new InvalidOperationException("GPU presentation backend did not initialize its composite pipeline through MainWindow.");
                        window.Close();
                        app.Shutdown(1);
                    }
                };
                timer.Start();
            };

            window.Show();
        };

        int exitCode = app.Run();
        if (failure != null)
        {
            throw new InvalidOperationException("GPU presentation smoke test failed.", failure);
        }

        Logger.Info("GPU presentation smoke test passed.");
        return exitCode;
    }

    private static int RunDimensionChangeSmokeTest()
    {
        Logger.Info("Running dimension change smoke test.");
        Exception? failure = null;

        var app = new App();
        app.InitializeComponent();
        app.ShutdownMode = ShutdownMode.OnExplicitShutdown;
        app.DispatcherUnhandledException += (_, args) =>
        {
            failure ??= args.Exception;
            args.Handled = true;
            app.Shutdown(1);
        };

        app.Startup += (_, _) =>
        {
            var window = new MainWindow
            {
                Width = 160,
                Height = 120,
                ShowInTaskbar = false,
                ShowActivated = false,
                WindowStartupLocation = WindowStartupLocation.Manual,
                Left = -10000,
                Top = -10000,
                Opacity = 0.0
            };

            window.Loaded += (_, _) =>
            {
                window.Dispatcher.BeginInvoke(new Action(() =>
                {
                    window.SetReferenceSimulationLayerLifeModeForSmoke(GameOfLifeEngine.LifeMode.RgbChannels);
                    var directResult = window.RunDimensionChangeSmoke(240, 24);
                    Logger.Info($"Dimension smoke direct result: configuredRows={directResult.configuredRows}, engineRows={directResult.engineRows}, engineColumns={directResult.engineColumns}, surface={directResult.surfaceWidth}x{directResult.surfaceHeight}, layerCount={directResult.layerCount}, allLayerRowsMatch={directResult.allLayerRowsMatch}, allLayerColumnsMatch={directResult.allLayerColumnsMatch}.");
                    if (directResult.configuredRows != 240 ||
                        directResult.engineRows != 240 ||
                        directResult.surfaceHeight != 240 ||
                        !directResult.allLayerRowsMatch ||
                        !directResult.allLayerColumnsMatch)
                    {
                        failure ??= new InvalidOperationException("Direct dimension change did not propagate to all simulation layers and the presentation surface.");
                        app.Shutdown(1);
                        return;
                    }

                    var framerateResult = window.RunProjectFramerateChangeSmoke(24);
                    Logger.Info($"Dimension smoke project FPS result: configuredFps={framerateResult.configuredFps:0.###}, effectiveVideoDecodeFps={framerateResult.effectiveVideoDecodeFps}.");
                    if (Math.Abs(framerateResult.configuredFps - 24) > 0.01 ||
                        framerateResult.effectiveVideoDecodeFps != 24)
                    {
                        failure ??= new InvalidOperationException("Scene Editor framerate change did not propagate to the automatic video decoder cap.");
                        app.Shutdown(1);
                        return;
                    }

                    const string directScale = "scale=426:240";
                    string liveFilter = FileCaptureService.BuildVideoOutputFilterPlan(
                        offlineRender: false,
                        decodeFps: 30,
                        directScale);
                    string offlineFilter = FileCaptureService.BuildVideoOutputFilterPlan(
                        offlineRender: true,
                        decodeFps: 60,
                        directScale);
                    bool decodePlansOk =
                        MainWindow.ResolveEffectiveVideoDecodeFps(0, 30) == 30 &&
                        MainWindow.ResolveEffectiveVideoDecodeFps(0, 60) == 60 &&
                        MainWindow.ResolveEffectiveVideoDecodeFps(0, 144) == 144 &&
                        MainWindow.ResolveEffectiveVideoDecodeFps(15, 60) == 15 &&
                        MainWindow.ResolveEffectiveVideoDecodeFps(30, 15) == 15 &&
                        liveFilter.StartsWith("fps='if(gt(source_fps,0),min(source_fps,30),30)',scale", StringComparison.Ordinal) &&
                        offlineFilter == $"{directScale},fps=60";
                    Logger.Info($"Dimension smoke video decode plans: live={liveFilter}, offline={offlineFilter}, ok={decodePlansOk}.");
                    if (!decodePlansOk)
                    {
                        failure ??= new InvalidOperationException("Automatic live decode cap or live/offline FFmpeg filter ordering regressed.");
                        app.Shutdown(1);
                        return;
                    }

                    var editorLiveResult = window.RunSceneEditorDimensionSmoke(480, liveMode: true);
                    Logger.Info($"Dimension smoke scene editor live result: configuredRows={editorLiveResult.configuredRows}, engineRows={editorLiveResult.engineRows}, engineColumns={editorLiveResult.engineColumns}, surface={editorLiveResult.surfaceWidth}x{editorLiveResult.surfaceHeight}, layerCount={editorLiveResult.layerCount}, allLayerRowsMatch={editorLiveResult.allLayerRowsMatch}, allLayerColumnsMatch={editorLiveResult.allLayerColumnsMatch}.");
                    if (editorLiveResult.configuredRows != 480 ||
                        editorLiveResult.engineRows != 480 ||
                        editorLiveResult.surfaceHeight != 480 ||
                        !editorLiveResult.allLayerRowsMatch ||
                        !editorLiveResult.allLayerColumnsMatch)
                    {
                        failure ??= new InvalidOperationException("Scene Editor live dimension change did not propagate to all simulation layers and the presentation surface.");
                        app.Shutdown(1);
                        return;
                    }

                    var editorApplyResult = window.RunSceneEditorDimensionSmoke(720, liveMode: false);
                    Logger.Info($"Dimension smoke scene editor apply result: configuredRows={editorApplyResult.configuredRows}, engineRows={editorApplyResult.engineRows}, engineColumns={editorApplyResult.engineColumns}, surface={editorApplyResult.surfaceWidth}x{editorApplyResult.surfaceHeight}, layerCount={editorApplyResult.layerCount}, allLayerRowsMatch={editorApplyResult.allLayerRowsMatch}, allLayerColumnsMatch={editorApplyResult.allLayerColumnsMatch}.");
                    if (editorApplyResult.configuredRows != 720 ||
                        editorApplyResult.engineRows != 720 ||
                        editorApplyResult.surfaceHeight != 720 ||
                        !editorApplyResult.allLayerRowsMatch ||
                        !editorApplyResult.allLayerColumnsMatch)
                    {
                        failure ??= new InvalidOperationException("Scene Editor deferred dimension change did not propagate to all simulation layers and the presentation surface.");
                        app.Shutdown(1);
                        return;
                    }

                    window.Close();
                    app.Shutdown(0);
                }), DispatcherPriority.ApplicationIdle);
            };

            window.Show();
        };

        int exitCode = app.Run();
        if (failure != null)
        {
            throw new InvalidOperationException("Dimension change smoke test failed.", failure);
        }

        Logger.Info("Dimension change smoke test passed.");
        return exitCode;
    }

    private static int RunFrameProfileSmokeTest()
        => RunFrameProfileSmokeTest(240, "smoke-mainloop");

    private static int RunFrameProfileSmokeTest(int rows, string sessionName)
        => RunFrameProfileSmokeTest(rows, sessionName, rgbMode: false);

    private static int RunFrameProfileSmokeTest(int rows, string sessionName, bool rgbMode)
        => RunFrameProfileSmokeTest(rows, sessionName, rgbMode, null);

    private static int RunFrameProfileSmokeTest(int rows, string sessionName, bool rgbMode, string? smokeVideoPath)
        => RunFrameProfileSmokeTest(rows, sessionName, rgbMode, smokeVideoPath, includeSimGroup: false);

    private static int RunFrameProfileSmokeTest(int rows, string sessionName, bool rgbMode, string? smokeVideoPath, bool includeSimGroup)
    {
        Logger.Info("Running frame profile smoke test.");
        Exception? failure = null;

        var app = new App();
        app.InitializeComponent();
        app.ShutdownMode = ShutdownMode.OnExplicitShutdown;
        app.DispatcherUnhandledException += (_, args) =>
        {
            failure ??= args.Exception;
            args.Handled = true;
            app.Shutdown(1);
        };

        app.Startup += (_, _) =>
        {
            var window = new MainWindow
            {
                Width = 160,
                Height = 120,
                ShowInTaskbar = false,
                ShowActivated = false,
                WindowStartupLocation = WindowStartupLocation.Manual,
                Left = -10000,
                Top = -10000,
                Opacity = 0.0
            };

            window.Loaded += (_, _) =>
            {
                window.Dispatcher.BeginInvoke(new Action(() =>
                {
                    window.ConfigureProfilingSmokeScene(rows, rgbMode, smokeVideoPath, includeSimGroup);
                    window.StartProfilingSession(sessionName);

                    var timer = new DispatcherTimer(DispatcherPriority.ApplicationIdle)
                    {
                        Interval = TimeSpan.FromSeconds(rgbMode ? 8 : 4)
                    };
                    timer.Tick += (_, _) =>
                    {
                        timer.Stop();
                        try
                        {
                            var (report, path) = window.StopProfilingSessionAndExport();
                            var frameMetric = report.Metrics.FirstOrDefault(metric => metric.Name == "frame_total_ms");
                            if (frameMetric == null || frameMetric.Count < 30)
                            {
                                failure ??= new InvalidOperationException("Frame profiler did not collect enough frame samples.");
                                app.Shutdown(1);
                                return;
                            }

                            if (!string.IsNullOrWhiteSpace(smokeVideoPath))
                            {
                                var freshMetric = report.Metrics.FirstOrDefault(metric => metric.Name == "capture_file_fresh_frame_ratio");
                                if (freshMetric == null || freshMetric.Count < 10)
                                {
                                    failure ??= new InvalidOperationException("File-video profiler did not record enough fresh-frame samples.");
                                    app.Shutdown(1);
                                    return;
                                }
                            }

                            Logger.Info($"Frame profile report written to {path}");
                            foreach (var metric in report.Metrics
                                         .Where(metric => metric.Name.EndsWith("_ms", StringComparison.Ordinal))
                                         .OrderByDescending(metric => metric.Average)
                                         .Take(8))
                            {
                                Logger.Info($"Profile metric {metric.Name}: avg={metric.Average:F3} ms, p95={metric.P95:F3} ms, max={metric.Maximum:F3} ms, count={metric.Count}.");
                            }

                            window.Close();
                            app.Shutdown(0);
                        }
                        catch (Exception ex)
                        {
                            failure ??= ex;
                            window.Close();
                            app.Shutdown(1);
                        }
                    };
                    timer.Start();
                }), DispatcherPriority.ApplicationIdle);
            };

            window.Show();
        };

        int exitCode = app.Run();
        if (failure != null)
        {
            throw new InvalidOperationException("Frame profile smoke test failed.", failure);
        }

        Logger.Info("Frame profile smoke test passed.");
        return exitCode;
    }

    private static int RunCurrentSceneProfileSmokeTest(bool visibleWindow)
        => RunCurrentSceneProfileSmokeTest(visibleWindow, forcedRows: null, fullscreen: false);

    private static int RunCurrentSceneBisectSmokeTest()
    {
        Logger.Info("Running current-scene bisect smoke test.");
        foreach (string variant in CurrentSceneBisectVariants)
        {
            RunCurrentSceneProfileSmokeVariant(variant, visibleWindow: true, forcedRows: 240, fullscreen: false);
        }

        Logger.Info("Current-scene bisect smoke test passed.");
        return 0;
    }

    private static int RunCurrentSceneProfileSmokeTest(bool visibleWindow, int? forcedRows, bool fullscreen)
        => RunCurrentSceneProfileSmokeVariant(null, visibleWindow, forcedRows, fullscreen);

    private static int RunCurrentSceneProfileSmokeVariant(string? variant, bool visibleWindow, int? forcedRows, bool fullscreen)
    {
        Logger.Info(forcedRows.HasValue
            ? $"Running current-scene profile smoke test (variant={variant ?? "baseline"}, visibleWindow={visibleWindow}, fullscreen={fullscreen}, rows={forcedRows.Value})."
            : $"Running current-scene profile smoke test (variant={variant ?? "baseline"}, visibleWindow={visibleWindow}, fullscreen={fullscreen}).");
        Exception? failure = null;
        App.LoadUserConfigInSmokeTest = true;

        var app = new App();
        app.InitializeComponent();
        app.ShutdownMode = ShutdownMode.OnExplicitShutdown;
        app.DispatcherUnhandledException += (_, args) =>
        {
            failure ??= args.Exception;
            args.Handled = true;
            app.Shutdown(1);
        };

        app.Startup += (_, _) =>
        {
            var waitForWindow = new DispatcherTimer(DispatcherPriority.ApplicationIdle)
            {
                Interval = TimeSpan.FromMilliseconds(50)
            };

            waitForWindow.Tick += (_, _) =>
            {
                if (app.MainWindow is not MainWindow window)
                {
                    return;
                }

                waitForWindow.Stop();

                if (!visibleWindow)
                {
                    window.ShowInTaskbar = false;
                    window.ShowActivated = false;
                    window.Left = -10000;
                    window.Top = -10000;
                    window.Opacity = 0.0;
                }

                window.Dispatcher.BeginInvoke(new Func<Task>(async () =>
                {
                    try
                    {
                        if (!string.IsNullOrWhiteSpace(variant))
                        {
                            window.ApplyCurrentSceneBisectVariantForSmoke(variant);
                        }

                        if (forcedRows.HasValue)
                        {
                            int appliedRows = window.SetSimulationRowsForSmoke(forcedRows.Value);
                            if (appliedRows != forcedRows.Value)
                            {
                                throw new InvalidOperationException($"Requested current-scene smoke rows {forcedRows.Value} but engine applied {appliedRows}.");
                            }
                        }

                        if (fullscreen)
                        {
                            window.EnterFullscreenForSmoke();
                            await Task.Delay(250);
                            var (layoutOk, detail) = window.ValidateRenderLayoutForSmoke(fullscreenExpected: true);
                            if (!layoutOk)
                            {
                                throw new InvalidOperationException($"Fullscreen render layout validation failed before profiling. {detail}");
                            }
                        }

                        await Task.Delay(CurrentSceneProfileWarmupDuration);

                        string variantSuffix = string.IsNullOrWhiteSpace(variant) ? string.Empty : $"-{variant}";
                        string sessionName = forcedRows.HasValue
                            ? (fullscreen
                                ? $"smoke-current-scene-fullscreen-{forcedRows.Value}p{variantSuffix}"
                                : (visibleWindow ? $"smoke-current-scene-visible-{forcedRows.Value}p{variantSuffix}" : $"smoke-current-scene-{forcedRows.Value}p{variantSuffix}"))
                            : (fullscreen
                                ? $"smoke-current-scene-fullscreen{variantSuffix}"
                                : (visibleWindow ? $"smoke-current-scene-visible{variantSuffix}" : $"smoke-current-scene{variantSuffix}"));
                        window.StartProfilingSession(sessionName);

                        await Task.Delay(CurrentScenePresetProfileDuration);

                        var (report, path) = window.StopProfilingSessionAndExport();
                        ValidateSettledCurrentSceneProfile(
                            report,
                            forcedRows.HasValue
                                ? $"{variant ?? "baseline"} {forcedRows.Value}p {(fullscreen ? "fullscreen" : (visibleWindow ? "visible" : "hidden"))}"
                                : $"{variant ?? "baseline"} current-scene {(fullscreen ? "fullscreen" : (visibleWindow ? "visible" : "hidden"))}");

                        Logger.Info($"Current-scene profile report written to {path}");
                        foreach (var metric in report.Metrics
                                     .Where(metric => metric.Name.EndsWith("_ms", StringComparison.Ordinal))
                                     .OrderByDescending(metric => metric.Average)
                                     .Take(16))
                        {
                            Logger.Info($"Profile metric {metric.Name}: avg={metric.Average:F3} ms, p95={metric.P95:F3} ms, max={metric.Maximum:F3} ms, count={metric.Count}.");
                        }

                        window.Close();
                        app.Shutdown(0);
                    }
                    catch (Exception ex)
                    {
                        failure ??= ex;
                        window.Close();
                        app.Shutdown(1);
                    }
                }), DispatcherPriority.ApplicationIdle);
            };

            waitForWindow.Start();
        };

        int exitCode = app.Run();
        if (failure != null && !IsKnownSmokeTeardownException(failure))
        {
            throw new InvalidOperationException("Current-scene profile smoke test failed.", failure);
        }

        Logger.Info("Current-scene profile smoke test passed.");
        return exitCode;
    }

    private static int RunCurrentScenePresetProfileSmokeSuite(bool visibleWindow, bool fullscreen = false)
    {
        Logger.Info($"Running current-scene preset profile smoke suite (visibleWindow={visibleWindow}, fullscreen={fullscreen}).");
        Exception? failure = null;
        App.LoadUserConfigInSmokeTest = true;

        var app = new App();
        app.InitializeComponent();
        app.ShutdownMode = ShutdownMode.OnExplicitShutdown;
        app.DispatcherUnhandledException += (_, args) =>
        {
            failure ??= args.Exception;
            args.Handled = true;
            app.Shutdown(1);
        };

        app.Startup += (_, _) =>
        {
            var waitForWindow = new DispatcherTimer(DispatcherPriority.ApplicationIdle)
            {
                Interval = TimeSpan.FromMilliseconds(50)
            };

            waitForWindow.Tick += (_, _) =>
            {
                if (app.MainWindow is not MainWindow window)
                {
                    return;
                }

                waitForWindow.Stop();

                if (!visibleWindow)
                {
                    window.ShowInTaskbar = false;
                    window.ShowActivated = false;
                    window.Left = -10000;
                    window.Top = -10000;
                    window.Opacity = 0.0;
                }

                window.Dispatcher.BeginInvoke(new Func<Task>(async () =>
                {
                    try
                    {
                        foreach (int rows in CurrentScenePresetRows)
                        {
                            int appliedRows = window.SetSimulationRowsForSmoke(rows);
                            if (appliedRows != rows)
                            {
                                throw new InvalidOperationException($"Requested preset smoke rows {rows} but engine applied {appliedRows}.");
                            }

                            if (fullscreen)
                            {
                                window.EnterFullscreenForSmoke();
                                await Task.Delay(150);
                                var (layoutOk, detail) = window.ValidateRenderLayoutForSmoke(fullscreenExpected: true);
                                if (!layoutOk)
                                {
                                    throw new InvalidOperationException($"Fullscreen render layout validation failed for {rows}p. {detail}");
                                }
                            }

                            string sessionName = fullscreen
                                ? $"smoke-current-scene-fullscreen-{rows}p"
                                : (visibleWindow ? $"smoke-current-scene-visible-{rows}p" : $"smoke-current-scene-{rows}p");
                            await Task.Delay(CurrentSceneProfileWarmupDuration);
                            window.StartProfilingSession(sessionName);
                            await Task.Delay(CurrentScenePresetProfileDuration);

                            var (report, path) = window.StopProfilingSessionAndExport();
                            ValidateSettledCurrentSceneProfile(report, $"{rows}p {(fullscreen ? "fullscreen" : (visibleWindow ? "visible" : "hidden"))}");

                            Logger.Info($"Current-scene preset profile report written to {path}");
                            foreach (var metric in report.Metrics
                                         .Where(metric => metric.Name.EndsWith("_ms", StringComparison.Ordinal))
                                         .OrderByDescending(metric => metric.Average)
                                         .Take(12))
                            {
                                Logger.Info($"[{rows}p] Profile metric {metric.Name}: avg={metric.Average:F3} ms, p95={metric.P95:F3} ms, max={metric.Maximum:F3} ms, count={metric.Count}.");
                            }
                        }

                        window.Close();
                        app.Shutdown(0);
                    }
                    catch (Exception ex)
                    {
                        failure ??= ex;
                        window.Close();
                        app.Shutdown(1);
                    }
                }), DispatcherPriority.ApplicationIdle);
            };

            waitForWindow.Start();
        };

        int exitCode = app.Run();
        if (failure != null)
        {
            throw new InvalidOperationException("Current-scene preset profile smoke suite failed.", failure);
        }

        Logger.Info("Current-scene preset profile smoke suite passed.");
        return exitCode;
    }

    private static int RunCurrentSceneInteractionProfileSmokeTest()
    {
        Logger.Info("Running current-scene interaction profile smoke test.");
        Exception? failure = null;
        App.LoadUserConfigInSmokeTest = true;

        var app = new App();
        app.InitializeComponent();
        app.ShutdownMode = ShutdownMode.OnExplicitShutdown;
        app.DispatcherUnhandledException += (_, args) =>
        {
            failure ??= args.Exception;
            args.Handled = true;
            app.Shutdown(1);
        };

        app.Startup += (_, _) =>
        {
            var waitForWindow = new DispatcherTimer(DispatcherPriority.ApplicationIdle)
            {
                Interval = TimeSpan.FromMilliseconds(50)
            };

            waitForWindow.Tick += (_, _) =>
            {
                if (app.MainWindow is not MainWindow window)
                {
                    return;
                }

                waitForWindow.Stop();
                window.Dispatcher.BeginInvoke(async () =>
                {
                    try
                    {
                        await Task.Delay(TimeSpan.FromSeconds(2));

                        window.StartProfilingSession("smoke-current-scene-pre-interaction");
                        await Task.Delay(TimeSpan.FromSeconds(4));
                        var (preReport, prePath) = window.StopProfilingSessionAndExport();

                        window.OpenLayerEditor();
                        await Task.Delay(TimeSpan.FromMilliseconds(750));
                        window.Activate();
                        await Task.Delay(TimeSpan.FromMilliseconds(500));

                        window.StartProfilingSession("smoke-current-scene-editor-open");
                        await Task.Delay(TimeSpan.FromSeconds(4));
                        var (editorReport, editorPath) = window.StopProfilingSessionAndExport();

                        await window.OpenAndCloseRootContextMenuForSmokeAsync(TimeSpan.FromMilliseconds(750));
                        await Task.Delay(TimeSpan.FromSeconds(1));

                        window.StartProfilingSession("smoke-current-scene-post-interaction");
                        await Task.Delay(TimeSpan.FromSeconds(4));
                        var (postReport, postPath) = window.StopProfilingSessionAndExport();

                        var preGap = RequireMetric(preReport, "frame_tick_gap_ms");
                        var editorGap = RequireMetric(editorReport, "frame_tick_gap_ms");
                        var postGap = RequireMetric(postReport, "frame_tick_gap_ms");
                        var editorThrottle = RequireMetric(editorReport, "ui_interaction_throttled");
                        var postThrottle = RequireMetric(postReport, "ui_interaction_throttled");

                        Logger.Info($"Current-scene interaction pre profile written to {prePath}");
                        Logger.Info($"Current-scene interaction editor-open profile written to {editorPath}");
                        Logger.Info($"Current-scene interaction post profile written to {postPath}");
                        Logger.Info($"Pre interaction frame gap: avg={preGap.Average:F3} ms, p95={preGap.P95:F3} ms, max={preGap.Maximum:F3} ms.");
                        Logger.Info($"Editor-open frame gap: avg={editorGap.Average:F3} ms, p95={editorGap.P95:F3} ms, max={editorGap.Maximum:F3} ms.");
                        Logger.Info($"Post interaction frame gap: avg={postGap.Average:F3} ms, p95={postGap.P95:F3} ms, max={postGap.Maximum:F3} ms.");

                        if (preGap.Count < 20 || editorGap.Count < 20 || postGap.Count < 20)
                        {
                            throw new InvalidOperationException("Interaction profile smoke did not collect enough frame samples.");
                        }

                        if (editorThrottle.Average > 0.10)
                        {
                            throw new InvalidOperationException(
                                $"Main window remained throttled while the Scene Editor was open. ui_interaction_throttled avg={editorThrottle.Average:F3}.");
                        }

                        if (postThrottle.Average > 0.10)
                        {
                            throw new InvalidOperationException(
                                $"Main window remained throttled after interaction recovery. ui_interaction_throttled avg={postThrottle.Average:F3}.");
                        }

                        double interactionAverageLimit = Math.Max(25.0, preGap.Average + 5.0);
                        double interactionP95Limit = Math.Max(35.0, preGap.P95 + 10.0);
                        if (editorGap.Average > interactionAverageLimit || editorGap.P95 > interactionP95Limit)
                        {
                            throw new InvalidOperationException(
                                $"Frame pacing degraded while the Scene Editor was open. Pre avg={preGap.Average:F3} ms, " +
                                $"editor avg={editorGap.Average:F3} ms (limit {interactionAverageLimit:F3}), " +
                                $"editor p95={editorGap.P95:F3} ms (limit {interactionP95Limit:F3}).");
                        }

                        if (postGap.Average > interactionAverageLimit || postGap.P95 > interactionP95Limit)
                        {
                            throw new InvalidOperationException(
                                $"Frame pacing did not recover after context menu interaction. Pre avg={preGap.Average:F3} ms, " +
                                $"post avg={postGap.Average:F3} ms (limit {interactionAverageLimit:F3}), " +
                                $"post p95={postGap.P95:F3} ms (limit {interactionP95Limit:F3}).");
                        }

                        window.Close();
                        app.Shutdown(0);
                    }
                    catch (Exception ex)
                    {
                        failure ??= ex;
                        window.Close();
                        app.Shutdown(1);
                    }
                }, DispatcherPriority.ApplicationIdle);
            };

            waitForWindow.Start();
        };

        int exitCode = app.Run();
        if (failure != null)
        {
            throw new InvalidOperationException("Current-scene interaction profile smoke test failed.", failure);
        }

        Logger.Info("Current-scene interaction profile smoke test passed.");
        return exitCode;
    }

    private static int RunCurrentSceneHoverPresentationSmokeTest()
    {
        Logger.Info("Running current-scene hover presentation smoke test.");
        Exception? failure = null;
        App.LoadUserConfigInSmokeTest = true;

        var app = new App();
        app.InitializeComponent();
        app.ShutdownMode = ShutdownMode.OnExplicitShutdown;
        app.DispatcherUnhandledException += (_, args) =>
        {
            failure ??= args.Exception;
            args.Handled = true;
            app.Shutdown(1);
        };

        app.Startup += (_, _) =>
        {
            var waitForWindow = new DispatcherTimer(DispatcherPriority.ApplicationIdle)
            {
                Interval = TimeSpan.FromMilliseconds(50)
            };

            waitForWindow.Tick += (_, _) =>
            {
                if (app.MainWindow is not MainWindow window)
                {
                    return;
                }

                waitForWindow.Stop();
                window.Dispatcher.BeginInvoke(async () =>
                {
                    try
                    {
                        await Task.Delay(TimeSpan.FromSeconds(3));
                        bool ok = window.RunCurrentSceneHoverPresentationSmoke();
                        if (!ok)
                        {
                            throw new InvalidOperationException("Current-scene hover presentation smoke detected unstable presented output under hover redraw pressure.");
                        }

                        window.Close();
                        app.Shutdown(0);
                    }
                    catch (Exception ex)
                    {
                        failure ??= ex;
                        window.Close();
                        app.Shutdown(1);
                    }
                }, DispatcherPriority.ApplicationIdle);
            };

            waitForWindow.Start();
        };

        int exitCode = app.Run();
        if (failure != null)
        {
            throw new InvalidOperationException("Current-scene hover presentation smoke test failed.", failure);
        }

        Logger.Info("Current-scene hover presentation smoke test passed.");
        return exitCode;
    }

    private static int RunCurrentScenePacingSuite()
    {
        int visibleResult = RunCurrentScenePacingSmokeSuite(visibleWindow: true);
        if (visibleResult != 0)
        {
            return visibleResult;
        }

        return RunCurrentSceneInteractionPacingSmokeTest();
    }

    private static int RunCurrentScenePacingSmokeSuite(bool visibleWindow, bool fullscreen = false)
    {
        Logger.Info($"Running current-scene pacing smoke suite (visibleWindow={visibleWindow}, fullscreen={fullscreen}).");
        Exception? failure = null;
        App.LoadUserConfigInSmokeTest = true;

        var app = new App();
        app.InitializeComponent();
        app.ShutdownMode = ShutdownMode.OnExplicitShutdown;
        app.DispatcherUnhandledException += (_, args) =>
        {
            failure ??= args.Exception;
            args.Handled = true;
            app.Shutdown(1);
        };

        app.Startup += (_, _) =>
        {
            var waitForWindow = new DispatcherTimer(DispatcherPriority.ApplicationIdle)
            {
                Interval = TimeSpan.FromMilliseconds(50)
            };

            waitForWindow.Tick += (_, _) =>
            {
                if (app.MainWindow is not MainWindow window)
                {
                    return;
                }

                waitForWindow.Stop();

                if (!visibleWindow)
                {
                    window.ShowInTaskbar = false;
                    window.ShowActivated = false;
                    window.Left = -10000;
                    window.Top = -10000;
                    window.Opacity = 0.0;
                }

                window.Dispatcher.BeginInvoke(new Func<Task>(async () =>
                {
                    try
                    {
                        foreach (int rows in RealtimePacingRows)
                        {
                            double appliedFps = window.ConfigurePacingSmokeScenario(rows, RealtimePacingTargetFps);
                            if (Math.Abs(appliedFps - RealtimePacingTargetFps) > 0.1)
                            {
                                throw new InvalidOperationException($"Requested pacing target {RealtimePacingTargetFps:F1} fps but engine applied {appliedFps:F1} fps.");
                            }

                            if (fullscreen)
                            {
                                window.EnterFullscreenForSmoke();
                                await Task.Delay(750);
                                var (layoutOk, detail) = window.ValidateRenderLayoutForSmoke(fullscreenExpected: true);
                                if (!layoutOk)
                                {
                                    throw new InvalidOperationException($"Fullscreen render layout validation failed for pacing suite at {rows}p. {detail}");
                                }
                            }

                            string sessionName = fullscreen
                                ? $"smoke-current-scene-pacing-fullscreen-{rows}p"
                                : $"smoke-current-scene-pacing-visible-{rows}p";
                            window.StartProfilingSession(sessionName);
                            await Task.Delay(RealtimePacingProfileDuration);

                            var (report, path) = window.StopProfilingSessionAndExport();
                            ValidateRealtimePacing(report, $"{rows}p {(fullscreen ? "fullscreen" : "visible")}", RealtimePacingTargetFps);

                            Logger.Info($"Current-scene pacing profile report written to {path}");
                        }

                        window.Close();
                        app.Shutdown(0);
                    }
                    catch (Exception ex)
                    {
                        failure ??= ex;
                        window.Close();
                        app.Shutdown(1);
                    }
                }), DispatcherPriority.ApplicationIdle);
            };

            waitForWindow.Start();
        };

        int exitCode = app.Run();
        if (failure != null)
        {
            throw new InvalidOperationException("Current-scene pacing smoke suite failed.", failure);
        }

        Logger.Info("Current-scene pacing smoke suite passed.");
        return exitCode;
    }

    private static int RunCurrentSceneInteractionPacingSmokeTest()
    {
        Logger.Info("Running current-scene interaction pacing smoke test.");
        Exception? failure = null;
        App.LoadUserConfigInSmokeTest = true;

        var app = new App();
        app.InitializeComponent();
        app.ShutdownMode = ShutdownMode.OnExplicitShutdown;
        app.DispatcherUnhandledException += (_, args) =>
        {
            failure ??= args.Exception;
            args.Handled = true;
            app.Shutdown(1);
        };

        app.Startup += (_, _) =>
        {
            var waitForWindow = new DispatcherTimer(DispatcherPriority.ApplicationIdle)
            {
                Interval = TimeSpan.FromMilliseconds(50)
            };

            waitForWindow.Tick += (_, _) =>
            {
                if (app.MainWindow is not MainWindow window)
                {
                    return;
                }

                waitForWindow.Stop();
                window.Dispatcher.BeginInvoke(async () =>
                {
                    try
                    {
                        window.ConfigurePacingSmokeScenario(480, RealtimePacingTargetFps);
                        await Task.Delay(TimeSpan.FromSeconds(2));

                        window.StartProfilingSession("smoke-current-scene-pacing-pre-interaction");
                        await Task.Delay(TimeSpan.FromSeconds(4));
                        var (preReport, prePath) = window.StopProfilingSessionAndExport();
                        ValidateRealtimePacing(preReport, "480p visible pre-interaction", RealtimePacingTargetFps);

                        window.OpenLayerEditor();
                        await Task.Delay(TimeSpan.FromMilliseconds(750));
                        window.Activate();
                        await Task.Delay(TimeSpan.FromMilliseconds(500));

                        window.StartProfilingSession("smoke-current-scene-pacing-editor-open");
                        await Task.Delay(TimeSpan.FromSeconds(4));
                        var (editorReport, editorPath) = window.StopProfilingSessionAndExport();
                        ValidateRealtimePacing(editorReport, "480p visible editor-open", RealtimePacingTargetFps);

                        await window.OpenAndCloseRootContextMenuForSmokeAsync(TimeSpan.FromMilliseconds(750));
                        await Task.Delay(TimeSpan.FromSeconds(1));

                        window.StartProfilingSession("smoke-current-scene-pacing-post-interaction");
                        await Task.Delay(TimeSpan.FromSeconds(4));
                        var (postReport, postPath) = window.StopProfilingSessionAndExport();
                        ValidateRealtimePacing(postReport, "480p visible post-interaction", RealtimePacingTargetFps);

                        var editorThrottle = RequireMetric(editorReport, "ui_interaction_throttled");
                        var postThrottle = RequireMetric(postReport, "ui_interaction_throttled");

                        Logger.Info($"Current-scene interaction pacing pre profile written to {prePath}");
                        Logger.Info($"Current-scene interaction pacing editor profile written to {editorPath}");
                        Logger.Info($"Current-scene interaction pacing post profile written to {postPath}");

                        if (editorThrottle.Average > 0.10)
                        {
                            throw new InvalidOperationException(
                                $"Main window remained throttled while the Scene Editor was open during pacing smoke. ui_interaction_throttled avg={editorThrottle.Average:F3}.");
                        }

                        if (postThrottle.Average > 0.10)
                        {
                            throw new InvalidOperationException(
                                $"Main window remained throttled after context menu recovery during pacing smoke. ui_interaction_throttled avg={postThrottle.Average:F3}.");
                        }

                        window.Close();
                        app.Shutdown(0);
                    }
                    catch (Exception ex)
                    {
                        failure ??= ex;
                        window.Close();
                        app.Shutdown(1);
                    }
                }, DispatcherPriority.ApplicationIdle);
            };

            waitForWindow.Start();
        };

        int exitCode = app.Run();
        if (failure != null)
        {
            throw new InvalidOperationException("Current-scene interaction pacing smoke test failed.", failure);
        }

        Logger.Info("Current-scene interaction pacing smoke test passed.");
        return exitCode;
    }

    private static int RunCurrentSceneOverlayPacingSmokeTest(bool fullscreen, int rows)
    {
        Logger.Info($"Running current-scene overlay pacing smoke test (fullscreen={fullscreen}, rows={rows}).");
        Exception? failure = null;
        App.LoadUserConfigInSmokeTest = true;

        var app = new App();
        app.InitializeComponent();
        app.ShutdownMode = ShutdownMode.OnExplicitShutdown;
        app.DispatcherUnhandledException += (_, args) =>
        {
            failure ??= args.Exception;
            args.Handled = true;
            app.Shutdown(1);
        };

        app.Startup += (_, _) =>
        {
            var waitForWindow = new DispatcherTimer(DispatcherPriority.ApplicationIdle)
            {
                Interval = TimeSpan.FromMilliseconds(50)
            };

            waitForWindow.Tick += (_, _) =>
            {
                if (app.MainWindow is not MainWindow window)
                {
                    return;
                }

                waitForWindow.Stop();
                window.Dispatcher.BeginInvoke(new Func<Task>(async () =>
                {
                    try
                    {
                        window.ConfigurePacingSmokeScenario(rows, RealtimePacingTargetFps);
                        if (fullscreen)
                        {
                            window.EnterFullscreenForSmoke();
                            await Task.Delay(750);
                            var (layoutOk, detail) = window.ValidateRenderLayoutForSmoke(fullscreenExpected: true);
                            if (!layoutOk)
                            {
                                throw new InvalidOperationException($"Fullscreen render layout validation failed for overlay pacing smoke at {rows}p. {detail}");
                            }
                        }

                        window.SetShowFpsForSmoke(true);
                        await Task.Delay(1000);

                        string sessionName = fullscreen
                            ? $"smoke-current-scene-overlay-fullscreen-{rows}p"
                            : $"smoke-current-scene-overlay-visible-{rows}p";
                        window.StartProfilingSession(sessionName);
                        await Task.Delay(RealtimePacingProfileDuration);

                        var (report, path) = window.StopProfilingSessionAndExport();
                        ValidateRealtimePacing(report, $"{rows}p {(fullscreen ? "fullscreen" : "visible")} overlay", RealtimePacingTargetFps);

                        var overlayMetric = RequireMetric(report, "fps_overlay_ms");
                        Logger.Info($"Current-scene overlay pacing profile report written to {path}");
                        Logger.Info($"Overlay timing: avg={overlayMetric.Average:F3} ms, p95={overlayMetric.P95:F3} ms, max={overlayMetric.Maximum:F3} ms.");

                        window.Close();
                        app.Shutdown(0);
                    }
                    catch (Exception ex)
                    {
                        failure ??= ex;
                        window.Close();
                        app.Shutdown(1);
                    }
                }), DispatcherPriority.ApplicationIdle);
            };

            waitForWindow.Start();
        };

        int exitCode = app.Run();
        if (failure != null)
        {
            throw new InvalidOperationException("Current-scene overlay pacing smoke test failed.", failure);
        }

        Logger.Info("Current-scene overlay pacing smoke test passed.");
        return exitCode;
    }

    private static FrameProfileMetricReport RequireMetric(FrameProfileReport report, string name)
    {
        return report.Metrics.FirstOrDefault(metric => string.Equals(metric.Name, name, StringComparison.Ordinal))
            ?? throw new InvalidOperationException($"Expected profile metric '{name}' was not collected.");
    }

    private static bool IsKnownSmokeTeardownException(Exception? exception)
    {
        if (exception == null)
        {
            return false;
        }

        string text = exception.ToString();
        return text.Contains("Vortice.Wpf.DrawingSurface.EndD3D()", StringComparison.Ordinal) &&
               text.Contains("NullReferenceException", StringComparison.Ordinal);
    }

    private static void ValidateSettledCurrentSceneProfile(FrameProfileReport report, string label)
    {
        var frameMetric = RequireMetric(report, "frame_total_ms");
        if (frameMetric.Count < 60)
        {
            throw new InvalidOperationException($"{label}: current-scene profile did not collect enough settled frame samples ({frameMetric.Count}).");
        }

        var frameGap = RequireMetric(report, "frame_tick_gap_ms");
        var over50 = RequireMetric(report, "frame_gap_over_50ms");
        if (frameGap.P95 > 75.0)
        {
            throw new InvalidOperationException($"{label}: settled p95 frame gap {frameGap.P95:F3} ms is too high.");
        }

        if (over50.Average > 0.05)
        {
            throw new InvalidOperationException($"{label}: settled ratio of frame gaps over 50 ms was {over50.Average:P1}, expected <= 5.0%.");
        }

        var presentFps = report.Metrics.FirstOrDefault(metric => string.Equals(metric.Name, "presentation_draw_fps", StringComparison.Ordinal));
        var frameLoopFps = report.Metrics.FirstOrDefault(metric => string.Equals(metric.Name, "frame_loop_fps", StringComparison.Ordinal));
        double minimumPresentFps = frameLoopFps != null && frameLoopFps.Count > 0
            ? Math.Max(5.0, frameLoopFps.Average * 0.8)
            : 45.0;
        if (presentFps != null && presentFps.Count > 0 && presentFps.Average < minimumPresentFps)
        {
            throw new InvalidOperationException(
                $"{label}: present cadence regressed; average present fps was only {presentFps.Average:F2} " +
                $"for a {frameLoopFps?.Average ?? 0:F2} fps frame loop.");
        }

        foreach (var ageMetric in report.Metrics.Where(metric =>
                     (metric.Name.StartsWith("capture_file_frame_age_ms", StringComparison.Ordinal) ||
                      metric.Name.StartsWith("capture_sequence_frame_age_ms", StringComparison.Ordinal)) &&
                     metric.Count >= 30))
        {
            if (ageMetric.P95 > 250.0)
            {
                throw new InvalidOperationException($"{label}: source freshness regressed for {ageMetric.Name}; p95 frame age was {ageMetric.P95:F3} ms.");
            }
        }

        foreach (var ratioMetric in report.Metrics.Where(metric =>
                     (metric.Name.StartsWith("capture_file_fresh_frame_ratio", StringComparison.Ordinal) ||
                      metric.Name.StartsWith("capture_sequence_fresh_frame_ratio", StringComparison.Ordinal)) &&
                     metric.Count >= 30))
        {
            if (ratioMetric.Average < 0.10)
            {
                throw new InvalidOperationException($"{label}: source freshness regressed for {ratioMetric.Name}; fresh-frame ratio averaged only {ratioMetric.Average:P1}.");
            }
        }
    }

    private static void ValidateRealtimePacing(FrameProfileReport report, string label, double targetFps)
    {
        double frameBudgetMs = 1000.0 / Math.Max(1.0, targetFps);
        var frameGap = RequireMetric(report, "frame_tick_gap_ms");
        var over25 = RequireMetric(report, "frame_gap_over_25ms");
        var over33 = RequireMetric(report, "frame_gap_over_33ms");
        var over50 = RequireMetric(report, "frame_gap_over_50ms");

        if (frameGap.Count < 60)
        {
            throw new InvalidOperationException($"{label}: pacing smoke did not collect enough frame-gap samples ({frameGap.Count}).");
        }

        double maxAverageGap = frameBudgetMs * 1.12;
        double maxP95Gap = frameBudgetMs * 1.35;
        double maxP99Gap = frameBudgetMs * 1.80;

        if (frameGap.Average > maxAverageGap)
        {
            throw new InvalidOperationException($"{label}: average frame gap {frameGap.Average:F3} ms exceeded pacing budget {maxAverageGap:F3} ms.");
        }

        if (frameGap.P95 > maxP95Gap)
        {
            throw new InvalidOperationException($"{label}: p95 frame gap {frameGap.P95:F3} ms exceeded pacing budget {maxP95Gap:F3} ms.");
        }

        if (frameGap.P99 > maxP99Gap)
        {
            throw new InvalidOperationException($"{label}: p99 frame gap {frameGap.P99:F3} ms exceeded pacing budget {maxP99Gap:F3} ms.");
        }

        if (over25.Average > 0.02)
        {
            throw new InvalidOperationException($"{label}: underrun ratio over 25 ms was {over25.Average:P1}, expected <= 2.0%.");
        }

        if (over33.Average > 0.01)
        {
            throw new InvalidOperationException($"{label}: underrun ratio over 33 ms was {over33.Average:P1}, expected <= 1.0%.");
        }

        if (over50.Average > 0.005)
        {
            throw new InvalidOperationException($"{label}: detected too many frame gaps over 50 ms (ratio {over50.Average:P1}), expected <= 0.5%.");
        }
    }

    private static int RunGpuUiSmokeSuite()
    {
        Logger.Info("Running GPU source + handoff + render smoke suite.");
        Exception? failure = null;
        GpuPresentationBackend.ResetSmokeCounters();

        var app = new App();
        app.InitializeComponent();
        app.ShutdownMode = ShutdownMode.OnExplicitShutdown;
        app.DispatcherUnhandledException += (_, args) =>
        {
            failure ??= args.Exception;
            args.Handled = true;
            app.Shutdown(1);
        };

        app.Startup += (_, _) =>
        {
            var window = new MainWindow
            {
                Width = 160,
                Height = 120,
                ShowInTaskbar = false,
                ShowActivated = false,
                WindowStartupLocation = WindowStartupLocation.Manual,
                Left = -10000,
                Top = -10000,
                Opacity = 0.0
            };

            if (!window.RunGpuCompositeToSimulationSmoke())
            {
                failure ??= new InvalidOperationException("GPU composite-to-simulation handoff did not complete successfully through MainWindow.");
                app.Shutdown(1);
                return;
            }

            Logger.Info("GPU composite-to-simulation handoff smoke test passed.");

            if (!window.RunGpuPassthroughCompositionSmoke())
            {
                failure ??= new InvalidOperationException("GPU passthrough composition did not stay on the GPU path through MainWindow.");
                app.Shutdown(1);
                return;
            }

            Logger.Info("GPU passthrough composition smoke test passed.");

            if (!window.RunGpuSourceCompositeSmoke())
            {
                failure ??= new InvalidOperationException("GPU source compositor did not produce a valid composite through MainWindow.");
                app.Shutdown(1);
                return;
            }

            Logger.Info("GPU source composite smoke test passed.");

            if (!MainWindow.RunChromaKeySmoke())
            {
                failure ??= new InvalidOperationException("CPU chroma-key math smoke test failed.");
                app.Shutdown(1);
                return;
            }

            var chromaKeyResult = window.RunGpuChromaKeyColorSmoke();
            if (!chromaKeyResult.ok)
            {
                failure ??= new InvalidOperationException($"GPU chroma-key smoke test failed: {chromaKeyResult.detail}.");
                app.Shutdown(1);
                return;
            }

            Logger.Info($"CPU/GPU chroma-key smoke test passed: {chromaKeyResult.detail}.");

            var colorPlaneResult = window.RunColorPlaneSmoke();
            if (!colorPlaneResult.ok)
            {
                failure ??= new InvalidOperationException($"Color-plane smoke test failed: {colorPlaneResult.detail}.");
                app.Shutdown(1);
                return;
            }

            Logger.Info($"Color-plane smoke test passed: {colorPlaneResult.detail}.");

            var gifRecoveryResult = window.RunGifSceneRecoverySmoke();
            if (!gifRecoveryResult.ok)
            {
                failure ??= new InvalidOperationException(
                    $"GIF scene recovery smoke test failed: {gifRecoveryResult.detail}.");
                app.Shutdown(1);
                return;
            }

            Logger.Info($"GIF scene recovery smoke test passed: {gifRecoveryResult.detail}.");

            window.Loaded += (_, _) =>
            {
                int attempts = 0;
                var timer = new DispatcherTimer(DispatcherPriority.ApplicationIdle)
                {
                    Interval = TimeSpan.FromMilliseconds(50)
                };
                timer.Tick += (_, _) =>
                {
                    attempts++;
                    if (GpuPresentationBackend.CompositePipelineInitializationCount > 0)
                    {
                        timer.Stop();
                        if (!window.RunGpuPresentationSnapshotOrderingSmoke())
                        {
                            failure ??= new InvalidOperationException("GPU snapshot ordering/consumer-retirement smoke failed inside the combined UI suite.");
                            window.Close();
                            app.Shutdown(1);
                            return;
                        }

                        Logger.Info("GPU presentation smoke test passed.");
                        window.Close();
                        app.Shutdown(0);
                        return;
                    }

                    if (attempts >= 20)
                    {
                        timer.Stop();
                        failure ??= new InvalidOperationException("GPU presentation backend did not initialize its composite pipeline through MainWindow.");
                        window.Close();
                        app.Shutdown(1);
                    }
                };
                timer.Start();
            };

            window.Show();
        };

        int exitCode = app.Run();
        if (failure != null)
        {
            throw new InvalidOperationException("GPU UI smoke suite failed.", failure);
        }

        return exitCode;
    }

    private static int RunStartupSmokeTest(bool testNewProject = false)
    {
        Logger.Info("Running startup smoke test.");
        if (AppVersionInfo.FormatDisplayVersion("4.4.0+6b71767e65c7559a", "1.0.0.0") != "v4.4.0" ||
            AppVersionInfo.FormatDisplayVersion("0.0.0-dev+6b71767e65c7559a", "0.0.0.0") != "dev (6b71767)" ||
            AppVersionInfo.FormatDisplayVersion("4.5.0-beta.1+6b71767e65c7559a", "4.5.0.0") != "v4.5.0-beta.1" ||
            AppVersionInfo.FormatDisplayVersion(null, "4.4.1.0") != "v4.4.1")
        {
            throw new InvalidOperationException("Version display formatting did not preserve release and development identities.");
        }

        Exception? failure = null;

        var app = new App();
        app.InitializeComponent();
        app.ShutdownMode = ShutdownMode.OnExplicitShutdown;
        app.DispatcherUnhandledException += (_, args) =>
        {
            failure ??= args.Exception;
            args.Handled = true;
            app.Shutdown(1);
        };

        app.Startup += (_, _) =>
        {
            var window = new MainWindow
            {
                ShowInTaskbar = false,
                ShowActivated = false,
                WindowStartupLocation = WindowStartupLocation.Manual,
                Left = -10000,
                Top = -10000,
                Opacity = 0.0
            };

            window.Loaded += (_, _) =>
            {
                var timer = new DispatcherTimer(DispatcherPriority.ApplicationIdle)
                {
                    Interval = TimeSpan.FromMilliseconds(900)
                };
                timer.Tick += (_, _) =>
                {
                    timer.Stop();
                    var versionState = window.GetVersionIndicatorStateForSmoke();
                    string expectedTitle = AppVersionInfo.WindowTitle;
                    string expectedMenuHeader = $"Current version: {AppVersionInfo.DisplayVersion}";
                    if (string.IsNullOrWhiteSpace(AppVersionInfo.DisplayVersion) ||
                        !string.Equals(versionState.WindowTitle, expectedTitle, StringComparison.Ordinal) ||
                        !string.Equals(versionState.ChromeTitle, expectedTitle, StringComparison.Ordinal) ||
                        !string.Equals(versionState.VersionMenuHeader, expectedMenuHeader, StringComparison.Ordinal) ||
                        !versionState.VersionMenuDisabled)
                    {
                        throw new InvalidOperationException(
                            $"Version indicator mismatch: window='{versionState.WindowTitle}', chrome='{versionState.ChromeTitle}', " +
                            $"menu='{versionState.VersionMenuHeader}', disabled={versionState.VersionMenuDisabled}.");
                    }

                    var (firstRunOk, firstRunDetail) = window.RunFirstRunDefaultSceneSmoke();
                    Logger.Info($"First-run default-scene smoke: {firstRunDetail}.");
                    if (!firstRunOk)
                    {
                        throw new InvalidOperationException(
                            $"First-run startup did not create a usable default scene. {firstRunDetail}.");
                    }

                    if (testNewProject) window.RunNewProjectSmoke();

                    window.Close();
                    app.Shutdown(0);
                };
                timer.Start();
            };

            window.Show();
        };

        int exitCode = app.Run();
        if (failure != null)
        {
            throw new InvalidOperationException("Startup smoke test failed.", failure);
        }

        Logger.Info("Startup smoke test passed.");
        return exitCode;
    }

    private static int RunStartupRecoverySmokeTest()
    {
        Logger.Info("Running startup recovery smoke test.");
        Exception? failure = null;
        App.LoadUserConfigInSmokeTest = true;
        WriteStartupRecoveryFlagForSmoke();

        var app = new App();
        app.InitializeComponent();
        app.ShutdownMode = ShutdownMode.OnExplicitShutdown;
        app.DispatcherUnhandledException += (_, args) =>
        {
            failure ??= args.Exception;
            args.Handled = true;
            app.Shutdown(1);
        };

        app.Startup += (_, _) =>
        {
            var window = new MainWindow
            {
                ShowInTaskbar = false,
                ShowActivated = false,
                WindowStartupLocation = WindowStartupLocation.Manual,
                Left = -10000,
                Top = -10000,
                Opacity = 0.0
            };

            window.Loaded += (_, _) =>
            {
                var timer = new DispatcherTimer(DispatcherPriority.ApplicationIdle)
                {
                    Interval = TimeSpan.FromMilliseconds(900)
                };
                timer.Tick += (_, _) =>
                {
                    timer.Stop();
                    var state = window.GetStartupRecoveryStateForSmoke();
                    // Safe launch adjusts runtime settings. It must no longer
                    // eagerly rewrite user data before complete restoration.
                    if (state.rows > 480 ||
                        state.renderFps > 60.0 ||
                        state.simulationFps > 60.0 ||
                        state.fullscreen ||
                        state.showFps ||
                        state.levelToFramerate ||
                        state.sourceCount <= 0)
                    {
                        failure ??= new InvalidOperationException(
                            $"Startup recovery did not apply safe launch overrides before scene restore. " +
                            $"rows={state.rows}, renderFps={state.renderFps:0.##}, simFps={state.simulationFps:0.##}, fullscreen={state.fullscreen}, showFps={state.showFps}, levelToFramerate={state.levelToFramerate}, " +
                            $"sourceCount={state.sourceCount}.");
                    }

                    window.Close();
                    app.Shutdown(failure == null ? 0 : 1);
                };
                timer.Start();
            };

            window.Show();
        };

        int exitCode = app.Run();
        ClearStartupRecoveryFlagForSmoke();
        if (failure != null)
        {
            throw new InvalidOperationException("Startup recovery smoke test failed.", failure);
        }

        Logger.Info("Startup recovery smoke test passed.");
        return exitCode;
    }

    private static int RunConfigSaveCoalescingSmokeTest()
    {
        Logger.Info("Running config-save coalescing smoke test.");
        Exception? failure = null;

        var app = new App();
        app.InitializeComponent();
        app.ShutdownMode = ShutdownMode.OnExplicitShutdown;
        app.DispatcherUnhandledException += (_, args) =>
        {
            failure ??= args.Exception;
            args.Handled = true;
            app.Shutdown(1);
        };

        app.Startup += (_, _) =>
        {
            var waitForWindow = new DispatcherTimer(DispatcherPriority.ApplicationIdle)
            {
                Interval = TimeSpan.FromMilliseconds(50)
            };
            waitForWindow.Tick += (_, _) =>
            {
                if (app.MainWindow is not MainWindow window)
                {
                    return;
                }

                waitForWindow.Stop();
                window.ShowInTaskbar = false;
                window.ShowActivated = false;
                window.Left = -10000;
                window.Top = -10000;
                window.Opacity = 0.0;

                var (ok, detail) = window.RunConfigSaveCoalescingSmoke();
                Logger.Info($"Config-save coalescing smoke: {detail}");
                if (!ok)
                {
                    failure = new InvalidOperationException($"Config-save coalescing validation failed. {detail}");
                }

                window.Close();
                app.Shutdown(failure == null ? 0 : 1);
            };
            waitForWindow.Start();
        };

        int exitCode = app.Run();
        if (failure != null)
        {
            throw new InvalidOperationException("Config-save coalescing smoke test failed.", failure);
        }

        Logger.Info("Config-save coalescing smoke test passed.");
        return exitCode;
    }

    private static string GetStartupRecoveryFlagPath()
    {
        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "lifeviz", "startup-recovery.flag");
    }

    private static void WriteStartupRecoveryFlagForSmoke()
    {
        string path = GetStartupRecoveryFlagPath();
        string? directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrWhiteSpace(directory))
        {
            Directory.CreateDirectory(directory);
        }

        File.WriteAllText(path, DateTime.UtcNow.ToString("O"));
    }

    private static void ClearStartupRecoveryFlagForSmoke()
    {
        string path = GetStartupRecoveryFlagPath();
        if (File.Exists(path))
        {
            File.Delete(path);
        }
    }

    private static int RunShutdownSmokeTest()
    {
        Logger.Info("Running shutdown smoke test.");
        Exception? failure = null;
        MainWindow? window = null;

        var app = new App();
        app.InitializeComponent();
        app.ShutdownMode = ShutdownMode.OnExplicitShutdown;
        app.DispatcherUnhandledException += (_, args) =>
        {
            failure ??= args.Exception;
            args.Handled = true;
            app.Shutdown(1);
        };

        app.Startup += (_, _) =>
        {
            window = new MainWindow
            {
                Width = 160,
                Height = 120,
                ShowInTaskbar = false,
                ShowActivated = false,
                WindowStartupLocation = WindowStartupLocation.Manual,
                Left = -10000,
                Top = -10000,
                Opacity = 0.0
            };

            window.Loaded += (_, _) =>
            {
                window.Dispatcher.BeginInvoke(new Action(() =>
                {
                    window.OpenLayerEditor();
                    window.Close();
                    app.Shutdown(0);
                }), DispatcherPriority.ApplicationIdle);
            };

            window.Show();
        };

        int exitCode = app.Run();
        if (window?.GetShutdownErrorMessage() is string shutdownError && !string.IsNullOrWhiteSpace(shutdownError))
        {
            throw new InvalidOperationException($"Shutdown smoke test captured teardown error:\n{shutdownError}");
        }

        if (failure != null)
        {
            throw new InvalidOperationException("Shutdown smoke test failed.", failure);
        }

        Logger.Info("Shutdown smoke test passed.");
        return exitCode;
    }

    private static bool[,] BuildHalfPlaneMask(int rows, int columns)
    {
        var mask = new bool[rows, columns];
        for (int row = 0; row < rows; row++)
        {
            for (int col = 0; col < columns; col++)
            {
                mask[row, col] = col >= columns / 2;
            }
        }

        return mask;
    }

    private static (bool[,] r, bool[,] g, bool[,] b) BuildRgbMasks(int rows, int columns)
    {
        var red = new bool[rows, columns];
        var green = new bool[rows, columns];
        var blue = new bool[rows, columns];

        for (int row = 0; row < rows; row++)
        {
            for (int col = 0; col < columns; col++)
            {
                if (col < columns / 3)
                {
                    red[row, col] = true;
                }
                else if (col < (2 * columns) / 3)
                {
                    green[row, col] = true;
                }
                else
                {
                    blue[row, col] = true;
                }
            }
        }

        return (red, green, blue);
    }

    private static void ValidateColorBuffer(byte[] buffer, string label)
    {
        if (buffer.Length == 0)
        {
            throw new InvalidOperationException($"{label} produced an empty buffer.");
        }

        bool hasNonZero = buffer.Any(value => value != 0 && value != 255);
        bool hasVisible = buffer.Any(value => value != 0);
        if (!hasVisible)
        {
            throw new InvalidOperationException($"{label} produced an all-black buffer.");
        }

        if (!hasNonZero)
        {
            Logger.Warn($"{label} produced only binary extremes; continuing because output is still valid.");
        }
    }
}
