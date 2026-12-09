using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using Windows.Media.Devices;

namespace lifeviz;

public partial class MainWindow
{
    private readonly SceneBank? _sceneBank;
    private DispatcherTimer? _sceneBankControllerTimer;
    private int _sceneBankIndex = -1;

    private bool StartSceneBank()
    {
        _showFps = false;
        _sourceAudioMasterEnabled = false;
        ApplyMasterVideoAudioState();
        ContextMenuService.SetIsEnabled(Root, false);
        Cursor = Cursors.None;
        ForceCursor = true;
        var output = GetSceneBankDisplays().FirstOrDefault(display => string.Equals(display.DeviceName,
            _sceneBankOptions.DisplayDevice, StringComparison.OrdinalIgnoreCase));
        if (output == null && _sceneBankOptions.DisplayDevice != null)
            Logger.Warn($"Scene bank display '{_sceneBankOptions.DisplayDevice}' is unavailable. Using the current display.");
        output ??= GetSceneBankDisplay(MonitorFromWindow(_windowHandle, 2));
        EnterFullscreen(applyConfig: true, sceneBankDisplay: output);

        if (!TrySwitchBankScene(0)) return false;
        UpdateFpsOverlay();
        AttachRenderLoop();
        PreviewKeyDown += SceneBankControls_OnPreviewKeyDown;
        if (_sceneBankOptions.ShowControls) ToggleSceneBankControls();

        if (!App.IsSmokeTestMode)
        {
            _ = StartSceneBankMicrophoneAsync();
            if (_sceneBank!.Scenes.Count > 1)
            {
                var controller = new SceneBankController();
                _sceneBankControllerTimer = new DispatcherTimer(DispatcherPriority.Normal, Dispatcher)
                {
                    Interval = TimeSpan.FromMilliseconds(25)
                };
                _sceneBankControllerTimer.Tick += (_, _) => PollSceneBankController(controller);
                _sceneBankControllerTimer.Start();
            }
        }
        return true;
    }

    private async Task StartSceneBankMicrophoneAsync()
    {
        try
        {
            string? savedInput = _selectedAudioDeviceId;
            string defaultInput = MediaDevice.GetDefaultAudioCaptureId(AudioDeviceRole.Default);
            if (string.IsNullOrWhiteSpace(savedInput) || IsOutputAudioSelection(savedInput) || IsVideoStackAudioSelection(savedInput))
                savedInput = defaultInput;

            _selectedAudioDeviceId = savedInput;
            ApplyAudioInputGainForSelection();
            if (!string.IsNullOrWhiteSpace(savedInput))
                await Task.Run(() => _audioBeatDetector.InitializeAsync(savedInput));

            if (_isShuttingDown || _audioBeatDetector.IsRunning) return;
            if (!string.IsNullOrWhiteSpace(defaultInput) && !string.Equals(savedInput, defaultInput, StringComparison.OrdinalIgnoreCase))
            {
                _selectedAudioDeviceId = defaultInput;
                await Task.Run(() => _audioBeatDetector.InitializeAsync(defaultInput));
            }

            if (!_isShuttingDown && !_audioBeatDetector.IsRunning)
            {
                _selectedAudioDeviceId = null;
                Logger.Warn("Scene bank could not start microphone capture.");
            }
        }
        catch (Exception ex)
        {
            if (!_isShuttingDown)
            {
                _selectedAudioDeviceId = null;
                Logger.Error("Scene bank could not start microphone capture.", ex);
            }
        }
    }

    private void PollSceneBankController(SceneBankController controller)
    {
        SceneBankDirection direction;
        try { direction = controller.Poll(); }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            Logger.Error("XInput controller input is unavailable for the scene bank.", ex);
            StopSceneBankController();
            return;
        }

        ApplySceneBankDirection(direction);
    }

    private void StopSceneBankController()
    {
        _sceneBankControllerTimer?.Stop();
        _sceneBankControllerTimer = null;
    }

    private void ApplySceneBankDirection(SceneBankDirection direction)
    {
        int count = _sceneBank!.Scenes.Count;
        switch (direction)
        {
            case SceneBankDirection.Left:
                TrySwitchBankScene((_sceneBankIndex + count - 1) % count);
                break;
            case SceneBankDirection.Right:
                TrySwitchBankScene((_sceneBankIndex + 1) % count);
                break;
            case SceneBankDirection.Down:
                TrySwitchBankScene(0);
                break;
        }
    }

    private bool TrySwitchBankScene(int index)
    {
        if (index == _sceneBankIndex)
        {
            _sceneBankControls?.ShowLiveScene(index);
            return true;
        }

        var scene = _sceneBank!.Scenes[index];
        var stagedSources = new List<CaptureSource>();
        List<CaptureSource> incoming;
        try
        {
            var models = LayerConfigFile.EnumerateSources(scene.Sources).ToArray();
            var windows = models.Any(model => model.Kind == LayerEditorSourceKind.Window)
                ? _windowCapture.EnumerateWindows(_windowHandle)
                : Array.Empty<WindowHandleInfo>();
            var webcams = models.Any(model => model.Kind == LayerEditorSourceKind.Webcam)
                ? _webcamCapture.EnumerateCameras()
                : Array.Empty<WebcamCaptureService.CameraInfo>();
            incoming = BuildSourcesFromEditor(scene.Sources, new Dictionary<Guid, CaptureSource>(),
                new HashSet<Guid>(), windows, webcams, stagedSources);
        }
        catch (Exception ex) when (!App.IsRenderThreadFailure(ex))
        {
            DisposeBankSources(stagedSources, _sources);
            Logger.Error($"Could not prepare scene '{scene.Path}'.", ex);
            _sceneBankControls?.ShowSwitchError(scene.Name, ex.Message);
            return false;
        }

        var outgoing = _sources.ToArray();
        var previousSettings = GetProjectSettingsForEditor();
        try
        {
            ApplyBankScene(scene.Settings, incoming);
        }
        catch (Exception ex) when (!App.IsRenderThreadFailure(ex))
        {
            Logger.Error($"Could not take scene '{scene.Path}' live.", ex);
            try { ApplyBankScene(previousSettings, outgoing); }
            finally { DisposeBankSources(stagedSources, outgoing); }
            _sceneBankControls?.ShowSwitchError(scene.Name, ex.Message);
            return false;
        }

        _sceneBankIndex = index;
        _sceneBankControls?.ShowLiveScene(index);
        DisposeBankSources(EnumerateSources(outgoing), incoming);
        Logger.Info($"Scene bank live: {index + 1}/{_sceneBank.Scenes.Count} {Path.GetFileName(scene.Path)}");
        return true;
    }

    private void ApplyBankScene(LayerEditorProjectSettings settings, IReadOnlyList<CaptureSource> sources)
    {
        _sources.Clear();
        _sources.AddRange(sources);
        SetVisualProjectSettings(settings);
        _currentAspectRatio = _aspectRatioLocked ? _lockedAspectRatio : ResolveSourceStackAspectRatio(_sources, DefaultAspectRatio);
        ApplySimulationLayersFromSourceStack(fallbackToDefault: false);
        ConfigureSimulationLayerEngines(_configuredRows, _configuredDepth, _currentAspectRatio, randomize: false);
        _configuredRows = GetReferenceSimulationEngine().Rows;
        _lastCompositeFrame = null;
        _pulseStep = 0;
        _timeSinceLastStep = 0;
        _stepStopwatch.Restart();

        // Release the presenter's shared texture references before disposing displaced GPU engines.
        RebuildSurface();
        foreach (var backend in _retiredSimulationBackends)
            backend.Dispose();
        _retiredSimulationBackends.Clear();

        ApplySourceDecodeActivation();
        ApplyPerformancePreferences();
        UpdateAudioAnalysisRequirements();
        ResetFramePumpCadence(scheduleImmediate: true);
    }

    private void DisposeBankSources(IEnumerable<CaptureSource> discarded, IReadOnlyList<CaptureSource> active)
    {
        var retained = EnumerateSources(active).ToArray();
        foreach (var source in discarded)
        {
            // Group containers own no sessions. File, camera and window sessions are keyed by input and may still be active.
            if (source.Type == CaptureSource.SourceType.Group || retained.Any(candidate => SharesBankInput(source, candidate)))
                continue;

            try { CleanupSource(source); }
            catch (Exception ex) { Logger.Error($"Failed to release scene source '{source.DisplayName}'.", ex); }
        }
    }

    private static bool SharesBankInput(CaptureSource outgoing, CaptureSource incoming) =>
        outgoing.Type == incoming.Type && outgoing.Type switch
        {
            CaptureSource.SourceType.File => string.Equals(outgoing.FilePath, incoming.FilePath, StringComparison.OrdinalIgnoreCase),
            CaptureSource.SourceType.Webcam => string.Equals(outgoing.WebcamId, incoming.WebcamId, StringComparison.OrdinalIgnoreCase),
            CaptureSource.SourceType.Window => outgoing.Window?.Handle == incoming.Window?.Handle,
            _ => false
        };
}
