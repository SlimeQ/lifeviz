using System;
using System.Runtime.InteropServices;

namespace lifeviz;

public static class Program
{
    [STAThread]
    public static void Main(string[] args)
    {
        try
        {
            // Enable Per-Monitor V2 DPI Awareness before any WPF code runs
            NativeMethods.SetProcessDpiAwarenessContext(NativeMethods.DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2);

            if (BackgroundBakeWorker.TryRun(args, out int bakeExitCode))
            {
                Environment.ExitCode = bakeExitCode;
                return;
            }

            if (SmokeTestRunner.TryRun(args, out int exitCode))
            {
                Environment.ExitCode = exitCode;
                return;
            }

            if (DiagnosticTestRunner.TryRun(args, out exitCode))
            {
                Environment.ExitCode = exitCode;
                return;
            }

            SceneBank? sceneBank = null;
            var bankOptions = new SceneBankLaunchOptions();
            int bankOption = Array.FindIndex(args, arg => arg.Equals(SceneBank.LaunchOption, StringComparison.OrdinalIgnoreCase));
            if (bankOption >= 0)
            {
                Logger.Initialize(sceneBank: true);
                try
                {
                    if (bankOption + 1 == args.Length || args[bankOption + 1].StartsWith("--", StringComparison.Ordinal))
                        throw new ArgumentException($"Expected {SceneBank.LaunchOption} <bank.json>.");
                    sceneBank = SceneBank.Load(args[bankOption + 1]);

                    int displayOption = Array.FindIndex(args, arg => arg.Equals(SceneBank.DisplayOption, StringComparison.OrdinalIgnoreCase));
                    if (displayOption >= 0 && (displayOption + 1 == args.Length || args[displayOption + 1].StartsWith("--", StringComparison.Ordinal)))
                        throw new ArgumentException($"Expected {SceneBank.DisplayOption} <display device>.");
                    bankOptions = new SceneBankLaunchOptions(
                        displayOption >= 0 ? args[displayOption + 1] : null,
                        args.Contains(SceneBank.ControlsOption, StringComparer.OrdinalIgnoreCase));
                }
                catch (Exception ex)
                {
                    Logger.Error("Could not open the show scene bank.", ex);
                    Logger.Shutdown();
                    Environment.ExitCode = 1;
                    return;
                }
                App.SuppressErrorDialogs = true;
            }

            var app = new App { StartupSceneBank = sceneBank, SceneBankOptions = bankOptions };
            app.InitializeComponent();
            Environment.ExitCode = app.Run();
        }
        finally
        {
            FfmpegProcessManager.Shared.Shutdown(TimeSpan.FromSeconds(3));
        }
    }

    private static class NativeMethods
    {
        public static readonly IntPtr DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2 = (IntPtr)(-4);

        [DllImport("user32.dll")]
        public static extern bool SetProcessDpiAwarenessContext(IntPtr dpiContext);
    }
}
