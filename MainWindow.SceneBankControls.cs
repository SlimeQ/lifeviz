using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using Microsoft.Win32;

namespace lifeviz;

public partial class MainWindow
{
    private readonly SceneBankLaunchOptions _sceneBankOptions;
    private SceneBankControlsWindow? _sceneBankControls;
    private bool _resumePreviewAfterSceneBank;

    private async void OpenSceneBank_Click(object sender, RoutedEventArgs e)
    {
        if (_sceneBank != null || !OpenSceneBankMenuItem.IsEnabled) return;

        var picker = new OpenFileDialog
        {
            Title = "Open Scene Bank",
            Filter = "Scene bank JSON (*.json)|*.json",
            CheckFileExists = true
        };
        if (picker.ShowDialog(this) != true) return;
        string bankPath = picker.FileName;

        OpenSceneBankMenuItem.IsEnabled = false;
        WindowState? previewState = null;
        try
        {
            var bank = await Task.Run(() => SceneBank.Load(bankPath));
            if (_isShuttingDown) return;

            var setup = new SceneBankLaunchWindow(bankPath, bank.Scenes.Count, GetSceneBankDisplays(),
                GetSceneBankDisplay(MonitorFromWindow(_windowHandle, 2))?.DeviceName) { Owner = this };
            if (setup.ShowDialog() != true) return;

            FlushPendingConfigSave();
            using var show = Process.Start(CreateSceneBankStartInfo(bankPath, setup.Options))
                ?? throw new InvalidOperationException("LifeViz could not start the show process.");

            if (!_isRecording && !_isOfflineRendering)
            {
                previewState = WindowState;
                WindowState = WindowState.Minimized;
                _resumePreviewAfterSceneBank = _renderLoopAttached;
                if (_resumePreviewAfterSceneBank) DetachRenderLoop();
            }

            await show.WaitForExitAsync();
            if (_isShuttingDown) return;
            RestorePreviewAfterSceneBank(previewState);
            if (show.ExitCode != 0)
                MessageBox.Show(this, "The show exited with an error. See %APPDATA%\\lifeviz\\logs\\scene-bank.log.",
                    "LifeViz Scene Bank", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        catch (Exception ex)
        {
            Logger.Error("Could not open the scene bank from the menu.", ex);
            if (!_isShuttingDown)
            {
                RestorePreviewAfterSceneBank(previewState);
                MessageBox.Show(this, ex.Message, "LifeViz Scene Bank", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }
        finally
        {
            if (!_isShuttingDown) OpenSceneBankMenuItem.IsEnabled = true;
        }
    }

    private void RestorePreviewAfterSceneBank(WindowState? state)
    {
        if (state is WindowState previous && WindowState == WindowState.Minimized)
            WindowState = previous;
    }

    internal static ProcessStartInfo CreateSceneBankStartInfo(string path, SceneBankLaunchOptions options)
    {
        string executable = Environment.ProcessPath ?? throw new InvalidOperationException("Cannot locate LifeViz.");
        var start = new ProcessStartInfo(executable) { UseShellExecute = false, CreateNoWindow = true };
        if (Path.GetFileNameWithoutExtension(executable).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
            start.ArgumentList.Add(Assembly.GetEntryAssembly()!.Location);
        start.ArgumentList.Add(SceneBank.LaunchOption);
        start.ArgumentList.Add(path);
        if (options.DisplayDevice is { } device)
        {
            start.ArgumentList.Add(SceneBank.DisplayOption);
            start.ArgumentList.Add(device);
        }
        if (options.ShowControls) start.ArgumentList.Add(SceneBank.ControlsOption);
        return start;
    }

    private void SceneBankControls_OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.F2 || Keyboard.Modifiers != ModifierKeys.None) return;
        e.Handled = true;
        if (!e.IsRepeat) ToggleSceneBankControls();
    }

    private void ToggleSceneBankControls()
    {
        if (_sceneBank == null || _sceneBankIndex < 0 || _isShuttingDown) return;
        if (_sceneBankControls != null)
        {
            _sceneBankControls.Close();
            return;
        }

        var panel = new SceneBankControlsWindow(_sceneBank, _sceneBankIndex, index => TrySwitchBankScene(index), Close)
        {
            Owner = this,
            Opacity = 0,
            ShowActivated = ShowActivated
        };
        panel.PreviewKeyDown += SceneBankControls_OnPreviewKeyDown;
        panel.Closed += (_, _) => _sceneBankControls = null;
        _sceneBankControls = panel;

        var output = GetSceneBankDisplay(MonitorFromWindow(_windowHandle, 2));
        var operatorDisplay = GetSceneBankDisplays().FirstOrDefault(display => display.DeviceName != output?.DeviceName) ?? output;
        panel.Show();
        if (operatorDisplay != null)
        {
            var workArea = operatorDisplay.WorkArea;
            workArea.X += 24;
            workArea.Y += 24;
            PositionSceneBankWindow(new WindowInteropHelper(panel).Handle, workArea, resize: false);
        }
        panel.Opacity = Opacity;
    }

    internal sealed record SceneBankDisplay(string DeviceName, Int32Rect Bounds, Int32Rect WorkArea, bool IsPrimary)
    {
        public string Label => $"{DeviceName.Split('\\').Last()}  ·  {Bounds.Width} × {Bounds.Height}{(IsPrimary ? "  ·  Primary" : "")}";
    }

    internal static IReadOnlyList<SceneBankDisplay> GetSceneBankDisplays()
    {
        var displays = new List<SceneBankDisplay>();
        EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (monitor, _, _, _) =>
        {
            if (GetSceneBankDisplay(monitor) is { } display) displays.Add(display);
            return true;
        }, IntPtr.Zero);
        return displays.OrderByDescending(display => display.IsPrimary).ThenBy(display => display.DeviceName).ToArray();
    }

    private static SceneBankDisplay? GetSceneBankDisplay(IntPtr monitor)
    {
        var info = new MonitorInfoEx { cbSize = Marshal.SizeOf<MonitorInfoEx>() };
        if (monitor == IntPtr.Zero || !GetMonitorInfoEx(monitor, ref info)) return null;

        static Int32Rect ToRect(NativeRect rect) => new(rect.left, rect.top, rect.right - rect.left, rect.bottom - rect.top);
        return new SceneBankDisplay(info.szDevice, ToRect(info.rcMonitor), ToRect(info.rcWork), (info.dwFlags & 1) != 0);
    }

    private static bool PositionSceneBankWindow(IntPtr hwnd, Int32Rect area, bool resize)
    {
        const uint NoSize = 0x0001;
        const uint NoZOrder = 0x0004;
        const uint NoActivate = 0x0010;
        if (hwnd != IntPtr.Zero && SetWindowPos(hwnd, IntPtr.Zero, area.X, area.Y, area.Width, area.Height,
            NoZOrder | NoActivate | (resize ? 0 : NoSize))) return true;

        Logger.Warn("Could not position a scene bank window on the requested display.");
        return false;
    }

    private delegate bool MonitorEnumerationCallback(IntPtr monitor, IntPtr hdc, IntPtr bounds, IntPtr data);

    [DllImport("user32.dll")]
    private static extern bool EnumDisplayMonitors(IntPtr hdc, IntPtr clip, MonitorEnumerationCallback callback, IntPtr data);

    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(IntPtr hwnd, IntPtr insertAfter, int x, int y, int width, int height, uint flags);
}
