using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Windows;
using HandyPaperForces.Data;
using HandyPaperForces.Models;
using HandyPaperForces.Services;
using HandyPaperForces.Views;
using Microsoft.EntityFrameworkCore;

namespace HandyPaperForces.ViewModels;

public class TimeLogRow
{
    public TimeClockEntry Entry { get; init; } = null!;
    public DateTime Date => Entry.ClockIn.Date;
    public string Employee => Entry.Employee?.Name ?? "Removed employee";
    public string Job { get; init; } = "";
    public string HoursText => Entry.IsOpen ? $"Clocked in {Entry.ClockIn:t}" : Entry.Hours.ToString("0.00");
    public decimal Cost { get; init; }
    public string Note => Entry.Notes;
}

public class JobHoursRow
{
    public string Job { get; init; } = "";
    public string Project { get; init; } = "";
    public int People { get; init; }
    public decimal Hours { get; init; }
    public decimal Cost { get; init; }
}

/// <summary>The old app's Time Clock: clock in against a job, add hours by hand, hours by job, last 7 days.</summary>
public class TimeClockViewModel : ViewModelBase
{
    public bool CanManageAllEmployees => CurrentSession.IsAdmin || PageAccess.CanOpen("employees") || PageAccess.CanOpen("payrollruns");
    public bool CanViewCosts => CurrentSession.IsAdmin || PageAccess.CanOpen("payrollruns");
    private int? ScopedEmployeeId => CanManageAllEmployees ? null : CurrentSession.CurrentUser?.EmployeeId;

    private HashSet<int> _openEmployeeIds = new();

    public ObservableCollection<Employee> Employees { get; } = new();
    private Employee? _selectedEmployee;
    public Employee? SelectedEmployee
    {
        get => _selectedEmployee;
        set
        {
            if (Set(ref _selectedEmployee, value))
            {
                OnPropertyChanged(nameof(SelectedEmployeeStatus));
                ClockInCommand?.RaiseCanExecuteChanged();
                ClockOutCommand?.RaiseCanExecuteChanged();
                AddManualCommand?.RaiseCanExecuteChanged();
            }
        }
    }

    public ObservableCollection<JobOption> Jobs { get; } = new();
    private JobOption? _selectedJob;
    public JobOption? SelectedJob { get => _selectedJob; set => Set(ref _selectedJob, value); }

    private DateTime _manualDate = DateTime.Today;
    public DateTime ManualDate { get => _manualDate; set => Set(ref _manualDate, value); }
    private string _manualHours = "";
    public string ManualHours { get => _manualHours; set => Set(ref _manualHours, value); }

    private bool IsSelectedEmployeeClockedIn => SelectedEmployee != null && _openEmployeeIds.Contains(SelectedEmployee.Id);

    public string SelectedEmployeeStatus
        => SelectedEmployee == null ? "" : (IsSelectedEmployeeClockedIn ? "Currently clocked in" : "Currently clocked out");

    public ObservableCollection<TimeLogRow> Entries { get; } = new();
    public ObservableCollection<JobHoursRow> HoursByJob { get; } = new();
    public List<(string Label, decimal Value)> LastSevenDays { get; private set; } = new();
    public event Action? Reloaded;
    public string HoursByJobTitle => $"Hours by work order / project · {DateTime.Today.Year}";

    private TimeLogRow? _selected;
    public TimeLogRow? Selected { get => _selected; set => Set(ref _selected, value); }

    public RelayCommand ClockInCommand { get; }
    public RelayCommand ClockOutCommand { get; }
    public RelayCommand AddManualCommand { get; }
    public RelayCommand ClockOutSelectedCommand { get; }
    public RelayCommand EditCommand { get; }
    public RelayCommand DeleteCommand { get; }

    public TimeClockViewModel()
    {
        ClockInCommand = new RelayCommand(ClockIn, () => SelectedEmployee != null && !IsSelectedEmployeeClockedIn);
        ClockOutCommand = new RelayCommand(ClockOut, () => SelectedEmployee != null && IsSelectedEmployeeClockedIn);
        AddManualCommand = new RelayCommand(AddManual, () => SelectedEmployee != null);
        ClockOutSelectedCommand = new RelayCommand(() =>
        {
            if (Selected == null || !Selected.Entry.IsOpen) return;
            if (ScopedEmployeeId is int selfId && Selected.Entry.EmployeeId != selfId) return;
            using var db = new AppDbContext();
            var t = db.TimeClockEntries.Find(Selected.Entry.Id);
            if (t != null) { t.ClockOut = DateTime.Now; db.SaveChanges(); }
            Reload();
        }, () => Selected?.Entry.IsOpen == true && (ScopedEmployeeId == null || Selected?.Entry.EmployeeId == ScopedEmployeeId));
        EditCommand = new RelayCommand(Edit, () => Selected != null && (ScopedEmployeeId == null || Selected?.Entry.EmployeeId == ScopedEmployeeId));
        DeleteCommand = new RelayCommand(Delete, () => Selected != null && (ScopedEmployeeId == null || Selected?.Entry.EmployeeId == ScopedEmployeeId));
        Reload();
    }

    public void Reload()
    {
        var keepEmp = SelectedEmployee?.Id;
        var scopedEmpId = ScopedEmployeeId;
        Employees.Clear(); Entries.Clear(); HoursByJob.Clear(); Jobs.Clear();
        using var db = new AppDbContext();
        var empQuery = db.Employees.Where(e => e.Active);
        if (scopedEmpId is int onlyEmp) empQuery = empQuery.Where(e => e.Id == onlyEmp);
        foreach (var e in empQuery.OrderBy(e => e.Name).ToList()) Employees.Add(e);
        _selectedEmployee = Employees.FirstOrDefault(e => e.Id == keepEmp) ?? Employees.FirstOrDefault();
        OnPropertyChanged(nameof(SelectedEmployee));
        foreach (var j in JobOption.Load(db)) Jobs.Add(j);
        _selectedJob ??= Jobs.FirstOrDefault();
        if (_selectedJob != null) _selectedJob = Jobs.FirstOrDefault(j => j.WorkOrderId == _selectedJob.WorkOrderId && j.ProjectId == _selectedJob.ProjectId) ?? Jobs.First();
        OnPropertyChanged(nameof(SelectedJob));

        var allQuery = db.TimeClockEntries.Include(t => t.Employee).Include(t => t.Project)
            .Include(t => t.WorkOrder).ThenInclude(w => w!.Client).Include(t => t.WorkOrder).ThenInclude(w => w!.Project).AsQueryable();
        if (scopedEmpId is int onlyEmp2) allQuery = allQuery.Where(t => t.EmployeeId == onlyEmp2);
        var all = allQuery.ToList();
        _openEmployeeIds = all.Where(t => t.ClockOut == null && t.ManualHours == null).Select(t => t.EmployeeId).ToHashSet();

        var showCost = CanViewCosts;
        var rates = showCost ? LaborCostService.BuildRates(all, db.WorkOrders.ToList(), db.Companies.Find(1) ?? new Company()) : new Dictionary<int, decimal>();
        decimal Rate(TimeClockEntry t) => showCost && rates.TryGetValue(t.Id, out var r) ? r : 0;

        foreach (var t in all.OrderByDescending(t => t.ClockIn).Take(300))
            Entries.Add(new TimeLogRow { Entry = t, Job = LaborCostService.JobLabel(t), Cost = showCost ? Math.Round(t.Hours * Rate(t), 2, System.MidpointRounding.AwayFromZero) : 0m });

        var year = DateTime.Today.Year;
        foreach (var g in all.Where(t => t.Hours > 0 && t.ClockIn.Year == year).GroupBy(t => LaborCostService.JobLabel(t))
                     .OrderByDescending(g => g.Sum(t => t.Hours)))
            HoursByJob.Add(new JobHoursRow
            {
                Job = g.Key,
                Project = g.Select(t => t.Project?.Name ?? t.WorkOrder?.Project?.Name).FirstOrDefault(n => n != null) ?? "—",
                People = g.Select(t => t.EmployeeId).Distinct().Count(),
                Hours = Math.Round(g.Sum(t => t.Hours), 2, System.MidpointRounding.AwayFromZero),
                Cost = showCost ? Math.Round(g.Sum(t => t.Hours * Rate(t)), 2, System.MidpointRounding.AwayFromZero) : 0m,
            });

        var since = DateTime.Today.AddDays(-6);
        LastSevenDays = all.Where(t => t.Hours > 0 && t.ClockIn.Date >= since)
            .GroupBy(t => t.Employee?.Name ?? "Removed employee")
            .Select(g => (g.Key, Math.Round(g.Sum(t => t.Hours), 2, System.MidpointRounding.AwayFromZero))).OrderByDescending(x => x.Item2).ToList();

        OnPropertyChanged(nameof(SelectedEmployeeStatus));
        ClockInCommand.RaiseCanExecuteChanged();
        ClockOutCommand.RaiseCanExecuteChanged();
        AddManualCommand.RaiseCanExecuteChanged();
        Reloaded?.Invoke();
    }

    private void ClockIn()
    {
        if (SelectedEmployee == null) return;
        using var db = new AppDbContext();
        if (db.TimeClockEntries.Any(t => t.EmployeeId == SelectedEmployee.Id && t.ClockOut == null && t.ManualHours == null))
        {
            MessageBox.Show($"{SelectedEmployee.Name} is already clocked in. Clock out first.", "Already clocked in",
                MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        db.TimeClockEntries.Add(new TimeClockEntry
        {
            EmployeeId = SelectedEmployee.Id, ClockIn = DateTime.Now,
            WorkOrderId = SelectedJob?.WorkOrderId, ProjectId = SelectedJob?.ProjectId,
        });
        db.SaveChanges();
        Reload();
    }

    private void ClockOut()
    {
        if (SelectedEmployee == null) return;
        using var db = new AppDbContext();
        var open = db.TimeClockEntries
            .Where(t => t.EmployeeId == SelectedEmployee.Id && t.ClockOut == null && t.ManualHours == null)
            .OrderByDescending(t => t.ClockIn).FirstOrDefault();
        if (open == null) return;
        open.ClockOut = DateTime.Now;
        db.SaveChanges();
        Reload();
    }

    private void AddManual()
    {
        if (SelectedEmployee == null || !decimal.TryParse(ManualHours, out var h) || h <= 0)
        {
            MessageBox.Show("Pick an employee and enter the hours.", "Add hours", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        if (ScopedEmployeeId is int selfId && SelectedEmployee.Id != selfId) return;
        using var db = new AppDbContext();
        var start = ManualDate.Date.AddHours(8);
        var problems = TimeClockCheck.Problems(db, SelectedEmployee.Id, start, start.AddHours((double)h), h);
        if (problems.Count > 0 && MessageBox.Show(string.Join("\n\n", problems) + "\n\nSave anyway?", "Check time entry",
                MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes)
            return;
        db.TimeClockEntries.Add(new TimeClockEntry
        {
            EmployeeId = SelectedEmployee.Id, ClockIn = start, ClockOut = start,
            ManualHours = h, WorkOrderId = SelectedJob?.WorkOrderId, ProjectId = SelectedJob?.ProjectId,
        });
        db.SaveChanges();
        ManualHours = "";
        Reload();
    }

    private void Edit()
    {
        if (Selected == null) return;
        if (ScopedEmployeeId is int selfId && Selected.Entry.EmployeeId != selfId) return;
        var win = new TimeClockEntryEditWindow(Selected.Entry.Id) { Owner = Application.Current?.MainWindow };
        if (win.ShowDialog() == true) Reload();
    }

    private void Delete()
    {
        if (Selected == null) return;
        if (ScopedEmployeeId is int selfId && Selected.Entry.EmployeeId != selfId) return;
        if (MessageBox.Show("Delete this time entry?", "Delete entry", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return;
        using var db = new AppDbContext();
        var entity = db.TimeClockEntries.Find(Selected.Entry.Id);
        if (entity != null) { db.TimeClockEntries.Remove(entity); db.SaveChanges(); }
        Reload();
    }
}
