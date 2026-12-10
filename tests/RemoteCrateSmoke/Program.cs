using System.IO.Compression;
using System.Net;
using lifeviz;

static void Check(bool condition, string description)
{
    if (!condition) throw new Exception(description);
}
var root = Directory.CreateTempSubdirectory("lifeviz-crates-");
var server = new Server();
using var http = new HttpClient(server);
Uri page = RemoteCrateImport.ParseAddress("http://media-server:8000/show?v=example");
try
{
    Check(page.AbsolutePath == "/show/" && page.Query == "?v=example", "URL normalization");
    var links = await RemoteCrateImport.DiscoverAsync(page, default, http);
    Check(links.Select(RemoteCrateImport.ArchiveDisplayName).SequenceEqual(
        new[] { "show-dj-loops.zip", "show-milkdrop.zip", "broken.zip" }), "archive discovery and origin/path scoping");
    string catalogPath = Path.Combine(root.FullName, "crate-library.json");
    File.WriteAllText(catalogPath, System.Text.Json.JsonSerializer.Serialize(new { Url = page.AbsoluteUri, Folder = root.FullName }));
    var catalog = CrateLibraryCatalog.Load(catalogPath);
    Check(catalog.Hosts.Count == 1 && catalog.Folder == root.FullName && catalog.Hosts[0].Url == "http://media-server:8000/show/",
        "migrate the last saved host and media folder");
    var firstHost = catalog.RecordDiscovery(catalog.Hosts[0], links);
    var secondAddress = RemoteCrateImport.ParseAddress("https://second.example.org/folder/board.zip?token=temporary");
    var secondHost = catalog.SaveHost(null, "Second host", secondAddress);
    secondHost = catalog.RecordDiscovery(secondHost, [secondAddress]);
    try
    {
        catalog.SaveHost(null, "Duplicate", new Uri(firstHost.Url + "?latest=1"));
        throw new Exception("expected duplicate host rejection");
    }
    catch (InvalidDataException) { }
    catalog.SelectedHost = secondHost.Id;
    catalog.Save(catalogPath);
    string savedCatalog = File.ReadAllText(catalogPath);
    Check(!savedCatalog.Contains("token=") && !savedCatalog.Contains("v=example"), "host and archive credentials are not written");
    var reopened = CrateLibraryCatalog.Load(catalogPath);
    Check(reopened.Hosts.Count == 2 && reopened.SelectedHost == secondHost.Id &&
        reopened.Hosts[0].CachedArchives().Count() == 3 && reopened.Hosts[1].CachedArchives().Single().Host == "second.example.org",
        "saved hosts, per-host listings, and selection survive offline reopen");
    var renamed = reopened.SaveHost(reopened.Hosts[1], "Renamed", secondAddress);
    Check(renamed.CachedArchives().Count() == 1, "renaming preserves discovery");
    var edited = reopened.SaveHost(renamed, renamed.Name, RemoteCrateImport.ParseAddress("https://second.example.org/new/"));
    Check(edited.Archives == null && !RemoteCrateImport.IsArchiveForSource(new Uri(edited.Url), secondAddress),
        "changing a host address clears the old listing and keeps archive scope");
    Console.WriteLine("Passed: legacy migration, independent host listings, cached browsing, and safe address persistence.");

    var direct = await RemoteCrateImport.DiscoverAsync(links[0], default, http);
    Check(direct.SequenceEqual([links[0]]), "direct URL");
    var first = await RemoteCrateImport.PullAsync(root.FullName, [links[0], links[1]], null, default, http);
    string stable = Path.Combine(first.Folder, RemoteCrateImport.ArchiveFolderName(links[0]), "DJ Set");
    string video = Path.Combine(stable, "loop.webm");
    string retained = Path.Combine(stable, "older.webm");
    Check(first.Changed == 3 && first.Skipped.Count == 0 && File.ReadAllText(video) == "synthetic loop", "first library pull");
    Check(Directory.EnumerateFiles(first.Folder, "*.milk", SearchOption.AllDirectories).Count() == 1, "local preset");
    Check(Directory.EnumerateFiles(first.Folder, "*.bin", SearchOption.AllDirectories).Count() == 0, "ignore non-media");
    server.Revision = 2;
    var refreshed = new UriBuilder(links[0]) { Query = "v=2" }.Uri;
    string added = Path.Combine(stable, "new.webm");
    var second = await RemoteCrateImport.PullAsync(root.FullName, [links[1], refreshed], null, default, http,
        refreshMedia: (paths, retry) =>
        {
            Check(paths.SetEquals([video, added]) && File.ReadAllText(video) == "updated media",
                "only changed paths are refreshed after an ordinary replacement");
            retry();
            return Task.CompletedTask;
        });
    Check(second.Folder == first.Folder && second.Changed == 2 && second.Skipped.Count == 0,
        "changed query and archive order do not fork paths; unchanged preset is not replaced");
    Check(File.ReadAllText(video) == "updated media" && File.ReadAllText(retained) == "legacy clip"
        && File.Exists(Path.Combine(stable, "new.webm")), "re-pull overwrites matching paths, adds new clips, retains old clips");
    var repeat = await RemoteCrateImport.PullAsync(root.FullName, [refreshed], null, default, http,
        refreshMedia: (_, _) => throw new Exception("identical payload triggered a decoder refresh"));
    Check(repeat.Changed == 0 && repeat.Skipped.Count == 0, "same payload does not rewrite library files");
    Check(RemoteCrateImport.ArchiveFolderName(refreshed) !=
        RemoteCrateImport.ArchiveFolderName(new Uri("http://media-server:8000/another/show-dj-loops.zip")),
        "same archive name at a different path keeps a separate folder");
    server.Revision = 1;
    try
    {
        await RemoteCrateImport.PullAsync(root.FullName, [links[0], links[2]], null, default, http);
        throw new Exception("expected broken ZIP rejection");
    }
    catch (InvalidDataException) { }
    using var ct = new CancellationTokenSource();
    ct.Cancel();
    try
    {
        await RemoteCrateImport.PullAsync(root.FullName, [links[0]], null, ct.Token, http);
        throw new Exception("expected cancellation");
    }
    catch (OperationCanceledException) { }
    Check(Directory.GetDirectories(first.Folder).Length == 2 && File.ReadAllText(video) == "updated media",
        "failed and canceled staging leave existing library files unchanged");
    if (OperatingSystem.IsWindows())
    {
        using (var playing = new FileStream(video, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            var locked = await RemoteCrateImport.PullAsync(root.FullName, [links[0]], null, default, http);
            Check(locked.Changed == 0 && locked.Skipped.Count == 1
                && File.ReadAllText(video) == "updated media", "Windows read lock preserves the old clip");
        }
        using var liveReader = new FileStream(video, FileMode.Open, FileAccess.Read, FileShare.Read);
        var unlocked = await RemoteCrateImport.PullAsync(root.FullName, [links[0]], null, default, http,
            refreshMedia: (paths, retry) =>
            {
                Check(paths.SetEquals([video]) && File.ReadAllText(video) == "updated media",
                    "sharing violation is handed to the loaded scene before retrying");
                liveReader.Dispose();
                retry();
                return Task.CompletedTask;
            });
        Check(unlocked.Changed == 1 && unlocked.Skipped.Count == 0
            && File.ReadAllText(video) == "synthetic loop", "retry after releasing the decoder replaces the clip in place");
        Console.WriteLine("Passed: Windows locked clip and retry.");
    }
    Console.WriteLine("Passed: discovery, stable paths, changed clip refresh, removed clip retention, no-op repeat and failed/canceled staging.");
}
finally { root.Delete(recursive: true); }

sealed class Server : HttpMessageHandler
{
    public int Revision { get; set; } = 1;
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var response = new HttpResponseMessage(HttpStatusCode.OK);
        response.Content = request.RequestUri!.AbsolutePath switch
        {
            "/show/" => new StringContent("""
                <a class="zip" href="show-dj-loops.zip">DJ loops</a>
                <a href='show-milkdrop.zip?v=1&amp;r=2'>MilkDrop</a>
                <a href=/show/broken.zip>Broken</a>
                <a href="show-dj-loops.zip#duplicate">Mirror link</a>
                <a href="/elsewhere/unrelated.zip">Outside this project</a>
                <a href="http://other.local/show/other.zip">Different host</a>
                <script>const template = '<a href="skipped.zip">'</script>
                <!-- <a href="old.zip">Old</a> -->
                """),
            "/show/show-dj-loops.zip" => new ByteArrayContent(Revision == 1
                ? Zip(("DJ Set/loop.webm", "synthetic loop"), ("DJ Set/older.webm", "legacy clip"), ("skip.bin", "other"))
                : Zip(("DJ Set/loop.webm", "updated media"), ("DJ Set/new.webm", "new clip"))),
            "/show/show-milkdrop.zip" => new ByteArrayContent(Zip(("presets/a.milk", "synthetic preset"))),
            _ => new StringContent("not a zip")
        };
        return Task.FromResult(response);
    }

    private static byte[] Zip(params (string path, string text)[] files)
    {
        using var bytes = new MemoryStream();
        using (var archive = new ZipArchive(bytes, ZipArchiveMode.Create, leaveOpen: true))
            foreach ((string path, string text) in files)
            {
                using var stream = new StreamWriter(archive.CreateEntry(path).Open());
                stream.Write(text);
            }
        return bytes.ToArray();
    }
}
