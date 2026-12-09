using System;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace lifeviz;

internal static partial class SmokeTestRunner
{
    private static int RunSceneTreeSmokeTest(string? previewPath)
    {
        App.IsDiagnosticTestMode = true;
        var app = new App { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        Exception? failure = null;
        app.Startup += (_, _) =>
        {
            MainWindow? window = null;
            try
            {
                window = new MainWindow();
                window.RunSceneTreeChecks(previewPath);
                Console.WriteLine("Scene Tree smoke passed: row layout, Enter/Escape, source and simulation toggles, draft isolation, all source kinds, saved custom names, live switcher status, explicit Go Live controls, nested drag-and-drop, drag edge scrolling, and hover expansion.");
            }
            catch (Exception ex) { failure = ex; Console.WriteLine(ex); }
            finally
            {
                window?.ShutdownResources();
                app.Shutdown(failure == null ? 0 : 1);
            }
        };
        int result = app.Run();
        return failure == null ? result : 1;
    }
}

public partial class MainWindow
{
    internal void RunSceneTreeChecks(string? previewPath)
    {
        string config = Path.Combine(Path.GetTempPath(), $"lifeviz-scene-tree-{Guid.NewGuid():N}.json");
        _scenePersistenceTestPath = config;
        _configReady = true;
        var shared = CaptureSource.CreateGroup("Shared visuals");
        var plane = CaptureSource.CreateColorPlane(15, 55, 58, "Background wash");
        shared.Children.Add(plane);
        var sets = CaptureSource.CreateGroup("DJ sets");
        sets.SwitchChildren = true;
        var first = CaptureSource.CreateAutoClip(new FileCaptureService.AutoClipSession([], 2, 5, 0, 0), 2, 5, 0, 0);
        var second = CaptureSource.CreateAutoClip(new FileCaptureService.AutoClipSession([], 2, 5, 0, 0), 2, 5, 0, 0);
        second.SetCustomName("Late set with a long name that needs to fit in the scene tree");
        sets.Children.AddRange([first, second]);

        var simulation = CaptureSource.CreateSimulationGroup("Effects");
        var sim = new SimulationLayerSpec { Id = Guid.NewGuid(), Name = "Initial Life pattern" };
        simulation.SimulationLayers.Add(sim);
        shared.Children.Add(simulation);
        _sources.AddRange([shared, sets]);
        ApplySimulationLayersFromSourceStack(fallbackToDefault: false);
        ApplySourceDecodeActivation();

        OpenLayerEditor();
        var editor = _layerEditorWindow ?? throw new InvalidOperationException("Scene Tree did not open.");
        var buttons = SceneBankDirection.None;
        var controller = new SceneBankController(index => index == 0 ? buttons : null);
        try
        {
            editor.UpdateLayout();
            editor.ValidateSceneTreeForSmoke(shared.Id, plane.Id, first.Id, second.Id, simulation.Id, SwitchNext, previewPath);
            Require(first.DisplayName == "Heavy House fallback" && first.Enabled, "The saved AutoClip name was lost after a draft edit.");
            Require(simulation.SimulationLayers.Single().Name == "Room texture" && !simulation.SimulationLayers.Single().Enabled,
                "Simulation row changes did not reach the engine.");
            Require(ReferenceEquals(sets.SelectedSwitchChild, first) && second.Enabled && !second.IsEnabledInScene,
                "Tree toggles changed the authored state of an inactive switcher child.");

            UpdateAutoClipCrateFiles(first);
            Require(first.DisplayName == "Heavy House fallback", "A playlist refresh replaced the custom name.");
            SaveConfig();
            FlushPendingConfigSave();
            using var persisted = JsonDocument.Parse(File.ReadAllText(config));
            var savedClip = persisted.RootElement.GetProperty("Sources")[1].GetProperty("Children")[0];
            Require(savedClip.GetProperty("CustomName").GetString() == first.DisplayName &&
                savedClip.GetProperty("Enabled").GetBoolean(), "Autosave did not retain the renamed, enabled clip.");
            var restored = CaptureSource.CreateAutoClip(new FileCaptureService.AutoClipSession([], 2, 5, 0, 0), 2, 5, 0, 0);
            try
            {
                ApplySourceSettings(restored, savedClip.Deserialize<AppConfig.SourceConfig>()!);
                Require(restored.DisplayName == "Heavy House fallback", "The renamed AutoClip did not survive autosave restore.");
            }
            finally { restored.DisposeAutoClip(); }
        }
        finally
        {
            editor.Close();
            _configReady = false;
            File.Delete(config);
            File.Delete(config + ".bak");
        }

        void SwitchNext()
        {
            buttons = SceneBankDirection.None;
            PollSceneBankController(controller);
            buttons = SceneBankDirection.Right;
            PollSceneBankController(controller);
        }

        static void Require(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException(message);
        }
    }
}

public partial class LayerEditorWindow
{
    internal void ValidateSceneTreeForSmoke(Guid sharedId, Guid planeId, Guid clipId, Guid alternateId, Guid simulationId,
        Action switchNext, string? previewPath)
    {
        var clip = FindSourceById(_viewModel.Sources, clipId)!;
        var alternate = FindSourceById(_viewModel.Sources, alternateId)!;
        var plane = FindSourceById(_viewModel.Sources, planeId)!;
        var shared = FindSourceById(_viewModel.Sources, sharedId)!;
        var simulation = FindSourceById(_viewModel.Sources, simulationId)!;
        Check(FindLayerTreeRow(SceneTree, clip) != null && FindLayerTreeRow(SceneTree, plane) != null,
            "Nested source rows did not render.");

        Check(IsBadgeVisible(clip) && !IsBadgeVisible(alternate) && clip.Enabled && alternate.Enabled,
            "The initial badge did not distinguish the selected child from other enabled choices.");
        var clipRow = FindLayerTreeRow(SceneTree, clip)!;
        var alternateRow = FindLayerTreeRow(SceneTree, alternate)!;
        FindAncestor<TreeViewItem>(alternateRow)!.IsSelected = true;
        Check(IsBadgeVisible(clip) && !IsBadgeVisible(alternate),
            "Selecting a switcher child for editing changed the live child.");
        SetSelectedSource(clip);
        Check(StatusSlot(shared).Visibility == Visibility.Collapsed &&
            GoLiveButton(clip).Visibility == Visibility.Collapsed && GoLiveButton(alternate).IsEnabled,
            "Go Live was not limited to available switcher children.");
        GoLiveButton(alternate).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(IsBadgeVisible(alternate) && !IsBadgeVisible(clip) && ReferenceEquals(_viewModel.SelectedSource, clip),
            "Go Live did not switch immediately or changed the editor selection.");

        Toggle(clip);
        Check(!GoLiveButton(clip).IsEnabled && StatusSlot(clip).Visibility == Visibility.Visible,
            "A disabled child retained an enabled Go Live control.");
        GoLiveButton(clip).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(IsBadgeVisible(alternate), "A disabled child accepted Go Live.");
        Toggle(clip);
        GoLiveButton(clip).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(IsBadgeVisible(clip) && _viewModel.SelectedSource == clip, "Go Live did not return to the first child.");

        StartLayerRename(clipRow);
        var editing = clipRow.Children.OfType<TextBox>().Single();
        editing.Text = "In progress";
        switchNext();
        Check(!IsBadgeVisible(clip) && IsBadgeVisible(alternate) && clip.Enabled && alternate.Enabled &&
            ReferenceEquals(FindLayerTreeRow(SceneTree, clip), clipRow) &&
            editing.Text == "In progress" && editing.Visibility == Visibility.Visible,
            "Switching did not move the badge independently of checkboxes and inline editing.");
        FinishLayerRename(editing, commit: false, focusRow: true);
        Toggle(clip.Parent!);
        Check(!IsBadgeVisible(clip) && !IsBadgeVisible(alternate) &&
            !GoLiveButton(clip).IsEnabled && !GoLiveButton(alternate).IsEnabled,
            "A disabled switcher still had a live child or accepted Go Live.");
        Toggle(clip.Parent!);
        Check(IsBadgeVisible(alternate), "Re-enabling a switcher did not restore its live badge.");
        switchNext();
        Check(IsBadgeVisible(clip) && !IsBadgeVisible(alternate), "The badge did not follow the wraparound selection.");

        Rename(clip, "  Heavy House fallback  ", Key.Enter);
        Check(_owner.BuildLayerEditorSources().SelectMany(source => source.Children).Any(source =>
            source.Id == clipId && source.DisplayName == "Heavy House fallback"), "Enter did not commit the live name.");
        Rename(clip, "discard this", Key.Escape);
        Check(clip.DisplayName == "Heavy House fallback", "Escape committed a cancelled edit.");

        Toggle(shared);
        Check(plane.Enabled && !_owner.BuildLayerEditorSources().Single(source => source.Id == sharedId).Enabled,
            "Toggling a parent overwrote the child's authored checkbox.");
        Toggle(shared);

        SetSelectedSource(simulation);
        UpdateLayout();
        var effect = simulation.SimulationLayers.Single();
        Rename(effect, "Room texture", Key.Enter);
        Toggle(effect);
        Check(effect.Name == "Room texture" && !effect.Enabled, "Simulation row editing did not work.");

        if (!string.IsNullOrWhiteSpace(previewPath))
        {
            SetSelectedSource(clip);
            UpdateLayout();
            var bitmap = new RenderTargetBitmap((int)Math.Ceiling(SceneTree.ActualWidth),
                (int)Math.Ceiling(SceneTree.ActualHeight), 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(SceneTree);
            var png = new PngBitmapEncoder();
            png.Frames.Add(BitmapFrame.Create(bitmap));
            using var stream = File.Create(previewPath);
            png.Save(stream);
        }

        var moveAfter = ResolveSceneTreeDrop(plane, DropPoint(simulation, 0.9));
        Check(moveAfter != null, "A valid live reorder was rejected.");
        ApplySceneTreeDrop(plane, moveAfter!);
        Check(_owner.BuildLayerEditorSources()[0].Children[1].Id == plane.Id && IsBadgeVisible(Current(clipId)) &&
            _viewModel.SelectedSource?.Id == planeId, "A live reorder lost the layer order, active DJ set, or editor selection.");
        var moveBack = ResolveSceneTreeDrop(Current(planeId), DropPoint(Current(simulationId), 0.1));
        Check(moveBack != null, "The reverse live reorder was rejected.");
        ApplySceneTreeDrop(Current(planeId), moveBack!);
        Check(_owner.BuildLayerEditorSources()[0].Children[0].Id == plane.Id, "The live scene did not restore the order.");

        shared = Current(sharedId);
        plane = Current(planeId);
        clip = Current(clipId);
        alternate = Current(alternateId);
        simulation = Current(simulationId);

        SetLiveModeForSmoke(false);
        _viewModel.LiveMode = false;
        Check(!GoLiveButton(alternate).IsEnabled, "Draft Mode should not offer a live switch.");
        GoLiveButton(alternate).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(IsBadgeVisible(clip), "Draft Mode sent a live switch.");
        Rename(clip, "Draft set name", Key.Enter);
        Toggle(clip);
        var live = _owner.BuildLayerEditorSources().SelectMany(source => source.Children).Single(item => item.Id == clipId);
        Check(clip.DisplayName == "Draft set name" && !clip.Enabled && IsBadgeVisible(clip) &&
            live.DisplayName == "Heavy House fallback" && live.Enabled, "Draft row edits affected the live scene.");

        ValidateSceneTreeDropForSmoke(shared, plane, simulation, clip, alternate, previewPath);

        _viewModel.Sources = new ObservableCollection<LayerEditorSource>(
            Enum.GetValues<LayerEditorSourceKind>().Select(kind =>
                new LayerEditorSource { Id = Guid.NewGuid(), Kind = kind, DisplayName = kind.ToString() }));
        UpdateLayout();
        foreach (var source in _viewModel.Sources)
            Rename(source, $"Named {source.Kind}", Key.Enter);
        var project = LayerConfigFile.FromEditorSources(_viewModel.Sources, [], _owner.GetProjectSettingsForEditor());
        var restored = LayerConfigFile.Parse(JsonSerializer.Serialize(project)).ToEditorSources();
        Check(Enum.GetValues<LayerEditorSourceKind>().All(kind => restored.Any(layer =>
            layer.Kind == kind && layer.CustomName == $"Named {kind}" && layer.TreeLabel == layer.CustomName)),
            "A source type lost its custom name in scene save/load.");

        LayerEditorSource Current(Guid id) => FindSourceById(_viewModel.Sources, id)!;

        Point DropPoint(LayerEditorSource model, double fraction)
        {
            var row = GetSceneTreeBounds(FindLayerTreeRow(SceneTree, model)!);
            return new Point(row.Left + row.Width / 2, row.Top + row.Height * fraction);
        }

        bool IsBadgeVisible(LayerEditorSource model) =>
            StatusSlot(model).Children.OfType<Border>().Single().Visibility == Visibility.Visible;

        Button GoLiveButton(LayerEditorSource model) => StatusSlot(model).Children.OfType<Button>().Single();

        Grid StatusSlot(LayerEditorSource model)
        {
            var row = FindLayerTreeRow(SceneTree, model) ?? throw new InvalidOperationException("Switcher row is missing.");
            return row.Children.OfType<StackPanel>().Single().Children.OfType<Grid>().Single();
        }

        void Rename(object model, string name, Key key)
        {
            var row = FindLayerTreeRow(this, model) ?? throw new InvalidOperationException("Rename row is missing.");
            row.Children.OfType<Button>().Single().RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var input = row.Children.OfType<TextBox>().Single();
            Check(input.Visibility == Visibility.Visible, "The rename button did not open inline editing.");
            input.Text = name;
            var args = new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(input), 0, key)
            {
                RoutedEvent = Keyboard.PreviewKeyDownEvent
            };
            input.RaiseEvent(args);
            Check(args.Handled && input.Visibility == Visibility.Collapsed, "The rename editor did not finish on Enter or Escape.");
        }

        void Toggle(object model)
        {
            var row = FindLayerTreeRow(this, model) ?? throw new InvalidOperationException("Toggle row is missing.");
            row.Children.OfType<CheckBox>().Single().RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        }

        static void Check(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException(message);
        }
    }
}
