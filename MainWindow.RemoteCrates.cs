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
        try
        {
            foreach (var source in EnumerateSources(_sources))
            {
                if (source.Type == CaptureSource.SourceType.File &&
                    source.FilePath is { } path && paths.Contains(path))
                {
                    reload.Add(() =>
                    {
                        if (_fileCapture.TryGetOrAdd(path, out var info, out var error))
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
                    _fileCapture.Remove(path);
                    continue;
                }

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
            import.IsEnabled = idle && Directory.Exists(folder.Text) &&
                choices.Children.OfType<CheckBox>().Any(choice => choice.IsChecked == true);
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
        url.TextChanged += (_, _) => { choices.Children.Clear(); RefreshButtons(); };
        find.Click += async (_, _) =>
        {
            choices.Children.Clear();
            string address = url.Text;
            await RunAsync(async ct =>
            {
                status.Text = "Looking for ZIP links…";
                Uri source = RemoteCrateImport.ParseAddress(address);
                var links = await Task.Run(() => RemoteCrateImport.DiscoverAsync(source, ct), ct);
                foreach (Uri link in links)
                {
                    var choice = new CheckBox
                    {
                        Content = RemoteCrateImport.ArchiveDisplayName(link), Tag = link, IsChecked = true,
                        Margin = new Thickness(0, 4, 0, 4)
                    };
                    choice.Checked += (_, _) => RefreshButtons();
                    choice.Unchecked += (_, _) => RefreshButtons();
                    choices.Children.Add(choice);
                }
                status.Text = links.Count == 0
                    ? "No ZIP links found on this page. Try pasting a direct ZIP URL."
                    : $"Found {links.Count} ZIP archive(s). Choose a library folder and pull the ones you want.";
            });
        };
        import.Click += async (_, _) =>
        {
            string destination = folder.Text;
            Uri[] selected = choices.Children.OfType<CheckBox>()
                .Where(c => c.IsChecked == true).Select(c => (Uri)c.Tag).ToArray();
            string address = url.Text;
            await RunAsync(async ct =>
            {
                status.Text = "Preparing download…";
                var progress = new Progress<string>(message => { if (active != null) status.Text = message; });
                var result = await Task.Run(() => RemoteCrateImport.PullAsync(destination, selected, progress, ct,
                    refreshMedia: (paths, retryLocked) => Dispatcher.InvokeAsync(
                        () => RefreshCrateMedia(paths, retryLocked)).Task), ct);
                imported = result.Folder;
                bool remembered = SaveCrateLibraryPreferences(RemoteCrateImport.ParseAddress(address), destination);
                status.Text = result.Skipped.Count == 0
                    ? $"{result.Changed} file(s) added or updated. Library ready offline."
                    : $"{result.Changed} updated, {result.Skipped.Count} skipped. If another app has a skipped file open, close it and pull again. First skipped: {result.Skipped[0]}";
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
