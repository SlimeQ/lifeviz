using System.IO.Compression;
using System.Net;
using lifeviz;

static void Check(bool condition, string description)
{
    if (!condition) throw new Exception(description);
}
var root = Directory.CreateTempSubdirectory("lifeviz-crates-");
using var http = new HttpClient(new Server());
Uri page = RemoteCrateImport.ParseAddress("http://media-server:8000/show?v=example");
try
{
    Check(page.AbsolutePath == "/show/" && page.Query == "?v=example", "URL normalization");
    var links = await RemoteCrateImport.DiscoverAsync(page, default, http);
    Check(links.Select(RemoteCrateImport.ArchiveDisplayName).SequenceEqual(
        new[] { "show-dj-loops.zip", "show-milkdrop.zip", "broken.zip" }), "archive discovery and origin/path scoping");
    var direct = await RemoteCrateImport.DiscoverAsync(links[0], default, http);
    Check(direct.SequenceEqual([links[0]]), "direct URL");
    string installed = await RemoteCrateImport.ImportAsync(root.FullName, [links[0], links[1]], null, default, http);
    string video = Path.Combine(installed, "01-show-dj-loops", "DJ Set", "loop.webm");
    Check(File.ReadAllText(video) == "synthetic loop", "local WebM");
    Check(Directory.EnumerateFiles(installed, "*.milk", SearchOption.AllDirectories).Count() == 1, "local preset");
    Check(Directory.EnumerateFiles(installed, "*.bin", SearchOption.AllDirectories).Count() == 0, "ignore non-media");
    string second = await RemoteCrateImport.ImportAsync(root.FullName, [links[0]], null, default, http);
    Check(second != installed && File.Exists(video), "no overwrite");
    try
    {
        await RemoteCrateImport.ImportAsync(root.FullName, [links[0], links[2]], null, default, http);
        throw new Exception("expected broken ZIP rejection");
    }
    catch (InvalidDataException) { }
    using var ct = new CancellationTokenSource();
    ct.Cancel();
    try
    {
        await RemoteCrateImport.ImportAsync(root.FullName, [links[0]], null, ct.Token, http);
        throw new Exception("expected cancellation");
    }
    catch (OperationCanceledException) { }
    Check(Directory.GetFileSystemEntries(Path.Combine(root.FullName, "Crates")).Length == 2,
        "failed and canceled batches leave no published or staging files");
    Console.WriteLine("Passed: discovery, direct URL, scoped links, offline extraction, no overwrite, rollback and cancellation.");
}
finally { root.Delete(recursive: true); }

sealed class Server : HttpMessageHandler
{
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
            "/show/show-dj-loops.zip" => new ByteArrayContent(Zip(("DJ Set/loop.webm", "synthetic loop"), ("skip.bin", "other"))),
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
