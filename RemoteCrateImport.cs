using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace lifeviz;

// No HTML execution, credentials, redirects, or writes outside the chosen project.
internal static class RemoteCrateImport
{
    private const int MaxArchives = 32;
    private const long MaxIndexBytes = 2L * 1024 * 1024;
    private const long MaxArchiveBytes = 2L * 1024 * 1024 * 1024;
    private const long MaxBatchBytes = 8L * 1024 * 1024 * 1024;
    private const int MaxEntries = 20000;

    private static readonly HttpClient Client = new(new HttpClientHandler
    {
        AllowAutoRedirect = false,
        UseCookies = false
    }) { Timeout = TimeSpan.FromSeconds(30) };

    private static readonly Regex InertMarkup = new(
        """<!--.*?-->|<(script|style|template)\b[^>]*>.*?</\1\s*>""",
        RegexOptions.IgnoreCase | RegexOptions.Singleline, TimeSpan.FromSeconds(2));
    private static readonly Regex Links = new(
        """<a\b(?:[^"'<>]|"[^"]*"|'[^']*')*?\shref\s*=\s*(?:"([^"]*)"|'([^']*)'|([^\s"'=<>`]+))""",
        RegexOptions.IgnoreCase, TimeSpan.FromSeconds(2));
    private static readonly HashSet<string> AllowedExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".webm", ".mp4", ".mov", ".m4v", ".mkv", ".avi", ".wmv", ".mpg", ".mpeg",
        ".png", ".jpg", ".jpeg", ".gif", ".webp", ".bmp", ".milk",
        ".wav", ".mp3", ".flac", ".ogg", ".m4a", ".txt", ".md"
    };
    private static readonly Regex Reserved = new(
        @"^(CON|PRN|AUX|NUL|CONIN\$|CONOUT\$|COM[0-9¹²³]|LPT[0-9¹²³])$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    internal static Uri ParseAddress(string input)
    {
        if (!Uri.TryCreate(input.Trim(), UriKind.Absolute, out var address)
            || !IsWebAddress(address))
            throw new InvalidDataException("Enter an absolute HTTP or HTTPS URL without a username or password.");
        var builder = new UriBuilder(address) { Fragment = "" };
        if (!IsZip(address) && !address.AbsolutePath.EndsWith('/')
            && !Path.HasExtension(address.AbsolutePath))
            builder.Path += "/";
        return builder.Uri;
    }

    private static bool IsWebAddress(Uri uri) =>
        uri.IsAbsoluteUri && (uri.Scheme is "http" or "https")
        && uri.Host.Length != 0 && uri.UserInfo.Length == 0;

    private static bool IsZip(Uri uri) => uri.AbsolutePath.EndsWith(".zip", StringComparison.OrdinalIgnoreCase);

    internal static async Task<IReadOnlyList<Uri>> DiscoverAsync(Uri address, CancellationToken ct,
        HttpClient? client = null)
    {
        if (!IsWebAddress(address))
            throw new InvalidDataException("Use a valid HTTP or HTTPS crate URL.");
        if (IsZip(address))
            return [address];

        using var index = new MemoryStream();
        await DownloadAsync(client ?? Client, address, index, MaxIndexBytes, ct);
        return ReadLinks(address, Encoding.UTF8.GetString(index.ToArray()));
    }

    internal static bool IsArchiveForSource(Uri source, Uri archive) =>
        IsWebAddress(archive) && IsZip(archive) &&
        (IsZip(source) ? ArchiveIdentity(archive) == ArchiveIdentity(source) :
            archive.Scheme == source.Scheme && archive.Port == source.Port &&
            StringComparer.OrdinalIgnoreCase.Equals(archive.IdnHost, source.IdnHost) &&
            archive.AbsolutePath.StartsWith(new Uri(source, ".").AbsolutePath, StringComparison.Ordinal));

    internal static IReadOnlyList<Uri> ReadLinks(Uri page, string html)
    {
        var result = new List<Uri>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (Match match in Links.Matches(InertMarkup.Replace(html, "")))
        {
            string href = WebUtility.HtmlDecode(match.Groups.Cast<Group>().Skip(1)
                .First(g => g.Success).Value.Trim());
            if (!Uri.TryCreate(page, href, out Uri? url) || !IsArchiveForSource(page, url)) continue;
            url = new UriBuilder(url) { Fragment = "" }.Uri;
            if (!seen.Add(ArchiveIdentity(url))) continue;
            result.Add(url);
            if (result.Count > MaxArchives)
                throw new InvalidDataException("The page links more than 32 ZIPs. Import a smaller page or a ZIP URL directly.");
        }
        return result;
    }

    internal sealed record PullResult(string Folder, int Changed, IReadOnlyList<string> Skipped);

    internal static async Task<PullResult> PullAsync(string libraryFolder, IReadOnlyList<Uri> archives,
        IProgress<string>? progress, CancellationToken ct, HttpClient? client = null,
        Func<IReadOnlySet<string>, Action, Task>? refreshMedia = null)
    {
        if (archives.Count is < 1 or > MaxArchives || archives.Any(u => !IsWebAddress(u) || !IsZip(u)))
            throw new InvalidDataException("Select one or more ZIPs from the crate page.");
        string[] keys = archives.Select(ArchiveFolderName).ToArray();
        if (keys.Distinct(StringComparer.OrdinalIgnoreCase).Count() != archives.Count)
            throw new InvalidDataException("Select only one URL for each crate.");

        ct.ThrowIfCancellationRequested();
        string library = Path.GetFullPath(libraryFolder);
        if (!Directory.Exists(library)) throw new DirectoryNotFoundException("Choose an existing media library folder.");
        RejectReparsePoint(library);
        string crates = Path.Combine(library, "Crates");
        RejectReparsePoint(crates);
        Directory.CreateDirectory(crates);
        string lockPath = Path.Combine(crates, ".lifeviz-crate-sync.lock");
        RejectReparsePoint(lockPath);
        using var syncLock = new FileStream(lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        string stage = Directory.CreateDirectory(Path.Combine(crates, ".pull-" + Guid.NewGuid().ToString("N"))).FullName;
        long remainingExtracted = MaxBatchBytes;
        long remainingCompressed = MaxBatchBytes;
        int remainingEntries = MaxEntries;
        int files = 0;
        try
        {
            for (int i = 0; i < archives.Count; i++)
            {
                ct.ThrowIfCancellationRequested();
                string original = ArchiveDisplayName(archives[i]);
                string target = Path.Combine(stage, keys[i]);
                string scratch = Path.Combine(stage, "download.tmp");
                progress?.Report($"Downloading {i + 1} of {archives.Count}: {original}");
                await using (var stream = new FileStream(scratch, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, true))
                    remainingCompressed -= await DownloadAsync(client ?? Client, archives[i], stream,
                        Math.Min(remainingCompressed, MaxArchiveBytes), ct);

                progress?.Report($"Unpacking {i + 1} of {archives.Count}: {original}");
                using (var zip = ZipFile.OpenRead(scratch))
                {
                    remainingEntries -= zip.Entries.Count;
                    if (remainingEntries < 0)
                        throw new InvalidDataException("The selected ZIPs contain too many files.");
                    var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    foreach (var entry in zip.Entries)
                    {
                        ct.ThrowIfCancellationRequested();
                        if (entry.FullName.EndsWith('/')) continue;
                        string relative = ValidateFileName(entry.FullName);
                        if (!AllowedExtensions.Contains(Path.GetExtension(relative))) continue;
                        int kind = (entry.ExternalAttributes >> 16) & 0xf000;
                        if ((kind != 0 && kind != 0x8000) || (entry.ExternalAttributes & 0x400) != 0)
                            throw new InvalidDataException("The ZIP contains a special file instead of ordinary media.");
                        if (!names.Add(relative))
                            throw new InvalidDataException("The ZIP contains duplicate file names.");
                        if (entry.Length > remainingExtracted)
                            throw new InvalidDataException("The extracted crates would exceed the 8 GiB import limit.");

                        string output = Path.GetFullPath(Path.Combine(target, relative));
                        if (!output.StartsWith(target + Path.DirectorySeparatorChar, StringComparison.Ordinal))
                            throw new InvalidDataException("A ZIP entry is outside its crate folder.");
                        Directory.CreateDirectory(Path.GetDirectoryName(output)!);
                        using var input = entry.Open();
                        await using var file = new FileStream(output, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, true);
                        long written = await CopyBoundedAsync(input, file, entry.Length, ct);
                        if (written != entry.Length)
                            throw new InvalidDataException("A file in the ZIP is incomplete.");
                        remainingExtracted -= written;
                        if (Path.GetExtension(output).ToLowerInvariant() is not (".txt" or ".md")) files++;
                    }
                }
                File.Delete(scratch);
            }

            if (files == 0) throw new InvalidDataException("No supported media or MilkDrop presets were found.");
            ct.ThrowIfCancellationRequested();
            // All selected archives are staged before the first publish. Each file replacement
            // is a same-volume rename; active decoders can hold files open on Windows.
            progress?.Report("Updating library files…");
            var updates = new List<(string File, string Local, string Display)>();
            foreach (string key in keys)
            {
                string extracted = Path.Combine(stage, key);
                if (!Directory.Exists(extracted)) continue;
                foreach (string file in Directory.EnumerateFiles(extracted, "*", SearchOption.AllDirectories))
                {
                    ct.ThrowIfCancellationRequested();
                    string relative = Path.GetRelativePath(stage, file);
                    string local = Path.Combine(crates, relative);
                    VerifyLibraryDestination(crates, relative);
                    updates.Add((file, local, relative));
                }
            }

            ct.ThrowIfCancellationRequested();
            var changed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var locked = new List<(string File, string Local, string Display)>();
            var skipped = new List<string>();
            foreach (var item in updates)
            {
                try
                {
                    // Check before hashing and again at publication. Do not follow library links.
                    VerifyLibraryDestination(crates, item.Display);
                    if (!File.Exists(item.Local) || !FilesMatch(item.File, item.Local))
                        Publish(item, allowRetry: refreshMedia != null);
                }
                catch (IOException) { skipped.Add(item.Display); }
                catch (UnauthorizedAccessException) { skipped.Add(item.Display); }
            }

            if (refreshMedia != null && (changed.Count > 0 || locked.Count > 0))
            {
                var affected = new HashSet<string>(changed, StringComparer.OrdinalIgnoreCase);
                affected.UnionWith(locked.Select(item => item.Local));
                await refreshMedia(affected, () =>
                {
                    foreach (var item in locked)
                        Publish(item, allowRetry: false);
                }).ConfigureAwait(false);
            }

            return new PullResult(crates, changed.Count, skipped);

            void Publish((string File, string Local, string Display) item, bool allowRetry)
            {
                try
                {
                    VerifyLibraryDestination(crates, item.Display);
                    Directory.CreateDirectory(Path.GetDirectoryName(item.Local)!);
                    if (File.Exists(item.Local))
                        File.Replace(item.File, item.Local, destinationBackupFileName: null);
                    else
                        File.Move(item.File, item.Local);
                    changed.Add(item.Local);
                }
                catch (IOException ex) when (allowRetry && OperatingSystem.IsWindows() &&
                                             (ex.HResult & 0xffff) is 32 or 33)
                {
                    locked.Add(item);
                }
                catch (IOException) { skipped.Add(item.Display); }
                catch (UnauthorizedAccessException) { skipped.Add(item.Display); }
            }
        }
        finally
        {
            try { if (Directory.Exists(stage)) Directory.Delete(stage, recursive: true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    // Cache-busting or signed query parameters change how a crate is fetched, not its library location.
    private static string ArchiveIdentity(Uri uri) => uri.GetLeftPart(UriPartial.Path);

    internal static string ArchiveFolderName(Uri uri)
    {
        string label = string.Concat(Path.GetFileNameWithoutExtension(ArchiveDisplayName(uri)).Take(72)
            .Select(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' ? c : '-')).Trim('-');
        string hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(ArchiveIdentity(uri))))[..16].ToLowerInvariant();
        return $"{(label.Length == 0 ? "crate" : label)}-{hash}";
    }

    private static void VerifyLibraryDestination(string root, string relative)
    {
        string current = root;
        string[] parts = relative.Split(Path.DirectorySeparatorChar);
        foreach (string part in parts)
        {
            current = Path.Combine(current, part);
            RejectReparsePoint(current);
        }
    }

    private static void RejectReparsePoint(string path)
    {
        try
        {
            if (File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint))
                throw new IOException("A library location is a junction or symbolic link.");
        }
        catch (FileNotFoundException) { }
        catch (DirectoryNotFoundException) { }
    }

    private static bool FilesMatch(string incoming, string existing)
    {
        if (new FileInfo(incoming).Length != new FileInfo(existing).Length) return false;
        using var first = File.OpenRead(incoming);
        using var second = new FileStream(existing, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        return SHA256.HashData(first).AsSpan().SequenceEqual(SHA256.HashData(second));
    }

    internal static string ArchiveDisplayName(Uri address) =>
        Uri.UnescapeDataString(address.AbsolutePath.Split('/')[^1]);

    internal static string ValidateFileName(string fullName)
    {
        string[] parts = fullName.Split('/');
        if (fullName.Length > 360 || parts.Any(part => part.Length == 0 || part.Length > 150
            || part is "." or ".." || part.EndsWith('.') || part.EndsWith(' ')
            || part.Any(c => char.IsControl(c) || "<>:\"\\|?*".Contains(c))
            || Reserved.IsMatch(part.Split('.')[0].TrimEnd())))
            throw new InvalidDataException("The ZIP contains an invalid file name.");
        return Path.Combine(parts);
    }

    private static async Task<long> DownloadAsync(HttpClient client, Uri uri, Stream destination,
        long limit, CancellationToken ct)
    {
        // ResponseHeadersRead only covers the headers with HttpClient.Timeout.
        // Cancel a stalled body without setting an arbitrary total download time.
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromSeconds(30));
        try
        {
            using var response = await client.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, deadline.Token);
            response.EnsureSuccessStatusCode();
            long? length = response.Content.Headers.ContentLength;
            if (length > limit) throw new InvalidDataException("The crate or index exceeds the download limit.");
            using var stream = await response.Content.ReadAsStreamAsync(deadline.Token);
            long copied = await CopyBoundedAsync(stream, destination, limit, deadline.Token,
                () => deadline.CancelAfter(TimeSpan.FromSeconds(30)));
            if (length is long expected && copied != expected)
                throw new InvalidDataException("The download ended before the server’s advertised size.");
            return copied;
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new IOException("The crate server did not respond in time.");
        }
    }

    private static async Task<long> CopyBoundedAsync(Stream source, Stream destination,
        long limit, CancellationToken ct, Action? onRead = null)
    {
        byte[] buffer = new byte[81920];
        long total = 0;
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            int read = await source.ReadAsync(buffer.AsMemory(), ct);
            if (read == 0) return total;
            if (read > limit - total) throw new InvalidDataException("A download or extracted file exceeded its size limit.");
            onRead?.Invoke();
            await destination.WriteAsync(buffer.AsMemory(0, read), ct);
            total += read;
        }
    }
}
