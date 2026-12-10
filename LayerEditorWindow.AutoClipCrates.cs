using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;

namespace lifeviz;

public partial class LayerEditorWindow
{
    private void AutoClipChooseCrate_Click(object sender, RoutedEventArgs e)
    {
        if (ResolveSourceContext(sender) is not { IsAutoClip: true } source) return;

        var crates = _owner.ListSyncedAutoClipCrates();
        if (crates.Count == 0)
        {
            MessageBox.Show(this, "Pull a crate with Sync Crates to Media Library, then choose it here.",
                "Choose Synced Crate", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var picker = new Window
        {
            Owner = this, Title = "Choose Synced Crate", Width = 470, Height = 340,
            MinWidth = 330, MinHeight = 240, WindowStartupLocation = WindowStartupLocation.CenterOwner,
            ShowInTaskbar = false
        };
        var list = new ListBox
        {
            ItemsSource = crates,
            DisplayMemberPath = nameof(AutoClipCrateLibrary.SyncedCrate.Label),
            SelectedItem = crates.FirstOrDefault(crate =>
                string.Equals(crate.Folder, source.AutoClipCrateFolder, StringComparison.OrdinalIgnoreCase))
        };
        var use = new Button { Content = "Use Crate", IsDefault = true, MinWidth = 90, Margin = new Thickness(0, 0, 8, 0) };
        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 10, 0, 0)
        };
        buttons.Children.Add(use);
        buttons.Children.Add(new Button { Content = "Cancel", IsCancel = true, MinWidth = 74 });
        var panel = new DockPanel { Margin = new Thickness(16) };
        DockPanel.SetDock(buttons, Dock.Bottom);
        panel.Children.Add(buttons);
        panel.Children.Add(list);
        picker.Content = panel;

        use.IsEnabled = list.SelectedItem != null;
        list.SelectionChanged += (_, _) => use.IsEnabled = list.SelectedItem != null;
        use.Click += (_, _) => picker.DialogResult = true;
        picker.Loaded += (_, _) => list.Focus();

        if (picker.ShowDialog() == true && list.SelectedItem is AutoClipCrateLibrary.SyncedCrate crate)
            SetAutoClipCrate(source, crate.Folder);
    }

    private void AutoClipCrateOptions_Click(object sender, RoutedEventArgs e)
    {
        if (ResolveSourceContext(sender) is { IsAutoClip: true, AutoClipCrateFolder: { } folder } source)
            _owner.EditAutoClipCrateOptions(this, source.AutoClipCrateLabel, folder);
    }

    private void AutoClipUseManualFiles_Click(object sender, RoutedEventArgs e)
    {
        if (ResolveSourceContext(sender) is { IsAutoClip: true } source) SetAutoClipCrate(source, null);
    }

    private void SetAutoClipCrate(LayerEditorSource source, string? folder)
    {
        source.AutoClipCrateFolder = folder;
        if (ShouldApplyLive()) _owner.SetAutoClipCrateFromEditor(source.Id, folder);
    }
}
