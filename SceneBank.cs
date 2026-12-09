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
        internal string Name
        {
            get
            {
                const string extension = ".lifevizlayers.json";
                string fileName = System.IO.Path.GetFileName(Path);
                return fileName.EndsWith(extension, StringComparison.OrdinalIgnoreCase)
                    ? fileName[..^extension.Length]
                    : System.IO.Path.GetFileNameWithoutExtension(fileName);
            }
        }
    }

    private SceneBank(IReadOnlyList<Scene> scenes) => Scenes = scenes;

    internal IReadOnlyList<Scene> Scenes { get; }

    internal static SceneBank Load(string path)
    {
        path = Path.GetFullPath(path);
        string directory = Path.GetDirectoryName(path)!;
        using var document = JsonDocument.Parse(File.ReadAllText(path));
        if (document.RootElement.ValueKind != JsonValueKind.Object ||
            !document.RootElement.TryGetProperty("scenes", out var entries) ||
            entries.ValueKind != JsonValueKind.Array || entries.GetArrayLength() == 0)
        {
            throw new InvalidDataException("The scene bank must contain a non-empty 'scenes' array of scene file paths.");
        }

        var scenes = new List<Scene>(entries.GetArrayLength());
        foreach (var entry in entries.EnumerateArray())
        {
            if (entry.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(entry.GetString()))
                throw new InvalidDataException("Each scene bank entry must be a scene file path.");

            string scenePath = Path.GetFullPath(entry.GetString()!, directory);
            try
            {
                var project = LayerConfigFile.Parse(File.ReadAllText(scenePath));
                scenes.Add(new Scene(scenePath, project.ToEditorProjectSettings(), project.ToEditorSources()));
            }
            catch (Exception ex)
            {
                throw new InvalidDataException($"Could not load scene '{scenePath}'.", ex);
            }
        }

        return new SceneBank(scenes);
    }
}

internal sealed record SceneBankLaunchOptions(string? DisplayDevice = null, bool ShowControls = false);
