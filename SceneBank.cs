using System.IO;
using System.Text.Json;

namespace lifeviz;

internal sealed class SceneBank
{
    internal const string LaunchOption = "--scene-bank";
    internal const string DisplayOption = "--scene-bank-display";
    internal const string ControlsOption = "--scene-bank-controls";

    internal sealed record Scene(string Path, LayerEditorProjectSettings Settings, IReadOnlyList<LayerEditorSource> Sources)
    {
        internal string Name => GetSceneName(Path);
    }

    private SceneBank(IReadOnlyList<Scene> scenes) => Scenes = scenes;

    internal IReadOnlyList<Scene> Scenes { get; }

    internal static string GetSceneName(string path)
    {
        const string extension = ".lifevizlayers.json";
        string fileName = Path.GetFileName(path);
        return fileName.EndsWith(extension, StringComparison.OrdinalIgnoreCase)
            ? fileName[..^extension.Length]
            : Path.GetFileNameWithoutExtension(fileName);
    }

    internal static IReadOnlyList<string> ReadPaths(string path)
    {
        path = Path.GetFullPath(path);
        string directory = Path.GetDirectoryName(path)!;
        using var document = JsonDocument.Parse(File.ReadAllText(path));
        if (document.RootElement.ValueKind != JsonValueKind.Object ||
            !document.RootElement.TryGetProperty("scenes", out var entries) ||
            entries.ValueKind != JsonValueKind.Array || entries.GetArrayLength() == 0)
        {
            throw new InvalidDataException("A scene bank needs a non-empty 'scenes' list. Use Add Scenes to add scene exports.");
        }

        var paths = new List<string>(entries.GetArrayLength());
        foreach (var entry in entries.EnumerateArray())
        {
            if (entry.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(entry.GetString()))
                throw new InvalidDataException("Each scene bank entry must be a scene file path.");
            paths.Add(Path.GetFullPath(entry.GetString()!, directory));
        }
        return paths;
    }

    internal static void Save(string path, IReadOnlyList<string> scenePaths)
    {
        if (scenePaths.Count == 0)
            throw new InvalidDataException("Add at least one scene before saving the bank.");

        path = Path.GetFullPath(path);
        string directory = Path.GetDirectoryName(path)!;
        if (scenePaths.Any(scene => string.Equals(path, Path.GetFullPath(scene), StringComparison.OrdinalIgnoreCase)))
            throw new InvalidDataException("Choose a different filename. This path is one of the bank's scene exports.");

        string[] relativePaths = scenePaths.Select(scene => Path.GetRelativePath(directory, scene)).ToArray();
        string json = JsonSerializer.Serialize(new { scenes = relativePaths }, new JsonSerializerOptions { WriteIndented = true });
        string temporary = Path.Combine(directory, $".lifeviz-bank-{Guid.NewGuid():N}.tmp");
        try
        {
            File.WriteAllText(temporary, json + Environment.NewLine);
            File.Move(temporary, path, overwrite: true);
        }
        finally
        {
            if (File.Exists(temporary)) File.Delete(temporary);
        }
    }

    internal static SceneBank Load(string path)
    {
        var paths = ReadPaths(path);
        var scenes = new List<Scene>(paths.Count);
        foreach (string scenePath in paths)
        {
            try
            {
                var project = LayerConfigFile.Parse(File.ReadAllText(scenePath));
                scenes.Add(new Scene(scenePath, project.ToEditorProjectSettings(), project.ToEditorSources()));
            }
            catch (Exception ex)
            {
                throw new InvalidDataException($"Could not load scene '{scenePath}'. {ex.Message}", ex);
            }
        }

        return new SceneBank(scenes);
    }
}

internal sealed record SceneBankLaunchOptions(string? DisplayDevice = null, bool ShowControls = false);
