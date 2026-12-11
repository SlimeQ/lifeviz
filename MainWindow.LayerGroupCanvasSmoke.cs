using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;

namespace lifeviz;

public partial class MainWindow
{
    internal bool RunLayerGroupCanvasSmoke()
    {
        if (!_renderLoopAttached) InitializeVisualizer();
        _sources.Clear();
        ClearSimulationLayers();
        _aspectRatioLocked = false;
        ApplyDimensions(144, 24, DefaultAspectRatio, persist: false);
        int width = GetReferenceSimulationEngine().Columns;
        int height = GetReferenceSimulationEngine().Rows;
        _effectiveLifeOpacity = _lifeOpacity = 1;

        var square = CaptureSource.CreateFile("square", "Square first child", height, height);
        square.BlendMode = BlendMode.Normal;
        square.LastFrame = new SourceFrame(new byte[4], 1, 1, null, height, height);
        var wide = CaptureSource.CreateFile("wide", "Wide second child", width, height);
        wide.BlendMode = BlendMode.Normal;
        var pixels = BuildSmokeSolidBgra(width, height, 0, 255, 0);
        for (int row = 0; row < height; row++)
        for (int col = 0; col < width / 10; col++)
        {
            int index = (row * width + col) * 4;
            pixels[index + 1] = 0;
            pixels[index + 2] = 255;
        }
        wide.LastFrame = new SourceFrame(pixels, width, height, null, width, height);
        var group = CaptureSource.CreateGroup("Camera");
        group.BlendMode = BlendMode.Normal;
        group.Children.AddRange([square, wide]);
        _sources.Add(group);

        var ratio = LayerGroupCanvas.ParseOrAuto("16:9");
        var resolution = LayerGroupCanvas.ParseOrAuto("320x180");
        if (ratio.IsAuto || ratio.FixedResolution || !resolution.FixedResolution ||
            LayerGroupCanvas.TryParse("0:9", out _) || LayerGroupCanvas.TryParse("4097x2160", out _))
            throw new InvalidOperationException("Group canvas input validation failed.");

        Check(default, height, height, showEdge: false);
        Check(ratio, width, height, showEdge: true);
        Check(resolution, 320, 180, showEdge: true);

        // Exercise inline recursion and verify simulation publication at the exact group resolution.
        var sim = CaptureSource.CreateSimulationGroup("Inline fixture");
        sim.Opacity = 0;
        sim.BlendMode = BlendMode.Normal;
        sim.SimulationLayers.Add(new SimulationLayerSpec
        {
            Id = Guid.NewGuid(), Name = "Life", LayerType = SimulationLayerType.Life,
            Enabled = true, LifeOpacity = 1, BlendMode = BlendMode.Normal
        });
        group.Children.Add(sim);
        ApplySimulationLayersFromSourceStack(fallbackToDefault: false);
        Check(resolution, 320, 180, showEdge: true);
        if (sim.LastFrame?.DownscaledWidth != 320 || sim.LastFrame.DownscaledHeight != 180)
            throw new InvalidOperationException("A simulation inside the group lost its fixed dimensions.");

        var portableGroup = CaptureSource.CreateGroup("Persisted group");
        portableGroup.GroupCanvas = resolution;
        portableGroup.Children.Add(CaptureSource.CreateColorPlane(0, 0, 0, "Procedural source"));
        var sourceConfigs = JsonSerializer.Deserialize<List<AppConfig.SourceConfig>>(
            JsonSerializer.Serialize(BuildSourceConfigs([portableGroup])))!;
        List<CaptureSource> autosave = [];
        RestoreSourceList(sourceConfigs, autosave, [], [], null);
        var project = LayerConfigFile.FromEditorSources(BuildLayerEditorSources([portableGroup], null), [], new LayerEditorProjectSettings());
        var model = LayerConfigFile.Parse(JsonSerializer.Serialize(project)).ToEditorSources().Single(source => source.IsGroup);
        if (autosave.Single().GroupCanvas != resolution || model.GroupCanvas != resolution ||
            LayerConfigFile.DuplicateLayer(model).GroupCanvas != resolution)
            throw new InvalidOperationException("The fixed canvas did not survive autosave, project load or duplication.");
        project.Sources[0].GroupCanvas = null;
        if (!LayerConfigFile.Parse(JsonSerializer.Serialize(project)).ToEditorSources().Single(source => source.IsGroup).GroupCanvas.IsAuto)
            throw new InvalidOperationException("An older group without canvas settings did not retain Auto.");

        Logger.Info("Layer Group canvas smoke passed: Auto, aspect lock and exact pixels, CPU/GPU, inline simulations, autosave, project files and duplication.");
        return true;

        void Check(LayerGroupCanvas canvas, int expectedWidth, int expectedHeight, bool showEdge)
        {
            group.GroupCanvas = canvas;
            CompositeCapturedGroups(_sources, animationTime: 0);
            if (group.LastFrame?.DownscaledWidth != expectedWidth || group.LastFrame.DownscaledHeight != expectedHeight)
                throw new InvalidOperationException($"Group canvas {canvas} did not render at {expectedWidth}x{expectedHeight}.");

            foreach (bool gpu in new[] { true, false })
            {
                byte[]? buffer = null;
                bool injected = false;
                int steps = 0;
                var frame = gpu
                    ? BuildInlineCompositeFrameGpu(_sources, ref buffer, true, 0, 0, ref injected, ref steps, includeCpuReadback: true)
                    : BuildInlineCompositeFrameCpu(_sources, ref buffer, true, 0, 0, ref injected, ref steps);
                if (frame == null || (gpu && frame.GpuSurface == null) || frame.DownscaledWidth != width || frame.DownscaledHeight != height)
                    throw new InvalidOperationException("The group changed the root output dimensions.");
                int edge = (height / 2 * width + 4) * 4;
                if (showEdge ? frame.Downscaled[edge + 2] < 200 : frame.Downscaled[edge + 1] < 200)
                    throw new InvalidOperationException($"Group canvas {canvas} lost the expected Fill framing (GPU={gpu}).");
            }
        }
    }
}
