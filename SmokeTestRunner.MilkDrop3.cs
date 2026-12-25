using System.Diagnostics;
using System.Text.Json;
using System.Windows;

namespace lifeviz;

internal static partial class SmokeTestRunner
{
    private static int RunMilkDrop3SmokeTest(bool requireVideo = false)
    {
        // The test supplies its own window. Skip App.xaml's automatic startup window.
        var app = new App { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        Exception? failure = null;
        app.Startup += async (_, _) =>
        {
            try
            {
                var window = new MainWindow();
                await window.CheckMilkDrop3Async(requireVideo);
                Logger.Info("MilkDrop 3 smoke passed.");
            }
            catch (Exception ex)
            {
                failure = ex;
                Logger.Error($"MilkDrop 3 smoke failed: {ex}");
            }
            finally { app.Shutdown(); }
        };
        app.Run();
        if (failure != null) throw failure;
        return 0;
    }
}

public partial class MainWindow
{
    internal async Task CheckMilkDrop3Async(bool requireVideo)
    {
        static void Check(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException(message);
        }

        var group = CaptureSource.CreateGroup("Live visuals");
        var live = CaptureSource.CreateMilkDrop3("3.40 test");
        live.Opacity = 0.75;
        group.Children.Add(live);
        _sources.Add(group);
        try
        {
            var config = BuildSourceConfigs().Last();
            var restored = new List<CaptureSource>();
            RestoreSourceList(new[] { config }, restored, [], []);
            var copy = restored.Single().Children.Single();
            Check(copy.Type == CaptureSource.SourceType.MilkDrop3 && copy.Opacity == 0.75 && copy.Window == null,
                "Autosave lost the disconnected live layer.");
            var scene = LayerConfigFile.FromEditorSources(BuildLayerEditorSources(restored, null), [], new LayerEditorProjectSettings());
            var model = LayerConfigFile.Parse(JsonSerializer.Serialize(scene)).ToEditorSources().First(s => s.IsGroup).Children.Single();
            Check(model.IsMilkDrop3 && CreateSourceFromEditor(model, [], [])?.Type == live.Type,
                "The live source did not survive scene export and editor apply.");

            bool rejected = false;
            try { ValidateMilkDrop3Bake(); }
            catch (InvalidOperationException) { rejected = true; }
            Check(rejected, "An active MilkDrop 3 layer was accepted for offline rendering.");

            CaptureSourceList(group.Children, 0);
            Check(group.Children.Contains(live) && live.MilkDrop3 != null, "A waiting live layer was removed.");
            if (requireVideo)
            {
                var clock = Stopwatch.StartNew();
                byte[]? first = null;
                bool animated = false;
                while (clock.Elapsed.TotalSeconds < 20)
                {
                    await Task.Delay(100);
                    CaptureSourceList(group.Children, clock.Elapsed.TotalSeconds);
                    if (live.LastFrame is not { } frame) continue;
                    var pixels = frame.Downscaled;
                    if (!pixels.Where((_, i) => i % 4 != 3).Any(v => v > 10)) continue;
                    first ??= pixels.ToArray();
                    if (!pixels.SequenceEqual(first)) { animated = true; break; }
                }
                Check(animated, $"Expected animated MilkDrop 3 frames. {live.MilkDrop3?.Status}");
                CaptureSourceList([group], clock.Elapsed.TotalSeconds);
                Check(group.LastFrame != null, "The live frame did not reach the group compositor.");
            }
            group.Enabled = false;
            ApplySourceDecodeActivation(group, true);
            ValidateMilkDrop3Bake();
            Check(live.MilkDrop3 == null && live.LastFrame == null, "Disabled group retained capture.");
            if (requireVideo)
            {
                group.Enabled = true;
                ApplySourceDecodeActivation(group, true);
                for (int i = 0; i < 60 && live.LastFrame == null; i++)
                {
                    CaptureSourceList(group.Children, i / 10.0);
                    await Task.Delay(100);
                }
                Check(live.LastFrame != null, "Re-enabling the live group failed to reconnect.");
            }
        }
        finally
        {
            CleanupSource(group);
            _sources.Remove(group);
        }
    }
}
