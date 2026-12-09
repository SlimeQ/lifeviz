using System.Windows;
using System.Windows.Input;

namespace lifeviz;

public partial class MainWindow
{
    private SceneBankControlsWindow? _sceneBankControls;

    private void OpenSceneBank_Click(object sender, RoutedEventArgs e)
        => OpenSceneBanks(_rootContextMenuDialogOwner ?? this);

    internal void OpenSceneBanks(Window owner)
    {
        if (_sceneBankTransition || _isShuttingDown) return;

        var setup = new SceneBankLaunchWindow(_sceneBank?.ManifestPath) { Owner = owner };
        if (setup.ShowDialog() != true || setup.SelectedBank == null) return;
        if (!TryLoadSceneBank(setup.SelectedBank, setup.ShowControls, out string? error))
            MessageBox.Show(owner, error ?? "The bank's first scene could not be loaded.", "LifeViz Scene Bank", MessageBoxButton.OK, MessageBoxImage.Error);
    }

    private void ShowSceneBankControls_Click(object sender, RoutedEventArgs e) => ShowSceneBankControls();

    private async void UnloadSceneBank_Click(object sender, RoutedEventArgs e) => await UnloadSceneBankAsync();

    private void SceneBankControls_OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (_sceneBank == null || e.Key != Key.F2 || Keyboard.Modifiers != ModifierKeys.None) return;
        e.Handled = true;
        if (!e.IsRepeat) ToggleSceneBankControls();
    }

    private void ToggleSceneBankControls()
    {
        if (_sceneBankControls != null)
            _sceneBankControls.Close();
        else
            ShowSceneBankControls();
    }

    private void ShowSceneBankControls()
    {
        if (_sceneBank == null || _sceneBankIndex < 0 || _sceneBankTransition || _isShuttingDown) return;
        if (_sceneBankControls != null)
        {
            _sceneBankControls.Activate();
            return;
        }

        var panel = new SceneBankControlsWindow(_sceneBank, _sceneBankIndex,
            index => TrySwitchBankScene(index), UnloadSceneBankAsync)
        {
            Owner = this,
            Opacity = Opacity,
            ShowActivated = ShowActivated
        };
        panel.PreviewKeyDown += SceneBankControls_OnPreviewKeyDown;
        panel.PreviewKeyDown += LayerSwitcher_OnPreviewKeyDown;
        panel.Closed += (_, _) => _sceneBankControls = null;
        _sceneBankControls = panel;
        panel.Show();
    }

    private void UpdateSceneBankCommands()
    {
        bool active = _sceneBank != null && _sceneBankIndex >= 0;
        ShowSceneBankControlsMenuItem.IsEnabled = active;
        UnloadSceneBankMenuItem.Visibility = active ? Visibility.Visible : Visibility.Collapsed;
        OpenLayerEditorMenuItem.IsEnabled = !active;
        ChromeSceneEditorButton.IsEnabled = !active;
        SourcesMenu.IsEnabled = !active;
        AudioSourceMenu.IsEnabled = !active;
    }
}
