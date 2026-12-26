using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Windows;

namespace HandyPaperForces.Services;

/// <summary>Opens an attached file with its usual program. A file that would RUN rather than open
/// (a program, script or shortcut) asks first, since with a shared data folder someone else may have
/// attached it.</summary>
public static class SafeOpen
{
    private static readonly string[] Runnable =
    {
        ".exe", ".com", ".bat", ".cmd", ".ps1", ".ps2", ".psm1", ".cdxml", ".vbs", ".vbe", ".js", ".jse", ".wsf", ".wsh",
        ".msi", ".msp", ".msix", ".appx", ".scr", ".pif", ".lnk", ".url", ".hta", ".jar", ".jnlp", ".cpl", ".reg",
        ".appref-ms", ".application", ".gadget", ".inf", ".msc", ".chm", ".scf", ".sct", ".iso", ".img", ".vhd", ".vhdx",
        ".svg", ".html", ".htm", ".mht", ".mhtml", ".docm", ".xlsm", ".pptm", ".xll", ".xlam", ".py", ".pyw",
        ".library-ms", ".searchconnector-ms", ".settingcontent-ms", ".diagcab", ".slk", ".iqy", ".terminal",
    };

    private static readonly string[] SafeExtensions =
    {
        ".pdf", ".png", ".jpg", ".jpeg", ".gif", ".bmp", ".webp", ".tif", ".tiff",
        ".txt", ".csv", ".rtf", ".dwg", ".dxf", ".step", ".stp", ".iges", ".igs", ".stl",
        ".doc", ".docx", ".xls", ".xlsx", ".ppt", ".pptx", ".odt", ".ods",
    };

    public static string NormalizedExtension(string path)
        => Path.GetExtension((path ?? "").Trim().TrimEnd('.', ' ')).ToLowerInvariant();

    public static bool IsRunnable(string path) => Runnable.Contains(NormalizedExtension(path), StringComparer.OrdinalIgnoreCase);

    public static bool IsSafeExtension(string path) => SafeExtensions.Contains(NormalizedExtension(path), StringComparer.OrdinalIgnoreCase);

    public static bool IsAllowedPath(string path, out string canonicalPath)
    {
        canonicalPath = "";
        try
        {
            if (string.IsNullOrWhiteSpace(path)) return false;
            var full = Path.GetFullPath(path.Trim().TrimEnd('.', ' '));
            // Resolve symlinks/reparse points on the file and every ancestor directory inside the data root.
            if (File.Exists(full))
            {
                var info = new FileInfo(full);
                if ((info.Attributes & FileAttributes.ReparsePoint) != 0)
                {
                    var target = info.ResolveLinkTarget(returnFinalTarget: true);
                    if (target == null) return false;
                    full = Path.GetFullPath(target.FullName);
                }
            }
            var allowedRoots = new[]
            {
                Path.GetFullPath(HandyPaperForces.Data.AppDbContext.FilesFolder).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar,
                Path.GetFullPath(HandyPaperForces.Data.AppDbContext.PdfFolder).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar,
            };
            var cmp = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
            var matchedRoot = allowedRoots.FirstOrDefault(r => full.StartsWith(r, cmp));
            if (matchedRoot == null) return false;

            // Reject any intermediate directory junction/symlink between the allowed root and the target file.
            var dir = Path.GetDirectoryName(full);
            while (!string.IsNullOrEmpty(dir) && dir.Length >= matchedRoot.TrimEnd(Path.DirectorySeparatorChar).Length)
            {
                if (Directory.Exists(dir) && (new DirectoryInfo(dir).Attributes & FileAttributes.ReparsePoint) != 0)
                    return false;
                var parent = Path.GetDirectoryName(dir);
                if (parent == dir) break;
                dir = parent;
            }

            canonicalPath = full;
            return true;
        }
        catch { return false; }
    }

    public static void Open(string path)
    {
        if (!IsAllowedPath(path, out var canonical))
        {
            MessageBox.Show("This attachment points outside the program's files folder (or through a symbolic link), so it wasn't opened.", "Attachment",
                MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        if (IsRunnable(canonical))
        {
            MessageBox.Show($"\"{Path.GetFileName(canonical)}\" is a program, script, or active file type and cannot be opened directly from Mettle Shop Manager for security reasons.",
                "Blocked file type", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        if (!IsSafeExtension(canonical) &&
            MessageBox.Show($"\"{Path.GetFileName(canonical)}\" is not a standard document, image, or CAD file.\n\nOnly open it if you trust where it came from. Open it?",
                "Open unusual file?", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes)
            return;
        Process.Start(new ProcessStartInfo(canonical) { UseShellExecute = true });
    }
}
