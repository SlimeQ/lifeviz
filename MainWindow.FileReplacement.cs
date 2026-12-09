using System;
using System.IO;

namespace lifeviz;

public partial class MainWindow
{
    internal bool ReplaceFileSourceFromEditor(Guid sourceId, string path, out string? error)
    {
        var source = FindSource(s => s.Id == sourceId);
        if (source == null)
        {
            error = "The layer no longer exists.";
            return false;
        }

        if (!TryReplaceFileSource(source, path, out error))
        {
            return false;
        }

        ApplySourceVideoAudioState(source);
        ApplySourceDecodeActivation();
        UpdatePrimaryAspectIfNeeded();
        RenderFrame();
        SaveConfig();
        RebuildSourcesMenu();
        return true;
    }

    private bool TryReplaceFileSource(CaptureSource source, string path, out string? error)
    {
        error = null;
        if (source.Type != CaptureSource.SourceType.File ||
            source.FilePath?.StartsWith("youtube:", StringComparison.OrdinalIgnoreCase) == true)
        {
            error = "Select a local file layer to replace its file.";
            return false;
        }

        string fullPath;
        try
        {
            fullPath = Path.GetFullPath(path);
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }

        if (string.Equals(source.FilePath, fullPath, StringComparison.OrdinalIgnoreCase))
        {
            source.SetDisplayName(Path.GetFileName(fullPath));
            return true;
        }

        // Ordinary file layers share sessions by path. An isolated duplicate can
        // use an already referenced file without changing another layer's transport.
        if (source.FileSessionOwner == null && FindSource(s => s.Id != source.Id && s.Type == CaptureSource.SourceType.File &&
            s.FileSessionOwner == null &&
            string.Equals(s.FilePath, fullPath, StringComparison.OrdinalIgnoreCase)) != null)
        {
            error = "That file is already used by another file layer. Choose a different file.";
            return false;
        }

        // Open first: a missing or unsupported replacement must leave the old layer intact.
        if (!_fileCapture.TryGetOrAdd(fullPath, out var info, out error, source.FileSessionOwner))
        {
            return false;
        }

        string? oldPath = source.FilePath;
        source.ReplaceFile(info);
        if (oldPath != null && FindSource(s => s.Id != source.Id &&
            s.Type == CaptureSource.SourceType.File &&
            s.FileSessionOwner == source.FileSessionOwner &&
            string.Equals(s.FilePath, oldPath, StringComparison.OrdinalIgnoreCase)) == null)
        {
            _fileCapture.Remove(oldPath, source.FileSessionOwner);
        }
        return true;
    }
}
