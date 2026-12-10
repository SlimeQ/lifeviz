using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;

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
        SyncedCrateLibrary.ListSyncedCrates(ReadCrateLibraryPreferences()?.Folder);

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
    private sealed record CrateLibraryPreferences(string Url, string Folder);
    private static string CrateLibraryPreferencesPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "lifeviz", "crate-library.json");

    private static CrateLibraryPreferences? ReadCrateLibraryPreferences()
    {
        try
        {
            string path = CrateLibraryPreferencesPath;
            if (!File.Exists(path)) return null;
            return JsonSerializer.Deserialize<CrateLibraryPreferences>(File.ReadAllText(path));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { return null; }
    }

    private static bool SaveCrateLibraryPreferences(Uri source, string folder)
    {
        try
        {
            string path = CrateLibraryPreferencesPath;
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            // Do not remember query strings: some URLs carry short-lived access tokens.
            File.WriteAllText(path, JsonSerializer.Serialize(
                new CrateLibraryPreferences(source.GetLeftPart(UriPartial.Path), folder)));
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }

    private void ImportRemoteCrates_Click(object sender, RoutedEventArgs e)
    {
        if (_remoteCrateWindow != null)
        {
            _remoteCrateWindow.Activate();
            return;
        }

        var view = new Window
        {
            Owner = this, Title = "Sync Crates to Media Library", Width = 660, MinWidth = 480,
            Height = 440, MinHeight = 320, WindowStartupLocation = WindowStartupLocation.CenterOwner
        };
        var grid = new Grid { Margin = new Thickness(16) };
        for (int i = 0; i < 8; i++) grid.RowDefinitions.Add(new RowDefinition
        {
            Height = i == 5 ? new GridLength(1, GridUnitType.Star) : GridLength.Auto
        });

        void Add(UIElement element, int row)
        {
            Grid.SetRow(element, row);
            grid.Children.Add(element);
        }

        var saved = ReadCrateLibraryPreferences();
        var url = new TextBox { Text = saved?.Url ?? "", Margin = new Thickness(0, 4, 0, 10) };
        var folder = new TextBox { Text = saved?.Folder ?? "", IsReadOnly = true, Margin = new Thickness(0, 0, 8, 0) };
        var browse = new Button { Content = "Choose folder…", Padding = new Thickness(8, 2, 8, 2) };
        var folderRow = new DockPanel { Margin = new Thickness(0, 4, 0, 12) };
        DockPanel.SetDock(browse, Dock.Right);
        folderRow.Children.Add(browse);
        folderRow.Children.Add(folder);
        var choices = new StackPanel();
        var archiveChoices = new List<(CheckBox Choice, Button Configure)>();
        var status = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 8) };
        var find = new Button { Content = "Find crates", MinWidth = 95, Margin = new Thickness(0, 0, 8, 0) };
        var import = new Button { Content = "Pull selected", MinWidth = 120, IsEnabled = false,
            Margin = new Thickness(0, 0, 8, 0) };
        var open = new Button { Content = "Open crate library", MinWidth = 130, IsEnabled = false,
            Margin = new Thickness(0, 0, 8, 0) };
        var cancel = new Button { Content = "Close", MinWidth = 70 };
        var buttons = new WrapPanel();
        foreach (var button in new[] { find, import, open, cancel }) buttons.Children.Add(button);

        Add(new TextBlock { Text = "Crate page or ZIP URL" }, 0);
        Add(url, 1);
        Add(new TextBlock { Text = "Shared media library folder" }, 2);
        Add(folderRow, 3);
        Add(new TextBlock { Text = "Pulling the same crate again updates matching files. It does not delete old clips." }, 4);
        Add(new ScrollViewer { Content = choices, VerticalScrollBarVisibility = ScrollBarVisibility.Auto }, 5);
        Add(status, 6);
        Add(buttons, 7);
        view.Content = grid;

        CancellationTokenSource? active = null;
        string? imported = null;
        void RefreshButtons()
        {
            bool idle = active == null;
            find.IsEnabled = browse.IsEnabled = url.IsEnabled = choices.IsEnabled = idle;
            bool hasLibrary = Directory.Exists(folder.Text);
            import.IsEnabled = idle && hasLibrary && archiveChoices.Any(row => row.Choice.IsChecked == true);
            foreach (var row in archiveChoices)
                row.Configure.IsEnabled = idle && hasLibrary;
            open.IsEnabled = idle && imported != null;
            cancel.Content = idle ? "Close" : "Cancel";
        }

        async Task RunAsync(Func<CancellationToken, Task> action)
        {
            using var token = new CancellationTokenSource();
            active = token;
            RefreshButtons();
            try { await action(token.Token); }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
                { status.Text = "Canceled. No new crate was added."; }
            catch (Exception ex)
                { status.Text = ex.Message; }
            finally { active = null; RefreshButtons(); }
        }

        browse.Click += (_, _) =>
        {
            var picker = new OpenFolderDialog { Title = "Choose or create a shared local media library folder" };
            if (picker.ShowDialog(view) == true) folder.Text = picker.FolderName;
            RefreshButtons();
        };
        void ClearChoices()
        {
            archiveChoices.Clear();
            choices.Children.Clear();
            RefreshButtons();
        }

        url.TextChanged += (_, _) => ClearChoices();
        find.Click += async (_, _) =>
        {
            ClearChoices();
            string address = url.Text;
            await RunAsync(async ct =>
            {
                status.Text = "Looking for ZIP links…";
                Uri source = RemoteCrateImport.ParseAddress(address);
                var links = await Task.Run(() => RemoteCrateImport.DiscoverAsync(source, ct), ct);
                foreach (Uri link in links)
                {
                    string name = RemoteCrateImport.ArchiveDisplayName(link);
                    var choice = new CheckBox { Content = name, Tag = link, IsChecked = true, VerticalAlignment = VerticalAlignment.Center };
                    var configure = new Button
                    {
                        Content = "AutoClip…", Padding = new Thickness(8, 2, 8, 2),
                        ToolTip = "Choose whether AutoClip follows this crate and which clips to omit."
                    };
                    configure.Click += (_, _) => EditAutoClipCrateOptions(view, name,
                        Path.Combine(Path.GetFullPath(folder.Text), "Crates", RemoteCrateImport.ArchiveFolderName(link)));
                    var row = new DockPanel { Margin = new Thickness(0, 4, 0, 4) };
                    DockPanel.SetDock(configure, Dock.Right);
                    row.Children.Add(configure);
                    row.Children.Add(choice);
                    choice.Checked += (_, _) => RefreshButtons();
                    choice.Unchecked += (_, _) => RefreshButtons();
                    archiveChoices.Add((choice, configure));
                    choices.Children.Add(row);
                }
                status.Text = links.Count == 0
                    ? "No ZIP links found on this page. Try pasting a direct ZIP URL."
                    : $"Found {links.Count} ZIP archive(s). Choose a library folder and pull the ones you want.";
            });
        };
        import.Click += async (_, _) =>
        {
            string destination = folder.Text;
            Uri[] selected = archiveChoices
                .Where(row => row.Choice.IsChecked == true).Select(row => (Uri)row.Choice.Tag).ToArray();
            string address = url.Text;
            await RunAsync(async ct =>
            {
                status.Text = "Preparing download…";
                var progress = new Progress<string>(message => { if (active != null) status.Text = message; });
                var result = await Task.Run(() => RemoteCrateImport.PullAsync(destination, selected, progress, ct,
                    refreshMedia: (paths, retryLocked) => Dispatcher.InvokeAsync(
                        () => RefreshCrateMedia(paths, retryLocked)).Task), ct);
                imported = result.Folder;
                int playlistAdded = RefreshSyncedCrates(selected.Select(archive =>
                    Path.Combine(result.Folder, RemoteCrateImport.ArchiveFolderName(archive))));
                bool remembered = SaveCrateLibraryPreferences(RemoteCrateImport.ParseAddress(address), destination);
                status.Text = result.Skipped.Count == 0
                    ? $"{result.Changed} file(s) added or updated. Library ready offline."
                    : $"{result.Changed} updated, {result.Skipped.Count} skipped. If another app has a skipped file open, close it and pull again. First skipped: {result.Skipped[0]}";
                if (playlistAdded > 0) status.Text += $" Added {playlistAdded} playlist item(s).";
                if (!remembered) status.Text += " Couldn’t remember the source and folder.";
            });
        };
        open.Click += (_, _) =>
        {
            if (imported == null) return;
            try { Process.Start(new ProcessStartInfo(imported) { UseShellExecute = true }); }
            catch (Exception ex) { status.Text = ex.Message; }
        };
        cancel.Click += (_, _) => { if (active == null) view.Close(); else active.Cancel(); };
        view.Closing += (_, args) =>
        {
            if (active == null) return;
            args.Cancel = true;
            active.Cancel();
        };
        view.Closed += (_, _) => _remoteCrateWindow = null;
        _remoteCrateWindow = view;
        view.Show();
        url.Focus();
    }
}
