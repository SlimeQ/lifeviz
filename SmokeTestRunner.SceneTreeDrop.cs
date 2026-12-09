using System;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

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
