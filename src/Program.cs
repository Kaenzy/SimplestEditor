using System.Text.Json;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace SimplestEditor;

static class Program
{
    [STAThread]
    static void Main()
    {
        // Numbers go to ffmpeg and the page, so they must never follow the regional settings.
        System.Globalization.CultureInfo.DefaultThreadCurrentCulture = Thread.CurrentThread.CurrentCulture = System.Globalization.CultureInfo.InvariantCulture;
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        using var mutex = new Mutex(true, "SimplestEditor-" + Paths.Data.ToLowerInvariant().Replace('\\', '/'), out bool first);
        if (!first) { MessageBox.Show("SimplestEditor is already open.", "SimplestEditor"); return; }
        if (!FF.Locate())
        {
            MessageBox.Show("ffmpeg.exe and ffprobe.exe were not found.\n\nPut them next to SimplestEditor.exe, or install them with:\nwinget install Gyan.FFmpeg",
                "SimplestEditor", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return;
        }
        Paths.CleanCache();
        Application.Run(new MainForm());
    }
}

static class Paths
{
    public static readonly string Data = Environment.GetEnvironmentVariable("SIMPLESTEDITOR_DATA")
        ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SimplestEditor");
    public static readonly string Cache = Directory.CreateDirectory(Path.Combine(Data, "cache")).FullName;
    public static readonly string Session = Path.Combine(Data, "session.json");

    // Previews are rebuilt on demand, so anything untouched for a month can go.
    public static void CleanCache()
    {
        foreach (var f in Directory.GetFiles(Cache))
            try { if (File.GetLastWriteTimeUtc(f) < DateTime.UtcNow.AddDays(-30)) File.Delete(f); } catch { }
        foreach (var d in Directory.GetDirectories(Cache))
            try { Directory.Delete(d, true); } catch { }
    }
}

class MainForm : Form
{
    readonly WebView2 web = new() { Dock = DockStyle.Fill, DefaultBackgroundColor = Color.FromArgb(20, 21, 24) };
    readonly Server server;

    public MainForm()
    {
        Text = "SimplestEditor";
        Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
        BackColor = Color.FromArgb(20, 21, 24);
        MinimumSize = new Size(900, 600);
        var area = Screen.PrimaryScreen.WorkingArea;
        Size = new Size(area.Width * 8 / 10, area.Height * 85 / 100);
        StartPosition = FormStartPosition.CenterScreen;
        WindowState = FormWindowState.Maximized;
        HandleCreated += (_, _) => Win.DarkTitle(Handle);
        Controls.Add(web);
        server = new Server(this);
        Load += async (_, _) =>
        {
            try { await Start(); }
            catch (Exception ex)
            {
                MessageBox.Show("Could not start the interface (Microsoft Edge WebView2 is required).\n\n" + ex.Message, "SimplestEditor");
                Close();
            }
        };
        FormClosing += (_, e) =>
        {
            if (Exporter.Running && MessageBox.Show("An export is still running. Quit and cancel it?", "SimplestEditor",
                MessageBoxButtons.YesNo, MessageBoxIcon.Warning) == DialogResult.No) { e.Cancel = true; return; }
            Exporter.Cancel();
            FF.KillAll();
        };
    }

    async Task Start()
    {
        var env = await CoreWebView2Environment.CreateAsync(null, Path.Combine(Paths.Data, "webview"),
            new CoreWebView2EnvironmentOptions("--autoplay-policy=no-user-gesture-required"));
        await web.EnsureCoreWebView2Async(env);
        var s = web.CoreWebView2.Settings;
        s.AreDefaultContextMenusEnabled = false;
        s.AreBrowserAcceleratorKeysEnabled = false;
        s.IsZoomControlEnabled = false;
        s.IsStatusBarEnabled = false;
        s.IsSwipeNavigationEnabled = false;
        web.CoreWebView2.NewWindowRequested += (_, e) => e.Handled = true;
        web.CoreWebView2.NavigationStarting += (_, e) => { if (!e.Uri.StartsWith(server.Url)) e.Cancel = true; };
        // Files dropped from Explorer: the page hands us File objects, we hand back their real paths.
        web.CoreWebView2.WebMessageReceived += (_, e) =>
        {
            using var doc = JsonDocument.Parse(e.WebMessageAsJson);
            var paths = e.AdditionalObjects.OfType<CoreWebView2File>().Select(f => f.Path).ToArray();
            web.CoreWebView2.PostWebMessageAsJson(JsonSerializer.Serialize(new { drop = doc.RootElement.GetProperty("drop").GetInt32(), paths }));
        };
        web.CoreWebView2.Navigate(server.Url);
        web.Focus();
    }

    public string[] PickFiles() => (string[])Invoke(new Func<string[]>(() =>
    {
        using var d = new OpenFileDialog
        {
            Multiselect = true, Title = "Add media",
            Filter = "Media files|" + string.Join(";", Media.Known.Select(x => "*" + x)) + "|All files|*.*"
        };
        return d.ShowDialog(this) == DialogResult.OK ? d.FileNames : [];
    }));

    public string PickSave() => (string)Invoke(new Func<string>(() =>
    {
        using var d = new SaveFileDialog
        {
            Title = "Export", FileName = "video", DefaultExt = "mp4", AddExtension = true,
            Filter = "MP4 video|*.mp4|MOV video|*.mov|MKV video|*.mkv|WebM video|*.webm|Animated GIF|*.gif|MP3 (sound only)|*.mp3|WAV (sound only)|*.wav"
        };
        return d.ShowDialog(this) == DialogResult.OK ? d.FileName : null;
    }));
}
