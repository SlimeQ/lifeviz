using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace lifeviz;

public partial class MainWindow
{
    private LayerEditorSource ValidateGroupTakeoverForSmoke(string videoPath, string secondPath)
    {
        using var firstSession = new FileCaptureService.AutoClipSession([videoPath], 0.8, 0.8, 0.25, 0.25);
        using var secondSession = new FileCaptureService.AutoClipSession([secondPath], 0.8, 0.8, 0.25, 0.25);
        firstSession.SetOfflineRenderMode(true, 30);
        secondSession.SetOfflineRenderMode(true, 30);
        var first = CaptureSource.CreateAutoClip(firstSession, 0.8, 0.8, 0.25, 0.25);
        var second = CaptureSource.CreateAutoClip(secondSession, 0.8, 0.8, 0.25, 0.25);
        first.AutoClipFadeSeconds = second.AutoClipFadeSeconds = 0.2;
        first.VisibilityGroup = "show";

        var nested = CaptureSource.CreateGroup("Nested clips");
        nested.Children.Add(second);
        var local = CaptureSource.CreateColorPlane(255, 0, 0, "Overlay in the takeover");
        local.VisibilityGroup = "show";
        var group = CaptureSource.CreateGroup("Group takeover");
        group.AutoClipTakeover = true;
        group.VisibilityGroup = "SHOW";
        group.Children.AddRange([first, local, nested]);
        var parent = CaptureSource.CreateGroup("Parent wrapper");
        parent.VisibilityGroup = "show";
        parent.Children.Add(group);
        var fallback = CaptureSource.CreateColorPlane(0, 0, 255, "Fallback");
        fallback.VisibilityGroup = "show";
        var otherFallback = CaptureSource.CreateColorPlane(0, 255, 0, "Another group fallback");
        otherFallback.VisibilityGroup = "elsewhere";
        var stack = new List<CaptureSource> { fallback, parent, otherFallback };

        UpdateVisibilityGroups(stack);
        Check(fallback.VisibilityOpacity == 1, "A group with no playing clips hid its fallback.");

        double firstFade = AdvanceTo(firstSession, first, value => value > 0.05 && value < 0.95);
        UpdateVisibilityGroups(stack);
        Check(Math.Abs(fallback.VisibilityOpacity - (1 - firstFade)) < 0.00001 &&
            group.VisibilityOpacity == 1 && parent.VisibilityOpacity == 1 &&
            first.VisibilityOpacity == 1 && local.VisibilityOpacity == 1 && otherFallback.VisibilityOpacity == 1,
            "A group did not use its unarmed child's fade or faded members of its own branch.");

        AdvanceTo(secondSession, second, value => value == 1);
        UpdateVisibilityGroups(stack);
        Check(fallback.VisibilityOpacity == 0, "A nested clip did not contribute the strongest fade.");

        second.SuppressedByLayerSwitcher = true;
        UpdateVisibilityGroups(stack);
        Check(Math.Abs(fallback.VisibilityOpacity - (1 - firstFade)) < 0.00001,
            "A suppressed switcher branch still contributed to the group takeover.");
        second.SuppressedByLayerSwitcher = false;
        first.Enabled = false;
        UpdateVisibilityGroups(stack);
        Check(fallback.VisibilityOpacity == 0, "The group lost its takeover while another clip was playing.");

        nested.AutoClipTakeover = true;
        nested.VisibilityGroup = "elsewhere";
        UpdateVisibilityGroups(stack);
        Check(fallback.VisibilityOpacity == 0 && otherFallback.VisibilityOpacity == 0 && local.VisibilityOpacity == 1,
            "Nested takeovers did not coordinate their own visibility names.");

        second.Opacity = 0;
        UpdateVisibilityGroups(stack);
        Check(fallback.VisibilityOpacity == 1 && otherFallback.VisibilityOpacity == 1,
            "A zero-opacity child did not release the affected visibility groups.");
        second.Opacity = 1;
        AdvanceTo(secondSession, second, value => value == 0);
        UpdateVisibilityGroups(stack);
        Check(fallback.VisibilityOpacity == 1 && otherFallback.VisibilityOpacity == 1,
            "The last child entering its playback gap did not restore the fallback.");

        var saved = JsonSerializer.Deserialize<List<AppConfig.SourceConfig>>(JsonSerializer.Serialize(BuildSourceConfigs([group])))!;
        var restored = CaptureSource.CreateGroup("Restored group");
        ApplySourceSettings(restored, saved.Single());
        Check(restored.AutoClipTakeover && restored.VisibilityGroup == "SHOW", "Autosave lost the group takeover setting.");
        _sources.Add(restored);
        try
        {
            UpdateSourceVisibilityFromEditor(restored.Id, " SHOW ", false);
            Check(!restored.AutoClipTakeover, "The live group takeover toggle could not turn off.");
            UpdateSourceVisibilityFromEditor(restored.Id, " SHOW ", true);
            Check(restored.AutoClipTakeover && restored.VisibilityGroup == "SHOW", "The live group takeover toggle could not turn on.");
        }
        finally { _sources.Remove(restored); }
        var project = LayerConfigFile.FromEditorSources(BuildLayerEditorSources([group], null), [], new LayerEditorProjectSettings());
        var model = JsonSerializer.Deserialize<LayerConfigFile>(JsonSerializer.Serialize(project))!.ToEditorSources()
            .Single(source => source.IsGroup);
        restored.AutoClipTakeover = false;
        ApplySourceModel(restored, model);
        Check(model.AutoClipTakeover && restored.AutoClipTakeover, "The group takeover was lost on scene export or apply.");
        return model;

        static double AdvanceTo(FileCaptureService.AutoClipSession session, CaptureSource source, Func<double, bool> ready)
        {
            for (int i = 0; i < 60; i++)
            {
                var decoded = session.CaptureFrame(16, 16, FitMode.Stretch, includeSource: false);
                if (decoded is { } frame)
                    source.LastFrame = new SourceFrame(frame.OverlayDownscaled, 16, 16, null, 16, 16);
                double fade = session.GetVisualOpacity(source.AutoClipFadeSeconds);
                if (ready(fade)) return fade;
            }
            throw new InvalidOperationException("Could not reach the expected group takeover phase.");
        }

        static void Check(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException(message);
        }
    }

    internal bool RunAutoClipTakeoverSmoke(string videoPath)
    {
        static void Require(bool value, string message)
        {
            if (!value) throw new InvalidOperationException(message);
        }

        videoPath = Path.GetFullPath(videoPath);
        string secondPath = Path.Combine(Path.GetTempPath(), $"lifeviz-takeover-{Guid.NewGuid():N}{Path.GetExtension(videoPath)}");
        File.Copy(videoPath, secondPath);
        try
        {
            ValidateAutoClipEditingForSmoke(videoPath, secondPath);
            using var session = new FileCaptureService.AutoClipSession(new[] { videoPath, secondPath }, 0.2, 0.2, 0.2, 0.2);
            session.SetLoopSelectedFile(true); // Whole-file mode must override timed looping.
            session.SetPlaybackOptions(startWithDelay: true, playInOrder: true, playWholeFile: true);
            session.SetOfflineRenderMode(true, 30);

            var background = CaptureSource.CreateColorPlane(10, 20, 30, "Fractal stand-in");
            var movie = CaptureSource.CreateColorPlane(90, 0, 0, "Movie stand-in");
            movie.BlendMode = BlendMode.Additive;
            movie.VisibilityGroup = "show";
            var shortClip = CaptureSource.CreateColorPlane(0, 80, 0, "Short clip stand-in");
            shortClip.VisibilityGroup = "SHOW";
            shortClip.Opacity = 0.5;
            var longClip = CaptureSource.CreateAutoClip(session, 0.2, 0.2, 0.2, 0.2);
            longClip.VisibilityGroup = "show";
            longClip.AutoClipTakeover = true;
            longClip.AutoClipStartWithDelay = true;
            longClip.AutoClipPlayInOrder = true;
            longClip.AutoClipPlayWholeFile = true;
            longClip.AutoClipFadeSeconds = 0.1;
            longClip.BlendMode = BlendMode.Normal;
            longClip.FitMode = FitMode.Stretch;
            var logo = CaptureSource.CreateColorPlane(0, 0, 40, "Logo stand-in");
            logo.Opacity = 0.25;
            var foreground = CaptureSource.CreateGroup("Foreground");
            foreground.VisibilityGroup = "SHOW"; // The controller's group must stay visible.
            var djLoops = CaptureSource.CreateGroup("DJ loops");
            djLoops.SwitchChildren = true;
            djLoops.Children.Add(shortClip);
            foreground.Children.AddRange([longClip, djLoops]);
            var stack = new List<CaptureSource> { background, movie, foreground, logo };
            // Keep the test pattern transparent, while FFmpeg supplies the actual
            // decoder status and clip envelope for each offline tick.
            longClip.UsePinnedFrameForSmoke = true;
            var transparent = new SourceFrame(new byte[16 * 16 * 4], 16, 16, null, 16, 16);
            longClip.LastFrame = transparent;
            var cpu = new CpuSourceCompositor(this);
            var phases = new List<string>();
            bool sawPeak = false, sawFade = false, sawReturn = false;
            double largestRemaining = 0;
            byte[]? firstGap = null;
            byte[]? cpuBuffer = null, gpuBuffer = null;
            int gpuPassesBefore = GetGpuSourceCompositePassCount();

            // The fixture is a one-second video: sample five complete clip/gap cycles.
            for (int tick = 0; tick < 190; tick++)
            {
                var decoded = session.CaptureFrame(16, 16, FitMode.Stretch, includeSource: false);
                if (decoded.HasValue && (phases.Count == 0 || phases[^1] != session.CurrentFramePath))
                    phases.Add(session.CurrentFramePath!);
                largestRemaining = Math.Max(largestRemaining, session.GetCurrentPhaseRemainingForSmoke() ?? 0);
                Require(!CaptureSourceList(stack, animationTime: 0), "Capture removed a test layer.");
                double envelope = session.GetVisualOpacity(longClip.AutoClipFadeSeconds);
                Require(Math.Abs(movie.VisibilityOpacity - (1 - envelope)) < 0.00001, "Movie must follow the inverse clip envelope.");
                Require(movie.VisibilityOpacity == shortClip.VisibilityOpacity, "Case-insensitive group members must switch together.");
                Require(background.VisibilityOpacity == 1 && logo.VisibilityOpacity == 1, "Independent background/logo were suppressed.");
                Require(longClip.VisibilityOpacity == 1 && foreground.VisibilityOpacity == 1,
                    "Takeover must keep its own group visible.");
                Require(djLoops.VisibilityOpacity == 1, "An unassigned parent group was suppressed.");
                Require(movie.Enabled && shortClip.Enabled, "Takeover must not disable playback.");

                var cpuFrame = cpu.BuildCompositeFrame(stack, ref cpuBuffer, useEngineDimensions: false, animationTime: 0);
                var gpuFrame = BuildCompositeFrame(stack, ref gpuBuffer, useEngineDimensions: false, animationTime: 0, includeCpuReadback: true);
                Require(cpuFrame != null && gpuFrame != null, "Missing composite.");
                int center = ((cpuFrame!.DownscaledHeight / 2) * cpuFrame.DownscaledWidth + cpuFrame.DownscaledWidth / 2) * 4;
                int gpuCenter = ((gpuFrame!.DownscaledHeight / 2) * gpuFrame.DownscaledWidth + gpuFrame.DownscaledWidth / 2) * 4;
                for (int channel = 0; channel < 4; channel++)
                    Require(Math.Abs(cpuFrame.Downscaled[center + channel] - gpuFrame.Downscaled[gpuCenter + channel]) <= 2, "CPU/GPU takeover pixels disagree.");

                if (tick < 6) Require(envelope == 0 && !decoded.HasValue, "Initial delay did not hold the first clip.");
                if (envelope == 0 && firstGap == null) firstGap = cpuFrame.Downscaled.Skip(center).Take(4).ToArray();
                if (envelope > 0.01 && envelope < 0.99 && !sawFade)
                {
                    djLoops.VisibilityGroup = "show";
                    UpdateVisibilityGroups(stack);
                    Require(djLoops.VisibilityOpacity == movie.VisibilityOpacity && shortClip.VisibilityOpacity == 1,
                        "A fallback group and child with the same label must fade once.");
                    djLoops.VisibilityGroup = string.Empty;
                    UpdateVisibilityGroups(stack);

                    bool injected = false;
                    int stepped = 0;
                    byte[]? inlineCpuBuffer = null, inlineGpuBuffer = null;
                    var inlineCpu = BuildInlineCompositeFrameCpu(stack, ref inlineCpuBuffer, false, 0, 0, ref injected, ref stepped);
                    var inlineGpu = BuildInlineCompositeFrameGpu(stack, ref inlineGpuBuffer, false, 0, 0, ref injected, ref stepped,
                        includeCpuReadback: true);
                    Require(inlineCpu != null && inlineGpu?.GpuSurface != null, "The inline renderers did not composite the nested scene.");
                    CheckCenter(inlineCpu!, cpuFrame);
                    CheckCenter(inlineGpu!, gpuFrame);

                    static void CheckCenter(CompositeFrame inline, CompositeFrame reference)
                    {
                        int start = (inline.DownscaledHeight / 2 * inline.DownscaledWidth + inline.DownscaledWidth / 2) * 4;
                        int expected = (reference.DownscaledHeight / 2 * reference.DownscaledWidth + reference.DownscaledWidth / 2) * 4;
                        for (int channel = 0; channel < 4; channel++)
                            Require(Math.Abs(inline.Downscaled[start + channel] - reference.Downscaled[expected + channel]) <= 2,
                                "An inline renderer changed the scene-wide takeover weights.");
                    }
                }
                if (envelope >= 0.999)
                {
                    sawPeak = true;
                    // Transparent takeover + independent logo over the original background.
                    Require(cpuFrame.Downscaled[center + 2] <= 8 && cpuFrame.Downscaled[center + 1] <= 16, "Movie/short clip leaked through takeover transparency.");

                    longClip.Enabled = false;
                    UpdateVisibilityGroups(stack);
                    Require(movie.VisibilityOpacity == 1, "Disabling takeover must restore fallback.");
                    longClip.Enabled = true;
                    longClip.HasError = true;
                    UpdateVisibilityGroups(stack);
                    Require(movie.VisibilityOpacity == 1, "Failed takeover must restore fallback.");
                    longClip.HasError = false;
                    foreground.Enabled = false;
                    UpdateVisibilityGroups(stack);
                    Require(movie.VisibilityOpacity == 1, "A disabled parent must release the fallback.");
                    foreground.Enabled = true;
                    longClip.SuppressedByLayerSwitcher = true;
                    UpdateVisibilityGroups(stack);
                    Require(movie.VisibilityOpacity == 1 && shortClip.VisibilityOpacity == 1,
                        "An inactive Layer Switcher clip must release cross-branch fallbacks.");
                    longClip.SuppressedByLayerSwitcher = false;
                    longClip.LastFrame = null;
                    UpdateVisibilityGroups(stack);
                    Require(movie.VisibilityOpacity == 1, "A clip without a published frame must release the fallback.");
                    longClip.LastFrame = transparent;
                }
                sawFade |= envelope > 0.01 && envelope < 0.99;
                if (sawPeak && envelope == 0)
                {
                    sawReturn = true;
                    Require(firstGap!.SequenceEqual(cpuFrame.Downscaled.Skip(center).Take(4)), "Fallback did not return to its authored compositing.");
                }
            }
            Require(sawPeak && sawFade && sawReturn, "Did not observe fade, takeover, and return.");
            Require(largestRemaining >= 0.9, "Whole-file mode used the 0.2-second clip window.");
            Require(phases.Count >= 4 && phases.Select((path, i) => path == (i % 2 == 0 ? videoPath : secondPath)).All(value => value), "List order did not cycle through both files.");
            Require(GetGpuSourceCompositePassCount() > gpuPassesBefore, "GPU validation fell back to CPU.");

            var serialized = JsonSerializer.Serialize(BuildSourceConfigs(stack));
            var saved = JsonSerializer.Deserialize<List<AppConfig.SourceConfig>>(serialized)!;
            var restored = CaptureSource.CreateAutoClip(session, 0.2, 0.2, 0.2, 0.2);
            ApplySourceSettings(restored, saved[2].Children[0]);
            Require(restored.VisibilityGroup == "show" && restored.AutoClipTakeover && restored.AutoClipStartWithDelay && restored.AutoClipPlayInOrder && restored.AutoClipPlayWholeFile, "App config lost playback/visibility options.");
            var editorModels = BuildLayerEditorSources(stack, null);
            var file = LayerConfigFile.FromEditorSources(editorModels, Array.Empty<LayerEditorSimulationLayer>(), new LayerEditorProjectSettings());
            var roundTrip = JsonSerializer.Deserialize<LayerConfigFile>(JsonSerializer.Serialize(file))!.ToEditorSources();
            var model = LayerConfigFile.EnumerateSources(roundTrip).Single(item => item.AutoClipTakeover);
            Require(model.VisibilityGroup == "show" && model.AutoClipTakeover && model.AutoClipStartWithDelay && model.AutoClipPlayInOrder && model.AutoClipPlayWholeFile, "Scene export/import lost playback/visibility options.");
            ApplySourceModel(restored, model);
            Require(restored.AutoClipTakeover && restored.AutoClipPlayInOrder && restored.AutoClipPlayWholeFile, "Editor apply lost playback options.");
            var groupModel = ValidateGroupTakeoverForSmoke(videoPath, secondPath);
            var editor = new LayerEditorWindow(this);
            try
            {
                editor.ValidateAutoClipControlsForSmoke(model, Path.Combine(Path.GetDirectoryName(videoPath)!, "takeover-editor.png"));
                editor.ValidateGroupVisibilityControlsForSmoke(groupModel);
            }
            finally { editor.Close(); }
            var legacy = JsonSerializer.Deserialize<LayerConfigFile>("{\"Sources\":[{\"Type\":\"AutoClip\"}]}")!.ToEditorSources()[0];
            Require(!legacy.AutoClipTakeover && !legacy.AutoClipStartWithDelay && !legacy.AutoClipPlayInOrder && !legacy.AutoClipPlayWholeFile && legacy.VisibilityGroup == "", "Legacy defaults changed.");
            Logger.Info($"AutoClip takeover smoke passed: cycles={phases.Count}, wholeFileSeconds={largestRemaining:0.00}, nested and inline CPU/GPU, transparent holes, persistence, inactive branches, group-driven takeovers, initial gap, fades and restoration.");
            return true;
        }
        finally
        {
            File.Delete(secondPath);
        }
    }
}
