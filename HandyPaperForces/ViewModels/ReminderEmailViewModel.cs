namespace HandyPaperForces.ViewModels;

public class ReminderEmailViewModel : ViewModelBase
{
    private string _toAddress = "";
    public string ToAddress { get => _toAddress; set => Set(ref _toAddress, value); }

    private string _subject = "";
    public string Subject { get => _subject; set => Set(ref _subject, value); }

    private string _body = "";
    public string Body { get => _body; set => Set(ref _body, value); }

    public ReminderEmailViewModel(AROverdueRow row)
    {
        ToAddress = row.CustomerEmail;
        Subject = $"Payment reminder - Invoice {row.Number}";

        string dueText = row.Due.HasValue ? row.Due.Value.ToString("MM/dd/yyyy") : "on receipt";
        string overdueText = row.DaysOverdue > 0 ? $" It is now {row.DaysOverdue} day(s) past due." : "";

        string companyName = "Mettle Shop Manager";
        try
        {
            using var db = new HandyPaperForces.Data.AppDbContext();
            var n = db.Companies.Find(1)?.Name;
            if (!string.IsNullOrWhiteSpace(n)) companyName = n.Trim();
        }
        catch { }

        Body =
$@"Hi {row.CustomerName},

This is a friendly reminder that Invoice {row.Number} for {row.Balance:C} was due {dueText}.{overdueText}

Please let us know if you have any questions, or if a payment is already on its way.

Thank you,
{companyName}";
    }
}
