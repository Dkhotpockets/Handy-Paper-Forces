using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace HandyPaperForces.Data;

/// <summary>
/// Start-up checks on the database file: SQLite's own integrity and foreign-key checks, duplicate
/// record numbers, and the "one number per record" indexes (added only when the data has no
/// duplicates, so an older database with a duplicate still opens -- the duplicate is reported).
/// </summary>
public static class DatabaseHealth
{
    private static readonly (string Index, string Table, string Columns, string Label)[] NumberIndexes =
    {
        ("UX_Documents_Type_Number", "Documents", "\"Type\", \"Number\"", "invoice/estimate"),
        ("UX_WorkOrders_Number", "WorkOrders", "\"Number\"", "work order"),
        ("UX_Projects_Number", "Projects", "\"Number\"", "project"),
        ("UX_PurchaseOrders_Number", "PurchaseOrders", "\"Number\"", "purchase order"),
        ("UX_Rfqs_Number", "Rfqs", "\"Number\"", "RFQ"),
        ("UX_Rfis_Number", "Rfis", "\"Number\"", "RFI"),
    };

    /// <summary>True when a path lives on a UNC share or mapped network drive (where SQLite WAL is unsafe).</summary>
    public static bool IsNetworkPath(string path)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(path)) return false;
            var full = System.IO.Path.GetFullPath(path);
            if (full.StartsWith(@"\\", StringComparison.Ordinal)) return true;
            var root = System.IO.Path.GetPathRoot(full);
            if (!string.IsNullOrEmpty(root) && OperatingSystem.IsWindows())
                return new System.IO.DriveInfo(root).DriveType == System.IO.DriveType.Network;
        }
        catch { }
        return false;
    }

    /// <summary>
    /// Puts the database in rollback-journal mode (SQLite's default) instead of WAL. WAL needs shared
    /// memory between the programs using the file, which a network share can't provide, so two PCs
    /// could damage it. Returns true when confirmed not in WAL mode (or DB does not exist yet).
    /// </summary>
    public static bool UseRollbackJournal(string dbPath)
    {
        if (!System.IO.File.Exists(dbPath)) return true;
        try
        {
            SqliteConnection.ClearAllPools();
            using var conn = new SqliteConnection($"Data Source={dbPath};Pooling=False;Default Timeout=5");
            conn.Open();
            using var c = conn.CreateCommand();
            c.CommandText = "PRAGMA journal_mode;";
            var mode = Convert.ToString(c.ExecuteScalar()) ?? "";
            if (string.Equals(mode, "wal", StringComparison.OrdinalIgnoreCase))
            {
                c.CommandText = "PRAGMA journal_mode = DELETE;";
                mode = Convert.ToString(c.ExecuteScalar()) ?? "";
            }
            return !string.Equals(mode, "wal", StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex)
        {
            Services.ErrorLog.Append(System.IO.Path.GetDirectoryName(dbPath) ?? AppDbContext.DataFolder, "UseRollbackJournal: " + ex.Message);
            return false;
        }
    }

    /// <summary>
    /// EF Core 9/10 creates an __EFMigrationsLock row during Database.Migrate(). If the app crashes
    /// or loses power mid-migration, that lock row stays behind and stalls all future startups forever.
    /// Clears a stale lock row when no other PC is active and the lock is older than <paramref name="staleAfter"/>.
    /// Returns true if a stale lock was cleared.
    /// </summary>
    public static bool ClearStaleMigrationLock(string dbPath, TimeSpan? staleAfter = null, bool otherPcsActive = false)
    {
        if (otherPcsActive || !System.IO.File.Exists(dbPath)) return false;
        var threshold = staleAfter ?? TimeSpan.FromMinutes(2);
        try
        {
            using var conn = new SqliteConnection($"Data Source={dbPath};Pooling=False;Default Timeout=5");
            conn.Open();
            using var check = conn.CreateCommand();
            check.CommandText = "SELECT name FROM sqlite_master WHERE type='table' AND name='__EFMigrationsLock'";
            if (check.ExecuteScalar() == null) return false;

            using var read = conn.CreateCommand();
            read.CommandText = "SELECT \"Timestamp\" FROM \"__EFMigrationsLock\" WHERE \"Id\" = 1";
            var tsObj = read.ExecuteScalar();
            if (tsObj == null || tsObj == DBNull.Value) return false;

            var tsText = Convert.ToString(tsObj) ?? "";
            bool isStale = true;
            if (DateTimeOffset.TryParse(tsText, System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.AssumeUniversal, out var lockedAt))
            {
                isStale = (DateTimeOffset.UtcNow - lockedAt) >= threshold;
            }
            if (!isStale) return false;

            using var del = conn.CreateCommand();
            del.CommandText = "DELETE FROM \"__EFMigrationsLock\" WHERE \"Id\" = 1";
            var cleared = del.ExecuteNonQuery() > 0;
            if (cleared)
                Services.ErrorLog.Append(System.IO.Path.GetDirectoryName(dbPath) ?? AppDbContext.DataFolder,
                    $"Cleared stale __EFMigrationsLock row from {tsText}.");
            return cleared;
        }
        catch (Exception ex)
        {
            Services.ErrorLog.Append(System.IO.Path.GetDirectoryName(dbPath) ?? AppDbContext.DataFolder, "ClearStaleMigrationLock: " + ex.Message);
            return false;
        }
    }

    /// <summary>True if the SQLite database has legacy app tables (Clients/Documents) without __EFMigrationsHistory.</summary>
    public static bool IsLegacyUnmigratedDatabase(string dbPath)
    {
        if (!System.IO.File.Exists(dbPath) || new System.IO.FileInfo(dbPath).Length == 0) return false;
        try
        {
            using var conn = new SqliteConnection($"Data Source={dbPath};Pooling=False;Default Timeout=5");
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT name FROM sqlite_master WHERE type='table'";
            var tables = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            using (var r = cmd.ExecuteReader())
                while (r.Read()) tables.Add(r.GetString(0));
            return !tables.Contains("__EFMigrationsHistory") && (tables.Contains("Clients") || tables.Contains("Documents"));
        }
        catch { return false; }
    }

    /// <summary>Migrations this database has that this copy of the program doesn't know about
    /// (another PC sharing the data folder runs a newer version).</summary>
    public static List<string> UnknownMigrations(AppDbContext db)
    {
        try
        {
            var known = db.Database.GetMigrations().ToHashSet();
            return db.Database.GetAppliedMigrations().Where(m => !known.Contains(m)).ToList();
        }
        catch { return new List<string>(); }
    }

    /// <summary>Runs every check and returns a plain-English list of problems (empty = healthy).</summary>
    public static List<string> Check(string? dbPath = null)
    {
        var problems = new List<string>();
        using var conn = new SqliteConnection($"Data Source={dbPath ?? AppDbContext.DbPath};Default Timeout=30");
        conn.Open();

        string Scalar(string sql) { using var c = conn.CreateCommand(); c.CommandText = sql; return Convert.ToString(c.ExecuteScalar()) ?? ""; }
        List<string[]> Rows(string sql)
        {
            var list = new List<string[]>();
            using var c = conn.CreateCommand(); c.CommandText = sql;
            using var r = c.ExecuteReader();
            while (r.Read())
            {
                var row = new string[r.FieldCount];
                for (int i = 0; i < r.FieldCount; i++) row[i] = r.IsDBNull(i) ? "" : Convert.ToString(r.GetValue(i)) ?? "";
                list.Add(row);
            }
            return list;
        }

        // Rollback journal (not WAL): WAL doesn't work on network shares, which this data may live on.
        try { if (!string.Equals(Scalar("PRAGMA journal_mode;"), "delete", StringComparison.OrdinalIgnoreCase)) Scalar("PRAGMA journal_mode = DELETE;"); }
        catch { }

        try
        {
            var qc = Rows("PRAGMA quick_check(20);").Select(r => r[0]).ToList();
            if (!(qc.Count == 1 && qc[0] == "ok"))
                problems.Add("The database file is damaged: " + string.Join("; ", qc.Take(5)) + ". Restore the newest good backup (Settings > Data & backups).");
        }
        catch (Exception ex) { problems.Add("The database integrity check couldn't run: " + ex.Message); }

        try
        {
            var fk = Rows("PRAGMA foreign_key_check;");
            if (fk.Count > 0)
            {
                var byTable = fk.GroupBy(r => r[0]).Select(g => $"{g.Key} ({g.Count()})");
                problems.Add("Some records point to records that no longer exist: " + string.Join(", ", byTable) + ".");
            }
        }
        catch (Exception ex) { problems.Add("Foreign-key check could not run: " + ex.Message); }

        foreach (var (index, table, cols, label) in NumberIndexes)
        {
            try
            {
                var dups = Rows($"SELECT {cols}, COUNT(*) FROM \"{table}\" GROUP BY {cols} HAVING COUNT(*) > 1 LIMIT 10;");
                if (dups.Count > 0)
                {
                    var nums = dups.Select(d => d[d.Length - 2]).Distinct();
                    problems.Add($"More than one {label} has the same number: {string.Join(", ", nums)}. Open them and give one a new number.");
                    continue;
                }
                Scalar($"CREATE UNIQUE INDEX IF NOT EXISTS \"{index}\" ON \"{table}\" ({cols});");
            }
            catch (Exception ex) { Services.ErrorLog.Append(System.IO.Path.GetDirectoryName(dbPath ?? AppDbContext.DbPath) ?? AppDbContext.DataFolder, $"Index check {index}: {ex.Message}"); }
        }
        return problems;
    }
}
