using System;
using System.Diagnostics;
using System.Linq;
using System.Security.Cryptography;

namespace lifeviz;

public partial class MainWindow
{
    internal void ProfileInlineGroups()
    {
        if (!_renderLoopAttached) InitializeVisualizer();
        _sources.Clear();
        ClearSimulationLayers();
        _sceneCanvas = LayerGroupCanvas.ParseOrAuto("16:9");
        ApplyDimensions(720, 24, DefaultAspectRatio, persist: false);
        _isPaused = false;
        _effectiveLifeOpacity = _lifeOpacity = 1;

        CaptureSource Media(int width = 1280)
        {
            var layer = CaptureSource.CreateFile("fixture", "Pattern", width, 720);
            layer.UsePinnedFrameForSmoke = true;
            layer.LastFrame = new SourceFrame(BuildSmokeCheckerBgra(width, 720, 18, 28, 42, 120, 150, 220),
                width, 720, null, width, 720);
            layer.BlendMode = BlendMode.Normal;
            return layer;
        }

        CaptureSource Sim(SimulationLayerType type)
        {
            var sim = CaptureSource.CreateSimulationGroup(type.ToString());
            sim.BlendMode = BlendMode.Normal;
            sim.SimulationLayers.Add(new SimulationLayerSpec
            {
                Id = Guid.NewGuid(), Name = type.ToString(), LayerType = type,
                Enabled = true, LifeOpacity = 1, BlendMode = BlendMode.Normal
            });
            return sim;
        }

        CaptureSource Group(params CaptureSource[] children)
        {
            var group = CaptureSource.CreateGroup("Profile");
            group.BlendMode = BlendMode.Normal;
            group.Children.AddRange(children);
            return group;
        }

        var edge = Group(Group(Media()), Sim(SimulationLayerType.EdgeDetect));
        _sources.Add(edge);
        Measure("edge");
        _sources.Clear();
        _sources.Add(Group(Media(960), Sim(SimulationLayerType.Life)));
        _sources.Add(Group(Media(), Sim(SimulationLayerType.ContourCurrent)));
        _sources.Add(Group(Group(Group(Media())), edge, Sim(SimulationLayerType.ChromaticMemory)));
        Measure("mixed");

        void Measure(string label)
        {
            ApplySimulationLayersFromSourceStack(fallbackToDefault: false);
            ConfigureSimulationLayerEngines(_configuredRows, _configuredDepth, _currentAspectRatio, randomize: false);
            var leaves = EnumerateSimulationLeafLayers(_simulationLayers).ToArray();
            byte[]? buffer = null;
            const int frames = 12;
            double[] samples = new double[5];
            for (int batch = -1; batch < samples.Length; batch++)
            {
                GpuSourceCompositor.ResetSmokeCounters();
                long start = Stopwatch.GetTimestamp();
                for (int frame = 0; frame < frames; frame++)
                {
                    bool removed = false, injected = false;
                    int steps = 0;
                    foreach (var layer in leaves) layer.TimeSinceLastStep = 1;
                    CaptureSourceList(_sources, 0, ref removed, HasEmbeddedSimulationGroups(_sources));
                    var output = BuildInlineCompositeFrameGpu(_sources, ref buffer, true, 0, 1,
                        ref injected, ref steps, includeCpuReadback: frame == frames - 1);
                    if (output?.GpuSurface == null || !injected || steps != 1)
                        throw new InvalidOperationException("Inline GPU profile did not step.");
                }
                double elapsed = Stopwatch.GetElapsedTime(start).TotalMilliseconds / frames;
                if (batch >= 0) samples[batch] = elapsed;
            }
            var stats = GpuSourceCompositor.GetSmokeStats();
            // One final readback per batch drains the GPU. No intermediate group
            // should need a CPU snapshot, even in the media-only subtree.
            if (stats.readbackMs != 0 || EnumerateSources(_sources).Any(s => s.Type == CaptureSource.SourceType.Group && s.LastFrame != null))
                throw new InvalidOperationException("Inline capture materialized a group on the CPU.");
            Logger.Info($"Inline {label} 720p median={samples.Order().ElementAt(2):F3} ms/frame, " +
                $"passes={stats.passCount / frames}, intermediate readback={stats.readbackMs / frames:F3} ms/frame, " +
                $"hash={Convert.ToHexString(SHA256.HashData(buffer!))}.");
        }
    }
}
