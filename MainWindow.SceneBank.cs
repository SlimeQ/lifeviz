using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using Windows.Media.Devices;

namespace lifeviz;

public partial class MainWindow
{
    private sealed record SceneBankPreview(LayerEditorProjectSettings Settings, List<AppConfig.SourceConfig> Sources,
        string? AudioDevice, bool MasterAudioEnabled, bool WasPaused, bool ConfigReady, bool EditorWasVisible);

    private readonly bool _bankAtStartup;
    private SceneBank? _sceneBank;
    private SceneBankPreview? _previewBeforeBank;
    private DispatcherTimer? _sceneBankControllerTimer;
    private Task _sceneBankAudioTask = Task.CompletedTask;
    private bool _sceneBankTransition;
    private int _sceneBankIndex = -1;

    private bool StartSceneBank()
    {
        _showFps = false;
        ContextMenuService.SetIsEnabled(Root, false);
        Cursor = Cursors.None;
        ForceCursor = true;
        EnterFullscreen(applyConfig: true);
        if (!TryLoadSceneBank(_sceneBank!, (Application.Current as App)?.ShowStartupSceneControls == true, out string? error))
        {
            Logger.Error(error ?? "Could not start the scene bank.");
            return false;
        }
        UpdateFpsOverlay();
        return true;
    }

    private bool TryLoadSceneBank(SceneBank bank, bool showControls, out string? error)
    {
        SceneBank? previousBank = _sceneBank;
        bool firstBank = _sceneBankIndex < 0;
        SceneBankPreview? preview = null;
        if (firstBank && !_bankAtStartup)
        {
            FlushPendingConfigSave();
            preview = new SceneBankPreview(GetProjectSettingsForEditor(), BuildSourceConfigsWithMissingInputs(),
                _selectedAudioDeviceId, _sourceAudioMasterEnabled, _isPaused, _configReady,
                _layerEditorWindow?.IsVisible == true);
        }

        bool previousMasterAudio = _sourceAudioMasterEnabled;
        _sceneBank = bank;
        _sourceAudioMasterEnabled = false;
        ApplyMasterVideoAudioState();
        if (!TryApplyBankScene(bank.Scenes[0], out error))
        {
            _sceneBank = previousBank;
            _sourceAudioMasterEnabled = previousMasterAudio;
            ApplyMasterVideoAudioState();
            return false;
        }

        _previewBeforeBank ??= preview;
        _configReady = false;
        _missingSources.Clear();
        _sceneBankIndex = 0;
        _isPaused = false;
        PauseMenuItem.Header = "Pause Simulation";
        _layerEditorWindow?.Hide();
        _sceneBankControls?.Close();
        UpdateSceneBankCommands();
        AttachRenderLoop();
        StartSceneBankController();
        if (firstBank && !App.IsSmokeTestMode)
            _sceneBankAudioTask = StartSceneBankMicrophoneAsync();
        if (showControls) ShowSceneBankControls();
        LogLiveBankScene();
        return true;
    }

    private async Task UnloadSceneBankAsync()
    {
        if (_sceneBank == null || _sceneBankTransition || _isShuttingDown) return;
        if (_previewBeforeBank is not SceneBankPreview preview)
        {
            Close(); // A command-line bank has no previous authoring scene.
            return;
        }

        _sceneBankTransition = true;
        try
        {
            RestorePreviewScene(preview);
            _sceneBankControls?.Close();
            await _sceneBankAudioTask;
            if (_isShuttingDown) return;

            try { await RestorePreviewAudioAsync(preview.AudioDevice); }
            catch (Exception ex)
            {
                Logger.Error("Could not restore the prior audio input.", ex);
                _selectedAudioDeviceId = null;
            }
            if (_isShuttingDown) return;

            _sceneBank = null;
            _sceneBankIndex = -1;
            _previewBeforeBank = null;
            _configReady = preview.ConfigReady && !_configLoadBlocked;
            UpdateSceneBankCommands();
            UpdateStreamAudioRelay();
            if (preview.EditorWasVisible && _layerEditorWindow is { } editor)
            {
                editor.Show();
                editor.RefreshFromSourcesIfLive();
            }
        }
        catch (Exception ex) when (!App.IsRenderThreadFailure(ex))
        {
            Logger.Error("Could not restore the scene from before the bank.", ex);
            if (!App.SuppressErrorDialogs && !_isShuttingDown)
                MessageBox.Show(this, ex.Message, "LifeViz Scene Bank", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally { _sceneBankTransition = false; }
    }

    private void RestorePreviewScene(SceneBankPreview preview)
    {
        var outgoing = _sources.ToArray();
        var previousSettings = GetProjectSettingsForEditor();
        var incoming = new List<CaptureSource>();
        _missingSources.Clear();
        try
        {
            if (preview.Sources.Count > 0)
                RestoreSourceList(preview.Sources, incoming, _windowCapture.EnumerateWindows(_windowHandle), EnumerateWebcams());
            ApplyBankScene(preview.Settings, incoming);
        }
        catch (Exception ex) when (!App.IsRenderThreadFailure(ex))
        {
            _missingSources.Clear();
            try { ApplyBankScene(previousSettings, outgoing); }
            finally { DisposeBankSources(EnumerateSources(incoming), outgoing); }
            throw;
        }

        DisposeBankSources(EnumerateSources(outgoing), incoming);
        _sourceAudioMasterEnabled = preview.MasterAudioEnabled;
        ApplyMasterVideoAudioState();
        _isPaused = preview.WasPaused;
        PauseMenuItem.Header = _isPaused ? "Resume Simulation" : "Pause Simulation";
    }

    private async Task RestorePreviewAudioAsync(string? device)
    {
        if (string.Equals(device, _selectedAudioDeviceId, StringComparison.OrdinalIgnoreCase)) return;
        _selectedAudioDeviceId = device;
        ApplyAudioInputGainForSelection();
        if (IsVideoStackAudioSelection(device))
        {
            _audioBeatDetector.BeginExternalInput();
            SetLiveVideoStackAnalysisEnabled(true);
        }
        else if (string.IsNullOrWhiteSpace(device))
        {
            _audioBeatDetector.Stop();
        }
        else
        {
            await Task.Run(() => _audioBeatDetector.InitializeAsync(device));
        }
    }

    private void StartSceneBankController()
    {
        if (_sceneBankControllerTimer != null || App.IsSmokeTestMode || BackgroundBakeWorker.IsWorker || _isShuttingDown) return;

        var controller = new SceneBankController();
        _sceneBankControllerTimer = new DispatcherTimer(DispatcherPriority.Normal, Dispatcher)
        {
            Interval = TimeSpan.FromMilliseconds(25)
        };
        _sceneBankControllerTimer.Tick += (_, _) => PollSceneBankController(controller);
        _sceneBankControllerTimer.Start();
    }

    private async Task StartSceneBankMicrophoneAsync()
    {
        try
        {
            SetLiveVideoStackAnalysisEnabled(false);
            string? savedInput = _selectedAudioDeviceId;
            UpdateStreamAudioRelay();
            if (_audioBeatDetector.IsRunning && !string.IsNullOrWhiteSpace(savedInput) &&
                !IsOutputAudioSelection(savedInput) && !IsVideoStackAudioSelection(savedInput)) return;

            string defaultInput = MediaDevice.GetDefaultAudioCaptureId(AudioDeviceRole.Default);
            if (string.IsNullOrWhiteSpace(savedInput) || IsOutputAudioSelection(savedInput) || IsVideoStackAudioSelection(savedInput))
                savedInput = defaultInput;

            _selectedAudioDeviceId = savedInput;
            ApplyAudioInputGainForSelection();
            if (!string.IsNullOrWhiteSpace(savedInput))
                await Task.Run(() => _audioBeatDetector.InitializeAsync(savedInput));
            else
                await Task.Run(_audioBeatDetector.Stop);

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
            Logger.Error("XInput controller input is unavailable for live switching.", ex);
            StopSceneBankController();
            return;
        }

        if (direction == SceneBankDirection.None || _isShuttingDown || _isOfflineRendering) return;
        switch (direction)
        {
            case SceneBankDirection.LeftBumper:
                ApplyLayerSwitcherDirection(SceneBankDirection.Left);
                return;
            case SceneBankDirection.RightBumper:
                ApplyLayerSwitcherDirection(SceneBankDirection.Right);
                return;
        }

        if (_sceneBank is { Scenes.Count: > 1 }) ApplySceneBankDirection(direction);
        else ApplyLayerSwitcherDirection(direction);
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
        if (_sceneBankTransition) return false;

        if (index == _sceneBankIndex)
        {
            _sceneBankControls?.ShowLiveScene(index);
            return true;
        }

        var scene = _sceneBank!.Scenes[index];
        if (!TryApplyBankScene(scene, out string? error))
        {
            _sceneBankControls?.ShowSwitchError(scene.Name, error ?? "Scene could not be loaded.");
            return false;
        }

        _sceneBankIndex = index;
        _sceneBankControls?.ShowLiveScene(index);
        LogLiveBankScene();
        return true;
    }

    private void LogLiveBankScene()
    {
        var bank = _sceneBank!;
        Logger.Info($"Scene bank live: {_sceneBankIndex + 1}/{bank.Scenes.Count} {Path.GetFileName(bank.Scenes[_sceneBankIndex].Path)}");
    }

    private bool TryApplyBankScene(SceneBank.Scene scene, out string? error)
    {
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
            error = ex.Message;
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
            error = ex.Message;
            return false;
        }

        DisposeBankSources(EnumerateSources(outgoing), incoming);
        error = null;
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
            CaptureSource.SourceType.File => outgoing.FileSessionOwner == incoming.FileSessionOwner &&
                string.Equals(outgoing.FilePath, incoming.FilePath, StringComparison.OrdinalIgnoreCase),
            CaptureSource.SourceType.Webcam => string.Equals(outgoing.ActiveWebcamId, incoming.ActiveWebcamId, StringComparison.OrdinalIgnoreCase),
            CaptureSource.SourceType.Window => outgoing.Window?.Handle == incoming.Window?.Handle,
            _ => false
        };
}
