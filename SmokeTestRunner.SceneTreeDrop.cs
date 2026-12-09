using System;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace lifeviz;

public partial class LayerEditorWindow
{
    private void ValidateSceneTreeDropForSmoke(LayerEditorSource group, LayerEditorSource plane,
        LayerEditorSource simulation, LayerEditorSource clip, LayerEditorSource alternate, string? previewPath)
    {
        var switcher = clip.Parent!;
        var nested = new LayerEditorSource
        {
            Id = Guid.NewGuid(), Kind = LayerEditorSourceKind.Group, DisplayName = "Nested visuals", Parent = group
        };
        group.Children.Add(nested);
        var fill = new LayerEditorSource
        {
            Id = Guid.NewGuid(), Kind = LayerEditorSourceKind.ColorPlane, DisplayName = "Nested fill", Parent = nested
        };
        nested.Children.Add(fill);
        nested.IsExpanded = true;
        SetSelectedSource(clip);
        UpdateLayout();

        var before = Target(alternate, group, 0.10);
        var after = Target(alternate, group, 0.90);
        var groupBounds = GetSceneTreeBounds(FindTreeViewItem(SceneTree, group)!);
        Check(before.Parent == null && before.Index == 0 && before.Position == SceneTreeDropPosition.Before &&
            before.InsertionY == groupBounds.Top &&
            after.Parent == null && after.Index == 1 && after.Position == SceneTreeDropPosition.After &&
            after.InsertionY == groupBounds.Bottom, "An expanded group's edges did not target sibling slots.");

        var inside = Target(alternate, group, 0.50);
        Check(inside.Parent == group && inside.Index == group.Children.Count &&
            inside.Position == SceneTreeDropPosition.Inside, "The middle of a group did not target its children.");

        var nestedHeader = Header(fill);
        var nestedDrop = ResolveSceneTreeDrop(alternate, new Point(2, nestedHeader.Top + nestedHeader.Height * 0.8));
        Check(nestedDrop?.Parent == nested && nestedDrop.Index == 1 &&
            nestedDrop.Position == SceneTreeDropPosition.After,
            "A nested row fell back to an ancestor when hovering over its indentation gutter.");
        Check(ResolveSceneTreeDrop(group, Middle(nestedHeader)) == null &&
            ResolveSceneTreeDrop(plane, Middle(Header(plane))) == null &&
            ResolveSceneTreeDrop(plane, At(Header(simulation), 0.10)) == null,
            "A move into its own subtree, onto itself, or into the same slot was offered.");

        ShowSceneTreeDropTarget(after);
        Check(SceneTreeDropLine.Visibility == Visibility.Visible && SceneTreeDropGroup.Visibility == Visibility.Collapsed &&
            Canvas.GetTop(SceneTreeDropLine) == groupBounds.Bottom - 1 &&
            Canvas.GetLeft(SceneTreeDropLine) == after.Header.Left &&
            SceneTreeDropLabelText.Text == "After Shared visuals", "The insertion preview did not mark the expanded branch boundary.");
        SavePreview("-after");
        ShowSceneTreeDropTarget(inside);
        Check(SceneTreeDropGroup.Visibility == Visibility.Visible && SceneTreeDropLine.Visibility == Visibility.Collapsed &&
            SceneTreeDropGroup.Height == inside.Header.Height &&
            SceneTreeDropLabelText.Text == "Inside Shared visuals", "The group preview did not outline the target header.");
        SavePreview("-inside");
        ShowSceneTreeDropTarget(null);
        Check(SceneTreeDropOverlay.Visibility == Visibility.Collapsed, "The drop preview was not cleared.");

        nested.IsExpanded = false;
        UpdateLayout();
        var intoCollapsed = Target(alternate, nested, 0.5);
        ApplySceneTreeDrop(alternate, intoCollapsed);
        Check(nested.IsExpanded && nested.Children[1] == alternate && alternate.Parent == nested &&
            switcher.Children.Count == 1 && _viewModel.SelectedSource == alternate,
            "A drop into a collapsed group did not append, expand, and select the moved layer.");

        var last = GetSceneTreeBounds(FindTreeViewItem(SceneTree, switcher)!);
        var end = ResolveSceneTreeDrop(alternate, new Point(last.Left + 2, last.Bottom + 5));
        Check(end != null && end.Parent == null && end.Position == SceneTreeDropPosition.EndOfScene,
            "Blank space below the tree did not target the end of the scene.");
        ShowSceneTreeDropTarget(end);
        Check(SceneTreeDropLabelText.Text == "End of scene" && Canvas.GetLeft(SceneTreeDropLine) < nestedHeader.Left,
            "The blank-space preview did not mark the root level.");
        ShowSceneTreeDropTarget(null);
        ApplySceneTreeDrop(alternate, end!);
        Check(alternate.Parent == null && _viewModel.Sources[^1] == alternate && nested.Children.Count == 1,
            "Dropping below the tree did not move the layer to the end at the root.");

        var sibling = Target(plane, simulation, 0.90);
        ApplySceneTreeDrop(plane, sibling);
        Check(group.Children[0] == simulation && group.Children[1] == plane && plane.Parent == group &&
            _owner.BuildLayerEditorSources()[0].Children[0].Id == plane.Id,
            "Reordering siblings failed or applied a Draft Mode reorder to the live scene.");

        ValidateHoverExpansion();
        ValidateEdgeScrolling();

        SceneTreeDropTarget Target(LayerEditorSource dragged, LayerEditorSource anchor, double fraction) =>
            ResolveSceneTreeDrop(dragged, At(Header(anchor), fraction)) ??
            throw new InvalidOperationException($"Missing drop target for {anchor.TreeLabel} at {fraction}.");

        Rect Header(LayerEditorSource layer)
        {
            var item = FindTreeViewItem(SceneTree, layer)!;
            return GetSceneTreeBounds((FrameworkElement)item.Template.FindName("RowBackground", item));
        }

        static Point At(Rect row, double fraction) => new(row.Left + row.Width / 2, row.Top + row.Height * fraction);
        static Point Middle(Rect row) => At(row, 0.5);

        void ValidateHoverExpansion()
        {
            var secondFill = new LayerEditorSource
            {
                Id = Guid.NewGuid(), Kind = LayerEditorSourceKind.ColorPlane,
                DisplayName = "Second nested fill", Parent = nested
            };
            nested.Children.Add(secondFill);
            nested.IsExpanded = false;
            UpdateLayout();

            try
            {
                var header = Header(nested);
                var center = Middle(header);
                Check(UpdateSceneTreeDragHover(alternate, At(header, 0.10)) &&
                    _sceneTreeHoverExpandTimer?.IsEnabled != true, "The before slot started expanding a group.");
                Check(!UpdateSceneTreeDragHover(nested, center) &&
                    _sceneTreeHoverExpandTimer?.IsEnabled != true, "Dragging a group over itself started expanding it.");

                Check(UpdateSceneTreeDragHover(alternate, center) && !nested.IsExpanded &&
                    _sceneTreeHoverExpandTimer?.IsEnabled == true, "A valid hover did not start a delayed expansion.");
                UpdateSceneTreeDragHover(alternate, At(header, 0.90));
                Check(!nested.IsExpanded && _sceneTreeHoverExpandTimer?.IsEnabled == false,
                    "Moving to the after slot did not cancel expansion.");

                UpdateSceneTreeDragHover(alternate, center);
                ClearSceneTreeDragHover();
                Check(!nested.IsExpanded && _sceneTreeHoverExpandTimer?.IsEnabled == false,
                    "Cancelling a drag left a group pending expansion.");

                long started = Environment.TickCount64;
                Check(UpdateSceneTreeDragHover(alternate, center), "Returning to the group did not restart expansion.");
                WaitUntil(() => nested.IsExpanded, "A stationary drag did not open the collapsed group.");
                Check(Environment.TickCount64 - started >= 950 &&
                    FindTreeViewItem(SceneTree, fill)?.IsVisible == true &&
                    FindTreeViewItem(SceneTree, secondFill)?.IsVisible == true &&
                    alternate.Parent == null && nested.Children.Count == 2,
                    "Hovering opened the wrong rows, applied a move, or skipped the delay.");

                var between = At(Header(secondFill), 0.10);
                Check(UpdateSceneTreeDragHover(alternate, between) && SceneTreeDropLine.IsVisible &&
                    SceneTreeDropLabelText.Text == "Before Second nested fill", "The drop indicator did not target the new sibling slot.");
                var target = Target(alternate, secondFill, 0.10);
                ClearSceneTreeDragHover();
                ApplySceneTreeDrop(alternate, target);
                Check(alternate.Parent == nested && nested.Children[0] == fill &&
                    nested.Children[1] == alternate && nested.Children[2] == secondFill,
                    "Dropping between the newly revealed children did not insert at that position.");

                var lastBranch = GetSceneTreeBounds(FindTreeViewItem(SceneTree, switcher)!);
                var root = ResolveSceneTreeDrop(alternate, new Point(lastBranch.Left + 2, lastBranch.Bottom + 5));
                Check(root?.Position == SceneTreeDropPosition.EndOfScene, "Could not restore the root-level fixture.");
                ApplySceneTreeDrop(alternate, root!);
            }
            finally
            {
                ClearSceneTreeDragHover();
                nested.Children.Remove(secondFill);
            }
        }

        void ValidateEdgeScrolling()
        {
            for (int i = 1; i <= 20; i++)
                group.Children.Add(new LayerEditorSource
                {
                    Id = Guid.NewGuid(), Kind = LayerEditorSourceKind.ColorPlane,
                    DisplayName = $"Spacer {i}", Parent = group
                });

            UpdateLayout();
            var viewport = FindSceneTreeViewport()!;
            var scroller = FindAncestor<ScrollViewer>(viewport)!;
            scroller.ScrollToTop();
            UpdateLayout();
            var bounds = GetSceneTreeBounds(viewport);
            var bottom = new Point(bounds.Left + 90, bounds.Bottom - 2);
            var top = new Point(bottom.X, bounds.Top + 2);
            var middle = new Point(bottom.X, bounds.Top + bounds.Height / 2);
            Check(scroller.ScrollableHeight > 100 && Header(switcher).Top > bounds.Bottom,
                "The scroll fixture did not put the other group offscreen.");

            try
            {
                var label = ResolveSceneTreeDrop(alternate, bottom)?.Label;
                Check(UpdateSceneTreeDragHover(alternate, bottom), "The bottom edge did not start scrolling.");
                WaitUntil(() => scroller.VerticalOffset >= 60, "The stationary drag did not scroll down.");
                var visible = ResolveSceneTreeDrop(alternate, bottom);
                Check(visible != null && visible.Label != label && SceneTreeDropOverlay.IsVisible &&
                    SceneTreeDropLabelText.Text == visible.Label, "The preview did not follow the row under a stationary drag.");

                UpdateSceneTreeDragHover(alternate, middle);
                Check(_sceneTreeEdgeScrollTimer?.IsEnabled == false, "Scrolling continued in the middle of the tree.");
                double offset = scroller.VerticalOffset;
                Check(UpdateSceneTreeDragHover(alternate, top), "The top edge did not start scrolling.");
                WaitUntil(() => scroller.VerticalOffset < offset, "The stationary drag did not scroll up.");
                WaitUntil(() => _sceneTreeEdgeScrollTimer?.IsEnabled == false, "Scrolling did not stop at the top.");
                Check(scroller.VerticalOffset == 0, "Upward scrolling stopped before it reached the top.");

                Check(ResolveSceneTreeDrop(group, bottom) == null && UpdateSceneTreeDragHover(group, bottom) &&
                    _sceneTreeEdgeScrollTimer?.IsEnabled == true, "A group could not scroll past its own invalid drop targets.");
                ClearSceneTreeDragHover();
                Check(_sceneTreeEdgeScrollTimer?.IsEnabled == false && SceneTreeDropOverlay.Visibility == Visibility.Collapsed,
                    "Cancelling an active drag did not stop scrolling and clear the preview.");

                Check(UpdateSceneTreeDragHover(alternate, bottom), "The bottom edge did not restart scrolling.");
                WaitUntil(() => _sceneTreeEdgeScrollTimer?.IsEnabled == false, "Scrolling did not stop at the bottom.");
                Check(scroller.VerticalOffset == scroller.ScrollableHeight, "Downward scrolling stopped before it reached the bottom.");
                var dropPoint = Middle(Header(switcher));
                Check(UpdateSceneTreeDragHover(alternate, dropPoint) && SceneTreeDropLabelText.Text == "Inside DJ sets",
                    "The offscreen switcher did not become a group drop target.");
                var destination = ResolveSceneTreeDrop(alternate, dropPoint);
                Check(destination?.Parent == switcher, "The indicated destination and drop did not agree after scrolling.");
                ClearSceneTreeDragHover();
                ApplySceneTreeDrop(alternate, destination!);
                Check(alternate.Parent == switcher && switcher.Children[^1] == alternate &&
                    _sceneTreeEdgeScrollTimer?.IsEnabled == false && SceneTreeDropOverlay.Visibility == Visibility.Collapsed,
                    "An offscreen group drop failed or kept its drag preview.");
            }
            finally
            {
                ClearSceneTreeDragHover();
                scroller.ScrollToTop();
            }
        }

        static void WaitUntil(Func<bool> condition, string message)
        {
            var frame = new DispatcherFrame();
            long deadline = Environment.TickCount64 + 3000;
            var poll = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(15) };
            poll.Tick += (_, _) => frame.Continue = !condition() && Environment.TickCount64 < deadline;
            poll.Start();
            try { Dispatcher.PushFrame(frame); }
            finally { poll.Stop(); }
            Check(condition(), message);
        }

        void SavePreview(string suffix)
        {
            if (string.IsNullOrWhiteSpace(previewPath)) return;
            SceneTreeDropFrame.UpdateLayout();
            var bitmap = new RenderTargetBitmap((int)Math.Ceiling(SceneTreeDropFrame.ActualWidth),
                (int)Math.Ceiling(SceneTreeDropFrame.ActualHeight), 96, 96, PixelFormats.Pbgra32);
            var visual = new DrawingVisual();
            using (var drawing = visual.RenderOpen())
                drawing.DrawRectangle(new VisualBrush(SceneTreeDropFrame), null,
                    new Rect(new Point(0, 0), SceneTreeDropFrame.RenderSize));
            bitmap.Render(visual);
            var png = new PngBitmapEncoder();
            png.Frames.Add(BitmapFrame.Create(bitmap));
            string path = Path.ChangeExtension(previewPath, null) + suffix + ".png";
            using var stream = File.Create(path);
            png.Save(stream);
        }

        static void Check(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException(message);
        }
    }
}
