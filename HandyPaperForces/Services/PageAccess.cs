using System;
using System.Collections.Generic;
using System.Linq;
using HandyPaperForces.Data;
using HandyPaperForces.Models;

namespace HandyPaperForces.Services;

/// <summary>
/// Which pages a role may open. Every page has a key; a role lists the keys it may open. Admin opens
/// everything (and is the only role that can manage users, roles and backups). The dashboard is always open.
/// </summary>
public static class PageAccess
{
    public record Page(string Key, string Title, string Section);

    /// <summary>Every page a role can be given, by sidebar section, in sidebar order.</summary>
    public static readonly Page[] All =
    {
        new("clients", "Clients", "Sales & Clients"),
        new("estimates", "Estimates", "Sales & Clients"),
        new("invoices", "Invoices", "Sales & Clients"),
        new("documents", "Documents (all folders)", "Sales & Clients"),
        new("recurring", "Recurring invoices", "Sales & Clients"),
        new("rfqs", "RFQs", "Sales & Clients"),
        new("rfis", "RFIs", "Sales & Clients"),
        new("projects", "Projects", "Projects & Work"),
        new("schedule", "Schedule (all projects)", "Projects & Work"),
        new("workorders", "Work Orders", "Projects & Work"),
        new("calendar", "Calendar", "Projects & Work"),
        new("vendors", "Vendors", "Purchasing & Inventory"),
        new("purchaseorders", "Purchase Orders", "Purchasing & Inventory"),
        new("parts", "Parts", "Purchasing & Inventory"),
        new("houseparts", "House Parts", "Purchasing & Inventory"),
        new("stock", "Inventory", "Purchasing & Inventory"),
        new("reservations", "Reservations", "Purchasing & Inventory"),
        new("components", "Components", "Manufacturing"),
        new("assemblies", "Assemblies", "Manufacturing"),
        new("systemtypes", "System Types", "Manufacturing"),
        new("timeestimates", "Time Estimates", "Manufacturing"),
        new("financeoverview", "Overview", "Financial"),
        new("expenses", "Expenses", "Financial"),
        new("araging", "AR Aging", "Financial"),
        new("payrollruns", "Payroll Runs", "Financial"),
        new("mileage", "Mileage", "Financial"),
        new("jobprofit", "Job Profit", "Financial"),
        new("reports", "Reports", "Financial"),
        new("accountantreport", "Accountant Report", "Financial"),
        new("report1099", "1099 Report", "Financial"),
        new("employees", "Employees", "Team"),
        new("timeclock", "Time Clock", "Team"),
        new("clockedin", "Who's clocked in (list on the Team page)", "Team"),
        new("settings", "Settings (company, rates, shop hours, theme)", "Settings"),
        new("search", "Search (finds records on every page)", "Other"),
    };

    /// <summary>Sidebar section key -> its pages.</summary>
    public static readonly Dictionary<string, string[]> SectionPages = new()
    {
        ["sales"] = new[] { "clients", "estimates", "invoices", "documents", "recurring", "rfqs", "rfis" },
        ["jobs"] = new[] { "projects", "schedule", "workorders", "calendar" },
        ["purchasing"] = new[] { "vendors", "purchaseorders", "parts", "houseparts", "stock", "reservations" },
        ["manufacturing"] = new[] { "components", "assemblies", "systemtypes", "timeestimates" },
        ["financial"] = new[] { "financeoverview", "expenses", "araging", "payrollruns", "mileage", "jobprofit", "reports", "accountantreport", "report1099" },
        ["team"] = new[] { "employees", "timeclock" },
        ["settings"] = new[] { "settings" },
    };

    /// <summary>Pages only Admin may open, whatever a role says.</summary>
    public static readonly HashSet<string> AdminOnly = new() { "users", "roles", "datasettings" };

    public const string AdminRole = "Admin";
    public const string StandardRole = "Standard";

    private static (string Role, HashSet<string> Pages, DateTime LoadedAt)? _cache;
    private static DateTime _lastUserCheck = DateTime.MinValue;
    private static readonly TimeSpan CacheTtl = TimeSpan.FromSeconds(30);

    /// <summary>Forget the cached pages (after roles change or someone signs in).</summary>
    public static void Reset() { _cache = null; _lastUserCheck = DateTime.MinValue; }

    private static void RefreshCurrentUserIfStale()
    {
        var me = CurrentSession.CurrentUser;
        if (me == null || (DateTime.UtcNow - _lastUserCheck) < CacheTtl) return;
        try
        {
            using var db = new AppDbContext();
            var row = db.Users.Where(u => u.Id == me.Id).Select(u => new { u.Role, u.Active }).FirstOrDefault();
            _lastUserCheck = DateTime.UtcNow;
            if (row == null || !row.Active)
            {
                me.Active = false;
                me.Role = "";
                _cache = null;
            }
            else if (row.Role != me.Role)
            {
                me.Role = row.Role;
                _cache = null;
            }
        }
        catch (Exception ex)
        {
            ErrorLog.Append(AppDbContext.DataFolder, "PageAccess.RefreshCurrentUserIfStale: " + ex.Message);
        }
    }

    private static HashSet<string> PagesFor(string role)
    {
        if (_cache is { } c && c.Role == role && (DateTime.UtcNow - c.LoadedAt) < CacheTtl) return c.Pages;
        try
        {
            using var db = new AppDbContext();
            var r = db.AppRoles.FirstOrDefault(x => x.Name == role);
            var pages = r == null
                ? (role == StandardRole ? All.Select(p => p.Key).Where(k => k != "clockedin").ToHashSet(StringComparer.OrdinalIgnoreCase) : new HashSet<string>(StringComparer.OrdinalIgnoreCase))
                : Split(r.Pages);
            _cache = (role, pages, DateTime.UtcNow);
            return pages;
        }
        catch (Exception ex)
        {
            ErrorLog.Append(AppDbContext.DataFolder, $"PageAccess.PagesFor({role}): {ex.Message}");
            // Never permanently cache an empty set on a transient DB busy error; reuse last good cache if available.
            return _cache is { } prev && prev.Role == role ? prev.Pages : new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        }
    }

    public static HashSet<string> Split(string pages)
        => (pages ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToHashSet(StringComparer.OrdinalIgnoreCase);

    /// <summary>May the signed-in person open this page?</summary>
    public static bool CanOpen(string? key)
    {
        RefreshCurrentUserIfStale();
        if (CurrentSession.CurrentUser is { Active: false }) return false;
        if (string.IsNullOrEmpty(key) || key == "dashboard") return true;
        if (CurrentSession.IsAdmin) return true;
        if (AdminOnly.Contains(key)) return false;
        var role = CurrentSession.CurrentUser?.Role ?? "";
        if (role == "") return false;
        return PagesFor(role).Contains(key);
    }

    /// <summary>Checks access and shows a consistent message if denied.</summary>
    public static bool Require(string key, bool quiet = false)
    {
        if (CanOpen(key)) return true;
        if (!quiet)
        {
            try
            {
                System.Windows.MessageBox.Show("Your role doesn't include this area. An Admin can add it under Team > Roles.",
                    "No access", System.Windows.MessageBoxButton.OK, System.Windows.MessageBoxImage.Information);
            }
            catch { }
        }
        return false;
    }

    /// <summary>Does the signed-in person have at least one page in this sidebar section?</summary>
    public static bool CanSeeSection(string section)
        => CurrentSession.IsAdmin || (SectionPages.TryGetValue(section, out var keys) && keys.Any(CanOpen));

    /// <summary>Role names for the user editor, Admin first.</summary>
    public static List<string> RoleNames()
    {
        try
        {
            using var db = new AppDbContext();
            var names = db.AppRoles.Select(r => r.Name).ToList();
            if (!names.Contains(AdminRole)) names.Add(AdminRole);
            if (!names.Contains(StandardRole)) names.Add(StandardRole);
            return names.OrderBy(n => n == AdminRole ? 0 : 1).ThenBy(n => n).ToList();
        }
        catch { return new List<string> { AdminRole, StandardRole }; }
    }
}
