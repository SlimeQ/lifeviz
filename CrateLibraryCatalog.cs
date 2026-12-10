using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace lifeviz;

internal sealed record CrateHost(Guid Id, string Name, string Url, string[]? Archives)
{
    internal string Address => RemoteCrateImport.ParseAddress(Url).GetLeftPart(UriPartial.Path);

    internal IEnumerable<Uri> CachedArchives()
    {
        var source = RemoteCrateImport.ParseAddress(Url);
        return (Archives ?? []).Select(text => Uri.TryCreate(text, UriKind.Absolute, out var uri) ? uri : null)
            .OfType<Uri>().Where(uri => RemoteCrateImport.IsArchiveForSource(source, uri));
    }
}

internal sealed class CrateLibraryCatalog
{
    public string? Folder { get; set; }
    public Guid? SelectedHost { get; set; }
    public List<CrateHost> Hosts { get; set; } = [];

    internal static CrateLibraryCatalog Load(string path)
    {
        try
        {
            if (!File.Exists(path)) return new();
            using var document = JsonDocument.Parse(File.ReadAllText(path));
            if (document.RootElement.ValueKind != JsonValueKind.Object) return new();
            var catalog = document.RootElement.Deserialize<CrateLibraryCatalog>() ?? new();
            catalog.Hosts = (catalog.Hosts ?? []).OfType<CrateHost>().Where(host => IsAddress(host.Url))
                .DistinctBy(host => host.Address, StringComparer.Ordinal).ToList();
            if (catalog.Hosts.Count == 0 && !document.RootElement.TryGetProperty(nameof(Hosts), out _) &&
                document.RootElement.TryGetProperty("Url", out var legacy) &&
                legacy.ValueKind == JsonValueKind.String && IsAddress(legacy.GetString()))
            {
                var address = RemoteCrateImport.ParseAddress(legacy.GetString()!);
                var host = catalog.SaveHost(null, "", address);
                catalog.SelectedHost = host.Id;
            }

            if (!catalog.Hosts.Any(host => host.Id == catalog.SelectedHost))
                catalog.SelectedHost = catalog.Hosts.FirstOrDefault()?.Id;
            return catalog;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return new();
        }

        static bool IsAddress(string? input)
        {
            if (string.IsNullOrWhiteSpace(input)) return false;
            try { RemoteCrateImport.ParseAddress(input); return true; }
            catch (InvalidDataException) { return false; }
        }
    }

    internal CrateHost SaveHost(CrateHost? existing, string name, Uri source)
    {
        string address = source.GetLeftPart(UriPartial.Path);
        if (Hosts.Any(host => host.Id != existing?.Id && host.Address == address))
            throw new InvalidDataException("This address is already in your hosts.");

        var saved = new CrateHost(existing?.Id ?? Guid.NewGuid(), string.IsNullOrWhiteSpace(name) ? source.Authority : name.Trim(),
            address, existing?.Address == address ? existing.Archives : null);
        if (existing == null) Hosts.Add(saved);
        else Hosts[Hosts.FindIndex(host => host.Id == saved.Id)] = saved;
        return saved;
    }

    internal CrateHost RecordDiscovery(CrateHost host, IReadOnlyList<Uri> archives)
    {
        var saved = host with
        {
            Archives = archives.Select(uri => uri.GetLeftPart(UriPartial.Path)).Distinct(StringComparer.Ordinal).ToArray()
        };
        Hosts[Hosts.FindIndex(entry => entry.Id == saved.Id)] = saved;
        return saved;
    }

    internal void Save(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temporary, JsonSerializer.Serialize(this));
            File.Move(temporary, path, overwrite: true);
        }
        finally
        {
            try { File.Delete(temporary); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }
}
