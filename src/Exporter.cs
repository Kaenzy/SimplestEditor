using System.Text;

namespace SimplestEditor;

record Clip(string Src, double Start, double In, double Dur, double Vol, double X, double Y, double W, double[] Crop);
record Track(Clip[] Clips);
record Project(int W, int H, int Fps, Track[] Tracks); // Tracks[0] is the topmost

/// <summary>
/// Renders the timeline. It is cut into chunks that each touch only a few clips, so hundreds
/// of cuts never mean hundreds of open decoders. Chunks are joined without re-encoding.
/// </summary>
static class Exporter
{
    static CancellationTokenSource cts;
    public static bool Running { get; private set; }
    public static double Progress { get; private set; }
    public static string Error { get; private set; }
    public static string Output { get; private set; }

    record Part(Clip C, Media M, int F0, int F1);   // frames on the timeline, end exclusive

    public static void Cancel() => cts?.Cancel();

    public static void Start(Project p, string output)
    {
        if (Running) throw new Exception("An export is already running");
        var parts = new List<Part>();
        for (int t = p.Tracks.Length - 1; t >= 0; t--)   // bottom first
            foreach (var c in p.Tracks[t].Clips)
            {
                var m = Media.ByPath(c.Src);
                if (m == null || !File.Exists(m.Source)) throw new Exception("Missing file: " + c.Src);
                if (string.Equals(Path.GetFullPath(output), m.Path, StringComparison.OrdinalIgnoreCase))
                    throw new Exception("That file is used in this project. Choose another name.");
                int f0 = (int)Math.Round(c.Start * p.Fps), f1 = (int)Math.Round((c.Start + c.Dur) * p.Fps);
                if (f1 > f0) parts.Add(new(c, m, f0, f1));
            }
        if (parts.Count == 0) throw new Exception("The timeline is empty");
        Running = true; Progress = 0; Error = null; Output = output;
        cts = new();
        _ = Task.Run(async () =>
        {
            try { await Render(p, parts, output, cts.Token); Progress = 1; }
            catch (OperationCanceledException) { Error = "cancelled"; }
            catch (Exception e) { Error = e.Message; }
            finally { Running = false; }
        });
    }

    static string S(double v) => v.ToString("0.######");
    static int Even(double v) => (int)Math.Round(v / 2) * 2;

    /// <summary>Groups the timeline so that at most `max` clips are involved in each group.</summary>
    static List<(int A, int B, List<Part> Parts)> Chunks(List<Part> parts, int total, int max)
    {
        var edges = parts.SelectMany(p => new[] { p.F0, p.F1 }).Append(0).Append(total).Distinct().OrderBy(x => x).ToList();
        List<Part> In(int a, int b) => parts.Where(p => p.F0 < b && p.F1 > a).ToList();
        var res = new List<(int, int, List<Part>)>();
        int i = 0;
        while (i < edges.Count - 1)
        {
            int j = i + 1;
            while (j + 1 < edges.Count && In(edges[i], edges[j + 1]).Count <= max) j++;
            res.Add((edges[i], edges[j], In(edges[i], edges[j])));
            i = j;
        }
        return res;
    }

    static async Task Render(Project p, List<Part> parts, string output, CancellationToken ct)
    {
        var ext = Path.GetExtension(output).ToLowerInvariant();
        bool soundOnly = ext is ".mp3" or ".wav", silent = ext == ".gif";
        int total = parts.Max(x => x.F1);
        double seconds = (double)total / p.Fps;
        var tmp = Directory.CreateDirectory(Path.Combine(Paths.Cache, "export-" + Guid.NewGuid().ToString("N").Substring(0, 8))).FullName;
        var partial = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(output)), Path.GetFileNameWithoutExtension(output) + ".partial" + ext);
        try
        {
            double aShare = soundOnly ? 0.9 : silent ? 0 : 0.05, vShare = soundOnly ? 0 : silent ? 0.7 : 0.9;
            string aList = null, vList = null;
            if (!silent)
            {
                var files = new List<string>();
                var heard = parts.Where(x => x.M.HasAudio && x.C.Vol > 0).ToList();
                foreach (var (a, b, ps) in Chunks(heard, total, 32))
                {
                    var f = Path.Combine(tmp, $"a{files.Count}.wav");
                    await FF.Run(AudioArgs(p, a, b, ps, f), s => Progress = aShare * Math.Min(1, ((double)a / p.Fps + s) / seconds), ct);
                    files.Add(f);
                }
                aList = List(tmp, "a.txt", files);
            }
            if (!soundOnly)
            {
                // Long stretches are split too, so several pieces can render side by side.
                var chunks = Chunks(parts.Where(x => x.M.Kind != "audio").ToList(), total, 8).SelectMany(c =>
                {
                    int n = Math.Max(1, (c.B - c.A) / (20 * p.Fps));
                    int at(int i) => c.A + (int)((long)(c.B - c.A) * i / n);
                    return Enumerable.Range(0, n).Select(i => (A: at(i), B: at(i + 1), Parts: c.Parts.Where(x => x.F0 < at(i + 1) && x.F1 > at(i)).ToList()));
                }).ToList();
                var files = chunks.Select((_, i) => Path.Combine(tmp, $"v{i}" + (ext == ".webm" ? ".webm" : ".mov"))).ToList();
                async Task RenderAll(string enc)
                {
                    var done = new double[chunks.Count];
                    using var stopAll = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    using var slots = new SemaphoreSlim(3);
                    await Task.WhenAll(Enumerable.Range(0, chunks.Count).Select(async i =>
                    {
                        await slots.WaitAsync(stopAll.Token);
                        try {
                        var (a, b, ps) = chunks[i];
                        await FF.Run(VideoArgs(p, a, b, ps, files[i], enc), s =>
                        {
                            done[i] = Math.Min(s, (double)(b - a) / p.Fps);
                            Progress = aShare + vShare * Math.Min(1, done.Sum() / seconds);
                        }, stopAll.Token);
                        }
                        catch { stopAll.Cancel(); throw; } // one failed piece ends the others
                        finally { slots.Release(); }
                    }));
                }
                var best = ext == ".webm" ? "vp9" : await FF.H264();
                try { await RenderAll(best); }
                catch (Exception) when (!ct.IsCancellationRequested && best is not ("vp9" or "libx264"))
                {
                    await RenderAll("libx264"); // e.g. a frame size the graphics card refuses
                }
                vList = List(tmp, "v.txt", files);
            }

            List<string> args = [];
            if (vList != null) args.AddRange(["-f", "concat", "-safe", "0", "-i", vList]);
            if (aList != null) args.AddRange(["-f", "concat", "-safe", "0", "-i", aList]);
            args.AddRange(ext switch
            {
                ".mp3" => ["-c:a", "libmp3lame", "-b:a", "256k"],
                ".wav" => ["-c:a", "pcm_s16le", "-rf64", "auto"],
                ".gif" => ["-filter_complex", $"[0:v]fps={Math.Min(p.Fps, 20)},scale='min(640,iw)':-2:flags=lanczos,split[a][b];[a]palettegen=stats_mode=diff[p];[b][p]paletteuse=dither=bayer:bayer_scale=4", "-loop", "0"],
                ".webm" => ["-map", "0:v", "-map", "1:a", "-c:v", "copy", "-c:a", "libopus", "-b:a", "160k"],
                ".mkv" => ["-map", "0:v", "-map", "1:a", "-c:v", "copy", "-c:a", "aac", "-b:a", "224k"],
                ".mp4" or ".mov" => ["-map", "0:v", "-map", "1:a", "-c:v", "copy", "-c:a", "aac", "-b:a", "224k", "-movflags", "+faststart"],
                _ => throw new Exception("Unsupported export type: " + ext)
            });
            double done = aShare + vShare;
            await FF.Run([.. args, partial], s => Progress = done + (1 - done) * Math.Min(1, s / seconds), ct);
            Win.Replace(partial, output);
        }
        finally
        {
            try { File.Delete(partial); } catch { }
            try { Directory.Delete(tmp, true); } catch { }
        }
    }

    static string List(string dir, string name, List<string> files)
    {
        var f = Path.Combine(dir, name);
        File.WriteAllLines(f, files.Select(x => $"file '{Path.GetFileName(x)}'"), new UTF8Encoding(false));
        return f;
    }

    static List<string> AudioArgs(Project p, int a, int b, List<Part> ps, string file)
    {
        List<string> args = [];
        var g = new StringBuilder($"anullsrc=r=48000:cl=stereo,atrim=end_sample={(long)(b - a) * 48000 / p.Fps},aformat=sample_fmts=fltp[s];");
        var mix = "[s]";
        for (int i = 0; i < ps.Count; i++)
        {
            var (c, m, f0, f1) = ps[i];
            int from = Math.Max(a, f0), to = Math.Min(b, f1);
            double src = c.In + (double)(from - f0) / p.Fps, len = (double)(to - from) / p.Fps;
            double pre = Math.Min(src, m.SeekMargin);    // decode a little early so codecs settle before the cut
            args.AddRange(["-ss", S(src - pre), "-t", S(pre + len + 0.5), "-vn", "-i", m.Source]);
            g.Append($"[{i}:{m.AIndex}]aresample=48000:async=1:first_pts=0,aformat=sample_fmts=fltp:channel_layouts=stereo," +
                     $"atrim=start={S(pre)}:duration={S(len)},asetpts=PTS-STARTPTS,volume={S(c.Vol)},adelay={(long)(from - a) * 48000 / p.Fps}S:all=1[a{i}];");
            mix += $"[a{i}]";
        }
        g.Append($"{mix}amix=inputs={ps.Count + 1}:duration=first:normalize=0[o]");
        args.AddRange(["-filter_complex", g.ToString(), "-map", "[o]", "-c:a", "pcm_f32le", "-rf64", "auto", file]);
        return args;
    }

    static List<string> VideoArgs(Project p, int a, int b, List<Part> ps, string file, string enc)
    {
        List<string> args = [];
        var g = new StringBuilder($"color=c=black:s={p.W}x{p.H}:r={p.Fps},format=yuv420p,trim=end_frame={b - a}[b0];");
        int n = 0;
        foreach (var (c, m, f0, f1) in ps)
        {
            // Visible rectangle on the canvas, clipped to it.
            double h = c.W * m.H / m.W, k = c.W / m.W;
            int x0 = Win.Clamp(Even(c.X + c.Crop[0] * c.W), 0, p.W), x1 = Win.Clamp(Even(c.X + (1 - c.Crop[2]) * c.W), 0, p.W);
            int y0 = Win.Clamp(Even(c.Y + c.Crop[1] * h), 0, p.H), y1 = Win.Clamp(Even(c.Y + (1 - c.Crop[3]) * h), 0, p.H);
            if (x1 <= x0 || y1 <= y0) continue;
            int from = Math.Max(a, f0), to = Math.Min(b, f1), frames = to - from;
            var v = new List<string>();
            if (m.Kind == "image") args.AddRange(["-f", "image2", "-pattern_type", "none", "-i", m.Source]);
            else
            {
                double src = Math.Max(0, c.In + (double)(from - f0) / p.Fps - 0.0005); // keep the frame that sits exactly on the cut
                double early = m.SeekMargin > 1 ? Math.Min(src, m.SeekMargin) : 0;
                if (m.VpxAlpha) args.AddRange(["-c:v", "libvpx-vp9"]);
                args.AddRange(["-ss", S(src - early), "-t", S(early + (double)frames / p.Fps + 0.5), "-an", "-i", m.Source]);
                if (early > 0) v.Add($"trim=start={S(early)},setpts=PTS-{S(early)}/TB");
                v.Add($"fps={p.Fps}:start_time=0");
            }
            // Enlarging: scale before cropping, so the crop lands between source pixels. Shrinking: crop first, it is cheaper.
            double pre = k <= 1 ? 1 : Math.Max(1, Math.Min(k, 8000.0 / Math.Max(m.W, m.H)));
            int pw = Math.Max(2, Even(m.W * pre)), ph = Math.Max(2, Even(m.H * pre));
            var color = m.Hdr ? "" : $":in_color_matrix={(m.Kind == "image" ? "auto" : m.Matrix)}:out_color_matrix=bt709:out_range=tv";
            bool whole = x0 == Even(c.X) && y0 == Even(c.Y) && x1 == Even(c.X + c.W) && y1 == Even(c.Y + h);
            var pix = m.Alpha ? "yuva420p" : "yuv420p";
            if (!whole)
            {
                if (pre > 1 || m.Sar) { v.Add($"scale={pw}:{ph}:flags=bicubic{color}"); if (!m.Hdr) { v.Add("format=" + (m.Alpha ? "yuva444p" : "yuv444p")); color = ":in_color_matrix=bt709:out_color_matrix=bt709:out_range=tv"; } }
                else (pw, ph) = (m.W, m.H);
                double sx = pw / c.W, sy = ph / h;
                int cx = Win.Clamp((int)Math.Round((x0 - c.X) * sx), 0, pw - 1), cy = Win.Clamp((int)Math.Round((y0 - c.Y) * sy), 0, ph - 1);
                int cw = Win.Clamp((int)Math.Round((x1 - x0) * sx), 1, pw - cx), ch = Win.Clamp((int)Math.Round((y1 - y0) * sy), 1, ph - cy);
                v.Add($"crop={Math.Max(2, cw)}:{Math.Max(2, ch)}:{cx}:{cy}");
            }
            v.Add($"scale={x1 - x0}:{y1 - y0}:flags=bicubic{color}");
            if (m.Hdr) v.Add(Media.ToneMap);
            v.Add("format=" + pix); v.Add("setsar=1");
            v.Add(m.Kind == "image" ? "loop=loop=-1:size=1:start=0" : "tpad=stop=-1:stop_mode=clone");
            v.Add($"trim=end_frame={frames}");
            // One tick per project frame, so positions are whole numbers and never rounded.
            v.Add($"settb=1/{p.Fps}"); v.Add($"setpts=N+{from - a}");
            g.Append($"[{n}:{m.VIndex}]{string.Join(",", v)}[v{n}];[b{n}][v{n}]overlay={x0}:{y0}:eof_action=pass:format=yuv420[b{n + 1}];");
            n++;
        }
        g.Append($"[b{n}]setparams=colorspace=bt709:color_primaries=bt709:color_trc=bt709:range=tv,format=yuv420p[o]");
        args.AddRange(["-filter_complex", g.ToString(), "-map", "[o]", "-frames:v", (b - a).ToString(), "-r", p.Fps.ToString()]);
        args.AddRange(enc == "vp9"
            ? ["-c:v", "libvpx-vp9", "-crf", "28", "-b:v", "0", "-deadline", "good", "-cpu-used", "5", "-row-mt", "1", "-tile-columns", "2", "-auto-alt-ref", "0"]
            : FF.Quality(enc, false));
        args.AddRange(["-g", (p.Fps * 2).ToString(), "-colorspace", "bt709", "-color_primaries", "bt709", "-color_trc", "bt709", "-color_range", "tv"]);
        if (enc != "vp9") args.AddRange(["-video_track_timescale", (p.Fps * 512).ToString()]);
        args.Add(file);
        return args;
    }
}
