using System.Diagnostics;
using System.IO;

namespace lifeviz;

internal static partial class SmokeTestRunner
{
    private static int RunShortAlphaLoopSeekSmokeTest()
    {
        string fixture = Path.Combine(Path.GetTempPath(), $"lifeviz-loop-{Guid.NewGuid():N}.webm");
        const int frameBytes = 64 * 36 * 4;
        const int framesPerLoop = 50;
        const int seekFrame = 40;

        byte[] Ffmpeg(params string[] arguments)
        {
            var start = new ProcessStartInfo("ffmpeg")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            foreach (string arg in new[] { "-hide_banner", "-nostdin", "-loglevel", "error" })
                start.ArgumentList.Add(arg);
            foreach (string arg in arguments)
                start.ArgumentList.Add(arg);
            using var worker = Process.Start(start) ?? throw new InvalidOperationException("Could not start FFmpeg.");
            using var bytes = new MemoryStream();
            var read = worker.StandardOutput.BaseStream.CopyToAsync(bytes);
            var errors = worker.StandardError.ReadToEndAsync();
            if (!worker.WaitForExit(30000))
            {
                worker.Kill(entireProcessTree: true);
                throw new InvalidOperationException("FFmpeg loop smoke timed out.");
            }
            read.GetAwaiter().GetResult();
            if (worker.ExitCode != 0) throw new InvalidOperationException(errors.GetAwaiter().GetResult());
            return bytes.ToArray();
        }

        static bool HasNonOpaquePixel(byte[] bgra)
        {
            for (int offset = 3; offset < bgra.Length; offset += 4)
            {
                if (bgra[offset] < 255) return true;
            }
            return false;
        }

        try
        {
            string prefix = FileCaptureService.BuildShortAlphaLoopSeekPrefix(true, 2, 1.6);
            if (prefix.Length == 0 ||
                FileCaptureService.BuildShortAlphaLoopSeekPrefix(false, 2, 1.6).Length != 0 ||
                FileCaptureService.BuildShortAlphaLoopSeekPrefix(true, 11, 1.6).Length != 0 ||
                FileCaptureService.BuildShortAlphaLoopSeekPrefix(true, 2, 0).Length != 0 ||
                FileCaptureService.BuildShortAlphaLoopSeekPrefix(true, 2, 2).Length != 0)
                throw new InvalidOperationException("Unexpected short-loop seek eligibility.");

            Ffmpeg("-f", "lavfi", "-i", "testsrc2=size=64x36:rate=25:duration=2:alpha=137,format=yuva420p",
                "-c:v", "libvpx-vp9", "-pix_fmt", "yuva420p", "-lossless", "1", "-threads", "1", fixture);
            byte[] original = Ffmpeg("-threads", "1", "-c:v", "libvpx-vp9", "-i", fixture,
                "-an", "-vf", "format=bgra", "-f", "rawvideo", "-pix_fmt", "bgra", "-");
            byte[] resumed = Ffmpeg("-threads", "1", "-stream_loop", "1", "-c:v", "libvpx-vp9", "-i", fixture,
                "-an", "-vf", prefix + "format=bgra", "-f", "rawvideo", "-pix_fmt", "bgra", "-");
            int tailBytes = (framesPerLoop - seekFrame) * frameBytes;
            if (original.Length != framesPerLoop * frameBytes || !HasNonOpaquePixel(original) ||
                resumed.Length != tailBytes + original.Length ||
                !resumed.AsSpan(0, tailBytes).SequenceEqual(original.AsSpan(seekFrame * frameBytes)) ||
                !resumed.AsSpan(tailBytes).SequenceEqual(original))
                throw new InvalidOperationException("The resumed alpha clip did not play its tail followed by a complete, identical loop.");

            Console.WriteLine("Short alpha loop seek passed: tail followed by a full loop with identical BGRA frames.");
            return 0;
        }
        finally
        {
            if (File.Exists(fixture)) File.Delete(fixture);
        }
    }
}
