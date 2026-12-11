using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace lifeviz;

public partial class MainWindow
{
    private sealed class CpuSourceCompositor
    {
        private readonly MainWindow _owner;

        public CpuSourceCompositor(MainWindow owner)
        {
            _owner = owner;
        }

        public CompositeFrame? BuildCompositeFrame(List<CaptureSource> sources, ref byte[]? downscaledBuffer, bool useEngineDimensions, double animationTime, bool preserveGroupCoverage = false, LayerGroupCanvas groupCanvas = default)
        {
            if (sources.Count == 0)
            {
                return null;
            }

            if (!_owner.TryGetDownscaledDimensions(sources, useEngineDimensions, out int downscaledWidth, out int downscaledHeight, groupCanvas))
            {
                return null;
            }

            int downscaledLength = downscaledWidth * downscaledHeight * 4;
            if (downscaledBuffer == null || downscaledBuffer.Length != downscaledLength)
            {
                downscaledBuffer = new byte[downscaledLength];
            }

            bool wroteDownscaled = false;
            bool primedDownscaled = false;

            foreach (var source in sources)
            {
                if (!source.IsEnabledInScene)
                {
                    continue;
                }

                var frame = source.LastFrame;
                if (frame == null)
                {
                    continue;
                }

                if (source.Type == CaptureSource.SourceType.Window && source.Window != null)
                {
                    source.Window = source.Window.WithDimensions(frame.SourceWidth, frame.SourceHeight);
                }

                var downscaledTransform = _owner.BuildAnimationTransform(source, downscaledWidth, downscaledHeight, animationTime);
                double animationOpacity = _owner.BuildAnimationOpacity(source, animationTime);
                double effectiveOpacity = Math.Clamp(source.Opacity * animationOpacity, 0.0, 1.0);
                var compositeSettings = MainWindow.ResolveSourceCompositeSettings(source, preserveGroupCoverage);
                var keying = compositeSettings.Keying;

                if (!primedDownscaled)
                {
                    if (compositeSettings.BlendMode == BlendMode.Multiply)
                        Array.Clear(downscaledBuffer);
                    else
                        CopyIntoBuffer(
                                downscaledBuffer,
                                downscaledWidth,
                                downscaledHeight,
                                frame.Downscaled,
                                frame.DownscaledWidth,
                                frame.DownscaledHeight,
                                effectiveOpacity,
                                source.Mirror && source.Type == CaptureSource.SourceType.Webcam,
                                source.FitMode,
                                downscaledTransform,
                                keying);
                    primedDownscaled = true;
                    wroteDownscaled = true;
                }
                else
                {
                    CompositeIntoBuffer(
                        downscaledBuffer,
                        downscaledWidth,
                        downscaledHeight,
                        frame.Downscaled,
                        frame.DownscaledWidth,
                        frame.DownscaledHeight,
                        compositeSettings.BlendMode,
                        effectiveOpacity,
                        source.Mirror && source.Type == CaptureSource.SourceType.Webcam,
                        source.FitMode,
                        downscaledTransform,
                        keying);
                    wroteDownscaled = true;
                }
            }

            if (!wroteDownscaled)
            {
                return null;
            }

            return new CompositeFrame(downscaledBuffer, downscaledWidth, downscaledHeight);
        }

        internal void CompositeSourceFrameIntoBuffer(
            byte[] destination,
            int destWidth,
            int destHeight,
            SourceFrame frame,
            CaptureSource source,
            double animationTime,
            bool firstLayer,
            bool preserveGroupCoverage = false)
        {
            if (destination.Length < destWidth * destHeight * 4)
            {
                return;
            }

            var transform = _owner.BuildAnimationTransform(source, destWidth, destHeight, animationTime);
            double animationOpacity = _owner.BuildAnimationOpacity(source, animationTime);
            double effectiveOpacity = Math.Clamp(source.Opacity * animationOpacity, 0.0, 1.0);
            var compositeSettings = MainWindow.ResolveSourceCompositeSettings(source, preserveGroupCoverage);
            var keying = compositeSettings.Keying;

            if (firstLayer)
            {
                if (compositeSettings.BlendMode == BlendMode.Multiply)
                    Array.Clear(destination, 0, destWidth * destHeight * 4);
                else
                    CopyIntoBuffer(
                    destination,
                    destWidth,
                    destHeight,
                    frame.Downscaled,
                    frame.DownscaledWidth,
                    frame.DownscaledHeight,
                    effectiveOpacity,
                    source.Mirror && source.Type == CaptureSource.SourceType.Webcam,
                    source.FitMode,
                    transform,
                    keying);
                return;
            }

            CompositeIntoBuffer(
                destination,
                destWidth,
                destHeight,
                frame.Downscaled,
                frame.DownscaledWidth,
                frame.DownscaledHeight,
                compositeSettings.BlendMode,
                effectiveOpacity,
                source.Mirror && source.Type == CaptureSource.SourceType.Webcam,
                source.FitMode,
                transform,
                keying);
        }

        private static double ComputeKeyAlpha(byte sb, byte sg, byte sr, in KeyingSettings keying)
        {
            if (!keying.Enabled)
            {
                return 1.0;
            }

            int dr = sr - keying.R;
            int dg = sg - keying.G;
            int db = sb - keying.B;
            double distance = Math.Sqrt((dr * dr) + (dg * dg) + (db * db)) / MaxColorDistance;
            double range = Math.Clamp(keying.Tolerance, 0.0, 1.0);
            if (range <= 0.0)
            {
                return distance <= 0.0 ? 0.0 : 1.0;
            }

            // A linear 0..max-RGB radius makes high UI ranges swallow distant dark
            // colors (for example black when keying bright green). Curve the range
            // so users still get a broad compressed-video key without crossing the
            // green-to-black distance, even at the slider maximum.
            double effectiveTolerance = 0.01 + (0.50 * range * range);
            double featherStart = effectiveTolerance * 0.82;
            if (distance <= featherStart)
            {
                return 0.0;
            }
            if (distance >= effectiveTolerance)
            {
                return 1.0;
            }

            double edge = (distance - featherStart) / Math.Max(0.000001, effectiveTolerance - featherStart);
            return edge * edge * (3.0 - (2.0 * edge));
        }

        internal static bool RunChromaKeyMathSmoke()
        {
            var keying = new KeyingSettings(enabled: true, useAlpha: false, r: 0x0C, g: 0xED, b: 0x07, tolerance: 0.70);
            double keyedGreen = ComputeKeyAlpha(0x07, 0xED, 0x0C, keying);
            double nearGreen = ComputeKeyAlpha(0x20, 0xD8, 0x20, keying);
            double black = ComputeKeyAlpha(0x00, 0x00, 0x00, keying);
            double keyedBlue = ComputeKeyAlpha(
                sb: 0xFF,
                sg: 0x00,
                sr: 0x00,
                keying: new KeyingSettings(enabled: true, useAlpha: false, r: 0x00, g: 0x00, b: 0xFF, tolerance: 0.0));
            double keyedRed = ComputeKeyAlpha(
                sb: 0x00,
                sg: 0x00,
                sr: 0xFF,
                keying: new KeyingSettings(enabled: true, useAlpha: false, r: 0xFF, g: 0x00, b: 0x00, tolerance: 0.0));
            bool ok = keyedGreen < 0.0001 && nearGreen < 0.0001 && black > 0.9999 &&
                      keyedBlue < 0.0001 && keyedRed < 0.0001;
            Logger.Info($"Chroma-key math smoke: green={keyedGreen:0.###}, nearGreen={nearGreen:0.###}, " +
                        $"blue={keyedBlue:0.###}, red={keyedRed:0.###}, black={black:0.###}, ok={ok}.");
            return ok;
        }

        private static void CopyIntoBuffer(byte[] destination, int destWidth, int destHeight, byte[] source, int sourceWidth, int sourceHeight,
            double opacity, bool mirror, FitMode fitMode, Transform2D transform, in KeyingSettings keying)
        {
            opacity = Math.Clamp(opacity, 0.0, 1.0);
            int destStride = destWidth * 4;
            int sourceStride = sourceWidth * 4;
            var keyingLocal = keying;

            if (destWidth == sourceWidth && destHeight == sourceHeight && transform.IsIdentity)
            {
                Parallel.For(0, destHeight, row =>
                {
                    int destRowOffset = row * destStride;
                    int srcRowOffset = row * sourceStride;
                    for (int col = 0; col < destWidth; col++)
                    {
                        int destIndex = destRowOffset + (col * 4);
                        int sampleX = mirror ? (sourceWidth - 1 - col) : col;
                        int srcIndex = srcRowOffset + (sampleX * 4);
                        byte sb = source[srcIndex];
                        byte sg = source[srcIndex + 1];
                        byte sr = source[srcIndex + 2];
                        byte sa = source[srcIndex + 3];

                        if (keyingLocal.OpaqueInput) sa = 255;
                        UnpremultiplyGroupColor(ref sb, ref sg, ref sr, sa, keyingLocal);
                        double keyAlpha = ComputeKeyAlpha(sb, sg, sr, keyingLocal);
                        double alpha = keyingLocal.UseAlpha ? (sa / 255.0) : 1.0;
                        double effectiveOpacity = opacity * keyAlpha * alpha;
                        destination[destIndex] = ClampToByte((int)(sb * effectiveOpacity));
                        destination[destIndex + 1] = ClampToByte((int)(sg * effectiveOpacity));
                        destination[destIndex + 2] = ClampToByte((int)(sr * effectiveOpacity));
                        destination[destIndex + 3] = keyingLocal.UseAlpha ? ClampToByte((int)Math.Round(effectiveOpacity * 255)) : (byte)255;
                    }
                });
                return;
            }

            var mapping = ImageFit.GetMapping(fitMode, sourceWidth, sourceHeight, destWidth, destHeight);
            bool useTransform = !transform.IsIdentity;

            Parallel.For(0, destHeight, row =>
            {
                int destRowOffset = row * destStride;
                for (int col = 0; col < destWidth; col++)
                {
                    int destIndex = destRowOffset + (col * 4);
                    byte sb = 0;
                    byte sg = 0;
                    byte sr = 0;
                    byte sa = 255;
                    bool mapped;
                    if (useTransform)
                    {
                        transform.TransformPoint(col + 0.5, row + 0.5, out double tx, out double ty);
                        mapped = ImageFit.TrySampleMappedBgra(source, sourceWidth, sourceHeight, mapping,
                            tx, ty, mirror, out sb, out sg, out sr, out sa);
                    }
                    else
                    {
                        mapped = ImageFit.TrySampleMappedBgra(source, sourceWidth, sourceHeight, mapping,
                            col + 0.5, row + 0.5, mirror, out sb, out sg, out sr, out sa);
                    }

                    if (keyingLocal.OpaqueInput) sa = 255;
                    UnpremultiplyGroupColor(ref sb, ref sg, ref sr, sa, keyingLocal);
                    double keyAlpha = ComputeKeyAlpha(sb, sg, sr, keyingLocal);
                    double alpha = keyingLocal.UseAlpha ? (sa / 255.0) : 1.0;
                    double effectiveOpacity = opacity * keyAlpha * alpha;
                    if (!mapped)
                    {
                        effectiveOpacity = 0.0;
                    }

                    destination[destIndex] = ClampToByte((int)(sb * effectiveOpacity));
                    destination[destIndex + 1] = ClampToByte((int)(sg * effectiveOpacity));
                    destination[destIndex + 2] = ClampToByte((int)(sr * effectiveOpacity));
                    destination[destIndex + 3] = keyingLocal.UseAlpha ? ClampToByte((int)Math.Round(effectiveOpacity * 255)) : (byte)255;
                }
            });
        }

        private static void CompositeIntoBuffer(byte[] destination, int destWidth, int destHeight, byte[] source, int sourceWidth, int sourceHeight,
            BlendMode mode, double opacity, bool mirror, FitMode fitMode, Transform2D transform, in KeyingSettings keying)
        {
            if (destWidth <= 0 || destHeight <= 0 || sourceWidth <= 0 || sourceHeight <= 0)
            {
                return;
            }

            int destLength = destWidth * destHeight * 4;
            int sourceLength = sourceWidth * sourceHeight * 4;
            if (destination.Length < destLength || source.Length < sourceLength)
            {
                return;
            }

            int destStride = destWidth * 4;
            int sourceStride = sourceWidth * 4;

            var keyingLocal = keying;
            bool applyKeying = keyingLocal.Enabled && mode == BlendMode.Normal;
            if (destWidth == sourceWidth && destHeight == sourceHeight && transform.IsIdentity)
            {
                Parallel.For(0, destHeight, row =>
                {
                    int destRowOffset = row * destStride;
                    int srcRowOffset = row * sourceStride;
                    for (int col = 0; col < destWidth; col++)
                    {
                        int destIndex = destRowOffset + (col * 4);
                        int sampleX = mirror ? (sourceWidth - 1 - col) : col;
                        int srcIndex = srcRowOffset + (sampleX * 4);
                        byte sb = source[srcIndex];
                        byte sg = source[srcIndex + 1];
                        byte sr = source[srcIndex + 2];
                        byte sa = source[srcIndex + 3];
                        if (keyingLocal.OpaqueInput) sa = 255;
                        UnpremultiplyGroupColor(ref sb, ref sg, ref sr, sa, keyingLocal);
                        if (applyKeying)
                        {
                            double keyAlpha = ComputeKeyAlpha(sb, sg, sr, keyingLocal);
                            sa = ClampToByte((int)Math.Round(sa * keyAlpha));
                        }
                        BlendInto(destination, destIndex, sb, sg, sr, sa, mode, opacity, keyingLocal.UseAlpha);
                    }
                });
                return;
            }

            var mapping = ImageFit.GetMapping(fitMode, sourceWidth, sourceHeight, destWidth, destHeight);
            bool useTransform = !transform.IsIdentity;
            Parallel.For(0, destHeight, row =>
            {
                int destRowOffset = row * destStride;
                for (int col = 0; col < destWidth; col++)
                {
                    int destIndex = destRowOffset + (col * 4);
                    byte sb = 0;
                    byte sg = 0;
                    byte sr = 0;
                    byte sa = 0;
                    bool mapped;
                    if (useTransform)
                    {
                        transform.TransformPoint(col + 0.5, row + 0.5, out double tx, out double ty);
                        mapped = ImageFit.TrySampleMappedBgra(source, sourceWidth, sourceHeight, mapping,
                            tx, ty, mirror, out sb, out sg, out sr, out sa);
                    }
                    else
                    {
                        mapped = ImageFit.TrySampleMappedBgra(source, sourceWidth, sourceHeight, mapping,
                            col + 0.5, row + 0.5, mirror, out sb, out sg, out sr, out sa);
                    }

                    if (!mapped)
                    {
                        continue;
                    }

                    if (keyingLocal.OpaqueInput) sa = 255;
                    UnpremultiplyGroupColor(ref sb, ref sg, ref sr, sa, keyingLocal);
                    if (applyKeying)
                    {
                        double keyAlpha = ComputeKeyAlpha(sb, sg, sr, keyingLocal);
                        sa = ClampToByte((int)Math.Round(sa * keyAlpha));
                    }
                    BlendInto(destination, destIndex, sb, sg, sr, sa, mode, opacity, keyingLocal.UseAlpha);
                }
            });
        }

        // Composite buffers retain premultiplied RGB so display/recording over black
        // stays unchanged. Decode group samples before the ordinary Normal path.
        private static void UnpremultiplyGroupColor(ref byte b, ref byte g, ref byte r, byte a, in KeyingSettings keying)
        {
            if (!keying.UseAlpha || !keying.Premultiplied || a == 255) return;
            b = a == 0 ? (byte)0 : ClampToByte((int)Math.Round(b * 255.0 / a));
            g = a == 0 ? (byte)0 : ClampToByte((int)Math.Round(g * 255.0 / a));
            r = a == 0 ? (byte)0 : ClampToByte((int)Math.Round(r * 255.0 / a));
        }

        private static void BlendInto(byte[] destination, int destIndex, byte sb, byte sg, byte sr, byte sa, BlendMode mode, double opacity, bool useAlpha)
        {
            opacity = Math.Clamp(opacity, 0.0, 1.0);
            byte db = destination[destIndex];
            byte dg = destination[destIndex + 1];
            byte dr = destination[destIndex + 2];

            // Multiply modulates the existing premultiplied backdrop only. It cannot
            // fill holes or increase opacity, even with an opaque source.
            if (mode == BlendMode.Multiply && useAlpha)
            {
                double amount = sa / 255.0 * opacity;
                destination[destIndex] = MultiplyBackdropChannel(db, sb, amount);
                destination[destIndex + 1] = MultiplyBackdropChannel(dg, sg, amount);
                destination[destIndex + 2] = MultiplyBackdropChannel(dr, sr, amount);
                return;
            }

            // Isolated Layer Groups carry coverage even for artistic blends.
            // Blend against the unassociated backdrop only where it exists.
            if (useAlpha && mode != BlendMode.Normal)
            {
                double sourceAlpha = (sa / 255.0) * opacity;
                if (sourceAlpha <= 0.0) return;
                double destAlpha = destination[destIndex + 3] / 255.0;
                double outAlpha = sourceAlpha + destAlpha * (1.0 - sourceAlpha);
                destination[destIndex] = BlendCoveredChannel(db, sb, mode, sourceAlpha, destAlpha);
                destination[destIndex + 1] = BlendCoveredChannel(dg, sg, mode, sourceAlpha, destAlpha);
                destination[destIndex + 2] = BlendCoveredChannel(dr, sr, mode, sourceAlpha, destAlpha);
                destination[destIndex + 3] = ClampToByte((int)Math.Round(outAlpha * 255));
                return;
            }

            int b;
            int g;
            int r;

            switch (mode)
            {
                case BlendMode.Additive:
                    b = db + sb;
                    g = dg + sg;
                    r = dr + sr;
                    break;
                case BlendMode.Normal:
                {
                    double alpha = (sa / 255.0) * opacity;
                    destination[destIndex] = ClampToByte((int)(db + (sb - db) * alpha));
                    destination[destIndex + 1] = ClampToByte((int)(dg + (sg - dg) * alpha));
                    destination[destIndex + 2] = ClampToByte((int)(dr + (sr - dr) * alpha));
                    destination[destIndex + 3] = ClampToByte((int)Math.Round(sa * opacity + destination[destIndex + 3] * (1 - alpha)));
                    return;
                }
                case BlendMode.Multiply:
                    b = db * sb / 255;
                    g = dg * sg / 255;
                    r = dr * sr / 255;
                    break;
                case BlendMode.Screen:
                    b = 255 - ((255 - db) * (255 - sb) / 255);
                    g = 255 - ((255 - dg) * (255 - sg) / 255);
                    r = 255 - ((255 - dr) * (255 - sr) / 255);
                    break;
                case BlendMode.Overlay:
                    b = db < 128 ? (2 * db * sb) / 255 : 255 - (2 * (255 - db) * (255 - sb) / 255);
                    g = dg < 128 ? (2 * dg * sg) / 255 : 255 - (2 * (255 - dg) * (255 - sg) / 255);
                    r = dr < 128 ? (2 * dr * sr) / 255 : 255 - (2 * (255 - dr) * (255 - sr) / 255);
                    break;
                case BlendMode.Lighten:
                    b = Math.Max(db, sb);
                    g = Math.Max(dg, sg);
                    r = Math.Max(dr, sr);
                    break;
                case BlendMode.Darken:
                    b = Math.Min(db, sb);
                    g = Math.Min(dg, sg);
                    r = Math.Min(dr, sr);
                    break;
                case BlendMode.Subtractive:
                    b = db - sb;
                    g = dg - sg;
                    r = dr - sr;
                    break;
                default:
                    b = sb;
                    g = sg;
                    r = sr;
                    break;
            }

            destination[destIndex] = ClampToByte((int)(db + (b - db) * opacity));
            destination[destIndex + 1] = ClampToByte((int)(dg + (g - dg) * opacity));
            destination[destIndex + 2] = ClampToByte((int)(dr + (r - dr) * opacity));
            destination[destIndex + 3] = 255;
        }

        private static byte MultiplyBackdropChannel(byte backdrop, byte source, double amount)
            => ClampToByte((int)Math.Round(backdrop * (1.0 - amount * (1.0 - source / 255.0))));

        private static byte BlendCoveredChannel(byte backdrop, byte source, BlendMode mode, double sourceAlpha, double backdropAlpha)
        {
            double cs = source / 255.0;
            double cb = backdropAlpha > 0.0 ? Math.Clamp(backdrop / (255.0 * backdropAlpha), 0.0, 1.0) : 0.0;
            double overlap = mode switch
            {
                BlendMode.Additive => cb + cs,
                BlendMode.Screen => 1.0 - (1.0 - cb) * (1.0 - cs),
                BlendMode.Overlay => cb < 0.5 ? 2.0 * cb * cs : 1.0 - 2.0 * (1.0 - cb) * (1.0 - cs),
                BlendMode.Lighten => Math.Max(cb, cs),
                BlendMode.Darken => Math.Min(cb, cs),
                BlendMode.Subtractive => cb - cs,
                _ => cs
            };
            double result = (backdrop / 255.0) * (1.0 - sourceAlpha)
                + sourceAlpha * ((1.0 - backdropAlpha) * cs + backdropAlpha * Math.Clamp(overlap, 0.0, 1.0));
            return ClampToByte((int)Math.Round(result * 255));
        }
    }
}
