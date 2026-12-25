using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace SimplestEditor;

/// <summary>Loopback-only server for the interface and media. Everything sits behind a random per-run key.</summary>
class Server
{
    static readonly JsonSerializerOptions J = new(JsonSerializerDefaults.Web);
    readonly string key = "/" + Win.Hex(Win.Random(16)) + "/";
    readonly List<int> ports = [];
    readonly MainForm form;
    readonly SemaphoreSlim saving = new(1);
    public string Url => $"http://127.0.0.1:{ports[0]}{key}";

    public Server(MainForm f)
    {
        form = f;
        // Browsers allow 6 connections per port; several ports keep many simultaneous clips from starving each other.
        while (ports.Count < 6)
        {
            var probe = new TcpListener(IPAddress.Loopback, 0);
            probe.Start(); int port = ((IPEndPoint)probe.LocalEndpoint).Port; probe.Stop();
            var l = new HttpListener { IgnoreWriteExceptions = true };
            l.Prefixes.Add($"http://127.0.0.1:{port}/");
            try { l.Start(); } catch (HttpListenerException) { continue; }
            ports.Add(port);
            _ = Task.Run(async () => { while (true) { var c = await l.GetContextAsync(); _ = Task.Run(() => Handle(c)); } });
        }
    }

    async Task Handle(HttpListenerContext c)
    {
        try
        {
            var path = c.Request.Url.AbsolutePath;
            if (!path.StartsWith(key)) { c.Response.StatusCode = 404; return; }
            path = path.Substring(key.Length);
            if (path.StartsWith("media/")) { await SendFile(c, Media.ById(path.Substring(6))?.Play); return; }
            if (path.StartsWith("thumb/")) { await SendFile(c, Media.ById(path.Substring(6))?.ThumbFile); return; }
            if (path.StartsWith("wave/")) { await SendFile(c, Media.ById(path.Substring(5))?.WaveFile); return; }
            if (path.StartsWith("api/"))
            {
                object result;
                try { result = await Api(path.Substring(4), c.Request); }
                catch (Exception e) { result = new { error = e.Message }; }
                await Send(c, JsonSerializer.SerializeToUtf8Bytes(result, J), "application/json");
                return;
            }
            if (path == "") path = "index.html";
            using var s = typeof(Server).Assembly.GetManifestResourceStream("ui/" + path);
            if (s == null) { c.Response.StatusCode = 404; return; }
            var ms = new MemoryStream(); s.CopyTo(ms);
            await Send(c, ms.ToArray(), path.EndsWith(".js") ? "text/javascript" : path.EndsWith(".css") ? "text/css" : "text/html");
        }
        catch { /* the page went away mid-request */ }
        finally { try { c.Response.Close(); } catch { } }
    }

    static async Task Send(HttpListenerContext c, byte[] data, string type)
    {
        c.Response.ContentType = type + "; charset=utf-8";
        c.Response.Headers["Cache-Control"] = "no-store";
        c.Response.ContentLength64 = data.Length;
        await c.Response.OutputStream.WriteAsync(data, 0, data.Length);
    }

    async Task<object> Api(string name, HttpListenerRequest r)
    {
        var body = await new StreamReader(r.InputStream, Encoding.UTF8).ReadToEndAsync();
        T Read<T>() => JsonSerializer.Deserialize<T>(body, J);
        switch (name)
        {
            case "hello": return new { ports, session = File.Exists(Paths.Session) ? File.ReadAllText(Paths.Session) : null };
            case "pick": return form.PickFiles();
            case "import": // one at a time from the page's view, so a bad file never blocks the good ones
                try { return await Media.Import(Read<string>()); }
                catch (Exception e) { return new { error = e.Message }; }
            case "media": return Read<string[]>().Select(Media.ByPath).Where(m => m != null).ToArray();
            case "proxy": _ = Media.ByPath(Read<string>())?.BuildProxy(); return true;
            case "save":
                await saving.WaitAsync();
                try
                {
                    File.WriteAllText(Paths.Session + ".tmp", body);
                    Win.Replace(Paths.Session + ".tmp", Paths.Session);
                }
                finally { saving.Release(); }
                return true;
            case "savedialog": return new { path = form.PickSave() };
            case "export":
                var req = Read<ExportRequest>();
                Exporter.Start(req.Project, req.Path);
                return true;
            case "status": return new { running = Exporter.Running, progress = Exporter.Progress, error = Exporter.Error, output = Exporter.Output };
            case "cancel": Exporter.Cancel(); return true;
            case "reveal":
                if (File.Exists(Exporter.Output)) System.Diagnostics.Process.Start("explorer.exe", $"/select,\"{Exporter.Output}\"");
                return true;
        }
        throw new Exception("Unknown request");
    }
    record ExportRequest(Project Project, string Path);

    static async Task SendFile(HttpListenerContext c, string file)
    {
        var res = c.Response;
        if (file == null || !File.Exists(file)) { res.StatusCode = 404; return; }
        using var f = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 16, true);
        long len = f.Length, from = 0, to = len - 1;
        res.ContentType = Path.GetExtension(file).ToLowerInvariant() switch
        {
            ".mp4" or ".mov" or ".m4v" or ".3gp" => "video/mp4", ".webm" => "video/webm", ".m4a" => "audio/mp4",
            ".wav" => "audio/wav", ".flac" => "audio/flac", ".ogg" or ".oga" or ".opus" => "audio/ogg",
            ".png" => "image/png", ".jpg" or ".jpeg" => "image/jpeg", ".bmp" => "image/bmp", ".webp" => "image/webp", _ => "application/octet-stream"
        };
        res.Headers["Accept-Ranges"] = "bytes";
        res.Headers["Cache-Control"] = "no-store";
        if (c.Request.Headers["Range"] is { } h && h.StartsWith("bytes="))
        {
            var p = h.Substring(6).Split(',')[0].Split('-');
            if (p[0] == "") from = Math.Max(0, len - long.Parse(p[1]));
            else { from = long.Parse(p[0]); if (p.Length > 1 && p[1] != "") to = Math.Min(to, long.Parse(p[1])); }
            if (from >= len) { res.StatusCode = 416; res.Headers["Content-Range"] = $"bytes */{len}"; return; }
            res.StatusCode = 206;
            res.Headers["Content-Range"] = $"bytes {from}-{to}/{len}";
        }
        res.ContentLength64 = to - from + 1;
        f.Position = from;
        var buf = new byte[1 << 17];
        for (long left = to - from + 1; left > 0;)
        {
            int n = await f.ReadAsync(buf, 0, (int)Math.Min(buf.Length, left));
            if (n == 0) break;
            await res.OutputStream.WriteAsync(buf, 0, n);
            left -= n;
        }
    }
}
