using System.IO.Compression;
using HandyPaperForces.Data;
using HandyPaperForces.Models;
using HandyPaperForces.Services;
using HandyPaperForces.ViewModels;
using Microsoft.Data.Sqlite;
using Xunit;

namespace HandyPaperForces.Tests;

/// <summary>Phase 1 security, privacy, session, RBAC, archive, and crash-lock regression tests.</summary>
public class SecurityTests : TestDb
{
    [Fact]
    public void Remembered_session_uses_hashed_db_token_and_rejects_revoked_or_inactive_users()
    {
        var admin = AddUser("Owner");
        LoginViewModel.CreateRememberedSession(admin.Id);

        // Legacy plaintext remembered-user.txt must not be created.
        Assert.False(File.Exists(Path.Combine(Root, "remembered-user.txt")));

        // Valid session resumes cleanly.
        var resumed = LoginViewModel.TryResumeRememberedSession();
        Assert.NotNull(resumed);
        Assert.Equal(admin.Id, resumed!.Id);

        // Revoking invalidates the token immediately.
        LoginViewModel.RevokeCurrentRememberedSession();
        Assert.Null(LoginViewModel.TryResumeRememberedSession());

        // Deactivating a user blocks resuming even if a token file exists.
        LoginViewModel.CreateRememberedSession(admin.Id);
        using (var db = Db()) { db.Users.Find(admin.Id)!.Active = false; db.SaveChanges(); }
        Assert.Null(LoginViewModel.TryResumeRememberedSession());
    }

    [Fact]
    public void ChangePassword_requires_valid_current_password_and_revokes_sessions()
    {
        var admin = AddUser("Owner", password: "oldpassword1");
        LoginViewModel.CreateRememberedSession(admin.Id);

        Assert.Equal("Current password is incorrect.",
            LoginViewModel.ChangePassword(admin.Id, "wrongcurrent1", "newpassword1", "newpassword1"));

        Assert.Null(LoginViewModel.ChangePassword(admin.Id, "oldpassword1", "newpassword1", "newpassword1"));
        Assert.Null(LoginViewModel.TryResumeRememberedSession()); // prior sessions revoked
    }

    [Fact]
    public void Recovery_key_rotates_on_use_and_cannot_be_replayed()
    {
        AddUser("Owner");
        var key = RecoveryService.CreateKey();
        Assert.Null(RecoveryService.ResetPassword("Owner", key, "newpassword1", "newpassword1"));
        var replacement = RecoveryService.LastReplacementKey;
        Assert.False(string.IsNullOrEmpty(replacement));
        // Replaying the used key must fail immediately.
        Assert.Equal("That recovery key isn't right.",
            RecoveryService.ResetPassword("Owner", key, "anotherpass1", "anotherpass1"));
        // The replacement key works.
        Assert.Null(RecoveryService.ResetPassword("Owner", replacement!, "anotherpass1", "anotherpass1"));
    }

    [Fact]
    public void Password_length_cap_blocks_pbkdf2_dos()
    {
        var huge = new string('a', AuthService.MaxPasswordLength + 50);
        Assert.NotNull(AuthService.PasswordProblem(huge));
        var hash = AuthService.HashPassword("validpassword1");
        Assert.False(AuthService.VerifyPassword(huge, hash));
    }

    [Fact]
    public void CsvWriter_neutralizes_formula_injection_while_preserving_negative_numbers()
    {
        Assert.Equal("'=CMD|' /C calc'!A0", CsvWriter.Field("=CMD|' /C calc'!A0"));
        Assert.Equal("'+1+1", CsvWriter.Field("+1+1"));
        Assert.Equal("'-1+1", CsvWriter.Field("-1+1"));
        Assert.Equal("'@SUM(A1:A2)", CsvWriter.Field("@SUM(A1:A2)"));
        Assert.Equal("-123.45", CsvWriter.Field("-123.45")); // plain numeric literal kept intact
        Assert.Equal("\"a\rb\"", CsvWriter.Field("a\rb"));   // bare CR quoted
    }

    [Fact]
    public void UpdateService_BuildScript_rejects_batch_command_injection()
    {
        Assert.Throws<InvalidOperationException>(() =>
            UpdateService.BuildScript(123, @"C:\prev", @"C:\app&calc.exe", @"C:\src", @"C:\ok", @"C:\fail",
                "HandyPaperForces.exe", @"C:\app\HandyPaperForces.exe", @"start """" ""C:\app\HandyPaperForces.exe""", "1.0.0"));
        Assert.Throws<InvalidOperationException>(() =>
            UpdateService.BuildScript(123, @"C:\prev", @"C:\app", @"C:\src", @"C:\ok", @"C:\fail",
                "HandyPaperForces.exe", @"C:\app\HandyPaperForces.exe", @"start """" ""C:\app\HandyPaperForces.exe""", "1.0.0 & calc"));
    }

    [Fact]
    public void Restored_database_with_malicious_sqlite_trigger_is_rejected()
    {
        var evilDb = Path.Combine(Root, "evil.db");
        using (var c = new SqliteConnection($"Data Source={evilDb};Pooling=False"))
        {
            c.Open();
            using var cmd = c.CreateCommand();
            cmd.CommandText = "CREATE TABLE T(x INT); CREATE TRIGGER tr_evil AFTER INSERT ON T BEGIN SELECT 1; END;";
            cmd.ExecuteNonQuery();
        }
        Assert.Throws<InvalidOperationException>(() => DataMaintenanceService.ValidateRestoredDatabaseSchema(evilDb));
    }

    [Fact]
    public void DeleteDatabase_preserves_AppRoles_and_keeps_foreign_keys_enabled()
    {
        using (var db = Db())
        {
            db.AppRoles.Add(new AppRole { Name = "Estimator", Pages = "estimates,clients" });
            db.ShopDayExceptions.Add(new ShopDayException { Date = new DateTime(2026, 7, 4), Closed = true, Note = "July 4" });
            db.Clients.Add(new Client { Company = "To Delete" });
            db.SaveChanges();
        }
        DataMaintenanceService.DeleteDatabase();
        using (var db = Db())
        {
            Assert.Empty(db.Clients);
            Assert.Contains(db.AppRoles, r => r.Name == "Estimator");
            Assert.Contains(db.ShopDayExceptions, d => d.Note == "July 4");
        }
        Assert.Empty(DatabaseHealth.Check());
    }

    [Fact]
    public void RestoreFromTrash_rejects_non_trashable_model_types_like_User_or_AppRole()
    {
        int tid;
        using (var db = Db())
        {
            var t = new TrashItem { Kind = "User", KindLabel = "User", Label = "sneaky", Json = "{\"Id\":999,\"Username\":\"hack\",\"Role\":\"Admin\",\"Active\":true}" };
            db.Trash.Add(t); db.SaveChanges(); tid = t.Id;
        }
        var err = AppDbContext.RestoreFromTrash(tid);
        Assert.NotNull(err);
        using (var db = Db()) Assert.DoesNotContain(db.Users, u => u.Username == "hack");
    }

    [Fact]
    public void Stale_EFMigrationsLock_is_cleared_when_no_other_PC_is_active()
    {
        using (var c = new SqliteConnection($"Data Source={AppDbContext.DbPath};Pooling=False"))
        {
            c.Open();
            using var cmd = c.CreateCommand();
            cmd.CommandText = "CREATE TABLE IF NOT EXISTS \"__EFMigrationsLock\" (\"Id\" INTEGER NOT NULL PRIMARY KEY, \"Timestamp\" TEXT NOT NULL);" +
                              "INSERT OR REPLACE INTO \"__EFMigrationsLock\" (\"Id\", \"Timestamp\") VALUES (1, '2020-01-01 00:00:00+00:00');";
            cmd.ExecuteNonQuery();
        }
        Assert.False(DatabaseHealth.ClearStaleMigrationLock(AppDbContext.DbPath, otherPcsActive: true));
        Assert.True(DatabaseHealth.ClearStaleMigrationLock(AppDbContext.DbPath, otherPcsActive: false));
        Assert.False(DatabaseHealth.ClearStaleMigrationLock(AppDbContext.DbPath, otherPcsActive: false)); // already cleared
    }

    [Fact]
    public void ErrorLog_scrubs_SSN_EIN_phone_UNC_and_recovery_keys()
    {
        var raw = @"Err for \\FILESERVER\Accounting\Data SSN 123-45-6789 EIN 12-3456789 phone (631) 555-0199 key ABCD-EFGH-JKLM-NPQR user@example.com";
        var scrubbed = ErrorLog.Scrub(raw);
        Assert.DoesNotContain("FILESERVER", scrubbed);
        Assert.DoesNotContain("123-45-6789", scrubbed);
        Assert.DoesNotContain("12-3456789", scrubbed);
        Assert.DoesNotContain("555-0199", scrubbed);
        Assert.DoesNotContain("ABCD-EFGH-JKLM-NPQR", scrubbed);
        Assert.DoesNotContain("user@example.com", scrubbed);
    }

    [Fact]
    public void Nested_Batch_failure_rolls_back_savepoint_without_corrupting_outer_batch()
    {
        AppDbContext.Batch(() =>
        {
            using (var db = Db()) { db.Clients.Add(new Client { Company = "Outer" }); db.SaveChanges(); }
            try
            {
                AppDbContext.Batch(() =>
                {
                    using (var db = Db()) { db.Clients.Add(new Client { Company = "InnerFailed" }); db.SaveChanges(); }
                    throw new InvalidOperationException("boom");
                });
            }
            catch (InvalidOperationException) { }
        });
        using var check = Db();
        Assert.Single(check.Clients);
        Assert.Equal("Outer", check.Clients.Single().Company);
    }

    [Fact]
    public void PiiProtection_encrypts_vendor_TaxId_at_rest_and_decrypts_in_1099_and_editor()
    {
        var vm = new VendorEditViewModel(new Vendor()) { Name = "Encrypted Sub", Is1099Subcontractor = true, TaxId = "12-3456789" };
        Assert.True(vm.Save());

        using (var db = Db())
        {
            var raw = db.Vendors.Single(v => v.Name == "Encrypted Sub").TaxId;
            Assert.True(PiiProtection.IsProtected(raw));
            Assert.DoesNotContain("3456789", raw);
            Assert.Equal("12-3456789", PiiProtection.Unprotect(raw));
            Assert.EndsWith("6789", PiiProtection.MaskTaxId(raw));
            Assert.DoesNotContain("12-345", PiiProtection.MaskTaxId(raw));

            // Loading back in editor decrypts cleanly.
            var loaded = new VendorEditViewModel(db.Vendors.Single(v => v.Name == "Encrypted Sub"));
            Assert.Equal("12-3456789", loaded.TaxId);
        }
    }

    [Fact]
    public void QuickBooks_IIF_export_includes_invoices_cash_payments_expenses_and_finalized_payroll_only()
    {
        AddDoc(DocType.Invoice, 2612050, "QB Client", rate: 1000, taxRate: 8, date: new DateTime(2026, 6, 10), payments: new[] { 500m });
        AddDoc(DocType.Invoice, 2612051, "Void Client", rate: 999, status: "Void", date: new DateTime(2026, 6, 11));
        using (var db = Db())
        {
            db.Expenses.Add(new Expense { Date = new DateTime(2026, 6, 12), VendorName = "Steel Co", Category = "Materials", Description = "Angle iron", Amount = 250m });
            var emp = new Employee { Name = "Tim" }; db.Employees.Add(emp); db.SaveChanges();
            var fin = new PayrollRun { RunDate = new DateTime(2026, 6, 15), Status = "Finalized" };
            fin.Items.Add(new PayrollRunItem { EmployeeId = emp.Id, EmployeeName = "Tim", HourlyRate = 30, RegularHours = 40, WithholdingPct = 10 });
            var draft = new PayrollRun { RunDate = new DateTime(2026, 6, 20), Status = "Draft" };
            draft.Items.Add(new PayrollRunItem { EmployeeId = emp.Id, EmployeeName = "Tim", HourlyRate = 30, RegularHours = 40 });
            db.PayrollRuns.AddRange(fin, draft);
            db.SaveChanges();
        }
        var iif = QuickBooksExportService.BuildIif(2026);
        Assert.Contains("!TRNS\tTRNSID\tTRNSTYPE", iif);
        Assert.Contains("INVOICE\t06/10/2026\tAccounts Receivable\tQB Client\t1080.00", iif);
        Assert.Contains("PAYMENT\t06/10/2026\tUndeposited Funds\tQB Client\t500.00", iif);
        Assert.Contains("CHECK\t06/12/2026\tChecking\tSteel Co\t-250.00", iif);
        Assert.Contains("GENERAL JOURNAL\t06/15/2026\tPayroll Expenses", iif);
        Assert.DoesNotContain("Void Client", iif);
        Assert.DoesNotContain("06/20/2026", iif); // draft payroll excluded
    }

    [Fact]
    public void Void_and_draft_invoices_are_never_overdue()
    {
        var voidInv = new Document { Type = DocType.Invoice, Status = "Void", Date = DateTime.Today.AddDays(-60) };
        voidInv.Items.Add(new DocItem { Qty = 1, Rate = 100 });
        Assert.False(voidInv.IsOverdue);
        var draftInv = new Document { Type = DocType.Invoice, Status = "Draft", Date = DateTime.Today.AddDays(-60) };
        draftInv.Items.Add(new DocItem { Qty = 1, Rate = 100 });
        Assert.False(draftInv.IsOverdue);
    }
}
