# InvoiceDesk (WPF, .NET 8)

Multi-company invoice manager built with WPF, EF Core (SQL Server), WebView2 PDF export, MVVM, and RESX localization (English/Bulgarian).

## Disclaimer

Course project; not production-hardened. No warranty. Educational use only.

## Stack & Key Bits
- .NET 8 WPF, MVVM via CommunityToolkit.Mvvm
- EF Core 8 (SQL Server) with IDbContextFactory
- WebView2 for HTML→PDF (PrintToPdfAsync)
- RESX localization: Strings.resx (en) and Strings.bg.resx (bg); SatelliteResourceLanguages limited to en;bg
- Authentication/licensing: WordPress plugin backend (`invoicedesk-auth`) with token sessions and device limits

## Architecture Highlights
- Layered WPF client: Views + ViewModels (async commands) over services; `ICompanyContext` scopes queries per company.
- Data access via `AppDbContext`/`IDbContextFactory`; `AppDbInitializer` ensures DB exists, applies migrations, backfills missing invoice numbers, seeds a default company.
- Business logic in Services: `InvoiceService` (draft→issue, totals, immutability), `PdfExportService` (WebView2 export), `PdfSigningService` (KEP/QES signing), `DatabaseBackupService` (compressed .bak to .zip), `InvoiceQueryService` (filters/search).
- Rendering: `InvoiceHtmlRenderer` builds deterministic HTML; WebView2 prints to PDF; issued PDFs are stored on disk and in DB with SHA-256 metadata.
- Helpers: currency dual-display (BGN/EUR), localized strings/converters, file logging with safe append.
- VAT validation: VIES checks run automatically on customer save for supported EU country codes; `IsVatRegistered` and address are updated when data is returned.

## Prerequisites
- .NET 8 SDK
- SQL Server instance reachable with create/alter rights (LocalDB/Express/remote ok)
- Microsoft Edge WebView2 Runtime (Evergreen)

## Configure
1. Copy/update [InvoiceDesk/appsettings.json](InvoiceDesk/appsettings.json): set ConnectionStrings:Default (default now targets LocalDB: `(localdb)\\MSSQLLocalDB;Database=InvoiceDesk;Trusted_Connection=True;MultipleActiveResultSets=true;Connect Timeout=90`). The longer connection timeout allows for slow LocalDB startup; it does not change SQL command timeouts.
2. Set `AuthApi:BaseUrl` to your WordPress site REST root (e.g., `https://example.com/wp-json/invoicedesk/v1/`).
3. Deploy/activate the WordPress plugin under `wordpress-plugin/invoicedesk-auth` on the same site (HTTPS required).
4. Ensure the SQL login (LocalDB user) can create/alter the target database; the app will create it if missing.
5. Optional: change Logging:FilePath (defaults to logs/app.log under workspace) and Pdf:OutputDirectory (defaults to exports under workspace).

## Database
```
cd InvoiceDesk
dotnet ef migrations add InitialCreate
dotnet ef database update
```
- Uses migrations (no EnsureCreated). AppDbInitializer creates the database if absent and seeds one default Company when empty.

## Build / Clean / Run
```
cd InvoiceDesk
dotnet build InvoiceDesk.sln
dotnet clean InvoiceDesk.sln   # to clear bin/obj
dotnet run --project InvoiceDesk
```

For the focused invoice scenario, run `dotnet run --project tests/InvoiceDesk.Scenarios -- <existing-output-directory>` on Windows with LocalDB and WebView2. It creates and deletes a uniquely named test database and writes test PDFs to the specified directory.

For the backup/restore scenario, run `dotnet run --project tests/InvoiceDesk.Scenarios -- <existing-dedicated-output-directory> backup`. It initializes a new database, restores an invoice and its PDF to different database file paths, and checks the next invoice number. This does not replace a clean-machine installation test.

## Installer (Inno Setup)
The setup installer detects and installs missing prerequisites (.NET 8.0 Desktop Runtime, WebView2 Runtime, and SQL Server LocalDB 2022) on Windows 10/11. It uses bundled payloads when available and otherwise downloads them. The downloaded WebView2 bootstrapper also requires Internet access to install the runtime. The default `MSSQLLocalDB` instance is created for the Windows user on first use; the application must be run as the user whose LocalDB data is needed.

Interactive installation displays the GNU GPL version 3 and requires acceptance of version 3 or any later version. For silent installation, review [LICENSE](LICENSE) first and pass `/ACCEPTLICENSE` to explicitly accept GPL-3.0-or-later; silent setup aborts without it.

1. Build & compile automatically via PowerShell:
	- `powershell -ExecutionPolicy Bypass -File tools/installer/build-installer.ps1`
	- Optional payload bundling: `powershell -ExecutionPolicy Bypass -File tools/installer/build-installer.ps1 -DownloadPayloads`
2. Or build manually:
	- `dotnet publish InvoiceDesk/InvoiceDesk.csproj -c Release -r win-x64 --self-contained false -o InvoiceDesk/bin/Release/net8.0-windows/win-x64/publish`
	- Compile [tools/installer/InvoiceDesk.iss](tools/installer/InvoiceDesk.iss) with Inno Setup Compiler 6+.

## Backup and restore
- Restore by selecting a backup ZIP in the application and confirming replacement of the current database. The application applies pending migrations and reloads the data.
- The target SQL Server must be the same major version as, or newer than, the server that created the backup. In particular, the default LocalDB 2022 installer cannot restore a SQL Server 2025 backup; install a compatible version first.
- A backup contains only data and invoice counters as of its creation. Use the latest backup and reconcile any invoices issued afterward before issuing another invoice, to avoid reusing a number.
- For remote SQL Server, configure `Backup:Directory` as a path accessible to both the application and the SQL Server service under the same path name, with the required read/write permissions.

## Runtime Behavior
- Multi-company isolation: services use `ICompanyContext` to scope queries.
- Invoice issuing is transactional; numbering per company; issued invoices/PDFs are immutable.
- Credit and debit notes have a separate, optional reason field. It is saved with the draft and printed on issued PDFs; existing documents are left unchanged.
- Invoice amounts are rounded per line, to two decimals away from zero: first quantity × unit price, then domestic VAT on that rounded base. Invoice totals sum those rounded line amounts so they agree with the displayed rows. Quantities and unit prices support three decimal places; tax rates support four.
- Supplier identification, address and bank details are captured at issuance and used when regenerating PDFs. Previously issued invoices have no reliable historical supplier snapshot: their stored PDF remains available, but regeneration is refused rather than substituting the current profile. Historical amounts and missing snapshots are not reconstructed.
- PDF exports go to InvoiceDesk/exports (relative to workspace) and are also stored in DB as bytes/metadata.
- If PDF generation fails after an invoice is issued, the invoice remains issued. Select it and retry **Export PDF** after resolving the reported WebView2 error.
- User culture preference is persisted; UI binds `DataGrid.Language` to the selected culture to avoid validation issues when switching languages.

## Troubleshooting
- Missing WebView2: install Evergreen runtime (x64/ARM as appropriate).
- Binding issues: binding trace is enabled to logs/app.log; check for BindingExpression entries.
- SQL Server permissions: ensure the configured user can create/alter the database and target catalog exists or is creatable.

## Notes for Development
- Logs: `logs/app.log` (file logger + binding trace).
- PDF renderer: [InvoiceDesk/Rendering/InvoiceHtmlRenderer.cs](InvoiceDesk/Rendering/InvoiceHtmlRenderer.cs) (embed logo as data URL; invariant formatting).
- PDF pipeline: [InvoiceDesk/Services/PdfExportService.cs](InvoiceDesk/Services/PdfExportService.cs) (WebView2 headless host, timeouts, diagnostics).
- Domain rules: [InvoiceDesk/Services/InvoiceService.cs](InvoiceDesk/Services/InvoiceService.cs) (draft creation, issuing, totals).
- Localization helper: [InvoiceDesk/Helpers/LocalizedStrings.cs](InvoiceDesk/Helpers/LocalizedStrings.cs) and RESX files in `InvoiceDesk/Resources`.

## Feature Highlights
- Invoice list/search, draft editor, issue/export actions
- Company and customer management windows
- Per-line VAT type selection (domestic, intra-EU reverse charge, export, exempt)
- Runtime culture switching with persisted preference
- Automatic VIES VAT validation on customer save (EU member states and XI only)
- Authentication with token-based sessions, device tracking, and admin revocation (see [docs/AUTH.md](docs/AUTH.md))
