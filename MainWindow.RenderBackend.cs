using System;
using System.Collections.Generic;
using System.Windows.Controls;

namespace lifeviz;

internal sealed class SimulationPresentationLayerData
{
    public byte[]? Buffer { get; init; }
    public GpuCompositeSurface? Surface { get; init; }
    public IntPtr SharedTextureHandle { get; init; }
    public int Width { get; init; }
    public int Height { get; init; }
    public bool PublishesStandaloneOutput { get; init; }
    public required int BlendMode { get; init; }
    public required float Opacity { get; init; }
    public float HueShiftDegrees { get; init; }
}

public partial class MainWindow
{
    private interface IRenderBackend : IDisposable
    {
        int PixelWidth { get; }

        int PixelHeight { get; }

        int PresentationDrawCount { get; }

        byte[]? EnsureSurface(int width, int height, bool force);

        CompositeFrame? BuildCompositeFrame(List<CaptureSource> sources, ref byte[]? downscaledBuffer, bool useEngineDimensions, double animationTime, bool includeCpuReadback = true, bool preserveGroupCoverage = false, LayerGroupCanvas groupCanvas = default);

        void PresentFrame(byte[] pixelBuffer, int stride);

        void PresentUnderlay(byte[]? underlayBuffer, int stride);

        void UpdateEffectState(bool useOverlay, double blendModeValue);

        bool PrefersNativeSourceFrames { get; }

        bool SupportsGpuSimulationComposition { get; }

        bool PresentSimulationComposition(
            IReadOnlyList<SimulationPresentationLayerData> layers,
            byte[]? underlayBuffer,
            GpuCompositeSurface? underlaySurface,
            int simulationBaseline,
            bool useSignedAddSubPassthrough,
            bool useMixedAddSubPassthroughModel,
            bool invertComposite);

        byte[]? GetPresentedFrameCopyForSmoke();

        void RequestPresentationRedrawForSmoke();
    }

    private sealed class NullRenderBackend : IRenderBackend
    {
        public int PixelWidth => 0;

        public int PixelHeight => 0;

        public byte[]? EnsureSurface(int width, int height, bool force) => null;

        public CompositeFrame? BuildCompositeFrame(List<CaptureSource> sources, ref byte[]? downscaledBuffer, bool useEngineDimensions, double animationTime, bool includeCpuReadback = true, bool preserveGroupCoverage = false, LayerGroupCanvas groupCanvas = default)
            => null;

        public void PresentFrame(byte[] pixelBuffer, int stride)
        {
        }

        public void PresentUnderlay(byte[]? underlayBuffer, int stride)
        {
        }

        public void UpdateEffectState(bool useOverlay, double blendModeValue)
        {
        }

        public bool PrefersNativeSourceFrames => false;

        public bool SupportsGpuSimulationComposition => false;

        public bool PresentSimulationComposition(
            IReadOnlyList<SimulationPresentationLayerData> layers,
            byte[]? underlayBuffer,
            GpuCompositeSurface? underlaySurface,
            int simulationBaseline,
            bool useSignedAddSubPassthrough,
            bool useMixedAddSubPassthroughModel,
            bool invertComposite) => false;

        public byte[]? GetPresentedFrameCopyForSmoke() => null;

        public void RequestPresentationRedrawForSmoke()
        {
        }

        public int PresentationDrawCount => 0;

        public void Dispose()
        {
        }
    }

    private sealed class CpuRenderBackend : IRenderBackend
    {
        private readonly WpfPresentationBackend _presentationBackend;
        private readonly CpuSourceCompositor _sourceCompositor;

        public CpuRenderBackend(MainWindow owner, Image targetImage)
        {
            _presentationBackend = new WpfPresentationBackend(targetImage);
            _sourceCompositor = new CpuSourceCompositor(owner);
        }

        public int PixelWidth => _presentationBackend.PixelWidth;

        public int PixelHeight => _presentationBackend.PixelHeight;

        public byte[]? EnsureSurface(int width, int height, bool force) => _presentationBackend.EnsureSurface(width, height, force);

        public CompositeFrame? BuildCompositeFrame(List<CaptureSource> sources, ref byte[]? downscaledBuffer, bool useEngineDimensions, double animationTime, bool includeCpuReadback = true, bool preserveGroupCoverage = false, LayerGroupCanvas groupCanvas = default)
            => _sourceCompositor.BuildCompositeFrame(sources, ref downscaledBuffer, useEngineDimensions, animationTime, preserveGroupCoverage, groupCanvas);

        public void PresentFrame(byte[] pixelBuffer, int stride) => _presentationBackend.PresentFrame(pixelBuffer, stride);

        public void PresentUnderlay(byte[]? underlayBuffer, int stride) => _presentationBackend.PresentUnderlay(underlayBuffer, stride);

        public void UpdateEffectState(bool useOverlay, double blendModeValue) => _presentationBackend.UpdateEffectState(useOverlay, blendModeValue);

        public bool PrefersNativeSourceFrames => false;

        public bool SupportsGpuSimulationComposition => false;

        public bool PresentSimulationComposition(
            IReadOnlyList<SimulationPresentationLayerData> layers,
            byte[]? underlayBuffer,
            GpuCompositeSurface? underlaySurface,
            int simulationBaseline,
            bool useSignedAddSubPassthrough,
            bool useMixedAddSubPassthroughModel,
            bool invertComposite) => false;

        public byte[]? GetPresentedFrameCopyForSmoke() => _presentationBackend.GetPresentedFrameCopyForSmoke();

        public void RequestPresentationRedrawForSmoke() => _presentationBackend.RequestRedrawForSmoke();

        public int PresentationDrawCount => _presentationBackend.PresentCount;

        public void Dispose() => _presentationBackend.Dispose();
    }

    private sealed class GpuRenderBackend : IRenderBackend
    {
        private readonly GpuPresentationBackend _presentationBackend;
        private readonly CpuSourceCompositor _cpuSourceCompositor;
        private readonly GpuSourceCompositor _gpuSourceCompositor;
        private bool _useGpuSourceCompositor;

        public GpuRenderBackend(MainWindow owner, Grid renderHost, Image fallbackImage)
        {
            _presentationBackend = new GpuPresentationBackend(renderHost, fallbackImage);
            _cpuSourceCompositor = new CpuSourceCompositor(owner);
            _gpuSourceCompositor = new GpuSourceCompositor(owner);
            _useGpuSourceCompositor = _gpuSourceCompositor.IsAvailable;
        }

        public int PixelWidth => _presentationBackend.PixelWidth;

        public int PixelHeight => _presentationBackend.PixelHeight;

        public byte[]? EnsureSurface(int width, int height, bool force) => _presentationBackend.EnsureSurface(width, height, force);

        public CompositeFrame? BuildCompositeFrame(List<CaptureSource> sources, ref byte[]? downscaledBuffer, bool useEngineDimensions, double animationTime, bool includeCpuReadback = true, bool preserveGroupCoverage = false, LayerGroupCanvas groupCanvas = default)
        {
            if (_useGpuSourceCompositor)
            {
                try
                {
                    var composite = _gpuSourceCompositor.BuildCompositeFrame(sources, ref downscaledBuffer, useEngineDimensions, animationTime, includeCpuReadback, preserveGroupCoverage, groupCanvas);
                    if (composite != null || sources.Count == 0)
                    {
                        return composite;
                    }
                }
                catch (Exception ex)
                {
                    _useGpuSourceCompositor = false;
                    Logger.Warn($"GPU source compositor failed, falling back to CPU composite path. {ex.Message}");
                }
            }

            return _cpuSourceCompositor.BuildCompositeFrame(sources, ref downscaledBuffer, useEngineDimensions, animationTime, preserveGroupCoverage, groupCanvas);
        }

        public void PresentFrame(byte[] pixelBuffer, int stride) => _presentationBackend.PresentFrame(pixelBuffer, stride);

        public void PresentUnderlay(byte[]? underlayBuffer, int stride) => _presentationBackend.PresentUnderlay(underlayBuffer, stride);

        public void UpdateEffectState(bool useOverlay, double blendModeValue) => _presentationBackend.UpdateEffectState(useOverlay, blendModeValue);

        public bool PrefersNativeSourceFrames => _useGpuSourceCompositor;

        public bool SupportsGpuSimulationComposition => _presentationBackend.SupportsGpuSimulationComposition;

        public bool PresentSimulationComposition(
            IReadOnlyList<SimulationPresentationLayerData> layers,
            byte[]? underlayBuffer,
            GpuCompositeSurface? underlaySurface,
            int simulationBaseline,
            bool useSignedAddSubPassthrough,
            bool useMixedAddSubPassthroughModel,
            bool invertComposite)
            => _presentationBackend.PresentSimulationComposition(
                layers,
                underlayBuffer,
                underlaySurface,
                simulationBaseline,
                useSignedAddSubPassthrough,
                useMixedAddSubPassthroughModel,
                invertComposite);

        public byte[]? GetPresentedFrameCopyForSmoke() => _presentationBackend.GetPresentedFrameCopyForSmoke();

        public void RequestPresentationRedrawForSmoke() => _presentationBackend.RequestRedrawForSmoke();

        public int PresentationDrawCount => _presentationBackend.DrawCount;

        public int GetActiveSharedUnderlayCopyQueryCountForSmoke()
            => _presentationBackend.GetActiveSharedUnderlayCopyQueryCountForSmoke();

        public void Dispose()
        {
            _gpuSourceCompositor.Dispose();
            _presentationBackend.Dispose();
        }
    }

    private static IRenderBackend CreateRenderBackend(MainWindow owner, Grid renderHost, Image fallbackImage)
    {
        if (BackgroundBakeWorker.IsWorker) return new BakeRenderBackend(owner);
        try
        {
            Logger.Info("Initializing GPU render backend.");
            return new GpuRenderBackend(owner, renderHost, fallbackImage);
        }
        catch (Exception ex)
        {
            Logger.Warn($"GPU render backend unavailable, falling back to CPU presentation. {ex.Message}");
            return new CpuRenderBackend(owner, fallbackImage);
        }
    }
}
