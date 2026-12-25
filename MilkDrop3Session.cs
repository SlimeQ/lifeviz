using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using Microsoft.Win32;

namespace lifeviz;

/// <summary>Observes the separate MilkDrop 3 renderer. A scene never starts a process or sends a preset.</summary>
internal sealed class MilkDrop3Session : IDisposable
{
    internal const string Waiting = "Waiting for MilkDrop 3.40. Open the app and leave its window unminimized.";
    private const string ProcessName = "MilkDrop 3";
    private readonly WindowCaptureService _capture = new();
    private sealed record Target(int Pid, WindowHandleInfo Window, string Folder);
    private Target? _target;
    private Task<Target?>? _search;
    private long _retryAt;
    public bool Connected => _target != null && IsAvailable(_target);
    public string Status { get; private set; } = Waiting;

    public WindowCaptureService.WindowCaptureFrame? Capture(int columns, int rows, bool native)
    {
        if (_target != null && !IsAvailable(_target))
        {
            _capture.RemoveCache(_target.Window.Handle);
            _target = null;
            Status = Waiting;
        }

        // Looking up process metadata can block. Only poll while disconnected.
        if (_target == null)
        {
            if (_search == null && Environment.TickCount64 >= _retryAt)
                _search = Task.Run(() => FindRenderer(includeMinimized: false));
            if (_search?.IsCompleted != true) return null;
            var search = _search;
            _search = null;
            _retryAt = Environment.TickCount64 + 1500;
            var result = search.GetAwaiter().GetResult();
            if (result == null || !IsAvailable(result)) return null;
            _target = result;
            Status = "Connected. Waiting for the first frame.";
        }

        var frame = _capture.CaptureFrame(_target.Window, columns, rows, native);
        if (frame != null) Status = "Receiving live video from MilkDrop 3.";
        return frame;
    }

    public void Dispose()
    {
        _target = null;
        _capture.Dispose();
    }

    private static bool IsAvailable(Target target)
    {
        var handle = target.Window.Handle;
        return GetWindowThreadProcessId(handle, out int pid) != 0 && pid == target.Pid &&
               IsWindowVisible(handle) && !IsIconic(handle);
    }


    private static Target? FindRenderer(bool includeMinimized)
    {
        var candidates = Process.GetProcessesByName(ProcessName);
        try
        {
            foreach (var process in candidates.OrderBy(p => p.Id))
            {
                try
                {
                    var hwnd = process.MainWindowHandle;
                    if (hwnd == 0 || (!includeMinimized && IsIconic(hwnd))) continue;
                    var className = new StringBuilder(64);
                    GetClassName(hwnd, className, className.Capacity);
                    if (className.ToString() != "Direct3DWindowClass") continue;
                    string title = process.MainWindowTitle;
                    if (!title.StartsWith("MilkDrop 3", StringComparison.OrdinalIgnoreCase)) continue;
                    var path = process.MainModule?.FileName;
                    if (path == null || !IsPlayer(path)) continue;
                    return new Target(process.Id, new WindowHandleInfo(hwnd, title, 0, 0), Path.GetDirectoryName(path)!);
                }
                catch (Exception ex) when (ex is InvalidOperationException or Win32Exception or IOException)
                {
                    // Process is exiting or belongs to a different Windows session.
                }
            }
            return null;
        }
        finally
        {
            foreach (var process in candidates) process.Dispose();
        }
    }

    private static bool IsPlayer(string path) =>
        Path.GetFileName(path).Equals(ProcessName + ".exe", StringComparison.OrdinalIgnoreCase) &&
        FileVersionInfo.GetVersionInfo(path).ProductName == "MilkDrop3";

    public static void Open(Window owner)
    {
        try
        {
            if (FindRenderer(includeMinimized: true) is { } renderer)
            {
                if (IsIconic(renderer.Window.Handle)) ShowWindowAsync(renderer.Window.Handle, 9 /* SW_RESTORE */);
                SetForegroundWindow(renderer.Window.Handle);
                return;
            }

            var picker = new OpenFileDialog
            {
                Title = "Select the installed MilkDrop 3.exe (version 3.40)",
                Filter = "MilkDrop 3 player|MilkDrop 3.exe",
                CheckFileExists = true
            };
            if (picker.ShowDialog(owner) != true) return;
            if (!IsPlayer(picker.FileName))
                throw new InvalidOperationException("Choose MilkDrop 3.exe in the installed folder. Download the player from milkdrop3.com if needed.");
            using var player = Process.Start(new ProcessStartInfo(picker.FileName)
            {
                UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(picker.FileName)!
            });
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or Win32Exception or UnauthorizedAccessException)
        {
            MessageBox.Show(owner, ex.Message, "Open MilkDrop 3", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    public void ChoosePreset(Window owner)
    {
        var player = _target;
        if (player == null) return;
        var picker = new OpenFileDialog
        {
            Title = "Load in the running MilkDrop 3 app",
            Filter = "MilkDrop presets|*.milk;*.milk2;*.milk3|Buffer presets|*.milk3|Double presets|*.milk2|Classic presets|*.milk",
            InitialDirectory = Path.Combine(player.Folder, "Milkdrop3", "presets"),
            CheckFileExists = true
        };
        if (picker.ShowDialog(owner) != true) return;
        if (_target != player || !Connected || !SendPreset(player.Window.Handle, picker.FileName))
            MessageBox.Show(owner, "Could not deliver this preset. Restore MilkDrop 3 and run both apps at the same privilege level.",
                "MilkDrop 3 Live", MessageBoxButton.OK, MessageBoxImage.Warning);
    }

    // Use the player's file-drop handler. Windows transfers the DROPFILES block
    // to the receiving process, which releases it with DragFinish on success.
    internal static bool SendPreset(nint hwnd, string path)
    {
        if (Path.GetExtension(path).ToLowerInvariant() is not (".milk" or ".milk2" or ".milk3") || !File.Exists(path))
            return false;
        const int headerSize = 20;
        byte[] files = Encoding.Unicode.GetBytes(Path.GetFullPath(path) + "\0\0");
        nint block = GlobalAlloc(0x42 /* GMEM_MOVEABLE | GMEM_ZEROINIT */, (nuint)(headerSize + files.Length));
        if (block == 0) return false;
        nint data = GlobalLock(block);
        if (data != 0)
        {
            Marshal.WriteInt32(data, headerSize);
            Marshal.WriteInt32(data, 16, 1); // fWide
            Marshal.Copy(files, 0, data + headerSize, files.Length);
            GlobalUnlock(block);
            if (PostMessage(hwnd, 0x0233 /* WM_DROPFILES */, block, 0)) return true;
        }
        GlobalFree(block);
        return false;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(nint hwnd, StringBuilder value, int size);
    [DllImport("user32.dll")] private static extern bool ShowWindowAsync(nint hwnd, int command);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint hwnd, out int pid);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(nint hwnd);
    [DllImport("user32.dll")] private static extern bool IsIconic(nint hwnd);
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(nint hwnd);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool PostMessage(nint hwnd, uint msg, nint wParam, nint lParam);
    [DllImport("kernel32.dll")] private static extern nint GlobalAlloc(uint flags, nuint bytes);
    [DllImport("kernel32.dll")] private static extern nint GlobalLock(nint handle);
    [DllImport("kernel32.dll")] private static extern bool GlobalUnlock(nint handle);
    [DllImport("kernel32.dll")] private static extern nint GlobalFree(nint handle);
}
