# Mettle Shop Manager — Codebase Review, `v0.40.0` Upgrade Summary & Roadmap

> **Purpose:** This document was prepared to share directly with the creator of **Mettle Shop Manager** (`HandyPaperForces`). It summarizes a full engineering, security, business-logic, UI/UX, and market review of `v0.39.0`, details every concrete fix and upgrade implemented in `v0.40.0`, and outlines high-leverage next steps.

---

## 1. Overall Assessment — What Is Already Great

Before diving into fixes, credit where it is due: **`v0.39.0` is an unusually thoughtful, practical, and well-scoped native Windows shop app.** Highlights that stood out during the review:

1. **Cohesive end-to-end shop domain model:** The `System Type → Nested Assemblies → Components → Step Tasks + Hardware Reservations → Gantt Schedule` chain is genuinely tailored to a real custom fabrication shop — something generic tools like Jobber or QuickBooks don't offer at all.
2. **Zero-subscription local-first value:** Replaces a $400–$2,000/month SaaS stack (MRP + Field Service + Accounting add-ons) with instant native WPF responsiveness and full customer data ownership.
3. **Strong engineering instincts already present:**
   - Clean separation between `HandyPaperForces.Data` (plain `.NET 10`) and `HandyPaperForces` (WPF) so `dotnet-ef` and headless tests work reliably.
   - OWASP-grade password hashing (`PBKDF2-SHA256`, 600,000 iterations, `CryptographicOperations.FixedTimeEquals`) and unknown-user lockout tracking.
   - Online SQLite `BackupDatabase` snapshots stored *outside* the data folder, rollback-journal awareness for SMB shares, pre-upgrade backups, optimistic concurrency (`IVersioned`), and an isolated throwaway-folder test suite.

---

## 2. Verification Snapshot (`v0.40.0`)

| Check | Result |
|---|---|
| `dotnet build HandyPaperForces\HandyPaperForces.csproj` | **Succeeded — 0 Warnings, 0 Errors** |
| `dotnet ef migrations has-pending-model-changes` | **In sync** (32 migrations total, including new `UserSessions`) |
| `dotnet test HandyPaperForces.Tests` | **209 / 209 Passed — 0 Failed, 0 Skipped, 0 Warnings** |
| Live Windows 11 launch & first-run migration | **Verified** (clean startup, `0` error-log entries) |

---

## 3. Complete Breakdown of `v0.40.0` Fixes & Upgrades

### A. Security & Privacy Hardening

| # | Issue Found in `v0.39.0` | Why It Mattered | Fix Implemented in `v0.40.0` | Key Files |
|---|---|---|---|---|
| **S-1** | **Plaintext `remembered-user.txt` auth & auto-lock bypass** | Stored only a raw integer `User.Id` (`1`). Any local user editing the file to `1` logged in as Admin without a password, bypassed `LockedUntil` & `MustChangePassword`, and bypassed `AutoLockService` simply by closing & reopening the app. | Added `UserSession` entity + EF migration (`UserSessions`). Random 256-bit tokens are stored SHA-256 hashed in SQLite and encrypted per Windows user via Windows DPAPI (`CryptProtectData`) in `%LOCALAPPDATA%`. Legacy `remembered-user.txt` is automatically deleted and ignored. Auto-lock & Sign out immediately revoke the DB session. | `Models/UserSession.cs`, `Data/AppConfig.cs`, `ViewModels/LoginViewModel.cs`, `App.xaml.cs`, `Services/AutoLockService.cs` |
| **S-2** | **Elevated (`runas`) `.bat` updater command injection & `%TEMP%` TOCTOU LPE** | When `installDir` required admin rights, `UpdateService` wrote `apply_update.bat` + extracted binaries to user-writable `%TEMP%` and ran it elevated (`Verb = "runas"`), allowing local privilege escalation during the wait loop; `BuildScript` interpolated paths/version directly into `cmd.exe`. | Refused elevated `.bat` execution from non-writable install folders (directing users to official `Setup.exe`), moved staging to `%LOCALAPPDATA%`, added strict metacharacter validation in `BuildScript`, enforced 250 MB download / 600 MB extract / 5,000 entry caps, and used Zip-Bomb-safe extraction. | `Services/UpdateService.cs` |
| **S-3** | **Unauthenticated `pending-restore.zip` hijacking & SQLite trigger escalation on SMB shares** | `PendingRestorePath` lived inside the shared `DataFolder` and executed at startup *before* login. Any Standard/LAN user could drop a crafted zip containing a malicious SQLite trigger to hijack the DB and escalate to Admin during user re-insertion. | Moved `PendingRestorePath` to per-machine `%LOCALAPPDATA%`, added Zip Bomb / Zip Slip safe extraction (`ExtractZipSafely`), and added `ValidateRestoredDatabaseSchema` (`PRAGMA trusted_schema = OFF`, rejecting any DB with unexpected SQLite `trigger` or `view` objects). | `Services/DataMaintenanceService.cs` |
| **S-4** | **Unencrypted Vendor SSN/EIN (`TaxId`) at rest** | `Vendors.TaxId` was stored in plaintext in `handypaperforces.db` and unencrypted backup zips. | Added `PiiProtection` (AES-256-GCM with DPAPI-protected 256-bit local key, `enc:v1:...` format, transparent legacy plaintext read, and `MaskTaxId` helper). Wired into `VendorEditViewModel` and `Report1099ViewModel`. | `Services/PiiProtection.cs`, `ViewModels/VendorEditViewModel.cs`, `ViewModels/Report1099ViewModel.cs` |
| **S-5** | **Global Search & UI-only RBAC bypasses** | `GlobalSearchViewModel` queried all 12 tables and opened full edit windows (including Employees/pay rates, Expenses, Invoices, Vendors) with zero `PageAccess` checks. `InHouseList`, `DocumentsFolderView`, `TimeClockViewModel`, `DashboardView` banner/cards, `MainViewModel` shortcuts/navigation, `DiagnosticsService`, `SettingsViewModel.InstallUpdateAsync`, and `PayrollRunsViewModel.Delete` also had missing or stale server-side checks. | Filtered `GlobalSearchViewModel` results & `OpenAction`s by `PageAccess.CanOpen(...)`. Gated `InHouseList`, `DocumentsFolderView`, `MainViewModel` (`Navigate` before constructing views), `DashboardView`, `SettingsViewModel`, `DataSettingsViewModel`, `DiagnosticsService`, and `PayrollRunsViewModel` (re-checks DB `Status` before delete). Scoped non-Admin `TimeClockViewModel` to own `EmployeeId` and hid labor costs unless authorized. Added 30s TTL + DB `Active`/role re-check to `PageAccess` (and stopped caching empty sets on transient DB errors). | `Services/PageAccess.cs`, `ViewModels/GlobalSearchViewModel.cs`, `Views/InHouseList.cs`, `Views/DocumentsFolderView.xaml.cs`, `ViewModels/MainViewModel.cs`, `ViewModels/TimeClockViewModel.cs`, `ViewModels/PayrollRunsViewModel.cs`, `Views/DashboardView.xaml.cs`, `Services/DiagnosticsService.cs` |
| **S-6** | **`SafeOpen` & attachment path bypasses** | `WorkOrderEditViewModel.OpenPhotoCommand` called `Process.Start` directly (bypassing `SafeOpen`); `SafeOpen` was vulnerable to trailing-dot/space extension stripping (`file.bat.`), NTFS symlink/junction escape, and an incomplete denylist. | Routed work-order photo opens through `SafeOpen`. Hardened `SafeOpen` & `AttachmentFileService.IsInsideStorage` to canonicalize paths, reject reparse points/symlinks, restrict opens to `FilesFolder`/`PdfFolder`, trim trailing dots/spaces, block all runnable/script/macro extensions, and warn on non-allowlisted extensions. | `Services/SafeOpen.cs`, `Services/AttachmentFileService.cs`, `ViewModels/WorkOrderEditViewModel.cs` |
| **S-7** | **CSV formula injection & PDF path/URL injection** | CSV exports opened in Excel didn't neutralize `=`, `+`, `-`, `@`, `\t`, `\r` payloads (and `ReportDef.ToCsv` missed `\r` quoting). `DocumentPdfBuilder` didn't verify `exp.ReceiptFilePath` stayed inside storage or require `https://` on `PayLinkUrl`. | Added `CsvWriter.SanitizeFormula` (neutralizing formulas while keeping plain negative numbers like `-123.45` intact) and unified `ReportDef.ToCsv` onto `CsvWriter.Field`. Enforced `AttachmentFileService.IsInsideStorage` for receipt appendices and `https://` for `PayLinkUrl`. | `Services/CsvService.cs`, `Services/ReportService.cs`, `Services/DocumentPdfBuilder.cs`, `ViewModels/SettingsViewModel.cs` |
| **S-8** | **Auth, AutoLock, Recovery, Logging & Installer hardening** | Timing oracle on unknown/inactive users; unbounded password length (PBKDF2 freeze); `ChangePassword` didn't verify current password; recovery keys never rotated & reactivated deactivated admins; `AutoLockService` flashed UI on cancel & allowed dirty Admin windows to survive user switches; `ErrorLog.Scrub` missed SSN/EIN/phone/UNC/recovery keys; NSIS used unqualified `cmd`/`tasklist`/`find` and blind `RMDir /r "$INSTDIR"`. | Fixed all of the above: `AuthService.VerifyDummy` + `MaxPasswordLength = 1024`; current-password verification + session revocation in `ChangePassword`; atomic `CreateFirstAdmin` in `Batch`; automatic recovery-key rotation (`LastReplacementKey`) + `try/finally` on `CurrentUserName`; full-window hiding & `UnsavedChangesGuard.ForceBypass` in `AutoLockService` & `SignOut()`; expanded `ErrorLog.Scrub` + retry-safe append; removed local file paths from outbound PO emails; hardened `HandyPaperForces.nsi` with `$SYSDIR` paths and explicit uninstall cleanup. | `Services/AuthService.cs`, `Services/RecoveryService.cs`, `Services/ErrorLog.cs`, `Services/AutoLockService.cs`, `Services/UnsavedChangesGuard.cs`, `Views/LoginWindow.xaml.cs`, `Views/RecoveryWindow.xaml.cs`, `Views/PurchaseOrderEditWindow.xaml.cs`, `installer/HandyPaperForces.nsi` |

---

### B. Startup, Multi-PC & Database Integrity Fixes

| # | Issue Found in `v0.39.0` | Fix Implemented in `v0.40.0` | Key Files |
|---|---|---|---|
| **D-1** | **EF Core 10 `__EFMigrationsLock` permanent startup stall** *(reproduced live during testing!)* | If the app crashes or loses power mid-migration, EF Core 10 leaves `Id = 1` in `__EFMigrationsLock`, blocking all future launches forever. Added `DatabaseHealth.ClearStaleMigrationLock` to safely clear stale lock rows when no other PC is active before calling `db.Database.Migrate()`. | `Data/DatabaseHealth.cs`, `App.xaml.cs` |
| **D-2** | **Silent WAL-on-SMB fallback & `HasMigrationsHistory` race** | `UseRollbackJournal` previously swallowed failures and continued in WAL mode over network shares (which can corrupt SQLite). Now returns `bool` and refuses to open a network-share DB stuck in WAL mode. Replaced `HasMigrationsHistory` with `IsLegacyUnmigratedDatabase` (requires non-zero size + legacy app tables) to prevent PC-2 moving away PC-1's fresh DB. | `Data/DatabaseHealth.cs`, `App.xaml.cs` |
| **D-3** | **`DeleteDatabase()` wiped `AppRoles` & leaked `PRAGMA foreign_keys = OFF`** | Added `AppRoles`, `ShopDayExceptions`, `UserSessions`, and `__EFMigrationsLock` to the preserved table list, and wrapped `PRAGMA foreign_keys = OFF` in `try/finally` so `ON` is always restored. | `Services/DataMaintenanceService.cs` |
| **D-4** | **`Batch`, `SaveChanges`, `EditConflict` & `RestoreFromTrash` edge cases** | Upgraded `AppDbContext.Batch` from `[ThreadStatic]` to `AsyncLocal` with SQLite `SAVEPOINT` rollbacks on nested failures; wrapped `UnlinkTasksOfDeletedProjects` + `base.SaveChanges()` in a transaction; logged `TrackChanges()` failures to `ErrorLog`; restricted `RestoreFromTrash` to `TrashKinds.Keys` inside `Batch` using `UsedNumbers`; properly armed EF `OriginalValue` in `EditConflict.Check`. | `Data/AppDbContext.cs`, `Services/EditConflict.cs` |

---

### C. Business Logic, Payroll, Accounting & Full-Logic Fixes

| # | Issue Found in `v0.39.0` | Fix Implemented in `v0.40.0` | Key Files |
|---|---|---|---|
| **L-1** | **Biweekly overtime bug** | Default 14-day pay period computed OT as `>40h` across the *whole 14 days* (turning 40h+40h=80h into 40 reg + 40 OT). Added `SplitWeeklyHours` to calculate >40h per 7-day workweek, plus overlapping-run warning. | `ViewModels/PayrollRunEditViewModel.cs` |
| **L-2** | **Tax withheld on non-taxable mileage & unrounded `GrossPay`** | Split `TaxablePay` (rounded to cents) from `MileageReimbursement` so `Withheld` only applies to taxable wages (`TaxablePay`). | `Models/PayrollRunItem.cs`, `ViewModels/PayrollRunItemEditViewModel.cs` |
| **L-3** | **Double-counted `"Client credit"` cash revenue & sales tax** | Overpayments applied via `Method = "Client credit"` were counted a second time in `PaymentsReceived`, `TaxCollected`, `AccountantReport`, `ReportService`, and `DashboardViewModel`. Added `FinanceData.IsCashPayment` to exclude internal credit transfers from cash totals. | `Services/FinanceService.cs`, `ViewModels/AccountantReportViewModel.cs`, `ViewModels/DashboardViewModel.cs`, `Services/ReportService.cs` |
| **L-4** | **Draft invoices in AR Aging & draft payroll in cash expenses** | Excluded `Draft`/`Void`/`Cancelled` invoices from AR Aging, `IsOverdue`, and `OutstandingReceivables`; restricted cash payroll totals to `Status == "Finalized"`. | `Models/Document.cs`, `Services/FinanceService.cs`, `Services/ARAgingService.cs`, `ViewModels/AccountantReportViewModel.cs`, `ViewModels/DashboardViewModel.cs` |
| **L-5** | **Report/Dashboard math mismatches** | Fixed `AccountantReportViewModel` end-date cutoff (`< DateTo.Date.AddDays(1)` so non-midnight timestamps aren't dropped); aligned Dashboard `TaxSetAside` (bounded to year, subtracts finalized payroll + mileage) and `LowStockPartsCount` (uses `StockCalculator.SuggestedQty`); scoped `JobCostData` Projects/Unbilled WOs/Orphans to `year`; filtered completed projects & phases from Dashboard `UpcomingTasks`. | `ViewModels/AccountantReportViewModel.cs`, `ViewModels/DashboardViewModel.cs`, `Services/JobCostService.cs` |
| **L-6** | **Scheduling, conversion, inventory & BOM logic fixes** | Fixed `ShopScheduler` `FF`/`SF` dependency call (was passing hardcoded `1 day / 1 hr`); aligned `ScheduleCascadeService` with `ShopScheduler.IsFinished`; matched both `"Material"` and `"Materials"` when converting Estimates; wired `Company.ShopHours` onto PDF letterheads (`Paper.Head`); added `TimeClockCheck` to manual entries; validated `InventoryTransactionService.Transfer`; added cycle detection, `InvariantCulture` parsing, and multi-ref diffing to `BomTools`; fixed `LaborCostService` `$0` rate override; fixed `PO PO:` / `WO WO:` double prefixes; refreshed stale commands after saving Documents/POs/WOs. | `Services/ShopScheduler.cs`, `Services/ScheduleCascadeService.cs`, `Data/DocumentConversion.cs`, `Services/Paper.cs`, `Services/InventoryTransactionService.cs`, `Services/BomTools.cs`, `Services/LaborCostService.cs`, `Services/ProjectFinanceService.cs`, `ViewModels/DocumentEditViewModel.cs`, `ViewModels/PurchaseOrderEditViewModel.cs`, `ViewModels/WorkOrderEditViewModel.cs` |
| **L-7** | **Legacy copy, dead code & Windows test fixes** | Replaced hardcoded `"Handy Force LLC"` in overdue reminder emails with `Company.Name`; bound `MainWindow` title/version dynamically; fixed contradictory OneDrive/Dropbox copy in `SettingsWindow.xaml` (now warns against cloud sync); fixed `StockView` eyebrow (`PURCHASING & INVENTORY`); removed orphaned `DataSettingsWindow` and unused dead code; fixed Windows SQLite connection-pool ordering in `DatabaseTests.cs` (32 tests that only passed on Linux now pass on Windows); resolved both `xUnit1031` warnings. | `ViewModels/ReminderEmailViewModel.cs`, `MainWindow.xaml`, `Views/SettingsWindow.xaml`, `Views/StockView.xaml`, `Tests/DatabaseTests.cs`, `Tests/OperationsTests.cs`, `Tests/SettingsBackupTests.cs` |

---

### D. New Features & UI/UX Upgrades

1. **QuickBooks Desktop `.IIF` Export (`QuickBooksExportService` + `ReportsView`):** Exports a full year's invoices, cash payments (excluding client credits), expenses, and finalized payroll runs directly into QuickBooks Desktop `.IIF` format.
2. **Invoice `Void` Status:** Added `"Void"` to Invoice status options (`DocumentEditViewModel`), excluded cleanly from revenue, tax, AR aging, and overdue checks while preserving full audit history.
3. **True Live Dark / Light Theme Switching (`ThemeService` + `App.xaml`):**
   - Converted **320** `{StaticResource ...}` theme brush references across 70 XAML files to `{DynamicResource ...}` — theme changes apply **immediately with zero restart**.
   - Added Windows 10/11 dark title bars (`DWMWA_USE_IMMERSIVE_DARK_MODE`).
   - Added a custom theme-aware `ComboBox` template (eliminating jarring light-grey Aero2 dropdowns in Dark mode), subtle alternating `DataGrid` rows (`AltRowBrush`), dark-safe warning & chart colors, WCAG-AA `AccentBrush` contrast (`#D44500`), and keyboard focus outlines on buttons/tabs.
4. **High-Impact UI Bug Fixes & Ergonomics:**
   - **Time Clock chart bug fixed:** `HBarList.Render` now accepts `valueFormat` so Time Clock's "Last 7 days" chart displays hours (`38.5 h`) instead of dollars (`$38.50`), with a subtle track rail and empty state.
   - **Stopped SQLite query storm in `TimeClockViewModel`:** Cached clocked-in employee IDs instead of opening `AppDbContext` inside `CanExecute` on every mouse move/keystroke.
   - **Preserved `MainWindow` saved position:** `WindowFit` no longer re-centers `WindowStartupLocation.Manual` windows on load.
   - **Fixed broken Team hub card:** Moved `CardBorder`/`CardNumber`/`CardLabel` styles to `App.xaml`, fixing `MySupervisorCard` on the Team page.
   - **Performance & DPI:** Re-enabled virtualization & DPI-safe row heights (`28px`) on `ProjectEditWindow.TaskGrid`, added `app.manifest` (`PerMonitorV2`), and switched `DocumentListViewModel` search to instant in-memory filtering.
   - **Navigation & Visuals:** Added header **Breadcrumbs** + **Forward (`→`)** button in `MainWindow`, clickable **Dashboard KPI cards**, interactive pop-out **Gantt chart**, **288-DPI Signature Pad** with Undo Stroke & baseline, double-click/Enter + result count + empty state in `GlobalSearchView`, broader `Ctrl+S` support (`Save & close`, `Save signature`, etc.), and hub refresh after quick-create.

---

## 4. Competitive Positioning & Recommended Next-Wave Roadmap

Compared against **JobBOSS², Fulcrum Pro, ProShop ERP, MRPeasy, Katana MRP, Jobber, and QuickBooks Desktop**, Mettle Shop Manager already stands out on zero-subscription value and custom fabrication assembly/system rollups. For future releases (`v0.41+`), these are the highest-leverage next steps for the creator to consider:

1. **Multi-PC Security Architecture (for shops with untrusted Standard users):** Because direct SMB access to `handypaperforces.db` allows any Windows user with share write access to inspect or edit the SQLite file outside the app, consider an optional lightweight **local LAN server mode** (tiny ASP.NET Core service on the shop PC hosting SQLite/PostgreSQL) or **SQLCipher** full-DB encryption + encrypted backup zips.
2. **Direct Email (SMTP / Microsoft 365 / Gmail OAuth):** Sending invoices, estimates, POs, RFQs, and reminders with automatic PDF attachments (replacing `mailto:` + manual File Explorer drag-and-drop).
3. **Accounting Completeness:** Credit Memos & Refunds, configurable Sales Tax Jurisdictions (instead of hardcoded NY/Suffolk presets), and configurable default Expense Markup.
4. **Fabrication Shop-Floor Realism:** Dimensional raw-material stock & remnant drops (sheet/plate/bar/tube lengths), Lot/Heat/MTR certificate attachments, QR/Barcode labels on Work Order travelers, and a locked-down Shop-Floor Time Clock Kiosk mode.
5. **UI Polish Wave 2:**
   - Collapsible sidebar navigation groups + `Ctrl+K` command palette.
   - Built-in PDF preview window (using QuestPDF's `GenerateImages()` or `WebView2`) before launching external viewers.
   - Async `Task.Run` busy overlay for large PDFs, reports, and backups.
   - 3-quadrant frozen-header Gantt chart (sticky task column & timeline header) + drag undo (`Ctrl+Z`).
   - Full `INotifyDataErrorInfo` inline validation + toast notifications (replacing routine `MessageBox` popups) and `Label.Target` / `AutomationProperties` across all editors.
   - **Authenticode code signing certificate** for `MettleShopManager-Setup.exe` and `HandyPaperForces.exe` (eliminates SmartScreen warnings and enables cryptographic update verification).
