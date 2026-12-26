using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace HandyPaperForces.Data;

/// <summary>
/// A tiny bootstrap config file that lives at a FIXED, well-known location (unlike the data
/// folder it points at, which can be relocated). Holds the optional custom data folder path
/// so AppDbContext knows where to look before anything else is set up.
/// </summary>
public static class AppConfig
{
    /// <summary>For the automated tests only: puts the config file and the default data folder in a
    /// throwaway folder instead of the user's AppData. Never set by the program itself.</summary>
    public static string? TestRoot { get; set; }

    private static string ConfigDir => TestRoot ??
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "HandyPaperForces");

    /// <summary>Per-machine local state directory (never shared over SMB). Used for staged restores and DPAPI tokens.</summary>
    public static string LocalStateDir
    {
        get
        {
            var dir = TestRoot ??
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "HandyPaperForces");
            Directory.CreateDirectory(dir);
            return dir;
        }
    }

    private static string ConfigFile => Path.Combine(ConfigDir, "datalocation.txt");
    private static string LegacyRememberedUserFile => Path.Combine(ConfigDir, "remembered-user.txt");
    private static string RememberedSessionFile => Path.Combine(LocalStateDir, "remembered-session.dat");

    public static string? GetCustomDataRoot()
    {
        try
        {
            if (File.Exists(ConfigFile))
            {
                var path = File.ReadAllText(ConfigFile).Trim();
                if (!string.IsNullOrWhiteSpace(path) && Directory.Exists(path))
                    return path;
            }
        }
        catch { /* fall back to default */ }
        return null;
    }

    /// <summary>The data folder this PC is set to use, even if it can't be reached right now (e.g. a
    /// shared network folder while the network is down). Null = this PC's own AppData folder.</summary>
    public static string? GetConfiguredDataRoot()
    {
        try
        {
            if (File.Exists(ConfigFile))
            {
                var path = File.ReadAllText(ConfigFile).Trim();
                return string.IsNullOrWhiteSpace(path) ? null : path;
            }
        }
        catch { }
        return null;
    }

    public static void SetCustomDataRoot(string path)
    {
        Directory.CreateDirectory(ConfigDir);
        File.WriteAllText(ConfigFile, path);
    }

    public static void ClearCustomDataRoot()
    {
        if (File.Exists(ConfigFile)) File.Delete(ConfigFile);
    }

    /// <summary>"Keep me logged in": reads the DPAPI-encrypted session token for the current Windows user.
    /// Any legacy plaintext remembered-user.txt file is removed and never trusted.</summary>
    public static string? GetRememberedSessionToken()
    {
        // Always discard legacy insecure plaintext user-ID file if present.
        try { if (File.Exists(LegacyRememberedUserFile)) File.Delete(LegacyRememberedUserFile); } catch { }
        try
        {
            if (!File.Exists(RememberedSessionFile)) return null;
            var raw = File.ReadAllBytes(RememberedSessionFile);
            if (raw.Length == 0) return null;
            var plain = OperatingSystem.IsWindows() ? DpapiUnprotect(raw) : raw;
            if (plain == null || plain.Length == 0) return null;
            var token = Encoding.UTF8.GetString(plain).Trim();
            return string.IsNullOrWhiteSpace(token) ? null : token;
        }
        catch { return null; }
    }

    /// <summary>Stores a random session token encrypted with Windows DPAPI (CurrentUser scope).</summary>
    public static void SetRememberedSessionToken(string token)
    {
        try { if (File.Exists(LegacyRememberedUserFile)) File.Delete(LegacyRememberedUserFile); } catch { }
        var bytes = Encoding.UTF8.GetBytes(token);
        var data = OperatingSystem.IsWindows() ? DpapiProtect(bytes) : bytes;
        if (data == null) return;
        File.WriteAllBytes(RememberedSessionFile, data);
    }

    /// <summary>Removes the remembered session token (and any legacy file).</summary>
    public static void ClearRememberedUser()
    {
        try { if (File.Exists(RememberedSessionFile)) File.Delete(RememberedSessionFile); } catch { /* best-effort */ }
        try { if (File.Exists(LegacyRememberedUserFile)) File.Delete(LegacyRememberedUserFile); } catch { /* best-effort */ }
    }

    // ---- Windows DPAPI (crypt32.dll) so remembered tokens are bound to the local Windows user ----
    [StructLayout(LayoutKind.Sequential)]
    private struct DataBlob { public int cbData; public IntPtr pbData; }

    [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool CryptProtectData(ref DataBlob pDataIn, string? szDataDescr, IntPtr pOptionalEntropy,
        IntPtr pvReserved, IntPtr pPromptStruct, int dwFlags, out DataBlob pDataOut);

    [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool CryptUnprotectData(ref DataBlob pDataIn, IntPtr ppszDataDescr, IntPtr pOptionalEntropy,
        IntPtr pvReserved, IntPtr pPromptStruct, int dwFlags, out DataBlob pDataOut);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr LocalFree(IntPtr hMem);

    private static byte[]? DpapiProtect(byte[] plain)
    {
        var inBlob = new DataBlob { cbData = plain.Length, pbData = Marshal.AllocHGlobal(plain.Length) };
        try
        {
            Marshal.Copy(plain, 0, inBlob.pbData, plain.Length);
            if (!CryptProtectData(ref inBlob, "MettleShopManagerSession", IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, 0, out var outBlob))
                return null;
            try
            {
                var result = new byte[outBlob.cbData];
                Marshal.Copy(outBlob.pbData, result, 0, outBlob.cbData);
                return result;
            }
            finally { if (outBlob.pbData != IntPtr.Zero) LocalFree(outBlob.pbData); }
        }
        finally { Marshal.FreeHGlobal(inBlob.pbData); }
    }

    private static byte[]? DpapiUnprotect(byte[] cipher)
    {
        var inBlob = new DataBlob { cbData = cipher.Length, pbData = Marshal.AllocHGlobal(cipher.Length) };
        try
        {
            Marshal.Copy(cipher, 0, inBlob.pbData, cipher.Length);
            if (!CryptUnprotectData(ref inBlob, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, 0, out var outBlob))
                return null;
            try
            {
                var result = new byte[outBlob.cbData];
                Marshal.Copy(outBlob.pbData, result, 0, outBlob.cbData);
                return result;
            }
            finally { if (outBlob.pbData != IntPtr.Zero) LocalFree(outBlob.pbData); }
        }
        finally { Marshal.FreeHGlobal(inBlob.pbData); }
    }

    // ---- Per-computer preferences (theme, auto-lock) ----
    private static string ThemeFile => Path.Combine(ConfigDir, "theme.txt");
    private static string AutoLockFile => Path.Combine(ConfigDir, "autolock.txt");

    /// <summary>"System", "Light" or "Dark".</summary>
    public static string GetTheme()
    {
        try
        {
            if (File.Exists(ThemeFile))
            {
                var t = File.ReadAllText(ThemeFile).Trim();
                if (t is "System" or "Light" or "Dark") return t;
            }
        }
        catch { }
        return "Light";
    }

    public static void SetTheme(string theme)
    {
        Directory.CreateDirectory(ConfigDir);
        File.WriteAllText(ThemeFile, theme);
    }

    /// <summary>Minutes of inactivity before the app locks; 0 = never.</summary>
    public static int GetAutoLockMinutes()
    {
        try
        {
            if (File.Exists(AutoLockFile) && int.TryParse(File.ReadAllText(AutoLockFile).Trim(), out var m) && m >= 0)
                return m;
        }
        catch { }
        return 0;
    }

    public static void SetAutoLockMinutes(int minutes)
    {
        Directory.CreateDirectory(ConfigDir);
        File.WriteAllText(AutoLockFile, minutes.ToString());
    }

    // ---- Small named settings (one file each) ----
    private static string? Get(string name)
    {
        try { var p = Path.Combine(ConfigDir, name); return File.Exists(p) ? File.ReadAllText(p).Trim() : null; }
        catch { return null; }
    }

    private static void Put(string name, string? value)
    {
        try
        {
            Directory.CreateDirectory(ConfigDir);
            var p = Path.Combine(ConfigDir, name);
            if (string.IsNullOrWhiteSpace(value)) { if (File.Exists(p)) File.Delete(p); }
            else File.WriteAllText(p, value);
        }
        catch { /* best-effort */ }
    }

    /// <summary>Where automatic backups go (old app: "Change backup folder"); null = the data folder's backups folder.</summary>
    public static string? GetBackupFolder() => Get("backupfolder.txt") is { Length: > 0 } f && Directory.Exists(f) ? f : null;
    public static void SetBackupFolder(string? folder) => Put("backupfolder.txt", folder);

    /// <summary>Main window size and position on this computer: "left,top,width,height,maximized".</summary>
    public static string? GetWindowBounds() => Get("window.txt");
    public static void SetWindowBounds(string value) => Put("window.txt", value);
}
