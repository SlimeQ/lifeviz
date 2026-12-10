using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;

namespace lifeviz;

public partial class MainWindow
{
    private readonly Dictionary<string, double> _visibilityTakeovers = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<CaptureSource> _groupsWithLiveTakeovers = new();
    private readonly HashSet<CaptureSource> _liveGroupTakeovers = new();
    private readonly HashSet<string> _visibilityGroupsHandledInBranch = new(StringComparer.OrdinalIgnoreCase);

    // Read all published clip frames first. Both compositors use the same weights,
    // including when an AutoClip and its fallback are in different branches.
    private void UpdateVisibilityGroups(List<CaptureSource> sources)
    {
        _visibilityTakeovers.Clear();
        _groupsWithLiveTakeovers.Clear();
        _liveGroupTakeovers.Clear();
        CollectVisibilityTakeovers(sources, branchVisible: true, needClipEnvelope: false);
        if (_visibilityTakeovers.Count > 0)
        {
            _visibilityGroupsHandledInBranch.Clear();
            ApplyVisibilityTakeovers(sources);
            _groupsWithLiveTakeovers.Clear();
            _liveGroupTakeovers.Clear();
        }
    }

    private (double ClipEnvelope, bool HasTakeover) CollectVisibilityTakeovers(
        List<CaptureSource> sources, bool branchVisible, bool needClipEnvelope)
    {
        double clipEnvelope = 0;
        bool hasLiveTakeover = false;
        foreach (var source in sources)
        {
            source.VisibilityOpacity = 1;
            bool visible = branchVisible && source.IsEnabledInScene && source.Opacity > 0;
            bool takesOver = visible && source.AutoClipTakeover && !string.IsNullOrWhiteSpace(source.VisibilityGroup);
            if (source.Type == CaptureSource.SourceType.Group)
            {
                var children = CollectVisibilityTakeovers(source.Children, visible, needClipEnvelope || takesOver);
                clipEnvelope = Math.Max(clipEnvelope, children.ClipEnvelope);

                bool activeGroup = takesOver && children.ClipEnvelope > 0;
                if (activeGroup)
                {
                    RegisterVisibilityTakeover(source.VisibilityGroup, children.ClipEnvelope);
                    _liveGroupTakeovers.Add(source);
                }
                if (activeGroup || children.HasTakeover)
                {
                    _groupsWithLiveTakeovers.Add(source);
                    hasLiveTakeover = true;
                }
                continue;
            }

            if (!visible || (!needClipEnvelope && !takesOver) || source.Type != CaptureSource.SourceType.AutoClip ||
                source.HasError || source.LastFrame == null)
                continue;

            double opacity = source.AutoClip?.GetVisualOpacity(source.AutoClipFadeSeconds) ?? 0;
            clipEnvelope = Math.Max(clipEnvelope, opacity);
            if (takesOver && opacity > 0)
            {
                RegisterVisibilityTakeover(source.VisibilityGroup, opacity);
                hasLiveTakeover = true;
            }
        }
        return (clipEnvelope, hasLiveTakeover);
    }

    private void RegisterVisibilityTakeover(string group, double opacity)
    {
        _visibilityTakeovers.TryGetValue(group, out double strongest);
        _visibilityTakeovers[group] = Math.Max(strongest, opacity);
    }

    private void ApplyVisibilityTakeovers(List<CaptureSource> sources)
    {
        foreach (var source in sources)
        {
            if (!source.IsEnabledInScene) continue;

            bool isGroup = source.Type == CaptureSource.SourceType.Group;
            bool protectedBranch = isGroup && _liveGroupTakeovers.Contains(source) &&
                _visibilityGroupsHandledInBranch.Add(source.VisibilityGroup);
            bool canFade = source.Type != CaptureSource.SourceType.SimGroup &&
                !(source.Type == CaptureSource.SourceType.AutoClip && source.AutoClipTakeover) &&
                !(isGroup && _groupsWithLiveTakeovers.Contains(source));
            double takeover = 0;
            bool applied = canFade &&
                _visibilityTakeovers.TryGetValue(source.VisibilityGroup, out takeover) &&
                _visibilityGroupsHandledInBranch.Add(source.VisibilityGroup);
            if (applied) source.VisibilityOpacity = 1 - takeover;

            if (isGroup) ApplyVisibilityTakeovers(source.Children);

            // The group composite either owns this takeover or already carries its fade.
            if (applied || protectedBranch) _visibilityGroupsHandledInBranch.Remove(source.VisibilityGroup);
        }
    }


    internal void UpdateSourceVisibilityFromEditor(Guid sourceId, string? group, bool takeover)
    {
        RunWithoutLayerEditorRefresh(() =>
        {
            var source = FindSourceById(sourceId);
            if (source == null) return;
            source.VisibilityGroup = (group ?? string.Empty).Trim();
            source.AutoClipTakeover = takeover && source.Type is (CaptureSource.SourceType.AutoClip or CaptureSource.SourceType.Group);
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
        if (source.Type is not (CaptureSource.SourceType.AutoClip or CaptureSource.SourceType.Group)) return;

        var takeover = new MenuItem
        {
            Header = source.Type == CaptureSource.SourceType.Group ? "Take Over While an AutoClip Child Plays" : "Take Over Visibility Group",
            IsCheckable = true,
            IsChecked = source.AutoClipTakeover
        };
        takeover.Click += (_, _) =>
        {
            UpdateSourceVisibilityFromEditor(source.Id, source.VisibilityGroup, takeover.IsChecked);
            NotifyLayerEditorSourcesChanged();
        };
        menu.Items.Add(takeover);
        if (source.Type != CaptureSource.SourceType.AutoClip) return;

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
