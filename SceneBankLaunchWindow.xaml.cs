using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Windows;
using Microsoft.Win32;
using SceneBankDisplay = lifeviz.MainWindow.SceneBankDisplay;

namespace lifeviz;

internal partial class SceneBankLaunchWindow : Window
{
    private sealed record Entry(string Path)
    {
        public string Name => SceneBank.GetSceneName(Path);
    }

    private readonly ObservableCollection<Entry> _scenes = new();
    private bool _dirty;

    internal SceneBankLaunchWindow(IReadOnlyList<SceneBankDisplay> displays, string? currentDisplay)
    {
        InitializeComponent();
        DisplayList.ItemsSource = displays;
        DisplayList.SelectedItem = displays.FirstOrDefault(display => display.DeviceName == currentDisplay) ?? displays.FirstOrDefault();
        DisplayList.IsEnabled = displays.Count > 1;
        ControlsLocationText.Text = displays.Count > 1
            ? "Scene Controls opens on a separate display. F2 shows or hides it."
            : "With one display, Scene Controls appears over the visuals. F2 shows or hides it.";

        SceneList.ItemsSource = _scenes;
        SceneList.SelectionChanged += (_, _) => RefreshState();
        RefreshState();
    }

    internal string? BankPath { get; private set; }
    internal SceneBankLaunchOptions Options { get; private set; } = new();
    internal SceneBankLaunchOptions BuildOptions(bool showControls) =>
        new((DisplayList.SelectedItem as SceneBankDisplay)?.DeviceName, showControls);

    private void NewBank_Click(object sender, RoutedEventArgs e)
    {
        if (!ConfirmDiscard()) return;
        _scenes.Clear();
        BankPath = null;
        _dirty = false;
        ClearError();
        RefreshState();
    }

    private void OpenBank_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Title = "Open a Scene Bank", Filter = "Scene bank JSON (*.json)|*.json" };
        if (dialog.ShowDialog(this) != true || !ConfirmDiscard()) return;

        try { OpenBank(dialog.FileName); }
        catch (Exception ex) { ShowError(ex.Message); }
    }

    internal void OpenBank(string path)
    {
        var entries = SceneBank.ReadPaths(path);
        _scenes.Clear();
        foreach (string scene in entries) _scenes.Add(new Entry(scene));
        SceneList.SelectedIndex = 0;
        BankPath = path;
        _dirty = false;
        ClearError();
        RefreshState();
    }

    private void AddScenes_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = "Add Scene Exports",
            Filter = "LifeViz scene exports (*.lifevizlayers.json)|*.lifevizlayers.json|JSON files (*.json)|*.json",
            Multiselect = true
        };
        if (dialog.ShowDialog(this) == true) AddScenes(dialog.FileNames);
    }

    internal void AddScenes(IReadOnlyList<string> files)
    {
        int firstAdded = _scenes.Count;
        foreach (string file in files) _scenes.Add(new Entry(Path.GetFullPath(file)));
        SceneList.SelectedIndex = firstAdded;
        MarkEdited();
    }

    private void MoveUp_Click(object sender, RoutedEventArgs e) => MoveScene(-1);
    private void MoveDown_Click(object sender, RoutedEventArgs e) => MoveScene(1);

    private void MoveScene(int direction)
    {
        int selected = SceneList.SelectedIndex;
        int destination = selected + direction;
        if (selected < 0 || destination < 0 || destination >= _scenes.Count) return;
        _scenes.Move(selected, destination);
        SceneList.SelectedIndex = destination;
        MarkEdited();
    }

    private void RemoveScene_Click(object sender, RoutedEventArgs e)
    {
        int selected = SceneList.SelectedIndex;
        if (selected < 0) return;
        _scenes.RemoveAt(selected);
        SceneList.SelectedIndex = Math.Min(selected, _scenes.Count - 1);
        MarkEdited();
    }

    private void SaveBank_Click(object sender, RoutedEventArgs e) => PromptSaveBank();

    private bool PromptSaveBank()
    {
        string? reference = BankPath ?? _scenes.FirstOrDefault()?.Path;
        var dialog = new SaveFileDialog
        {
            Title = "Save Scene Bank",
            Filter = "Scene bank JSON (*.json)|*.json",
            FileName = BankPath == null ? "bank.json" : Path.GetFileName(BankPath),
            InitialDirectory = reference == null ? "" : Path.GetDirectoryName(reference),
            DefaultExt = ".json",
            AddExtension = true
        };
        if (dialog.ShowDialog(this) != true) return false;
        try
        {
            SaveBank(dialog.FileName);
            return true;
        }
        catch (Exception ex)
        {
            ShowError(ex.Message);
            return false;
        }
    }

    internal void SaveBank(string path)
    {
        SceneBank.Save(path, _scenes.Select(scene => scene.Path).ToArray());
        BankPath = Path.GetFullPath(path);
        _dirty = false;
        ClearError();
        RefreshState();
    }

    private void StartWithControls_Click(object sender, RoutedEventArgs e) => StartShow(showControls: true);
    private void StartFullscreen_Click(object sender, RoutedEventArgs e) => StartShow(showControls: false);

    private void StartShow(bool showControls)
    {
        if ((BankPath == null || _dirty) && !PromptSaveBank()) return;
        try
        {
            SceneBank.Load(BankPath!);
            Options = BuildOptions(showControls);
            DialogResult = true;
        }
        catch (Exception ex) { ShowError(ex.Message); }
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        if (!e.Cancel && !ConfirmDiscard()) e.Cancel = true;
        base.OnClosing(e);
    }

    private bool ConfirmDiscard() => !_dirty || MessageBox.Show(this,
        "Discard changes to this scene bank?", "Scene Banks", MessageBoxButton.YesNo,
        MessageBoxImage.Question, MessageBoxResult.No) == MessageBoxResult.Yes;

    private void MarkEdited()
    {
        _dirty = true;
        ClearError();
        RefreshState();
    }

    private void RefreshState()
    {
        string name = BankPath == null ? "Untitled bank" : Path.GetFileNameWithoutExtension(BankPath);
        BankNameText.Text = _dirty ? name + " *" : name;
        BankNameText.ToolTip = BankPath;
        int selected = SceneList.SelectedIndex;
        bool hasScenes = _scenes.Count > 0;
        EmptyText.Visibility = hasScenes ? Visibility.Collapsed : Visibility.Visible;
        NewBankButton.IsEnabled = hasScenes || BankPath != null;
        SaveBankButton.IsEnabled = hasScenes;
        StartFullscreenButton.IsEnabled = hasScenes;
        StartWithControlsButton.IsEnabled = hasScenes;
        RemoveButton.IsEnabled = selected >= 0;
        MoveUpButton.IsEnabled = selected > 0;
        MoveDownButton.IsEnabled = selected >= 0 && selected < _scenes.Count - 1;
    }

    private void ShowError(string message)
    {
        ErrorText.Text = message;
        ErrorText.Visibility = Visibility.Visible;
    }

    private void ClearError() => ErrorText.Visibility = Visibility.Collapsed;
}
