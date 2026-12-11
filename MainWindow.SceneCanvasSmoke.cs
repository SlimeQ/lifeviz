using System;
using System.Text.Json;
using System.Windows.Threading;

namespace lifeviz;

public partial class MainWindow
{
    internal bool RunSceneCanvasSmoke()
    {
        if (!_renderLoopAttached) InitializeVisualizer();
        _sources.Clear();
        ClearSimulationLayers();
        _sceneCanvas = default;
        ApplyDimensions(144, 24, DefaultAspectRatio, persist: false);
        var wide = CaptureSource.CreateFile("wide", "Wide base", 320, 180);
        var square = CaptureSource.CreateFile("square", "Square base", 240, 240);
        _sources.Add(wide);

        ApplySceneCanvas(LayerGroupCanvas.ParseOrAuto("4:3"));
        CheckDimensions(192, 144);
        _sources[0] = square;
        if (UpdatePrimaryAspectIfNeeded()) throw new InvalidOperationException("Replacing the base layer changed the locked aspect.");
        CheckDimensions(192, 144);
        ApplyDimensions(180, null, persist: false);
        CheckDimensions(240, 180);

        var resolution = LayerGroupCanvas.ParseOrAuto("300x150");
        ApplySceneCanvas(resolution);
        CheckDimensions(300, 150);
        _sources[0] = wide;
        UpdatePrimaryAspectIfNeeded();
        ApplyDimensions(480, null, persist: false);
        CheckDimensions(300, 150);
        if (SceneHeightMenuItem.IsEnabled || !SceneCanvasMenuItem.Header.ToString()!.Contains("300×150", StringComparison.Ordinal))
            throw new InvalidOperationException("The App Controls menu did not reflect the fixed scene resolution.");

        var config = JsonSerializer.Deserialize<AppConfig>(SerializeCurrentConfig())!;
        var project = LayerConfigFile.FromEditorSources([], [], GetProjectSettingsForEditor());
        var settings = LayerConfigFile.Parse(JsonSerializer.Serialize(project)).ToEditorProjectSettings();
        if (ReadSavedSceneCanvas(config) != resolution || settings.SceneCanvas != resolution)
            throw new InvalidOperationException("The scene canvas lock was lost in autosave or a project file.");
        var legacy = new AppConfig { AspectRatioLocked = true, LockedAspectRatio = 16.0 / 9 };
        if (ReadSavedSceneCanvas(legacy) != LayerGroupCanvas.ParseOrAuto("16:9"))
            throw new InvalidOperationException("A legacy 16:9 lock did not migrate.");
        if (LayerConfigFile.Parse(JsonSerializer.Serialize(legacy)).ToEditorProjectSettings().SceneCanvas != LayerGroupCanvas.ParseOrAuto("16:9"))
            throw new InvalidOperationException("Recovering a legacy autosave did not restore the previous lock.");

        var editor = new LayerEditorWindow(this);
        try
        {
            editor.Show();
            Dispatcher.Invoke(() => { }, DispatcherPriority.Background);
            if (editor.SimulationHeightComboBox.IsEnabled || !Equals(editor.SimulationHeightComboBox.SelectedItem, 150))
                throw new InvalidOperationException("The Scene Editor did not show the custom locked height.");

            ApplySceneCanvas(default);
            editor.RefreshSceneCanvasSettings(default);
            Dispatcher.Invoke(() => { }, DispatcherPriority.Background);
            CheckDimensions(267, 150);
            if (!editor.SimulationHeightComboBox.IsEnabled || !Equals(editor.SimulationHeightComboBox.SelectedItem, 150))
                throw new InvalidOperationException("Returning to Auto reset the custom height.");
        }
        finally { editor.Close(); }

        _sources[0] = square;
        if (!UpdatePrimaryAspectIfNeeded()) throw new InvalidOperationException("Auto failed to follow the new primary layer.");
        CheckDimensions(150, 150);
        ApplyBankScene(settings, [wide]);
        CheckDimensions(300, 150);

        Logger.Info("Scene canvas smoke passed: primary-layer swaps, aspect and exact locks, legacy migration, editor height, Auto, and scene-bank restore.");
        return true;

        void CheckDimensions(int width, int height)
        {
            var engine = GetReferenceSimulationEngine();
            if (engine.Columns != width || engine.Rows != height || _displayWidth != width || _displayHeight != height)
                throw new InvalidOperationException($"Expected {width}x{height}. Grid {engine.Columns}x{engine.Rows}, display {_displayWidth}x{_displayHeight}.");
        }
    }
}
