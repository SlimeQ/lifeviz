using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Threading;

namespace lifeviz;

public partial class LayerEditorWindow
{
    private Point _sceneTreeDragStart;
    private LayerEditorSource? _sceneTreeDragCandidate;
    private (LayerEditorSource Source, Point Point)? _sceneTreeDragHover;
    private DispatcherTimer? _sceneTreeEdgeScrollTimer;
    private DispatcherTimer? _sceneTreeHoverExpandTimer;
    private LayerEditorSource? _sceneTreeHoverGroup;

    private enum SceneTreeDropPosition { Before, After, Inside, EndOfScene }

    private sealed record SceneTreeDropTarget(
        LayerEditorSource? Parent, int Index, SceneTreeDropPosition Position,
        Rect Viewport, Rect Header, double InsertionY, string Label);

    private void SceneTree_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        _sceneTreeDragCandidate = null;
        if (e.OriginalSource is not DependencyObject origin ||
            FindAncestor<ButtonBase>(origin) != null || FindAncestor<TextBoxBase>(origin) != null)
            return;

        _sceneTreeDragStart = e.GetPosition(SceneTree);
        _sceneTreeDragCandidate = FindAncestor<TreeViewItem>(origin)?.DataContext as LayerEditorSource;
    }

    private void SceneTree_PreviewMouseMove(object sender, MouseEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed)
        {
            _sceneTreeDragCandidate = null;
            return;
        }
        if (_sceneTreeDragCandidate is not { } dragged) return;

        var point = e.GetPosition(SceneTree);
        if (Math.Abs(point.X - _sceneTreeDragStart.X) < SystemParameters.MinimumHorizontalDragDistance &&
            Math.Abs(point.Y - _sceneTreeDragStart.Y) < SystemParameters.MinimumVerticalDragDistance)
            return;

        _sceneTreeDragCandidate = null;
        try
        {
            DragDrop.DoDragDrop(SceneTree, dragged, DragDropEffects.Move);
        }
        finally
        {
            ClearSceneTreeDragHover();
        }
    }

    private void SceneTree_ClearDragCandidate(object sender, MouseEventArgs e) => _sceneTreeDragCandidate = null;

    private void SceneTree_DragOver(object sender, DragEventArgs e)
    {
        e.Handled = true;
        e.Effects = DragDropEffects.None;
        if (e.Data.GetData(typeof(LayerEditorSource)) is not LayerEditorSource dragged)
        {
            ClearSceneTreeDragHover();
            return;
        }

        if (UpdateSceneTreeDragHover(dragged, e.GetPosition(SceneTreeDropHost)))
            e.Effects = DragDropEffects.Move;
    }

    private void SceneTree_DragLeave(object sender, DragEventArgs e) => ClearSceneTreeDragHover();

    private void SceneTree_Drop(object sender, DragEventArgs e)
    {
        ClearSceneTreeDragHover();
        e.Handled = true;
        e.Effects = DragDropEffects.None;
        if (e.Data.GetData(typeof(LayerEditorSource)) is not LayerEditorSource dragged ||
            ResolveSceneTreeDrop(dragged, e.GetPosition(SceneTreeDropHost)) is not { } target)
            return;

        ApplySceneTreeDrop(dragged, target);
        e.Effects = DragDropEffects.Move;
    }

    private bool UpdateSceneTreeDragHover(LayerEditorSource dragged, Point point)
    {
        _sceneTreeDragHover = (dragged, point);
        return RefreshSceneTreeDragHover();
    }

    private bool RefreshSceneTreeDragHover()
    {
        if (_sceneTreeDragHover is not { } hover) return false;

        var target = ResolveSceneTreeDrop(hover.Source, hover.Point);
        ShowSceneTreeDropTarget(target);
        SetSceneTreeHoverGroup(GetSceneTreeHoverGroup(target));

        if (FindSceneTreeViewport() is { } viewport &&
            FindAncestor<ScrollViewer>(viewport) is { } scroller &&
            GetSceneTreeEdgeScrollOffset(scroller, GetSceneTreeBounds(viewport), hover.Point) != scroller.VerticalOffset)
        {
            _sceneTreeEdgeScrollTimer ??= new DispatcherTimer(TimeSpan.FromMilliseconds(25),
                DispatcherPriority.Input, SceneTreeEdgeScroll_Tick, Dispatcher);
            _sceneTreeEdgeScrollTimer.Start();
            // The row under a stationary pointer may become a valid drop target as it scrolls.
            return true;
        }

        _sceneTreeEdgeScrollTimer?.Stop();
        return target != null;
    }

    private void SceneTreeEdgeScroll_Tick(object? sender, EventArgs e)
    {
        if (_sceneTreeDragHover is { } hover && FindSceneTreeViewport() is { } viewport &&
            FindAncestor<ScrollViewer>(viewport) is { } scroller)
        {
            double offset = GetSceneTreeEdgeScrollOffset(scroller, GetSceneTreeBounds(viewport), hover.Point);
            if (offset != scroller.VerticalOffset)
            {
                scroller.ScrollToVerticalOffset(offset);
                return;
            }
        }

        _sceneTreeEdgeScrollTimer?.Stop();
    }

    private void SceneTree_ScrollChanged(object sender, ScrollChangedEventArgs e)
    {
        // Scrolling can change the hovered group even when Windows sends no new DragOver event.
        if (e.VerticalChange != 0) RefreshSceneTreeDragHover();
    }

    private static LayerEditorSource? GetSceneTreeHoverGroup(SceneTreeDropTarget? target) =>
        target is { Position: SceneTreeDropPosition.Inside, Parent: { IsExpanded: false, Children.Count: > 0 } group }
            ? group
            : null;

    private void SetSceneTreeHoverGroup(LayerEditorSource? group)
    {
        if (ReferenceEquals(group, _sceneTreeHoverGroup)) return;

        _sceneTreeHoverExpandTimer?.Stop();
        _sceneTreeHoverGroup = group;
        if (group == null) return;

        _sceneTreeHoverExpandTimer ??= new DispatcherTimer(TimeSpan.FromSeconds(1),
            DispatcherPriority.Input, SceneTreeHoverExpand_Tick, Dispatcher);
        _sceneTreeHoverExpandTimer.Start();
    }

    private void SceneTreeHoverExpand_Tick(object? sender, EventArgs e)
    {
        var group = _sceneTreeHoverGroup;
        SetSceneTreeHoverGroup(null);
        if (group == null || _sceneTreeDragHover is not { } hover ||
            !ReferenceEquals(group, GetSceneTreeHoverGroup(ResolveSceneTreeDrop(hover.Source, hover.Point))))
            return;

        group.IsExpanded = true;
        SceneTree.UpdateLayout();
        RefreshSceneTreeDragHover();
    }

    private static double GetSceneTreeEdgeScrollOffset(ScrollViewer scroller, Rect viewport, Point point)
    {
        double offset = scroller.VerticalOffset;
        if (!viewport.Contains(point) || scroller.ScrollableHeight <= 0) return offset;

        double edge = Math.Min(44, viewport.Height / 4);
        if (edge <= 0) return offset;

        double fromTop = point.Y - viewport.Top;
        double fromBottom = viewport.Bottom - point.Y;
        if (fromTop < edge)
            offset -= 4 + 12 * (1 - fromTop / edge);
        else if (fromBottom < edge)
            offset += 4 + 12 * (1 - fromBottom / edge);

        return Math.Clamp(offset, 0, scroller.ScrollableHeight);
    }

    private void ClearSceneTreeDragHover()
    {
        _sceneTreeDragHover = null;
        _sceneTreeEdgeScrollTimer?.Stop();
        SetSceneTreeHoverGroup(null);
        ShowSceneTreeDropTarget(null);
    }

    private ScrollContentPresenter? FindSceneTreeViewport() =>
        FindVisualChildren<ScrollContentPresenter>(SceneTree).FirstOrDefault();

    private SceneTreeDropTarget? ResolveSceneTreeDrop(LayerEditorSource dragged, Point point)
    {
        if (FindSceneTreeViewport() is not { } viewportElement) return null;

        var viewport = GetSceneTreeBounds(viewportElement);
        if (viewport.Width < 10 || viewport.Height < 10 || !viewport.Contains(point)) return null;

        var item = FindSceneTreeItemAtY(SceneTree, point.Y);
        var roots = _viewModel.Sources;
        LayerEditorSource? parent = null;
        int index = roots.Count;
        var position = SceneTreeDropPosition.EndOfScene;
        var header = Rect.Empty;
        double insertionY = viewport.Top;
        string label = "End of scene";

        if (item?.DataContext is LayerEditorSource row &&
            item.Template.FindName("RowBackground", item) is FrameworkElement headerElement)
        {
            for (LayerEditorSource? ancestor = row; ancestor != null; ancestor = ancestor.Parent)
                if (ReferenceEquals(ancestor, dragged)) return null;

            header = GetSceneTreeBounds(headerElement);
            // Only the header participates in the drop zones. An expanded item also contains its descendants.
            double fraction = (point.Y - header.Top) / header.Height;
            if (row.IsGroup && fraction >= 0.25 && fraction < 0.75)
            {
                position = SceneTreeDropPosition.Inside;
                parent = row;
                index = row.Children.Count;
                label = $"Inside {row.TreeLabel}";
            }
            else
            {
                bool before = fraction < 0.5;
                position = before ? SceneTreeDropPosition.Before : SceneTreeDropPosition.After;
                parent = row.Parent;
                index = GetChildCollection(parent).IndexOf(row);
                if (index < 0) return null;

                var itemBounds = GetSceneTreeBounds(item);
                insertionY = before ? itemBounds.Top : itemBounds.Bottom;
                if (!before) index++;
                label = before ? $"Before {row.TreeLabel}" : $"After {row.TreeLabel}";
            }
        }
        else if (roots.Count > 0)
        {
            // Blank space below the last branch inserts at the root level.
            if (SceneTree.ItemContainerGenerator.ContainerFromIndex(roots.Count - 1) is not TreeViewItem last)
                return null;

            insertionY = GetSceneTreeBounds(last).Bottom;
            if (point.Y < insertionY) return null;
        }

        var oldCollection = GetParentCollection(dragged);
        int oldIndex = oldCollection.IndexOf(dragged);
        if (oldIndex < 0) return null;
        if (ReferenceEquals(oldCollection, GetChildCollection(parent)))
        {
            if (index > oldIndex) index--;
            if (index == oldIndex) return null;
        }

        return new SceneTreeDropTarget(parent, index, position, viewport, header, insertionY, label);
    }

    private TreeViewItem? FindSceneTreeItemAtY(ItemsControl parent, double y)
    {
        for (int index = 0; index < parent.Items.Count; index++)
        {
            if (parent.ItemContainerGenerator.ContainerFromIndex(index) is not TreeViewItem item)
                continue;

            var bounds = GetSceneTreeBounds(item);
            if (y < bounds.Top || y >= bounds.Bottom) continue;

            // Resolve by vertical position so crossing an indentation gutter keeps the same destination.
            if (item.IsExpanded && FindSceneTreeItemAtY(item, y) is { } child)
                return child;

            return item;
        }

        return null;
    }

    private Rect GetSceneTreeBounds(FrameworkElement element) =>
        new(element.TranslatePoint(new Point(0, 0), SceneTreeDropHost), element.RenderSize);

    private void ShowSceneTreeDropTarget(SceneTreeDropTarget? target)
    {
        SceneTreeDropOverlay.Visibility = target != null ? Visibility.Visible : Visibility.Collapsed;
        if (target == null) return;

        var viewport = target.Viewport;
        double left = target.Header.IsEmpty ? viewport.Left + 2 : target.Header.Left;
        double right = viewport.Right - 2;

        bool inside = target.Position == SceneTreeDropPosition.Inside;
        SceneTreeDropGroup.Visibility = inside ? Visibility.Visible : Visibility.Collapsed;
        SceneTreeDropLine.Visibility = inside ? Visibility.Collapsed : Visibility.Visible;
        if (inside)
        {
            var highlight = Rect.Intersect(target.Header, viewport);
            Place(SceneTreeDropGroup, highlight.Left, highlight.Top, highlight.Width, highlight.Height);
        }
        else
        {
            double y = Math.Clamp(target.InsertionY - 1, viewport.Top + 1, viewport.Bottom - 3);
            Place(SceneTreeDropLine, left, y, right - left, 2);
        }

        SceneTreeDropLabelText.Text = target.Label;
        SceneTreeDropLabel.MaxWidth = Math.Max(1, right - viewport.Left - 4);
        SceneTreeDropLabel.Measure(new Size(SceneTreeDropLabel.MaxWidth, double.PositiveInfinity));
        var size = SceneTreeDropLabel.DesiredSize;
        double labelAnchor = target.Header.IsEmpty ? target.InsertionY + 3 : target.Header.Top + 3;
        double labelY = Math.Clamp(labelAnchor, viewport.Top,
            Math.Max(viewport.Top, viewport.Bottom - size.Height));
        Canvas.SetLeft(SceneTreeDropLabel, right - size.Width);
        Canvas.SetTop(SceneTreeDropLabel, labelY);

        static void Place(FrameworkElement element, double x, double y, double width, double height)
        {
            Canvas.SetLeft(element, x);
            Canvas.SetTop(element, y);
            element.Width = Math.Max(0, width);
            element.Height = height;
        }
    }

    private void ApplySceneTreeDrop(LayerEditorSource dragged, SceneTreeDropTarget target)
    {
        var oldCollection = GetParentCollection(dragged);
        var newCollection = GetChildCollection(target.Parent);
        int oldIndex = oldCollection.IndexOf(dragged);
        if (ReferenceEquals(oldCollection, newCollection))
        {
            oldCollection.Move(oldIndex, target.Index);
        }
        else
        {
            oldCollection.RemoveAt(oldIndex);
            dragged.Parent = target.Parent;
            newCollection.Insert(target.Index, dragged);
        }

        if (target.Position == SceneTreeDropPosition.Inside)
            target.Parent!.IsExpanded = true;

        SetSelectedSource(dragged);
        if (ShouldApplyLive())
            _owner.ApplyLayerEditorSources(_viewModel.Sources.ToList());

        SceneTree.UpdateLayout();
        if (FindSourceById(_viewModel.Sources, dragged.Id) is { } moved)
        {
            SetSelectedSource(moved);
            FindTreeViewItem(SceneTree, moved)?.BringIntoView();
        }
    }
}
