using System;
using System.Globalization;

namespace lifeviz;

internal readonly record struct LayerGroupCanvas
{
    public const int MaxDimension = 4096;

    private LayerGroupCanvas(int width, int height, bool fixedResolution)
    {
        Width = width;
        Height = height;
        FixedResolution = fixedResolution;
    }

    public int Width { get; }
    public int Height { get; }
    public bool FixedResolution { get; }
    public bool IsAuto => Width == 0;
    public double AspectRatio => Width / (double)Height;

    public static LayerGroupCanvas FromLegacyAspectRatio(double ratio)
    {
        if (!double.IsFinite(ratio) || ratio <= 0 || ratio > 1000) ratio = 16.0 / 9;

        // Prefer the original small ratio when the old lock stored a decimal.
        for (int height = 1; height <= 2160; height++)
        {
            int width = (int)Math.Round(ratio * height);
            if (width > 0 && Math.Abs(width / (double)height - ratio) < 1e-9)
                return new LayerGroupCanvas(width, height, fixedResolution: false);
        }

        const int denominator = 100000;
        return new LayerGroupCanvas(Math.Max(1, (int)Math.Round(ratio * denominator)), denominator, fixedResolution: false);
    }

    public static LayerGroupCanvas ParseOrAuto(string? value) =>
        TryParse(value, out var canvas) ? canvas : default;

    public static bool TryParse(string? value, out LayerGroupCanvas canvas)
    {
        canvas = default;
        if (string.IsNullOrWhiteSpace(value) || string.Equals(value.Trim(), "Auto", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        string normalized = value.Replace('×', 'x').Replace('X', 'x');
        bool fixedResolution = normalized.Contains('x');
        var parts = normalized.Split(fixedResolution ? 'x' : ':', StringSplitOptions.TrimEntries);
        if (parts.Length != 2 ||
            !int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out int width) ||
            !int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out int height) ||
            width <= 0 || height <= 0 ||
            (fixedResolution && (width > MaxDimension || height > MaxDimension)))
        {
            return false;
        }

        double ratio = width / (double)height;
        if (ratio < 1.0 / 32 || ratio > 32)
        {
            return false;
        }

        canvas = new LayerGroupCanvas(width, height, fixedResolution);
        return true;
    }

    public override string ToString() => IsAuto
        ? "Auto"
        : FormattableString.Invariant($"{Width}{(FixedResolution ? '×' : ':')}{Height}");
}
