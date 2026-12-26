using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using HandyPaperForces.Data;

namespace HandyPaperForces.Services;

/// <summary>
/// Authenticated encryption (AES-256-GCM) for sensitive PII fields stored in SQLite (such as Vendor SSN/EIN TaxId).
/// Encrypted values carry an "enc:v1:" prefix; legacy plaintext values are read transparently and upgraded on next save.
/// The 256-bit key is generated once and stored per-user encrypted via Windows DPAPI in AppConfig.LocalStateDir.
/// </summary>
public static class PiiProtection
{
    private const string Prefix = "enc:v1:";
    private static readonly object KeyLock = new();

    private static string KeyFilePath => Path.Combine(AppConfig.LocalStateDir, "pii-key.dat");

    private static byte[] GetOrCreateKey()
    {
        lock (KeyLock)
        {
            var path = KeyFilePath;
            if (File.Exists(path))
            {
                var raw = File.ReadAllBytes(path);
                var plain = OperatingSystem.IsWindows() && AppConfig.TestRoot == null ? DpapiUnprotect(raw) : raw;
                if (plain is { Length: 32 }) return plain;
            }
            var key = RandomNumberGenerator.GetBytes(32);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var toStore = OperatingSystem.IsWindows() && AppConfig.TestRoot == null ? (DpapiProtect(key) ?? key) : key;
            File.WriteAllBytes(path, toStore);
            return key;
        }
    }

    public static bool IsProtected(string? value)
        => !string.IsNullOrEmpty(value) && value.StartsWith(Prefix, StringComparison.Ordinal);

    /// <summary>Encrypts a plaintext PII string using AES-256-GCM. Blank strings remain empty; already-encrypted values pass through.</summary>
    public static string Protect(string? plaintext)
    {
        var trimmed = (plaintext ?? "").Trim();
        if (trimmed.Length == 0) return "";
        if (IsProtected(trimmed)) return trimmed;

        var key = GetOrCreateKey();
        var nonce = RandomNumberGenerator.GetBytes(AesGcm.NonceByteSizes.MaxSize); // 12 bytes
        var plainBytes = Encoding.UTF8.GetBytes(trimmed);
        var cipher = new byte[plainBytes.Length];
        var tag = new byte[AesGcm.TagByteSizes.MaxSize]; // 16 bytes
        using var aes = new AesGcm(key, AesGcm.TagByteSizes.MaxSize);
        aes.Encrypt(nonce, plainBytes, cipher, tag);
        return $"{Prefix}{Convert.ToBase64String(nonce)}:{Convert.ToBase64String(tag)}:{Convert.ToBase64String(cipher)}";
    }

    /// <summary>Decrypts an AES-256-GCM protected value, or returns legacy plaintext untouched.</summary>
    public static string Unprotect(string? stored)
    {
        if (string.IsNullOrEmpty(stored)) return "";
        if (!IsProtected(stored)) return stored;
        try
        {
            var parts = stored[Prefix.Length..].Split(':');
            if (parts.Length != 3) return "";
            var nonce = Convert.FromBase64String(parts[0]);
            var tag = Convert.FromBase64String(parts[1]);
            var cipher = Convert.FromBase64String(parts[2]);
            var plain = new byte[cipher.Length];
            var key = GetOrCreateKey();
            using var aes = new AesGcm(key, AesGcm.TagByteSizes.MaxSize);
            aes.Decrypt(nonce, cipher, tag, plain);
            return Encoding.UTF8.GetString(plain);
        }
        catch
        {
            return "(encrypted on another PC)";
        }
    }

    /// <summary>Masks a Tax ID (SSN/EIN) to show only the last 4 characters for safe list display.</summary>
    public static string MaskTaxId(string? value)
    {
        var plain = Unprotect(value).Trim();
        if (plain.Length <= 4 || plain.StartsWith("(encrypted", StringComparison.Ordinal)) return plain;
        var last4 = plain[^4..];
        return new string('•', Math.Min(plain.Length - 4, 7)) + last4;
    }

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
            if (!CryptProtectData(ref inBlob, "MettleShopManagerPiiKey", IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, 0, out var outBlob))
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
}
