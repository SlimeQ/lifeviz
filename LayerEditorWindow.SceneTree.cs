using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;

namespace lifeviz;

public partial class LayerEditorWindow
{
    private TextBox? _activeLayerNameEditor;

    internal void UpdateLayerSwitcherRows(IReadOnlyDictionary<Guid, LayerSwitcherChildState> children)
    {
        foreach (var source in EnumerateSources(_viewModel.Sources))
            source.SwitcherChildState = children.GetValueOrDefault(source.Id);
    }

    private void LayerTreeGoLive_Click(object sender, RoutedEventArgs e)
    {
        if (!ShouldApplyLive() ||
            sender is not Button { DataContext: LayerEditorSource { Parent: { } group, CanGoLive: true } child })
            return;

        e.Handled = true;
        _owner.GoLiveWithSwitcherChildFromEditor(group.Id, child.Id);
    }

    private void LayerTree_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.OriginalSource is TextBoxBase || sender is not TreeView { SelectedItem: { } selected } tree)
            return;

        if (ReferenceEquals(tree, SceneTree) && Keyboard.Modifiers == ModifierKeys.Control &&
            e.Key == Key.D && selected is LayerEditorSource source)
        {
            e.Handled = true;
            if (!e.IsRepeat) DuplicateLayer(source);
            return;
        }

        if (Keyboard.Modifiers != ModifierKeys.None) return;

        if (e.Key == Key.F2 && FindLayerTreeRow(tree, selected) is { } row)
        {
            e.Handled = true;
            if (!e.IsRepeat) StartLayerRename(row);
        }
        else if (e.Key == Key.Space)
        {
            e.Handled = true;
            if (!e.IsRepeat) ToggleTreeLayer(selected);
        }
    }

    private static Grid? FindLayerTreeRow(DependencyObject root, object layer)
    {
        if (root is Grid { Name: "LayerTreeRow" } row && ReferenceEquals(row.DataContext, layer)) return row;

        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var match = FindLayerTreeRow(VisualTreeHelper.GetChild(root, i), layer);
            if (match != null) return match;
        }
        return null;
    }

    private void LayerTreeRename_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Parent: Grid row }) StartLayerRename(row);
    }

    private void LayerTreeName_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount != 2 || sender is not FrameworkElement { Parent: Grid row }) return;
        e.Handled = true;
        StartLayerRename(row);
    }

    private void StartLayerRename(Grid row)
    {
        var editor = row.Children.OfType<TextBox>().FirstOrDefault();
        if (editor == null) return;
        if (_activeLayerNameEditor != null && !ReferenceEquals(_activeLayerNameEditor, editor))
            FinishLayerRename(_activeLayerNameEditor, commit: true, focusRow: false);

        if (ReferenceEquals(_activeLayerNameEditor, editor))
        {
            editor.Focus();
            return;
        }

        string name = row.DataContext switch
        {
            LayerEditorSource source => source.TreeLabel,
            LayerEditorSimulationLayer simulation => simulation.TreeLabel,
            _ => string.Empty
        };
        if (FindAncestor<TreeViewItem>(row) is { } item) item.IsSelected = true;

        editor.Text = name;
        _activeLayerNameEditor = editor;
        SetLayerNameEditing(row, editor, editing: true);
        editor.Focus();
        editor.SelectAll();
    }

    private static void SetLayerNameEditing(Grid row, TextBox editor, bool editing)
    {
        foreach (var label in row.Children.OfType<FrameworkElement>())
        {
            if (label.Name is "LayerTreeName" or "LayerTreeMetadata")
                label.Visibility = editing ? Visibility.Collapsed : Visibility.Visible;
        }
        editor.Visibility = editing ? Visibility.Visible : Visibility.Collapsed;
    }

    private void LayerTreeNameEditor_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (sender is not TextBox editor || e.Key is not (Key.Enter or Key.Escape)) return;

        e.Handled = true;
        FinishLayerRename(editor, commit: e.Key == Key.Enter, focusRow: true);
    }

    private void LayerTreeNameEditor_LostKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        if (sender is TextBox editor) FinishLayerRename(editor, commit: true, focusRow: false);
    }

    private void FinishLayerRename(TextBox editor, bool commit, bool focusRow)
    {
        if (!ReferenceEquals(_activeLayerNameEditor, editor)) return;
        _activeLayerNameEditor = null;
        string name = editor.Text.Trim();
        if (commit && name.Length > 0) RenameTreeLayer(editor.DataContext, name);
        if (editor.Parent is Grid row)
        {
            SetLayerNameEditing(row, editor, editing: false);
            if (focusRow) FindAncestor<TreeViewItem>(row)?.Focus();
        }
    }

    private void RenameTreeLayer(object layer, string name)
    {
        switch (layer)
        {
            case LayerEditorSource source when !string.Equals(name, source.TreeLabel, StringComparison.Ordinal):
                source.CustomName = name;
                source.DisplayName = name;
                if (ShouldApplyLive()) _owner.UpdateSourceDisplayName(source.Id, name);
                break;
            case LayerEditorSimulationLayer simulation when !string.Equals(name, simulation.TreeLabel, StringComparison.Ordinal):
                simulation.Name = name;
                if (ShouldApplyLive()) ApplySimulationLayerSettingsLive(force: true);
                break;
        }
    }

    private void LayerTreeToggle_Click(object sender, RoutedEventArgs e)
    {
        if (sender is CheckBox { DataContext: { } layer }) ToggleTreeLayer(layer);
    }

    private void ToggleTreeLayer(object layer)
    {
        if (_activeLayerNameEditor != null)
            FinishLayerRename(_activeLayerNameEditor, commit: true, focusRow: false);

        switch (layer)
        {
            case LayerEditorSource source:
                SetTreeLayerEnabled(source, !source.Enabled);
                break;
            case LayerEditorSimulationLayer simulation:
                SetTreeLayerEnabled(simulation, !simulation.Enabled);
                break;
        }
    }

    private void SetTreeLayerEnabled(object layer, bool enabled)
    {
        switch (layer)
        {
            case LayerEditorSource source:
                source.Enabled = enabled;
                if (ShouldApplyLive()) _owner.UpdateSourceEnabled(source.Id, enabled);
                break;
            case LayerEditorSimulationLayer simulation:
                simulation.Enabled = enabled;
                if (ShouldApplyLive()) ApplySimulationLayerSettingsLive(force: true);
                break;
        }
    }
}
