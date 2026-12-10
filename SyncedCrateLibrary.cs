using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace lifeviz;

internal sealed record CratePlaylistEdits(string[] Order, string[] Omitted)
{
    internal CratePlaylistEdits Copy() => new((Order ?? []).ToArray(), (Omitted ?? []).ToArray());
}

internal sealed class CratePlaylistEntry(string path, string relativePath, bool enabled)
{
    public string Path { get; } = path;
    public string RelativePath { get; } = relativePath;
    public bool Enabled { get; set; } = enabled;
}

internal sealed class SyncedCrateLibrary(string settingsPath)
{
    internal sealed record Options(bool Follow, string[] Omitted);
    internal sealed record SyncedCrate(string Folder, string Label);
    private static readonly StringComparer PathComparer = StringComparer.OrdinalIgnoreCase;
    private readonly Dictionary<string, string[]> _clips = new(PathComparer);
    private readonly Dictionary<string, string[]> _presets = new(PathComparer);
    private Dictionary<string, Options>? _options;

    internal Options GetOptions(string folder) =>
        GetAllOptions().TryGetValue(folder, out var options) ? options : new(false, []);

    internal void SaveOptions(string folder, Options options)
    {
        // Write a fresh copy atomically so an interrupted write leaves existing omissions usable.
        var next = new Dictionary<string, Options>(ReadOptions(), PathComparer)
        {
            [folder] = options
        };
        Directory.CreateDirectory(Path.GetDirectoryName(settingsPath)!);
        string temporary = settingsPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temporary, JsonSerializer.Serialize(next));
            File.Move(temporary, settingsPath, overwrite: true);
            _options = next;
        }
        finally
        {
            try { File.Delete(temporary); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    private Dictionary<string, Options> GetAllOptions() => _options ??= ReadOptions();

    private Dictionary<string, Options> ReadOptions()
    {
        try
        {
            if (File.Exists(settingsPath))
            {
                var saved = JsonSerializer.Deserialize<Dictionary<string, Options>>(File.ReadAllText(settingsPath));
                if (saved != null) return new Dictionary<string, Options>(saved, PathComparer);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or ArgumentException)
        {
            Logger.Warn($"Could not read AutoClip crate options: {ex.Message}");
        }
        return new Dictionary<string, Options>(PathComparer);
    }

    internal void Invalidate(string folder)
    {
        _clips.Remove(folder);
        _presets.Remove(folder);
    }

    internal IReadOnlyList<string> GetClips(string folder) => GetFiles(folder, presets: false);

    private IReadOnlyList<string> GetFiles(string folder, bool presets)
    {
        var cache = presets ? _presets : _clips;
        if (cache.TryGetValue(folder, out var cached)) return cached;

        try
        {
            if (!Directory.Exists(folder) ||
                (File.GetAttributes(folder) & FileAttributes.ReparsePoint) != 0)
                return [];

            var enumeration = new EnumerationOptions
            {
                RecurseSubdirectories = true,
                IgnoreInaccessible = true,
                AttributesToSkip = FileAttributes.ReparsePoint
            };
            string[] found = Directory.EnumerateFiles(folder, "*", enumeration)
                .Where(path => presets ? path.EndsWith(".milk", StringComparison.OrdinalIgnoreCase) : FileCaptureService.IsVideoPath(path))
                .OrderBy(path => path, PathComparer)
                .ToArray();
            cache[folder] = found;
            return found;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Logger.Warn($"Could not list crate media in '{folder}': {ex.Message}");
            return [];
        }
    }

    internal static IReadOnlyList<SyncedCrate> ListSyncedCrates(string? libraryFolder)
    {
        if (string.IsNullOrWhiteSpace(libraryFolder) || !Path.IsPathFullyQualified(libraryFolder)) return [];
        var root = Path.Combine(libraryFolder, "Crates");
        try
        {
            if (!Directory.Exists(root) || (File.GetAttributes(root) & FileAttributes.ReparsePoint) != 0) return [];
            var folders = Directory.EnumerateDirectories(root, "*", new EnumerationOptions
            {
                IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint
            }).Where(IsSyncedCrateFolder);
            return folders.GroupBy(GetCrateLabel, PathComparer)
                .SelectMany(group => group.Select(folder => new SyncedCrate(folder, group.Count() == 1
                    ? group.Key
                    : $"{group.Key} ({Path.GetFileName(folder)[^16..^10]})")))
                .OrderBy(crate => crate.Label, PathComparer).ToArray();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Logger.Warn($"Could not list synced crates in '{root}': {ex.Message}");
            return [];
        }
    }

    internal static string GetCrateLabel(string folder) =>
        IsSyncedCrateFolder(folder) ? Path.GetFileName(folder)[..^17] : Path.GetFileName(folder);

    private static bool IsSyncedCrateFolder(string folder)
    {
        string name = Path.GetFileName(folder);
        return Path.IsPathFullyQualified(folder) && name.Length > 17 && name[^17] == '-' &&
            name[^16..].All(Uri.IsHexDigit) &&
            PathComparer.Equals(Path.GetFileName(Path.GetDirectoryName(folder)), "Crates");
    }

    internal IReadOnlyList<CratePlaylistEntry> GetPlaylist(string folder, bool presets,
        CratePlaylistEdits? edits, IReadOnlyList<string> previous)
    {
        if (!IsSyncedCrateFolder(folder)) return [];

        var sharedOmissions = presets ? new HashSet<string>(PathComparer)
            : (GetOptions(folder).Omitted ?? []).ToHashSet(PathComparer);
        var localOmissions = (edits?.Omitted ?? []).ToHashSet(PathComparer);
        var available = new Dictionary<string, string>(PathComparer);
        foreach (string path in GetFiles(folder, presets))
        {
            string relative = Path.GetRelativePath(folder, path);
            if (!sharedOmissions.Contains(relative)) available.TryAdd(relative, path);
        }

        var result = new List<CratePlaylistEntry>(available.Count);
        var order = (edits?.Order ?? []).Concat(previous.Select(path => Path.GetRelativePath(folder, path)))
            .Concat(available.Keys).Distinct(PathComparer);
        foreach (string relative in order)
            if (available.TryGetValue(relative, out string? path))
                result.Add(new CratePlaylistEntry(path, Path.GetRelativePath(folder, path), !localOmissions.Contains(relative)));

        return result;
    }

    internal IReadOnlyList<string> ResolveCrate(string folder, IReadOnlyList<string> previous,
        CratePlaylistEdits? edits = null, bool presets = false) =>
        GetPlaylist(folder, presets, edits, previous).Where(entry => entry.Enabled).Select(entry => entry.Path).ToArray();

    internal IReadOnlyList<string> Resolve(
        IReadOnlyList<string> authored, IReadOnlyList<string> previous)
    {
        if (authored.Count == 0) return authored;

        var omitted = new HashSet<string>(PathComparer);
        var candidates = new List<string>();
        foreach (var (folder, options) in GetAllOptions())
        {
            if (options?.Follow != true ||
                !authored.Any(path => path.StartsWith(folder + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)))
                continue;

            foreach (string relative in options.Omitted ?? [])
                omitted.Add(Path.Join(folder, relative));
            candidates.AddRange(GetClips(folder));
        }

        if (omitted.Count == 0 && candidates.Count == 0) return authored;

        var result = new List<string>();
        var seen = new HashSet<string>(omitted, PathComparer);
        Append(authored);

        // Keep the order of clips already admitted on an earlier pull. New entries
        // join the end of the running list in the crate's path order.
        var available = new HashSet<string>(candidates, PathComparer);
        Append(previous.Where(available.Contains));
        Append(candidates);
        return result;

        void Append(IEnumerable<string> paths)
        {
            foreach (string path in paths)
                if (seen.Add(path)) result.Add(path);
        }
    }
}
