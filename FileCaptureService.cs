using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using NAudio.Wave;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using YoutubeExplode;
using YoutubeExplode.Videos.Streams;

namespace lifeviz;

internal sealed partial class FileCaptureService : IDisposable
{
    private const int VideoProbeConcurrency = 2;
    private const int VideoProbeTimeoutMilliseconds = 15_000;
    private const int VideoProbeWaitGraceMilliseconds = 1_000;
    private const int VideoProbeCacheCapacity = 256;
    private const int VideoProbeCacheTrimTarget = 224;
    private const int VideoProbeFailureRetryMilliseconds = 10_000;
    private static readonly SemaphoreSlim VideoProbeGate = new(VideoProbeConcurrency, VideoProbeConcurrency);
    private static readonly ConcurrentDictionary<string, VideoProbeCacheEntry> VideoProbeTasks =
        new(StringComparer.OrdinalIgnoreCase);
    private static readonly object VideoProbeCacheTrimSync = new();
    private static long _videoProbeUseCounter;

    private sealed class VideoProbeCacheEntry
    {
        public VideoProbeCacheEntry(string path)
        {
            CreatedTimestamp = Stopwatch.GetTimestamp();
            long deadlineTimestamp = CreatedTimestamp +
                                     (long)Math.Ceiling(VideoProbeTimeoutMilliseconds * Stopwatch.Frequency / 1000.0);
            Probe = new Lazy<Task<VideoSession.VideoProbeInfo?>>(
                () => RunVideoProbeAsync(path, deadlineTimestamp),
                LazyThreadSafetyMode.ExecutionAndPublication);
        }

        public Lazy<Task<VideoSession.VideoProbeInfo?>> Probe { get; }
        public long CreatedTimestamp { get; }
        public long LastUse { get; set; }
        public long FailureObservedTimestamp;
    }

    private static readonly HashSet<string> VideoExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".mp4", ".mov", ".wmv", ".avi", ".mkv", ".webm", ".mpg", ".mpeg"
    };

    private readonly YoutubeClient _youtube = new();

    internal static bool IsVideoPath(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return false;
        }

        string extension = Path.GetExtension(path);
        return VideoExtensions.Contains(extension);
    }

    private readonly Dictionary<string, FileSession> _sessions = new(StringComparer.OrdinalIgnoreCase);
    private readonly object _lock = new();
    private bool _masterVideoAudioEnabled = true;
    private double _masterVideoAudioVolume = 1.0;
    private bool _liveVideoAudioAnalysisEnabled;
    private bool _lowContentionMode;
    private int _decoderThreadLimit;
    private int _videoDecodeFpsLimit;
    private bool _offlineRenderEnabled;
    private int _offlineRenderFps;
    private double _offlineRenderTimeSeconds;

    internal static async Task<MovieSubtitleTrack[]?> GetMovieSubtitleTracksAsync(string path)
    {
        var probe = await GetVideoProbeAsync(path).ConfigureAwait(false);
        return probe?.SubtitleTracks;
    }

    internal static async Task<MovieAudioTrack[]?> GetMovieAudioTracksAsync(string path)
    {
        var probe = await GetVideoProbeAsync(path).ConfigureAwait(false);
        return probe?.AudioTracks;
    }

    private static Task<VideoSession.VideoProbeInfo?> GetVideoProbeAsync(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return Task.FromResult<VideoSession.VideoProbeInfo?>(null);
        }

        string cacheKey = BuildVideoProbeCacheKey(path);
        while (true)
        {
            VideoProbeCacheEntry entry = VideoProbeTasks.GetOrAdd(
                cacheKey,
                _ => new VideoProbeCacheEntry(path));
            entry.LastUse = Interlocked.Increment(ref _videoProbeUseCounter);
            Task<VideoSession.VideoProbeInfo?> probeTask = entry.Probe.Value;

            if (probeTask.IsCompletedSuccessfully && !probeTask.Result.HasValue)
            {
                long failureTimestamp = Volatile.Read(ref entry.FailureObservedTimestamp);
                if (failureTimestamp == 0)
                {
                    failureTimestamp = Stopwatch.GetTimestamp();
                    Interlocked.CompareExchange(ref entry.FailureObservedTimestamp, failureTimestamp, 0);
                }

                if (Stopwatch.GetElapsedTime(failureTimestamp).TotalMilliseconds < VideoProbeFailureRetryMilliseconds)
                {
                    TrimVideoProbeCacheIfNeeded();
                    return probeTask;
                }

                if (VideoProbeTasks.TryGetValue(cacheKey, out var current) &&
                    ReferenceEquals(current, entry))
                {
                    VideoProbeTasks.TryRemove(cacheKey, out _);
                }
                continue;
            }

            TrimVideoProbeCacheIfNeeded();
            return probeTask;
        }
    }

    private static bool TryWaitForVideoProbe(string path, out VideoSession.VideoProbeInfo probe)
    {
        probe = default;
        Task<VideoSession.VideoProbeInfo?> probeTask = GetVideoProbeAsync(path);
        VideoSession.VideoProbeInfo? result;
        try
        {
            if (!probeTask.Wait(VideoProbeTimeoutMilliseconds + VideoProbeWaitGraceMilliseconds))
            {
                Logger.Warn($"Timed out waiting for video probe result: {Path.GetFileName(path)}");
                return false;
            }

            result = probeTask.GetAwaiter().GetResult();
        }
        catch (Exception ex)
        {
            Logger.Warn($"Failed while waiting for video probe: {Path.GetFileName(path)}. {ex.Message}");
            return false;
        }

        if (!result.HasValue)
        {
            return false;
        }

        probe = result.Value;
        return probe.Width > 0 && probe.Height > 0;
    }

    internal static (string codecName, bool hasAlpha, string? preferredDecoder)? ProbeVideoAlphaForSmoke(string path)
    {
        if (!TryWaitForVideoProbe(path, out VideoSession.VideoProbeInfo probe))
        {
            return null;
        }

        return (
            probe.CodecName,
            probe.HasAlpha,
            VideoSession.ResolvePreferredVideoDecoder(probe.CodecName, probe.HasAlpha));
    }

    internal static (string codecName, bool hasAlpha, string? preferredDecoder) ParseVideoAlphaProbeForSmoke(string output)
    {
        var metadata = VideoSession.ParsePrimaryVideoStreamMetadata(output);
        return (
            metadata.codecName,
            metadata.hasAlpha,
            VideoSession.ResolvePreferredVideoDecoder(metadata.codecName, metadata.hasAlpha));
    }

    internal static double ParseVideoFrameRateForSmoke(string output)
    {
        return VideoSession.ParsePrimaryVideoStreamMetadata(output).frameRate;
    }

    internal static string BuildDirectVideoFilterForSmoke(
        FitMode fitMode,
        int targetWidth,
        int targetHeight,
        bool preserveAlpha)
        => VideoSession.BuildDirectOutputVideoFilter(fitMode, targetWidth, targetHeight, preserveAlpha);

    private static string BuildVideoProbeCacheKey(string path)
    {
        try
        {
            string fullPath = Path.GetFullPath(path);
            if (File.Exists(fullPath))
            {
                var info = new FileInfo(fullPath);
                return $"{fullPath}\0{info.Length}\0{info.LastWriteTimeUtc.Ticks}";
            }
        }
        catch
        {
            // Remote URLs and malformed paths fall back to their original cache key.
        }

        return path;
    }

    internal static void InvalidateCrateMediaCaches(IReadOnlySet<string> paths)
    {
        static string GetPath(string key)
        {
            int separator = key.IndexOf('\0');
            return separator < 0 ? key : key[..separator];
        }

        foreach (string key in VideoProbeTasks.Keys)
        {
            if (paths.Contains(GetPath(key))) VideoProbeTasks.TryRemove(key, out _);
        }
        foreach (string key in LoopFrameCountTasks.Keys)
        {
            if (paths.Contains(GetPath(key))) LoopFrameCountTasks.TryRemove(key, out _);
        }
        LoopFrameCache.Invalidate(paths);
    }

    private static void TrimVideoProbeCacheIfNeeded()
    {
        if (VideoProbeTasks.Count <= VideoProbeCacheCapacity)
        {
            return;
        }

        lock (VideoProbeCacheTrimSync)
        {
            int removeCount = Math.Max(0, VideoProbeTasks.Count - VideoProbeCacheTrimTarget);
            if (removeCount == 0)
            {
                return;
            }

            foreach (var candidate in VideoProbeTasks
                         .Where(pair => pair.Value.Probe.IsValueCreated && pair.Value.Probe.Value.IsCompleted)
                         .OrderBy(pair => pair.Value.LastUse)
                         .Take(removeCount)
                         .ToArray())
            {
                if (VideoProbeTasks.TryGetValue(candidate.Key, out var current) &&
                    ReferenceEquals(current, candidate.Value))
                {
                    VideoProbeTasks.TryRemove(candidate.Key, out _);
                }
            }
        }
    }

    private static async Task<VideoSession.VideoProbeInfo?> RunVideoProbeAsync(string path, long deadlineTimestamp)
    {
        int remainingMilliseconds = GetRemainingProbeMilliseconds(deadlineTimestamp);
        if (remainingMilliseconds <= 0 ||
            !await VideoProbeGate.WaitAsync(remainingMilliseconds).ConfigureAwait(false))
        {
            Logger.Warn($"Video probe expired while waiting for a probe slot: {Path.GetFileName(path)}");
            return null;
        }

        try
        {
            return await Task.Run(() =>
            {
                int processTimeoutMilliseconds = GetRemainingProbeMilliseconds(deadlineTimestamp);
                if (processTimeoutMilliseconds <= 0)
                {
                    Logger.Warn($"Video probe expired before launch: {Path.GetFileName(path)}");
                    return null;
                }

                return VideoSession.ProbeVideoUncached(path, processTimeoutMilliseconds);
            }).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            Logger.Warn($"Video probe failed for {Path.GetFileName(path)}. {ex.Message}");
            return null;
        }
        finally
        {
            VideoProbeGate.Release();
        }
    }

    internal static bool RunWebmAlphaDecoderResolutionSmoke()
    {
        string vp9Alpha = "Stream #0:0: Video: vp9 (Profile 0), yuv420p(tv), 64x64\n" +
                          "      Metadata:\n        alpha_mode      : 1\n";
        string vp8Alpha = "Stream #0:0: Video: vp8, yuv420p, 64x64\n" +
                          "      Metadata:\n        alpha_mode      : 1\n";
        string vp9Opaque = "Stream #0:0: Video: vp9 (Profile 0), yuv420p(tv), 64x64\n";
        string h264Tagged = "Stream #0:0: Video: h264 (High), yuv420p, 64x64\n" +
                            "      Metadata:\n        alpha_mode      : 1\n";

        static string? Resolve(string probeOutput)
        {
            var (codecName, hasAlpha, _) = VideoSession.ParsePrimaryVideoStreamMetadata(probeOutput);
            return VideoSession.ResolvePreferredVideoDecoder(codecName, hasAlpha);
        }

        bool ok = Resolve(vp9Alpha) == "libvpx-vp9" &&
                  Resolve(vp8Alpha) == "libvpx" &&
                  Resolve(vp9Opaque) == null &&
                  Resolve(h264Tagged) == null;
        Logger.Info($"WebM alpha decoder resolution smoke: ok={ok}.");
        return ok;
    }

    private static int GetRemainingProbeMilliseconds(long deadlineTimestamp)
    {
        long remainingTicks = deadlineTimestamp - Stopwatch.GetTimestamp();
        if (remainingTicks <= 0)
        {
            return 0;
        }

        return Math.Max(1, (int)Math.Ceiling(remainingTicks * 1000.0 / Stopwatch.Frequency));
    }

    private static Task RunBackgroundLongRunning(Action action, string threadName)
    {
        var tcs = new TaskCompletionSource<object?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            ConfigureBackgroundWorkerThread(threadName);
            try
            {
                action();
                tcs.TrySetResult(null);
            }
            catch (Exception ex)
            {
                tcs.TrySetException(ex);
            }
        })
        {
            IsBackground = true,
            Name = threadName,
            Priority = ThreadPriority.Normal
        };

        thread.Start();
        return tcs.Task;
    }

    private static void ConfigureBackgroundWorkerThread(string? threadName)
    {
        try
        {
            Thread.CurrentThread.Priority = ThreadPriority.Normal;
        }
        catch
        {
        }

        if (!string.IsNullOrWhiteSpace(threadName) && string.IsNullOrWhiteSpace(Thread.CurrentThread.Name))
        {
            try
            {
                Thread.CurrentThread.Name = threadName;
            }
            catch
            {
            }
        }
    }

    private static void TryLowerChildProcessPriority(
        Process process,
        string label,
        bool lowContentionMode,
        bool preferThroughput = false)
    {
        try
        {
            process.PriorityClass = preferThroughput || !lowContentionMode
                ? ProcessPriorityClass.Normal
                : ProcessPriorityClass.BelowNormal;
        }
        catch (Exception ex)
        {
            Logger.Warn($"Failed to lower priority for {label}: {ex.Message}");
        }
    }

    public void SetMasterVideoAudioEnabled(bool enabled)
    {
        List<FileSession>? sessionsToUpdate = null;
        lock (_lock)
        {
            if (_masterVideoAudioEnabled == enabled)
            {
                return;
            }

            _masterVideoAudioEnabled = enabled;
            sessionsToUpdate = _sessions.Values.ToList();
        }

        foreach (var session in sessionsToUpdate)
        {
            ApplyMasterAudioSettingsToSession(session);
        }
    }

    public void SetMasterVideoAudioVolume(double volume)
    {
        double clamped = Math.Clamp(volume, 0, 1);
        List<FileSession>? sessionsToUpdate = null;
        lock (_lock)
        {
            if (Math.Abs(_masterVideoAudioVolume - clamped) < 0.0001)
            {
                return;
            }

            _masterVideoAudioVolume = clamped;
            sessionsToUpdate = _sessions.Values.ToList();
        }

        foreach (var session in sessionsToUpdate)
        {
            ApplyMasterAudioSettingsToSession(session);
        }
    }

    public void SetLiveVideoAudioAnalysisEnabled(bool enabled)
    {
        List<FileSession> sessionsToUpdate;
        lock (_lock)
        {
            if (_liveVideoAudioAnalysisEnabled == enabled)
            {
                return;
            }

            _liveVideoAudioAnalysisEnabled = enabled;
            sessionsToUpdate = _sessions.Values.ToList();
        }

        foreach (var session in sessionsToUpdate)
        {
            ApplyLiveAudioAnalysisSettingsToSession(session);
        }
    }

    public void SetPerformanceSettings(bool lowContentionMode, int decoderThreadLimit, int videoDecodeFpsLimit)
    {
        decoderThreadLimit = Math.Clamp(decoderThreadLimit, 0, 8);
        videoDecodeFpsLimit = Math.Clamp(videoDecodeFpsLimit, 0, 144);
        List<FileSession>? sessionsToUpdate = null;
        lock (_lock)
        {
            if (_lowContentionMode == lowContentionMode &&
                _decoderThreadLimit == decoderThreadLimit &&
                _videoDecodeFpsLimit == videoDecodeFpsLimit)
            {
                return;
            }

            _lowContentionMode = lowContentionMode;
            _decoderThreadLimit = decoderThreadLimit;
            _videoDecodeFpsLimit = videoDecodeFpsLimit;
            sessionsToUpdate = _sessions.Values.ToList();
        }

        foreach (var session in sessionsToUpdate)
        {
            ApplyPerformanceSettingsToSession(session);
        }

        ApplySettingsToTempoLayers();
    }

    internal int GetVideoDecodeFpsLimitForSmoke() => _videoDecodeFpsLimit;

    internal static bool ShouldUseInputRealtimeForVideo(bool offlineRender, bool paceLiveOutput)
    {
        return !offlineRender && !paceLiveOutput;
    }

    internal static string BuildVideoOutputFilterPlan(
        bool offlineRender,
        int decodeFps,
        string? directFilter,
        bool paceLiveOutput = true,
        double sourceFrameRate = 0)
    {
        string? fpsFilter = decodeFps > 0
            ? (offlineRender
                ? $"fps={decodeFps}"
                : $"fps='if(gt(source_fps,0),min(source_fps,{decodeFps}),{decodeFps})'")
            : null;

        string outputFilter;
        if (string.IsNullOrWhiteSpace(directFilter))
        {
            outputFilter = fpsFilter ?? string.Empty;
        }
        else if (string.IsNullOrWhiteSpace(fpsFilter))
        {
            outputFilter = directFilter;
        }
        else if (offlineRender)
        {
            // Offline export may upsample a slower source to the exact export
            // cadence. Scale each source frame before fps duplicates it so the
            // duplicate frames do not repeat the expensive scale/crop work.
            outputFilter = $"{directFilter},{fpsFilter}";
        }
        else
        {
            // Live playback only ever drops surplus frames. Discard them before
            // scaling, cropping, and BGRA conversion so a 60 fps source in a 30 fps
            // scene does not pay that work twice. Unknown source rates fall back to
            // the cap, while known 23.976/24 fps inputs keep their native cadence.
            outputFilter = $"{fpsFilter},{directFilter}";
        }

        if (offlineRender || !paceLiveOutput)
        {
            return outputFilter;
        }

        // Input-side -re starts its wall clock before process launch, accurate seek,
        // and decoder warm-up. It also accumulates read-rate debt while a redirected
        // stdout pipe is blocked, then emits frames as fast as possible to catch up.
        // Pace at the end of the output graph instead so each process anchors on its
        // first decoded frame. Brief stalls must catch up rather than permanently
        // rebase video away from the movie clock. Convert pixels before pacing;
        // the bounded live queue discards obsolete catch-up frames.
        const string firstFramePacingFilter = "format=bgra,realtime=limit=86400";
        return string.IsNullOrWhiteSpace(outputFilter)
            ? firstFramePacingFilter
            : $"{outputFilter},{firstFramePacingFilter}";
    }

    internal static string BuildShortAlphaLoopSeekPrefix(bool eligible, double durationSeconds, double seekSeconds)
    {
        // Input -ss rebases the demuxer on repeat when used with -stream_loop.
        // Trim once on the continuous timeline, then anchor the pacing graph at
        // the first kept frame. Only short loops can afford decoding the lead-in.
        if (!eligible || !(durationSeconds > 0 && durationSeconds <= 10) ||
            !(seekSeconds > 0.05 && seekSeconds < durationSeconds))
        {
            return string.Empty;
        }

        return $"trim=start={seekSeconds.ToString("0.###", CultureInfo.InvariantCulture)},setpts=PTS-STARTPTS,";
    }

    internal static bool IsExpectedRealtimeResetWarning(string? line)
    {
        if (string.IsNullOrWhiteSpace(line) ||
            line.IndexOf("time discontinuity detected:", StringComparison.OrdinalIgnoreCase) < 0)
        {
            return false;
        }

        return line.IndexOf("Parsed_realtime", StringComparison.OrdinalIgnoreCase) >= 0 ||
               line.IndexOf("Parsed_arealtime", StringComparison.OrdinalIgnoreCase) >= 0;
    }

    internal static string BuildLiveAudioOutputFilter()
    {
        // Decoder audio packets can legitimately span more than 100 ms at low
        // sample rates. Normalize them to 1024-sample, 48 kHz frames before the
        // managed sample scheduler. PCM delivery follows the movie clock instead
        // of anchoring an independent FFmpeg wall clock after decoder warm-up.
        // Raw PCM has no timestamps. Materialize track start offsets and packet
        // gaps as silence before counting samples against the movie timeline.
        return "aresample=48000:async=1:first_pts=0,asetnsamples=n=1024:p=1";
    }

    public void BeginOfflineRender(int fps, double startTimeSeconds)
    {
        List<FileSession> sessions;
        lock (_lock)
        {
            _offlineRenderEnabled = true;
            _offlineRenderFps = Math.Clamp(fps, 1, 144);
            _offlineRenderTimeSeconds = Math.Max(0, startTimeSeconds);
            sessions = _sessions.Values.ToList();
        }

        foreach (var session in sessions)
        {
            ApplyOfflineRenderSettingsToSession(session);
        }

        ApplySettingsToTempoLayers();
    }

    public void SetOfflineRenderTime(double timeSeconds)
    {
        List<ImageSequenceSession> imageSessions;
        lock (_lock)
        {
            if (!_offlineRenderEnabled)
            {
                return;
            }

            _offlineRenderTimeSeconds = Math.Max(0, timeSeconds);
            imageSessions = _sessions.Values.OfType<ImageSequenceSession>().ToList();
        }

        foreach (var session in imageSessions)
        {
            session.SetOfflineRenderTime(_offlineRenderTimeSeconds);
        }
    }

    public void EndOfflineRender()
    {
        List<FileSession> sessions;
        lock (_lock)
        {
            if (!_offlineRenderEnabled)
            {
                return;
            }

            _offlineRenderEnabled = false;
            _offlineRenderFps = 0;
            sessions = _sessions.Values.ToList();
        }

        foreach (var session in sessions)
        {
            ApplyOfflineRenderSettingsToSession(session);
        }

        ApplySettingsToTempoLayers();
    }

    private void ApplyMasterAudioSettingsToSession(object session)
    {
        if (session is VideoSession videoSession)
        {
            videoSession.SetMasterAudio(_masterVideoAudioEnabled, _masterVideoAudioVolume);
            return;
        }

        if (session is VideoSequenceSession videoSequenceSession)
        {
            videoSequenceSession.SetAudioMaster(_masterVideoAudioEnabled, _masterVideoAudioVolume);
            return;
        }

        if (session is AutoClipSession autoClipSession)
        {
            autoClipSession.SetAudioMaster(_masterVideoAudioEnabled, _masterVideoAudioVolume);
        }
    }

    private void ApplyLiveAudioAnalysisSettingsToSession(object session)
    {
        if (session is VideoSession videoSession)
        {
            videoSession.SetLiveAudioAnalysisEnabled(_liveVideoAudioAnalysisEnabled);
            return;
        }

        if (session is VideoSequenceSession videoSequenceSession)
        {
            videoSequenceSession.SetLiveAudioAnalysisEnabled(_liveVideoAudioAnalysisEnabled);
            return;
        }

        if (session is AutoClipSession autoClipSession)
        {
            autoClipSession.SetLiveAudioAnalysisEnabled(_liveVideoAudioAnalysisEnabled);
        }
    }

    private void ApplyPerformanceSettingsToSession(object session)
    {
        if (session is VideoSession videoSession)
        {
            videoSession.SetPerformanceSettings(_lowContentionMode, _decoderThreadLimit, _videoDecodeFpsLimit);
            videoSession.SetOfflineRenderMode(_offlineRenderEnabled, _offlineRenderFps);
            return;
        }

        if (session is VideoSequenceSession videoSequenceSession)
        {
            videoSequenceSession.SetPerformanceSettings(_lowContentionMode, _decoderThreadLimit, _videoDecodeFpsLimit);
            videoSequenceSession.SetOfflineRenderMode(_offlineRenderEnabled, _offlineRenderFps);
            return;
        }

        if (session is AutoClipSession autoClipSession)
        {
            autoClipSession.SetPerformanceSettings(_lowContentionMode, _decoderThreadLimit, _videoDecodeFpsLimit);
            autoClipSession.SetOfflineRenderMode(_offlineRenderEnabled, _offlineRenderFps);
        }
    }

    private void ApplyOfflineRenderSettingsToSession(FileSession session)
    {
        if (session is ImageSequenceSession imageSession)
        {
            imageSession.SetOfflineRenderMode(_offlineRenderEnabled, _offlineRenderTimeSeconds);
        }
        else if (session is VideoSession videoSession)
        {
            videoSession.SetOfflineRenderMode(_offlineRenderEnabled, _offlineRenderFps);
        }
    }

    public bool TryGetOrAdd(string path, out FileSourceInfo info, out string? error)
    {
        path = DefaultScene.ResolveMediaPath(path);
        info = default;
        error = null;

        if (string.IsNullOrWhiteSpace(path))
        {
            error = "No file path provided.";
            return false;
        }

        if (path.StartsWith("youtube:"))
        {
            string url = path.Substring(8);
            try
            {
                var task = TryCreateYoutubeSource(url);
                task.Wait();
                var result = task.Result;
                if (result.success)
                {
                    info = result.info;
                    return true;
                }
                error = result.error;
                return false;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return false;
            }
        }

        string fullPath;
        try
        {
            fullPath = Path.GetFullPath(path);
        }
        catch
        {
            error = "Invalid file path.";
            return false;
        }

        if (!File.Exists(fullPath))
        {
            error = "File not found.";
            return false;
        }

        lock (_lock)
        {
            if (_sessions.TryGetValue(fullPath, out var existing))
            {
                info = existing.GetInfo();
                return true;
            }
        }

        try
        {
            var session = CreateSession(fullPath);
            ApplyMasterAudioSettingsToSession(session);
            ApplyLiveAudioAnalysisSettingsToSession(session);
            ApplyPerformanceSettingsToSession(session);
            info = session.GetInfo();
            lock (_lock)
            {
                _sessions[fullPath] = session;
            }
            return true;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            Logger.Error($"Failed to load file source: {fullPath}", ex);
            return false;
        }
    }

    public async Task<(bool success, FileSourceInfo info, string? error)> TryCreateYoutubeSource(string url)
    {
        try
        {
            var video = await _youtube.Videos.GetAsync(url).ConfigureAwait(false);
            string title = video.Title;
            string id = video.Id;
            
            // Unique key for session cache
            string key = $"youtube:{id}";

            lock (_lock)
            {
                if (_sessions.TryGetValue(key, out var existing))
                {
                    return (true, existing.GetInfo(), null);
                }
            }

            // Resolver function to get fresh video/audio stream URLs
            Func<Task<VideoSession.ResolvedPlayback>> resolver = async () =>
            {
                var manifest = await _youtube.Videos.Streams.GetManifestAsync(id).ConfigureAwait(false);
                var muxedStream = manifest.GetMuxedStreams().GetWithHighestVideoQuality();
                var videoOnlyStream = manifest.GetVideoStreams().GetWithHighestVideoQuality();
                var audioOnlyStream = manifest.GetAudioOnlyStreams().GetWithHighestBitrate();

                string? videoUrl = videoOnlyStream?.Url ?? muxedStream?.Url;
                if (string.IsNullOrWhiteSpace(videoUrl))
                {
                    throw new Exception("No suitable video stream found.");
                }

                string? audioUrl = audioOnlyStream?.Url ?? muxedStream?.Url;
                return new VideoSession.ResolvedPlayback(videoUrl, audioUrl);
            };

            // Pre-flight check (optional, but ensures we can actually get the URL)
            // Actually, we'll let the session handle it so it retries on restart.
            
            var session = new VideoSession(key, title, loopPlayback: true, resolver);
            ApplyMasterAudioSettingsToSession(session);
            ApplyLiveAudioAnalysisSettingsToSession(session);
            ApplyPerformanceSettingsToSession(session);

            FileSession selectedSession = session;
            lock (_lock)
            {
                if (_sessions.TryGetValue(key, out var existing))
                {
                    selectedSession = existing;
                }
                else
                {
                    _sessions[key] = session;
                }
            }

            if (!ReferenceEquals(selectedSession, session))
            {
                session.Dispose();
            }

            return (true, selectedSession.GetInfo(), null);
        }
        catch (Exception ex)
        {
            Logger.Error($"Failed to create YouTube source: {url}", ex);
            return (false, default, ex.Message);
        }
    }

    public bool TryCreateVideoSequence(IReadOnlyList<string> paths, out VideoSequenceSession? session, out string? error)
    {
        session = null;
        error = null;

        if (paths == null || paths.Count == 0)
        {
            error = "No video files selected.";
            return false;
        }

        var normalized = new List<string>(paths.Count);
        foreach (var path in paths)
        {
            if (string.IsNullOrWhiteSpace(path))
            {
                continue;
            }

            if (!TryNormalizePath(path, out var fullPath))
            {
                error = "Invalid file path.";
                return false;
            }

            if (!File.Exists(fullPath))
            {
                error = $"File not found: {fullPath}";
                return false;
            }

            string extension = Path.GetExtension(fullPath);
            if (!VideoExtensions.Contains(extension))
            {
                error = $"Video sequences only support video files. ({Path.GetFileName(fullPath)})";
                return false;
            }

            bool duplicate = normalized.Any(existing =>
                string.Equals(existing, fullPath, StringComparison.OrdinalIgnoreCase));
            if (!duplicate)
            {
                normalized.Add(fullPath);
            }
        }

        if (normalized.Count == 0)
        {
            error = "No valid video files selected.";
            return false;
        }

        session = new VideoSequenceSession(normalized);
        ApplyMasterAudioSettingsToSession(session);
        ApplyLiveAudioAnalysisSettingsToSession(session);
        ApplyPerformanceSettingsToSession(session);
        return true;
    }

    internal VideoSequenceSession CreateMoviePlaylist(MoviePlaylistSettings settings)
    {
        var session = new VideoSequenceSession(settings.Movies.Select(movie => movie.FilePath).ToArray(), settings);
        ApplyMasterAudioSettingsToSession(session);
        ApplyLiveAudioAnalysisSettingsToSession(session);
        ApplyPerformanceSettingsToSession(session);
        return session;
    }

    public bool TryCreateAutoClip(
        IReadOnlyList<string>? paths,
        double minClipSeconds,
        double maxClipSeconds,
        double minDelaySeconds,
        double maxDelaySeconds,
        out AutoClipSession? session,
        out string? error)
    {
        session = null;
        if (!TryNormalizeAutoClipPaths(paths, out var normalized, out error)) return false;
        session = new AutoClipSession(normalized, minClipSeconds, maxClipSeconds, minDelaySeconds, maxDelaySeconds);
        ApplyMasterAudioSettingsToSession(session);
        ApplyLiveAudioAnalysisSettingsToSession(session);
        ApplyPerformanceSettingsToSession(session);
        return true;
    }

    internal static bool TryNormalizeAutoClipPaths(IReadOnlyList<string>? paths, out List<string> normalized, out string? error)
    {
        error = null;
        normalized = new List<string>();

        foreach (string path in paths ?? Array.Empty<string>())
        {
            if (string.IsNullOrWhiteSpace(path))
            {
                continue;
            }

            if (!TryNormalizePath(path, out string fullPath))
            {
                error = "Invalid file path.";
                return false;
            }

            if (!File.Exists(fullPath))
            {
                error = $"File not found: {fullPath}";
                return false;
            }

            if (!VideoExtensions.Contains(Path.GetExtension(fullPath)))
            {
                error = $"AutoClip only supports video files. ({Path.GetFileName(fullPath)})";
                return false;
            }

            if (!normalized.Any(existing => string.Equals(existing, fullPath, StringComparison.OrdinalIgnoreCase)))
            {
                normalized.Add(fullPath);
            }
        }

        return true;
    }

    public bool RestartVideo(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return false;
        }

        // Check if it's a YouTube key
        if (path.StartsWith("youtube:"))
        {
            FileSession? session;
            lock (_lock)
            {
                _sessions.TryGetValue(path, out session);
            }
            if (session is VideoSession video)
            {
                video.RestartPlayback();
                return true;
            }
            return false;
        }

        if (!TryNormalizePath(path, out var fullPath))
        {
            return false;
        }

        FileSession? fsSession;
        lock (_lock)
        {
            _sessions.TryGetValue(fullPath, out fsSession);
        }

        if (fsSession is VideoSession vid)
        {
            vid.RestartPlayback();
            return true;
        }

        return false;
    }

    public bool SetVideoPaused(string path, bool paused)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return false;
        }

        if (TryResolveVideoSession(path, out var session))
        {
            session.SetPlaybackPaused(paused);
            return true;
        }

        return false;
    }

    public bool SeekVideo(string path, double normalizedPosition)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return false;
        }

        if (TryResolveVideoSession(path, out var session))
        {
            session.SeekNormalized(normalizedPosition);
            return true;
        }

        return false;
    }

    public bool TryGetVideoPlaybackState(string path, out VideoPlaybackState playbackState)
    {
        playbackState = default;

        if (string.IsNullOrWhiteSpace(path))
        {
            return false;
        }

        if (TryResolveVideoSession(path, out var session))
        {
            return session.TryGetPlaybackState(out playbackState);
        }

        return false;
    }

    public bool MixOfflineVideoAudioFrame(string path, Span<float> destination)
    {
        return !string.IsNullOrWhiteSpace(path) &&
               TryResolveVideoSession(path, out var session) &&
               session.MixOfflineAudioFrame(destination);
    }

    public int MixLiveVideoAudioSamples(string path, Span<float> destination)
    {
        return !string.IsNullOrWhiteSpace(path) &&
               TryResolveVideoSession(path, out var session)
            ? session.MixLiveAudioSamples(destination)
            : 0;
    }

    private bool TryResolveVideoSession(string path, out VideoSession session)
    {
        session = null!;
        FileSession? fileSession = null;
        lock (_lock)
        {
            if (!_sessions.TryGetValue(path, out fileSession))
            {
                if (!path.StartsWith("youtube:", StringComparison.OrdinalIgnoreCase) &&
                    TryNormalizePath(path, out var fullPath))
                {
                    _sessions.TryGetValue(fullPath, out fileSession);
                }
            }
        }

        if (fileSession is VideoSession directSession)
        {
            session = directSession;
            return true;
        }

        if (!path.StartsWith("youtube:", StringComparison.OrdinalIgnoreCase) &&
            TryNormalizePath(path, out var normalizedPath) &&
            TryGetOrAdd(normalizedPath, out _, out _))
        {
            lock (_lock)
            {
                _sessions.TryGetValue(normalizedPath, out fileSession);
            }

            if (fileSession is VideoSession recoveredSession)
            {
                session = recoveredSession;
                return true;
            }
        }

        return false;
    }

    public bool SetVideoAudioEnabled(string path, bool enabled)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return false;
        }

        FileSession? session = null;
        lock (_lock)
        {
            if (!_sessions.TryGetValue(path, out session))
            {
                if (!path.StartsWith("youtube:", StringComparison.OrdinalIgnoreCase) &&
                    TryNormalizePath(path, out var fullPath))
                {
                    _sessions.TryGetValue(fullPath, out session);
                }
            }
        }

        if (session is VideoSession videoSession)
        {
            videoSession.SetAudioEnabled(enabled);
            return true;
        }

        if (!path.StartsWith("youtube:", StringComparison.OrdinalIgnoreCase) &&
            TryNormalizePath(path, out var normalizedPath) &&
            TryGetOrAdd(normalizedPath, out _, out _))
        {
            lock (_lock)
            {
                _sessions.TryGetValue(normalizedPath, out session);
            }

            if (session is VideoSession recoveredVideoSession)
            {
                recoveredVideoSession.SetAudioEnabled(enabled);
                return true;
            }
        }

        return false;
    }

    public bool SetVideoAudioVolume(string path, double volume)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return false;
        }

        double clamped = Math.Clamp(volume, 0, 1);
        FileSession? session = null;
        lock (_lock)
        {
            if (!_sessions.TryGetValue(path, out session))
            {
                if (!path.StartsWith("youtube:", StringComparison.OrdinalIgnoreCase) &&
                    TryNormalizePath(path, out var fullPath))
                {
                    _sessions.TryGetValue(fullPath, out session);
                }
            }
        }

        if (session is VideoSession videoSession)
        {
            videoSession.SetAudioVolume(clamped);
            return true;
        }

        if (!path.StartsWith("youtube:", StringComparison.OrdinalIgnoreCase) &&
            TryNormalizePath(path, out var normalizedPath) &&
            TryGetOrAdd(normalizedPath, out _, out _))
        {
            lock (_lock)
            {
                _sessions.TryGetValue(normalizedPath, out session);
            }

            if (session is VideoSession recoveredVideoSession)
            {
                recoveredVideoSession.SetAudioVolume(clamped);
                return true;
            }
        }

        return false;
    }

    public FileCaptureFrame? CaptureFrame(string path, int targetWidth, int targetHeight, FitMode fitMode, bool includeSource = false)
    {
        if (string.IsNullOrWhiteSpace(path) || targetWidth <= 0 || targetHeight <= 0)
        {
            return null;
        }

        FileSession? session;
        lock (_lock)
        {
            // Direct lookup first (handles youtube keys)
            if (!_sessions.TryGetValue(path, out session))
            {
                // Try normalizing path if not found
                if (TryNormalizePath(path, out var fullPath))
                {
                     _sessions.TryGetValue(fullPath, out session);
                }
            }
        }

        if (session == null)
        {
            // Auto-load local files if missing
            if (!path.StartsWith("youtube:") && TryNormalizePath(path, out var fullPath))
            {
                 if (TryGetOrAdd(fullPath, out _, out _))
                 {
                    lock (_lock)
                    {
                        _sessions.TryGetValue(fullPath, out session);
                    }
                 }
            }
        }

        return session?.CaptureFrame(targetWidth, targetHeight, fitMode, includeSource);
    }

    internal double? GetVideoPlaybackOffsetSecondsForDiagnostics(string path)
    {
        if (!TryNormalizePath(path, out string fullPath))
        {
            return null;
        }

        lock (_lock)
        {
            return _sessions.TryGetValue(fullPath, out FileSession? session) && session is VideoSession videoSession
                ? videoSession.GetPlaybackOffsetSecondsForDiagnostics()
                : null;
        }
    }

    internal double? GetVideoPlaybackBaseOffsetSecondsForDiagnostics(string path)
    {
        if (!TryNormalizePath(path, out string fullPath))
        {
            return null;
        }

        lock (_lock)
        {
            return _sessions.TryGetValue(fullPath, out FileSession? session) && session is VideoSession videoSession
                ? videoSession.GetPlaybackBaseOffsetSecondsForDiagnostics()
                : null;
        }
    }

    public FileCaptureState GetState(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return FileCaptureState.Error;
        }

        FileSession? session = null;
        lock (_lock)
        {
             if (!_sessions.TryGetValue(path, out session))
             {
                 if (TryNormalizePath(path, out var fullPath))
                 {
                     _sessions.TryGetValue(fullPath, out session);
                 }
             }
        }
        
        return session?.State ?? FileCaptureState.Error;
    }

    public FileSourceKind? GetKind(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return null;
        }

        FileSession? session = null;
        lock (_lock)
        {
            if (!_sessions.TryGetValue(path, out session) &&
                TryNormalizePath(path, out var fullPath))
            {
                _sessions.TryGetValue(fullPath, out session);
            }
        }

        if (session != null)
        {
            return session.Kind;
        }

        if (path.StartsWith("youtube:", StringComparison.OrdinalIgnoreCase) || IsVideoPath(path))
        {
            return FileSourceKind.Video;
        }

        return null;
    }

    internal bool IsStreamingSource(string path)
    {
        FileSession? session = FindSession(path);
        return session is VideoSession;
    }

    internal int? GetResidentFrameBufferCountForDiagnostics(string path)
    {
        FileSession? session = FindSession(path);
        return session switch
        {
            ImageSequenceSession imageSession => imageSession.ResidentFrameBufferCount,
            VideoSession videoSession => videoSession.GetResidentFrameBufferCountForDiagnostics(),
            _ => null
        };
    }

    private FileSession? FindSession(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return null;
        }

        lock (_lock)
        {
            if (_sessions.TryGetValue(path, out var session))
            {
                return session;
            }

            if (TryNormalizePath(path, out var fullPath) &&
                _sessions.TryGetValue(fullPath, out session))
            {
                return session;
            }
        }

        return null;
    }

    public void Remove(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return;
        }

        string key = path;
        if (!path.StartsWith("youtube:") && TryNormalizePath(path, out var fullPath))
        {
            key = fullPath;
        }

        FileSession? session;
        lock (_lock)
        {
            if (!_sessions.TryGetValue(key, out session))
            {
                return;
            }
            _sessions.Remove(key);
        }

        session.Dispose();
    }

    public void Clear()
    {
        DisposeTempoLayers();
        List<FileSession> sessions;
        lock (_lock)
        {
            sessions = _sessions.Values.ToList();
            _sessions.Clear();
        }

        foreach (var session in sessions)
        {
            try
            {
                session.Dispose();
            }
            catch (Exception ex)
            {
                Logger.Warn($"Failed to dispose media session {session.DisplayName}: {ex.Message}");
            }
        }

    }

    public void Dispose() => Clear();

    private static FileSession CreateSession(string path)
    {
        string extension = Path.GetExtension(path);
        bool isGif = string.Equals(extension, ".gif", StringComparison.OrdinalIgnoreCase);
        if (VideoExtensions.Contains(extension) || isGif)
        {
            // Animated GIFs can contain hundreds or thousands of frames. Loading every
            // frame through WPF's BitmapDecoder expands the entire animation into BGRA
            // memory on the caller (normally UI) thread. Stream them through the same
            // bounded ffmpeg pipeline as video while retaining their GIF identity in
            // the UI and config model.
            return new VideoSession(
                path,
                System.IO.Path.GetFileName(path),
                loopPlayback: true,
                sourceKind: isGif ? FileSourceKind.Gif : FileSourceKind.Video);
        }

        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        var decoder = BitmapDecoder.Create(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
        return new ImageSequenceSession(path, decoder.Frames.Take(1).ToList(), useDelays: false);
    }

    private static bool TryNormalizePath(string path, out string fullPath)
    {
        try
        {
            fullPath = Path.GetFullPath(path);
            return true;
        }
        catch
        {
            fullPath = string.Empty;
            return false;
        }
    }

    private abstract class FileSession : IDisposable
    {
        protected FileSession(string path, string displayName, int width, int height)
        {
            Path = path;
            DisplayName = displayName;
            Width = width;
            Height = height;
        }

        public string Path { get; }
        public string DisplayName { get; }
        public int Width { get; protected set; }
        public int Height { get; protected set; }
        public abstract FileSourceKind Kind { get; }
        public virtual FileCaptureState State => FileCaptureState.Ready;

        public FileSourceInfo GetInfo() => new(Path, DisplayName, Width, Height, Kind);

        public abstract FileCaptureFrame? CaptureFrame(int targetWidth, int targetHeight, FitMode fitMode, bool includeSource);

        public abstract void Dispose();
    }

    private sealed class ImageSequenceSession : FileSession
    {
        private readonly FrameData[] _frames;
        private readonly double[] _frameEndTimesMs;
        private readonly double _totalDurationMs;
        private readonly Stopwatch _clock = Stopwatch.StartNew();
        private bool _offlineRenderEnabled;
        private double _offlineRenderTimeSeconds;
        private double _offlineTimelineStartSeconds;
        private double _offlineSequenceStartMilliseconds;
        private byte[]? _downscaledBuffer;
        private int _cachedTargetWidth = -1;
        private int _cachedTargetHeight = -1;
        private FitMode _cachedFitMode = FitMode.Fill;
        private int _cachedFrameIndex = -1;

        public ImageSequenceSession(string path, IReadOnlyList<BitmapFrame> frames, bool useDelays)
            : base(path, System.IO.Path.GetFileName(path), 0, 0)
        {
            if (frames.Count == 0)
            {
                throw new InvalidOperationException("Image file contains no frames.");
            }

            _frames = new FrameData[frames.Count];
            _frameEndTimesMs = new double[frames.Count];

            double totalMs = 0;
            for (int i = 0; i < frames.Count; i++)
            {
                var frame = frames[i];
                var frameData = BuildFrameData(frame);
                if (i == 0)
                {
                    Width = frameData.Width;
                    Height = frameData.Height;
                }

                double delayMs = useDelays ? GetFrameDelayMs(frame) : double.MaxValue;
                if (!useDelays && frames.Count == 1)
                {
                    delayMs = double.MaxValue;
                }

                totalMs = SafeAdd(totalMs, delayMs);
                _frames[i] = frameData;
                _frameEndTimesMs[i] = totalMs;
            }

            _totalDurationMs = useDelays && frames.Count > 1 ? totalMs : double.MaxValue;
        }

        public override FileSourceKind Kind => _frames.Length > 1 ? FileSourceKind.Gif : FileSourceKind.Image;
        internal int ResidentFrameBufferCount => _frames.Length;

        public override FileCaptureFrame? CaptureFrame(int targetWidth, int targetHeight, FitMode fitMode, bool includeSource)
        {
            if (targetWidth <= 0 || targetHeight <= 0)
            {
                return null;
            }

            int frameIndex = _frames.Length == 1 ? 0 : GetCurrentFrameIndex();
            var frame = _frames[frameIndex];

            int downscaledLength = targetWidth * targetHeight * 4;
            if (_downscaledBuffer == null || _downscaledBuffer.Length != downscaledLength)
            {
                _downscaledBuffer = new byte[downscaledLength];
                _cachedTargetWidth = -1;
            }

            bool canReuseDownscaled = _cachedTargetWidth == targetWidth &&
                                      _cachedTargetHeight == targetHeight &&
                                      _cachedFitMode == fitMode &&
                                      _cachedFrameIndex == frameIndex;
            if (!canReuseDownscaled)
            {
                Downscale(frame.Buffer, frame.Width, frame.Height, _downscaledBuffer, targetWidth, targetHeight, fitMode);
                _cachedTargetWidth = targetWidth;
                _cachedTargetHeight = targetHeight;
                _cachedFitMode = fitMode;
                _cachedFrameIndex = frameIndex;
            }

            return new FileCaptureFrame(_downscaledBuffer, targetWidth, targetHeight,
                includeSource ? frame.Buffer : null,
                frame.Width,
                frame.Height);
        }

        public override void Dispose()
        {
            // No unmanaged resources to clean up.
        }

        public void SetOfflineRenderMode(bool enabled, double timeSeconds)
        {
            if (enabled && !_offlineRenderEnabled)
            {
                _offlineTimelineStartSeconds = Math.Max(0, timeSeconds);
                _offlineSequenceStartMilliseconds = _clock.Elapsed.TotalMilliseconds;
            }

            _offlineRenderEnabled = enabled;
            _offlineRenderTimeSeconds = Math.Max(0, timeSeconds);
        }

        public void SetOfflineRenderTime(double timeSeconds)
        {
            if (_offlineRenderEnabled)
            {
                _offlineRenderTimeSeconds = Math.Max(0, timeSeconds);
            }
        }

        private int GetCurrentFrameIndex()
        {
            if (_frames.Length == 1)
            {
                return 0;
            }

            double elapsedMs = _offlineRenderEnabled
                ? _offlineSequenceStartMilliseconds +
                  (Math.Max(0, _offlineRenderTimeSeconds - _offlineTimelineStartSeconds) * 1000.0)
                : _clock.Elapsed.TotalMilliseconds;
            double mod = _totalDurationMs <= 0 ? 0 : elapsedMs % _totalDurationMs;
            for (int i = 0; i < _frameEndTimesMs.Length; i++)
            {
                if (mod <= _frameEndTimesMs[i])
                {
                    return i;
                }
            }

            return _frames.Length - 1;
        }

        private static FrameData BuildFrameData(BitmapSource source)
        {
            BitmapSource frame = source.Format == PixelFormats.Bgra32
                ? source
                : new FormatConvertedBitmap(source, PixelFormats.Bgra32, null, 0);

            int width = frame.PixelWidth;
            int height = frame.PixelHeight;
            int stride = width * 4;
            var buffer = new byte[stride * height];
            frame.CopyPixels(buffer, stride, 0);
            return new FrameData(buffer, width, height);
        }

        private static double GetFrameDelayMs(BitmapFrame frame)
        {
            const int defaultDelay = 10;
            int delay = defaultDelay;
            if (frame.Metadata is BitmapMetadata metadata && metadata.ContainsQuery("/grctlext/Delay"))
            {
                try
                {
                    object? value = metadata.GetQuery("/grctlext/Delay");
                    if (value is ushort delayValue)
                    {
                        delay = delayValue;
                    }
                    else if (value is int delayInt)
                    {
                        delay = delayInt;
                    }
                }
                catch
                {
                    delay = defaultDelay;
                }
            }

            if (delay <= 0)
            {
                delay = defaultDelay;
            }

            return delay * 10d;
        }

        private static double SafeAdd(double current, double delta)
        {
            if (double.IsInfinity(current) || double.IsInfinity(delta))
            {
                return double.MaxValue;
            }

            double next = current + delta;
            return double.IsInfinity(next) ? double.MaxValue : next;
        }
    }

    private sealed partial class VideoSession : FileSession, IAutoClipPlayback
    {
        internal readonly struct VideoProbeInfo
        {
            public VideoProbeInfo(
                int width,
                int height,
                double durationSeconds,
                string? codecName = null,
                bool hasAlpha = false,
                double frameRate = 0,
                MovieSubtitleTrack[]? subtitleTracks = null,
                MovieAudioTrack[]? audioTracks = null)
            {
                Width = width;
                Height = height;
                DurationSeconds = durationSeconds;
                CodecName = codecName ?? string.Empty;
                HasAlpha = hasAlpha;
                FrameRate = double.IsFinite(frameRate) && frameRate > 0 ? frameRate : 0;
                SubtitleTracks = subtitleTracks ?? Array.Empty<MovieSubtitleTrack>();
                AudioTracks = audioTracks ?? Array.Empty<MovieAudioTrack>();
            }

            public int Width { get; }
            public int Height { get; }
            public double DurationSeconds { get; }
            public string CodecName { get; }
            public bool HasAlpha { get; }
            public double FrameRate { get; }
            public MovieSubtitleTrack[] SubtitleTracks { get; }
            public MovieAudioTrack[] AudioTracks { get; }
        }

        public readonly struct ResolvedPlayback
        {
            public ResolvedPlayback(string videoUrl, string? audioUrl)
            {
                VideoUrl = videoUrl;
                AudioUrl = audioUrl;
            }

            public string VideoUrl { get; }
            public string? AudioUrl { get; }
        }

        private readonly bool _loopPlayback;
        private string? _subtitlePath;
        private int? _subtitleTrack;
        private double _subtitleDelaySeconds;
        private double _subtitleFilterSeekSeconds;
        private long _subtitleTimingVersion;
        private readonly object _subtitleTimingLock = new();
        private bool _subtitleTimingUpdateScheduled;
        private Process? _subtitleTimingCommandProcess;
        private TaskCompletionSource<int>? _subtitleTimingCommandReply;
        private volatile bool _subtitleTimingRetired;
        private int _audioTrack;
        internal void ConfigureAudioTrack(int track) => _audioTrack = Math.Max(0, track);
        internal void ConfigureSubtitles(string? path, int? track, double delaySeconds = 0)
        {
            _subtitlePath = path;
            _subtitleTrack = track;
            Volatile.Write(ref _subtitleDelaySeconds, MoviePlaylistSettings.NormalizeSubtitleDelay(delaySeconds));
        }
        internal void SetSubtitleDelay(double seconds)
        {
            seconds = MoviePlaylistSettings.NormalizeSubtitleDelay(seconds);
            if (Volatile.Read(ref _subtitleDelaySeconds) == seconds) return;
            Volatile.Write(ref _subtitleDelaySeconds, seconds);
            Interlocked.Increment(ref _subtitleTimingVersion);
            if (HasSubtitles) ScheduleSubtitleTimingUpdate();
        }

        private void ScheduleSubtitleTimingUpdate()
        {
            lock (_subtitleTimingLock)
            {
                if (_subtitleTimingUpdateScheduled || _isDisposed || _subtitleTimingRetired) return;
                _subtitleTimingUpdateScheduled = true;
            }
            _ = Task.Run(async () =>
            {
                while (true)
                {
                    long version = Volatile.Read(ref _subtitleTimingVersion);
                    TaskCompletionSource<int>? commandReply = null;
                    try
                    {
                        if (!_isDisposed && !_subtitleTimingRetired && HasSubtitles)
                        {
                            if (_playbackPaused && _allowPausedPreview)
                            {
                                // Refresh only the held still; keep its clock and audio state.
                                StopVideoPipeline(preserveReadyFrame: true);
                                if (!_isDisposed && !_subtitleTimingRetired && _playbackPaused && _videoPlaybackUrl != null)
                                    StartVideoDecodeWorker(_videoPlaybackUrl, GetEstimatedPlaybackOffsetSeconds());
                            }
                            else
                            {
                                Process? process;
                                double seekSeconds;
                                lock (_videoPipelineLock)
                                {
                                    process = _process;
                                    seekSeconds = _subtitleFilterSeekSeconds;
                                    if (process != null)
                                    {
                                        commandReply = new(TaskCreationOptions.RunContinuationsAsynchronously);
                                        lock (_subtitleTimingLock)
                                        {
                                            _subtitleTimingCommandProcess = process;
                                            _subtitleTimingCommandReply = commandReply;
                                        }
                                    }
                                }
                                if (process != null)
                                {
                                    string expression = MoviePlaylistSettings.BuildSubtitleClockExpression(seekSeconds, Volatile.Read(ref _subtitleDelaySeconds));
                                    await process.StandardInput.WriteLineAsync($"csetpts@lifeviz_subtitles -1 expr {expression}").ConfigureAwait(false);
                                    await process.StandardInput.FlushAsync().ConfigureAwait(false);
                                    // Only one command may be in flight. Held/repeated
                                    // clicks collapse to the newest offset while it applies.
                                    int result = await commandReply!.Task.WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false);
                                    if (result != 0) throw new InvalidOperationException($"FFmpeg rejected the subtitle timing command ({result}).");
                                }
                            }
                        }
                    }
                    catch (Exception ex)
                    {
                        // Retirement can close stdin while a nudge is pending. The next
                        // decoder always starts with the latest saved offset.
                        if (!_isDisposed && !_subtitleTimingRetired && commandReply?.Task.IsCanceled != true)
                            Logger.Warn($"Could not send subtitle timing adjustment for {DisplayName}: {ex.Message}");
                    }
                    lock (_subtitleTimingLock)
                    {
                        _subtitleTimingCommandProcess = null;
                        _subtitleTimingCommandReply = null;
                        if (version != Volatile.Read(ref _subtitleTimingVersion) && !_isDisposed && !_subtitleTimingRetired) continue;
                        _subtitleTimingUpdateScheduled = false;
                        return;
                    }
                }
            });
        }

        private void CancelSubtitleTimingCommand(Process? process)
        {
            lock (_subtitleTimingLock)
                if (process != null && ReferenceEquals(_subtitleTimingCommandProcess, process))
                    _subtitleTimingCommandReply?.TrySetCanceled();
        }

        internal (long videoGeneration, long audioGeneration, int? videoPid, int? audioPid) GetSubtitlePipelineStateForSmoke()
        {
            long videoGeneration;
            int? videoPid;
            lock (_videoPipelineLock) { videoGeneration = _videoPipelineGeneration; videoPid = _process?.Id; }
            lock (_audioLock) { return (videoGeneration, _audioPipelineGeneration, videoPid, _audioDecodeProcess?.Id); }
        }
        internal bool HasSubtitles => _subtitlePath != null;
        private bool _allowPausedPreview;
        internal void EnablePausedPreview() => _allowPausedPreview = true;
        private readonly double? _maxDecodeDurationSeconds;
        private readonly bool _ownerControlsLivePlaybackActivation;
        private readonly FileSourceKind _sourceKind;
        private readonly Func<Task<ResolvedPlayback>>? _urlResolver;
        private readonly object _audioLock = new();
        private readonly object _videoPipelineLock = new();
        private Process? _process;
        private Process? _audioDecodeProcess;
        private CancellationTokenSource? _cts;
        private Task? _workerTask;
        private long _videoPipelineGeneration;
        private CancellationTokenSource? _audioDecodeCts;
        private Task? _audioDecodeTask;
        private long _audioPipelineGeneration;
        private WaveOutEvent? _audioOutput;
        private BufferedWaveProvider? _audioBuffer;
        private const int LiveAudioAnalysisBufferCapacity = 4800;
        private readonly object _liveAudioAnalysisLock = new();
        private readonly float[] _liveAudioAnalysisBuffer = new float[LiveAudioAnalysisBufferCapacity];
        private int _liveAudioAnalysisReadIndex;
        private int _liveAudioAnalysisWriteIndex;
        private int _liveAudioAnalysisCount;
        private bool _liveAudioAnalysisEnabled;
        private readonly Stopwatch _playbackClock = new();
        private double _playbackBaseOffsetSeconds;
        private double _pausedOffsetSeconds;
        private volatile bool _playbackPaused;
        private bool _livePlaybackActivationPending;
        private long _livePlaybackActivationBaselineFrameToken;
        private bool _audioEnabled;
        private volatile bool _isDisposed;
        private bool _masterAudioEnabled = true;
        private double _masterAudioVolume = 1.0;
        private double _sourceAudioVolume = 1.0;
        private double _estimatedDurationSeconds;
        private string? _videoPlaybackUrl;
        private string? _audioPlaybackUrl;
        // Buffers
        private const int MaxQueuedOfflineRawFrames = 16;
        private const int MaxQueuedLiveRawFrames = 2;
        private long _firstDecodedFrameTimestamp;
        private const int ParallelDownscalePixelThreshold = 640 * 360;
        private byte[]? _readyDownscaled;   // Ready for UI
        private byte[]? _readyRaw;          // Ready for UI (Source)
        private long _readyFrameToken;
        private long _readyFramePublishTimestamp;
        private readonly Queue<byte[]> _pendingRawFrames = new();
        private readonly Stack<byte[]> _rawFramePool = new();

        private readonly object _lock = new();
        private volatile bool _hasError;
        private volatile bool _ended;
        private string? _errorMessage;
        private bool _preferNativeProcessFrames;
        private bool _lowContentionMode;
        private int _decoderThreadLimit;
        private int _videoDecodeFpsLimit;
        private volatile bool _offlineRenderEnabled;
        private volatile int _offlineRenderFps;
        private long _offlineFramesConsumed;
        private double _offlineStartOffsetSeconds;
        private readonly object _offlineAudioLock = new();
        private Process? _offlineAudioProcess;
        private Stream? _offlineAudioStream;
        private byte[]? _offlineAudioReadBuffer;
        private long _offlineAudioGeneration;
        private bool _offlineAudioUnavailable;

        private int _nativeWidth;
        private int _nativeHeight;
        private double _sourceFrameRate;
        private string? _preferredVideoDecoder;
        private bool _sourceHasAlpha;
        private bool _sourceHasAudio;
        private int _processWidth;
        private int _processHeight;
        private bool _processProducesExactTargetFrames;
        private FitMode _processOutputFitMode = FitMode.Fill;
        
        // Capture State tracking
        private int _readyWidth;
        private int _readyHeight;
        private int _readyDownscaledWidth;
        private int _readyDownscaledHeight;
        private Task _initializationTask = Task.CompletedTask;
        private bool _offlineInitializationWaitWarningLogged;
        public VideoSession(
            string path,
            string displayName,
            bool loopPlayback,
            Func<Task<ResolvedPlayback>>? urlResolver = null,
            VideoProbeInfo? cachedProbe = null,
            double? maxDecodeDurationSeconds = null,
            bool ownerControlsLivePlaybackActivation = false,
            FileSourceKind sourceKind = FileSourceKind.Video)
            : base(path, displayName, 0, 0)
        {
            _loopPlayback = loopPlayback;
            _maxDecodeDurationSeconds = maxDecodeDurationSeconds.HasValue &&
                                        double.IsFinite(maxDecodeDurationSeconds.Value)
                ? Math.Max(0.05, maxDecodeDurationSeconds.Value)
                : null;
            _ownerControlsLivePlaybackActivation = ownerControlsLivePlaybackActivation;
            _livePlaybackActivationPending = true;
            _sourceKind = sourceKind;
            _urlResolver = urlResolver;

            if (_urlResolver == null)
            {
                if (cachedProbe.HasValue)
                {
                    InitializeSync(path, cachedProbe);
                }
                else
                {
                    // The source can enter the scene immediately in Pending state. Metadata
                    // probing is shared and bounded, and no longer blocks the WPF/UI caller.
                    _initializationTask = InitializeLocalAsync(path);
                }
            }
            else
            {
                // Remote/Async: Initialize background
                _initializationTask = RunBackgroundLongRunning(
                    () => InitializeAsync().GetAwaiter().GetResult(),
                    "LifeViz.VideoInitialize");
            }
        }

        // Constructor for legacy usage
        public VideoSession(
            string path,
            bool loopPlayback,
            VideoProbeInfo? cachedProbe = null,
            double? maxDecodeDurationSeconds = null,
            bool ownerControlsLivePlaybackActivation = false)
            : this(
                path,
                System.IO.Path.GetFileName(path),
                loopPlayback,
                null,
                cachedProbe,
                maxDecodeDurationSeconds,
                ownerControlsLivePlaybackActivation,
                FileSourceKind.Video)
        {
        }

        private async Task InitializeLocalAsync(string path)
        {
            try
            {
                VideoProbeInfo? probe = await GetVideoProbeAsync(path).ConfigureAwait(false);
                if (_isDisposed)
                {
                    return;
                }

                if (!probe.HasValue)
                {
                    _hasError = true;
                    _errorMessage = "Failed to probe video dimensions.";
                    Logger.Error($"{_errorMessage} {path}");
                    return;
                }

                InitializeSync(path, probe);
            }
            catch (Exception ex)
            {
                if (_isDisposed)
                {
                    return;
                }

                _hasError = true;
                _errorMessage = ex.Message;
                Logger.Error($"Failed to initialize video session: {path}", ex);
            }
        }

        private void InitializeSync(string path, VideoProbeInfo? cachedProbe)
        {
            try
            {
                if (_isDisposed)
                {
                    return;
                }

                Logger.Info($"Initializing local video: {path}");

                VideoProbeInfo probe;
                if (cachedProbe.HasValue)
                {
                    probe = cachedProbe.Value;
                }
                else if (!TryWaitForVideoProbe(path, out probe))
                {
                    _hasError = true;
                    _errorMessage = "Failed to probe video dimensions.";
                    Logger.Error(_errorMessage);
                    return;
                }

                ApplyVideoProbe(probe);
                
                ConfigureDimensions();
                _videoPlaybackUrl = path;
                _audioPlaybackUrl = path;
                double startOffsetSeconds;
                bool startPaused;
                lock (_audioLock)
                {
                    _estimatedDurationSeconds = probe.DurationSeconds;
                    startOffsetSeconds = NormalizeOffsetNoLock(_pausedOffsetSeconds);
                    _pausedOffsetSeconds = startOffsetSeconds;
                    _playbackBaseOffsetSeconds = startOffsetSeconds;
                    startPaused = _playbackPaused;
                    ResetOrStartPlaybackClockNoLock(startPaused, _offlineRenderEnabled);
                }

                if (!startPaused)
                {
                    RefreshAudioPlayback();
                }
            }
            catch (Exception ex)
            {
                _hasError = true;
                Logger.Error($"Failed to initialize video session: {ex.Message}", ex);
            }
        }

        private async Task InitializeAsync(
            CancellationToken cancellationToken = default,
            long? pipelineGeneration = null)
        {
            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (_isDisposed ||
                    (pipelineGeneration.HasValue && !IsCurrentVideoPipeline(pipelineGeneration.Value)))
                {
                    return;
                }

                string targetVideoUrl = Path;
                string? targetAudioUrl = Path;
                if (_urlResolver != null)
                {
                    Logger.Info($"Resolving URL for: {DisplayName}...");
                    var resolved = await _urlResolver();
                    cancellationToken.ThrowIfCancellationRequested();
                    if (_isDisposed ||
                        (pipelineGeneration.HasValue && !IsCurrentVideoPipeline(pipelineGeneration.Value)))
                    {
                        return;
                    }
                    targetVideoUrl = resolved.VideoUrl;
                    targetAudioUrl = resolved.AudioUrl;
                    Logger.Info($"Resolved video URL: {targetVideoUrl}");
                    if (!string.IsNullOrWhiteSpace(targetAudioUrl))
                    {
                        Logger.Info($"Resolved audio URL for {DisplayName}.");
                    }
                    else
                    {
                        Logger.Warn($"No audio URL resolved for {DisplayName}.");
                    }
                }

                Logger.Info($"Probing video: {targetVideoUrl}");
                if (!TryWaitForVideoProbe(targetVideoUrl, out VideoProbeInfo probe))
                {
                    if (_isDisposed ||
                        (pipelineGeneration.HasValue && !IsCurrentVideoPipeline(pipelineGeneration.Value)))
                    {
                        return;
                    }

                    _hasError = true;
                    _errorMessage = "Failed to probe video dimensions.";
                    Logger.Error(_errorMessage);
                    return;
                }
                cancellationToken.ThrowIfCancellationRequested();
                if (_isDisposed ||
                    (pipelineGeneration.HasValue && !IsCurrentVideoPipeline(pipelineGeneration.Value)))
                {
                    return;
                }

                ApplyVideoProbe(probe);
                Logger.Info($"Probe success: {_nativeWidth}x{_nativeHeight}");

                ConfigureDimensions();
                _videoPlaybackUrl = targetVideoUrl;
                _audioPlaybackUrl = targetAudioUrl;
                double startOffsetSeconds;
                bool startPaused;
                lock (_audioLock)
                {
                    _estimatedDurationSeconds = probe.DurationSeconds;
                    startOffsetSeconds = NormalizeOffsetNoLock(_pausedOffsetSeconds);
                    _pausedOffsetSeconds = startOffsetSeconds;
                    _playbackBaseOffsetSeconds = startOffsetSeconds;
                    startPaused = _playbackPaused;
                    ResetOrStartPlaybackClockNoLock(startPaused, _offlineRenderEnabled);
                }

                if (!startPaused)
                {
                    RefreshAudioPlayback();
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                // Normal pipeline replacement or session shutdown.
            }
            catch (Exception ex)
            {
                _hasError = true;
                _errorMessage = ex.Message;
                Logger.Error($"Failed to initialize video session: {ex.Message}", ex);
            }
        }

        private void ApplyVideoProbe(VideoProbeInfo probe)
        {
            _nativeWidth = probe.Width;
            _nativeHeight = probe.Height;
            _sourceFrameRate = probe.FrameRate;
            _sourceHasAlpha = probe.HasAlpha;
            _sourceHasAudio = probe.AudioTracks.Length > 0;
            _sourceCodecName = probe.CodecName;
            _preferredVideoDecoder = ResolvePreferredVideoDecoder(probe.CodecName, probe.HasAlpha);

            if (!string.IsNullOrEmpty(_preferredVideoDecoder))
            {
                Logger.Info(
                    $"Alpha video detected for {DisplayName}; using FFmpeg decoder {_preferredVideoDecoder} to preserve transparency.");
            }
        }

        private void ConfigureDimensions()
        {
            Width = _nativeWidth;
            Height = _nativeHeight;

            (_processWidth, _processHeight) = GetNativeProcessDimensions();
            _preferNativeProcessFrames = true;

            Logger.Info($"Video configured: Native={_nativeWidth}x{_nativeHeight}, Process={_processWidth}x{_processHeight}");
        }

        public bool SetPerformanceSettings(bool lowContentionMode, int decoderThreadLimit, int videoDecodeFpsLimit)
        {
            decoderThreadLimit = Math.Clamp(decoderThreadLimit, 0, 8);
            videoDecodeFpsLimit = Math.Clamp(videoDecodeFpsLimit, 0, 144);
            if (_lowContentionMode == lowContentionMode &&
                _decoderThreadLimit == decoderThreadLimit &&
                _videoDecodeFpsLimit == videoDecodeFpsLimit)
            {
                return false;
            }

            _lowContentionMode = lowContentionMode;
            _decoderThreadLimit = decoderThreadLimit;
            _videoDecodeFpsLimit = videoDecodeFpsLimit;

            if (_isDisposed)
            {
                return false;
            }

            double seekOffset;
            bool shouldPause;
            lock (_audioLock)
            {
                seekOffset = GetEstimatedPlaybackOffsetSecondsNoLock();
                shouldPause = _playbackPaused;
            }

            if (_workerTask != null || _process != null)
            {
                RestartVideoPipeline(seekOffset, shouldPause, forceReResolve: false);
                return true;
            }

            if (!shouldPause)
            {
                RefreshAudioPlayback();
            }

            return false;
        }

        public void SetOfflineRenderMode(bool enabled, int fps)
        {
            fps = enabled ? Math.Clamp(fps, 1, 144) : 0;
            if (_offlineRenderEnabled == enabled && _offlineRenderFps == fps)
            {
                return;
            }

            bool wasOffline = _offlineRenderEnabled;
            int priorOfflineFps = _offlineRenderFps;
            double seekOffset;
            bool shouldPause;
            lock (_audioLock)
            {
                // Offline rendering is a temporary timeline fork. Resume live playback at the
                // position where the export began instead of seeking it forward by the rendered
                // duration; otherwise the preview visibly jumps when the export finishes.
                seekOffset = !enabled && wasOffline && priorOfflineFps > 0
                    ? NormalizeOffsetNoLock(_offlineStartOffsetSeconds)
                    : GetEstimatedPlaybackOffsetSecondsNoLock();
                shouldPause = _playbackPaused;
                _playbackBaseOffsetSeconds = seekOffset;
                _pausedOffsetSeconds = seekOffset;
                ResetOrStartPlaybackClockNoLock(shouldPause, enabled);
            }

            _offlineRenderEnabled = enabled;
            _offlineRenderFps = fps;
            StopOfflineAudioDecoder();
            _offlineAudioUnavailable = false;
            if (enabled)
            {
                _offlineStartOffsetSeconds = seekOffset;
                _offlineFramesConsumed = 0;
            }
            if (_isDisposed)
            {
                return;
            }

            if (enabled)
            {
                StopAudioPlayback();
            }

            if (_workerTask != null || _process != null)
            {
                RestartVideoPipeline(seekOffset, shouldPause, forceReResolve: false);
            }
            else if (!enabled && !shouldPause)
            {
                RefreshAudioPlayback();
            }
        }

        public override FileSourceKind Kind => _sourceKind;
        public override FileCaptureState State => _hasError ? FileCaptureState.Error : (_readyDownscaled != null ? FileCaptureState.Ready : FileCaptureState.Pending);

        internal int GetResidentFrameBufferCountForDiagnostics()
        {
            lock (_lock)
            {
                int count = _pendingRawFrames.Count + _rawFramePool.Count;
                if (_readyRaw != null)
                {
                    count++;
                }
                if (_readyDownscaled != null)
                {
                    count++;
                }
                return count;
            }
        }

        public override FileCaptureFrame? CaptureFrame(int targetWidth, int targetHeight, FitMode fitMode, bool includeSource)
        {
            if (_offlineRenderEnabled && !_initializationTask.IsCompleted)
            {
                bool initialized = false;
                try
                {
                    initialized = _initializationTask.Wait(
                        VideoProbeTimeoutMilliseconds + VideoProbeWaitGraceMilliseconds);
                }
                catch (AggregateException)
                {
                    initialized = true;
                }

                if (!initialized)
                {
                    if (!_offlineInitializationWaitWarningLogged)
                    {
                        _offlineInitializationWaitWarningLogged = true;
                        Logger.Warn($"Offline video initialization wait expired: {DisplayName}");
                    }
                    return null;
                }
            }

            if (_hasError) return null;

            EnsureProcessDimensionsForRequest(targetWidth, targetHeight, fitMode, includeSource);
            EnsureVideoWorkerStarted();

            bool rebuildDownscaledFromReadyRaw = false;
            lock (_lock)
            {
                if (_offlineRenderEnabled && !_playbackPaused)
                {
                    long waitDeadline = Stopwatch.GetTimestamp() + (Stopwatch.Frequency * 30L);
                    while (_pendingRawFrames.Count == 0 &&
                           !_hasError &&
                           !_ended &&
                           !_isDisposed &&
                           Stopwatch.GetTimestamp() < waitDeadline)
                    {
                        Monitor.Wait(_lock, millisecondsTimeout: 100);
                    }
                }

                if (_pendingRawFrames.Count > 0)
                {
                    int requiredSize = _processWidth * _processHeight * 4;
                    if (includeSource)
                    {
                        if (_readyRaw != null && _readyRaw.Length == requiredSize)
                        {
                            RecycleRawFrameBufferNoLock(_readyRaw, requiredSize);
                        }

                        _readyRaw = _pendingRawFrames.Dequeue();
                        while (!_offlineRenderEnabled && _pendingRawFrames.Count > 0)
                        {
                            RecycleRawFrameBufferNoLock(_readyRaw, requiredSize);
                            _readyRaw = _pendingRawFrames.Dequeue();
                        }

                        _readyWidth = _processWidth;
                        _readyHeight = _processHeight;
                        Interlocked.Increment(ref _readyFrameToken);
                        _readyFramePublishTimestamp = Stopwatch.GetTimestamp();
                        rebuildDownscaledFromReadyRaw = true;
                    }
                    else
                    {
                        byte[] nextInput = _pendingRawFrames.Dequeue();
                        while (!_offlineRenderEnabled && _pendingRawFrames.Count > 0)
                        {
                            RecycleRawFrameBufferNoLock(nextInput, requiredSize);
                            nextInput = _pendingRawFrames.Dequeue();
                        }

                        if (_readyDownscaled != null && _readyDownscaled.Length == requiredSize)
                        {
                            RecycleRawFrameBufferNoLock(_readyDownscaled, requiredSize);
                        }

                        // Publish the decoder-sized frame directly and let the
                        // compositor scale it. That avoids both giant decoder-side
                        // upscales and the old CPU resample worker on the common
                        // file-video underlay path.
                        _readyDownscaled = nextInput;
                        _readyRaw = null;
                        _readyWidth = _processWidth;
                        _readyHeight = _processHeight;
                        _readyDownscaledWidth = _processWidth;
                        _readyDownscaledHeight = _processHeight;
                        Interlocked.Increment(ref _readyFrameToken);
                        _readyFramePublishTimestamp = Stopwatch.GetTimestamp();
                    }

                    Monitor.PulseAll(_lock);
                    if (_offlineRenderEnabled)
                    {
                        _offlineFramesConsumed++;
                    }
                }
            }

            if (includeSource && rebuildDownscaledFromReadyRaw)
            {
                byte[]? sourceBuffer;
                byte[]? targetBuffer = null;
                lock (_lock)
                {
                    sourceBuffer = _readyRaw;
                    int requiredDownscaledLength = targetWidth * targetHeight * 4;
                    if (_readyDownscaled != null && _readyDownscaled.Length == requiredDownscaledLength)
                    {
                        targetBuffer = _readyDownscaled;
                    }
                }

                if (sourceBuffer != null)
                {
                    int requiredDownscaledLength = targetWidth * targetHeight * 4;
                    byte[] downscaled = targetBuffer ?? new byte[requiredDownscaledLength];
                    Downscale(sourceBuffer, _readyWidth, _readyHeight, downscaled, targetWidth, targetHeight, fitMode);
                    lock (_lock)
                    {
                        _readyDownscaled = downscaled;
                        _readyDownscaledWidth = targetWidth;
                        _readyDownscaledHeight = targetHeight;
                    }
                }
            }

            FileCaptureFrame result;
            lock (_lock)
            {
                if (_readyDownscaled == null) return null;
                long readyFrameToken = _readyFrameToken;
                long readyFramePublishTimestamp = _readyFramePublishTimestamp;

                int actualDownscaledLength = _readyDownscaledWidth * _readyDownscaledHeight * 4;
                if (_readyDownscaledWidth <= 0 || _readyDownscaledHeight <= 0 || _readyDownscaled.Length != actualDownscaledLength)
                {
                    _readyDownscaled = null;
                    _readyDownscaledWidth = 0;
                    _readyDownscaledHeight = 0;
                    return null;
                }

                if (includeSource && (_readyDownscaledWidth != targetWidth || _readyDownscaledHeight != targetHeight))
                {
                    if (_readyRaw == null)
                    {
                        _readyDownscaled = null;
                        _readyDownscaledWidth = 0;
                        _readyDownscaledHeight = 0;
                        return null;
                    }

                    int dsLen = targetWidth * targetHeight * 4;
                    var rebuiltDownscaled = new byte[dsLen];
                    Downscale(_readyRaw, _readyWidth, _readyHeight, rebuiltDownscaled, targetWidth, targetHeight, fitMode);
                    _readyDownscaled = rebuiltDownscaled;
                    _readyDownscaledWidth = targetWidth;
                    _readyDownscaledHeight = targetHeight;
                }
                result = new FileCaptureFrame(
                    _readyDownscaled,
                    _readyDownscaledWidth,
                    _readyDownscaledHeight,
                    includeSource ? _readyRaw : null,
                    includeSource ? _readyWidth : _nativeWidth,
                    includeSource ? _readyHeight : _nativeHeight,
                    readyFrameToken,
                    readyFramePublishTimestamp);
            }

            if (!_ownerControlsLivePlaybackActivation && !_offlineRenderEnabled)
            {
                // Direct files, remote videos, and sequence entries own no outer
                // phase clock, so they can release playback/audio as soon as this
                // generation publishes a token newer than the retained baseline.
                // AutoClip performs the same activation itself at its handoff bound.
                ActivateLivePlaybackFromFirstFrame(
                    GetFirstDecodedFrameAgeSeconds(),
                    result.FrameToken);
            }

            RecoverSustainedLiveVideoLag();

            return result;
        }

        internal void PrimeLiveFramePipeline(
            int targetWidth,
            int targetHeight,
            FitMode fitMode,
            bool includeSource)
        {
            if (_offlineRenderEnabled || _hasError || _isDisposed)
            {
                return;
            }

            // AutoClip can open one successor before it becomes visible. Start its
            // correctly-sized decoder without dequeuing/converting frames that would
            // only be discarded; the live two-frame queue already retains the newest
            // paced output for the boundary publication.
            EnsureProcessDimensionsForRequest(targetWidth, targetHeight, fitMode, includeSource);
            EnsureVideoWorkerStarted();
        }

        private (int width, int height) GetNativeProcessDimensions()
        {
            int width = _nativeWidth;
            int height = _nativeHeight;

            if (_nativeWidth > 1920 || _nativeHeight > 1080)
            {
                double aspect = (double)_nativeWidth / _nativeHeight;
                if (_nativeWidth > 1920)
                {
                    width = 1920;
                    height = (int)Math.Round(1920 / aspect);
                }
                else
                {
                    height = 1080;
                    width = (int)Math.Round(1080 * aspect);
                }
            }

            width = Math.Max(2, width) & ~1;
            height = Math.Max(2, height) & ~1;
            return (width, height);
        }

        private (int width, int height) GetAdaptiveProcessDimensions(int targetWidth, int targetHeight)
        {
            if (targetWidth <= 0 || targetHeight <= 0 || _nativeWidth <= 0 || _nativeHeight <= 0)
            {
                return GetNativeProcessDimensions();
            }

            double widthScale = targetWidth / (double)_nativeWidth;
            double heightScale = targetHeight / (double)_nativeHeight;
            double coverScale = Math.Max(widthScale, heightScale);
            if (double.IsNaN(coverScale) || double.IsInfinity(coverScale) || coverScale <= 0)
            {
                coverScale = 1.0;
            }

            int width = Math.Max(2, (int)Math.Ceiling(_nativeWidth * coverScale));
            int height = Math.Max(2, (int)Math.Ceiling(_nativeHeight * coverScale));
            width &= ~1;
            height &= ~1;

            width = Math.Min(width, _nativeWidth);
            height = Math.Min(height, _nativeHeight);

            if (width <= 0 || height <= 0)
            {
                return GetNativeProcessDimensions();
            }

            return (width, height);
        }

        private static bool SupportsDirectProcessOutput(FitMode fitMode)
        {
            FitMode normalized = ImageFit.Normalize(fitMode);
            return normalized == FitMode.Fill ||
                   normalized == FitMode.Fit ||
                   normalized == FitMode.Stretch;
        }

        internal static string BuildDirectOutputVideoFilter(
            FitMode fitMode,
            int targetWidth,
            int targetHeight,
            bool preserveAlpha)
        {
            FitMode normalized = ImageFit.Normalize(fitMode);
            return normalized switch
            {
                FitMode.Fill =>
                    $"scale={targetWidth}:{targetHeight}:force_original_aspect_ratio=increase,crop={targetWidth}:{targetHeight}",
                FitMode.Fit =>
                    $"scale={targetWidth}:{targetHeight}:force_original_aspect_ratio=decrease,pad={targetWidth}:{targetHeight}:(ow-iw)/2:(oh-ih)/2:{(preserveAlpha ? "black@0" : "black")}",
                FitMode.Stretch =>
                    $"scale={targetWidth}:{targetHeight}",
                _ => throw new InvalidOperationException($"Fit mode {fitMode} does not support direct ffmpeg output.")
            };
        }

        private string BuildDecoderThreadArgs(bool video = false)
        {
            int threadLimit = _decoderThreadLimit;
            if (_lowContentionMode && threadLimit <= 0)
            {
                threadLimit = 1;
            }

            // ffmpeg's automatic decoder fanout is wasteful when several file layers
            // are playing concurrently: every process can create a large codec thread
            // pool and retain a correspondingly large set of reference frames. Two
            // threads suit normal HD playback. UHD software fallback gets a bounded
            // larger pool; explicit limits and low-contention mode still take priority.
            // Offline rendering keeps ffmpeg's full
            // automatic fanout because throughput, rather than latency, is the goal.
            if (!_offlineRenderEnabled && threadLimit <= 0)
            {
                threadLimit = video && (_nativeWidth > 1920 || _nativeHeight > 1080)
                    ? Math.Clamp(Environment.ProcessorCount / 2, 2, 8)
                    : 2;
            }

            if (threadLimit <= 0)
            {
                return string.Empty;
            }

            return $" -threads {threadLimit}";
        }

        private string BuildDecodeDurationOutputArg()
        {
            return _maxDecodeDurationSeconds.HasValue
                ? $" -t {_maxDecodeDurationSeconds.Value.ToString("0.######", CultureInfo.InvariantCulture)}"
                : string.Empty;
        }

        private string BuildVideoOutputFilter(bool produceExactTargetFrames, FitMode processOutputFitMode, int processWidth, int processHeight)
        {
            string? directFilter = produceExactTargetFrames
                ? BuildDirectOutputVideoFilter(processOutputFitMode, processWidth, processHeight, _sourceHasAlpha)
                : null;

            int decodeFps = _offlineRenderEnabled ? _offlineRenderFps : GetEffectiveLiveDecodeFpsLimit();
            // Captions temporarily change PTS. A defined CFR lets the restoring
            // filter recover seconds without guessing the input time base.
            if (HasSubtitles && decodeFps <= 0)
                decodeFps = _sourceFrameRate > 0 ? (int)Math.Clamp(Math.Ceiling(_sourceFrameRate), 1, 1000) : 30;
            return BuildVideoOutputFilterPlan(
                _offlineRenderEnabled,
                decodeFps,
                directFilter,
                paceLiveOutput: !HasSubtitles,
                sourceFrameRate: _sourceFrameRate);
        }

        private void EnsureProcessDimensionsForRequest(int targetWidth, int targetHeight, FitMode fitMode, bool includeSource)
        {
            if (_nativeWidth <= 0 || _nativeHeight <= 0 || _isDisposed)
            {
                return;
            }

            bool preferNative = includeSource;
            bool produceExactTargetFrames = !preferNative &&
                                            targetWidth > 0 &&
                                            targetHeight > 0 &&
                                            targetWidth <= _nativeWidth &&
                                            targetHeight <= _nativeHeight &&
                                            SupportsDirectProcessOutput(fitMode);

            (int width, int height) desired = preferNative
                ? GetNativeProcessDimensions()
                : produceExactTargetFrames
                    ? (Math.Max(2, targetWidth) & ~1, Math.Max(2, targetHeight) & ~1)
                    : GetAdaptiveProcessDimensions(targetWidth, targetHeight);
            // Fit mode only changes the ffmpeg command when ffmpeg performs the
            // exact output crop/pad itself. Native/adaptive frames are fitted by
            // the compositor, so restarting their decoder on Fill/Fit changes is
            // pure process churn.
            FitMode processFitMode = produceExactTargetFrames ? fitMode : FitMode.Fill;

            if (_processWidth == desired.width &&
                _processHeight == desired.height &&
                _preferNativeProcessFrames == preferNative &&
                _processProducesExactTargetFrames == produceExactTargetFrames &&
                _processOutputFitMode == processFitMode)
            {
                return;
            }

            _processWidth = desired.width;
            _processHeight = desired.height;
            _preferNativeProcessFrames = preferNative;
            _processProducesExactTargetFrames = produceExactTargetFrames;
            _processOutputFitMode = processFitMode;

            Logger.Info($"Adjusted video decode resolution for {DisplayName}: Native={_nativeWidth}x{_nativeHeight}, Process={_processWidth}x{_processHeight}, Target={targetWidth}x{targetHeight}, NativeSource={preferNative}, DirectOutput={produceExactTargetFrames}, Fit={fitMode}.");

            bool paused;
            double offset;
            lock (_audioLock)
            {
                paused = _playbackPaused;
                offset = paused ? _pausedOffsetSeconds : GetEstimatedPlaybackOffsetSecondsNoLock();
            }

            RestartVideoPipeline(offset, shouldPause: paused, forceReResolve: false);
        }

        public override void Dispose()
        {
            lock (_audioLock)
            {
                _isDisposed = true;
                _audioEnabled = false;
            }

            StopOfflineAudioDecoder();
            StopVideoPipeline();
            StopAudioPlayback();
        }

        internal void RequestRetirement()
        {
            _subtitleTimingRetired = true;
            CancellationTokenSource? videoCts;
            Process? videoProcess;
            lock (_videoPipelineLock)
            {
                videoCts = _cts;
                videoProcess = _process;
            }

            CancellationTokenSource? audioCts;
            Process? audioProcess;
            WaveOutEvent? audioOutput;
            lock (_audioLock)
            {
                _isDisposed = true;
                _audioEnabled = false;
                audioCts = _audioDecodeCts;
                audioProcess = _audioDecodeProcess;
                audioOutput = _audioOutput;
            }

            Process? offlineAudioProcess;
            lock (_offlineAudioLock)
            {
                _offlineAudioGeneration++;
                offlineAudioProcess = _offlineAudioProcess;
            }

            try { videoCts?.Cancel(); } catch { }
            CancelSubtitleTimingCommand(videoProcess);
            try { audioCts?.Cancel(); } catch { }
            try { audioOutput?.Stop(); } catch { }
            FfmpegProcessManager.Shared.RequestTermination(videoProcess);
            FfmpegProcessManager.Shared.RequestTermination(audioProcess);
            FfmpegProcessManager.Shared.RequestTermination(offlineAudioProcess);
        }

        public bool MixOfflineAudioFrame(Span<float> destination)
        {
            if (!_offlineRenderEnabled || destination.Length == 0 || _offlineAudioUnavailable)
            {
                return false;
            }

            // Audio is requested before the first video CaptureFrame. A pending probe
            // must not turn frame zero into silence and shift all subsequent PCM.
            // Use the same bounded initialization wait as offline video capture.
            if (!_initializationTask.IsCompleted)
            {
                try
                {
                    if (!_initializationTask.Wait(VideoProbeTimeoutMilliseconds + VideoProbeWaitGraceMilliseconds))
                        throw new TimeoutException($"Offline audio initialization timed out: {DisplayName}");
                }
                catch (AggregateException ex)
                {
                    throw new InvalidOperationException($"Offline audio initialization failed: {DisplayName}", ex);
                }
            }

            double volume;
            bool shouldDecode;
            lock (_audioLock)
            {
                volume = GetEffectiveVolumeNoLock();
                shouldDecode = _audioEnabled &&
                               !_playbackPaused &&
                               !_isDisposed &&
                               volume > 0.0001;
            }

            if (!shouldDecode || !EnsureOfflineAudioDecoder())
            {
                return false;
            }

            int bytesNeeded = destination.Length * sizeof(float);
            byte[] buffer;
            Stream? stream;
            lock (_offlineAudioLock)
            {
                if (_offlineAudioReadBuffer == null || _offlineAudioReadBuffer.Length < bytesNeeded)
                {
                    _offlineAudioReadBuffer = new byte[bytesNeeded];
                }

                buffer = _offlineAudioReadBuffer;
                stream = _offlineAudioStream;
            }

            if (stream == null)
            {
                return false;
            }

            int totalRead = 0;
            try
            {
                while (totalRead < bytesNeeded)
                {
                    int read = stream.Read(buffer, totalRead, bytesNeeded - totalRead);
                    if (read <= 0)
                    {
                        break;
                    }
                    totalRead += read;
                }
            }
            catch (Exception ex)
            {
                Logger.Warn($"Offline audio decode failed for {DisplayName}: {ex.Message}");
            }

            int sampleCount = Math.Min(destination.Length, totalRead / sizeof(float));
            for (int i = 0; i < sampleCount; i++)
            {
                destination[i] += BitConverter.ToSingle(buffer, i * sizeof(float)) * (float)volume;
            }

            if (sampleCount == 0)
            {
                _offlineAudioUnavailable = true;
                StopOfflineAudioDecoder();
                return false;
            }

            return true;
        }

        private bool EnsureOfflineAudioDecoder()
        {
            long generation;
            lock (_offlineAudioLock)
            {
                if (_offlineAudioStream != null && _offlineAudioProcess != null)
                {
                    return true;
                }

                generation = ++_offlineAudioGeneration;
            }

            string? playbackUrl;
            lock (_audioLock)
            {
                playbackUrl = _audioPlaybackUrl ?? _videoPlaybackUrl;
            }
            if (string.IsNullOrWhiteSpace(playbackUrl))
            {
                return false;
            }

            string args = "-hide_banner -nostats -loglevel warning";
            if (_offlineStartOffsetSeconds > 0.05)
            {
                args += $" -ss {_offlineStartOffsetSeconds.ToString("0.###", CultureInfo.InvariantCulture)}";
            }
            args += BuildDecoderThreadArgs();
            if (_loopPlayback)
            {
                args += " -stream_loop -1";
            }
            args += $" -i \"{playbackUrl}\"{BuildDecodeDurationOutputArg()}";
            // stream_loop restarts source timestamps. Rebase PCM timestamps to the emitted
            // sample count so the raw output muxer never receives non-monotonic DTS values.
            args += $" -map 0:a:{_audioTrack}? -vn -af \"asetpts=N/SR/TB\" -ac 1 -ar 48000 -acodec pcm_f32le -f f32le -";

            Process? process = null;
            bool published = false;
            try
            {
                Logger.Info($"Starting offline audio analysis decode for {DisplayName}.");
                process = FfmpegProcessManager.Shared.Start(new ProcessStartInfo
                {
                    FileName = "ffmpeg",
                    Arguments = args,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardError = true,
                    RedirectStandardOutput = true
                });
                TryLowerChildProcessPriority(
                    process,
                    $"ffmpeg offline audio decode for {DisplayName}",
                    _lowContentionMode,
                    preferThroughput: true);
                Stream outputStream = process.StandardOutput.BaseStream;
                lock (_offlineAudioLock)
                {
                    if (generation == _offlineAudioGeneration && !_isDisposed)
                    {
                        _offlineAudioProcess = process;
                        _offlineAudioStream = outputStream;
                        published = true;
                    }
                }

                if (!published)
                {
                    SafeKillProcess(process);
                    return false;
                }

                process.ErrorDataReceived += (_, e) =>
                {
                    bool isCurrentDecoder;
                    lock (_offlineAudioLock)
                    {
                        isCurrentDecoder = ReferenceEquals(_offlineAudioProcess, process);
                    }

                    if (isCurrentDecoder &&
                        !_isDisposed &&
                        !string.IsNullOrWhiteSpace(e.Data))
                    {
                        Logger.Warn($"[ffmpeg-offline-audio:{DisplayName}] {e.Data}");
                    }
                };
                process.BeginErrorReadLine();
                return true;
            }
            catch (Exception ex)
            {
                Logger.Warn($"Offline audio analysis unavailable for {DisplayName}: {ex.Message}");
                _offlineAudioUnavailable = true;
                if (published)
                {
                    StopOfflineAudioDecoder();
                }
                else
                {
                    SafeKillProcess(process);
                }
                return false;
            }
        }

        private void StopOfflineAudioDecoder()
        {
            Process? process;
            Stream? stream;
            lock (_offlineAudioLock)
            {
                _offlineAudioGeneration++;
                process = _offlineAudioProcess;
                stream = _offlineAudioStream;
                _offlineAudioProcess = null;
                _offlineAudioStream = null;
                _offlineAudioReadBuffer = null;
            }

            try { stream?.Dispose(); } catch { }
            SafeKillProcess(process);
        }

        private void FfmpegWorker(string url, CancellationToken token, double startOffsetSeconds, long generation, bool pausedPreview = false, bool softwareRetry = false)
        {
            Process? process = null;
            bool hardwareDecode = !softwareRetry && ShouldUseHardwareVideoDecode();
            bool retryWithoutHardware = false;
            try
            {
                token.ThrowIfCancellationRequested();
                int processWidth = _processWidth;
                int processHeight = _processHeight;
                bool produceExactTargetFrames = _processProducesExactTargetFrames;
                FitMode processOutputFitMode = _processOutputFitMode;
                int maxQueuedRawFrames = _offlineRenderEnabled
                    ? MaxQueuedOfflineRawFrames
                    : MaxQueuedLiveRawFrames;
                string args = $"-hide_banner -loglevel warning{BuildDecoderThreadArgs(video: true)}"; // increased verbosity for debug
                // The main CLI loop otherwise checks stdin only every 500 ms.
                // Filter/decode workers remain independently paced on media PTS.
                if (_subtitlePath != null) args += " -stats_period 0.05";
                else if (!_offlineRenderEnabled && !pausedPreview) args += " -stats_period 0.25";
                if (!_offlineRenderEnabled && !pausedPreview) args += " -progress pipe:2";
                if (hardwareDecode) args += " -hwaccel d3d11va";
                string shortLoopSeekPrefix = BuildShortAlphaLoopSeekPrefix(
                    _sourceKind == FileSourceKind.Video && _urlResolver == null &&
                    _loopPlayback && _sourceHasAlpha && !_sourceHasAudio &&
                    !_offlineRenderEnabled && !pausedPreview && _subtitlePath == null &&
                    !_ownerControlsLivePlaybackActivation && !_maxDecodeDurationSeconds.HasValue,
                    _estimatedDurationSeconds,
                    startOffsetSeconds);
                if (startOffsetSeconds > 0.05 && shortLoopSeekPrefix.Length == 0)
                {
                    args += $" -ss {startOffsetSeconds.ToString("0.###", CultureInfo.InvariantCulture)}";
                }
                if (_loopPlayback) args += " -stream_loop -1";
                if (ShouldUseInputRealtimeForVideo(_offlineRenderEnabled, paceLiveOutput: true))
                {
                    args += " -re"; // Realtime reading for interactive playback.
                }
                args += BuildPreferredVideoDecoderInputArg(_preferredVideoDecoder);
                args += $" -i \"{url}\"{BuildDecodeDurationOutputArg()} -map 0:v:0 -an -sn -dn";
                string videoFilter = shortLoopSeekPrefix +
                    BuildVideoOutputFilter(produceExactTargetFrames, processOutputFitMode, processWidth, processHeight);
                double subtitleDelayAtStartup = Volatile.Read(ref _subtitleDelaySeconds);
                double subtitleSeekSeconds = startOffsetSeconds > 0.05 ? startOffsetSeconds : 0;
                if (_subtitlePath != null)
                {
                    // Caption lookup borrows its clock between cadence and final
                    // pacing. Restore movie seconds before pacing the output.
                    string subtitleFilter = MoviePlaylistSettings.BuildSubtitleFilter(_subtitlePath, _subtitleTrack,
                        subtitleSeekSeconds, subtitleDelayAtStartup);
                    videoFilter = (string.IsNullOrEmpty(videoFilter) ? "" : videoFilter + ",") + subtitleFilter;
                    if (!_offlineRenderEnabled)
                    {
                        // Finish expensive caption/pixel conversion before pacing.
                        // A brief render/pipe stall must catch up to movie time,
                        // rather than permanently rebase video away from audio.
                        // The bounded live queue drops obsolete catch-up frames.
                        videoFilter += ",format=bgra,realtime=limit=86400";
                    }
                }
                if (!string.IsNullOrWhiteSpace(videoFilter))
                {
                    args += $" -vf \"{videoFilter}\"";
                }
                if (!_offlineRenderEnabled)
                {
                    // Keep software filter pools small across live layers. Large
                    // hardware-decoded movies can use two scaling workers without
                    // also paying for a CPU video decoder pool.
                    args += hardwareDecode && !_lowContentionMode ? " -filter_threads 2" : " -filter_threads 1";
                }
                if (pausedPreview) args += " -frames:v 1";
                if (_subtitlePath != null) args += " -fps_mode passthrough";
                args += $" -f rawvideo -pix_fmt bgra -s {processWidth}x{processHeight} -";

                Logger.Info($"Starting ffmpeg: {args}");

                var psi = new ProcessStartInfo
                {
                    FileName = "ffmpeg",
                    Arguments = args,
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    RedirectStandardInput = _subtitlePath != null,
                    CreateNoWindow = true
                };

                process = FfmpegProcessManager.Shared.Start(psi);
                // FFmpeg terminates interactive lines on either CR or LF. Send
                // one LF so a leftover CRLF byte cannot consume another poll.
                if (_subtitlePath != null) process.StandardInput.NewLine = "\n";
                bool ownsCurrentPipeline;
                lock (_videoPipelineLock)
                {
                    ownsCurrentPipeline = generation == _videoPipelineGeneration &&
                                          !token.IsCancellationRequested &&
                                          !_isDisposed &&
                                          (!_playbackPaused || pausedPreview);
                    if (ownsCurrentPipeline)
                    {
                        _process = process;
                        _subtitleFilterSeekSeconds = subtitleSeekSeconds;
                        ResetLiveVideoProgress(startOffsetSeconds > 0.05 ? Math.Round(startOffsetSeconds, 3) : 0);
                    }
                }

                if (!ownsCurrentPipeline)
                {
                    return;
                }
                if (_subtitlePath != null && subtitleDelayAtStartup != Volatile.Read(ref _subtitleDelaySeconds) && !pausedPreview)
                    ScheduleSubtitleTimingUpdate();

                TryLowerChildProcessPriority(
                    process,
                    "ffmpeg video decode",
                    _lowContentionMode,
                    preferThroughput: _offlineRenderEnabled);
                process.ErrorDataReceived += (s, e) =>
                {
                    if (ConsumeLiveVideoProgress(e.Data, generation)) return;
                    if (e.Data != null && e.Data.StartsWith("Command reply", StringComparison.Ordinal))
                    {
                        var result = Regex.Match(e.Data, @"ret:(-?\d+)");
                        if (result.Success && int.TryParse(result.Groups[1].Value, out int returnCode))
                        {
                            lock (_subtitleTimingLock)
                                if (ReferenceEquals(_subtitleTimingCommandProcess, process)) _subtitleTimingCommandReply?.TrySetResult(returnCode);
                        }
                    }
                    if (!token.IsCancellationRequested &&
                        !_isDisposed &&
                        !string.IsNullOrWhiteSpace(e.Data) &&
                        !IsExpectedRealtimeResetWarning(e.Data))
                    {
                        if (e.Data.StartsWith("Enter command:", StringComparison.Ordinal) ||
                            (e.Data.StartsWith("Command reply", StringComparison.Ordinal) && e.Data.Contains("ret:0", StringComparison.Ordinal)))
                            Logger.Info($"[ffmpeg-subtitle-timing] {e.Data}");
                        else Logger.Warn($"[ffmpeg] {e.Data}");
                    }
                };
                process.BeginErrorReadLine();

                using var stream = process.StandardOutput.BaseStream;
                int frameSize = processWidth * processHeight * 4;
                byte[] readBuffer = new byte[frameSize];
                
                int framesRead = 0;

                // Drain redirected stdout through definitive EOF even if the
                // Process exit flag becomes visible first; complete pipe-buffered
                // frames and the terminal state would otherwise be lost.
                while (!token.IsCancellationRequested)
                {
                    int totalRead = 0;
                    while (totalRead < frameSize)
                    {
                        int read = stream.Read(readBuffer, totalRead, frameSize - totalRead);
                        if (read == 0) break; // EOF
                        totalRead += read;
                    }

                    if (totalRead < frameSize) 
                    {
                        bool exited = !IsProcessAlive(process);
                        bool publishesTerminalState = !token.IsCancellationRequested &&
                                                      IsCurrentVideoPipeline(generation);
                        if (publishesTerminalState)
                        {
                            Logger.Warn($"ffmpeg stream ended (read {totalRead}/{frameSize} bytes). Exited: {exited}");
                            // EOF on the redirected stdout stream is definitive
                            // even though Process.HasExited can lag it briefly.
                            // Publish the terminal state now so AutoClip cannot
                            // retain a dead decoder until its nominal container
                            // duration. A known non-zero exit is surfaced as an
                            // error; otherwise orderly/just-about-to-exit EOF ends
                            // the live stream normally.
                            if (hardwareDecode && framesRead == 0)
                            {
                                _hardwareVideoDecodeUnavailable = true;
                                retryWithoutHardware = true;
                                Logger.Warn($"Hardware video decode unavailable for {DisplayName}; retrying software decode.");
                            }
                            else if (_subtitlePath != null && framesRead == 0)
                            {
                                _hasError = true;
                                _errorMessage = "FFmpeg subtitle decode produced no frames.";
                            }
                            else if (exited &&
                                TryGetProcessExitCode(process, out int exitCode) &&
                                exitCode != 0)
                            {
                                _hasError = true;
                                _errorMessage = $"FFmpeg exited with code {exitCode}.";
                            }
                            else
                            {
                                _ended = true;
                            }

                            lock (_lock)
                            {
                                Monitor.PulseAll(_lock);
                            }
                        }
                        break; 
                    }

                    framesRead++;
                    if (App.IsDiagnosticTestMode && _liveFrameReadDelayMillisecondsForSmoke > 0 &&
                        token.WaitHandle.WaitOne(_liveFrameReadDelayMillisecondsForSmoke)) break;
                    if (framesRead == 1 && IsCurrentVideoPipeline(generation))
                    {
                        Interlocked.CompareExchange(
                            ref _firstDecodedFrameTimestamp,
                            Stopwatch.GetTimestamp(),
                            comparand: 0);
                    }

                    // We have a full frame. Publish it.
                    lock (_lock)
                    {
                        while (_offlineRenderEnabled &&
                               _pendingRawFrames.Count >= maxQueuedRawFrames &&
                               !token.IsCancellationRequested)
                        {
                            Monitor.Wait(_lock, millisecondsTimeout: 100);
                        }

                        if (token.IsCancellationRequested)
                        {
                            break;
                        }

                        if (_pendingRawFrames.Count >= maxQueuedRawFrames)
                        {
                            RecycleRawFrameBufferNoLock(_pendingRawFrames.Dequeue(), frameSize);
                        }

                        _pendingRawFrames.Enqueue(readBuffer);
                        readBuffer = AcquireRawFrameBufferNoLock(frameSize);
                        Monitor.PulseAll(_lock);
                    }
                    // A paused playlist navigation needs one still frame, without
                    // publishing EOF or advancing its clock/list after the preview.
                    if (pausedPreview) break;
                }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                // Normal pipeline replacement or session shutdown.
            }
            catch (Exception ex)
            {
                if (!token.IsCancellationRequested && IsCurrentVideoPipeline(generation))
                {
                    Logger.Error($"FFmpeg worker error: {ex.Message}", ex);
                    _hasError = true;
                    lock (_lock)
                    {
                        Monitor.PulseAll(_lock);
                    }
                }
            }
            finally
            {
                if (process != null)
                {
                    lock (_videoPipelineLock)
                    {
                        if (ReferenceEquals(_process, process))
                        {
                            _process = null;
                        }
                    }

                    CancelSubtitleTimingCommand(process);
                    FfmpegProcessManager.Shared.TerminateAndDispose(
                        process,
                        TimeSpan.FromMilliseconds(750));
                }
            }
            if (retryWithoutHardware && !token.IsCancellationRequested && IsCurrentVideoPipeline(generation))
                FfmpegWorker(url, token, startOffsetSeconds, generation, pausedPreview, softwareRetry: true);
        }

        private bool IsCurrentVideoPipeline(long generation)
        {
            lock (_videoPipelineLock)
            {
                return generation == _videoPipelineGeneration && !_isDisposed;
            }
        }

        private static bool IsProcessAlive(Process process)
        {
            try
            {
                return !process.HasExited;
            }
            catch
            {
                return false;
            }
        }

        private static bool TryGetProcessExitCode(Process process, out int exitCode)
        {
            try
            {
                exitCode = process.ExitCode;
                return true;
            }
            catch
            {
                exitCode = -1;
                return false;
            }
        }

        public bool ConsumeEnded()
        {
            if (!_ended) return false;
            _ended = false;
            return true;
        }

        public void RestartPlayback()
        {
            if (_isDisposed)
            {
                return;
            }

            RestartVideoPipeline(0, shouldPause: false, forceReResolve: true);
        }

        public void SetPlaybackPaused(bool paused)
        {
            lock (_playbackCommandLock)
            {
                if (_isDisposed)
                {
                    return;
                }

                double seekOffset = 0;
                bool shouldRestart = false;
                lock (_audioLock)
                {
                    if (_playbackPaused == paused)
                    {
                        return;
                    }

                    if (paused)
                    {
                        _pausedOffsetSeconds = GetEstimatedPlaybackOffsetSecondsNoLock();
                        _playbackPaused = true;
                        _playbackClock.Reset();
                    }
                    else
                    {
                        _playbackPaused = false;
                        seekOffset = NormalizeOffsetNoLock(_pausedOffsetSeconds);
                        _playbackBaseOffsetSeconds = seekOffset;
                        ResetOrStartPlaybackClockNoLock(paused: false, _offlineRenderEnabled);
                        shouldRestart = true;
                    }
                }

                if (paused)
                {
                    StopVideoPipeline();
                    StopAudioPlayback();
                    return;
                }

                if (shouldRestart)
                {
                    if (!_initializationTask.IsCompleted && string.IsNullOrWhiteSpace(_videoPlaybackUrl))
                    {
                        // Local metadata initialization is already running through the
                        // shared bounded probe. Let it finish; the next capture request
                        // will start the decoder without spawning a duplicate probe.
                        return;
                    }

                    RestartVideoPipeline(seekOffset, shouldPause: false, forceReResolve: false);
                }
            }
        }

        public void SeekNormalized(double normalizedPosition)
        {
            lock (_playbackCommandLock)
            {
                if (_isDisposed)
                {
                    return;
                }

                double seekOffset;
                bool paused;
                lock (_audioLock)
                {
                    double duration = _estimatedDurationSeconds;
                    if (duration <= 0.001)
                    {
                        return;
                    }

                    double clamped = Math.Clamp(normalizedPosition, 0, 1);
                    seekOffset = NormalizeOffsetNoLock(duration * clamped);
                    _pausedOffsetSeconds = seekOffset;
                    _playbackBaseOffsetSeconds = seekOffset;
                    paused = _playbackPaused;
                    ResetOrStartPlaybackClockNoLock(paused, _offlineRenderEnabled);
                }

                RestartVideoPipeline(seekOffset, shouldPause: paused, forceReResolve: false);
            }
        }

        internal void SetInitialPlaybackOffsetSeconds(double offsetSeconds)
        {
            lock (_audioLock)
            {
                double normalized = NormalizeOffsetNoLock(offsetSeconds);
                _pausedOffsetSeconds = normalized;
                _playbackBaseOffsetSeconds = normalized;
                ResetOrStartPlaybackClockNoLock(_playbackPaused, _offlineRenderEnabled);
            }
        }

        internal bool ActivateLivePlaybackFromFirstFrame(
            double mediaAgeSeconds,
            long frameToken,
            bool deferAudioRefresh = false)
        {
            if (_offlineRenderEnabled)
            {
                return true;
            }

            bool shouldRefreshAudio;
            lock (_audioLock)
            {
                if (!_livePlaybackActivationPending)
                {
                    return true;
                }

                // A restarted pipeline deliberately retains its prior ready frame.
                // Do not release the new generation's clock merely because that
                // stale frame was returned while FFmpeg was still seeking.
                if (frameToken <= _livePlaybackActivationBaselineFrameToken ||
                    _offlineRenderEnabled ||
                    _isDisposed)
                {
                    return false;
                }

                // The live queue intentionally keeps the newest decoded frame. If
                // the UI did not consume immediately, align the playback clock and
                // eventual audio seek with that frame rather than the first queued
                // one. AutoClip charges the same bounded age to its visible phase.
                double age = double.IsFinite(mediaAgeSeconds)
                    ? Math.Max(0, mediaAgeSeconds)
                    : 0;
                double activatedOffset = NormalizeOffsetNoLock(_playbackBaseOffsetSeconds + age);
                _playbackBaseOffsetSeconds = activatedOffset;
                _pausedOffsetSeconds = activatedOffset;
                _livePlaybackActivationPending = false;
                if (_playbackPaused)
                {
                    _playbackClock.Reset();
                    shouldRefreshAudio = false;
                }
                else
                {
                    _playbackClock.Restart();
                    shouldRefreshAudio = true;
                }
            }

            if (shouldRefreshAudio && !deferAudioRefresh)
            {
                // Decoder/output-device setup must not delay publication of the
                // video frame that just activated the AutoClip phase.
                _ = Task.Run(RefreshAudioPlayback);
            }

            return true;
        }

        internal void RefreshActivatedAudioAfterHandoff()
        {
            _ = Task.Run(RefreshAudioPlayback);
        }

        internal double GetFirstDecodedFrameAgeSeconds()
        {
            long timestamp = Volatile.Read(ref _firstDecodedFrameTimestamp);
            return timestamp <= 0
                ? 0
                : Math.Max(0, Stopwatch.GetElapsedTime(timestamp).TotalSeconds);
        }

        internal double GetPlaybackClockElapsedForSmoke()
        {
            lock (_audioLock)
            {
                return _playbackClock.Elapsed.TotalSeconds;
            }
        }

        private void ResetOrStartPlaybackClockNoLock(bool paused, bool offlineRender)
        {
            if (paused || (_livePlaybackActivationPending && !offlineRender))
            {
                _playbackClock.Reset();
            }
            else
            {
                _playbackClock.Restart();
            }
        }

        public bool TryGetPlaybackState(out VideoPlaybackState playbackState)
        {
            lock (_audioLock)
            {
                double duration = _estimatedDurationSeconds;
                double position = GetEstimatedPlaybackOffsetSecondsNoLock();
                bool isSeekable = duration > 0.001;
                double normalized = isSeekable ? Math.Clamp(position / duration, 0, 1) : 0;
                playbackState = new VideoPlaybackState(duration, position, normalized, _playbackPaused, isSeekable);
                return true;
            }
        }

        private void RestartVideoPipeline(double startOffsetSeconds, bool shouldPause, bool forceReResolve)
        {
            lock (_playbackCommandLock)
            {
                if (_isDisposed)
                {
                    return;
                }

                StopVideoPipeline(preserveReadyFrame: true);
                StopAudioPlayback();

                _ended = false;
                _hasError = false;

                lock (_audioLock)
                {
                    double normalized = NormalizeOffsetNoLock(startOffsetSeconds);
                    if (!_offlineRenderEnabled && !shouldPause)
                    {
                        _livePlaybackActivationPending = true;
                        _livePlaybackActivationBaselineFrameToken = Volatile.Read(ref _readyFrameToken);
                    }
                    else
                    {
                        _livePlaybackActivationPending = false;
                    }
                    _pausedOffsetSeconds = normalized;
                    _playbackBaseOffsetSeconds = normalized;
                    _playbackPaused = shouldPause;
                    ResetOrStartPlaybackClockNoLock(shouldPause, _offlineRenderEnabled);
                }

                if (shouldPause)
                {
                    return;
                }

                if (forceReResolve || string.IsNullOrWhiteSpace(_videoPlaybackUrl))
                {
                    StartVideoReinitializationWorker(startOffsetSeconds);
                    return;
                }

                string playbackUrl = _videoPlaybackUrl;
                StartVideoDecodeWorker(playbackUrl, startOffsetSeconds);
                RefreshAudioPlayback();
            }
        }

        private void EnsureVideoWorkerStarted()
        {
            string? playbackUrl;
            lock (_videoPipelineLock)
            {
                if (_isDisposed || (_playbackPaused && (!_allowPausedPreview || _readyDownscaled != null)) || _workerTask != null)
                {
                    return;
                }

                playbackUrl = _videoPlaybackUrl;
            }

            if (string.IsNullOrWhiteSpace(playbackUrl))
            {
                return;
            }

            double startOffsetSeconds;
            lock (_audioLock)
            {
                if (_playbackPaused && !_allowPausedPreview)
                {
                    return;
                }

                startOffsetSeconds = GetEstimatedPlaybackOffsetSecondsNoLock();
            }

            StartVideoDecodeWorker(playbackUrl, startOffsetSeconds);
            RefreshAudioPlayback();
        }

        private void StartVideoDecodeWorker(string playbackUrl, double startOffsetSeconds)
        {
            var cts = new CancellationTokenSource();
            CancellationToken token = cts.Token;
            lock (_videoPipelineLock)
            {
                if (_isDisposed || (_playbackPaused && !_allowPausedPreview) || _workerTask != null)
                {
                    cts.Dispose();
                    return;
                }

                long generation = ++_videoPipelineGeneration;
                bool pausedPreview = _playbackPaused && _allowPausedPreview;
                Interlocked.Exchange(ref _firstDecodedFrameTimestamp, 0);
                _cts = cts;
                try
                {
                    _workerTask = RunBackgroundLongRunning(
                        () => FfmpegWorker(playbackUrl, token, startOffsetSeconds, generation, pausedPreview),
                        "LifeViz.VideoDecode");
                }
                catch
                {
                    _cts = null;
                    _videoPipelineGeneration++;
                    cts.Dispose();
                    throw;
                }
            }
        }

        private void StartVideoReinitializationWorker(double startOffsetSeconds)
        {
            var cts = new CancellationTokenSource();
            CancellationToken token = cts.Token;
            lock (_videoPipelineLock)
            {
                if (_isDisposed || _playbackPaused || _workerTask != null)
                {
                    cts.Dispose();
                    return;
                }

                long generation = ++_videoPipelineGeneration;
                Interlocked.Exchange(ref _firstDecodedFrameTimestamp, 0);
                _cts = cts;
                try
                {
                    _workerTask = RunBackgroundLongRunning(
                        () => ReinitializeAndDecode(token, startOffsetSeconds, generation),
                        "LifeViz.VideoInitialize");
                }
                catch
                {
                    _cts = null;
                    _videoPipelineGeneration++;
                    cts.Dispose();
                    throw;
                }
            }
        }

        private void ReinitializeAndDecode(CancellationToken token, double startOffsetSeconds, long generation)
        {
            InitializeAsync(token, generation).GetAwaiter().GetResult();
            if (token.IsCancellationRequested || _playbackPaused || !IsCurrentVideoPipeline(generation))
            {
                return;
            }

            string? playbackUrl = _videoPlaybackUrl;
            if (!string.IsNullOrWhiteSpace(playbackUrl))
            {
                FfmpegWorker(playbackUrl, token, startOffsetSeconds, generation);
            }
        }

        private void StopVideoPipeline(bool preserveReadyFrame = false)
        {
            CancellationTokenSource? cts;
            Task? workerTask;
            Process? process;
            lock (_videoPipelineLock)
            {
                _videoPipelineGeneration++;
                cts = _cts;
                _cts = null;
                workerTask = _workerTask;
                _workerTask = null;
                process = _process;
                _process = null;
            }

            try { cts?.Cancel(); } catch { }
            CancelSubtitleTimingCommand(process);
            FfmpegProcessManager.Shared.TerminateAndDispose(
                process,
                TimeSpan.FromMilliseconds(750));
            try { workerTask?.Wait(TimeSpan.FromMilliseconds(750)); } catch { }
            try { cts?.Dispose(); } catch { }

            lock (_lock)
            {
                _pendingRawFrames.Clear();
                _rawFramePool.Clear();
                if (!preserveReadyFrame)
                {
                    _readyDownscaled = null;
                    _readyRaw = null;
                    _readyWidth = 0;
                    _readyHeight = 0;
                    _readyDownscaledWidth = 0;
                    _readyDownscaledHeight = 0;
                }
            }
        }

        private byte[] AcquireRawFrameBufferNoLock(int requiredSize)
        {
            while (_rawFramePool.Count > 0)
            {
                byte[] buffer = _rawFramePool.Pop();
                if (buffer.Length == requiredSize)
                {
                    return buffer;
                }
            }

            return new byte[requiredSize];
        }

        private void RecycleRawFrameBufferNoLock(byte[] buffer, int requiredSize)
        {
            int maxPooledFrames = (_offlineRenderEnabled
                ? MaxQueuedOfflineRawFrames
                : MaxQueuedLiveRawFrames) * 2;
            if (buffer.Length == requiredSize && _rawFramePool.Count < maxPooledFrames)
            {
                _rawFramePool.Push(buffer);
            }
        }

        public void SetAudioEnabled(bool enabled)
        {
            lock (_audioLock)
            {
                _audioEnabled = enabled;
            }

            RefreshAudioPlayback();
        }

        public void SetLiveAudioAnalysisEnabled(bool enabled)
        {
            bool changed;
            lock (_audioLock)
            {
                changed = _liveAudioAnalysisEnabled != enabled;
                _liveAudioAnalysisEnabled = enabled;
            }

            if (!changed)
            {
                return;
            }

            StopAudioPlayback();
            RefreshAudioPlayback();
        }

        public int MixLiveAudioSamples(Span<float> destination)
        {
            if (destination.Length == 0)
            {
                return 0;
            }

            double volume;
            lock (_audioLock)
            {
                if (!_liveAudioAnalysisEnabled || !_audioEnabled || _livePlaybackActivationPending ||
                    _playbackPaused || _isDisposed)
                {
                    return 0;
                }

                volume = GetEffectiveVolumeNoLock();
            }

            if (volume <= 0.0001)
            {
                return 0;
            }

            int sampleCount;
            lock (_liveAudioAnalysisLock)
            {
                // Visual analysis follows the newest audio after UI/render stalls.
                // Playback and offline decoding retain their independent exact queues.
                int keep = Math.Min(destination.Length, 2048);
                int skip = Math.Max(0, _liveAudioAnalysisCount - keep);
                _liveAudioAnalysisReadIndex = (_liveAudioAnalysisReadIndex + skip) % LiveAudioAnalysisBufferCapacity;
                _liveAudioAnalysisCount -= skip;
                sampleCount = Math.Min(destination.Length, _liveAudioAnalysisCount);
                for (int i = 0; i < sampleCount; i++)
                {
                    destination[i] += _liveAudioAnalysisBuffer[_liveAudioAnalysisReadIndex] * (float)volume;
                    _liveAudioAnalysisReadIndex = (_liveAudioAnalysisReadIndex + 1) % LiveAudioAnalysisBufferCapacity;
                }

                _liveAudioAnalysisCount -= sampleCount;
            }

            return sampleCount;
        }

        public void SetMasterAudio(bool enabled, double volume)
        {
            bool shouldRefresh;
            bool shouldStop;
            lock (_audioLock)
            {
                _masterAudioEnabled = enabled;
                _masterAudioVolume = Math.Clamp(volume, 0, 1);
                ApplyOutputVolumeNoLock();
                shouldStop = GetEffectiveVolumeNoLock() <= 0.0001;
                shouldRefresh = !shouldStop && _audioEnabled && !_isDisposed &&
                                !IsAudioPipelineRunningNoLock();
            }

            if (shouldStop)
            {
                StopAudioPlayback();
                return;
            }

            if (shouldRefresh)
            {
                RefreshAudioPlayback();
            }
        }

        public void SetAudioVolume(double volume)
        {
            bool shouldRefresh;
            bool shouldStop;
            lock (_audioLock)
            {
                _sourceAudioVolume = Math.Clamp(volume, 0, 1);
                ApplyOutputVolumeNoLock();
                shouldStop = GetEffectiveVolumeNoLock() <= 0.0001;
                shouldRefresh = !shouldStop && _audioEnabled && !_isDisposed &&
                                !IsAudioPipelineRunningNoLock();
            }

            if (shouldStop)
            {
                StopAudioPlayback();
                return;
            }

            if (shouldRefresh)
            {
                RefreshAudioPlayback();
            }
        }

        private double GetEffectiveVolumeNoLock()
        {
            if (!_masterAudioEnabled)
            {
                return 0;
            }

            return Math.Clamp(_masterAudioVolume * _sourceAudioVolume, 0, 1);
        }

        private bool IsAudioPipelineRunningNoLock()
        {
            if (_audioDecodeProcess == null || _audioDecodeProcess.HasExited)
            {
                return false;
            }

            return _liveAudioAnalysisEnabled ||
                   (_audioOutput != null && _audioOutput.PlaybackState == PlaybackState.Playing);
        }

        private void ApplyOutputVolumeNoLock()
        {
            if (_audioOutput == null)
            {
                return;
            }

            _audioOutput.Volume = (float)GetEffectiveVolumeNoLock();
        }

        private void RefreshAudioPlayback()
        {
            string? playbackUrl;
            bool shouldBeEnabled;
            lock (_audioLock)
            {
                playbackUrl = _audioPlaybackUrl ?? _videoPlaybackUrl;
                shouldBeEnabled = !_isDisposed &&
                                  !BackgroundBakeWorker.IsWorker &&
                                  !_offlineRenderEnabled &&
                                  !_livePlaybackActivationPending &&
                                  _audioEnabled &&
                                  !_playbackPaused &&
                                  !string.IsNullOrWhiteSpace(playbackUrl) &&
                                  GetEffectiveVolumeNoLock() > 0.0001;
            }

            if (!shouldBeEnabled)
            {
                StopAudioPlayback();
                return;
            }

            lock (_audioLock)
            {
                if (IsAudioPipelineRunningNoLock())
                {
                    return;
                }
            }

            if (string.IsNullOrWhiteSpace(playbackUrl))
            {
                return;
            }

            StartAudioPlayback(playbackUrl);
        }

        private void StartAudioPlayback(string playbackUrl)
        {
            StopAudioPlayback();

            int fatalAudioError = 0;
            bool analysisOnly;
            long audioGeneration;
            lock (_audioLock)
            {
                analysisOnly = _liveAudioAnalysisEnabled;
                audioGeneration = ++_audioPipelineGeneration;
            }
            double seekSeconds;
            double audioClockOrigin;
            lock (_audioLock)
            {
                // Keep an unwrapped clock origin so a looping movie crossing its
                // duration does not confuse sample scheduling.
                double movieClock = _playbackBaseOffsetSeconds + _playbackClock.Elapsed.TotalSeconds;
                seekSeconds = NormalizeOffsetNoLock(movieClock);
                double decoderSeek = seekSeconds > 0.05 ? Math.Round(seekSeconds, 3) : 0;
                audioClockOrigin = movieClock + decoderSeek - seekSeconds;
            }
            string args = "-hide_banner -loglevel warning";
            if (seekSeconds > 0.05)
            {
                args += $" -ss {seekSeconds.ToString("0.###", CultureInfo.InvariantCulture)}";
            }
            args += BuildDecoderThreadArgs();
            if (_loopPlayback)
            {
                args += " -stream_loop -1";
            }
            args += $" -i \"{playbackUrl}\"{BuildDecodeDurationOutputArg()}";
            args += $" -map 0:a:{_audioTrack} -vn";
            // Audio starts only after the resumed video generation publishes its
            // first fresh frame. Pace the independently-seeking decoder from
            // the movie clock in the managed PCM worker. It limits lookahead and
            // drops stale samples after warm-up or a decoder stall.
            args += $" -af \"{BuildLiveAudioOutputFilter()}\"";
            args += " -ac 2 -ar 48000 -acodec pcm_s16le -f s16le -";

            Process? process = null;
            WaveOutEvent? output = null;
            CancellationTokenSource? audioCts = null;
            bool published = false;
            try
            {
                Logger.Info($"Starting ffmpeg audio decode: {args}");

                var psi = new ProcessStartInfo
                {
                    FileName = "ffmpeg",
                    Arguments = args,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardError = true,
                    RedirectStandardOutput = true
                };

                process = FfmpegProcessManager.Shared.Start(psi);

                TryLowerChildProcessPriority(process, $"ffmpeg audio decode for {DisplayName}", _lowContentionMode);

                process.ErrorDataReceived += (_, e) =>
                {
                    if (audioCts?.IsCancellationRequested != true &&
                        !_isDisposed &&
                        !string.IsNullOrWhiteSpace(e.Data) &&
                        !IsExpectedRealtimeResetWarning(e.Data))
                    {
                        Logger.Warn($"[ffmpeg-audio:{DisplayName}] {e.Data}");
                        if (IsFatalAudioError(e.Data))
                        {
                            Interlocked.Exchange(ref fatalAudioError, 1);
                        }
                    }
                };
                process.BeginErrorReadLine();

                BufferedWaveProvider? bufferProvider = null;
                if (!analysisOnly)
                {
                    bufferProvider = new BufferedWaveProvider(new WaveFormat(48000, 16, 2))
                    {
                        BufferDuration = TimeSpan.FromMilliseconds(300),
                        DiscardOnBufferOverflow = true
                    };
                    output = new WaveOutEvent
                    {
                        DesiredLatency = 80,
                        NumberOfBuffers = 2
                    };
                    output.Init(bufferProvider);
                    lock (_audioLock)
                    {
                        output.Volume = (float)GetEffectiveVolumeNoLock();
                    }
                }

                audioCts = new CancellationTokenSource();
                CancellationToken audioToken = audioCts.Token;

                bool shouldAbort = false;
                lock (_audioLock)
                {
                    shouldAbort = _isDisposed ||
                                  _offlineRenderEnabled ||
                                  !_audioEnabled ||
                                  _livePlaybackActivationPending ||
                                  _playbackPaused ||
                                  GetEffectiveVolumeNoLock() <= 0.0001 ||
                                  _liveAudioAnalysisEnabled != analysisOnly ||
                                  audioGeneration != _audioPipelineGeneration;
                    if (!shouldAbort)
                    {
                        _audioDecodeProcess = process;
                        _audioDecodeCts = audioCts;
                        _audioBuffer = bufferProvider;
                        _audioOutput = output;
                        published = true;
                        output?.Play();
                        _audioDecodeTask = RunBackgroundLongRunning(
                            () => AudioDecodeWorker(process, audioToken, audioClockOrigin, () => Volatile.Read(ref fatalAudioError) != 0),
                            "LifeViz.AudioDecode");
                    }
                }

                if (shouldAbort)
                {
                    try { audioCts.Cancel(); } catch { }
                    SafeStopOutput(output);
                    SafeKillProcess(process);
                    audioCts.Dispose();
                    return;
                }

                Logger.Info(analysisOnly
                    ? $"Started silent video-stack audio analysis for {DisplayName}."
                    : $"Started in-app audio for {DisplayName}.");
            }
            catch (Exception ex)
            {
                if (published)
                {
                    StopAudioPlayback();
                }
                else
                {
                    try { audioCts?.Cancel(); } catch { }
                    SafeStopOutput(output);
                    SafeKillProcess(process);
                    try { audioCts?.Dispose(); } catch { }
                }
                Logger.Warn($"Audio playback unavailable for {DisplayName}: {ex.Message}");
            }
        }

        private static bool IsFatalAudioError(string line)
        {
            if (string.IsNullOrWhiteSpace(line)) return false;

            return line.IndexOf("Failed to open file", StringComparison.OrdinalIgnoreCase) >= 0
                || line.IndexOf("No such file or directory", StringComparison.OrdinalIgnoreCase) >= 0
                || line.IndexOf("configure filtergraph", StringComparison.OrdinalIgnoreCase) >= 0
                || line.IndexOf("does not contain any stream", StringComparison.OrdinalIgnoreCase) >= 0
                || line.IndexOf("cannot open audio device", StringComparison.OrdinalIgnoreCase) >= 0
                || line.IndexOf("error while opening", StringComparison.OrdinalIgnoreCase) >= 0
                || line.IndexOf("matches no streams", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private double GetEstimatedPlaybackOffsetSeconds()
        {
            lock (_audioLock)
            {
                return GetEstimatedPlaybackOffsetSecondsNoLock();
            }
        }

        internal double GetPlaybackOffsetSecondsForDiagnostics() => GetEstimatedPlaybackOffsetSeconds();

        internal double GetPlaybackBaseOffsetSecondsForDiagnostics()
        {
            lock (_audioLock)
            {
                return NormalizeOffsetNoLock(_playbackBaseOffsetSeconds);
            }
        }

        private double GetEstimatedPlaybackOffsetSecondsNoLock()
        {
            if (_playbackPaused)
            {
                return NormalizeOffsetNoLock(_pausedOffsetSeconds);
            }

            if (_offlineRenderEnabled && _offlineRenderFps > 0)
            {
                return NormalizeOffsetNoLock(
                    _offlineStartOffsetSeconds + (_offlineFramesConsumed / (double)_offlineRenderFps));
            }

            double elapsed = _playbackClock.Elapsed.TotalSeconds;
            double offset = _playbackBaseOffsetSeconds + elapsed;
            return NormalizeOffsetNoLock(offset);
        }

        private double NormalizeOffsetNoLock(double offsetSeconds)
        {
            if (offsetSeconds < 0)
            {
                offsetSeconds = 0;
            }

            if (_loopPlayback && _estimatedDurationSeconds > 0.001)
            {
                offsetSeconds %= _estimatedDurationSeconds;
                if (offsetSeconds < 0)
                {
                    offsetSeconds += _estimatedDurationSeconds;
                }
            }
            else if (_estimatedDurationSeconds > 0.001)
            {
                offsetSeconds = Math.Clamp(offsetSeconds, 0, _estimatedDurationSeconds);
            }

            return offsetSeconds;
        }

        private void AudioDecodeWorker(Process process, CancellationToken token, double clockOrigin, Func<bool> hasFatalError)
        {
            int exitCode = 0;
            try
            {
                using var stream = process.StandardOutput.BaseStream;
                var buffer = new byte[8192];
                int carriedBytes = 0;
                long decodedFrames = 0;
                const int sampleRate = 48000, frameBytes = 4, lookaheadFrames = 5760; // 120 ms, stereo PCM16.
                while (!token.IsCancellationRequested)
                {
                    int read = stream.Read(buffer, carriedBytes, buffer.Length - carriedBytes);
                    if (read <= 0)
                    {
                        break;
                    }

                    int available = carriedBytes + read;
                    int alignedBytes = available - available % frameBytes;
                    long firstFrame = decodedFrames;
                    decodedFrames += alignedBytes / frameBytes;
                    long dueFrame;
                    // Read ahead only enough to cover normal output-device latency.
                    // A decoder resuming late may produce a burst; its obsolete PCM
                    // must be discarded rather than queued as lasting audio lag.
                    while (true)
                    {
                        lock (_audioLock)
                        {
                            if (!ReferenceEquals(_audioDecodeProcess, process) || _isDisposed || _playbackPaused || token.IsCancellationRequested)
                                return;
                            double elapsed = _playbackBaseOffsetSeconds + _playbackClock.Elapsed.TotalSeconds - clockOrigin;
                            dueFrame = Math.Max(0, (long)Math.Floor(elapsed * sampleRate));
                        }
                        long ahead = decodedFrames - dueFrame - lookaheadFrames;
                        if (ahead <= 0) break;
                        if (token.WaitHandle.WaitOne((int)Math.Clamp(ahead * 1000 / sampleRate, 1, 10))) return;
                    }
                    int skipBytes = (int)Math.Clamp(dueFrame - firstFrame, 0, alignedBytes / frameBytes) * frameBytes;
                    BufferedWaveProvider? provider;
                    bool analyzeSilently;
                    lock (_audioLock)
                    {
                        provider = _audioBuffer;
                        analyzeSilently = _liveAudioAnalysisEnabled;
                    }

                    if (analyzeSilently)
                    {
                        AppendLiveAudioAnalysisSamples(buffer.AsSpan(skipBytes, alignedBytes - skipBytes));
                    }
                    else
                    {
                        // A stalled device must not retain a queue of old audio
                        // while current chunks overflow and get discarded.
                        if (provider?.BufferedDuration.TotalMilliseconds > 200) provider.ClearBuffer();
                        provider?.AddSamples(buffer, skipBytes, alignedBytes - skipBytes);
                    }
                    carriedBytes = available - alignedBytes;
                    if (carriedBytes > 0) Buffer.BlockCopy(buffer, alignedBytes, buffer, 0, carriedBytes);
                }
            }
            catch (Exception ex)
            {
                if (!token.IsCancellationRequested)
                {
                    Logger.Warn($"Audio decode worker failed for {DisplayName}: {ex.Message}");
                }
            }
            finally
            {
                try
                {
                    if (!process.HasExited)
                    {
                        process.WaitForExit(200);
                    }
                }
                catch
                {
                    // Ignore wait failures.
                }

                try
                {
                    if (process.HasExited)
                    {
                        exitCode = process.ExitCode;
                    }
                }
                catch
                {
                    // Ignore exit code failures.
                }

                ClearAudioStateForProcess(process);
                Logger.Info($"ffmpeg audio decode exited for {DisplayName} (code {exitCode}).");

                bool shouldRestart;
                lock (_audioLock)
                {
                    shouldRestart = !token.IsCancellationRequested
                        && _audioEnabled
                        && !_livePlaybackActivationPending
                        && !_playbackPaused
                        && !_isDisposed
                        && _loopPlayback
                        && !_maxDecodeDurationSeconds.HasValue
                        && exitCode == 0
                        && !hasFatalError();
                }

                if (shouldRestart)
                {
                    Logger.Info($"Restarting audio decode for looping source: {DisplayName}");
                    Task.Run(RefreshAudioPlayback);
                }
            }
        }

        private void AppendLiveAudioAnalysisSamples(ReadOnlySpan<byte> pcm16Stereo)
        {
            int frameCount = pcm16Stereo.Length / 4;
            if (frameCount <= 0)
            {
                return;
            }

            lock (_liveAudioAnalysisLock)
            {
                for (int frame = 0; frame < frameCount; frame++)
                {
                    int offset = frame * 4;
                    short left = (short)(pcm16Stereo[offset] | (pcm16Stereo[offset + 1] << 8));
                    short right = (short)(pcm16Stereo[offset + 2] | (pcm16Stereo[offset + 3] << 8));
                    float mono = ((left + right) * 0.5f) / 32768f;

                    if (_liveAudioAnalysisCount == LiveAudioAnalysisBufferCapacity)
                    {
                        _liveAudioAnalysisReadIndex =
                            (_liveAudioAnalysisReadIndex + 1) % LiveAudioAnalysisBufferCapacity;
                        _liveAudioAnalysisCount--;
                    }

                    _liveAudioAnalysisBuffer[_liveAudioAnalysisWriteIndex] = mono;
                    _liveAudioAnalysisWriteIndex =
                        (_liveAudioAnalysisWriteIndex + 1) % LiveAudioAnalysisBufferCapacity;
                    _liveAudioAnalysisCount++;
                }
            }
        }

        private void ClearLiveAudioAnalysisBuffer()
        {
            lock (_liveAudioAnalysisLock)
            {
                _liveAudioAnalysisReadIndex = 0;
                _liveAudioAnalysisWriteIndex = 0;
                _liveAudioAnalysisCount = 0;
            }
        }

        private void StopAudioPlayback()
        {
            Process? processToStop;
            CancellationTokenSource? ctsToStop;
            Task? taskToWait;
            WaveOutEvent? outputToStop;
            lock (_audioLock)
            {
                _audioPipelineGeneration++;
                processToStop = _audioDecodeProcess;
                _audioDecodeProcess = null;
                ctsToStop = _audioDecodeCts;
                _audioDecodeCts = null;
                taskToWait = _audioDecodeTask;
                _audioDecodeTask = null;
                outputToStop = _audioOutput;
                _audioOutput = null;
                _audioBuffer = null;
            }

            ClearLiveAudioAnalysisBuffer();

            try
            {
                ctsToStop?.Cancel();
            }
            catch
            {
                // Ignore cancellation failures.
            }

            SafeStopOutput(outputToStop);
            SafeKillProcess(processToStop);

            if (taskToWait != null && Task.CurrentId != taskToWait.Id)
            {
                try
                {
                    taskToWait.Wait(200);
                }
                catch
                {
                    // Ignore wait failures.
                }
            }

            try
            {
                ctsToStop?.Dispose();
            }
            catch
            {
                // Ignore dispose failures.
            }
        }

        private void ClearAudioStateForProcess(Process process)
        {
            WaveOutEvent? outputToDispose = null;
            CancellationTokenSource? ctsToDispose = null;
            bool ownsCurrentPipeline = false;
            lock (_audioLock)
            {
                ownsCurrentPipeline = ReferenceEquals(_audioDecodeProcess, process);
                if (ownsCurrentPipeline)
                {
                    _audioDecodeProcess = null;

                    outputToDispose = _audioOutput;
                    _audioOutput = null;
                    _audioBuffer = null;

                    ctsToDispose = _audioDecodeCts;
                    _audioDecodeCts = null;
                    _audioDecodeTask = null;
                }
            }

            if (ownsCurrentPipeline)
            {
                SafeStopOutput(outputToDispose);
            }
            SafeKillProcess(process);
            try
            {
                ctsToDispose?.Dispose();
            }
            catch
            {
                // Ignore dispose failures.
            }
        }

        private static void SafeStopOutput(WaveOutEvent? output)
        {
            if (output == null)
            {
                return;
            }

            try
            {
                output.Stop();
            }
            catch
            {
                // Ignore stop failures.
            }
            try
            {
                output.Dispose();
            }
            catch
            {
                // Ignore dispose failures.
            }
        }

        private static void SafeKillProcess(Process? process)
        {
            FfmpegProcessManager.Shared.TerminateAndDispose(
                process,
                TimeSpan.FromMilliseconds(750));
        }

        internal static bool ProbeVideo(string path, out int width, out int height, out double durationSeconds)
        {
            width = 0;
            height = 0;
            durationSeconds = 0;

            if (!TryWaitForVideoProbe(path, out VideoProbeInfo probe))
            {
                return false;
            }

            width = probe.Width;
            height = probe.Height;
            durationSeconds = probe.DurationSeconds;
            return width > 0 && height > 0;
        }

        internal static string? ResolvePreferredVideoDecoder(string? codecName, bool hasAlpha)
        {
            if (!hasAlpha)
            {
                return null;
            }

            return codecName?.Trim().ToLowerInvariant() switch
            {
                "vp9" => "libvpx-vp9",
                "vp8" => "libvpx",
                _ => null
            };
        }

        internal static string BuildPreferredVideoDecoderInputArg(string? preferredDecoder)
        {
            // Probe text is external input, so decoder arguments stay on an
            // explicit allowlist instead of interpolating the reported codec.
            return preferredDecoder switch
            {
                // Match the same first video stream consumed by -map 0:v:0. An
                // unqualified input decoder would also be forced onto unrelated
                // secondary video streams in a multi-stream container.
                "libvpx-vp9" => " -c:v:0 libvpx-vp9",
                "libvpx" => " -c:v:0 libvpx",
                _ => string.Empty
            };
        }

        internal static (string codecName, bool hasAlpha, double frameRate) ParsePrimaryVideoStreamMetadata(string output)
        {
            if (string.IsNullOrWhiteSpace(output))
            {
                return (string.Empty, false, 0);
            }

            Match videoStream = Regex.Match(
                output,
                @"(?m)^[ \t]*Stream #0:[^\r\n]*?\bVideo:\s*(?<codec>[A-Za-z0-9_]+)\b[^\r\n]*");
            if (!videoStream.Success)
            {
                return (string.Empty, false, 0);
            }

            string codecName = videoStream.Groups["codec"].Value.ToLowerInvariant();
            int blockStart = videoStream.Index;
            int searchStart = videoStream.Index + videoStream.Length;
            Match nextStream = Regex.Match(
                output.Substring(searchStart),
                @"(?m)^[ \t]*Stream #0:");
            int blockEnd = nextStream.Success ? searchStart + nextStream.Index : output.Length;
            string streamBlock = output.Substring(blockStart, blockEnd - blockStart);

            bool alphaMetadata = Regex.IsMatch(
                streamBlock,
                @"(?im)^[ \t]*alpha_mode[ \t]*:[ \t]*1[ \t]*\r?$");
            bool alphaPixelFormat = Regex.IsMatch(
                videoStream.Value,
                @"(?i)\b(?:yuva[0-9a-z]*|gbrap[0-9a-z]*|rgba|bgra|argb|abgr)\b");
            double frameRate = 0;
            Match frameRateMatch = Regex.Match(
                videoStream.Value,
                @"(?i)(?<fps>\d+(?:\.\d+)?)\s*fps\b");
            if (frameRateMatch.Success &&
                double.TryParse(
                    frameRateMatch.Groups["fps"].Value,
                    NumberStyles.Float,
                    CultureInfo.InvariantCulture,
                    out double parsedFrameRate) &&
                double.IsFinite(parsedFrameRate) &&
                parsedFrameRate > 0)
            {
                frameRate = parsedFrameRate;
            }

            return (codecName, alphaMetadata || alphaPixelFormat, frameRate);
        }
        internal static VideoProbeInfo? ProbeVideoUncached(string path, int timeoutMilliseconds = VideoProbeTimeoutMilliseconds)
        {
            Process? process = null;
            try
            {
                timeoutMilliseconds = Math.Clamp(timeoutMilliseconds, 1, VideoProbeTimeoutMilliseconds);
                var psi = new ProcessStartInfo
                {
                    FileName = "ffmpeg",
                    UseShellExecute = false,
                    RedirectStandardError = true,
                    CreateNoWindow = true
                };
                psi.ArgumentList.Add("-hide_banner");
                psi.ArgumentList.Add("-nostats");
                psi.ArgumentList.Add("-i");
                psi.ArgumentList.Add(path);

                process = FfmpegProcessManager.Shared.Start(psi);

                TryLowerChildProcessPriority(process, "ffmpeg video probe", lowContentionMode: true);
                Task<string> stderrTask = process.StandardError.ReadToEndAsync();
                if (!process.WaitForExit(timeoutMilliseconds))
                {
                    FfmpegProcessManager.Shared.TerminateAndDispose(
                        process,
                        TimeSpan.FromMilliseconds(500));
                    try { stderrTask.Wait(TimeSpan.FromMilliseconds(500)); } catch { }
                    Logger.Warn($"Video probe timed out after {timeoutMilliseconds} ms: {System.IO.Path.GetFileName(path)}");
                    return null;
                }

                string output = stderrTask.ConfigureAwait(false).GetAwaiter().GetResult();

                var durationMatch = Regex.Match(output, @"Duration:\s*(\d+):(\d+):(\d+(?:\.\d+)?)");
                double durationSeconds = 0;
                if (durationMatch.Success &&
                    int.TryParse(durationMatch.Groups[1].Value, out int hours) &&
                    int.TryParse(durationMatch.Groups[2].Value, out int minutes) &&
                    double.TryParse(durationMatch.Groups[3].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double seconds))
                {
                    durationSeconds = (hours * 3600) + (minutes * 60) + seconds;
                }
                
                Match videoStream = Regex.Match(
                    output,
                    @"(?m)^[ \t]*Stream #0:[^\r\n]*?\bVideo:\s*(?<codec>[A-Za-z0-9_]+)\b[^\r\n]*");
                int videoDescriptionIndex = videoStream.Success
                    ? videoStream.Value.IndexOf("Video:", StringComparison.Ordinal)
                    : -1;
                Match dimensions = videoDescriptionIndex >= 0
                    ? Regex.Match(
                        videoStream.Value.Substring(videoDescriptionIndex),
                        @",\s*(?<width>\d{1,6})x(?<height>\d{1,6})(?:[,\s]|$)")
                    : Match.Empty;
                if (dimensions.Success &&
                    int.TryParse(dimensions.Groups["width"].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int width) &&
                    int.TryParse(dimensions.Groups["height"].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int height) &&
                    width > 0 &&
                    height > 0)
                {
                    (string codecName, bool hasAlpha, double frameRate) = ParsePrimaryVideoStreamMetadata(output);
                    return new VideoProbeInfo(width, height, durationSeconds, codecName, hasAlpha, frameRate,
                        MoviePlaylistSettings.ParseSubtitleTracks(output), MoviePlaylistSettings.ParseAudioTracks(output));
                }
            }
            catch (Exception ex)
            {
                Logger.Warn($"Probe failed: {ex.Message}");
            }
            finally
            {
                FfmpegProcessManager.Shared.TerminateAndDispose(
                    process,
                    TimeSpan.FromMilliseconds(500));
            }

            return null;
        }
    }
            
    internal sealed class VideoSequenceSession : IDisposable
    {

        private readonly List<string> _paths;
        private readonly string _displayName;
        private readonly object _lock = new();
        private int _index;
        private VideoSession? _current;
        private Task<VideoSession.VideoProbeInfo?>? _pendingAdvanceTask;
        private int _pendingAdvanceIndex = -1;
        private int _errorStreak;
        private bool _hasError;
        private bool _audioEnabled;
        private double _audioVolume = 1.0;
        private bool _masterAudioEnabled = true;
        private double _masterAudioVolume = 1.0;
        private bool _liveAudioAnalysisEnabled;
        private bool _playbackPaused;
        private bool _lowContentionMode;
        private int _decoderThreadLimit;
        private int _videoDecodeFpsLimit;
        private bool _offlineRenderEnabled;
        private int _offlineRenderFps;
        private long _offlineProbeDeadlineTimestamp;
        private bool _offlineProbeBudgetExhausted;
        private FileCaptureFrame? _lastFrame;
        private MoviePlaylistSettings? _playlist;
        private double _pendingStartSeconds;
        public string SubtitleStatus { get; private set; } = string.Empty;
        public string AudioStatus { get; private set; } = string.Empty;
            
        public VideoSequenceSession(IReadOnlyList<string> paths, MoviePlaylistSettings? playlist = null)
        {
            _paths = new List<string>(paths);
            _displayName = BuildDisplayName(_paths);
            _index = 0;
            _playlist = playlist?.Clone();
            if (_playlist?.ResumePlayback == true)
            {
                int bookmarked = _playlist.Movies.ToList().FindIndex(movie => movie.Id == _playlist.BookmarkMovieId);
                if (bookmarked >= 0)
                {
                    _index = bookmarked;
                    _pendingStartSeconds = MoviePlaylistSettings.NormalizeSeconds(_playlist.BookmarkSeconds);
                }
            }
            if (_paths.Count > 0) ScheduleProbe(_index);
        }

        public (Guid movieId, double seconds) GetBookmark()
        {
            lock (_lock)
            {
                int index = _pendingAdvanceIndex >= 0 ? _pendingAdvanceIndex : _index;
                Guid id = _playlist?.Movies.ElementAtOrDefault(index)?.Id ?? Guid.Empty;
                double seconds = _current?.TryGetPlaybackState(out var state) == true ? state.PositionSeconds : _pendingStartSeconds;
                return (id, seconds);
            }
        }

        public void UpdatePlaylist(MoviePlaylistSettings settings)
        {
            lock (_lock)
            {
                var bookmark = GetBookmark();
                var oldMovie = _playlist?.Movies.FirstOrDefault(movie => movie.Id == bookmark.movieId);
                var next = settings.Clone();
                if (next.Movies.Any(movie => movie.Id == Guid.Empty) || next.Movies.Select(movie => movie.Id).Distinct().Count() != next.Movies.Count)
                    throw new InvalidDataException("Playlist movies must have unique IDs.");
                int index = next.Movies.ToList().FindIndex(movie => movie.Id == bookmark.movieId);
                var newMovie = next.Movies.ElementAtOrDefault(index);
                bool keepDecoder = oldMovie != null && newMovie != null &&
                    oldMovie.FilePath == newMovie.FilePath && oldMovie.SubtitleMode == newMovie.SubtitleMode &&
                    oldMovie.SubtitlePath == newMovie.SubtitlePath && oldMovie.SubtitleTrack == newMovie.SubtitleTrack &&
                    oldMovie.AudioTrack == newMovie.AudioTrack;
                _playlist = next;
                _paths.Clear();
                _paths.AddRange(next.Movies.Select(movie => movie.FilePath));
                _index = index >= 0 ? index : Math.Min(_index, Math.Max(0, _paths.Count - 1));
                if (keepDecoder && _current != null)
                {
                    _current.SetSubtitleDelay(newMovie!.SubtitleDelaySeconds);
                    return;
                }
                RetireCurrent();
                _lastFrame = null;
                _pendingAdvanceTask = null;
                _pendingAdvanceIndex = -1;
                _hasError = false;
                _errorStreak = 0;
                _pendingStartSeconds = index >= 0 ? bookmark.seconds : 0;
                if (_paths.Count > 0) ScheduleProbe(_index);
            }
        }

        public bool JumpToMovie(Guid movieId, double seconds)
        {
            lock (_lock)
            {
                int index = _playlist?.Movies.ToList().FindIndex(movie => movie.Id == movieId) ?? -1;
                if (index < 0) return false;
                RetireCurrent();
                _lastFrame = null;
                _index = index;
                _hasError = false;
                _errorStreak = 0;
                _pendingStartSeconds = MoviePlaylistSettings.NormalizeSeconds(seconds);
                ScheduleProbe(index);
                return true;
            }
        }

        internal (long videoGeneration, long audioGeneration, int? videoPid, int? audioPid) GetSubtitlePipelineStateForSmoke() =>
            _current?.GetSubtitlePipelineStateForSmoke() ?? default;

        internal void SetLiveFrameReadDelayForSmoke(int milliseconds)
        {
            if (_current != null) _current.SetLiveFrameReadDelayForSmoke(milliseconds);
        }

        public string PlaybackStatus => _current?.LiveVideoRecoveryStatus ?? string.Empty;

        private void RetireCurrent()
        {
            if (_current != null)
            {
                _current.RequestRetirement();
                MediaDisposalQueue.Enqueue(_current, "movie playlist decoder");
            }
            _current = null;
        }
            
                    public IReadOnlyList<string> Paths => _paths;
                    public string DisplayName => _displayName;
            
                    public FileCaptureState State
                    {
                        get
                        {
                            if (_hasError || _offlineProbeBudgetExhausted)
                            {
                                return FileCaptureState.Error;
                            }

                            lock (_lock)
                            {
                                if (_pendingAdvanceTask != null)
                                {
                                    return FileCaptureState.Pending;
                                }

                                if (_current == null)
                                {
                                    return _lastFrame.HasValue
                                        ? FileCaptureState.Ready
                                        : FileCaptureState.Pending;
                                }

                                return _current.State;
                            }
                        }
                    }
            
                    public FileCaptureFrame? CaptureFrame(int targetWidth, int targetHeight, FitMode fitMode, bool includeSource)
                    {
                        TryPromotePendingAdvance();
                        if (_offlineRenderEnabled)
                        {
                            WaitForPendingAdvanceForOffline();
                        }

                        if (_hasError || _offlineProbeBudgetExhausted)
                        {
                            return _lastFrame;
                        }

                        VideoSession? current;
                        lock (_lock)
                        {
                            current = _current;
                        }

                        if (current == null)
                        {
                            return _lastFrame;
                        }
            
                        var frame = current.CaptureFrame(targetWidth, targetHeight, fitMode, includeSource);
                        if (frame.HasValue)
                        {
                            _lastFrame = frame;
                            _errorStreak = 0;
                        }

                        // A stopped decoder may already have reached EOF while its
                        // queued frames were still being consumed. Hold the selected
                        // movie while paused; resuming restarts at the held position.
                        if (!_playbackPaused && current.ConsumeEnded())
                        {
                            BeginAdvance(isError: false);
                            return frame ?? _lastFrame;
                        }
            
                        if (current.State == FileCaptureState.Error)
                        {
                            if (_playlist != null && current.HasSubtitles)
                            {
                                current.TryGetPlaybackState(out var position);
                                current.ConfigureSubtitles(null, null);
                                current.SeekNormalized(position.NormalizedPosition);
                                SubtitleStatus = "Subtitle decode failed; playing without subtitles";
                                Logger.Warn($"Retrying movie without subtitles: {_paths[_index]}");
                                return frame ?? _lastFrame;
                            }
                            if (!BeginAdvance(isError: true))
                            {
                                Logger.Warn($"All videos in sequence failed: {_displayName}");
                                _hasError = true;
                            }

                            return frame ?? _lastFrame;
                        }
            
                        return frame ?? _lastFrame;
                    }
            
        internal Action? ReleaseCrateMedia(IReadOnlySet<string> paths)
        {
            lock (_lock)
            {
                int index = _pendingAdvanceIndex >= 0 ? _pendingAdvanceIndex : _index;
                if (index >= _paths.Count || !paths.Contains(_paths[index]))
                    return null;

                if (_current?.TryGetPlaybackState(out var playback) == true)
                    _pendingStartSeconds = playback.PositionSeconds;
                _current?.Dispose();
                _current = null;
                _pendingAdvanceTask = null;
                _pendingAdvanceIndex = -1;
                _hasError = false;
                _errorStreak = 0;
                _offlineProbeDeadlineTimestamp = 0;
                _offlineProbeBudgetExhausted = false;
                return () => ScheduleProbe(index);
            }
        }

        public void Restart()
        {
            _hasError = false;
            _errorStreak = 0;
            _offlineProbeDeadlineTimestamp = 0;
            _offlineProbeBudgetExhausted = false;
            lock (_lock)
            {
                _pendingAdvanceTask = null;
                _pendingAdvanceIndex = -1;
            }
            _current?.Dispose();
            _current = null;
            _index = 0;
            _pendingStartSeconds = 0;
            _lastFrame = null;
            if (_paths.Count > 0) ScheduleProbe(_index);
        }

        public void SetAudioEnabled(bool enabled)
        {
            _audioEnabled = enabled;
            _current?.SetAudioEnabled(enabled);
        }

        public void SetAudioVolume(double volume)
        {
            _audioVolume = Math.Clamp(volume, 0, 1);
            _current?.SetAudioVolume(_audioVolume);
        }

        public void SetAudioMaster(bool enabled, double volume)
        {
            _masterAudioEnabled = enabled;
            _masterAudioVolume = Math.Clamp(volume, 0, 1);
            _current?.SetMasterAudio(_masterAudioEnabled, _masterAudioVolume);
        }

        public void SetLiveAudioAnalysisEnabled(bool enabled)
        {
            _liveAudioAnalysisEnabled = enabled;
            _current?.SetLiveAudioAnalysisEnabled(enabled);
        }

        public void SetPlaybackPaused(bool paused)
        {
            VideoSession? current;
            lock (_lock)
            {
                if (_playbackPaused == paused)
                {
                    return;
                }

                _playbackPaused = paused;
                current = _current;
            }

            current?.SetPlaybackPaused(paused);
        }

        public void SetPerformanceSettings(bool lowContentionMode, int decoderThreadLimit, int videoDecodeFpsLimit)
        {
            _lowContentionMode = lowContentionMode;
            _decoderThreadLimit = Math.Clamp(decoderThreadLimit, 0, 8);
            _videoDecodeFpsLimit = Math.Clamp(videoDecodeFpsLimit, 0, 144);
            _current?.SetPerformanceSettings(_lowContentionMode, _decoderThreadLimit, _videoDecodeFpsLimit);
        }

        public void SetOfflineRenderMode(bool enabled, int fps)
        {
            bool restartAfterBudgetFailure = !enabled &&
                                             _offlineProbeBudgetExhausted &&
                                             _current == null;
            _offlineRenderEnabled = enabled;
            _offlineRenderFps = enabled ? Math.Clamp(fps, 1, 144) : 0;
            _offlineProbeDeadlineTimestamp = 0;
            _offlineProbeBudgetExhausted = false;
            _current?.SetOfflineRenderMode(_offlineRenderEnabled, _offlineRenderFps);
            if (restartAfterBudgetFailure)
            {
                ScheduleProbe(_index);
            }
        }

        public bool MixOfflineAudioFrame(Span<float> destination)
        {
            if (!_offlineRenderEnabled)
            {
                return false;
            }

            TryPromotePendingAdvance();
            WaitForPendingAdvanceForOffline();

            return _current?.MixOfflineAudioFrame(destination) == true;
        }

        public int MixLiveAudioSamples(Span<float> destination)
        {
            TryPromotePendingAdvance();
            return _current?.MixLiveAudioSamples(destination) ?? 0;
        }

        public void SeekNormalized(double normalizedPosition)
        {
            _current?.SeekNormalized(normalizedPosition);
        }

        public bool TryGetPlaybackState(out VideoPlaybackState playbackState)
        {
            if (_current == null)
            {
                playbackState = default;
                return false;
            }

            return _current.TryGetPlaybackState(out playbackState);
        }
            
                    public void Dispose()
                    {
                        lock (_lock)
                        {
                            _pendingAdvanceTask = null;
                            _pendingAdvanceIndex = -1;
                        }
                        _current?.Dispose();
                        _current = null;
                    }
            
        private bool BeginAdvance(bool isError)
        {
            lock (_lock)
            {
                if (_pendingAdvanceTask != null)
                {
                    return true;
                }
            }

            if (isError)
            {
                _errorStreak++;
                if (_errorStreak >= _paths.Count)
                {
                    return false;
                }
            }
            else
            {
                _errorStreak = 0;
            }

            VideoSession? previous;
            int nextIndex;
            lock (_lock)
            {
                previous = _current;
                _current = null;
                nextIndex = (_index + 1) % _paths.Count;
                _pendingStartSeconds = 0;
            }
            ScheduleProbe(nextIndex);

            if (previous != null)
            {
                    MediaDisposalQueue.Enqueue(previous, "video sequence decoder");
            }

            return true;
        }

        private void TryPromotePendingAdvance()
        {
            for (int attempts = 0; attempts < _paths.Count; attempts++)
            {
                Task<VideoSession.VideoProbeInfo?>? pendingTask;
                int pendingIndex;
                lock (_lock)
                {
                    pendingTask = _pendingAdvanceTask;
                    pendingIndex = _pendingAdvanceIndex;
                }

                if (pendingTask == null || !pendingTask.IsCompleted)
                {
                    return;
                }

                VideoSession.VideoProbeInfo? probe = null;
                try
                {
                    probe = pendingTask.GetAwaiter().GetResult();
                }
                catch (Exception ex)
                {
                    Logger.Warn($"Failed to prepare video sequence {_displayName}. {ex.Message}");
                }

                lock (_lock)
                {
                    if (!ReferenceEquals(_pendingAdvanceTask, pendingTask))
                    {
                        continue;
                    }

                    _pendingAdvanceTask = null;
                    _pendingAdvanceIndex = -1;
                }

                if (probe.HasValue)
                {
                    lock (_lock)
                    {
                        var nextSession = CreateSequenceVideoSession(
                            _paths[pendingIndex],
                            probe.Value,
                            _playbackPaused,
                            pendingIndex);
                        _current = nextSession;
                        _index = pendingIndex;
                        _pendingStartSeconds = 0;
                    }
                    _hasError = false;
                    _offlineProbeDeadlineTimestamp = 0;
                    _offlineProbeBudgetExhausted = false;
                    return;
                }

                _errorStreak++;
                if (_errorStreak >= _paths.Count)
                {
                    _hasError = true;
                    Logger.Warn($"All videos in sequence failed to probe: {_displayName}");
                    return;
                }

                _pendingStartSeconds = 0;
                ScheduleProbe((pendingIndex + 1) % _paths.Count);
            }
        }

        private void WaitForPendingAdvanceForOffline()
        {
            if (_offlineProbeBudgetExhausted)
            {
                return;
            }

            if (_offlineProbeDeadlineTimestamp == 0)
            {
                _offlineProbeDeadlineTimestamp = Stopwatch.GetTimestamp() +
                                                 (long)Math.Ceiling(
                                                     (VideoProbeTimeoutMilliseconds + VideoProbeWaitGraceMilliseconds) *
                                                     Stopwatch.Frequency / 1000.0);
            }

            long deadlineTimestamp = _offlineProbeDeadlineTimestamp;
            for (int attempts = 0; attempts < _paths.Count; attempts++)
            {
                TryPromotePendingAdvance();

                Task<VideoSession.VideoProbeInfo?>? pendingTask;
                lock (_lock)
                {
                    if (_current != null || _hasError)
                    {
                        return;
                    }
                    pendingTask = _pendingAdvanceTask;
                }

                if (pendingTask == null)
                {
                    return;
                }

                int remainingMilliseconds = GetRemainingProbeMilliseconds(deadlineTimestamp);
                if (remainingMilliseconds <= 0)
                {
                    ExhaustOfflineProbeBudget();
                    return;
                }

                bool completed = false;
                try
                {
                    completed = pendingTask.Wait(remainingMilliseconds);
                }
                catch (AggregateException)
                {
                    // TryPromotePendingAdvance records the underlying failure.
                    completed = true;
                }

                if (!completed)
                {
                    ExhaustOfflineProbeBudget();
                    return;
                }
            }

            TryPromotePendingAdvance();
        }

        private void ExhaustOfflineProbeBudget()
        {
            _offlineProbeBudgetExhausted = true;
            lock (_lock)
            {
                _pendingAdvanceTask = null;
                _pendingAdvanceIndex = -1;
            }
            Logger.Warn($"Offline sequence probe budget expired; skipping source for this render: {_displayName}");
        }

        private void ScheduleProbe(int index)
        {
            Task<VideoSession.VideoProbeInfo?> probeTask = GetVideoProbeAsync(_paths[index]);
            lock (_lock)
            {
                _pendingAdvanceIndex = index;
                _pendingAdvanceTask = probeTask;
            }
        }

        private VideoSession CreateSequenceVideoSession(
            string path,
            VideoSession.VideoProbeInfo probe,
            bool playbackPaused,
            int movieIndex)
        {
            var session = new VideoSession(path, loopPlayback: false, probe);
            if (_playlist != null)
            {
                session.EnablePausedPreview();
                var movie = _playlist.Movies[movieIndex];
                int audioTrack = movie.AudioTrack < probe.AudioTracks.Length ? movie.AudioTrack : 0;
                session.ConfigureAudioTrack(audioTrack);
                AudioStatus = probe.AudioTracks.Length == 0 ? "No audio tracks" :
                    "Audio: " + probe.AudioTracks[audioTrack].Label + (audioTrack != movie.AudioTrack ? " — saved track unavailable; using first track" : "");
                SubtitleStatus = "Subtitles off";
                if (movie.SubtitleMode == "Srt")
                {
                    if (!string.IsNullOrWhiteSpace(movie.SubtitlePath) && File.Exists(movie.SubtitlePath))
                    {
                        session.ConfigureSubtitles(movie.SubtitlePath, null, movie.SubtitleDelaySeconds);
                        SubtitleStatus = "SRT: " + System.IO.Path.GetFileName(movie.SubtitlePath);
                    }
                    else SubtitleStatus = "SRT file missing; playing without subtitles";
                }
                else if (movie.SubtitleMode == "Embedded")
                {
                    var embeddedTrack = probe.SubtitleTracks.ElementAtOrDefault(movie.SubtitleTrack);
                    string? codec = embeddedTrack?.Codec;
                    if (codec != null && MoviePlaylistSettings.IsTextSubtitle(codec))
                    {
                        session.ConfigureSubtitles(path, movie.SubtitleTrack, movie.SubtitleDelaySeconds);
                        SubtitleStatus = "Embedded: " + embeddedTrack!.Label;
                    }
                    else SubtitleStatus = codec == null ? "No embedded subtitle at this track" : "Bitmap subtitles require an external SRT";
                }
            }
            // Keep seeks just before EOF so the non-looping decoder can publish
            // a frame before advancing, rather than normalize back to time zero.
            session.SetInitialPlaybackOffsetSeconds(Math.Min(_pendingStartSeconds, Math.Max(0, probe.DurationSeconds - 0.1)));
            session.SetMasterAudio(_masterAudioEnabled, _masterAudioVolume);
            session.SetLiveAudioAnalysisEnabled(_liveAudioAnalysisEnabled);
            session.SetAudioVolume(_audioVolume);
            session.SetAudioEnabled(_audioEnabled);
            session.SetPlaybackPaused(playbackPaused);
            session.SetPerformanceSettings(_lowContentionMode, _decoderThreadLimit, _videoDecodeFpsLimit);
            session.SetOfflineRenderMode(_offlineRenderEnabled, _offlineRenderFps);
            return session;
        }
            
                    private static string BuildDisplayName(IReadOnlyList<string> paths)
                    {
                        if (paths == null || paths.Count == 0)
                        {
                            return "Video Sequence";
                        }
            
                        string baseName = Path.GetFileName(paths[0]);
                        if (paths.Count == 1)
                        {
                            return baseName;
                        }
            
                return $"{baseName} (+{paths.Count - 1})";
                    }
                }

    internal sealed class AutoClipSession : IDisposable
    {
        private const double DecoderLifetimeGraceSeconds = 0.1;
        private const double DecoderStartupTimeoutSeconds = 10.0;
        private const double HandoffContinuationReserveSeconds = 1.0;
        private const double HandoffPreopenLeadSeconds = 1.0;

        private enum Phase
        {
            Uninitialized,
            Preparing,
            Playing,
            Delaying,
            Empty
        }

        private sealed class PendingClipRequest
        {
            public PendingClipRequest(
                string path,
                Task<VideoSession.VideoProbeInfo?> probeTask,
                double requestedClipSeconds,
                double randomUnit,
                bool loopSelectedFile,
                bool playWholeFile = false,
                double? explicitStartSeconds = null,
                double elapsedSeconds = 0)
            {
                Path = path;
                ProbeTask = probeTask;
                RequestedClipSeconds = requestedClipSeconds;
                RandomUnit = randomUnit;
                LoopSelectedFile = loopSelectedFile;
                PlayWholeFile = playWholeFile;
                ExplicitStartSeconds = explicitStartSeconds;
                ElapsedSeconds = elapsedSeconds;
            }

            public string Path { get; }
            public Task<VideoSession.VideoProbeInfo?> ProbeTask { get; }
            public double RequestedClipSeconds { get; }
            public double RandomUnit { get; }
            public bool LoopSelectedFile { get; }
            public bool PlayWholeFile { get; }
            public double? ExplicitStartSeconds { get; }
            public double ElapsedSeconds { get; }
        }

        private readonly List<string> _paths = new();
        private readonly object _pathsLock = new();
        private readonly object _stateLock = new();
        private readonly Stopwatch _clock = Stopwatch.StartNew();
        private readonly int _offlineSeed = Random.Shared.Next();
        private Random _random = new();
        private IAutoClipPlayback? _current;
        private IAutoClipPlayback? _handoffOutgoing;
        private Func<string, TempoSyncSettings>? _tempoSync;
        private (int Width, int Height, FitMode Fit)? _tempoPrefetchTarget;
        private string? _handoffOutgoingPath;
        private PendingClipRequest? _pendingClip;
        private FileCaptureFrame? _lastFrame;
        private string? _lastFramePath;
        private string? _currentPath;
        private Phase _phase = Phase.Uninitialized;
        private double _phaseStartSeconds;
        private double _phaseEndSeconds;
        private bool _phaseAwaitingFirstFrame;
        private bool _resumeAwaitingFreshFrame;
        private double _resumeWarmupStartSeconds;
        private double _resumeStartupDeadlineSeconds;
        private double _pendingPhaseDurationSeconds;
        private double _pendingPhaseElapsedSeconds;
        private double _decoderStartupDeadlineSeconds;
        private double _lastCaptureTimelineSeconds;
        private double _minClipSeconds;
        private double _maxClipSeconds;
        private double _minDelaySeconds;
        private double _maxDelaySeconds;
        private bool _loopSelectedFile;
        private bool _startWithDelay;
        private bool _playInOrder;
        private bool _playWholeFile;
        private int _nextFileIndex;
        private int _savedLiveNextFileIndex;
        private int _probeFailureStreak;
        private bool _audioEnabled;
        private double _audioVolume = 1.0;
        private bool _masterAudioEnabled = true;
        private double _masterAudioVolume = 1.0;
        private bool _liveAudioAnalysisEnabled;
        private bool _playbackPaused;
        private bool _lowContentionMode;
        private int _decoderThreadLimit;
        private int _videoDecodeFpsLimit;
        private bool _offlineRenderEnabled;
        private int _offlineRenderFps;
        private long _offlineFrameIndex;
        private long _offlineProbeDeadlineTimestamp;
        private bool _offlineProbeBudgetExhausted;
        private Phase _savedLivePhase;
        private string? _savedLivePath;
        private double _savedLivePlaybackSeconds;
        private double _savedLivePhaseRemainingSeconds;
        private double _savedLivePhaseElapsedSeconds;
        private double _savedLiveClipDurationSeconds;
        private bool _settingsInitialized;
        private bool _disposed;
        private int _smokeNextHandoffPromotionDelayMilliseconds;
        private long _smokeHandoffPromotionNotBeforeTimestamp;
        private int _handoffCompletionCount;
        private bool _handoffPendingCompletion;
        private double _handoffSwitchNotBeforeSeconds;
        private double _currentHandoffContinuationSeconds;
        private double _handoffOutgoingPhaseStartSeconds;
        private double _handoffOutgoingPhaseEndSeconds;
        private double? _smokeNextClipRandomUnit;

        public AutoClipSession(
            IReadOnlyList<string> paths,
            double minClipSeconds,
            double maxClipSeconds,
            double minDelaySeconds,
            double maxDelaySeconds)
        {
            ApplySettings(paths, minClipSeconds, maxClipSeconds, minDelaySeconds, maxDelaySeconds);
        }

        public IReadOnlyList<string> Paths
        {
            get
            {
                lock (_pathsLock)
                {
                    return _paths.ToArray();
                }
            }
        }
        public string DisplayName => _paths.Count == 0 ? "AutoClip" : $"AutoClip ({_paths.Count})";
        public string? CurrentPath => _currentPath;
        public string? CurrentFramePath => _lastFramePath;
        public bool IsDelaying => _phase == Phase.Delaying && !_handoffPendingCompletion;
        public bool IsEmpty => _paths.Count == 0;
        public FileCaptureState State => _offlineProbeBudgetExhausted
            ? FileCaptureState.Error
            : _paths.Count == 0
            ? FileCaptureState.Ready
            : _current?.State ?? _handoffOutgoing?.State ?? FileCaptureState.Pending;

        public double GetVisualOpacity(double fadeSeconds)
        {
            if (_handoffPendingCompletion && _lastFrame.HasValue)
            {
                return CalculatePhaseOpacity(
                    fadeSeconds,
                    _handoffOutgoingPhaseStartSeconds,
                    _handoffOutgoingPhaseEndSeconds);
            }

            if (_phase == Phase.Preparing && _lastFrame.HasValue)
            {
                // A cached probe is normally promoted on the next capture tick.
                // Keep zero-fade retained-frame continuity during that brief
                // preparing state; a faded-out prior phase stays transparent.
                return fadeSeconds <= 0.0001 ? 1 : 0;
            }

            if (_phase != Phase.Playing || _current == null)
            {
                return 0;
            }

            if (_phaseAwaitingFirstFrame)
            {
                // With no fade, keep the prior clip's last frame visible while the
                // replacement decoder warms. With a fade, the prior frame already
                // faded out at its phase boundary; do not make it pop back in as if
                // it belonged to the new phase.
                return _lastFrame.HasValue && fadeSeconds <= 0.0001 ? 1 : 0;
            }

            return CalculatePhaseOpacity(fadeSeconds, _phaseStartSeconds, _phaseEndSeconds);
        }

        private double CalculatePhaseOpacity(double fadeSeconds, double phaseStart, double phaseEnd)
        {
            double duration = Math.Max(0, phaseEnd - phaseStart);
            double effectiveFade = Math.Min(Math.Clamp(fadeSeconds, 0, 10), duration / 2.0);
            if (effectiveFade <= 0.0001)
            {
                return 1;
            }

            double elapsed = Math.Max(0, _lastCaptureTimelineSeconds - phaseStart);
            double remaining = Math.Max(0, phaseEnd - _lastCaptureTimelineSeconds);
            return Math.Clamp(Math.Min(elapsed / effectiveFade, remaining / effectiveFade), 0, 1);
        }

        public void UpdateSettings(
            IReadOnlyList<string> paths,
            double minClipSeconds,
            double maxClipSeconds,
            double minDelaySeconds,
            double maxDelaySeconds)
        {
            lock (_stateLock)
            {
                if (_disposed) return;
                var previousPaths = _paths.ToArray();
                int previousNextIndex = _nextFileIndex;
                if (!ApplySettings(paths, minClipSeconds, maxClipSeconds, minDelaySeconds, maxDelaySeconds)) return;

                if (_paths.Count == 0)
                {
                    ResetSchedule();
                    return;
                }

                // Keep the active/prepared clip and its clock. Follow that file in
                // the edited order; if removed, find its next surviving successor.
                int anchor = _paths.FindIndex(path => string.Equals(path, _currentPath, StringComparison.OrdinalIgnoreCase));
                _nextFileIndex = anchor >= 0 ? (anchor + 1) % _paths.Count : 0;
                if (anchor < 0 && previousPaths.Length > 0)
                {
                    for (int offset = 0; offset < previousPaths.Length; offset++)
                    {
                        string candidate = previousPaths[(previousNextIndex + offset) % previousPaths.Length];
                        int index = _paths.FindIndex(path => string.Equals(path, candidate, StringComparison.OrdinalIgnoreCase));
                        if (index < 0) continue;
                        _nextFileIndex = index;
                        break;
                    }
                }
            }
        }

        public void SetPlaybackOptions(bool startWithDelay, bool playInOrder, bool playWholeFile)
        {
            lock (_stateLock)
            {
                if (_startWithDelay == startWithDelay && _playInOrder == playInOrder && _playWholeFile == playWholeFile) return;
                _startWithDelay = startWithDelay;
                _playInOrder = playInOrder;
                _playWholeFile = playWholeFile;
            }
        }

        public void SetLoopSelectedFile(bool enabled)
        {
            lock (_stateLock)
            {
                _loopSelectedFile = enabled;
            }
        }

        /// <summary>
        /// Tempo sync: <paramref name="resolver"/> gives each file's loop settings, or
        /// null for ordinary real-time playback. Synced clips pick frames from the beat
        /// clock, and clip/delay ends snap to bar lines. Switching modes restarts the
        /// schedule; per-file changes apply from the next clip.
        /// </summary>
        public void SetTempoSync(Func<string, TempoSyncSettings>? resolver)
        {
            lock (_stateLock)
            {
                bool changed = (_tempoSync != null) != (resolver != null);
                _tempoSync = resolver;
                _tempoPrefetchTarget = null;
                if (changed && !_disposed)
                {
                    ResetSchedule();
                }
            }
        }

        public bool IsTempoSynced => _tempoSync != null;

        private double SnapPhaseSecondsToBars(double durationSeconds)
        {
            ITempoClock? clock = _tempoSync != null ? TempoClock : null;
            return clock == null
                ? durationSeconds
                : TempoLoopMath.SecondsUntilBarAlignedEnd(clock.BeatPosition, clock.Bpm, durationSeconds);
        }

        private void PrefetchTempoLoops(int targetWidth, int targetHeight, FitMode fitMode)
        {
            Func<string, TempoSyncSettings>? resolver = _tempoSync;
            if (resolver == null || _tempoPrefetchTarget == (targetWidth, targetHeight, fitMode))
            {
                return;
            }

            _tempoPrefetchTarget = (targetWidth, targetHeight, fitMode);
            string[] paths;
            lock (_pathsLock)
            {
                paths = _paths.ToArray();
            }

            foreach (string path in paths)
            {
                BeatLoopPlayer.Prefetch(path, resolver(path), targetWidth, targetHeight, fitMode);
            }
        }

        internal Action? ReleaseCrateMedia(IReadOnlySet<string> paths)
        {
            lock (_stateLock)
            {
                if (_disposed) return null;

                if (_handoffOutgoingPath != null && paths.Contains(_handoffOutgoingPath))
                {
                    DisposeHandoffOutgoing(background: false, releaseFile: true);
                    ClearHandoffTimingState();
                }

                if (_pendingClip is { } pending && paths.Contains(pending.Path))
                {
                    _pendingClip = null;
                    return () => QueueClipPreparation(new PendingClipRequest(
                        pending.Path, GetVideoProbeAsync(pending.Path), pending.RequestedClipSeconds,
                        pending.RandomUnit, pending.LoopSelectedFile, pending.PlayWholeFile,
                        pending.ExplicitStartSeconds, pending.ElapsedSeconds));
                }

                string? path = _currentPath;
                if (_current == null || path == null || !paths.Contains(path)) return null;

                double now = GetTimelineSeconds();
                SettleResumeWarmupHold(now);
                bool preparing = _phaseAwaitingFirstFrame;
                double elapsed = preparing ? _pendingPhaseElapsedSeconds : Math.Max(0, now - _phaseStartSeconds);
                double duration = preparing ? _pendingPhaseDurationSeconds : _phaseEndSeconds - _phaseStartSeconds;
                double position = _current.TryGetPlaybackState(out var playback) ? playback.PositionSeconds : 0;
                DisposeCurrent(background: false, releaseFile: true);
                _offlineProbeDeadlineTimestamp = 0;
                _offlineProbeBudgetExhausted = false;
                return () => QueueSpecificClip(path, position, Math.Max(elapsed + 0.05, duration), elapsed);
            }
        }

        public void ResetSequence()
        {
            lock (_stateLock)
            {
                if (!_disposed) ResetSchedule();
            }
        }

        public FileCaptureFrame? CaptureFrame(int targetWidth, int targetHeight, FitMode fitMode, bool includeSource)
        {
            lock (_stateLock)
            {
                return CaptureFrameCore(targetWidth, targetHeight, fitMode, includeSource);
            }
        }

        private FileCaptureFrame? CaptureFrameCore(int targetWidth, int targetHeight, FitMode fitMode, bool includeSource)
        {
            PrefetchTempoLoops(targetWidth, targetHeight, fitMode);
            double now = GetTimelineSeconds();
            EnsurePhase(now);
            if (_offlineRenderEnabled && _phase == Phase.Preparing)
            {
                WaitForPendingClipForOffline(now);
            }
            if (!_resumeAwaitingFreshFrame)
            {
                _lastCaptureTimelineSeconds = now;
            }
            if (_phase == Phase.Preparing)
            {
                // Keep the deterministic offline timeline pinned while media metadata is prepared.
                return _offlineRenderEnabled
                    ? null
                    : CaptureHandoffOutgoingFrame(targetWidth, targetHeight, fitMode, includeSource);
            }

            if (_phase == Phase.Delaying || _phase == Phase.Empty || _current == null)
            {
                FileCaptureFrame? outgoingFrame = _offlineRenderEnabled
                    ? null
                    : CaptureHandoffOutgoingFrame(targetWidth, targetHeight, fitMode, includeSource);
                AdvanceOfflineFrame();
                return outgoingFrame;
            }

            IAutoClipPlayback current = _current;
            bool wasAwaitingInitialFrame = _phaseAwaitingFirstFrame;
            bool holdPreparedSuccessor = wasAwaitingInitialFrame &&
                                         _handoffPendingCompletion &&
                                         _handoffOutgoing != null &&
                                         now < _handoffSwitchNotBeforeSeconds;
            FileCaptureFrame? frame;
            if (holdPreparedSuccessor)
            {
                current.PrimeLiveFramePipeline(targetWidth, targetHeight, fitMode, includeSource);
                frame = null;
            }
            else
            {
                frame = current.CaptureFrame(targetWidth, targetHeight, fitMode, includeSource);
            }
            // Offline decoders can reach EOF while their bounded FIFO still holds
            // deterministic export frames. Let the offline phase clock drain that
            // queue; early EOF advancement is a live-playback safeguard only.
            bool decoderEnded = !_offlineRenderEnabled && current.ConsumeEnded();
            if (holdPreparedSuccessor)
            {
                // Do not publish or release the successor clock/audio before the
                // outgoing phase boundary. PrimeLiveFramePipeline leaves newest-frame
                // retention to the bounded raw queue without duplicate conversion.
            }
            else if (frame.HasValue)
            {
                bool activated;
                double frameAge = 0;
                if (wasAwaitingInitialFrame)
                {
                    activated = ArmPhaseFromFirstFrame(now, frame.Value.FrameToken);
                }
                else
                {
                    frameAge = _offlineRenderEnabled
                        ? 0
                        : current.GetFirstDecodedFrameAgeSeconds();
                    activated = current.ActivateLivePlaybackFromFirstFrame(
                        frameAge,
                        frame.Value.FrameToken);
                    if (!activated && !_resumeAwaitingFreshFrame)
                    {
                        // Resolution/fit/performance changes can restart the inner
                        // decoder outside the explicit pause path. Its retained
                        // frame cannot activate the new generation, so freeze the
                        // outer phase at this tick until a genuinely new token is
                        // published too.
                        BeginResumeWarmup(now);
                    }
                }

                if (_resumeAwaitingFreshFrame && activated)
                {
                    CompleteResumeWarmup(now, frameAge);
                }

                if (!wasAwaitingInitialFrame || activated)
                {
                    _lastFrame = frame;
                    _lastFramePath = _currentPath;
                    if (wasAwaitingInitialFrame && activated)
                    {
                        CompleteHandoff();
                    }
                }
                else
                {
                    // A newly-created session may briefly expose a retained frame
                    // that does not belong to its activation generation. Continue
                    // the outgoing clip until a genuinely fresh token arrives.
                    frame = null;
                }
            }

            if (current.State == FileCaptureState.Error)
            {
                BeginNextPhase(now, preserveCurrentForHandoff: false);
            }
            else if (decoderEnded)
            {
                // Container duration can outlive the mapped video stream. Do not
                // retain its final frame until the nominal phase deadline (or the
                // startup timeout); advance as soon as the decoder reports EOF.
                BeginNextPhase(now, preserveCurrentForHandoff: false);
            }
            else if (_phaseAwaitingFirstFrame && now >= _decoderStartupDeadlineSeconds)
            {
                Logger.Warn($"AutoClip decoder did not publish its first frame within {DecoderStartupTimeoutSeconds:0.#}s; advancing from {Path.GetFileName(_currentPath)}.");
                BeginNextPhase(now, preserveCurrentForHandoff: false);
            }

            FileCaptureFrame? outgoingFallback = !frame.HasValue && !_offlineRenderEnabled
                ? CaptureHandoffOutgoingFrame(targetWidth, targetHeight, fitMode, includeSource)
                : null;
            AdvanceOfflineFrame();
            return frame ?? outgoingFallback ?? _lastFrame;
        }

        public void Restart()
        {
            ResetSchedule();
        }

        public void SetAudioEnabled(bool enabled)
        {
            lock (_stateLock)
            {
                _audioEnabled = enabled;
                _current?.SetAudioEnabled(enabled);
                _handoffOutgoing?.SetAudioEnabled(enabled);
            }
        }

        public void SetAudioVolume(double volume)
        {
            lock (_stateLock)
            {
                _audioVolume = Math.Clamp(volume, 0, 1);
                _current?.SetAudioVolume(_audioVolume);
                _handoffOutgoing?.SetAudioVolume(_audioVolume);
            }
        }

        public void SetAudioMaster(bool enabled, double volume)
        {
            lock (_stateLock)
            {
                _masterAudioEnabled = enabled;
                _masterAudioVolume = Math.Clamp(volume, 0, 1);
                _current?.SetMasterAudio(_masterAudioEnabled, _masterAudioVolume);
                _handoffOutgoing?.SetMasterAudio(_masterAudioEnabled, _masterAudioVolume);
            }
        }

        public void SetLiveAudioAnalysisEnabled(bool enabled)
        {
            lock (_stateLock)
            {
                _liveAudioAnalysisEnabled = enabled;
                _current?.SetLiveAudioAnalysisEnabled(enabled);
                _handoffOutgoing?.SetLiveAudioAnalysisEnabled(enabled);
            }
        }

        public void SetPlaybackPaused(bool paused)
        {
            lock (_stateLock)
            {
                SetPlaybackPausedCore(paused);
            }
        }

        private void SetPlaybackPausedCore(bool paused)
        {
            if (_playbackPaused == paused)
            {
                return;
            }

            _playbackPaused = paused;
            if (!_offlineRenderEnabled)
            {
                if (paused)
                {
                    _clock.Stop();
                    SettleResumeWarmupHold(_clock.Elapsed.TotalSeconds);
                }
                else
                {
                    if (_phase == Phase.Playing &&
                        _current != null &&
                        !_phaseAwaitingFirstFrame)
                    {
                        BeginResumeWarmup(_clock.Elapsed.TotalSeconds);
                    }
                    _clock.Start();
                }
            }
            // During a pre-open seam the outgoing session is still the visible and
            // potentially audible owner. Pause/resume it first so synchronous teardown
            // of the hidden successor cannot let the displayed clip advance against a
            // stopped AutoClip clock.
            _handoffOutgoing?.SetPlaybackPaused(paused);
            _current?.SetPlaybackPaused(paused);
        }

        public void SetPerformanceSettings(bool lowContentionMode, int decoderThreadLimit, int videoDecodeFpsLimit)
        {
            lock (_stateLock)
            {
                SetPerformanceSettingsCore(lowContentionMode, decoderThreadLimit, videoDecodeFpsLimit);
            }
        }

        private void SetPerformanceSettingsCore(bool lowContentionMode, int decoderThreadLimit, int videoDecodeFpsLimit)
        {
            double restartStartSeconds = GetTimelineSeconds();
            int normalizedThreadLimit = Math.Clamp(decoderThreadLimit, 0, 8);
            int normalizedFpsLimit = Math.Clamp(videoDecodeFpsLimit, 0, 144);
            bool changed = _lowContentionMode != lowContentionMode ||
                           _decoderThreadLimit != normalizedThreadLimit ||
                           _videoDecodeFpsLimit != normalizedFpsLimit;
            _lowContentionMode = lowContentionMode;
            _decoderThreadLimit = normalizedThreadLimit;
            _videoDecodeFpsLimit = normalizedFpsLimit;
            bool wasAwaitingFreshFrame = _resumeAwaitingFreshFrame;
            if (changed)
            {
                BeginResumeWarmup(restartStartSeconds);
            }

            bool restarted = _current?.SetPerformanceSettings(
                _lowContentionMode,
                _decoderThreadLimit,
                _videoDecodeFpsLimit) == true;
            _handoffOutgoing?.SetPerformanceSettings(
                _lowContentionMode,
                _decoderThreadLimit,
                _videoDecodeFpsLimit);
            if (changed && !restarted && !wasAwaitingFreshFrame)
            {
                ClearResumeWarmup();
            }
        }

        public void SetOfflineRenderMode(bool enabled, int fps)
        {
            lock (_stateLock)
            {
                SetOfflineRenderModeCore(enabled, fps);
            }
        }

        private void SetOfflineRenderModeCore(bool enabled, int fps)
        {
            fps = enabled ? Math.Clamp(fps, 1, 144) : 0;
            if (_offlineRenderEnabled == enabled && _offlineRenderFps == fps)
            {
                return;
            }

            if (enabled)
            {
                double liveNow = _clock.Elapsed.TotalSeconds;
                SettleResumeWarmupHold(liveNow);
                bool saveVisibleHandoffOwner = _handoffPendingCompletion &&
                                               _handoffOutgoing != null;
                IAutoClipPlayback? savedSession = saveVisibleHandoffOwner
                    ? _handoffOutgoing
                    : _current;
                _savedLivePhase = saveVisibleHandoffOwner ? Phase.Playing : _phase;
                _savedLivePath = saveVisibleHandoffOwner
                    ? _handoffOutgoingPath
                    : _currentPath;
                _savedLivePhaseRemainingSeconds = saveVisibleHandoffOwner
                    ? Math.Max(0, _handoffOutgoingPhaseEndSeconds - liveNow)
                    : _phaseAwaitingFirstFrame
                        ? Math.Max(0, _pendingPhaseDurationSeconds - _pendingPhaseElapsedSeconds)
                        : Math.Max(0, _phaseEndSeconds - liveNow);
                _savedLivePhaseElapsedSeconds = saveVisibleHandoffOwner
                    ? Math.Max(0, liveNow - _handoffOutgoingPhaseStartSeconds)
                    : _phaseAwaitingFirstFrame
                        ? Math.Max(0, _pendingPhaseElapsedSeconds)
                        : Math.Max(0, liveNow - _phaseStartSeconds);
                _savedLiveClipDurationSeconds = saveVisibleHandoffOwner
                    ? Math.Max(0, _handoffOutgoingPhaseEndSeconds - _handoffOutgoingPhaseStartSeconds)
                    : _phaseAwaitingFirstFrame
                        ? Math.Max(0, _pendingPhaseDurationSeconds)
                        : Math.Max(0, _phaseEndSeconds - _phaseStartSeconds);
                _savedLivePlaybackSeconds = 0;
                if (savedSession?.TryGetPlaybackState(out VideoPlaybackState playbackState) == true)
                {
                    _savedLivePlaybackSeconds = playbackState.PositionSeconds;
                }

                ClearPendingClip();
                DisposeCurrent(background: false);
                DisposeHandoffOutgoing(background: false);
                ClearHandoffTimingState();
                ClearResumeWarmup();
                _offlineRenderEnabled = true;
                _offlineRenderFps = fps;
                _offlineFrameIndex = 0;
                _offlineProbeDeadlineTimestamp = 0;
                _offlineProbeBudgetExhausted = false;
                _savedLiveNextFileIndex = _nextFileIndex;
                _nextFileIndex = 0;
                _random = new Random(_offlineSeed);
                _phase = Phase.Uninitialized;
                _phaseStartSeconds = 0;
                _phaseEndSeconds = 0;
                _phaseAwaitingFirstFrame = false;
                _pendingPhaseDurationSeconds = 0;
                _pendingPhaseElapsedSeconds = 0;
                _decoderStartupDeadlineSeconds = 0;
                _lastCaptureTimelineSeconds = 0;
                _lastFrame = null;
                _lastFramePath = null;
                return;
            }

            ClearPendingClip();
            DisposeCurrent(background: false);
            DisposeHandoffOutgoing(background: false);
            ClearHandoffTimingState();
            ClearResumeWarmup();
            _offlineRenderEnabled = false;
            _offlineRenderFps = 0;
            _offlineProbeDeadlineTimestamp = 0;
            _offlineProbeBudgetExhausted = false;
            _clock.Restart();
            if (_playbackPaused)
            {
                _clock.Stop();
            }
            _random = new Random();
            _nextFileIndex = _savedLiveNextFileIndex;
            _lastFrame = null;
            _lastFramePath = null;
            _phaseAwaitingFirstFrame = false;
            _pendingPhaseDurationSeconds = 0;
            _pendingPhaseElapsedSeconds = 0;
            _decoderStartupDeadlineSeconds = 0;

            if (_savedLivePhase == Phase.Delaying && _savedLivePhaseRemainingSeconds > 0.0001)
            {
                _phase = Phase.Delaying;
                _phaseEndSeconds = _savedLivePhaseRemainingSeconds;
                return;
            }

            if (_savedLivePhase == Phase.Playing &&
                !string.IsNullOrWhiteSpace(_savedLivePath) &&
                _paths.Any(path => string.Equals(path, _savedLivePath, StringComparison.OrdinalIgnoreCase)))
            {
                double restoredDuration = Math.Max(
                    _savedLiveClipDurationSeconds,
                    _savedLivePhaseElapsedSeconds + _savedLivePhaseRemainingSeconds);
                QueueSpecificClip(
                    _savedLivePath,
                    _savedLivePlaybackSeconds,
                    Math.Max(0.05, restoredDuration),
                    _savedLivePhaseElapsedSeconds);
                TryPromotePendingClip(now: 0);
                return;
            }

            _phase = Phase.Uninitialized;
            _phaseStartSeconds = 0;
            _phaseEndSeconds = 0;
        }

        public bool MixOfflineAudioFrame(Span<float> destination)
        {
            if (!_offlineRenderEnabled)
            {
                return false;
            }

            double now = GetTimelineSeconds();
            EnsurePhase(now);
            if (_phase == Phase.Preparing)
            {
                WaitForPendingClipForOffline(now);
            }
            return _phase == Phase.Playing && _current?.MixOfflineAudioFrame(destination) == true;
        }

        public int MixLiveAudioSamples(Span<float> destination)
        {
            IAutoClipPlayback? audioSession;
            lock (_stateLock)
            {
                if (_offlineRenderEnabled)
                {
                    return 0;
                }

                // Audio mixing observes the phase selected by CaptureFrame; it
                // must never advance the scheduler on the audio thread because
                // that could move/dispose current and outgoing ownership midway
                // through a visual capture.
                audioSession = _phase == Phase.Playing && !_phaseAwaitingFirstFrame
                    ? _current
                    : _handoffOutgoing;
            }

            return audioSession?.MixLiveAudioSamples(destination) ?? 0;
        }

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            ClearPendingClip();
            DisposeCurrent(background: false);
            DisposeHandoffOutgoing(background: false);
            ClearHandoffTimingState();
            lock (_pathsLock)
            {
                _paths.Clear();
            }
        }

        private bool ApplySettings(
            IReadOnlyList<string> paths,
            double minClipSeconds,
            double maxClipSeconds,
            double minDelaySeconds,
            double maxDelaySeconds)
        {
            var normalizedPaths = new List<string>(paths.Count);
            foreach (string path in paths)
            {
                if (!normalizedPaths.Any(existing => string.Equals(existing, path, StringComparison.OrdinalIgnoreCase)))
                {
                    normalizedPaths.Add(path);
                }
            }

            NormalizeRange(minClipSeconds, maxClipSeconds, minimum: 0.05, out double normalizedMinClip, out double normalizedMaxClip);
            NormalizeRange(minDelaySeconds, maxDelaySeconds, minimum: 0, out double normalizedMinDelay, out double normalizedMaxDelay);

            lock (_pathsLock)
            {
                bool unchanged = _settingsInitialized &&
                                 _paths.Count == normalizedPaths.Count &&
                                 _paths.Zip(normalizedPaths, (existing, replacement) =>
                                         string.Equals(existing, replacement, StringComparison.OrdinalIgnoreCase))
                                     .All(equal => equal) &&
                                 Math.Abs(_minClipSeconds - normalizedMinClip) < 0.000001 &&
                                 Math.Abs(_maxClipSeconds - normalizedMaxClip) < 0.000001 &&
                                 Math.Abs(_minDelaySeconds - normalizedMinDelay) < 0.000001 &&
                                 Math.Abs(_maxDelaySeconds - normalizedMaxDelay) < 0.000001;
                if (unchanged)
                {
                    return false;
                }

                _paths.Clear();
                _paths.AddRange(normalizedPaths);
            }

            _minClipSeconds = normalizedMinClip;
            _maxClipSeconds = normalizedMaxClip;
            _minDelaySeconds = normalizedMinDelay;
            _maxDelaySeconds = normalizedMaxDelay;
            _settingsInitialized = true;
            return true;
        }

        private static void NormalizeRange(double min, double max, double minimum, out double normalizedMin, out double normalizedMax)
        {
            min = double.IsFinite(min) ? Math.Clamp(min, minimum, 86400) : minimum;
            max = double.IsFinite(max) ? Math.Clamp(max, minimum, 86400) : min;
            normalizedMin = Math.Min(min, max);
            normalizedMax = Math.Max(min, max);
        }

        private void EnsurePhase(double now)
        {
            if (_disposed)
            {
                return;
            }

            if (_offlineRenderEnabled && _offlineProbeBudgetExhausted)
            {
                return;
            }

            TryPromotePendingClip(now);
            if (_phase == Phase.Preparing)
            {
                return;
            }

            if (_resumeAwaitingFreshFrame)
            {
                if (_current == null || _current.State == FileCaptureState.Error)
                {
                    ClearResumeWarmup();
                    BeginNextPhase(now, preserveCurrentForHandoff: false);
                }
                else if (now >= _resumeStartupDeadlineSeconds)
                {
                    Logger.Warn(
                        $"AutoClip decoder did not publish a fresh frame within {DecoderStartupTimeoutSeconds:0.#}s after resume; " +
                        $"advancing from {Path.GetFileName(_currentPath)}.");
                    ClearResumeWarmup();
                    BeginNextPhase(now, preserveCurrentForHandoff: false);
                }

                return;
            }

            if (_paths.Count == 0)
            {
                DisposeCurrent(background: true);
                DisposeHandoffOutgoing(background: true);
                ClearHandoffTimingState();
                _phase = Phase.Empty;
                _lastFrame = null;
                _lastFramePath = null;
                return;
            }

            for (int transitions = 0; transitions < 4; transitions++)
            {
                if (_phase == Phase.Uninitialized || _phase == Phase.Empty)
                {
                    if (_startWithDelay && _maxDelaySeconds > 0.0001)
                    {
                        BeginNextPhase(now, preserveCurrentForHandoff: false);
                        return;
                    }
                    StartRandomClip(now);
                    return;
                }

                if (_phase == Phase.Playing &&
                    !_offlineRenderEnabled &&
                    !_phaseAwaitingFirstFrame &&
                    !_resumeAwaitingFreshFrame &&
                    !_handoffPendingCompletion &&
                    _current != null &&
                    _maxDelaySeconds <= 0.0001)
                {
                    double phaseDuration = Math.Max(0, _phaseEndSeconds - _phaseStartSeconds);
                    double preopenLead = Math.Min(
                        HandoffPreopenLeadSeconds,
                        phaseDuration / 2.0);
                    if (preopenLead > 0.0001 && now >= _phaseEndSeconds - preopenLead)
                    {
                        // Open/accurately seek exactly one successor before the
                        // boundary, but continue presenting the outgoing clip and
                        // keep the successor clock/audio gated until that boundary.
                        BeginNextPhase(
                            now,
                            preserveCurrentForHandoff: true,
                            handoffSwitchNotBeforeSeconds: _phaseEndSeconds);
                        return;
                    }
                }

                if (now < _phaseEndSeconds)
                {
                    return;
                }

                if (_phase == Phase.Playing)
                {
                    BeginNextPhase(now);
                }
                else if (_phase == Phase.Delaying)
                {
                    StartRandomClip(now);
                }
            }
        }

        private void BeginNextPhase(
            double now,
            bool preserveCurrentForHandoff = true,
            double handoffSwitchNotBeforeSeconds = 0)
        {
            bool canContinueOutgoing = preserveCurrentForHandoff &&
                                       !_offlineRenderEnabled &&
                                       _maxDelaySeconds <= 0.0001 &&
                                       _current != null &&
                                       !_phaseAwaitingFirstFrame;
            ClearResumeWarmup();
            _phaseAwaitingFirstFrame = false;
            _pendingPhaseDurationSeconds = 0;
            _pendingPhaseElapsedSeconds = 0;
            _decoderStartupDeadlineSeconds = 0;
            double delay = NextRange(_minDelaySeconds, _maxDelaySeconds);
            if (delay > 0.0001)
            {
                DisposeCurrent(background: true);
                DisposeHandoffOutgoing(background: true);
                ClearHandoffTimingState();
                _lastFrame = null;
                _lastFramePath = null;
                _phase = Phase.Delaying;
                _phaseStartSeconds = now;
                _phaseEndSeconds = now + SnapPhaseSecondsToBars(delay);
                return;
            }

            if (canContinueOutgoing)
            {
                MoveCurrentToHandoffOutgoing(
                    handoffSwitchNotBeforeSeconds > 0
                        ? handoffSwitchNotBeforeSeconds
                        : now);
            }
            else
            {
                DisposeCurrent(background: true);
            }

            _phase = Phase.Uninitialized;
            StartRandomClip(now);
        }

        private void StartRandomClip(double now)
        {
            if (_paths.Count == 0)
            {
                _phase = Phase.Empty;
                return;
            }

            int index = _playInOrder ? _nextFileIndex % _paths.Count : _random.Next(_paths.Count);
            if (!_playInOrder && _paths.Count > 1 && string.Equals(_paths[index], _currentPath, StringComparison.OrdinalIgnoreCase))
            {
                index = (index + 1 + _random.Next(_paths.Count - 1)) % _paths.Count;
            }

            _nextFileIndex = (index + 1) % _paths.Count;
            string path = _paths[index];
            double requestedClipSeconds = NextRange(_minClipSeconds, _maxClipSeconds);
            double randomUnit = _smokeNextClipRandomUnit ?? _random.NextDouble();
            _smokeNextClipRandomUnit = null;
            QueueClipPreparation(
                new PendingClipRequest(
                    path,
                    GetVideoProbeAsync(path),
                    requestedClipSeconds,
                    randomUnit,
                    _loopSelectedFile && !_playWholeFile,
                    playWholeFile: _playWholeFile));
        }

        internal static (double StartSeconds, double ClipSeconds) SelectClipWindow(
            double sourceDurationSeconds,
            double requestedClipSeconds,
            double randomUnit,
            bool loopSelectedFile,
            double trailingContinuationSeconds = 0)
        {
            double requested = double.IsFinite(requestedClipSeconds)
                ? Math.Max(0.05, requestedClipSeconds)
                : 0.05;
            return loopSelectedFile
                ? (0, requested)
                : FitClipWindowToSource(
                    sourceDurationSeconds,
                    requested,
                    randomUnit,
                    trailingContinuationSeconds);
        }

        internal static (double StartSeconds, double ClipSeconds) FitClipWindowToSource(
            double sourceDurationSeconds,
            double requestedClipSeconds,
            double randomUnit,
            double trailingContinuationSeconds = 0)
        {
            double requested = double.IsFinite(requestedClipSeconds)
                ? Math.Max(0.05, requestedClipSeconds)
                : 0.05;
            if (!double.IsFinite(sourceDurationSeconds) || sourceDurationSeconds <= 0.001)
            {
                return (0, requested);
            }

            double sourceDuration = Math.Max(0.001, sourceDurationSeconds);
            // Probe durations and decoder endpoints are not always sample-exact. Leave
            // up to 250 ms (or 2% for short media) unused at the tail so ffmpeg never
            // has to cross EOF while an AutoClip phase is still supposed to be playing.
            double endpointGuard = Math.Min(0.25, sourceDuration * 0.02);
            double requestedContinuation = double.IsFinite(trailingContinuationSeconds)
                ? Math.Max(0, trailingContinuationSeconds)
                : 0;
            // A non-looping zero-delay live clip reserves real source media after
            // its visible window so the outgoing decoder can keep advancing while
            // one successor accurately seeks. Cap the reserve at 20% for very short
            // sources instead of reducing them to a near-empty visible excerpt.
            double continuationGuard = Math.Min(
                requestedContinuation,
                sourceDuration * 0.2);
            // The ordinary endpoint guard and the moving-handoff reserve protect
            // different intervals, so reserve both. Using only the larger value
            // would make a nominal one-second reserve shorter by the endpoint
            // safety margin and could still exhaust the outgoing source at a seam.
            double endGuard = Math.Min(sourceDuration - 0.001, endpointGuard + continuationGuard);
            double usableDuration = Math.Max(0.001, sourceDuration - endGuard);
            double clipSeconds = Math.Min(requested, usableDuration);
            double maxStartSeconds = Math.Max(0, usableDuration - clipSeconds);
            double unit = double.IsFinite(randomUnit) ? Math.Clamp(randomUnit, 0, 1) : 0;
            double startSeconds = maxStartSeconds * unit;
            return (startSeconds, clipSeconds);
        }

        private static double GetAvailableHandoffContinuationSeconds(
            double sourceDurationSeconds,
            double startSeconds,
            double clipSeconds,
            bool loopSelectedFile)
        {
            if (loopSelectedFile)
            {
                return HandoffContinuationReserveSeconds;
            }

            if (!double.IsFinite(sourceDurationSeconds) || sourceDurationSeconds <= 0.001)
            {
                return 0;
            }

            double sourceDuration = Math.Max(0.001, sourceDurationSeconds);
            double endpointGuard = Math.Min(0.25, sourceDuration * 0.02);
            double safeSourceEnd = Math.Max(0, sourceDuration - endpointGuard);
            double selectedEnd = Math.Max(0, startSeconds) + Math.Max(0, clipSeconds);
            return Math.Clamp(
                safeSourceEnd - selectedEnd,
                0,
                HandoffContinuationReserveSeconds);
        }

        private void QueueSpecificClip(string path, double startSeconds, double clipSeconds, double elapsedSeconds = 0)
        {
            QueueClipPreparation(
                new PendingClipRequest(
                    path,
                    GetVideoProbeAsync(path),
                    clipSeconds,
                    randomUnit: 0,
                    loopSelectedFile: _loopSelectedFile && !_playWholeFile,
                    explicitStartSeconds: startSeconds,
                    elapsedSeconds: elapsedSeconds));
        }

        private void QueueClipPreparation(PendingClipRequest request)
        {
            DisposeCurrent(background: true);
            ClearResumeWarmup();
            _phaseAwaitingFirstFrame = false;
            _pendingPhaseDurationSeconds = 0;
            _pendingPhaseElapsedSeconds = 0;
            _decoderStartupDeadlineSeconds = 0;
            _pendingClip = request;
            _currentPath = request.Path;
            _phase = Phase.Preparing;
        }

        private bool TryPromotePendingClip(double now)
        {
            PendingClipRequest? pending = _pendingClip;
            if (pending == null || !pending.ProbeTask.IsCompleted)
            {
                return false;
            }

            long promotionNotBefore = Volatile.Read(ref _smokeHandoffPromotionNotBeforeTimestamp);
            if (_handoffOutgoing != null &&
                promotionNotBefore > 0 &&
                Stopwatch.GetTimestamp() < promotionNotBefore)
            {
                return false;
            }

            Volatile.Write(ref _smokeHandoffPromotionNotBeforeTimestamp, 0);

            VideoSession.VideoProbeInfo? probe = null;
            try
            {
                probe = pending.ProbeTask.GetAwaiter().GetResult();
            }
            catch (Exception ex)
            {
                Logger.Warn($"Failed to prepare AutoClip source {Path.GetFileName(pending.Path)}. {ex.Message}");
            }

            if (!ReferenceEquals(_pendingClip, pending))
            {
                return false;
            }

            _pendingClip = null;
            if (!probe.HasValue || (pending.PlayWholeFile && !pending.ExplicitStartSeconds.HasValue &&
                (!double.IsFinite(probe.Value.DurationSeconds) || probe.Value.DurationSeconds <= 0)))
            {
                if (_paths.Count == 0)
                {
                    _phase = Phase.Empty;
                }
                else
                {
                    _probeFailureStreak = Math.Min(_probeFailureStreak + 1, 8);
                    double retryDelaySeconds = Math.Min(2.0, 0.1 * Math.Pow(2, _probeFailureStreak - 1));
                    _phase = Phase.Delaying;
                    _phaseStartSeconds = now;
                    _phaseEndSeconds = now + retryDelaySeconds;
                }
                return false;
            }

            double startSeconds;
            double clipSeconds;
            if (pending.ExplicitStartSeconds.HasValue)
            {
                startSeconds = Math.Max(0, pending.ExplicitStartSeconds.Value);
                clipSeconds = Math.Max(0.05, pending.RequestedClipSeconds);
            }
            else if (_tempoSync != null)
            {
                // Synced clips take their frames from the beat clock, so there is no
                // source window to choose. Whole-file mode plays exactly one loop.
                startSeconds = 0;
                clipSeconds = pending.PlayWholeFile
                    ? GetTempoLoopSeconds(pending.Path, probe.Value)
                    : pending.RequestedClipSeconds;
            }
            else if (pending.PlayWholeFile && double.IsFinite(probe.Value.DurationSeconds) && probe.Value.DurationSeconds > 0)
            {
                // Whole-file mode preserves the actual end rather than reserving
                // an excerpt tail. Natural EOF may retain its final frame at a live seam.
                startSeconds = 0;
                clipSeconds = probe.Value.DurationSeconds;
            }
            else
            {
                bool reserveLiveHandoffTail = !_offlineRenderEnabled &&
                                              _maxDelaySeconds <= 0.0001 &&
                                              !pending.LoopSelectedFile;
                (startSeconds, clipSeconds) = SelectClipWindow(
                    probe.Value.DurationSeconds,
                    pending.RequestedClipSeconds,
                    pending.RandomUnit,
                    pending.LoopSelectedFile,
                    reserveLiveHandoffTail ? HandoffContinuationReserveSeconds : 0);
            }

            StartPreparedClip(
                pending.Path,
                probe.Value,
                startSeconds,
                now,
                clipSeconds,
                pending.LoopSelectedFile,
                pending.ElapsedSeconds);
            return true;
        }

        private void StartPreparedClip(
            string path,
            VideoSession.VideoProbeInfo probe,
            double startSeconds,
            double now,
            double clipSeconds,
            bool loopSelectedFile,
            double elapsedSeconds = 0)
        {
            DisposeCurrent(background: true);
            double duration = Math.Max(0.001, clipSeconds);
            double elapsed = Math.Clamp(elapsedSeconds, 0, duration);
            bool allowSeamlessHandoff = !_offlineRenderEnabled && _maxDelaySeconds <= 0.0001;
            var decoderPlan = GetDecoderPlan(
                loopSelectedFile,
                duration,
                elapsed,
                allowSeamlessHandoff);
            IAutoClipPlayback session;
            if (_tempoSync != null)
            {
                session = new BeatLoopClip(path, _tempoSync(path));
            }
            else
            {
                var videoSession = new VideoSession(
                    path,
                    loopPlayback: decoderPlan.LoopPlayback,
                    cachedProbe: probe,
                    maxDecodeDurationSeconds: decoderPlan.MaxDecodeDurationSeconds,
                    ownerControlsLivePlaybackActivation: true);
                videoSession.SetInitialPlaybackOffsetSeconds(startSeconds);
                session = videoSession;
            }

            session.SetMasterAudio(_masterAudioEnabled, _masterAudioVolume);
            session.SetLiveAudioAnalysisEnabled(_liveAudioAnalysisEnabled);
            session.SetAudioVolume(_audioVolume);
            session.SetPerformanceSettings(_lowContentionMode, _decoderThreadLimit, _videoDecodeFpsLimit);
            session.SetOfflineRenderMode(_offlineRenderEnabled, _offlineRenderFps);
            session.SetAudioEnabled(_audioEnabled);
            session.SetPlaybackPaused(_playbackPaused);
            _current = session;
            _probeFailureStreak = 0;
            _offlineProbeDeadlineTimestamp = 0;
            _offlineProbeBudgetExhausted = false;
            _currentPath = path;
            _currentHandoffContinuationSeconds = GetAvailableHandoffContinuationSeconds(
                probe.DurationSeconds,
                startSeconds,
                duration,
                loopSelectedFile);
            _phase = Phase.Playing;
            ClearResumeWarmup();
            _phaseAwaitingFirstFrame = true;
            _pendingPhaseDurationSeconds = duration;
            _pendingPhaseElapsedSeconds = elapsed;
            _decoderStartupDeadlineSeconds = now + DecoderStartupTimeoutSeconds;
            _phaseStartSeconds = now;
            _phaseEndSeconds = double.PositiveInfinity;
            _lastCaptureTimelineSeconds = now;
            Logger.Info($"AutoClip selected {Path.GetFileName(path)} at {startSeconds:0.###}s for {clipSeconds:0.###}s.");
        }

        private bool ArmPhaseFromFirstFrame(double now, long frameToken)
        {
            double duration = Math.Max(0.05, _pendingPhaseDurationSeconds);
            double elapsed = Math.Clamp(_pendingPhaseElapsedSeconds, 0, duration);
            // The media/audio clock follows the newest paced frame. For a successor
            // that became ready before its switch boundary, its intentional hidden
            // pre-open age does not shorten the new visible phase; only additional
            // post-boundary/UI queue age does. The selected window reserves the same
            // bounded real-media tail so the shifted visible window stays before EOF.
            double decodedMediaAge = _offlineRenderEnabled
                ? 0
                : Math.Clamp(
                    _current?.GetFirstDecodedFrameAgeSeconds() ?? 0,
                    0,
                    Math.Max(0, duration - elapsed + HandoffContinuationReserveSeconds));
            double preBoundaryMediaAge = 0;
            if (_handoffPendingCompletion && _handoffSwitchNotBeforeSeconds > 0)
            {
                // Derive this from the actual first decoded timestamp at activation
                // rather than relying on a prior UI tick. If the capture thread is
                // stalled across the boundary, there may never have been a pre-boundary
                // poll even though the successor was already decoding.
                double firstDecodedTimelineSeconds = now - decodedMediaAge;
                preBoundaryMediaAge = Math.Clamp(
                    _handoffSwitchNotBeforeSeconds - firstDecodedTimelineSeconds,
                    0,
                    decodedMediaAge);
            }

            // Hidden media may extend the visible phase only as far as this selected
            // window's real source tail permits. Any predecode beyond that tail is
            // charged like ordinary queue age, preventing short/non-loop sources from
            // reaching EOF before their adjusted phase deadline.
            double freePredecodedMediaAge = Math.Min(
                preBoundaryMediaAge,
                _currentHandoffContinuationSeconds);
            double visibleQueueAge = Math.Clamp(
                decodedMediaAge - freePredecodedMediaAge,
                0,
                Math.Max(0, duration - elapsed));
            bool deferAudioRefresh = _handoffPendingCompletion;
            if (_current?.ActivateLivePlaybackFromFirstFrame(
                    decodedMediaAge,
                    frameToken,
                    deferAudioRefresh) != true)
            {
                return false;
            }
            _phaseStartSeconds = now - elapsed;
            _phaseEndSeconds = now + SnapPhaseSecondsToBars(Math.Max(0.05, duration - elapsed - visibleQueueAge));
            _phaseAwaitingFirstFrame = false;
            _pendingPhaseDurationSeconds = 0;
            _pendingPhaseElapsedSeconds = 0;
            _decoderStartupDeadlineSeconds = 0;
            return true;
        }

        internal static (bool LoopPlayback, double MaxDecodeDurationSeconds) GetDecoderPlan(
            bool loopSelectedFile,
            double clipSeconds,
            double elapsedSeconds,
            bool allowSeamlessHandoff = false)
        {
            double duration = double.IsFinite(clipSeconds) ? Math.Max(0.05, clipSeconds) : 0.05;
            double elapsed = double.IsFinite(elapsedSeconds)
                ? Math.Clamp(elapsedSeconds, 0, duration)
                : 0;
            double remaining = Math.Max(0.05, duration - elapsed);
            // A zero-delay live AutoClip keeps exactly one outgoing decoder moving
            // while one successor opens. Give that process a bounded lifetime tail;
            // non-looping selection separately reserves real source frames after
            // the visible window, while looping remains tied strictly to the user's
            // Loop selected file option. The outgoing process is retired as soon as
            // the successor's first fresh frame is published.
            double handoffAllowance = allowSeamlessHandoff ? DecoderStartupTimeoutSeconds : 0;
            return (
                loopSelectedFile,
                remaining + handoffAllowance + DecoderLifetimeGraceSeconds);
        }

        private double GetTempoLoopSeconds(string path, VideoSession.VideoProbeInfo probe)
        {
            TempoSyncSettings settings = _tempoSync!(path);
            double frameRate = probe.FrameRate > 0 ? probe.FrameRate : 30;
            int frames = Math.Max(1, (int)Math.Round(probe.DurationSeconds * frameRate));
            int beats = TempoLoopMath.ResolveLoopBeats(frames, frameRate, settings.LoopBpm, settings.LoopBeatsOverride);
            double bpm = TempoClock?.Bpm ?? TempoSyncSettings.NormalizeBpm(settings.LoopBpm);
            return beats * 60.0 / Math.Clamp(bpm, 10, 400);
        }

        internal double GetTimelineSecondsForSmoke() => GetTimelineSeconds();

        internal double? GetCurrentPlaybackClockAdvanceForSmoke()
        {
            return _current?.GetPlaybackClockElapsedForSmoke();
        }

        internal double? GetCurrentPhaseRemainingForSmoke()
        {
            if (_phase != Phase.Playing)
            {
                return null;
            }

            return _phaseAwaitingFirstFrame
                ? Math.Max(0, _pendingPhaseDurationSeconds - _pendingPhaseElapsedSeconds)
                : Math.Max(0, _phaseEndSeconds - GetTimelineSeconds());
        }

        internal void DelayNextHandoffPromotionForSmoke(int milliseconds)
        {
            _smokeNextHandoffPromotionDelayMilliseconds = Math.Clamp(milliseconds, 0, 5000);
        }

        internal void ForceNextClipRandomUnitForSmoke(double randomUnit)
        {
            _smokeNextClipRandomUnit = double.IsFinite(randomUnit)
                ? Math.Clamp(randomUnit, 0, 1)
                : 0;
        }

        internal bool IsHandoffActiveForSmoke() => _handoffPendingCompletion;

        internal int GetOwnedVideoSessionCountForSmoke()
        {
            return (_current != null ? 1 : 0) + (_handoffOutgoing != null ? 1 : 0);
        }

        internal int GetHandoffCompletionCountForSmoke() => _handoffCompletionCount;

        private void ResetSchedule()
        {
            _nextFileIndex = 0;
            ClearPendingClip();
            DisposeCurrent(background: true);
            DisposeHandoffOutgoing(background: true);
            ClearResumeWarmup();
            _lastFrame = null;
            _lastFramePath = null;
            _currentPath = null;
            _phase = _paths.Count == 0 ? Phase.Empty : Phase.Uninitialized;
            _phaseStartSeconds = 0;
            _phaseEndSeconds = 0;
            _phaseAwaitingFirstFrame = false;
            _pendingPhaseDurationSeconds = 0;
            _pendingPhaseElapsedSeconds = 0;
            _decoderStartupDeadlineSeconds = 0;
            _lastCaptureTimelineSeconds = 0;
            _offlineFrameIndex = 0;
            _probeFailureStreak = 0;
            _offlineProbeDeadlineTimestamp = 0;
            _offlineProbeBudgetExhausted = false;
            _smokeHandoffPromotionNotBeforeTimestamp = 0;
            _smokeNextClipRandomUnit = null;
            ClearHandoffTimingState();
        }

        private void WaitForPendingClipForOffline(double now)
        {
            int maxAttempts = Math.Max(1, _paths.Count);
            if (_offlineProbeDeadlineTimestamp == 0)
            {
                _offlineProbeDeadlineTimestamp = Stopwatch.GetTimestamp() +
                                                 (long)Math.Ceiling(
                                                     (VideoProbeTimeoutMilliseconds + VideoProbeWaitGraceMilliseconds) *
                                                     Stopwatch.Frequency / 1000.0);
            }

            long deadlineTimestamp = _offlineProbeDeadlineTimestamp;
            for (int attempts = 0; attempts < maxAttempts && _phase == Phase.Preparing; attempts++)
            {
                PendingClipRequest? pending = _pendingClip;
                if (pending == null)
                {
                    return;
                }

                int remainingMilliseconds = GetRemainingProbeMilliseconds(deadlineTimestamp);
                if (remainingMilliseconds <= 0)
                {
                    ExhaustOfflineProbeBudget();
                    return;
                }

                bool completed = false;
                try
                {
                    completed = pending.ProbeTask.Wait(remainingMilliseconds);
                }
                catch (AggregateException)
                {
                    // TryPromotePendingClip records the underlying failure.
                    completed = true;
                }

                if (!completed)
                {
                    ExhaustOfflineProbeBudget();
                    return;
                }

                TryPromotePendingClip(now);
                if (_phase == Phase.Uninitialized)
                {
                    EnsurePhase(now);
                }
            }
        }

        private void ExhaustOfflineProbeBudget()
        {
            _offlineProbeBudgetExhausted = true;
            ClearPendingClip();
            _phase = Phase.Empty;
            Logger.Warn($"Offline AutoClip probe budget expired; skipping source for this render: {DisplayName}");
        }

        private void ClearPendingClip()
        {
            _pendingClip = null;
        }

        private double GetTimelineSeconds() => _offlineRenderEnabled && _offlineRenderFps > 0
            ? _offlineFrameIndex / (double)_offlineRenderFps
            : _clock.Elapsed.TotalSeconds;

        private void CompleteResumeWarmup(double now, double publishedFrameAgeSeconds)
        {
            double warmupSeconds = Math.Max(0, now - _resumeWarmupStartSeconds);
            double queueAgeSeconds = double.IsFinite(publishedFrameAgeSeconds)
                ? Math.Clamp(publishedFrameAgeSeconds, 0, warmupSeconds)
                : 0;
            // Exclude cold seek/open time from the resumed phase, but continue to
            // charge any genuine time the freshly paced decoder spent ahead of UI
            // publication so the scheduler still cannot extend beyond decoder EOF.
            double phaseExtensionSeconds = Math.Max(0, warmupSeconds - queueAgeSeconds);
            if (double.IsFinite(_phaseStartSeconds))
            {
                _phaseStartSeconds += phaseExtensionSeconds;
            }
            if (double.IsFinite(_phaseEndSeconds))
            {
                _phaseEndSeconds += phaseExtensionSeconds;
            }

            ClearResumeWarmup();
            _lastCaptureTimelineSeconds = now;
        }

        private void BeginResumeWarmup(double now)
        {
            if (_offlineRenderEnabled ||
                _playbackPaused ||
                _phase != Phase.Playing ||
                _phaseAwaitingFirstFrame ||
                _current == null)
            {
                return;
            }

            if (_resumeAwaitingFreshFrame)
            {
                SettleResumeWarmupHold(now);
            }

            _resumeAwaitingFreshFrame = true;
            _resumeWarmupStartSeconds = now;
            _resumeStartupDeadlineSeconds = now + DecoderStartupTimeoutSeconds;
            _lastCaptureTimelineSeconds = now;
        }

        private void SettleResumeWarmupHold(double now)
        {
            if (!_resumeAwaitingFreshFrame)
            {
                return;
            }

            // A pause or offline-render transition can interrupt a cold resumed
            // decoder before it publishes a fresh frame. Preserve the warm-up
            // already spent by shifting the phase now; otherwise a later resume
            // would overwrite the generation start and permanently shorten the
            // clip/fade by the discarded decoder's launch and seek time.
            double heldSeconds = Math.Max(0, now - _resumeWarmupStartSeconds);
            if (double.IsFinite(_phaseStartSeconds))
            {
                _phaseStartSeconds += heldSeconds;
            }
            if (double.IsFinite(_phaseEndSeconds))
            {
                _phaseEndSeconds += heldSeconds;
            }

            _resumeWarmupStartSeconds = now;
            _resumeStartupDeadlineSeconds = now + DecoderStartupTimeoutSeconds;
            _lastCaptureTimelineSeconds = now;
        }

        private void ClearResumeWarmup()
        {
            _resumeAwaitingFreshFrame = false;
            _resumeWarmupStartSeconds = 0;
            _resumeStartupDeadlineSeconds = 0;
        }

        private void AdvanceOfflineFrame()
        {
            if (_offlineRenderEnabled)
            {
                _offlineFrameIndex++;
            }
        }

        private double NextRange(double min, double max) => max <= min + 0.000001
            ? min
            : min + (_random.NextDouble() * (max - min));

        private FileCaptureFrame? CaptureHandoffOutgoingFrame(
            int targetWidth,
            int targetHeight,
            FitMode fitMode,
            bool includeSource)
        {
            IAutoClipPlayback? outgoing = _handoffOutgoing;
            if (outgoing == null)
            {
                return _lastFrame;
            }

            FileCaptureFrame? frame = outgoing.CaptureFrame(
                targetWidth,
                targetHeight,
                fitMode,
                includeSource);
            bool ended = outgoing.ConsumeEnded();
            if (frame.HasValue)
            {
                double frameAge = outgoing.GetFirstDecodedFrameAgeSeconds();
                if (outgoing.ActivateLivePlaybackFromFirstFrame(
                        frameAge,
                        frame.Value.FrameToken))
                {
                    _lastFrame = frame;
                    _lastFramePath = _handoffOutgoingPath;
                }
                else
                {
                    frame = null;
                }
            }

            if (outgoing.State == FileCaptureState.Error || ended)
            {
                DisposeHandoffOutgoing(background: true);
            }

            return frame ?? _lastFrame;
        }

        private void MoveCurrentToHandoffOutgoing(double switchNotBeforeSeconds)
        {
            IAutoClipPlayback? outgoing = _current;
            if (outgoing == null)
            {
                return;
            }

            DisposeHandoffOutgoing(background: true);
            _current = null;
            _handoffOutgoing = outgoing;
            _handoffOutgoingPath = _currentPath;
            _handoffPendingCompletion = true;
            _handoffSwitchNotBeforeSeconds = Math.Max(0, switchNotBeforeSeconds);
            _handoffOutgoingPhaseStartSeconds = _phaseStartSeconds;
            _handoffOutgoingPhaseEndSeconds = _phaseEndSeconds;
            _currentHandoffContinuationSeconds = 0;

            int delayMilliseconds = _smokeNextHandoffPromotionDelayMilliseconds;
            _smokeNextHandoffPromotionDelayMilliseconds = 0;
            if (delayMilliseconds > 0)
            {
                long delayTicks = (long)Math.Ceiling(
                    delayMilliseconds * Stopwatch.Frequency / 1000.0);
                Volatile.Write(
                    ref _smokeHandoffPromotionNotBeforeTimestamp,
                    Stopwatch.GetTimestamp() + delayTicks);
            }

        }

        private void CompleteHandoff()
        {
            if (!_handoffPendingCompletion)
            {
                return;
            }

            DisposeHandoffOutgoing(background: true);
            ClearHandoffTimingState();
            _handoffCompletionCount++;
            _current?.RefreshActivatedAudioAfterHandoff();
        }

        private void ClearHandoffTimingState()
        {
            _handoffPendingCompletion = false;
            _handoffSwitchNotBeforeSeconds = 0;
            _handoffOutgoingPhaseStartSeconds = 0;
            _handoffOutgoingPhaseEndSeconds = 0;
        }

        private void DisposeHandoffOutgoing(bool background, bool releaseFile = false)
        {
            IAutoClipPlayback? outgoing = _handoffOutgoing;
            _handoffOutgoing = null;
            _handoffOutgoingPath = null;
            Volatile.Write(ref _smokeHandoffPromotionNotBeforeTimestamp, 0);
            if (outgoing == null)
            {
                return;
            }

            if (background)
            {
                outgoing.RequestRetirement();
                MediaDisposalQueue.Enqueue(outgoing, "AutoClip outgoing decoder");
            }
            else
            {
                if (releaseFile && outgoing is BeatLoopClip tempo) tempo.DisposeImmediately();
                else outgoing.Dispose();
            }
        }

        private void DisposeCurrent(bool background, bool releaseFile = false)
        {
            IAutoClipPlayback? previous = _current;
            _current = null;
            _currentHandoffContinuationSeconds = 0;
            if (previous == null)
            {
                return;
            }

            if (background)
            {
                previous.RequestRetirement();
                MediaDisposalQueue.Enqueue(previous, "AutoClip decoder");
            }
            else
            {
                if (releaseFile && previous is BeatLoopClip tempo) tempo.DisposeImmediately();
                else previous.Dispose();
            }
        }

    }

    internal readonly struct VideoPlaybackState
    {
        public VideoPlaybackState(double durationSeconds, double positionSeconds, double normalizedPosition, bool isPaused, bool isSeekable)
        {
            DurationSeconds = durationSeconds;
            PositionSeconds = positionSeconds;
            NormalizedPosition = normalizedPosition;
            IsPaused = isPaused;
            IsSeekable = isSeekable;
        }

        public double DurationSeconds { get; }
        public double PositionSeconds { get; }
        public double NormalizedPosition { get; }
        public bool IsPaused { get; }
        public bool IsSeekable { get; }
    }
            
                internal readonly struct FileSourceInfo
                {
                    public FileSourceInfo(string path, string displayName, int width, int height, FileSourceKind kind)
                    {
                        Path = path;
                        DisplayName = displayName;
                        Width = width;
                        Height = height;
                        Kind = kind;
                    }
            
                    public string Path { get; }
                    public string DisplayName { get; }
                    public int Width { get; }
                    public int Height { get; }
                    public FileSourceKind Kind { get; }
                }
            
                internal readonly struct FileCaptureFrame
                {
                    public FileCaptureFrame(byte[] overlayDownscaled, int downscaledWidth, int downscaledHeight, byte[]? overlaySource, int sourceWidth, int sourceHeight, long frameToken = 0, long framePublishTimestamp = 0)
                    {
                        OverlayDownscaled = overlayDownscaled;
                        DownscaledWidth = downscaledWidth;
                        DownscaledHeight = downscaledHeight;
                        OverlaySource = overlaySource;
                        SourceWidth = sourceWidth;
                        SourceHeight = sourceHeight;
                        FrameToken = frameToken;
                        FramePublishTimestamp = framePublishTimestamp;
                    }
            
                    public byte[] OverlayDownscaled { get; }
                    public int DownscaledWidth { get; }
                    public int DownscaledHeight { get; }
                    public byte[]? OverlaySource { get; }
                    public int SourceWidth { get; }
                    public int SourceHeight { get; }
                    public long FrameToken { get; }
                    public long FramePublishTimestamp { get; }
                }
            
            internal enum FileSourceKind
            {
                Image,
                Gif,
                Video
            }
            
            internal enum FileCaptureState
            {
                Ready,
                Pending,
                Error
            }
            
                private readonly struct FrameData
                {
                    public FrameData(byte[] buffer, int width, int height)
                    {
                        Buffer = buffer;
                        Width = width;
                        Height = height;
                    }
            
                    public byte[] Buffer { get; }
                    public int Width { get; }
                    public int Height { get; }
                }
            
                private static void Downscale(byte[] source, int sourceWidth, int sourceHeight, byte[] destination, int targetWidth, int targetHeight, FitMode fitMode)
                {
                    const int parallelDownscalePixelThreshold = 640 * 360;

                    if (sourceWidth == targetWidth && sourceHeight == targetHeight)
                    {
                        Buffer.BlockCopy(source, 0, destination, 0, Math.Min(source.Length, destination.Length));
                        return;
                    }

                    int sourceStride = sourceWidth * 4;
                    int destStride = targetWidth * 4;
                    FitMode normalizedFitMode = ImageFit.Normalize(fitMode);

                    if (sourceWidth == targetWidth)
                    {
                        if ((normalizedFitMode == FitMode.Fill || normalizedFitMode == FitMode.Center) && sourceHeight > targetHeight)
                        {
                            int cropTop = Math.Max(0, (sourceHeight - targetHeight) / 2);
                            Buffer.BlockCopy(source, cropTop * sourceStride, destination, 0, Math.Min(destination.Length, targetHeight * destStride));
                            return;
                        }

                        if ((normalizedFitMode == FitMode.Fit || normalizedFitMode == FitMode.Center) && sourceHeight < targetHeight)
                        {
                            Array.Clear(destination, 0, destination.Length);
                            int padTop = Math.Max(0, (targetHeight - sourceHeight) / 2);
                            Buffer.BlockCopy(source, 0, destination, padTop * destStride, Math.Min(source.Length, sourceHeight * sourceStride));
                            return;
                        }
                    }

                    if (sourceHeight == targetHeight)
                    {
                        if ((normalizedFitMode == FitMode.Fill || normalizedFitMode == FitMode.Center) && sourceWidth > targetWidth)
                        {
                            int cropLeftBytes = Math.Max(0, (sourceWidth - targetWidth) / 2) * 4;
                            for (int row = 0; row < targetHeight; row++)
                            {
                                Buffer.BlockCopy(source, row * sourceStride + cropLeftBytes, destination, row * destStride, destStride);
                            }
                            return;
                        }

                        if ((normalizedFitMode == FitMode.Fit || normalizedFitMode == FitMode.Center) && sourceWidth < targetWidth)
                        {
                            Array.Clear(destination, 0, destination.Length);
                            int padLeftBytes = Math.Max(0, (targetWidth - sourceWidth) / 2) * 4;
                            for (int row = 0; row < targetHeight; row++)
                            {
                                Buffer.BlockCopy(source, row * sourceStride, destination, row * destStride + padLeftBytes, sourceStride);
                            }
                            return;
                        }
                    }

                    var mapping = ImageFit.GetMapping(fitMode, sourceWidth, sourceHeight, targetWidth, targetHeight);
                    ImageFit.ResampleBgraSupersampled(source, sourceWidth, sourceHeight, mapping, destination, targetWidth, targetHeight,
                        opaque: false, parallel: targetWidth * targetHeight >= parallelDownscalePixelThreshold);
                }
            }
            
