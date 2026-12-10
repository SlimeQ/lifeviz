using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;

namespace lifeviz;

public partial class MainWindow
{
    private Window? _remoteCrateWindow;
    private SyncedCrateLibrary? _autoClipCrates;
    private SyncedCrateLibrary AutoClipCrates => _autoClipCrates ??= new SyncedCrateLibrary(
        Path.Combine(Path.GetDirectoryName(CrateLibraryPreferencesPath)!, "crate-autoclip.json"));

    private int UpdateAutoClipCrateFiles(CaptureSource source, bool resetSequence = false)
    {
        var session = source.AutoClip!;
        var previous = session.Paths;
        var paths = source.AutoClipCrateFolder is { } folder
            ? AutoClipCrates.ResolveCrate(folder, resetSequence ? [] : previous, source.AutoClipCrateEdits)
            : AutoClipCrates.Resolve(source.FilePaths, previous);
        session.UpdateSettings(paths, source.AutoClipMinClipSeconds, source.AutoClipMaxClipSeconds,
            source.AutoClipMinDelaySeconds, source.AutoClipMaxDelaySeconds);
        source.SetDisplayName(session.DisplayName);
        if (resetSequence)
        {
            session.ResetSequence();
            source.LastFrame = null;
            source.HasError = false;
            source.MissedFrames = 0;
        }

        var alreadyAvailable = previous.ToHashSet(StringComparer.OrdinalIgnoreCase);
        return paths.Count(path => !alreadyAvailable.Contains(path));
    }

    private int RefreshSyncedCrates(IEnumerable<string> folders)
    {
        foreach (string folder in folders) AutoClipCrates.Invalidate(folder);
        if (_isShuttingDown) return 0;

        int added = 0;
        foreach (var source in EnumerateSources(_sources))
        {
            if (source.AutoClip != null) added += UpdateAutoClipCrateFiles(source);
            if (source.Type == CaptureSource.SourceType.ProjectM && source.ProjectM.CrateFolder != null)
            {
                var previous = source.ProjectMCratePresets.ToHashSet(StringComparer.OrdinalIgnoreCase);
                ConfigureProjectM(source);
                added += source.ProjectMCratePresets.Count(path => !previous.Contains(path));
            }
        }
        _layerEditorWindow?.RefreshSelectedCratePlaylist();
        return added;
    }

    internal IReadOnlyList<SyncedCrateLibrary.SyncedCrate> ListSyncedCrates() =>
        SyncedCrateLibrary.ListSyncedCrates(CrateLibraryCatalog.Load(CrateLibraryPreferencesPath).Folder);

    internal IReadOnlyList<string> GetSyncedAutoClipFiles(string folder, CratePlaylistEdits? edits) =>
        AutoClipCrates.ResolveCrate(folder, [], edits);

    internal IReadOnlyList<string> GetSyncedCratePresets(string folder, CratePlaylistEdits? edits) =>
        AutoClipCrates.ResolveCrate(folder, [], edits, presets: true);

    internal IReadOnlyList<CratePlaylistEntry> GetCratePlaylist(LayerEditorSource model)
    {
        if (model.CrateFolder is not { } folder) return [];

        var live = FindSourceById(model.Id);
        bool presets = model.IsProjectM;
        string? liveFolder = presets ? live?.ProjectM.CrateFolder : live?.AutoClipCrateFolder;
        IReadOnlyList<string> previous = [];
        if (live != null && string.Equals(folder, liveFolder, StringComparison.OrdinalIgnoreCase))
            previous = presets ? live.ProjectMCratePresets : live.AutoClip?.Paths ?? [];

        return AutoClipCrates.GetPlaylist(folder, presets,
            presets ? model.ProjectM.CrateEdits : model.AutoClipCrateEdits, previous);
    }

    internal void SetAutoClipCrateFromEditor(Guid sourceId, string? folder, CratePlaylistEdits? edits = null)
    {
        RunWithoutLayerEditorRefresh(() =>
        {
            if (FindSourceById(sourceId) is not { AutoClip: not null } source) return;

            bool changedCrate = !string.Equals(source.AutoClipCrateFolder, folder, StringComparison.OrdinalIgnoreCase);
            source.AutoClipCrateFolder = folder;
            source.AutoClipCrateEdits = edits?.Copy();
            if (changedCrate && folder != null) AutoClipCrates.Invalidate(folder);
            UpdateAutoClipCrateFiles(source, resetSequence: changedCrate);
            ApplySourceVideoAudioState(source);
            UpdatePrimaryAspectIfNeeded();
            RenderFrame();
            SaveConfig();
            RebuildSourcesMenu();
        });
    }

    internal void EditAutoClipCrateOptions(Window owner, string crateName, string folder)
    {
        var library = AutoClipCrates;
        library.Invalidate(folder);
        var current = library.GetOptions(folder);
        string[] omitted = current.Omitted ?? [];
        var options = new Window
        {
            Owner = owner, Title = $"AutoClip · {crateName}", Width = 570, Height = 440,
            MinWidth = 420, MinHeight = 310, WindowStartupLocation = WindowStartupLocation.CenterOwner
        };
        var content = new DockPanel { Margin = new Thickness(16) };
        var header = new StackPanel();
        var follow = new CheckBox
        {
            Content = "Also follow this crate in manual AutoClips", IsChecked = current.Follow,
            Margin = new Thickness(0, 0, 0, 8)
        };
        header.Children.Add(follow);
        header.Children.Add(new TextBlock
        {
            Text = "This setting adds new clips to manual AutoClips that already list a video from the crate. AutoClips linked directly to this crate always pick up eligible clips after a pull.",
            TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 12)
        });
        var clipList = new ListBox { SelectionMode = SelectionMode.Multiple };
        clipList.ItemsSource = library.GetClips(folder).Select(path => Path.GetRelativePath(folder, path))
            .Concat(omitted).Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(path => path, StringComparer.OrdinalIgnoreCase).ToArray();
        var excluded = omitted.ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (string relative in clipList.Items)
        {
            if (excluded.Contains(relative)) clipList.SelectedItems.Add(relative);
        }
        if (clipList.Items.Count > 0)
            header.Children.Add(new TextBlock { Text = "Select clips to omit. Click again to restore.", Margin = new Thickness(0, 0, 0, 6) });
        else
            header.Children.Add(new TextBlock { Text = "Pull this crate to see its video clips here.", Margin = new Thickness(0, 0, 0, 6) });
        DockPanel.SetDock(header, Dock.Top);
        content.Children.Add(header);

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 10, 0, 0) };
        var save = new Button { Content = "Save", IsDefault = true, MinWidth = 74, Margin = new Thickness(0, 0, 8, 0) };
        buttons.Children.Add(save);
        buttons.Children.Add(new Button { Content = "Cancel", IsCancel = true, MinWidth = 74 });
        DockPanel.SetDock(buttons, Dock.Bottom);
        content.Children.Add(buttons);
        content.Children.Add(clipList);
        options.Content = content;
        save.Click += (_, _) =>
        {
            try
            {
                library.SaveOptions(folder, new SyncedCrateLibrary.Options(
                    follow.IsChecked == true, clipList.SelectedItems.Cast<string>().ToArray()));
                RefreshSyncedCrates([folder]);
                options.DialogResult = true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                MessageBox.Show(options, ex.Message, "Could not save AutoClip crate options", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        };
        options.ShowDialog();
    }

    // The dispatcher keeps capture from reopening a file during the Windows
    // sharing-violation retry. Downloads, hashing and ordinary writes run off-thread.
    private void RefreshCrateMedia(IReadOnlySet<string> paths, Action retryLocked)
    {
        if (_isShuttingDown)
        {
            retryLocked();
            return;
        }

        var reload = new List<Action>();
        var changedPresets = paths.Where(path => path.EndsWith(".milk", StringComparison.OrdinalIgnoreCase))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        try
        {
            foreach (var source in EnumerateSources(_sources))
            {
                if (source.Type == CaptureSource.SourceType.File &&
                    source.FilePath is { } path && paths.Contains(path))
                {
                    reload.Add(() =>
                    {
                        if (_fileCapture.TryGetOrAdd(path, out var info, out var error, source.FileSessionOwner))
                        {
                            // Retain the visible frame until the replacement can decode.
                            source.UpdateFileDimensions(info.Width, info.Height);
                            source.HasError = false;
                            source.MissedFrames = 0;
                            source.LastObservedFrameToken = 0;
                            source.AddedUtc = DateTime.UtcNow;
                            ApplySourceVideoAudioState(source);
                        }
                        else
                        {
                            Logger.Warn($"Could not reopen crate media {path}: {error}");
                        }
                    });
                    _fileCapture.ReleaseTempoLayer(source.Id, immediate: true);
                    _fileCapture.Remove(path, source.FileSessionOwner);
                    continue;
                }

                if (changedPresets.Count > 0 && source.ProjectMPlayback is { } milkDrop)
                    reload.Add(() => milkDrop.RefreshCratePresets(changedPresets));

                var reopen = source.VideoSequence?.ReleaseCrateMedia(paths)
                    ?? source.AutoClip?.ReleaseCrateMedia(paths);
                if (reopen != null)
                {
                    reload.Add(reopen);
                    source.HasError = false;
                    source.MissedFrames = 0;
                    source.RetryInitializationAttempted = false;
                    source.AddedUtc = DateTime.UtcNow;
                }
            }

            FileCaptureService.InvalidateCrateMediaCaches(paths);
            retryLocked();
        }
        finally
        {
            foreach (var reopen in reload) reopen();
            if (reload.Count > 0)
            {
                ApplySourceDecodeActivation();
                UpdatePrimaryAspectIfNeeded();
            }
        }
    }
    private static string CrateLibraryPreferencesPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "lifeviz", "crate-library.json");

    internal async Task<(RemoteCrateImport.PullResult Result, int Added)> PullCratesAsync(string destination,
        IReadOnlyList<Uri> archives, IProgress<string> progress, CancellationToken cancellationToken)
    {
        var result = await Task.Run(() => RemoteCrateImport.PullAsync(destination, archives, progress, cancellationToken,
            refreshMedia: (paths, retryLocked) => Dispatcher.InvokeAsync(
                () => RefreshCrateMedia(paths, retryLocked)).Task), cancellationToken);
        int added = RefreshSyncedCrates(archives.Select(archive =>
            Path.Combine(result.Folder, RemoteCrateImport.ArchiveFolderName(archive))));
        return (result, added);
    }

    private void ImportRemoteCrates_Click(object sender, RoutedEventArgs e)
    {
        if (_remoteCrateWindow != null)
        {
            _remoteCrateWindow.Activate();
            return;
        }

        var view = new CrateLibraryWindow(this, CrateLibraryPreferencesPath);
        view.Closed += (_, _) => _remoteCrateWindow = null;
        _remoteCrateWindow = view;
        view.Show();
    }
}
