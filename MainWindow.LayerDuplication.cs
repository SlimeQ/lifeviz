using System;
using System.Collections.Generic;
using System.Linq;

namespace lifeviz;

public partial class MainWindow
{
    internal bool TryDuplicateLayerFromEditor(Guid originalId, LayerEditorSource model, out Guid copyId, out string? error)
    {
        copyId = Guid.Empty;
        error = null;
        var original = FindSourceById(originalId);
        var siblings = original == null ? null : FindParentList(_sources, original);
        if (siblings == null)
        {
            error = "The original layer is no longer in the scene.";
            return false;
        }

        var staged = new List<CaptureSource>();
        CaptureSource? copy = null;
        bool hasSimulation = false;
        try
        {
            var models = LayerConfigFile.EnumerateSources([model]).ToArray();
            var windows = models.Any(item => item.IsWindow)
                ? _windowCapture.EnumerateWindows(_windowHandle)
                : Array.Empty<WindowHandleInfo>();
            var webcams = models.Any(item => item.IsWebcam) ? EnumerateWebcams() : [];
            copy = BuildSourceFromEditor(model, new Dictionary<Guid, CaptureSource>(), new HashSet<Guid>(), windows, webcams, staged)!;
            siblings.Insert(siblings.IndexOf(original!) + 1, copy);
            hasSimulation = EnumerateSources([copy]).Any(item => item.Type == CaptureSource.SourceType.SimGroup);
            if (hasSimulation) ApplySimulationLayersFromSourceStack(fallbackToDefault: false);
            ApplySourceDecodeActivation();
        }
        catch (Exception ex) when (!App.IsRenderThreadFailure(ex))
        {
            if (copy != null) siblings.Remove(copy);
            DisposeBankSources(staged, _sources);
            if (hasSimulation) ApplySimulationLayersFromSourceStack(fallbackToDefault: false);
            error = ex.Message;
            Logger.Warn($"Could not duplicate {model.TreeLabel}: {error}");
            return false;
        }

        copyId = copy.Id;
        ResetFramePumpCadence(scheduleImmediate: true);
        SaveConfig();
        RunWithoutLayerEditorRefresh(RebuildSourcesMenu);
        return true;
    }

    private CaptureSource? CreateLocalFileLayer(string path, bool independentPlayback)
    {
        var source = CaptureSource.CreateFile(path, string.Empty, 0, 0);
        source.IndependentFilePlayback = independentPlayback;
        if (!_fileCapture.TryGetOrAdd(path, out var info, out _, source.FileSessionOwner)) return null;
        source.ReplaceFile(info);
        return source;
    }
}
