using System;
using System.Collections.ObjectModel;
using System.Linq;
using HandyPaperForces.Data;
using HandyPaperForces.Models;
using Microsoft.EntityFrameworkCore;

namespace HandyPaperForces.ViewModels;

public class PayrollRunEditViewModel : ViewModelBase
{
    private int? _id;
    public bool IsSaved => _id != null;

    private DateTime _periodStart = DateTime.Today.AddDays(-13);
    public DateTime PeriodStart { get => _periodStart; set => Set(ref _periodStart, value); }

    private DateTime _periodEnd = DateTime.Today;
    public DateTime PeriodEnd { get => _periodEnd; set => Set(ref _periodEnd, value); }

    private DateTime _runDate = DateTime.Today;
    public DateTime RunDate { get => _runDate; set => Set(ref _runDate, value); }

    public string[] StatusOptions { get; } = { "Draft", "Finalized" };

    private string _status = "Draft";
    public string Status
    {
        get => _status;
        set { if (Set(ref _status, value)) { OnPropertyChanged(nameof(IsFinalized)); OnPropertyChanged(nameof(IsEditable)); } }
    }

    /// <summary>A finalized run is locked: nothing in it can change until an Admin reopens it (which is logged).</summary>
    public bool IsFinalized => Status == "Finalized";
    public bool IsEditable => !IsFinalized;
    public RelayCommand ReopenCommand { get; }

    private string _notes = "";
    public string Notes { get => _notes; set => Set(ref _notes, value); }

    public ObservableCollection<PayrollRunItemEditViewModel> Items { get; } = new();
    public decimal TotalGrossPay => Items.Sum(i => i.GrossPay);
    public decimal TotalNetPay => Items.Sum(i => i.NetPay);
    public string TotalsText => $"Gross {TotalGrossPay:C} · withheld {Items.Sum(i => i.Withheld):C} · net {TotalNetPay:C}";

    public RelayCommand GenerateCommand { get; }
    public RelayCommand FinalizeCommand { get; }

    public PayrollRunEditViewModel(int? id)
    {
        _id = id;
        RememberVersion<PayrollRun>(_id);

        using var db = new AppDbContext();
        if (id is int runId)
        {
            var run = db.PayrollRuns.Include(r => r.Items).First(r => r.Id == runId);
            PeriodStart = run.PeriodStart;
            PeriodEnd = run.PeriodEnd;
            RunDate = run.RunDate;
            Status = run.Status;
            Notes = run.Notes;

            foreach (var i in run.Items)
                Items.Add(new PayrollRunItemEditViewModel
                {
                    Id = i.Id,
                    EmployeeId = i.EmployeeId,
                    EmployeeName = i.EmployeeName,
                    HourlyRate = i.HourlyRate,
                    RegularHours = i.RegularHours,
                    OvertimeHours = i.OvertimeHours,
                    MileageReimbursement = i.MileageReimbursement,
                    FlatPay = i.FlatPay,
                    WithholdingPct = i.WithholdingPct
                });
        }

        GenerateCommand = new RelayCommand(GenerateFromTimeClock, () => Status == "Draft");
        FinalizeCommand = new RelayCommand(() =>
        {
            if (System.Windows.MessageBox.Show("Finalize this payroll run? After that it is locked; only an Admin can reopen it.", "Finalize",
                    System.Windows.MessageBoxButton.YesNo, System.Windows.MessageBoxImage.Question) != System.Windows.MessageBoxResult.Yes) return;
            Status = "Finalized";
            if (!Save(allowFinalized: true)) Status = "Draft";
        }, () => IsSaved && Status == "Draft");
        ReopenCommand = new RelayCommand(Reopen, () => IsSaved && IsFinalized);

        // Totals follow edits to rows loaded from a saved run too, not only freshly generated ones.
        foreach (var it in Items) it.PropertyChanged += (_, _) => { OnPropertyChanged(nameof(TotalGrossPay)); OnPropertyChanged(nameof(TotalsText)); };
        Items.CollectionChanged += (_, _) => { OnPropertyChanged(nameof(TotalGrossPay)); OnPropertyChanged(nameof(TotalsText)); };
    }

    /// <summary>Splits time entries into regular vs. overtime hours per 7-day workweek (FLSA: >40h per workweek, not per whole biweekly period).</summary>
    public static (decimal Regular, decimal Overtime) SplitWeeklyHours(System.Collections.Generic.IEnumerable<(DateTime Date, decimal Hours)> entries, DateTime periodStart)
    {
        decimal reg = 0m, ot = 0m;
        var origin = periodStart.Date;
        foreach (var week in entries.GroupBy(e => (int)Math.Floor((e.Date.Date - origin).TotalDays / 7.0)))
        {
            var weekHours = week.Sum(x => x.Hours);
            if (weekHours <= 0) continue;
            reg += Math.Min(weekHours, 40m);
            ot += Math.Max(weekHours - 40m, 0m);
        }
        return (Math.Round(reg, 2, MidpointRounding.AwayFromZero), Math.Round(ot, 2, MidpointRounding.AwayFromZero));
    }

    /// <summary>
    /// Pulls hours from the Time Clock and reimbursement from Mileage for every active employee
    /// within the period and (re)builds the line items, computing overtime per 7-day workweek.
    /// </summary>
    private void GenerateFromTimeClock()
    {
        using var db = new AppDbContext();
        var start = PeriodStart.Date;
        var end = PeriodEnd.Date;
        var overlap = db.PayrollRuns.Where(r => (_id == null || r.Id != _id) && r.PeriodStart <= end && r.PeriodEnd >= start).FirstOrDefault();
        if (overlap != null && System.Windows.MessageBox.Show(
                $"Another payroll run ({overlap.PeriodStart:d} - {overlap.PeriodEnd:d}, {overlap.Status}) overlaps these dates.\n\n" +
                "Generating again could pay the same hours or mileage twice. Continue anyway?",
                "Overlapping payroll run", System.Windows.MessageBoxButton.YesNo, System.Windows.MessageBoxImage.Warning, System.Windows.MessageBoxResult.No) != System.Windows.MessageBoxResult.Yes)
            return;

        var employees = db.Employees.Where(e => e.Active).OrderBy(e => e.Name).ToList();

        Items.Clear();
        foreach (var emp in employees)
        {
            var empEntries = db.TimeClockEntries
                .Where(t => t.EmployeeId == emp.Id && (t.ClockOut != null || t.ManualHours != null)
                            && t.ClockIn >= start && t.ClockIn < end.AddDays(1))
                .AsEnumerable()
                .Select(t => (t.ClockIn.Date, t.Hours))
                .ToList();
            var hours = empEntries.Sum(x => x.Hours);

            var mileage = db.MileageEntries
                .Where(m => m.EmployeeId == emp.Id && m.Date >= start && m.Date < end.AddDays(1))
                .AsEnumerable()
                .Sum(m => m.Reimbursement);

            var salaried = emp.PayType == "Salary" && emp.SalaryPerPeriod > 0;
            if (hours == 0 && mileage == 0 && !salaried) continue;

            var (regular, overtime) = SplitWeeklyHours(empEntries, start);

            var item = new PayrollRunItemEditViewModel
            {
                EmployeeId = emp.Id,
                EmployeeName = emp.Name,
                HourlyRate = salaried ? 0 : emp.HourlyRate,
                RegularHours = salaried ? 0 : regular,
                OvertimeHours = salaried ? 0 : overtime,
                FlatPay = salaried ? emp.SalaryPerPeriod : 0,
                MileageReimbursement = Math.Round(mileage, 2, MidpointRounding.AwayFromZero)
            };
            item.PropertyChanged += (_, _) => { OnPropertyChanged(nameof(TotalGrossPay)); OnPropertyChanged(nameof(TotalsText)); };
            Items.Add(item);
        }
        OnPropertyChanged(nameof(TotalGrossPay));
        OnPropertyChanged(nameof(TotalsText));
    }

    private void Reopen()
    {
        if (!Services.CurrentSession.RequireAdmin("reopen a finalized payroll run")) return;
        if (System.Windows.MessageBox.Show("Reopen this finalized payroll run for changes? This is written to the Activity log.", "Reopen payroll run",
                System.Windows.MessageBoxButton.YesNo, System.Windows.MessageBoxImage.Warning) != System.Windows.MessageBoxResult.Yes) return;
        using var db = new AppDbContext();
        var run = db.PayrollRuns.Find(_id);
        if (run == null) return;
        if (!VersionOk(db, run, "payroll run")) return;
        run.Status = "Draft";
        db.SaveChanges();
        VersionSaved(run);
        AppDbContext.LogActivity(AppDbContext.CurrentUserName, $"Reopened finalized payroll run {PeriodStart:d} - {PeriodEnd:d}");
        Status = "Draft";
        FinalizeCommand.RaiseCanExecuteChanged();
        ReopenCommand.RaiseCanExecuteChanged();
        GenerateCommand.RaiseCanExecuteChanged();
    }

    public bool Save() => Save(allowFinalized: false);

    private bool Save(bool allowFinalized)
    {
        // Saved as Finalized already? Then it's locked (the Finalize button itself is the one exception).
        if (_id != null && !allowFinalized)
        {
            using var chk = new AppDbContext();
            if (chk.PayrollRuns.Where(r => r.Id == _id).Select(r => r.Status).FirstOrDefault() == "Finalized")
            {
                System.Windows.MessageBox.Show("This payroll run is finalized, so it's locked. An Admin can reopen it to make changes.",
                    "Payroll run locked", System.Windows.MessageBoxButton.OK, System.Windows.MessageBoxImage.Information);
                return false;
            }
        }
        using var db = new AppDbContext();
        PayrollRun entity = _id is int id
            ? db.PayrollRuns.Include(r => r.Items).First(r => r.Id == id)
            : new PayrollRun();
        if (!VersionOk(db, entity, "payroll run")) return false;

        entity.PeriodStart = PeriodStart;
        entity.PeriodEnd = PeriodEnd;
        entity.RunDate = RunDate;
        entity.Status = Status;
        entity.Notes = Notes.Trim();

        entity.Items.Clear();
        foreach (var i in Items)
            entity.Items.Add(new PayrollRunItem
            {
                EmployeeId = i.EmployeeId,
                EmployeeName = i.EmployeeName,
                HourlyRate = i.HourlyRate,
                RegularHours = i.RegularHours,
                OvertimeHours = i.OvertimeHours,
                MileageReimbursement = i.MileageReimbursement,
                FlatPay = i.FlatPay,
                WithholdingPct = i.WithholdingPct
            });

        bool wasNew = _id == null;
        if (wasNew) db.PayrollRuns.Add(entity);
        db.SaveChanges(); VersionSaved(entity);
        if (wasNew) _id = entity.Id;

        GenerateCommand.RaiseCanExecuteChanged();
        FinalizeCommand.RaiseCanExecuteChanged();
        ReopenCommand.RaiseCanExecuteChanged();
        OnPropertyChanged(nameof(IsSaved));
        return true;
    }
}
