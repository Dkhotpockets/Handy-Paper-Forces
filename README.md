# Mettle Shop Manager (C# / WPF)

*(Formerly Handy Paper Forces — solution, assembly, and default data folder retain `HandyPaperForces` for seamless upgrade compatibility with existing installs.)*

An all-in-one, local-first Windows shop management suite for custom metal fabrication, job shops, and field-service contractors — built natively in **C# / .NET 10 / WPF** with a local **SQLite** database (zero monthly subscriptions, full offline operation).

---

## Key Capabilities

- **Sales & Clients** — Clients, Estimates, Invoices (including `Void` status), Payments & Client Credits, Recurring Invoices, RFQs, RFIs, Signature capture (288 DPI with undo & baseline), PDF export via QuestPDF (including Company Shop Hours, Pay-Now `https://` link & QR code, and billed receipt appendices), and organized per-client/per-project document folders.
- **Projects, Work Orders & Shop Scheduling** — Projects with estimate sheets, file attachments, hardware lists & automatic stock reservations, nested Assemblies & System Types cascading into step tasks, day/hour task scheduling (`FS`/`SS`/`FF`/`SF` dependencies), interactive Gantt chart (including interactive pop-out & PDF sheet), Calendar view, and Field/Shop Work Orders with before/after photos.
- **Purchasing & Inventory** — Vendors (with AES-256-GCM encrypted 1099 Tax IDs), Purchase Orders with auto-drafting from reorder/reservation shortages and partial/full receiving, Parts & in-house House Parts with multi-level BOMs (revision history, diffing, cycle-checked copy & CSV import), stock transfers, backorder tracking, and inventory valuation.
- **Manufacturing Time Estimator** — Reusable fabrication component library with per-step operations, system calculator, and drag-and-drop time estimate builder with PDF export.
- **Financial, Payroll & Accounting** — Expenses with receipt capture & billable-to-invoice sync, AR Aging with overdue email drafts, 1099 subcontractor reporting (`$600` through 2025, `$2,000` from 2026), Employees, Time Clock (with overlap/long-shift validation), Mileage tracking, Payroll Runs (per-week 40h overtime splitting, non-taxable mileage reimbursement, Finalize/Reopen lock), Job Profit, 10 yearly Reports (CSV & PDF), Accountant P&L Package, and **QuickBooks Desktop (`.IIF`) export**.
- **Security, Multi-User Roles & Data Safety** — PBKDF2-SHA256 (600,000 iterations) password hashing, DPAPI-encrypted random session tokens (`UserSessions`), customizable page-level Roles (`Team > Roles`), Auto-lock, owner recovery key (rotated on use), automatic daily SQLite online backups kept outside the data folder (`Documents\Mettle Shop Manager Backups`), 30-day Trash & Activity Log, multi-PC edit-conflict detection, and manual in-app update checking (`Settings > Data & backups`).
- **Modern Live-Themed Desktop UI** — Instant Light / Dark / System theme switching with Windows dark title bars, clickable Dashboard KPI drill-downs, header breadcrumbs with Back/Forward navigation, Global Search, and Per-Monitor V2 DPI scaling.

---

## Architecture

The solution is split into three projects:
- **`HandyPaperForces.Data`** — Pure `.NET 10` class library containing data models, EF Core `AppDbContext` (SQLite), 32 migrations, `AuthService`, `PiiProtection`, `RecoveryService`, `DatabaseHealth`, `ErrorLog`, and `AppConfig`. Keeping this separate from WPF ensures `dotnet-ef` and headless tests run cleanly on any build machine.
- **`HandyPaperForces`** — Native Windows `.NET 10` WPF desktop application referencing `HandyPaperForces.Data`.
- **`HandyPaperForces.Tests`** — Automated xUnit test suite (209 tests) running against isolated throwaway temp folders (never touches real data).

---

## Installing (for Users)

1. Download **`MettleShopManager-Setup-vX.Y.Z.exe`** from Releases.
2. Run it. Windows SmartScreen may warn if the binary is not yet code-signed: click **More info**, then **Run anyway**.
3. Installs per-user into `%LOCALAPPDATA%\Programs\Mettle Shop Manager` (no admin rights required) with Start menu and desktop shortcuts and an entry in **Windows Settings > Apps**.
4. To update, run the newer `Setup.exe` or use **Settings > Data & backups > Check for updates**. Installing, updating, or uninstalling never touches your database or backups.

**Multiple PCs sharing company data:**
On the main PC, an Admin moves the data folder to a **local network share or NAS** (`\\server\share`) via **Settings > Data & backups**. On each additional PC, install the program and click **"Use our company's shared data..."** on the first-run sign-in screen. **Do not** place shared multi-PC data in OneDrive, Dropbox, or Google Drive — file-sync services can corrupt SQLite databases accessed by multiple PCs.

---

## Requirements (for Developers)

- **.NET 10 SDK** (Windows 10/11 to run the WPF app; tests run cross-platform)
- **NSIS 3** (`makensis`) — optional, only needed to build the Windows Setup `.exe`

## Development Commands

**Run the desktop app:**
```powershell
dotnet run --project HandyPaperForces
```

**Build:**
```powershell
dotnet build HandyPaperForces\HandyPaperForces.csproj
```

**Run all automated tests (run before every release):**
```powershell
dotnet test HandyPaperForces.Tests
```
To map test results to debug-checklist rows (`[Trait("HPF", "HPF-0xx")]`):
```powershell
dotnet test HandyPaperForces.Tests --logger "trx;LogFileName=results.trx"
python HandyPaperForces.Tests/checklist-map.py
```

**Publish a standalone self-contained `.exe`:**
```powershell
dotnet publish HandyPaperForces -r win-x64 --self-contained true -p:PublishSingleFile=true -c Release -o publish
```

**Build the Windows installer (NSIS 3):**
```powershell
makensis -DVERSION=0.40.0 -DSRC=publish -DICON=HandyPaperForces/app.ico -DOUT=MettleShopManager-Setup-v0.40.0.exe installer/HandyPaperForces.nsi
```

**Add a new EF Core migration (from `HandyPaperForces.Data`):**
```powershell
cd HandyPaperForces.Data
dotnet tool restore
dotnet ef migrations add <MigrationName> -o Data/Migrations
```
Pending migrations are applied automatically on startup (with an automatic pre-upgrade backup and stale `__EFMigrationsLock` recovery).

---

## Data Storage & Backups

- **Live database & attachments:** `%APPDATA%\HandyPaperForces\handypaperforces.db` and `%APPDATA%\HandyPaperForces\files\` (relocatable via Settings > Data & backups).
- **Per-machine security state:** `%LOCALAPPDATA%\HandyPaperForces\` (DPAPI-encrypted session token, PII encryption key, staged pending restore, updater rollback state — never shared over SMB).
- **Automatic daily backups:** `Documents\Mettle Shop Manager Backups\` (kept outside the live data folder, pruned after 30 days, configurable in Settings).

---

## Recent Review & Upgrade Details

See **[REVIEW_AND_UPGRADES_v0.40.0.md](REVIEW_AND_UPGRADES_v0.40.0.md)** for the full technical audit, competitive benchmark, detailed file-by-file changelog for `v0.40.0`, and prioritized roadmap recommendations.
