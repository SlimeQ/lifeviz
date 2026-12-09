using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;

namespace lifeviz;

public partial class MainWindow
{
    internal async Task RunSceneBankChecksAsync()
    {
        static void Require(bool condition, string message) => SmokeTestRunner.RequireSceneCheck(condition, message);

        Require(_sceneBankIndex == 0 && _sources.Single().DisplayName == "House", "The first scene must go live at launch.");
        Require(_isFullscreen && ChromeBar.Visibility == Visibility.Collapsed && FpsText.Visibility == Visibility.Collapsed &&
            !ContextMenuService.GetIsEnabled(Root) && !_sourceAudioMasterEnabled && !_configReady && _sceneBankControls == null,
            "Show mode must use fullscreen visuals, silent media, and read-only scene settings.");
        await WaitForSceneBankFrameAsync(_renderBackend.PresentationDrawCount);
        var displays = GetSceneBankDisplays();
        var output = GetSceneBankDisplay(MonitorFromWindow(_windowHandle, 2))
            ?? throw new InvalidOperationException("Could not identify the projection display.");
        Require(output.DeviceName == _sceneBankOptions.DisplayDevice, "The projection must open on the display selected at launch.");
        Require(GetWindowRect(_windowHandle, out var bounds) && bounds.left == output.Bounds.X && bounds.top == output.Bounds.Y &&
            bounds.right - bounds.left == output.Bounds.Width && bounds.bottom - bounds.top == output.Bounds.Height,
            "The projection must cover the full output display in physical pixels.");

        _audioBeatDetector.BeginExternalInput();
        _audioBeatDetector.SetSmokeReactiveState(0.75, 0.5, 0.4, 0.3, 100, 60, 400, 2400);

        ToggleSceneBankControls();
        var panel = _sceneBankControls ?? throw new InvalidOperationException("Scene Controls did not open.");
        Require(panel.Owner == this && panel.LiveSceneText.Text == "House scene", "The separate panel must show the current scene name.");
        if (displays.Count > 1)
        {
            var panelDisplay = GetSceneBankDisplay(MonitorFromWindow(new WindowInteropHelper(panel).Handle, 2));
            Require(panelDisplay != null && panelDisplay.DeviceName != output.DeviceName,
                "With multiple displays, Scene Controls must open away from the projection display.");
        }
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

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr window, out NativeRect bounds);
}
