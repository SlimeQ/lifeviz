using System.IO;
using System.Text.Json;
using System.Windows;

namespace lifeviz;

internal static partial class SmokeTestRunner
{
    private static int RunSceneBankSmokeTest()
    {
        string directory = Path.Combine(Path.GetTempPath(), $"lifeviz-scene-bank-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        try
        {
            var first = new LayerConfigFile
            {
                Sources = new() { new() { Type = "ColorPlane", Color = "#164260", DisplayName = "House" } }
            };
            var second = new LayerConfigFile
            {
                ProjectSettings = new() { Height = 240, Framerate = 30 },
                Sources = new()
                {
                    new() { Type = "ColorPlane", Color = "#CC4444", DisplayName = "Set one" },
                    new()
                    {
                        Type = "SimGroup",
                        SimulationLayers = new()
                        {
                            new() { Id = Guid.NewGuid(), Name = "Life A", LayerType = "Life", Enabled = true },
                            new() { Id = Guid.NewGuid(), Name = "Life B", LayerType = "Life", Enabled = true }
                        }
                    }
                }
            };
            var broken = new LayerConfigFile
            {
                Sources = new()
                {
                    new() { Type = "ColorPlane", DisplayName = "Staged but never live" },
                    new() { Type = "File", FilePath = Path.Combine(directory, "missing.mp4") }
                }
            };
            File.WriteAllText(Path.Combine(directory, "House scene.lifevizlayers.json"), JsonSerializer.Serialize(first));
            File.WriteAllText(Path.Combine(directory, "Set one.lifevizlayers.json"), JsonSerializer.Serialize(second));
            File.WriteAllText(Path.Combine(directory, "Missing media.lifevizlayers.json"), JsonSerializer.Serialize(broken));
            string bankPath = Path.Combine(directory, "Friday bank.json");
            File.WriteAllText(bankPath, """{"scenes":["House scene.lifevizlayers.json"]}""");
            RequireSceneCheck(SceneBank.Load(bankPath).Scenes.Count == 1, "A bank must allow a single scene.");
            File.WriteAllText(bankPath, """{"scenes":[]}""");
            bool emptyRejected = false;
            try { SceneBank.Load(bankPath); }
            catch (InvalidDataException) { emptyRejected = true; }
            RequireSceneCheck(emptyRejected, "An empty bank must fail validation.");
            File.WriteAllText(bankPath, """
                {"scenes":["House scene.lifevizlayers.json","Missing media.lifevizlayers.json","Set one.lifevizlayers.json"]}
                """);

            var bank = SceneBank.Load(bankPath);
            var output = MainWindow.GetSceneBankDisplays().OrderBy(display => display.IsPrimary).First();
            var app = new App
            {
                StartupSceneBank = bank,
                SceneBankOptions = new SceneBankLaunchOptions(output.DeviceName),
                ShutdownMode = ShutdownMode.OnExplicitShutdown
            };
            app.DispatcherUnhandledException += (_, args) =>
            {
                Console.Error.WriteLine(args.Exception);
                app.Shutdown(1);
            };
            app.Startup += (_, _) =>
            {
                var primary = new MainWindow.SceneBankDisplay(@"\\.\DISPLAY1", new Int32Rect(0, 0, 1920, 1080), new Int32Rect(0, 0, 1920, 1040), true);
                var projector = new MainWindow.SceneBankDisplay(@"\\.\DISPLAY2", new Int32Rect(1920, 0, 1920, 1080), new Int32Rect(1920, 0, 1920, 1040), false);
                var setup = new SceneBankLaunchWindow(new[] { primary, projector }, primary.DeviceName)
                {
                    ShowActivated = false,
                    Opacity = 0
                };
                RequireSceneCheck(!setup.StartWithControlsButton.IsEnabled && !setup.SaveBankButton.IsEnabled,
                    "An empty new bank should wait for scene exports.");
                string houseExport = Path.Combine(directory, "House scene.lifevizlayers.json");
                string setExport = Path.Combine(directory, "Set one.lifevizlayers.json");
                string brokenExport = Path.Combine(directory, "Missing media.lifevizlayers.json");
                string builtBank = Path.Combine(directory, "Built in the editor.json");
                setup.AddScenes(new[] { setExport, brokenExport, houseExport });
                setup.SceneList.SelectedIndex = 2;
                setup.MoveUpButton.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
                setup.MoveUpButton.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
                setup.SceneList.SelectedIndex = 2;
                setup.RemoveButton.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
                setup.SaveBank(builtBank);
                RequireSceneCheck(SceneBank.ReadPaths(builtBank).SequenceEqual(new[] { houseExport, setExport }) &&
                    File.ReadAllText(builtBank).Contains("\"House scene.lifevizlayers.json\"", StringComparison.Ordinal),
                    "The builder must save the edited scene order with paths relative to the bank.");

                setup.OpenBank(bankPath);
                RequireSceneCheck(setup.SceneList.Items.Count == 3 && setup.BankPath == bankPath &&
                    setup.BuildOptions(showControls: false).DisplayDevice == primary.DeviceName,
                    "Open Bank must replace the list and preserve the default projection choice.");
                setup.DisplayList.SelectedItem = projector;
                var start = MainWindow.CreateSceneBankStartInfo(bankPath, setup.BuildOptions(showControls: false));
                string[] expectedArgs = { SceneBank.LaunchOption, bankPath, SceneBank.DisplayOption, projector.DeviceName };
                RequireSceneCheck(start.ArgumentList.TakeLast(expectedArgs.Length).SequenceEqual(expectedArgs),
                    "The UI must pass the selected display and whole bank path as distinct arguments.");
                setup.Loaded += (_, _) => setup.Dispatcher.BeginInvoke(new Action(() =>
                    setup.StartWithControlsButton.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent))));
                RequireSceneCheck(setup.ShowDialog() == true &&
                    MainWindow.CreateSceneBankStartInfo(bankPath, setup.Options).ArgumentList.Last() == SceneBank.ControlsOption,
                    "Start with Scene Controls must launch the popout.");

                var window = new MainWindow { ShowActivated = false, ShowInTaskbar = false, Opacity = 0 };
                app.MainWindow = window;
                window.Loaded += async (_, _) =>
                {
                    await window.RunSceneBankChecksAsync();
                    Console.WriteLine("Scene bank smoke passed: bank creation and editing, launch options, independent Scene Controls, fullscreen output, controller switching, staged failure, live presentation, simulation release, and continuous analysis state.");
                    app.Shutdown(0);
                };
                window.Show();
            };
            return app.Run();
        }
        finally
        {
            foreach (string path in Directory.EnumerateFiles(directory)) File.Delete(path);
            Directory.Delete(directory);
        }
    }
}
