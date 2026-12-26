using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

namespace SimplestEditor;

/// <summary>Small pieces the .NET built into Windows does not have.</summary>
static class Win
{
    public static int Clamp(int v, int a, int b) => Math.Min(b, Math.Max(a, v));
    public static double Clamp(double v, double a, double b) => Math.Min(b, Math.Max(a, v));
    public static string Hex(byte[] b) => BitConverter.ToString(b).Replace("-", "");
    public static byte[] Sha256(string s) { using var h = SHA256.Create(); return h.ComputeHash(Encoding.UTF8.GetBytes(s)); }
    public static byte[] Random(int n) { var b = new byte[n]; using var r = RandomNumberGenerator.Create(); r.GetBytes(b); return b; }

    /// <summary>Moves a file into place, replacing what is there in one step.</summary>
    public static void Replace(string from, string to)
    {
        if (!MoveFileEx(from, to, 1 | 2 | 8)) throw new Win32Exception(Marshal.GetLastWin32Error());
    }

    public static void DarkTitle(IntPtr window) { int on = 1; try { DwmSetWindowAttribute(window, 20, ref on, 4); } catch { } }

    /// <summary>Quotes one argument the way Windows programs parse their command line.</summary>
    public static string Quote(string a)
    {
        if (a != "" && a.IndexOfAny([' ', '\t', '\n', '"']) < 0) return a;
        var sb = new StringBuilder("\""); int slashes = 0;
        foreach (var c in a)
        {
            if (c == '\\') { slashes++; continue; }
            sb.Append('\\', c == '"' ? slashes * 2 + 1 : slashes).Append(c); slashes = 0;
        }
        return sb.Append('\\', slashes * 2).Append('"').ToString();
    }

    [DllImport("kernel32", SetLastError = true, CharSet = CharSet.Unicode)] static extern bool MoveFileEx(string a, string b, int flags);
    [DllImport("dwmapi")] static extern int DwmSetWindowAttribute(IntPtr h, int attr, ref int v, int size);
}

/// <summary>Ends a process with everything it started, also if the editor itself dies.</summary>
sealed class Job : IDisposable
{
    IntPtr h;
    public Job(Process p)
    {
        h = CreateJobObject(IntPtr.Zero, null);
        var info = new Limits { Flags = 0x2000 }; // kill on close
        SetInformationJobObject(h, 9, ref info, Marshal.SizeOf<Limits>());
        try { AssignProcessToJobObject(h, p.Handle); } catch (InvalidOperationException) { }
    }
    public void Kill() { lock (this) if (h != IntPtr.Zero) TerminateJobObject(h, 1); }
    public void Dispose() { lock (this) { if (h != IntPtr.Zero) CloseHandle(h); h = IntPtr.Zero; } }

    [StructLayout(LayoutKind.Sequential)]
    struct Limits
    {
        public long A, B; public uint Flags; public UIntPtr C, D; public uint E; public UIntPtr F; public uint G, H;
        public ulong I1, I2, I3, I4, I5, I6; public UIntPtr J, K, L, M;
    }
    [DllImport("kernel32", CharSet = CharSet.Unicode)] static extern IntPtr CreateJobObject(IntPtr a, string n);
    [DllImport("kernel32")] static extern bool SetInformationJobObject(IntPtr h, int c, ref Limits l, int n);
    [DllImport("kernel32")] static extern bool AssignProcessToJobObject(IntPtr h, IntPtr p);
    [DllImport("kernel32")] static extern bool TerminateJobObject(IntPtr h, uint c);
    [DllImport("kernel32")] static extern bool CloseHandle(IntPtr h);
}
