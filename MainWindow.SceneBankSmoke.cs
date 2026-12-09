using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;

namespace lifeviz;

public partial class MainWindow
{
    internal async Task RunSceneBankChecksAsync(SceneBank bank, SceneBank brokenBank, string configPath)
    {
        static void Require(bool condition, string message) => SmokeTestRunner.RequireSceneCheck(condition, message);

        _scenePersistenceTestPath = configPath;
        _configReady = true;
        _sources.Add(CaptureSource.CreateColorPlane(12, 34, 56, "Original editor scene"));
        InitializeVisualizer();
        SaveConfig();
        FlushPendingConfigSave();
        string savedPreview = File.ReadAllText(configPath);
        string originalScene = _sources.Single().DisplayName;
        IntPtr originalHandle = _windowHandle;
        var originalBounds = new Rect(Left, Top, Width, Height);

        Require(!TryLoadSceneBank(brokenBank, showControls: true, out _) && _sceneBank == null &&
            _sources.Single().DisplayName == originalScene && _configReady,
            "A bank with a failed first scene must leave the current scene and autosave active.");
        Require(TryLoadSceneBank(bank, showControls: false, out _) && _sceneBankIndex == 0 &&
            _sources.Single().DisplayName == "House", "Loading a bank must replace the previous scene immediately.");
        Require(_windowHandle == originalHandle && !_isFullscreen && new Rect(Left, Top, Width, Height) == originalBounds &&
            ContextMenuService.GetIsEnabled(Root) && ShowSceneBankControlsMenuItem.IsEnabled && !_sourceAudioMasterEnabled &&
            !_configReady && _sceneBankControls == null, "Loading from the editor must keep the existing window and expose optional controls.");
        await WaitForSceneBankFrameAsync(_renderBackend.PresentationDrawCount);

        _audioBeatDetector.BeginExternalInput();
        _audioBeatDetector.SetSmokeReactiveState(0.75, 0.5, 0.4, 0.3, 100, 60, 400, 2400);

        ToggleSceneBankControls();
        var panel = _sceneBankControls ?? throw new InvalidOperationException("Scene Controls did not open.");
        Require(panel.Owner == this && panel.LiveSceneText.Text == "House scene", "The separate panel must show the current scene name.");

        ((Button)panel.SceneButtons.Children[1]).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Require(_sceneBankIndex == 0 && panel.LiveSceneText.Text == "House scene" && panel.SwitchErrorText.Visibility == Visibility.Visible,
            "A failed click must leave the current name and show the error in the panel.");
        ((Button)panel.SceneButtons.Children[2]).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Require(_sceneBankIndex == 2 && panel.LiveSceneText.Text == "Set one" && panel.SwitchErrorText.Visibility == Visibility.Collapsed,
            "Scene buttons must take their scene live and clear any previous error.");
        ApplySceneBankDirection(SceneBankDirection.Down);
        Require(panel.LiveSceneText.Text == "House scene", "Controller switches must update the panel while it is open.");
        ToggleSceneBankControls();
        Require(_sceneBankControls == null && IsVisible && _renderLoopAttached,
            "Hiding the panel must leave the projection and render loop running.");
        ToggleSceneBankControls();
        Require(_sceneBankControls is { } reopened && reopened.LiveSceneText.Text == "House scene",
            "Reopening Scene Controls must show the current live scene.");
        ToggleSceneBankControls();

        Require(!TryLoadSceneBank(brokenBank, showControls: true, out _) && ReferenceEquals(_sceneBank, bank) &&
            _sources.Single().DisplayName == "House", "A failed replacement bank must leave the active bank live.");

        uint connectedIndex = 0;
        SceneBankDirection? buttons = SceneBankDirection.Left;
        var controller = new SceneBankController(index => index == connectedIndex ? buttons : null);
        PollSceneBankController(controller);
        Require(_sceneBankIndex == 0, "Connecting with a held button must leave the first scene live.");

        buttons = SceneBankDirection.None;
        PollSceneBankController(controller);
        buttons = SceneBankDirection.Right;
        PollSceneBankController(controller);
        Require(_sceneBankIndex == 0 && _sources.Single().DisplayName == "House", "A scene with missing media must leave the old scene live.");

        buttons = SceneBankDirection.Left;
        int drawsBeforeSwitch = _renderBackend.PresentationDrawCount;
        PollSceneBankController(controller);
        Require(_sceneBankIndex == 2 && _sources[0].DisplayName == "Set one" && _configuredRows == 240 && _currentFpsFromConfig == 30,
            "Left must wrap to the last scene and apply its render settings.");
        await WaitForSceneBankFrameAsync(drawsBeforeSwitch);
        PollSceneBankController(controller);
        Require(_sceneBankIndex == 2, "Holding Left must not repeat.");
        buttons = SceneBankDirection.Right;
        PollSceneBankController(controller);
        Require(_sceneBankIndex == 0, "Right must wrap to the default scene.");

        buttons = SceneBankDirection.Left;
        PollSceneBankController(controller);
        buttons = null;
        PollSceneBankController(controller);
        connectedIndex = 1;
        buttons = SceneBankDirection.Down;
        PollSceneBankController(controller);
        Require(_sceneBankIndex == 2, "Disconnection and reconnection with a held button must leave the set live.");
        buttons = SceneBankDirection.None;
        PollSceneBankController(controller);
        buttons = SceneBankDirection.Down | SceneBankDirection.Right;
        PollSceneBankController(controller);
        Require(_sceneBankIndex == 0, "Down must jump to the first scene, including on a diagonal press.");

        var layerSwitcher = CaptureSource.CreateGroup("Layer choices");
        layerSwitcher.SwitchChildren = true;
        var firstLayer = CaptureSource.CreateColorPlane(12, 24, 36, "First");
        var secondLayer = CaptureSource.CreateColorPlane(36, 24, 12, "Second");
        layerSwitcher.Children.AddRange([firstLayer, secondLayer]);
        _sources.Add(layerSwitcher);
        ApplySourceDecodeActivation();
        buttons = SceneBankDirection.RightBumper;
        PollSceneBankController(controller);
        Require(_sceneBankIndex == 0 && ReferenceEquals(layerSwitcher.SelectedSwitchChild, secondLayer),
            "Right bumper must switch the child without changing the bank slot.");
        buttons = SceneBankDirection.LeftBumper;
        PollSceneBankController(controller);
        Require(_sceneBankIndex == 0 && ReferenceEquals(layerSwitcher.SelectedSwitchChild, firstLayer),
            "Left bumper must switch back without changing the bank slot.");
        _sources.Remove(layerSwitcher);
        CleanupSource(layerSwitcher);

        for (int cycle = 0; cycle < 12; cycle++)
        {
            ApplySceneBankDirection(SceneBankDirection.Left);
            await WaitForSceneBankFrameAsync(_renderBackend.PresentationDrawCount);
            ApplySceneBankDirection(SceneBankDirection.Down);
            await WaitForSceneBankFrameAsync(_renderBackend.PresentationDrawCount);
            Require(_retiredSimulationBackends.Count == 0 && _simulationLayers.Count == 0, "Retired simulation engines must not accumulate across scene switches.");
        }
        Require(_audioBeatDetector.IsRunning && _audioBeatDetector.EnvelopeEnergy == 0.75,
            "The active audio session and its analysis state must survive every switch.");

        SaveConfig();
        FlushPendingConfigSave();
        Require(File.ReadAllText(configPath) == savedPreview, "The bank must leave the editor autosave intact.");
        Require(TryLoadSceneBank(bank, showControls: true, out _) && _sceneBankControls?.Owner == this &&
            _audioBeatDetector.EnvelopeEnergy == 0.75, "Replacing the bank must reuse the main window and its audio analysis.");
        await UnloadSceneBankAsync();
        Require(_sceneBank == null && _sceneBankControls == null && IsVisible && _windowHandle == originalHandle &&
            !ShowSceneBankControlsMenuItem.IsEnabled && _configReady && _sourceAudioMasterEnabled &&
            _sources.Single().DisplayName == originalScene, "Unloading must restore the previous scene without closing the main window.");
    }

    private async Task WaitForSceneBankFrameAsync(int previousDrawCount)
    {
        var clock = Stopwatch.StartNew();
        while (clock.Elapsed < TimeSpan.FromSeconds(3))
        {
            if (_lastCompositeFrame != null && _renderBackend.PresentationDrawCount > previousDrawCount)
                return;
            await Task.Delay(10);
        }
        throw new InvalidOperationException($"Scene bank slot {_sceneBankIndex + 1} did not present a new composite frame.");
    }

}
