using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;

namespace lifeviz;

internal partial class SceneBankControlsWindow : Window
{
    private readonly SceneBank _bank;
    private readonly Func<Task> _unloadBank;

    internal SceneBankControlsWindow(SceneBank bank, int liveIndex, Action<int> takeScene, Func<Task> unloadBank)
    {
        InitializeComponent();
        _bank = bank;
        _unloadBank = unloadBank;
        for (int i = 0; i < bank.Scenes.Count; i++)
        {
            int index = i;
            string name = bank.Scenes[index].Name;
            var button = new Button
            {
                Content = new TextBlock { Text = name, TextWrapping = TextWrapping.Wrap },
                HorizontalContentAlignment = HorizontalAlignment.Left,
                MinHeight = 34,
                Padding = new Thickness(10, 4, 10, 4),
                Margin = new Thickness(0, 0, 0, 6)
            };
            AutomationProperties.SetName(button, $"Take {name} live");
            button.Click += (_, _) => takeScene(index);
            SceneButtons.Children.Add(button);
        }
        ShowLiveScene(liveIndex);
    }

    internal void ShowLiveScene(int index)
    {
        LiveSceneText.Text = _bank.Scenes[index].Name;
        SwitchErrorText.Visibility = Visibility.Collapsed;
    }

    internal void ShowSwitchError(string name, string message)
    {
        SwitchErrorText.Text = $"Couldn't switch to {name}. {message}";
        SwitchErrorText.Visibility = Visibility.Visible;
    }

    private void HideControls_Click(object sender, RoutedEventArgs e) => Close();

    private async void UnloadBank_Click(object sender, RoutedEventArgs e) => await _unloadBank();
}
