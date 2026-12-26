using System;
using System.IO;
using HandyPaperForces.Data;

namespace HandyPaperForces.Services;

public static class AttachmentFileService
{
    /// <summary>
    /// Copies a user-selected file into the app's data folder under files/{category}/{ownerId}/
    /// and returns the path relative to AppDbContext.FilesFolder (what gets stored in the db).
    /// </summary>
    public static string CopyIntoStorage(string category, int ownerId, string sourcePath)
    {
        var folder = Path.Combine(AppDbContext.FilesFolder, category, ownerId.ToString());
        Directory.CreateDirectory(folder);

        var fileName = Path.GetFileName(sourcePath);
        var destName = $"{Guid.NewGuid():N}_{fileName}";
        var destPath = Path.Combine(folder, destName);

        File.Copy(sourcePath, destPath, overwrite: true);

        return Path.Combine(category, ownerId.ToString(), destName);
    }

    /// <summary>Copies a file into an organized folder (e.g. the project's Drawings folder), keeping its name
    /// ("name (2).pdf" if that name is taken). Returns the path relative to the files folder.</summary>
    public static string CopyIntoFolder(string folder, string sourcePath)
    {
        Directory.CreateDirectory(folder);
        var name = Path.GetFileNameWithoutExtension(sourcePath);
        var ext = Path.GetExtension(sourcePath);
        var dest = Path.Combine(folder, name + ext);
        for (int n = 2; File.Exists(dest); n++) dest = Path.Combine(folder, $"{name} ({n}){ext}");
        File.Copy(sourcePath, dest);
        return Path.GetRelativePath(AppDbContext.FilesFolder, dest);
    }

    // Backwards-compatible overload for the Estimate attachments added in the Core Documents round.
    public static string CopyIntoStorage(int documentId, string sourcePath)
        => CopyIntoStorage("estimates", documentId, sourcePath);

    public static string FullPath(string relativePath) => Path.Combine(AppDbContext.FilesFolder, relativePath);

    /// <summary>True when a stored path really points inside the files folder and does not escape via
    /// traversal or NTFS symlinks/junctions.</summary>
    public static bool IsInsideStorage(string relativePath)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(relativePath)) return false;
            var root = Path.GetFullPath(AppDbContext.FilesFolder).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            var full = Path.GetFullPath(FullPath(relativePath));
            var cmp = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
            if (!full.StartsWith(root, cmp)) return false;
            if (File.Exists(full) && (new FileInfo(full).Attributes & FileAttributes.ReparsePoint) != 0)
            {
                var target = new FileInfo(full).ResolveLinkTarget(returnFinalTarget: true);
                if (target == null || !Path.GetFullPath(target.FullName).StartsWith(root, cmp)) return false;
            }
            var dir = Path.GetDirectoryName(full);
            while (!string.IsNullOrEmpty(dir) && dir.Length >= root.TrimEnd(Path.DirectorySeparatorChar).Length)
            {
                if (Directory.Exists(dir) && (new DirectoryInfo(dir).Attributes & FileAttributes.ReparsePoint) != 0)
                    return false;
                var parent = Path.GetDirectoryName(dir);
                if (parent == dir) break;
                dir = parent;
            }
            return true;
        }
        catch { return false; }
    }

    /// <summary>Deletes a stored attachment. Paths that lead outside the files folder are ignored.</summary>
    public static void Delete(string relativePath)
    {
        if (string.IsNullOrWhiteSpace(relativePath) || !IsInsideStorage(relativePath)) return;
        var full = FullPath(relativePath);
        if (File.Exists(full)) File.Delete(full);
    }
}
