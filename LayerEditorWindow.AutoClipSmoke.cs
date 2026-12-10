using System;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace lifeviz;

public partial class LayerEditorWindow
{
    internal LayerEditorSource DuplicateLayerForSmoke(Guid sourceId, bool liveMode)
    {
        RefreshFromSources();
        SetLiveModeForSmoke(liveMode);
        _viewModel.LiveMode = liveMode;
        var original = FindSourceById(_viewModel.Sources, sourceId)
            ?? throw new InvalidOperationException("Original layer is missing from the Scene Tree.");
        SetSelectedSource(original);
        DuplicateLayerButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        return _viewModel.SelectedSource ?? throw new InvalidOperationException("The duplicate was not selected.");
    }

    internal Guid? ApplyLayerDuplicateForSmoke()
    {
        ApplyButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        return _viewModel.SelectedSource?.Id;
    }

    internal void ValidateAutoClipControlsForSmoke(LayerEditorSource model, string imagePath)
    {
        _suppressLiveUpdates = true;
        ShowActivated = false;
        ShowInTaskbar = false;
        WindowStartupLocation = WindowStartupLocation.Manual;
        Left = -10000;
        Top = -10000;
        Show();
        UpdateLayout();
        _viewModel.LiveMode = false;
        SetLiveModeForSmoke(false);
        _suppressLiveUpdates = true;
        _viewModel.Sources = new ObservableCollection<LayerEditorSource> { model };
        SetSelectedSource(model);
        var root = (FrameworkElement)Content;
        root.Measure(new Size(1240, 820));
        root.Arrange(new Rect(0, 0, 1240, 820));
        root.UpdateLayout();

        var reset = Descendants(root).OfType<Button>().Single(item => Equals(item.Content, "Reset AutoClip Sequence"));
        if (reset.IsEnabled) throw new InvalidOperationException("Draft mode exposed live AutoClip reset.");
        _sceneTreeDragCandidate = model;
        SceneTree_ClearDragCandidate(SceneTree, new System.Windows.Input.MouseEventArgs(System.Windows.Input.Mouse.PrimaryDevice, 0));
        if (_sceneTreeDragCandidate != null) throw new InvalidOperationException("Scene tree retained a stale layer drag candidate.");

        foreach (string label in new[] { "Take over this visibility group while playing", "Start with delay", "Play files in list order (unchecked = random)", "Play whole file from beginning to end" })
        {
            var checkbox = Descendants(root).OfType<CheckBox>().SingleOrDefault(item => Equals(item.Content, label))
                ?? throw new InvalidOperationException($"AutoClip control missing: {label}");
            if (checkbox.IsChecked != true) throw new InvalidOperationException($"AutoClip checkbox binding failed: {label}");
        }
        var tempoSync = Descendants(root).OfType<CheckBox>().SingleOrDefault(item => Equals(item.Content, "Sync to beat"))
            ?? throw new InvalidOperationException("Tempo Sync control missing for AutoClip.");
        if (!model.SupportsTempoSync || tempoSync.IsVisible != true) throw new InvalidOperationException("Tempo Sync group hidden for AutoClip.");
        tempoSync.IsChecked = true;
        if (!model.TempoSyncEnabled) throw new InvalidOperationException("Sync to beat binding failed.");
        var loopBpmText = Descendants(root).OfType<TextBox>().Single(item => item.GetBindingExpression(TextBox.TextProperty)?.ParentBinding.Path.Path == "TempoLoopBpmText");
        loopBpmText.SetCurrentValue(TextBox.TextProperty, "128.5");
        loopBpmText.GetBindingExpression(TextBox.TextProperty)!.UpdateSource();
        if (Math.Abs(model.TempoLoopBpm - 128.5) > 1e-9) throw new InvalidOperationException("Loop BPM input binding failed.");
        loopBpmText.SetCurrentValue(TextBox.TextProperty, "");
        loopBpmText.GetBindingExpression(TextBox.TextProperty)!.UpdateSource();
        if (model.TempoLoopBpm != 0) throw new InvalidOperationException("Blank loop BPM must inherit the scene default.");
        var groupText = Descendants(root).OfType<TextBox>().Single(item => item.GetBindingExpression(TextBox.TextProperty)?.ParentBinding.Path.Path == "VisibilityGroup");
        groupText.SetCurrentValue(TextBox.TextProperty, "edited group");
        groupText.GetBindingExpression(TextBox.TextProperty)!.UpdateSource();
        if (model.VisibilityGroup != "edited group") throw new InvalidOperationException("Visibility group input binding failed.");
        model.VisibilityGroup = "show";
        if (model.AutoClipVideoOverrides.Count >= 2)
        {
            string first = model.AutoClipVideoOverrides[0].FilePath;
            AutoClipFileList.SelectedItems.Add(model.AutoClipVideoOverrides[0]);
            MoveAutoClipVideo(1);
            if (model.FilePaths[1] != first || model.AutoClipVideoPaths[1] != first) throw new InvalidOperationException("Playlist reorder did not update playback order.");
            MoveAutoClipVideo(-1);
            if (model.FilePaths[0] != first) throw new InvalidOperationException("Playlist reorder did not restore order.");
        }
        ValidateAutoClipMultiSelectionForSmoke(model);
        var manual = model.AutoClipVideoPaths.ToArray();
        string crateRoot = Path.Combine(Path.GetTempPath(), $"lifeviz-crate-editor-{Guid.NewGuid():N}");
        string crate = Directory.CreateDirectory(Path.Combine(crateRoot, "Crates", "DJ-set-0123456789abcdef")).FullName;
        string firstCrateClip = Path.Combine(crate, "a.mp4");
        string secondCrateClip = Path.Combine(crate, "b.mp4");
        if (!AutoClipChooseCrateButton.IsVisible || AutoClipUseManualFilesButton.IsVisible)
            throw new InvalidOperationException("Manual mode did not offer the crate picker.");
        try
        {
            File.WriteAllText(firstCrateClip, "");
            File.WriteAllText(secondCrateClip, "");
            SetSyncedCrate(model, crate);
            UpdateLayout();
            if (AutoClipManualFiles.IsVisible || !AutoClipUseManualFilesButton.IsVisible ||
                model.CrateLabel != "DJ-set" || !model.AutoClipVideoPaths.SequenceEqual(manual))
                throw new InvalidOperationException("Crate mode did not replace the manual file controls.");

            var crateList = Descendants(root).OfType<ListBox>().Single(list => list.Name == "CratePlaylistList" && list.IsVisible);
            crateList.ScrollIntoView(crateList.Items[0]);
            UpdateLayout();
            var row = (ListBoxItem)crateList.ItemContainerGenerator.ContainerFromIndex(0);
            var check = Descendants(row).OfType<CheckBox>().Single();
            check.IsChecked = false;
            check.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            if (model.AutoClipCrateEdits?.Omitted.SingleOrDefault() != "a.mp4")
                throw new InvalidOperationException("Toggling a crate row did not save its omission.");

            crateList.SelectedIndex = 1;
            var move = Descendants(root).OfType<Button>()
                .Single(button => ReferenceEquals(button.Tag, crateList) && Equals(button.CommandParameter, "-1"));
            move.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            if (model.AutoClipCrateEdits?.Order.SequenceEqual(["b.mp4", "a.mp4"]) != true)
                throw new InvalidOperationException("The crate move control did not save the displayed order.");
            crateList.BringIntoView();
            UpdateLayout();
            var host = (Grid)crateList.Parent;
            var bounds = Bounds((ListBoxItem)crateList.ItemContainerGenerator.ContainerFromIndex(1), host);
            var drag = new CrateDrag(crateList, model, model.CratePlaylist, [model.CratePlaylist[0]], 0, 0);
            var before = GetCrateDrop(drag, new Point(bounds.Left + 35, bounds.Top + 2));
            var after = GetCrateDrop(drag, new Point(bounds.Left + 35, bounds.Bottom - 2));
            if (before != null || after?.Index != 2 || after.Label != "After a.mp4")
                throw new InvalidOperationException("The crate drop indicator did not resolve the row boundary.");
            ShowCrateDrop(crateList, after);
            var overlay = host.Children.OfType<Canvas>().Single();
            if (!overlay.IsVisible) throw new InvalidOperationException("The crate insertion line was hidden.");
            host.UpdateLayout();
            SaveSnapshot(Path.ChangeExtension(imagePath, "crate-drag.png"));
            ShowCrateDrop(crateList, null);
            ApplyCrateDrop(drag, after);
            if (overlay.IsVisible || model.AutoClipCrateEdits?.Order.SequenceEqual(["a.mp4", "b.mp4"]) != true ||
                model.AutoClipCrateEdits.Omitted.SingleOrDefault() != "a.mp4")
                throw new InvalidOperationException("The indicated crate drop did not save the order and checkbox state.");
            ValidateCrateEdgeScrollForSmoke(model, crateList, crate);

            AutoClipUseManualFilesButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            UpdateLayout();
        }
        finally
        {
            File.Delete(firstCrateClip);
            File.Delete(secondCrateClip);
            Directory.Delete(crate);
            Directory.Delete(Path.Combine(crateRoot, "Crates"));
            Directory.Delete(crateRoot);
        }
        if (!AutoClipManualFiles.IsVisible || model.UsesAutoClipCrate || !model.AutoClipVideoPaths.SequenceEqual(manual))
            throw new InvalidOperationException("Use Manual Files did not restore the authored playlist.");
        UpdateAudioMonitor();
        if (!MonitorTempoText.Text.EndsWith(" BPM", StringComparison.Ordinal) || string.IsNullOrWhiteSpace(MonitorTempoState.Text) ||
            MonitorInputText.Visibility != Visibility.Visible)
            throw new InvalidOperationException("Header tempo/audio monitor did not populate.");
        root.UpdateLayout();
        void SaveSnapshot(string path)
        {
            var bitmap = new RenderTargetBitmap(1240, 820, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(root);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bitmap));
            using var output = File.Create(path);
            encoder.Save(output);
        }
        SaveSnapshot(imagePath);
        // Active-state render of the header monitor (beat 2 of the bar, a hit, mid-level meters).
        _audioMonitorTimer?.Stop();
        UpdateAudioMonitor(new MainWindow.AudioMonitorSnapshot(true, 0.8, 0.95, 0.5, 0.3, 1, 126.4, "locked", 5.2));
        UpdateAudioMonitor(new MainWindow.AudioMonitorSnapshot(true, 0.8, 0.95, 0.5, 0.3, 2, 126.4, "locked", 5.2, 20 * Math.Log10(4), false, 4));
        if (Math.Abs(MonitorGainSlider.Value - 12) > 0.26 || MonitorGainText.Text != "400%")
            throw new InvalidOperationException($"Monitor gain slider did not follow a 4x gain ({MonitorGainSlider.Value:F2} dB, '{MonitorGainText.Text}').");
        if (MonitorMeters.Visibility != Visibility.Visible || MonitorLowBar.Width <= MonitorHighBar.Width || MonitorBeat2.Fill == MonitorBeat1.Fill)
            throw new InvalidOperationException("Header monitor did not show active audio state.");
        root.UpdateLayout();
        SaveSnapshot(Path.ChangeExtension(imagePath, "monitor.png"));
        // The header slider drives the app's input gain directly (+6 dB = 200%), and back.
        double originalGain = _owner.AudioInputGainValue;
        MonitorGainSlider.Value = 6;
        if (Math.Abs(_owner.AudioInputGainValue - Math.Pow(10, 6 / 20.0)) > 0.001)
            throw new InvalidOperationException($"Monitor gain slider did not set input gain ({_owner.AudioInputGainValue:F3}).");
        MonitorGainSlider.Value = 30;
        if (Math.Abs(_owner.AudioInputGainValue - Math.Pow(10, 30 / 20.0)) > 0.01)
            throw new InvalidOperationException("Monitor gain slider did not reach its +30 dB headroom.");
        _owner.SetAudioInputGain(originalGain);
        _audioMonitorTimer?.Start();
        var scroll = Descendants(root).OfType<ScrollViewer>().Single(view => view.Content is StackPanel panel && ReferenceEquals(panel.DataContext, model));
        if (scroll.ScrollableHeight <= 0) throw new InvalidOperationException("Selected-layer controls must scroll at normal window size.");
        scroll.ScrollToVerticalOffset(420);
        root.UpdateLayout();
        if (scroll.VerticalOffset <= 0) throw new InvalidOperationException("Playback controls were unreachable by scrolling.");
        SaveSnapshot(Path.ChangeExtension(imagePath, "playback.png"));
    }

    internal void ValidateGroupVisibilityControlsForSmoke(LayerEditorSource group)
    {
        _viewModel.Sources.Add(group);
        SetSelectedSource(group);
        UpdateLayout();
        if (!GroupVisibilityTakeoverCheckBox.IsVisible || GroupVisibilityTakeoverCheckBox.IsChecked != true)
            throw new InvalidOperationException("The selected group did not show its saved takeover setting.");

        GroupVisibilityTakeoverCheckBox.SetCurrentValue(CheckBox.IsCheckedProperty, false);
        GroupVisibilityTakeoverCheckBox.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        if (group.AutoClipTakeover) throw new InvalidOperationException("The group takeover checkbox did not update the draft.");
    }

    private void ValidateCrateEdgeScrollForSmoke(LayerEditorSource model, ListBox list, string crate)
    {
        var playlist = model.CratePlaylist;
        model.CratePlaylist = playlist.Concat(Enumerable.Range(1, 18).Select(i =>
            new CratePlaylistEntry(Path.Combine(crate, $"clip-{i}.mp4"), $"clip-{i}.mp4", true))).ToArray();
        UpdateLayout();
        var viewport = FindVisualChildren<ScrollContentPresenter>(list).First();
        var scroller = FindAncestor<ScrollViewer>(viewport)!;
        var bounds = Bounds(viewport, (Grid)list.Parent);
        var point = new Point(bounds.Left + 35, bounds.Bottom - 2);
        var drag = new CrateDrag(list, model, model.CratePlaylist, [model.CratePlaylist[0]], 0, 0);
        double offset = scroller.VerticalOffset;
        _crateDrag = drag;
        _crateHover = point;
        try
        {
            if (!RefreshCrateHover(drag, point) || _crateScrollTimer?.IsEnabled != true)
                throw new InvalidOperationException("Dragging near the playlist edge did not schedule scrolling.");

            var frame = new System.Windows.Threading.DispatcherFrame();
            var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(15) };
            long deadline = Environment.TickCount64 + 2500;
            timer.Tick += (_, _) => frame.Continue = scroller.VerticalOffset < offset + 42 && Environment.TickCount64 < deadline;
            timer.Start();
            try { System.Windows.Threading.Dispatcher.PushFrame(frame); }
            finally { timer.Stop(); }
            if (scroller.VerticalOffset < offset + 42 || GetCrateDrop(drag, point) is not { Index: > 4 })
                throw new InvalidOperationException("The stationary drag did not scroll to a new insertion point.");
        }
        finally
        {
            ClearCrateHover();
            _crateDrag = null;
            model.CratePlaylist = playlist;
        }
    }

    private void ValidateAutoClipMultiSelectionForSmoke(LayerEditorSource model)
    {
        var original = model.AutoClipVideoOverrides.ToArray();
        var files = Enumerable.Range(0, 6).Select(index => new LayerEditorAutoClipVideoOverride
        {
            FilePath = $"playlist-{index}.webm",
            BlendMode = index % 2 == 0 ? "Normal" : "Additive",
            KeyColorHex = "#12AB34"
        }).ToArray();
        model.AutoClipVideoOverrides.Clear();
        foreach (var file in files) model.AutoClipVideoOverrides.Add(file);
        CommitAutoClipFileList(model);
        AutoClipFileList.SelectedItems.Add(files[1]);
        AutoClipFileList.SelectedItems.Add(files[3]);
        void CheckOrder(params int[] order)
        {
            if (!model.AutoClipVideoOverrides.SequenceEqual(order.Select(index => files[index])) ||
                !model.FilePaths.SequenceEqual(order.Select(index => files[index].FilePath)) ||
                !model.AutoClipVideoPaths.SequenceEqual(model.FilePaths))
                throw new InvalidOperationException("Multi-file operation lost order, override identity, or playback paths.");
        }
        void CheckSelection()
        {
            if (!GetSelectedAutoClipFiles().SetEquals(new[] { files[1], files[3] }) ||
                model.SelectedAutoClipVideoOverride != null || AutoClipFileOverrides.Visibility != Visibility.Collapsed)
                throw new InvalidOperationException("Multiple selection was lost or exposed ambiguous file overrides.");
        }
        CheckSelection();
        MoveAutoClipVideo(-1); CheckOrder(1, 0, 3, 2, 4, 5); CheckSelection();
        MoveAutoClipVideo(1); CheckOrder(0, 1, 2, 3, 4, 5); CheckSelection();
        MoveAutoClipVideo(-2); CheckOrder(1, 3, 0, 2, 4, 5); CheckSelection();
        MoveAutoClipVideo(-1); CheckOrder(1, 3, 0, 2, 4, 5); CheckSelection();
        MoveAutoClipVideo(2); CheckOrder(0, 2, 4, 5, 1, 3); CheckSelection();
        MoveAutoClipVideo(1); CheckOrder(0, 2, 4, 5, 1, 3); CheckSelection();
        RemoveSelectedAutoClipFiles(); CheckOrder(0, 2, 4, 5);
        if (AutoClipFileList.SelectedItems.Count != 1 || model.SelectedAutoClipVideoOverride == null)
            throw new InvalidOperationException("Bulk removal did not select a surviving neighbor.");
        AutoClipFileList.SelectAll();
        RemoveSelectedAutoClipFiles(); CheckOrder();
        if (AutoClipRemoveFilesButton.IsEnabled || AutoClipFileList.SelectedItems.Count != 0)
            throw new InvalidOperationException("Remove-all did not clear selection controls.");
        foreach (var file in original) model.AutoClipVideoOverrides.Add(file);
        CommitAutoClipFileList(model);
        AutoClipFileList.SelectAll();
        if (!File.Exists(original[0].FilePath)) throw new InvalidOperationException("Playlist edit must not remove media from disk.");

        // Bulk loop-BPM tagging: one action tags every selected file; clearing one
        // restores its inheritance without touching the others.
        if (!AutoClipTagLoopBpmButton.IsEnabled) throw new InvalidOperationException("Loop BPM tagging disabled with files selected.");
        AutoClipLoopBpmBox.Text = "128";
        AutoClipTagLoopBpm_Click(AutoClipTagLoopBpmButton, new RoutedEventArgs());
        if (original.Any(file => Math.Abs(file.LoopBpm - 128) > 1e-9 || file.LoopBpmLabel != "128 BPM"))
            throw new InvalidOperationException("Tag Selected did not tag every selected file.");
        AutoClipFileList.SelectedItems.Clear();
        AutoClipFileList.SelectedItems.Add(original[0]);
        AutoClipClearLoopBpm_Click(AutoClipClearLoopBpmButton, new RoutedEventArgs());
        if (original[0].LoopBpm != 0 || original.Skip(1).Any(file => Math.Abs(file.LoopBpm - 128) > 1e-9))
            throw new InvalidOperationException("Use Layer BPM must only clear the selected file's tag.");
        AutoClipFileList.SelectAll();
    }

    private static System.Collections.Generic.IEnumerable<DependencyObject> Descendants(DependencyObject root)
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            yield return child;
            foreach (var descendant in Descendants(child)) yield return descendant;
        }
    }
}
