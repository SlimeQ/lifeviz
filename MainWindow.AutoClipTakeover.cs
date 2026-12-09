using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;

namespace lifeviz;

public partial class MainWindow
{
    private readonly Dictionary<string, double> _visibilityTakeovers = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<CaptureSource> _groupsWithLiveTakeovers = new();
    private readonly HashSet<string> _visibilityGroupsAppliedInBranch = new(StringComparer.OrdinalIgnoreCase);

    // Read all published clip frames first. Both compositors use the same weights,
    // including when an AutoClip and its fallback are in different branches.
    private void UpdateVisibilityGroups(List<CaptureSource> sources)
    {
        _visibilityTakeovers.Clear();
        _groupsWithLiveTakeovers.Clear();
        CollectVisibilityTakeovers(sources, branchVisible: true);
        if (_visibilityTakeovers.Count > 0)
        {
            _visibilityGroupsAppliedInBranch.Clear();
            ApplyVisibilityTakeovers(sources);
            _groupsWithLiveTakeovers.Clear();
        }
    }

    private bool CollectVisibilityTakeovers(List<CaptureSource> sources, bool branchVisible)
    {
        bool hasLiveTakeover = false;
        foreach (var source in sources)
        {
            source.VisibilityOpacity = 1;
            bool visible = branchVisible && source.IsEnabledInScene && source.Opacity > 0;
            if (source.Type == CaptureSource.SourceType.Group)
            {
                if (CollectVisibilityTakeovers(source.Children, visible))
                {
                    _groupsWithLiveTakeovers.Add(source);
                    hasLiveTakeover = true;
                }
                continue;
            }

            if (!visible || source.Type != CaptureSource.SourceType.AutoClip || !source.AutoClipTakeover ||
                source.HasError || source.LastFrame == null || string.IsNullOrWhiteSpace(source.VisibilityGroup))
                continue;

            double opacity = source.AutoClip?.GetVisualOpacity(source.AutoClipFadeSeconds) ?? 0;
            if (opacity <= 0) continue;

            _visibilityTakeovers.TryGetValue(source.VisibilityGroup, out double strongest);
            _visibilityTakeovers[source.VisibilityGroup] = Math.Max(strongest, opacity);
            hasLiveTakeover = true;
        }
        return hasLiveTakeover;
    }

    private void ApplyVisibilityTakeovers(List<CaptureSource> sources)
    {
        foreach (var source in sources)
        {
            if (!source.IsEnabledInScene) continue;

            bool isGroup = source.Type == CaptureSource.SourceType.Group;
            bool canFade = source.Type != CaptureSource.SourceType.SimGroup &&
                !(source.Type == CaptureSource.SourceType.AutoClip && source.AutoClipTakeover) &&
                !(isGroup && _groupsWithLiveTakeovers.Contains(source));
            double takeover = 0;
            bool applied = canFade &&
                _visibilityTakeovers.TryGetValue(source.VisibilityGroup, out takeover) &&
                _visibilityGroupsAppliedInBranch.Add(source.VisibilityGroup);
            if (applied) source.VisibilityOpacity = 1 - takeover;

            if (isGroup) ApplyVisibilityTakeovers(source.Children);

            // A fallback group already fades its whole output for this label.
            // Matching children inherit that fade through the composite.
            if (applied) _visibilityGroupsAppliedInBranch.Remove(source.VisibilityGroup);
        }
    }


    internal void UpdateSourceVisibilityFromEditor(Guid sourceId, string? group, bool takeover)
    {
        RunWithoutLayerEditorRefresh(() =>
        {
            var source = FindSourceById(sourceId);
            if (source == null) return;
            source.VisibilityGroup = (group ?? string.Empty).Trim();
            source.AutoClipTakeover = source.Type == CaptureSource.SourceType.AutoClip && takeover;
            RenderFrame();
            SaveConfig();
        });
    }

    internal void UpdateAutoClipPlaybackOptionsFromEditor(Guid sourceId, bool startWithDelay, bool inOrder, bool wholeFile)
    {
        RunWithoutLayerEditorRefresh(() =>
        {
            var source = FindSourceById(sourceId);
            if (source?.Type != CaptureSource.SourceType.AutoClip) return;
            source.AutoClipStartWithDelay = startWithDelay;
            source.AutoClipPlayInOrder = inOrder;
            source.AutoClipPlayWholeFile = wholeFile;
            ApplyAutoClipPlaybackOptions(source);
            RenderFrame();
            SaveConfig();
        });
    }

    private static void ApplyAutoClipPlaybackOptions(CaptureSource source) =>
        source.AutoClip?.SetPlaybackOptions(source.AutoClipStartWithDelay, source.AutoClipPlayInOrder, source.AutoClipPlayWholeFile);

    internal void ResetAutoClipSequenceFromEditor(Guid sourceId)
    {
        RunWithoutLayerEditorRefresh(() =>
        {
            var source = FindSourceById(sourceId);
            if (source?.AutoClip == null) return;
            source.AutoClip.ResetSequence();
            source.LastFrame = null;
            source.HasError = false;
            source.MissedFrames = 0;
            RenderFrame();
        });
    }

    private void AddVisibilityGroupMenu(MenuItem menu, CaptureSource source)
    {
        if (source.Type == CaptureSource.SourceType.SimGroup) return;
        var groupItem = new MenuItem
        {
            Header = string.IsNullOrWhiteSpace(source.VisibilityGroup)
                ? "Visibility Group... (independent)"
                : $"Visibility Group... ({source.VisibilityGroup})"
        };
        groupItem.Click += (_, _) =>
        {
            var dialog = new TextInputDialog("Visibility Group",
                "Use the same name for related layers anywhere in the scene. Leave blank for independent playback.", source.VisibilityGroup) { Owner = this };
            if (dialog.ShowDialog() != true) return;
            UpdateSourceVisibilityFromEditor(source.Id, dialog.InputText, source.AutoClipTakeover);
            RebuildSourcesMenu();
            NotifyLayerEditorSourcesChanged();
        };
        menu.Items.Add(groupItem);
        if (source.Type != CaptureSource.SourceType.AutoClip) return;

        var takeover = new MenuItem { Header = "Take Over Visibility Group", IsCheckable = true, IsChecked = source.AutoClipTakeover };
        takeover.Click += (_, _) =>
        {
            UpdateSourceVisibilityFromEditor(source.Id, source.VisibilityGroup, takeover.IsChecked);
            NotifyLayerEditorSourcesChanged();
        };
        menu.Items.Add(takeover);

        void AddOption(string label, Func<bool> read, Action<bool> write)
        {
            var item = new MenuItem { Header = label, IsCheckable = true, IsChecked = read() };
            item.Click += (_, _) =>
            {
                write(item.IsChecked);
                UpdateAutoClipPlaybackOptionsFromEditor(source.Id, source.AutoClipStartWithDelay, source.AutoClipPlayInOrder, source.AutoClipPlayWholeFile);
                NotifyLayerEditorSourcesChanged();
            };
            menu.Items.Add(item);
        }
        AddOption("Start with Delay", () => source.AutoClipStartWithDelay, value => source.AutoClipStartWithDelay = value);
        AddOption("Play Files in List Order", () => source.AutoClipPlayInOrder, value => source.AutoClipPlayInOrder = value);
        AddOption("Play Whole File", () => source.AutoClipPlayWholeFile, value => source.AutoClipPlayWholeFile = value);
        var reset = new MenuItem { Header = "Reset AutoClip Sequence" };
        reset.Click += (_, _) => ResetAutoClipSequenceFromEditor(source.Id);
        menu.Items.Add(reset);
    }
}
