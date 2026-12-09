using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;

namespace lifeviz;

public partial class MainWindow
{
    private readonly Dictionary<Guid, LayerSwitcherChildState> _switcherChildren = new();

    // Selection is independent of the editor's enabled flags. Keep the live child
    // by reference so moving an entry around in the tree does not change the show.
    private bool RefreshLayerSwitcherSelections()
    {
        bool simulationChanged = false;
        _switcherChildren.Clear();
        foreach (var source in _sources) Visit(source, suppressed: false, ancestorsEnabled: true);
        _layerEditorWindow?.UpdateLayerSwitcherRows(_switcherChildren);
        return simulationChanged;

        void Visit(CaptureSource source, bool suppressed, bool ancestorsEnabled)
        {
            if (source.SuppressedByLayerSwitcher != suppressed && source.Type == CaptureSource.SourceType.SimGroup)
                simulationChanged = true;
            source.SuppressedByLayerSwitcher = suppressed;

            if (!source.SwitchChildren)
            {
                source.SelectedSwitchChild = null;
            }
            else if (source.SelectedSwitchChild is not { Enabled: true } selected || !source.Children.Contains(selected))
            {
                source.SelectedSwitchChild = source.Children.FirstOrDefault(child => child.Enabled);
            }

            bool enabled = ancestorsEnabled && source.IsEnabledInScene;
            foreach (var child in source.Children)
            {
                bool selected = ReferenceEquals(source.SelectedSwitchChild, child);
                if (source.SwitchChildren)
                {
                    _switcherChildren[child.Id] = !enabled || !child.Enabled
                        ? LayerSwitcherChildState.Unavailable
                        : selected ? LayerSwitcherChildState.Live : LayerSwitcherChildState.Available;
                }

                Visit(child, suppressed || (source.SwitchChildren && !selected), enabled);
            }
        }
    }

    internal void GoLiveWithSwitcherChildFromEditor(Guid groupId, Guid childId)
    {
        if (_sceneBankTransition || _switcherChildren.GetValueOrDefault(childId) != LayerSwitcherChildState.Available)
            return;

        var group = FindSourceById(groupId);
        if (group != null && group.Children.FirstOrDefault(child => child.Id == childId) is { } target)
            SelectLayerSwitcherChild(group, target);
    }

    internal void UpdateLayerSwitcherFromEditor(Guid id, bool enabled)
    {
        var group = FindSourceById(id);
        if (group?.Type != CaptureSource.SourceType.Group || group.SwitchChildren == enabled) return;

        group.SwitchChildren = enabled;
        ApplySourceDecodeActivation();
        RenderFrame();
        SaveConfig();
    }

    private void LayerSwitcher_OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Handled || RootContextMenu.IsOpen ||
            Keyboard.Modifiers != (ModifierKeys.Control | ModifierKeys.Shift) ||
            e.OriginalSource is TextBoxBase or PasswordBox or ComboBox)
            return;

        var direction = e.Key switch
        {
            Key.Left => SceneBankDirection.Left,
            Key.Right => SceneBankDirection.Right,
            Key.Down => SceneBankDirection.Down,
            _ => SceneBankDirection.None
        };
        if (direction == SceneBankDirection.None || FindLiveLayerSwitcher() == null) return;

        e.Handled = true;
        if (!e.IsRepeat) ApplyLayerSwitcherDirection(direction);
    }

    private CaptureSource? FindLiveLayerSwitcher()
    {
        return Find(_sources);

        static CaptureSource? Find(IEnumerable<CaptureSource> sources)
        {
            foreach (var source in sources)
            {
                if (!source.IsEnabledInScene) continue;
                if (source.SwitchChildren && source.Children.Count(child => child.Enabled) > 1) return source;
                var nested = Find(source.Children);
                if (nested != null) return nested;
            }

            return null;
        }
    }

    private bool ApplyLayerSwitcherDirection(SceneBankDirection direction)
    {
        if (_isShuttingDown || _isOfflineRendering || _sceneBankTransition) return false;
        var group = FindLiveLayerSwitcher();
        if (group == null) return false;

        var choices = group.Children.Where(child => child.Enabled).ToList();
        int selected = choices.IndexOf(group.SelectedSwitchChild!);
        int next = direction switch
        {
            SceneBankDirection.Left => selected < 0 ? choices.Count - 1 : (selected + choices.Count - 1) % choices.Count,
            SceneBankDirection.Right => (selected + 1) % choices.Count,
            SceneBankDirection.Down => 0,
            _ => selected
        };
        return next >= 0 && SelectLayerSwitcherChild(group, choices[next]);
    }

    private bool SelectLayerSwitcherChild(CaptureSource group, CaptureSource child)
    {
        if (_isShuttingDown || _isOfflineRendering || !group.SwitchChildren ||
            !child.Enabled || !group.Children.Contains(child)) return false;
        if (ReferenceEquals(group.SelectedSwitchChild, child)) return true;

        group.SelectedSwitchChild = child;
        ApplySourceDecodeActivation();
        ResetFramePumpCadence(scheduleImmediate: true);
        Logger.Info($"Layer switcher '{group.DisplayName}' selected '{child.DisplayName}'.");
        return true;
    }

    private void AddLayerSwitcherMenuItems(MenuItem menu, CaptureSource group)
    {
        var mode = new MenuItem { Header = "Layer Switcher", IsCheckable = true, IsChecked = group.SwitchChildren };
        mode.Click += (_, _) =>
        {
            UpdateLayerSwitcherFromEditor(group.Id, mode.IsChecked);
            RebuildSourcesMenu();
        };
        menu.Items.Add(mode);
        if (!group.SwitchChildren) return;

        var choices = new MenuItem { Header = "Live Child", IsEnabled = group.Children.Any(child => child.Enabled) };
        foreach (var child in group.Children)
        {
            var item = new MenuItem
            {
                Header = child.DisplayName,
                Tag = child,
                IsEnabled = child.Enabled,
                IsCheckable = true,
                IsChecked = ReferenceEquals(group.SelectedSwitchChild, child)
            };
            item.Click += (_, _) => SelectLayerSwitcherChild(group, child);
            choices.Items.Add(item);
        }
        choices.SubmenuOpened += (_, args) =>
        {
            if (!ReferenceEquals(args.Source, choices)) return;
            for (int index = 0; index < choices.Items.Count; index++)
            {
                if (choices.Items[index] is MenuItem item)
                    item.IsChecked = ReferenceEquals(group.SelectedSwitchChild, item.Tag);
            }
        };
        menu.Items.Add(choices);
    }
}
