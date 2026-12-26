using System;
using System.IO;
using System.Text.RegularExpressions;

namespace HandyPaperForces.Services;

/// <summary>The error-log.txt writer. Entries are scrubbed of personal details before they are
/// written, and the file is rolled over to error-log.old.txt once it passes <see cref="MaxBytes"/>
/// so it can't grow forever.</summary>
public static class ErrorLog
{
    public const long MaxBytes = 1_000_000;
    public const string FileName = "error-log.txt";
    public const string OldFileName = "error-log.old.txt";

    private static readonly object _logLock = new();

    public static void Append(string folder, string entry)
    {
        try
        {
            Directory.CreateDirectory(folder);
            var path = Path.Combine(folder, FileName);
            var line = Scrub(entry) + Environment.NewLine;
            lock (_logLock)
            {
                for (int attempt = 0; attempt < 5; attempt++)
                {
                    try
                    {
                        var fi = new FileInfo(path);
                        if (fi.Exists && fi.Length > MaxBytes)
                            File.Move(path, Path.Combine(folder, OldFileName), overwrite: true);
                        using var fs = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite);
                        using var sw = new StreamWriter(fs, System.Text.Encoding.UTF8);
                        sw.Write(line);
                        break;
                    }
                    catch (IOException) when (attempt < 4)
                    {
                        System.Threading.Thread.Sleep(50);
                    }
                }
            }
        }
        catch { /* logging must never throw */ }
    }

    private static readonly Regex Email = new(@"[A-Za-z0-9._%+\-]+@[A-Za-z0-9.\-]+\.[A-Za-z]{2,}", RegexOptions.Compiled);
    private static readonly Regex WinUserPath = new(@"(?i)([A-Z]:\\Users\\)[^\\/:*?""<>|\r\n]+", RegexOptions.Compiled);
    private static readonly Regex UnixUserPath = new(@"(/(?:home|Users)/)[^/\s]+", RegexOptions.Compiled);
    private static readonly Regex UncPath = new(@"\\\\[A-Za-z0-9._\-]+\\[^\\/:*?""<>|\r\n\s]+", RegexOptions.Compiled);
    private static readonly Regex Secret = new(@"(?i)\b(password|pwd|passwd|token|secret|api[_\-]?key|recovery[_\-]?key)\s*[=:]\s*[^\s;,""']+", RegexOptions.Compiled);
    private static readonly Regex Bearer = new(@"(?i)\bbearer\s+[A-Za-z0-9\-._~+/]+=*", RegexOptions.Compiled);
    private static readonly Regex GitHubToken = new(@"\b(gh[pousr]_[A-Za-z0-9]{20,}|github_pat_[A-Za-z0-9_]{20,})\b", RegexOptions.Compiled);
    private static readonly Regex RecoveryKeyShape = new(@"\b[A-Z2-9]{4}(?:-[A-Z2-9]{4}){3}\b", RegexOptions.Compiled);
    private static readonly Regex Ssn = new(@"\b\d{3}-\d{2}-\d{4}\b", RegexOptions.Compiled);
    private static readonly Regex Ein = new(@"\b\d{2}-\d{7}\b", RegexOptions.Compiled);
    private static readonly Regex Phone = new(@"(?<!\d)(?:\+?1[\s.\-]?)?(?:\(\d{3}\)|\d{3})[\s.\-]\d{3}[\s.\-]\d{4}(?!\d)", RegexOptions.Compiled);
    private static readonly Regex LongNumber = new(@"(?<![\d.])(?:\d[ \-]?){12,18}\d(?![\d.])", RegexOptions.Compiled);

    /// <summary>Removes emails, Windows/Linux user paths, UNC shares, passwords/tokens/keys,
    /// SSNs/EINs, phone numbers, and long card- or account-like numbers from text that goes to logs or diagnostics.</summary>
    public static string Scrub(string? text)
    {
        if (string.IsNullOrEmpty(text)) return text ?? "";
        var s = text;
        s = WinUserPath.Replace(s, "$1<user>");
        s = UnixUserPath.Replace(s, "$1<user>");
        s = UncPath.Replace(s, @"\\<server>\<share>");
        s = Secret.Replace(s, "$1=<hidden>");
        s = Bearer.Replace(s, "Bearer <hidden>");
        s = GitHubToken.Replace(s, "<token>");
        s = RecoveryKeyShape.Replace(s, "<recovery-key>");
        s = Email.Replace(s, "<email>");
        s = Ssn.Replace(s, "<tax-id>");
        s = Ein.Replace(s, "<tax-id>");
        s = Phone.Replace(s, "<phone>");
        s = LongNumber.Replace(s, "<number>");
        try
        {
            var name = Environment.UserName;
            if (!string.IsNullOrWhiteSpace(name) && name.Length > 3 &&
                !name.Equals("user", StringComparison.OrdinalIgnoreCase) &&
                !name.Equals("admin", StringComparison.OrdinalIgnoreCase))
                s = Regex.Replace(s, $@"\b{Regex.Escape(name)}\b", "<user>", RegexOptions.IgnoreCase);
        }
        catch { }
        return s;
    }
}
