using System.IO;
using System.Windows;
using SceneBankDisplay = lifeviz.MainWindow.SceneBankDisplay;

namespace lifeviz;

internal partial class SceneBankLaunchWindow : Window
{
    internal SceneBankLaunchWindow(string bankPath, int sceneCount, IReadOnlyList<SceneBankDisplay> displays, string? currentDisplay)
    {
        InitializeComponent();
        BankNameText.Text = Path.GetFileNameWithoutExtension(bankPath);
        SceneCountText.Text = sceneCount == 1 ? "1 scene" : $"{sceneCount} scenes";
        DisplayList.ItemsSource = displays;
        DisplayList.SelectedItem = displays.FirstOrDefault(display => display.DeviceName == currentDisplay) ?? displays.FirstOrDefault();
        DisplayList.IsEnabled = displays.Count > 1;
        ControlsLocationText.Text = displays.Count > 1
            ? "Scene Controls opens on a separate display. Press F2 to show or hide it."
            : "With one display, Scene Controls appears over the visuals. Press F2 to show or hide it.";
    }

    internal SceneBankLaunchOptions Options => new((DisplayList.SelectedItem as SceneBankDisplay)?.DeviceName,
        ShowControlsCheckBox.IsChecked == true);

    private void StartShow_Click(object sender, RoutedEventArgs e) => DialogResult = true;
}
