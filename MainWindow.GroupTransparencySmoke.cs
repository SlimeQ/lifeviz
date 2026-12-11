using System;
using System.Collections.Generic;
using System.Linq;

namespace lifeviz;

public partial class MainWindow
{
    internal bool RunGroupTransparencySmoke(bool datamosh = false)
    {
        if (!_renderLoopAttached) InitializeVisualizer();
        _sources.Clear();
        ClearSimulationLayers();
        _passthroughEnabled = false;
        _invertComposite = false;
        _isPaused = false;
        _effectiveLifeOpacity = 1;
        ApplyDimensions(144, 24, DefaultAspectRatio, persist: false);
        int width = GetReferenceSimulationEngine().Columns;
        int height = GetReferenceSimulationEngine().Rows;
        byte[] pixels = new byte[width * height * 4];
        byte[] alphas = { 0, 64, 128, 255, 255 };
        for (int i = 0; i < width * height; i++)
        {
            int band = (i % width) * 5 / width;
            pixels[i * 4 + 2] = band == 4 ? (byte)0 : (byte)255;
            pixels[i * 4 + 3] = alphas[band];
        }

        var media = CaptureSource.CreateFile("group-alpha-fixture", "Alpha fixture", width, height);
        media.BlendMode = BlendMode.Normal;
        media.FitMode = FitMode.Stretch;
        media.Opacity = 0.75;
        media.LastFrame = new SourceFrame(pixels, width, height, null, width, height);
        var sim = CaptureSource.CreateSimulationGroup("Alpha Pixel Sort");
        sim.BlendMode = BlendMode.Normal;
        sim.SimulationLayers.Add(new SimulationLayerSpec
        {
            Id = Guid.NewGuid(), Kind = LayerEditorSimulationItemKind.Layer,
            LayerType = datamosh ? SimulationLayerType.Datamosh : SimulationLayerType.PixelSort,
            Name = datamosh ? "Datamosh" : "Pixel Sort", Enabled = true,
            BlendMode = BlendMode.Normal, LifeOpacity = 1,
            PixelSortCellWidth = 1, PixelSortCellHeight = 1
        });
        _sources.Add(media);
        _sources.Add(sim);
        ApplySimulationLayersFromSourceStack(fallbackToDefault: false);
        ConfigureSimulationLayerEngines(_configuredRows, _configuredDepth, _currentAspectRatio, randomize: false);
        foreach (var layer in EnumerateSimulationLeafLayers(_simulationLayers)) layer.TimeSinceLastStep = 1;

        bool injected = false;
        int stepped = 0;
        byte[]? gpuBuffer = null;
        var gpu = BuildInlineCompositeFrameGpu(_sources, ref gpuBuffer, true, 0, 1,
            ref injected, ref stepped, includeCpuReadback: true);
        if (gpu?.GpuSurface == null || gpu.Downscaled.Length != pixels.Length)
            throw new InvalidOperationException("Alpha smoke requires the real GPU inline path.");
        byte[] gpuPixels = gpu.Downscaled.ToArray();
        _isPaused = true;
        byte[]? cpuBuffer = null;
        var cpu = BuildInlineCompositeFrameCpu(_sources, ref cpuBuffer, true, 0, 0, ref injected, ref stepped);
        if (cpu == null) throw new InvalidOperationException("CPU inline alpha output unavailable.");

        void Check(byte[] actual, double groupOpacity, bool overBlue, string phase)
        {
            for (int i = 0; i < width * height; i++)
            {
                double alpha = pixels[i * 4 + 3] / 255.0 * media.Opacity * groupOpacity;
                double[] expected = { overBlue ? 255 * (1 - alpha) : 0, 0,
                    pixels[i * 4 + 2] * alpha, overBlue ? 255 : alpha * 255 };
                for (int c = 0; c < 4; c++)
                    if (Math.Abs(actual[i * 4 + c] - expected[c]) > 3)
                        throw new InvalidOperationException($"{phase}: pixel {i}, channel {c}: expected {expected[c]:0.##}, got {actual[i * 4 + c]}.");
            }
        }

        // Normal blends the resolved group over its input. Overlapping
        // translucent pixels accumulate alpha, just like ordinary scene layers.
        byte[] resolvedGroup = sim.LastFrame!.Downscaled.ToArray();
        Check(resolvedGroup, 1, false, "Resolved sim alpha");
        for (int i = 0; i < pixels.Length; i += 4)
        {
            double alpha = resolvedGroup[i + 3] / 255.0;
            for (int c = 0; c < 4; c++)
            {
                double expected = resolvedGroup[i + c] * (2 - alpha);
                if (Math.Abs(gpuPixels[i + c] - expected) > 3 ||
                    Math.Abs(cpu.Downscaled[i + c] - expected) > 3)
                    throw new InvalidOperationException($"Inline Normal group alpha mismatch at {i + c}.");
            }
        }
        gpuPixels = resolvedGroup;
        var background = CaptureSource.CreateFile("alpha-blue", "Blue", width, height);
        background.BlendMode = BlendMode.Normal;
        background.LastFrame = new SourceFrame(BuildSmokeSolidBgra(width, height, 255, 0, 0), width, height, null, width, height);
        // A resolved Sim Group and a Layer Group must both consume premultiplied
        // output correctly, including when the group itself is the first layer.
        foreach (var group in new[] { sim, CaptureSource.CreateGroup("Alpha container") })
        {
            group.BlendMode = BlendMode.Normal;
            group.FitMode = FitMode.Stretch;
            group.Opacity = 0.6;
            group.LastFrame = new SourceFrame(gpuPixels, width, height, null, width, height);
            foreach (bool overBlue in new[] { false, true })
            {
                var sources = overBlue ? new List<CaptureSource> { background, group } : new List<CaptureSource> { group };
                byte[]? result = null;
                using var gpuSource = new GpuSourceCompositor(this);
                var gpuBlend = gpuSource.BuildCompositeFrame(sources, ref result, true, 0, includeCpuReadback: true);
                if (gpuBlend?.GpuSurface == null) throw new InvalidOperationException("GPU group alpha blend unavailable.");
                Check(gpuBlend.Downscaled, group.Opacity, overBlue, "GPU group Normal");
                result = null;
                var cpuBlend = _inlineSourceCompositor.BuildCompositeFrame(sources, ref result, true, 0);
                if (cpuBlend == null) throw new InvalidOperationException("CPU group alpha blend unavailable.");
                Check(cpuBlend.Downscaled, group.Opacity, overBlue, "CPU group Normal");
            }
        }
        // Exercise the real recursive capture path, not a precomposed Normal fixture.
        // A default Additive child must not flatten alpha before its Normal parent
        // reaches the scene's lower blue layer, even through a nested group.
        var additive = CaptureSource.CreateFile("alpha-inner-additive", "Alpha Additive", width, height);
        additive.BlendMode = BlendMode.Additive;
        additive.FitMode = FitMode.Stretch;
        additive.Opacity = media.Opacity;
        additive.UsePinnedFrameForSmoke = true;
        additive.LastFrame = new SourceFrame(pixels, width, height, null, width, height);
        var faded = CaptureSource.CreateFile("alpha-inner-faded", "Zero-opacity Multiply", width, height);
        faded.BlendMode = BlendMode.Multiply;
        faded.FitMode = FitMode.Stretch;
        faded.Opacity = 0;
        faded.UsePinnedFrameForSmoke = true;
        faded.LastFrame = new SourceFrame(
            BuildSmokeSolidBgra(width, height, 0, 255, 0), width, height, null, width, height);
        var inner = CaptureSource.CreateGroup("Nested Additive group");
        inner.BlendMode = BlendMode.Additive;
        inner.FitMode = FitMode.Stretch;
        inner.Children.Add(additive);
        inner.Children.Add(faded);
        var outer = CaptureSource.CreateGroup("Normal group with Additive child");
        outer.BlendMode = BlendMode.Normal;
        outer.FitMode = FitMode.Stretch;
        outer.Opacity = 0.6;
        outer.Children.Add(inner);
        background.UsePinnedFrameForSmoke = true;

        var nestedStack = new List<CaptureSource> { background, outer };
        CaptureSourceList(nestedStack, animationTime: 0);
        Check(outer.LastFrame?.Downscaled ?? throw new InvalidOperationException("Nested group capture missing."),
            1, false, "Recursive Normal group capture");

        byte[]? coverageBuffer = null;
        var cpuCovered = _inlineSourceCompositor.BuildCompositeFrame(inner.Children, ref coverageBuffer,
            useEngineDimensions: false, animationTime: 0, preserveGroupCoverage: true);
        Check(cpuCovered?.Downscaled ?? throw new InvalidOperationException("CPU group coverage output missing."),
            1, false, "CPU child Additive/zero-opacity Multiply coverage");

        byte[]? cpuNestedBuffer = null;
        var cpuNested = BuildInlineCompositeFrameCpu(nestedStack, ref cpuNestedBuffer, true, 0, 0, ref injected, ref stepped);
        Check(cpuNested?.Downscaled ?? throw new InvalidOperationException("CPU inline nested group missing."),
            outer.Opacity, true, "CPU inline nested Normal group");
        byte[]? gpuNestedBuffer = null;
        var gpuNested = BuildInlineCompositeFrameGpu(nestedStack, ref gpuNestedBuffer, true, 0, 0, ref injected, ref stepped,
            includeCpuReadback: true);
        if (gpuNested?.GpuSurface == null)
            throw new InvalidOperationException("Nested group alpha smoke requires the real GPU inline path.");
        Check(gpuNested.Downscaled, outer.Opacity, true, "GPU inline nested Normal group");

        // A full-frame Multiply source modulates only the backdrop color;
        // it does not paint into holes or thicken a translucent edge.
        faded.Opacity = 0.5;
        void CheckMultiplyOverlap(byte[] composite, string phase)
        {
            for (int i = 0; i < width * height; i++)
            {
                double underAlpha = pixels[i * 4 + 3] / 255.0 * additive.Opacity;
                double[] expected = { 0, 0,
                    pixels[i * 4 + 2] * underAlpha * 0.5, 255 * underAlpha };
                for (int c = 0; c < 4; c++)
                    if (Math.Abs(composite[i * 4 + c] - expected[c]) > 3)
                        throw new InvalidOperationException($"{phase}: unexpected byte at {i * 4 + c}.");
            }
        }
        coverageBuffer = null;
        var cpuOverlap = _inlineSourceCompositor.BuildCompositeFrame(inner.Children, ref coverageBuffer,
            useEngineDimensions: false, animationTime: 0, preserveGroupCoverage: true);
        CheckMultiplyOverlap(cpuOverlap?.Downscaled ?? throw new InvalidOperationException("CPU Multiply coverage missing."),
            "CPU Multiply overlap");
        coverageBuffer = null;
        using (var gpuOverlapCompositor = new GpuSourceCompositor(this))
        {
            var gpuOverlap = gpuOverlapCompositor.BuildCompositeFrame(inner.Children, ref coverageBuffer,
                useEngineDimensions: false, animationTime: 0, includeCpuReadback: true, preserveGroupCoverage: true);
            if (gpuOverlap?.GpuSurface == null)
                throw new InvalidOperationException("GPU Multiply coverage missing.");
            CheckMultiplyOverlap(gpuOverlap.Downscaled, "GPU Multiply overlap");
        }
        // Top-level artistic blends still use their historical opacity/RGB semantics.
        byte[]? legacyBuffer = null;
        var legacy = _inlineSourceCompositor.BuildCompositeFrame(new List<CaptureSource> { additive },
            ref legacyBuffer, useEngineDimensions: false, animationTime: 0);
        if (legacy == null || legacy.Downscaled[3] != 255 || legacy.Downscaled[2] < 180)
            throw new InvalidOperationException("Top-level Additive must not inherit Normal group coverage.");
        // A transparent image border also exercises Fill/Stretch's clamped edge sampling.
        for (int row = 0; row < height; row++)
            for (int col = 0; col < width; col++)
                if (row < 4 || col < 4 || row >= height - 4 || col >= width - 4)
                    pixels[(row * width + col) * 4 + 3] = 0;
        media.Animations.Add(new LayerAnimation { Type = AnimationType.DvdBounce, DvdScale = 0.25, Loop = AnimationLoop.PingPong });
        var dvdGroup = CaptureSource.CreateGroup("DVD Bounce group");
        dvdGroup.BlendMode = BlendMode.Normal;
        dvdGroup.FitMode = FitMode.Stretch;
        foreach (var fit in new[] { FitMode.Fit, FitMode.Fill, FitMode.Stretch })
        foreach (double time in new[] { 0.0, 1.7, 6.3 })
        {
            media.FitMode = fit;
            using var childGpu = new GpuSourceCompositor(this);
            using var outerGpu = new GpuSourceCompositor(this);
            foreach (bool useGpu in new[] { false, true })
            {
                CompositeFrame Compose(List<CaptureSource> sources, bool child)
                {
                    byte[]? buffer = null;
                    return (useGpu
                        ? (child ? childGpu : outerGpu).BuildCompositeFrame(sources, ref buffer, true, time, includeCpuReadback: true)
                        : _inlineSourceCompositor.BuildCompositeFrame(sources, ref buffer, true, time))
                        ?? throw new InvalidOperationException("DVD Bounce composite unavailable.");
                }
                var child = Compose(new List<CaptureSource> { media }, true);
                dvdGroup.LastFrame = new SourceFrame(child.Downscaled, width, height, null, width, height);
                byte[] grouped = Compose(new List<CaptureSource> { background, dvdGroup }, false).Downscaled.ToArray();
                byte[] direct = Compose(new List<CaptureSource> { background, media }, false).Downscaled;
                int revealedBlue = 0;
                int visibleImage = 0;
                for (int i = 0; i < pixels.Length; i += 4)
                {
                    for (int c = 0; c < 4; c++)
                        if (Math.Abs(grouped[i + c] - direct[i + c]) > 3)
                            throw new InvalidOperationException($"DVD Bounce grouped/direct mismatch: gpu={useGpu}, time={time}, byte={i+c}.");
                    if (grouped[i] == 255 && grouped[i + 2] == 0) revealedBlue++;
                    if (grouped[i + 2] > 100) visibleImage++;
                }
                if (revealedBlue < width * height * 0.9 || visibleImage < 20)
                    throw new InvalidOperationException($"DVD Bounce coverage wrong: blue={revealedBlue}, visible={visibleImage}.");
            }
        }
        CheckMilkDropGroupMultiplySmoke(width, height);
        CheckSiblingGroupOpacitySmoke(width, height);
        Logger.Info("Group transparency smoke passed: transparent/partial/opaque black pixels, Pixel Sort, CPU/GPU, first-layer and Normal over blue, media/group opacity, nested Additive coverage, moving DVD Bounce grouped/direct parity.");
        return true;
    }

    private void CheckMilkDropGroupMultiplySmoke(int width, int height)
    {
        var background = MakeLayer("Outside backdrop", new byte[] {36, 50, 28}, false);
        var lower = MakeLayer("Earlier sibling", new byte[] {200, 100, 40}, true);
        var milk = CreateProjectMSource(new ProjectMSettings(), "Pinned MilkDrop frame");
        milk.BlendMode = BlendMode.Multiply;
        milk.LastFrame = new SourceFrame(MakePixels(new byte[] {128, 64, 192}, false), width, height, null, width, height);
        milk.UsePinnedFrameForSmoke = true;
        var group = CaptureSource.CreateGroup("Independent composite");
        group.FitMode = FitMode.Stretch;
        group.Opacity = 0.5;
        group.Children.Add(lower);
        group.Children.Add(milk);

        byte[] MakePixels(byte[] rgb, bool bands)
        {
            var output = new byte[width * height * 4];
            for (int y = 0; y < height; y++)
            for (int x = 0; x < width; x++)
            {
                int i = (y * width + x) * 4;
                output[i] = rgb[0]; output[i+1] = rgb[1]; output[i+2] = rgb[2];
                output[i+3] = !bands ? (byte)255 : x < width/3 ? (byte)0 : x < 2*width/3 ? (byte)128 : (byte)255;
            }
            return output;
        }
        CaptureSource MakeLayer(string name, byte[] rgb, bool bands)
        {
            var s = CaptureSource.CreateFile("multiply-smoke", name, width, height);
            s.BlendMode = BlendMode.Normal;
            s.FitMode = FitMode.Stretch;
            s.LastFrame = new SourceFrame(MakePixels(rgb, bands), width, height, null, width, height);
            s.UsePinnedFrameForSmoke = true;
            return s;
        }
        void Check(byte[] bytes, BlendMode mode, string path, bool internalGroup)
        {
            double[] external = {36, 50, 28}, backdrop = {200, 100, 40}, milkdrop = {128, 64, 192};
            foreach (var (x, coverage) in new[] { (width / 6, 0.0), (width / 2, 128.0 / 255), (width * 5 / 6, 1.0) })
            {
                int at = ((height / 2) * width + x) * 4;
                for (int channel = 0; channel < 3; channel++)
                {
                    double inside = backdrop[channel] * (1 - milk.Opacity * (1 - milkdrop[channel] / 255));
                    double outside = external[channel];
                    double amount = group.Opacity * coverage;
                    double expected = internalGroup ? inside * coverage : mode switch
                    {
                        BlendMode.Additive => outside + inside * amount,
                        BlendMode.Multiply => outside * (1 - amount * (1 - inside / 255)),
                        _ => outside * (1 - amount) + inside * amount
                    };
                    if (Math.Abs(bytes[at + channel] - expected) > 3 ||
                        Math.Abs(bytes[at + 3] - (internalGroup ? 255 * coverage : 255)) > 1)
                        throw new InvalidOperationException($"MilkDrop group {mode}/{path} coverage {coverage:0.00}, channel {channel}: got {bytes[at + channel]}, expected {expected:0.0}.");
                }
            }
        }

        var stack = new List<CaptureSource> { background, group };
        foreach (var mode in new[] { BlendMode.Normal, BlendMode.Additive, BlendMode.Multiply })
        foreach (double opacity in new[] { 0.0, 0.5, 1.0 })
        {
            group.BlendMode = mode;
            milk.Opacity = opacity;
            CaptureSourceList(stack, animationTime: 0);
            Check(group.LastFrame?.Downscaled ?? throw new InvalidOperationException("Group capture unavailable."), mode, "captured group", true);
            byte[]? buffer = null;
            bool injected = false;
            int stepped = 0;
            var ordinary = BuildCompositeFrame(stack, ref buffer, true, 0, includeCpuReadback: true);
            Check(ordinary?.Downscaled ?? throw new InvalidOperationException("Ordinary program composite unavailable."), mode, "program", false);
            buffer = null;
            var inlineCpu = BuildInlineCompositeFrameCpu(stack, ref buffer, true, 0, 0, ref injected, ref stepped);
            Check(inlineCpu?.Downscaled ?? throw new InvalidOperationException("CPU composite unavailable."), mode, "inline CPU", false);
            buffer = null;
            var inlineGpu = BuildInlineCompositeFrameGpu(stack, ref buffer, true, 0, 0, ref injected, ref stepped,
                includeCpuReadback: true);
            if (inlineGpu?.GpuSurface == null) throw new InvalidOperationException("D3D11 composite unavailable.");
            Check(inlineGpu.Downscaled, mode, "inline GPU", false);
        }
        // A pure black group still darkens opaque pixels. Its holes are neutral,
        // and the backdrop keeps its exact alpha when the group is nested.
        var black = MakeLayer("Black with transparent bands", new byte[] {0, 0, 0}, true);
        var mask = CaptureSource.CreateGroup("Outer Multiply alpha bands");
        mask.BlendMode = BlendMode.Multiply;
        mask.FitMode = FitMode.Stretch;
        mask.Children.Add(black);
        var nested = CaptureSource.CreateGroup("Parent with translucent backdrop");
        nested.BlendMode = BlendMode.Normal;
        nested.FitMode = FitMode.Stretch;
        nested.Children.Add(lower);
        nested.Children.Add(mask);
        var nestedStack = new List<CaptureSource> { nested };
        CaptureSourceList(nestedStack, animationTime: 0);

        void CheckBlackFilter(byte[] pixels, bool translucentBackdrop)
        {
            double[] backdrop = translucentBackdrop ? new[] {200.0, 100.0, 40.0} : new[] {36.0, 50.0, 28.0};
            foreach (var (x, amount) in new[] { (width / 6, 0.0), (width / 2, 128.0 / 255), (width * 5 / 6, 1.0) })
            {
                int at = ((height / 2) * width + x) * 4;
                double alpha = translucentBackdrop ? amount : 1.0;
                if (Math.Abs(pixels[at + 3] - alpha * 255) > 1)
                    throw new InvalidOperationException($"Black Multiply changed backdrop alpha at {x}: {pixels[at + 3]}.");
                for (int c = 0; c < 3; c++)
                    if (Math.Abs(pixels[at + c] - backdrop[c] * alpha * (1 - amount)) > 3)
                        throw new InvalidOperationException($"Black Multiply changed a transparent source pixel or failed to darken a covered one at {x}/{c}.");
            }
        }

        CheckBlackFilter(nested.LastFrame!.Downscaled, translucentBackdrop: true);
        foreach (bool inline in new[] { false, true })
        {
            byte[]? cpuBuffer = null, gpuBuffer = null;
            bool injected = false;
            int stepped = 0;
            var blackStack = new List<CaptureSource> { background, mask };
            var cpu = inline ? BuildInlineCompositeFrameCpu(blackStack, ref cpuBuffer, true, 0, 0, ref injected, ref stepped)
                : _inlineSourceCompositor.BuildCompositeFrame(blackStack, ref cpuBuffer, true, 0);
            using var gpuSource = new GpuSourceCompositor(this);
            var gpu = inline ? BuildInlineCompositeFrameGpu(blackStack, ref gpuBuffer, true, 0, 0, ref injected, ref stepped, includeCpuReadback: true)
                : gpuSource.BuildCompositeFrame(blackStack, ref gpuBuffer, true, 0, includeCpuReadback: true);
            if (cpu == null || gpu?.GpuSurface == null) throw new InvalidOperationException("Black Multiply compositors unavailable.");
            CheckBlackFilter(cpu.Downscaled, translucentBackdrop: false);
            CheckBlackFilter(gpu.Downscaled, translucentBackdrop: false);
        }

        // A first enabled Multiply layer has no backdrop, even at full opacity.
        milk.Opacity = 1;
        lower.Enabled = false;
        group.BlendMode = BlendMode.Normal;
        CaptureSourceList(stack, animationTime: 0);
        if (group.LastFrame == null || group.LastFrame.Downscaled.Any(value => value != 0))
            throw new InvalidOperationException("Multiply with no enabled backdrop must have zero color and alpha.");
        Logger.Info("MilkDrop Multiply: coverage retained at 0/50/100% in child, nested group, and independent outer blends.");
    }


    private void CheckSiblingGroupOpacitySmoke(int width, int height)
    {
        var lower = MakeGroup("Earlier group", 120, 70, 30);
        var upper = MakeGroup("Later group", 30, 110, 200);
        var stack = new List<CaptureSource> { lower, upper };
        // A media-only subtree must still resolve when an adjacent Sim Group
        // causes the whole scene to skip capture-time group snapshots.
        var nested = CaptureSource.CreateGroup("Nested media");
        nested.BlendMode = BlendMode.Normal;
        nested.Children.Add(lower.Children.Single());
        lower.Children[0] = nested;
        var disabledSim = CaptureSource.CreateSimulationGroup("Nested inline path");
        disabledSim.Enabled = false;
        foreach (bool nestedInline in new[] { false, true })
        {
            // Force recursive inline rendering without introducing another visual
            // effect. The parent is already holding its lower group when this runs.
            if (nestedInline) upper.Children.Add(disabledSim);
            foreach (var mode in new[] { BlendMode.Normal, BlendMode.Additive, BlendMode.Multiply })
            foreach (double opacity in new[] { 0.0, 0.5, 1.0 })
            {
                upper.BlendMode = mode;
                upper.Opacity = opacity;
                CaptureSourceList(stack, animationTime: 0);
                byte[]? ordinary = null, cpu = null, gpu = null;
                bool injected = false;
                int stepped = 0;
                var program = BuildCompositeFrame(stack, ref ordinary, true, 0, includeCpuReadback: true);
                bool removed = false;
                CaptureSourceList(stack, 0, ref removed, inlineGroups: true);
                if (lower.LastFrame != null || nested.LastFrame != null || upper.LastFrame != null)
                    throw new InvalidOperationException("Inline capture reused stale group frames.");
                var inlineCpu = BuildInlineCompositeFrameCpu(stack, ref cpu, true, 0, 0, ref injected, ref stepped);
                var inlineGpu = BuildInlineCompositeFrameGpu(stack, ref gpu, true, 0, 0, ref injected, ref stepped,
                    includeCpuReadback: true);
                if (inlineGpu?.GpuSurface == null) throw new InvalidOperationException("Sibling Group smoke requires D3D11.");
                Check(program?.Downscaled, "ordinary program");
                Check(inlineCpu?.Downscaled, "inline CPU");
                Check(inlineGpu.Downscaled, "inline GPU");

                void Check(byte[]? pixels, string path)
                {
                    if (pixels == null) throw new InvalidOperationException($"Missing {path} output.");
                    int at = ((height / 2) * width + (width / 2)) * 4;
                    double[] earlier = {120, 70, 30}, later = {30, 110, 200};
                    for (int c = 0; c < earlier.Length; c++)
                    {
                        double expected = mode switch
                        {
                            BlendMode.Additive => earlier[c] + later[c] * opacity,
                            BlendMode.Multiply => earlier[c] * (1 - opacity * (1 - later[c] / 255)),
                            _ => earlier[c] * (1 - opacity) + later[c] * opacity
                        };
                        if (Math.Abs(pixels[at + c] - expected) > 2 || pixels[at + 3] != 255)
                            throw new InvalidOperationException($"Sibling Group {path}, nested={nestedInline}, {mode} at {opacity:P0}, channel {c}: got {pixels[at+c]}, alpha {pixels[at+3]}, expected {expected:0.##} / 255.");
                    }
                }
            }
        }
        Logger.Info("Sibling Group opacity passed at 0%, 50%, 100% for Normal/Additive/Multiply in ordinary, CPU and D3D11 inline composition, including nested inline.");

        CaptureSource MakeGroup(string name, byte b, byte g, byte r)
        {
            var file = CaptureSource.CreateFile("sibling-group-opacity-fixture", name + " pixels", width, height);
            file.UsePinnedFrameForSmoke = true;
            file.FitMode = FitMode.Stretch;
            file.BlendMode = BlendMode.Normal;
            file.LastFrame = new SourceFrame(BuildSmokeSolidBgra(width, height, b, g, r), width, height, null, width, height);
            var group = CaptureSource.CreateGroup(name);
            group.FitMode = FitMode.Stretch;
            group.Children.Add(file);
            return group;
        }
    }
}
