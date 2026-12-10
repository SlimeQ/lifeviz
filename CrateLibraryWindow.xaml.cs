using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;

namespace lifeviz;

public partial class CrateLibraryWindow : Window
{
    private sealed class CrateRow(Uri address, string? libraryFolder)
    {
        public Uri Address { get; } = address;
        public string Name => RemoteCrateImport.ArchiveDisplayName(Address);
        public string? Folder { get; } = string.IsNullOrEmpty(libraryFolder) ? null :
            Path.Combine(libraryFolder, "Crates", RemoteCrateImport.ArchiveFolderName(address));
        public bool IsDownloaded => Directory.Exists(Folder);
        public string LocationStatus => IsDownloaded ? "Downloaded" : "Available";
        public bool Selected { get; set; }
    }

    private readonly MainWindow _owner;
    private readonly string _catalogPath;
    private readonly CrateLibraryCatalog _catalog;
    private readonly Dictionary<Guid, Uri> _sessionAddresses = new();
    private readonly Dictionary<Guid, IReadOnlyList<Uri>> _sessionArchives = new();
    private CrateHost? _host;
    private CrateRow[] _rows = [];
    private CrateRow[] _visible = [];
    private bool _updatingHosts = true;
    private CancellationTokenSource? _active;

    internal CrateLibraryWindow(MainWindow owner, string catalogPath)
    {
        _owner = owner;
        _catalogPath = catalogPath;
        _catalog = CrateLibraryCatalog.Load(catalogPath);
        InitializeComponent();
        Owner = owner;
        SelectHost(_catalog.Hosts.FirstOrDefault(host => host.Id == _catalog.SelectedHost));
        Loaded += async (_, _) => await BrowseIfNeeded();
        Closing += (_, args) =>
        {
            if (_active == null) return;
            args.Cancel = true;
            _active.Cancel();
        };
    }

    private void SelectHost(CrateHost? host)
    {
        _updatingHosts = true;
        HostList.ItemsSource = _catalog.Hosts.ToArray();
        HostList.SelectedItem = host;
        SearchBox.Text = "";
        _updatingHosts = false;
        if (_host?.Id != host?.Id) _rows = [];
        _host = host;
        _catalog.SelectedHost = host?.Id;
        StatusText.Text = "";
        ShowArchiveRows();
    }

    private async void HostList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_updatingHosts) return;
        SelectHost(HostList.SelectedItem as CrateHost);
        SaveCatalog();
        await BrowseIfNeeded();
    }

    private async void AddHost_Click(object sender, RoutedEventArgs e)
    {
        if (EditHost(null)) await BrowseIfNeeded();
    }

    private async void EditHost_Click(object sender, RoutedEventArgs e)
    {
        if (_host is { } host && EditHost(host)) await BrowseIfNeeded();
    }

    private bool EditHost(CrateHost? host)
    {
        var dialog = new Window
        {
            Owner = this, Title = host == null ? "Add Host" : "Edit Host", Width = 480, SizeToContent = SizeToContent.Height,
            ResizeMode = ResizeMode.NoResize, WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Background = Background, ShowInTaskbar = false
        };
        dialog.Resources.MergedDictionaries.Add(Resources);
        var panel = new StackPanel { Margin = new Thickness(16) };
        var address = new TextBox { Text = host == null ? "" : GetAddress(host).AbsoluteUri, Margin = new Thickness(0, 4, 0, 10) };
        var name = new TextBox { Text = host?.Name ?? "", Margin = new Thickness(0, 4, 0, 8) };
        var error = new TextBlock { Foreground = System.Windows.Media.Brushes.Salmon, TextWrapping = TextWrapping.Wrap };
        panel.Children.Add(new TextBlock { Text = "Crate page or ZIP URL" });
        panel.Children.Add(address);
        panel.Children.Add(new TextBlock { Text = "Host name (optional)" });
        panel.Children.Add(name);
        panel.Children.Add(error);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 8, 0, 0) };
        var save = new Button { Content = "Save Host", IsDefault = true };
        buttons.Children.Add(save);
        buttons.Children.Add(new Button { Content = "Cancel", IsCancel = true });
        panel.Children.Add(buttons);
        dialog.Content = panel;
        CrateHost? saved = null;
        save.Click += (_, _) =>
        {
            try
            {
                var uri = RemoteCrateImport.ParseAddress(address.Text);
                saved = _catalog.SaveHost(host, name.Text, uri);
                _sessionAddresses[saved.Id] = uri;
                _sessionArchives.Remove(saved.Id);
                dialog.DialogResult = true;
            }
            catch (InvalidDataException ex) { error.Text = ex.Message; }
        };
        dialog.Loaded += (_, _) => address.Focus();
        if (dialog.ShowDialog() != true || saved == null) return false;
        SelectHost(saved);
        SaveCatalog();
        return true;
    }

    private void RemoveHost_Click(object sender, RoutedEventArgs e)
    {
        if (_host is not { } host) return;
        _catalog.Hosts.Remove(host);
        _sessionAddresses.Remove(host.Id);
        _sessionArchives.Remove(host.Id);
        SelectHost(_catalog.Hosts.FirstOrDefault());
        StatusText.Text = "Host removed. Downloaded crates are still in the library.";
        SaveCatalog();
    }

    private Uri GetAddress(CrateHost host) =>
        _sessionAddresses.TryGetValue(host.Id, out var address) ? address : RemoteCrateImport.ParseAddress(host.Url);

    private Task BrowseIfNeeded() => _host is { Archives: null } ? BrowseAsync() : Task.CompletedTask;

    private async void Refresh_Click(object sender, RoutedEventArgs e) => await BrowseAsync();

    private Task BrowseAsync() => _host is not { } host ? Task.CompletedTask : RunAsync(async ct =>
    {
        StatusText.Text = "Looking for crates…";
        await DiscoverAsync(host, ct);
        ShowArchiveRows();
        StatusText.Text = _rows.Length == 0 ? "No ZIP archives found at this address." :
            $"{_rows.Length} crate(s), {_rows.Count(row => row.IsDownloaded)} downloaded.";
        SaveCatalog();
    });

    private async Task<IReadOnlyList<Uri>> DiscoverAsync(CrateHost host, CancellationToken ct)
    {
        var address = GetAddress(host);
        var archives = await Task.Run(() => RemoteCrateImport.DiscoverAsync(address, ct), ct);
        ct.ThrowIfCancellationRequested();
        _sessionArchives[host.Id] = archives;
        _host = _catalog.RecordDiscovery(host, archives);
        return archives;
    }

    private void ShowArchiveRows()
    {
        var marked = _rows.Where(row => row.Selected).Select(row => ArchiveKey(row.Address)).ToHashSet(StringComparer.Ordinal);
        IEnumerable<Uri> archives = _host == null ? [] : _sessionArchives.TryGetValue(_host.Id, out var fresh) ? fresh : _host.CachedArchives();
        _rows = archives.OrderBy(RemoteCrateImport.ArchiveDisplayName, StringComparer.OrdinalIgnoreCase)
            .Select(uri => new CrateRow(uri, _catalog.Folder) { Selected = marked.Contains(ArchiveKey(uri)) }).ToArray();
        HostHeading.Text = _host?.Name ?? "Crates";
        FolderLabel.Text = _catalog.Folder ?? "Choose a local library folder to download crates.";
        ApplyFilter();
    }

    private static string ArchiveKey(Uri uri) => uri.GetLeftPart(UriPartial.Path);

    private void SearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (!_updatingHosts) ApplyFilter();
    }

    private void ApplyFilter()
    {
        string filter = SearchBox.Text.Trim();
        _visible = _rows.Where(row => row.Name.Contains(filter, StringComparison.OrdinalIgnoreCase)).ToArray();
        CrateRows.ItemsSource = _visible;
        EmptyMessage.Visibility = _visible.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        EmptyMessage.Text = _host == null ? "Add a host to browse its crates." :
            _rows.Length == 0 ? "Refresh this host to find crates." : "No crates match the filter.";
        UpdateControls();
    }

    private void CrateSelection_Click(object sender, RoutedEventArgs e) => UpdateControls();

    private void SelectVisible_Click(object sender, RoutedEventArgs e)
    {
        bool select = _visible.Any(row => !row.Selected);
        foreach (var row in _visible) row.Selected = select;
        ApplyFilter();
    }

    private void UpdateControls()
    {
        bool idle = _active == null;
        bool hasHost = _host != null;
        int marked = _rows.Count(row => row.Selected);
        AddHostButton.IsEnabled = ChooseFolderButton.IsEnabled = HostList.IsEnabled = CrateRows.IsEnabled = idle;
        EditHostButton.IsEnabled = RemoveHostButton.IsEnabled = RefreshButton.IsEnabled = SearchBox.IsEnabled = idle && hasHost;
        SelectVisibleButton.IsEnabled = idle && _visible.Length > 0;
        SelectVisibleButton.Content = _visible.Length > 0 && _visible.All(row => row.Selected) ? "Clear Visible" : "Select Visible";
        PullButton.IsEnabled = idle && hasHost && marked > 0 && Directory.Exists(_catalog.Folder);
        OpenFolderButton.IsEnabled = idle && Directory.Exists(_catalog.Folder);
        SelectionSummary.Text = $"{marked} selected";
        CloseButton.Content = idle ? "Close" : "Cancel";
    }

    private async void Pull_Click(object sender, RoutedEventArgs e)
    {
        if (_host is not { } host || _catalog.Folder is not { } destination) return;
        var marked = _rows.Where(row => row.Selected).Select(row => ArchiveKey(row.Address)).ToHashSet(StringComparer.Ordinal);
        if (marked.Count == 0) return;

        await RunAsync(async ct =>
        {
            StatusText.Text = "Preparing download…";
            if (!_sessionArchives.TryGetValue(host.Id, out var archives))
            {
                archives = await DiscoverAsync(host, ct);
                ShowArchiveRows();
                SaveCatalog();
            }
            var selected = archives.Where(uri => marked.Contains(ArchiveKey(uri))).ToArray();
            if (selected.Length != marked.Count)
                throw new IOException("Some checked crates are no longer listed by the host. Review the refreshed list.");
            var progress = new Progress<string>(message =>
            {
                if (_active?.Token == ct) StatusText.Text = message;
            });
            var (result, added) = await _owner.PullCratesAsync(destination, selected, progress, ct);
            ShowArchiveRows();
            StatusText.Text = result.Skipped.Count == 0
                ? $"{result.Changed} file(s) added or updated. Ready offline."
                : $"{result.Changed} updated and {result.Skipped.Count} skipped. First skipped: {result.Skipped[0]}";
            if (added > 0) StatusText.Text += $" Added {added} playlist item(s).";
        });
    }

    private async Task RunAsync(Func<CancellationToken, Task> operation)
    {
        if (_active != null) return;
        using var token = new CancellationTokenSource();
        _active = token;
        UpdateControls();
        try { await operation(token.Token); }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { StatusText.Text = "Canceled."; }
        catch (Exception ex) { StatusText.Text = ex.Message; }
        finally { _active = null; UpdateControls(); }
    }

    private void ChooseFolder_Click(object sender, RoutedEventArgs e)
    {
        var picker = new OpenFolderDialog { Title = "Choose a local media library folder", InitialDirectory = _catalog.Folder ?? "" };
        if (picker.ShowDialog(this) != true) return;
        _catalog.Folder = picker.FolderName;
        ShowArchiveRows();
        SaveCatalog();
    }

    private void OpenFolder_Click(object sender, RoutedEventArgs e)
    {
        if (_catalog.Folder is not { } folder) return;
        try { Process.Start(new ProcessStartInfo(folder) { UseShellExecute = true }); }
        catch (Exception ex) { StatusText.Text = ex.Message; }
    }

    private void CrateOptions_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: CrateRow { Folder: { } folder, IsDownloaded: true } row })
            _owner.EditAutoClipCrateOptions(this, row.Name, folder);
    }

    private void Close_Click(object sender, RoutedEventArgs e)
    {
        if (_active == null) Close();
        else _active.Cancel();
    }

    private void SaveCatalog()
    {
        try { _catalog.Save(_catalogPath); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        { StatusText.Text = "Could not save the library settings. " + ex.Message; }
    }
}
