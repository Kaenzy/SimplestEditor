using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace SimplestEditor;

/// <summary>An imported file, plus whatever is needed to show it in the preview.</summary>
class Media
{
    static readonly StringComparer IC = StringComparer.OrdinalIgnoreCase;
    // Stills both ffmpeg and the preview read directly. Other image types are converted to PNG once.
    public static readonly HashSet<string> StillExt = new(IC) { ".png", ".jpg", ".jpeg", ".bmp", ".webp" };
    static readonly HashSet<string> OtherStill = new(IC) { ".tif", ".tiff", ".tga", ".avif", ".heic", ".heif", ".jxl", ".psd", ".exr", ".hdr", ".dds", ".ppm", ".pgm", ".jp2", ".ico", ".jfif", ".qoi" };
    public static readonly string[] Known = [
        ".mp4", ".mov", ".m4v", ".mkv", ".webm", ".avi", ".wmv", ".flv", ".f4v", ".mpg", ".mpeg", ".m2v", ".ts", ".mts", ".m2ts", ".vob", ".3gp", ".3g2", ".ogv", ".asf", ".mxf", ".dv", ".divx", ".rm", ".rmvb", ".gif", ".apng",
        ".mp3", ".wav", ".m4a", ".aac", ".flac", ".ogg", ".oga", ".opus", ".wma", ".aif", ".aiff", ".ac3", ".amr", ".mka", ".ape", ".wv",
        .. StillExt, .. OtherStill];

    static readonly ConcurrentDictionary<string, Media> all = new(IC);
    static readonly SemaphoreSlim slots = new(2);

    public string Id { get; private set; }
    public string Path { get; private set; }
    public string Name => System.IO.Path.GetFileName(Path);
    public string Kind { get; private set; }            // video | image | audio
    public int W { get; private set; }                  // as displayed: rotation and pixel aspect applied
    public int H { get; private set; }
    public double Dur { get; private set; }
    public double Fps { get; private set; }
    public bool HasAudio { get; private set; }
    public string Status { get; private set; } = "busy"; // busy | ready | error
    public double Progress { get; private set; }
    public string Error { get; private set; }
    public bool Thumb { get; private set; }
    public bool Wave { get; private set; }

    [JsonIgnore] public string Source;                  // what export reads
    [JsonIgnore] public string Play;                    // what the preview plays
    [JsonIgnore] public int VIndex, AIndex;
    [JsonIgnore] public bool Alpha, Hdr, Sar, VpxAlpha;
    [JsonIgnore] public string Matrix;
    [JsonIgnore] public double SeekMargin;               // seconds to start early in formats that only seek approximately
    bool proxied; string vcodec; long mtime;
    readonly object gate = new();

    public static Media ByPath(string p) => p != null && all.TryGetValue(p, out var m) ? m : null;
    public static Media ById(string id) => all.Values.FirstOrDefault(m => m.Id == id);
    string CacheFile(string suffix) => System.IO.Path.Combine(Paths.Cache, Id + suffix);
    public string ThumbFile => CacheFile(".jpg");
    public string WaveFile => CacheFile(".wave.png");

    public static async Task<Media> Import(string path)
    {
        path = System.IO.Path.GetFullPath(path);
        var fi = new FileInfo(path);
        if (!fi.Exists) throw new Exception("File not found");
        if (all.TryGetValue(path, out var old) && old.Status != "error" && old.mtime == fi.LastWriteTimeUtc.Ticks) return old;
        var m = new Media
        {
            Path = path, Source = path, mtime = fi.LastWriteTimeUtc.Ticks,
            Id = Win.Hex(Win.Sha256($"5|{path.ToLowerInvariant()}|{fi.Length}|{fi.LastWriteTimeUtc.Ticks}")).Substring(0, 24).ToLowerInvariant()
        };
        bool direct = await m.Inspect();
        all[path] = m;
        if (direct) { m.Play = m.Source; m.Status = "ready"; }
        else _ = m.BuildProxy();
        _ = m.BuildPictures();
        return m;
    }

    static double Num(JsonElement e, string k) =>
        e.TryGetProperty(k, out var v) && double.TryParse(v.ToString(), out var d) && !double.IsNaN(d) && !double.IsInfinity(d) ? d : 0;
    static string Str(JsonElement e, string k) => e.TryGetProperty(k, out var v) ? v.ToString() : "";
    static double Ratio(string s)
    {
        var p = s.Split('/', ':');
        return p.Length == 2 && double.TryParse(p[0], out var a) && double.TryParse(p[1], out var b) && a > 0 && b > 0 ? a / b : 0;
    }

    /// <summary>Reads the file's properties. Returns true if the preview can play it as is.</summary>
    async Task<bool> Inspect()
    {
        var ext = System.IO.Path.GetExtension(Path);
        if (OtherStill.Contains(ext))
        {
            var png = CacheFile(".png");
            if (!File.Exists(png)) await Atomic(png, t => FF.Run(["-i", Path, "-frames:v", "1", "-update", "1", t], null, default));
            Source = png; ext = ".png";
        }
        JsonElement root;
        try { root = JsonDocument.Parse(await FF.Probe(Source)).RootElement; }
        catch (Exception e) { throw new Exception("Not a readable media file. " + e.Message.Split('\n')[0]); }
        var fmt = root.GetProperty("format");
        var format = Str(fmt, "format_name");
        if (format.Contains("flv") && Source == Path)
        {
            // FLV cannot be seeked reliably. Rewrap it, without re-encoding, into something that can.
            var mkv = CacheFile(".mkv");
            if (!File.Exists(mkv)) await Atomic(mkv, t => FF.Run(["-i", Path, "-map", "0:v:0?", "-map", "0:a:0?", "-c", "copy", t], null, default));
            Source = mkv;
            return await Inspect();
        }
        Dur = Num(fmt, "duration");
        bool exact = new[] { "mp4", "matroska", "avi", "wav", "flac", "mp3" }.Any(format.Contains);
        SeekMargin = exact ? 0.5 : 12;
        JsonElement? vs = null, au = null;
        foreach (var s in root.GetProperty("streams").EnumerateArray())
        {
            var type = Str(s, "codec_type");
            bool cover = s.TryGetProperty("disposition", out var d) && Num(d, "attached_pic") == 1;
            if (type == "video" && !cover && Num(s, "width") > 0) vs ??= s;
            if (type == "audio" && Num(s, "channels") > 0) au ??= s;
        }
        if (vs == null && au == null) throw new Exception("No video, image or sound in this file");
        if (au is { } a0) { HasAudio = true; AIndex = (int)Num(a0, "index"); }
        var acodec = au is { } a1 ? Str(a1, "codec_name") : "";
        bool image = StillExt.Contains(ext);

        if (vs is { } v)
        {
            VIndex = (int)Num(v, "index");
            vcodec = Str(v, "codec_name");
            var pix = Str(v, "pix_fmt");
            double w = Num(v, "width"), h = Num(v, "height"), sar = Ratio(Str(v, "sample_aspect_ratio"));
            if (sar > 0 && Math.Abs(sar - 1) > 0.001 && !image) { Sar = true; w *= sar; }
            if (v.TryGetProperty("side_data_list", out var sd))
                foreach (var x in sd.EnumerateArray())
                    if (Math.Abs(Num(x, "rotation")) % 180 is > 45 and < 135) (w, h) = (h, w);
            W = (int)Math.Round(w); H = (int)Math.Round(h);
            Fps = Ratio(Str(v, "avg_frame_rate"));
            var trc = Str(v, "color_transfer");
            Hdr = trc is "smpte2084" or "arib-std-b67";
            VpxAlpha = v.TryGetProperty("tags", out var tags) && tags.EnumerateObject().Any(t => t.Name.Equals("alpha_mode", StringComparison.OrdinalIgnoreCase) && t.Value.ToString() == "1");
            Alpha = VpxAlpha || pix.Contains("yuva") || pix.Contains("rgba") || pix.Contains("bgra") || pix.Contains("argb") || pix.Contains("abgr") || pix.StartsWith("gbrap") || pix.StartsWith("ya") || pix == "pal8";
            // Untagged video: same guess the preview makes.
            var cs = Str(v, "color_space");
            Matrix = cs is "" or "unknown" or "reserved" ? (Num(v, "height") >= 720 ? "bt709" : "bt601") : "auto";

            if (image) { Kind = "image"; Dur = 0; HasAudio = false; if (vcodec is "mjpeg") await FixOrientation(); return true; }
            if (Dur <= 0) Dur = Num(v, "duration");
            if (Dur <= 0) await Measure();
            Kind = "video";
            bool okA = !HasAudio || acodec is "aac" or "mp3" or "opus" or "vorbis" or "flac";
            bool eight = pix is "yuv420p" or "yuvj420p";
            bool mp4 = format.Contains("mp4") && vcodec is "h264" or "av1" && eight && acodec is not "vorbis";
            bool webm = format.Contains("webm") && ext.Equals(".webm", StringComparison.OrdinalIgnoreCase) && vcodec is "vp8" or "vp9" or "av1" && eight;
            return okA && !Hdr && !Sar && Num(fmt, "duration") > 0 && (mp4 && format.Contains("mp4") || webm && format.Contains("webm"));
        }
        Kind = "audio";
        if (Dur <= 0) await Measure();
        // VBR files without an index seek badly in the preview, so only play the well-behaved containers directly.
        return (format is "wav" && acodec is "pcm_s16le") || (format is "flac") || (format.Contains("mp4") && acodec is "aac") || (format is "ogg" && acodec is "opus" or "vorbis");
    }

    /// <summary>Photos carry an EXIF orientation; bake it in so preview and export always agree.</summary>
    async Task FixOrientation()
    {
        int o = Exif.Orientation(Source);
        if (o <= 1) return;
        var vf = o switch { 2 => "hflip", 3 => "hflip,vflip", 4 => "vflip", 5 => "transpose=0", 6 => "transpose=1", 7 => "transpose=3", _ => "transpose=2" };
        var png = CacheFile(".png");
        if (!File.Exists(png)) await Atomic(png, t => FF.Run(["-noautorotate", "-f", "image2", "-pattern_type", "none", "-i", Path, "-vf", vf, "-frames:v", "1", "-update", "1", t], null, default));
        Source = png;
        var s = JsonDocument.Parse(await FF.Probe(png)).RootElement.GetProperty("streams")[0];
        W = (int)Num(s, "width"); H = (int)Num(s, "height");
    }

    /// <summary>For files that do not say how long they are (screen recorders, raw streams).</summary>
    async Task Measure()
    {
        double d = 0;
        await FF.Run(["-i", Source, "-map", "0:v:0?", "-map", "0:a:0?", "-c", "copy", "-f", "null", "-"], t => d = Math.Max(d, t), default);
        if (d <= 0) throw new Exception("Could not work out the length of this file");
        Dur = d;
    }

    static async Task Atomic(string file, Func<string, Task> make)
    {
        var tmp = file.Insert(file.LastIndexOf('.'), "." + Guid.NewGuid().ToString("N").Substring(0, 6) + ".tmp");
        try { await make(tmp); Win.Replace(tmp, file); }
        finally { try { File.Delete(tmp); } catch { } }
    }

    public const string ToneMap = "zscale=t=linear:npl=203,format=gbrpf32le,zscale=p=bt709,tonemap=hable:desat=0,zscale=t=bt709:m=bt709:r=tv,format=yuv420p";

    public async Task BuildProxy()
    {
        lock (gate) { if (proxied || Kind == "image") return; proxied = true; }
        Status = "busy"; Progress = 0;
        var file = CacheFile(Kind == "audio" ? ".m4a" : Alpha ? ".webm" : ".mp4");
        try
        {
            if (File.Exists(file)) File.SetLastWriteTimeUtc(file, DateTime.UtcNow);
            else
            {
                await slots.WaitAsync();
                try
                {
                    List<string> a = [];
                    if (VpxAlpha) a.AddRange(["-c:v", vcodec == "vp8" ? "libvpx" : "libvpx-vp9"]);
                    a.AddRange(["-i", Source]);
                    if (Kind == "video")
                    {
                        a.AddRange(["-map", $"0:{VIndex}"]);
                        double k = Math.Min(1, 720.0 / Math.Min(W, H));
                        int w = Math.Max(2, (int)(W * k / 2) * 2), h = Math.Max(2, (int)(H * k / 2) * 2);
                        var sc = $"scale={w}:{h}:flags=bilinear" + (Hdr ? "" : $":in_color_matrix={Matrix}:out_color_matrix=bt709:out_range=tv") + ",setsar=1";
                        if (Hdr) sc += "," + ToneMap;
                        // Untagged small video would be shown with the wrong colours.
                        sc += ",setparams=colorspace=bt709:color_primaries=bt709:color_trc=bt709:range=tv";
                        if (Alpha) a.AddRange(["-vf", sc + ",format=yuva420p", "-c:v", "libvpx-vp9", "-deadline", "realtime", "-cpu-used", "8", "-row-mt", "1", "-crf", "30", "-b:v", "0", "-auto-alt-ref", "0", "-g", "30"]);
                        else a.AddRange(["-vf", sc + ",format=yuv420p", .. FF.Quality(await FF.H264(), true), "-g", "15", "-bf", "0"]);
                        a.AddRange(["-colorspace", "bt709", "-color_primaries", "bt709", "-color_trc", "bt709"]);
                    }
                    if (HasAudio)
                    {
                        a.AddRange(["-map", $"0:{AIndex}", "-ac", "2", "-ar", "48000", "-af", "aresample=async=1:first_pts=0"]);
                        a.AddRange(Alpha && Kind == "video" ? ["-c:a", "libopus", "-b:a", "128k"] : ["-c:a", "aac", "-b:a", "160k"]);
                    }
                    if (!file.EndsWith(".webm")) a.AddRange(["-movflags", "+faststart"]);
                    await Atomic(file, t => FF.Run([.. a, t], s => Progress = Win.Clamp(s / Dur, 0, 1), default));
                }
                finally { slots.Release(); }
            }
            Play = file; Status = "ready";
        }
        catch (Exception e) { Error = e.Message; Status = "error"; }
    }

    async Task BuildPictures()
    {
        try
        {
            if (Kind != "audio")
            {
                if (!File.Exists(ThumbFile))
                {
                    List<string> a = Kind == "image" ? ["-f", "image2", "-pattern_type", "none"] : ["-ss", (Math.Min(Dur * 0.1, 3)).ToString("0.###")];
                    await Atomic(ThumbFile, t => FF.Run([.. a, "-i", Source, "-map", $"0:{VIndex}", "-frames:v", "1", "-vf", "scale=-2:96", "-pix_fmt", "yuvj420p", "-update", "1", t], null, default));
                }
                Thumb = true;
            }
            if (HasAudio)
            {
                if (!File.Exists(WaveFile))
                {
                    await slots.WaitAsync();
                    try
                    {
                        int w = (int)Win.Clamp(Dur * 20, 600, 12000);
                        await Atomic(WaveFile, t => FF.Run(["-i", Source, "-filter_complex", $"[0:{AIndex}]aformat=channel_layouts=mono,showwavespic=s={w}x80:colors=white:scale=sqrt:draw=full", "-frames:v", "1", "-update", "1", t], null, default));
                    }
                    finally { slots.Release(); }
                }
                Wave = true;
            }
        }
        catch { /* decoration only */ }
    }
}

static class Exif
{
    public static int Orientation(string file)
    {
        try
        {
            using var img = System.Drawing.Image.FromStream(new MemoryStream(File.ReadAllBytes(file)), false, false);
            return img.PropertyIdList.Contains(0x112) ? img.GetPropertyItem(0x112).Value[0] : 1;
        }
        catch { return 1; }
    }
}
