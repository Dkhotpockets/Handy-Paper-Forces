using System;
using System.Globalization;
using System.Linq;
using System.Text;

namespace HandyPaperForces.Services;

/// <summary>
/// Exports a year's accounting transactions (Invoices, Cash Payments, Expenses, and Finalized Payroll Runs)
/// in QuickBooks Desktop IIF (Intuit Interchange Format) so bookkeepers can import directly without re-keying.
/// </summary>
public static class QuickBooksExportService
{
    private static string Clean(string? s)
        => (s ?? "").Replace('\t', ' ').Replace('\r', ' ').Replace('\n', ' ').Trim();

    private static string Amt(decimal v)
        => Math.Round(v, 2, MidpointRounding.AwayFromZero).ToString("0.00", CultureInfo.InvariantCulture);

    public static string BuildIif(int year)
    {
        var f = FinanceData.Load();
        var sb = new StringBuilder();
        sb.AppendLine("!TRNS\tTRNSID\tTRNSTYPE\tDATE\tACCNT\tNAME\tAMOUNT\tDOCNUM\tMEMO");
        sb.AppendLine("!SPL\tSPLID\tTRNSTYPE\tDATE\tACCNT\tNAME\tAMOUNT\tDOCNUM\tMEMO");
        sb.AppendLine("!ENDTRNS");

        // 1. Invoices (non-void, non-draft)
        foreach (var inv in f.Invoices.Where(d => FinanceData.IsReceivable(d) && d.Date.Year == year).OrderBy(d => d.Date).ThenBy(d => d.Number))
        {
            var dt = inv.Date.ToString("MM/dd/yyyy", CultureInfo.InvariantCulture);
            var cust = Clean(string.IsNullOrWhiteSpace(inv.CustomerName) ? "Customer" : inv.CustomerName);
            var num = inv.Number.ToString(CultureInfo.InvariantCulture);
            var memo = Clean(inv.Job);
            sb.AppendLine($"TRNS\t\tINVOICE\t{dt}\tAccounts Receivable\t{cust}\t{Amt(inv.Total)}\t{num}\t{memo}");
            sb.AppendLine($"SPL\t\tINVOICE\t{dt}\tSales Income\t{cust}\t{Amt(-inv.Subtotal)}\t{num}\t{memo}");
            if (inv.Tax != 0)
                sb.AppendLine($"SPL\t\tINVOICE\t{dt}\tSales Tax Payable\t{cust}\t{Amt(-inv.Tax)}\t{num}\t{Clean(inv.TaxOption)}");
            sb.AppendLine("ENDTRNS");
        }

        // 2. Cash Payments Received (excluding internal Client Credit transfers)
        foreach (var inv in f.Invoices.Where(d => !FinanceData.IsVoidOrCancelled(d)))
        {
            var cust = Clean(string.IsNullOrWhiteSpace(inv.CustomerName) ? "Customer" : inv.CustomerName);
            foreach (var p in inv.Payments.Where(p => FinanceData.IsCashPayment(p) && p.Date.Year == year).OrderBy(p => p.Date))
            {
                var dt = p.Date.ToString("MM/dd/yyyy", CultureInfo.InvariantCulture);
                var memo = Clean($"Invoice #{inv.Number} {p.Method} {p.Reference}");
                sb.AppendLine($"TRNS\t\tPAYMENT\t{dt}\tUndeposited Funds\t{cust}\t{Amt(p.Amount)}\t{Clean(p.Reference)}\t{memo}");
                sb.AppendLine($"SPL\t\tPAYMENT\t{dt}\tAccounts Receivable\t{cust}\t{Amt(-p.Amount)}\t{Clean(p.Reference)}\t{memo}");
                sb.AppendLine("ENDTRNS");
            }
        }

        // 3. Business Expenses
        foreach (var e in f.Expenses.Where(e => e.Date.Year == year).OrderBy(e => e.Date))
        {
            var dt = e.Date.ToString("MM/dd/yyyy", CultureInfo.InvariantCulture);
            var vendor = Clean(string.IsNullOrWhiteSpace(e.VendorName) ? "Vendor" : e.VendorName);
            var cat = Clean(string.IsNullOrWhiteSpace(e.Category) ? "Other Expenses" : e.Category);
            var memo = Clean(e.Description);
            sb.AppendLine($"TRNS\t\tCHECK\t{dt}\tChecking\t{vendor}\t{Amt(-e.Amount)}\t{Clean(e.Reference)}\t{memo}");
            sb.AppendLine($"SPL\t\tCHECK\t{dt}\t{cat}\t{vendor}\t{Amt(e.Amount)}\t{Clean(e.Reference)}\t{memo}");
            sb.AppendLine("ENDTRNS");
        }

        // 4. Finalized Payroll Runs
        foreach (var r in f.PayrollRuns.Where(r => r.Status == "Finalized" && r.RunDate.Year == year).OrderBy(r => r.RunDate))
        {
            var gross = r.TotalGrossPay;
            var withheld = r.Items.Sum(i => i.Withheld);
            var net = gross - withheld;
            if (gross <= 0) continue;
            var dt = r.RunDate.ToString("MM/dd/yyyy", CultureInfo.InvariantCulture);
            var memo = Clean($"Payroll {r.PeriodStart:MM/dd/yyyy} - {r.PeriodEnd:MM/dd/yyyy}");
            sb.AppendLine($"TRNS\t\tGENERAL JOURNAL\t{dt}\tPayroll Expenses\t\t{Amt(gross)}\tPR-{r.Id}\t{memo}");
            if (withheld > 0)
                sb.AppendLine($"SPL\t\tGENERAL JOURNAL\t{dt}\tPayroll Liabilities\t\t{Amt(-withheld)}\tPR-{r.Id}\t{memo}");
            sb.AppendLine($"SPL\t\tGENERAL JOURNAL\t{dt}\tChecking\t\t{Amt(-net)}\tPR-{r.Id}\t{memo}");
            sb.AppendLine("ENDTRNS");
        }

        return sb.ToString();
    }
}
