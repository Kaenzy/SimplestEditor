using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text;

namespace SimplestEditor;

/// <summary>Runs ffmpeg / ffprobe.</summary>
static class FF
{
    static string ffmpeg, ffprobe;
    static readonly ConcurrentDictionary<Job, bool> running = new();

    public static bool Locate()
    {
        ffmpeg = Find("ffmpeg.exe"); ffprobe = Find("ffprobe.exe");
        return ffmpeg != null && ffprobe != null;
    }

    static string Find(string exe) =>
        new[] { AppContext.BaseDirectory }.Concat((Environment.GetEnvironmentVariable("PATH") ?? "").Split(';'))
            .Where(d => d.Trim() != "").Select(d => Path.Combine(d.Trim().Trim('"'), exe)).FirstOrDefault(File.Exists);

    static readonly Lazy<Task<string>> encoder = new(async () =>
    {
        // A listed encoder is not necessarily a working one, so try each for real.
        foreach (var e in new[] { "h264_nvenc", "h264_qsv", "h264_amf" })
            try
            {
                await Run(["-f", "lavfi", "-i", "color=s=640x360:r=30:d=0.2", "-pix_fmt", "yuv420p", .. Quality(e, false), "-f", "null", "-"], null, default);
                return e;
            }
            catch { }
        return "libx264";
    });
    public static Task<string> H264() => encoder.Value;

    public static string[] Quality(string enc, bool proxy) => enc switch
    {
        "h264_nvenc" => proxy ? ["-c:v", enc, "-preset", "p1", "-cq", "26", "-b:v", "0"] : ["-c:v", enc, "-preset", "p5", "-rc", "vbr", "-cq", "19", "-b:v", "0"],
        "h264_qsv" => proxy ? ["-c:v", enc, "-preset", "veryfast", "-global_quality", "26"] : ["-c:v", enc, "-global_quality", "19"],
        "h264_amf" => ["-c:v", enc, "-rc", "cqp", "-qp_i", proxy ? "26" : "19", "-qp_p", proxy ? "26" : "20"],
        _ => proxy ? ["-c:v", "libx264", "-preset", "ultrafast", "-crf", "25"] : ["-c:v", "libx264", "-preset", "veryfast", "-crf", "18"],
    };

    public static async Task<string> Probe(string path)
    {
        List<string> a = ["-v", "error", "-show_format", "-show_streams", "-of", "json"];
        if (Media.StillExt.Contains(Path.GetExtension(path))) a.AddRange(["-f", "image2", "-pattern_type", "none"]);
        a.AddRange(["-i", path]);
        return await Exec(ffprobe, a, null, default);
    }

    /// <summary>progress receives seconds of output written so far.</summary>
    public static Task Run(IEnumerable<string> args, Action<double> progress, CancellationToken ct) =>
        Exec(ffmpeg, new[] { "-hide_banner", "-v", "error", "-nostdin", "-y", "-progress", "pipe:1" }.Concat(args), progress, ct);

    static async Task<string> Exec(string exe, IEnumerable<string> args, Action<double> progress, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var psi = new ProcessStartInfo(exe)
        {
            RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = true,
            CreateNoWindow = true, UseShellExecute = false,
            StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8
        };
        psi.Arguments = string.Join(" ", args.Select(Win.Quote));
        using var p = Process.Start(psi);
        using var job = new Job(p);
        p.StandardInput.Close();
        running[job] = true;
        using var reg = ct.Register(job.Kill);
        try
        {
            var err = p.StandardError.ReadToEndAsync();
            var sb = new StringBuilder();
            while (await p.StandardOutput.ReadLineAsync() is { } line)
            {
                sb.AppendLine(line);
                if (progress != null && line.StartsWith("out_time_us=") && long.TryParse(line.Substring(12), out var us)) progress(us / 1e6);
            }
            await Task.Run(p.WaitForExit);
            var e = await err;
            ct.ThrowIfCancellationRequested();
            if (p.ExitCode != 0)
            {
                var lines = e.Split('\n').Select(x => x.Trim()).Where(x => x != "").ToArray();
                throw new Exception(lines.Length == 0 ? $"ffmpeg failed ({p.ExitCode})" : string.Join("\n", lines.Skip(lines.Length - 4)));
            }
            return sb.ToString();
        }
        finally { running.TryRemove(job, out _); }
    }

    public static void KillAll() { foreach (var j in running.Keys) j.Kill(); }
}
