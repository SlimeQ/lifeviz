using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;

namespace lifeviz;

public partial class LayerEditorWindow
{
    private void ChooseSyncedCrate_Click(object sender, RoutedEventArgs e)
    {
        if (ResolveSourceContext(sender) is not { } source || (!source.IsAutoClip && !source.IsProjectM)) return;

        var crates = _owner.ListSyncedCrates();
        if (crates.Count == 0)
        {
            MessageBox.Show(this, "Pull a crate in Crate Library, then choose it here.",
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
            DisplayMemberPath = nameof(SyncedCrateLibrary.SyncedCrate.Label),
            SelectedItem = crates.FirstOrDefault(crate =>
                string.Equals(crate.Folder, source.CrateFolder, StringComparison.OrdinalIgnoreCase))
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

        if (picker.ShowDialog() == true && list.SelectedItem is SyncedCrateLibrary.SyncedCrate crate)
            SetSyncedCrate(source, crate.Folder);
    }

    private void AutoClipCrateOptions_Click(object sender, RoutedEventArgs e)
    {
        if (ResolveSourceContext(sender) is { IsAutoClip: true, AutoClipCrateFolder: { } folder } source)
            _owner.EditAutoClipCrateOptions(this, source.CrateLabel, folder);
    }

    private void UseManualCratePlaylist_Click(object sender, RoutedEventArgs e)
    {
        if (ResolveSourceContext(sender) is { UsesCrate: true } source) SetSyncedCrate(source, null);
    }

    private void SetSyncedCrate(LayerEditorSource source, string? folder)
    {
        if (string.Equals(source.CrateFolder, folder, StringComparison.OrdinalIgnoreCase)) return;
        ApplyCratePlaylist(source, folder, null);
        RefreshCratePlaylist(source);
    }

    internal void RefreshSelectedCratePlaylist()
    {
        if (_viewModel.SelectedSource is { } source) RefreshCratePlaylist(source);
    }

    private void RefreshCratePlaylist(LayerEditorSource source)
    {
        var playlist = _owner.GetCratePlaylist(source);
        if (!source.CratePlaylist.Select(item => (item.Path, item.Enabled))
            .SequenceEqual(playlist.Select(item => (item.Path, item.Enabled))))
            source.CratePlaylist = playlist;
    }

    private void CratePlaylistToggle_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not CheckBox { DataContext: CratePlaylistEntry item, IsChecked: bool enabled } check ||
            FindAncestor<ListBox>(check)?.DataContext is not LayerEditorSource source)
            return;

        item.Enabled = enabled;
        CommitCratePlaylist(source);
    }

    private void CratePlaylistMove_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: ListBox list, CommandParameter: string direction } &&
            int.TryParse(direction, out int step))
            MoveCratePlaylistSelection(list, step);
    }

    private void MoveCratePlaylistSelection(ListBox list, int direction)
    {
        if (list.DataContext is not LayerEditorSource { UsesCrate: true } source) return;
        var selected = list.SelectedItems.Cast<CratePlaylistEntry>().ToHashSet();
        if (selected.Count == 0) return;

        var ordered = GetPlaylistOrder(source.CratePlaylist, selected, direction);
        if (ordered.SequenceEqual(source.CratePlaylist)) return;
        ApplyCrateOrder(list, source, ordered, ordered.Where(selected.Contains));
        list.ScrollIntoView(direction < 0 ? ordered.First(selected.Contains) : ordered.Last(selected.Contains));
    }

    private void ApplyCrateOrder(ListBox list, LayerEditorSource source, IReadOnlyList<CratePlaylistEntry> ordered,
        IEnumerable<CratePlaylistEntry> selected)
    {
        source.CratePlaylist = ordered;
        foreach (var item in selected) list.SelectedItems.Add(item);
        CommitCratePlaylist(source);
    }

    private void CommitCratePlaylist(LayerEditorSource source)
    {
        var entries = source.CratePlaylist;
        var saved = source.IsProjectM ? source.ProjectM.CrateEdits : source.AutoClipCrateEdits;
        var current = entries.Select(item => item.RelativePath).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var order = entries.Select(item => item.RelativePath)
            .Concat((saved?.Order ?? []).Where(path => !current.Contains(path))).ToArray();
        var omitted = entries.Where(item => !item.Enabled).Select(item => item.RelativePath)
            .Concat((saved?.Omitted ?? []).Where(path => !current.Contains(path))).ToArray();
        ApplyCratePlaylist(source, source.CrateFolder, new CratePlaylistEdits(order, omitted));
    }

    private void ApplyCratePlaylist(LayerEditorSource source, string? folder, CratePlaylistEdits? edits)
    {
        if (source.IsProjectM)
        {
            var settings = source.ProjectM.Clone();
            settings.CrateFolder = folder;
            settings.CrateEdits = edits;
            source.ProjectM = settings;
            if (ShouldApplyLive()) _owner.UpdateProjectMFromEditor(source.Id, settings);
        }
        else
        {
            source.AutoClipCrateFolder = folder;
            source.AutoClipCrateEdits = edits;
            if (ShouldApplyLive()) _owner.SetAutoClipCrateFromEditor(source.Id, folder, edits);
        }
    }
}
