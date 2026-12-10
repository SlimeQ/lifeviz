using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Threading;

namespace lifeviz;

public partial class LayerEditorWindow
{
    private sealed record CrateDrag(ListBox List, LayerEditorSource Layer, IReadOnlyList<CratePlaylistEntry> Playlist,
        HashSet<CratePlaylistEntry> Selection, int FirstIndex, int LastIndex);

    private sealed record CrateDrop(int Index, double Y, Rect Viewport, string Label);

    private CrateDrag? _crateDragCandidate;
    private Point _crateDragStart;
    private CrateDrag? _crateDrag;
    private Point? _crateHover;
    private DispatcherTimer? _crateScrollTimer;

    private void CratePlaylist_DragStart(object sender, MouseButtonEventArgs e)
    {
        _crateDragCandidate = null;
        if (sender is not ListBox { DataContext: LayerEditorSource layer } list ||
            e.OriginalSource is not DependencyObject origin || FindAncestor<ButtonBase>(origin) != null ||
            FindAncestor<ListBoxItem>(origin) is not { DataContext: CratePlaylistEntry entry } row)
            return;

        var selected = row.IsSelected ? list.SelectedItems.Cast<CratePlaylistEntry>().ToHashSet() : [entry];
        var indices = layer.CratePlaylist.Select((item, index) => (item, index))
            .Where(pair => selected.Contains(pair.item)).Select(pair => pair.index).ToArray();
        if (indices.Length == 0) return;
        _crateDragStart = e.GetPosition(list);
        _crateDragCandidate = new CrateDrag(list, layer, layer.CratePlaylist, selected, indices[0], indices[^1]);
    }

    private void CratePlaylist_ClearCandidate(object sender, MouseEventArgs e) => _crateDragCandidate = null;

    private void CratePlaylist_DragMove(object sender, MouseEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed)
        {
            _crateDragCandidate = null;
            return;
        }

        if (_crateDragCandidate is not { } drag || !ReferenceEquals(drag.List, sender)) return;
        var point = e.GetPosition(drag.List);
        if (Math.Abs(point.X - _crateDragStart.X) < SystemParameters.MinimumHorizontalDragDistance &&
            Math.Abs(point.Y - _crateDragStart.Y) < SystemParameters.MinimumVerticalDragDistance) return;

        _crateDragCandidate = null;
        _crateDrag = drag;
        try { DragDrop.DoDragDrop(drag.List, drag, DragDropEffects.Move); }
        finally
        {
            ClearCrateHover();
            _crateDrag = null;
        }
    }

    private void CratePlaylist_DragOver(object sender, DragEventArgs e)
    {
        e.Handled = true;
        e.Effects = DragDropEffects.None;
        if (_crateDrag is not { } drag || !ReferenceEquals(drag.List, sender) ||
            !ReferenceEquals(e.Data.GetData(typeof(CrateDrag)), drag) || drag.List.Parent is not Grid host)
            return;

        _crateHover = e.GetPosition(host);
        if (RefreshCrateHover(drag, _crateHover.Value)) e.Effects = DragDropEffects.Move;
    }

    private void CratePlaylist_DragLeave(object sender, DragEventArgs e) => ClearCrateHover();

    private void CratePlaylist_Drop(object sender, DragEventArgs e)
    {
        e.Handled = true;
        e.Effects = DragDropEffects.None;
        ClearCrateHover();
        if (_crateDrag is not { } drag || !ReferenceEquals(drag.List, sender) ||
            !ReferenceEquals(e.Data.GetData(typeof(CrateDrag)), drag) || drag.List.Parent is not Grid host ||
            GetCrateDrop(drag, e.GetPosition(host)) is not { } drop)
            return;

        ApplyCrateDrop(drag, drop);
        e.Effects = DragDropEffects.Move;
    }

    private bool RefreshCrateHover(CrateDrag drag, Point point)
    {
        var drop = GetCrateDrop(drag, point);
        ShowCrateDrop(drag.List, drop);
        if (TryGetCrateScroll(drag, point, out _, out _))
        {
            _crateScrollTimer ??= new DispatcherTimer(TimeSpan.FromMilliseconds(25), DispatcherPriority.Input,
                CrateScroll_Tick, Dispatcher);
            _crateScrollTimer.Start();
            return true;
        }

        _crateScrollTimer?.Stop();
        return drop != null;
    }

    private void CrateScroll_Tick(object? sender, EventArgs e)
    {
        if (_crateDrag is { } drag && _crateHover is { } point && TryGetCrateScroll(drag, point, out var scroller, out double offset))
            scroller!.ScrollToVerticalOffset(offset);
        else
            _crateScrollTimer?.Stop();
    }

    private void CratePlaylist_ScrollChanged(object sender, ScrollChangedEventArgs e)
    {
        if (e.VerticalChange != 0 && _crateDrag is { } drag && ReferenceEquals(drag.List, sender) && _crateHover is { } point)
            RefreshCrateHover(drag, point);
    }

    private bool TryGetCrateScroll(CrateDrag drag, Point point, out ScrollViewer? scroller, out double offset)
    {
        var viewport = FindVisualChildren<ScrollContentPresenter>(drag.List).FirstOrDefault();
        scroller = FindAncestor<ScrollViewer>(viewport);
        offset = 0;
        if (scroller == null || viewport == null || drag.List.Parent is not Grid host ||
            !ReferenceEquals(drag.Playlist, drag.Layer.CratePlaylist)) return false;

        offset = GetDragEdgeScrollOffset(scroller, Bounds(viewport, host), point);
        return offset != scroller.VerticalOffset;
    }

    private CrateDrop? GetCrateDrop(CrateDrag drag, Point point)
    {
        if (drag.List.Parent is not Grid host || !ReferenceEquals(drag.List.DataContext, drag.Layer) ||
            !ReferenceEquals(drag.Playlist, drag.Layer.CratePlaylist) ||
            FindVisualChildren<ScrollContentPresenter>(drag.List).FirstOrDefault() is not { } content)
            return null;

        var viewport = Bounds(content, host);
        if (!viewport.Contains(point) || viewport.Height < 8 || viewport.Width < 8) return null;
        var rows = FindVisualChildren<ListBoxItem>(content)
            .Where(item => item.DataContext is CratePlaylistEntry)
            .Select(item => (Bounds: Bounds(item, host), Index: drag.List.ItemContainerGenerator.IndexFromContainer(item)))
            .Where(row => row.Index >= 0 && row.Bounds.Bottom > viewport.Top && row.Bounds.Top < viewport.Bottom)
            .OrderBy(row => row.Bounds.Top).ToArray();
        if (rows.Length == 0) return null;

        int rowIndex = Array.FindIndex(rows, row => point.Y < row.Bounds.Bottom);
        var anchor = rows[rowIndex < 0 ? rows.Length - 1 : rowIndex];
        bool before = rowIndex >= 0 && point.Y < anchor.Bounds.Top + anchor.Bounds.Height / 2;
        int insertion = anchor.Index + (before ? 0 : 1);
        bool contiguous = drag.LastIndex - drag.FirstIndex + 1 == drag.Selection.Count;
        if (contiguous && insertion >= drag.FirstIndex && insertion <= drag.LastIndex + 1) return null;

        string name = drag.Playlist[anchor.Index].RelativePath;
        return new CrateDrop(insertion, before ? anchor.Bounds.Top : anchor.Bounds.Bottom, viewport,
            before ? $"Before {name}" : $"After {name}");
    }

    private static Rect Bounds(FrameworkElement element, FrameworkElement reference) =>
        new(element.TranslatePoint(new Point(0, 0), reference), element.RenderSize);

    private static void ShowCrateDrop(ListBox list, CrateDrop? drop)
    {
        if (list.Parent is not Grid host || host.Children.OfType<Canvas>().FirstOrDefault() is not { } preview) return;
        preview.Visibility = drop == null ? Visibility.Collapsed : Visibility.Visible;
        if (drop == null) return;

        var line = (Border)preview.Children[0];
        var label = (Border)preview.Children[1];
        var viewport = drop.Viewport;
        double y = Math.Clamp(drop.Y, viewport.Top + 2, viewport.Bottom - 2);
        line.Width = viewport.Width - 4;
        Canvas.SetLeft(line, viewport.Left + 2);
        Canvas.SetTop(line, y - 1);
        ((TextBlock)label.Child).Text = drop.Label;
        label.MaxWidth = viewport.Width - 8;
        label.Measure(new Size(label.MaxWidth, double.PositiveInfinity));
        Canvas.SetLeft(label, viewport.Right - label.DesiredSize.Width - 4);
        Canvas.SetTop(label, y + label.DesiredSize.Height > viewport.Bottom
            ? Math.Max(viewport.Top, y - label.DesiredSize.Height - 3) : y + 3);
    }

    private void ClearCrateHover()
    {
        _crateHover = null;
        _crateScrollTimer?.Stop();
        if (_crateDrag is { } drag) ShowCrateDrop(drag.List, null);
    }

    private void ApplyCrateDrop(CrateDrag drag, CrateDrop drop)
    {
        int index = drag.Playlist.Take(drop.Index).Count(item => !drag.Selection.Contains(item));
        var moving = drag.Playlist.Where(drag.Selection.Contains).ToArray();
        var ordered = drag.Playlist.Where(item => !drag.Selection.Contains(item)).ToList();
        ordered.InsertRange(index, moving);
        if (ordered.SequenceEqual(drag.Playlist)) return;

        ApplyCrateOrder(drag.List, drag.Layer, ordered, moving);
        drag.List.ScrollIntoView(moving[0]);
    }
}
