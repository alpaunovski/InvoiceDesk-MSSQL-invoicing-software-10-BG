using System.IO;
using System.Windows;
using InvoiceDesk.Data;
using InvoiceDesk.Helpers;
using InvoiceDesk.Models;
using InvoiceDesk.Rendering;
using InvoiceDesk.Services;
using InvoiceDesk.ViewModels;
using iText.Kernel.Pdf;
using iText.Kernel.Pdf.Canvas.Parser;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        if (args.Length is < 1 or > 2 || !Directory.Exists(args[0]) || (args.Length == 2 && args[1] != "backup"))
        {
            Console.Error.WriteLine("Pass an existing, dedicated output directory and optionally 'backup'.");
            return 1;
        }

        var application = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        var exitCode = 1;
        application.Startup += async (_, _) =>
        {
            try
            {
                if (args.Length == 2)
                    await BackupScenario.RunAsync(Path.GetFullPath(args[0]));
                else
                    await RunAsync(Path.GetFullPath(args[0]));
                exitCode = 0;
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine(ex);
            }
            finally
            {
                application.Shutdown();
            }
        };
        application.Run();
        return exitCode;
    }

    private static async Task RunAsync(string outputDirectory)
    {
        var databaseName = "InvoiceDeskScenario_" + Guid.NewGuid().ToString("N");
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlServer($@"Server=(localdb)\MSSQLLocalDB;Database={databaseName};Trusted_Connection=True;TrustServerCertificate=True;Connect Timeout=90")
            .Options;
        IDbContextFactory<AppDbContext> factory = new TestFactory(options);

        try
        {
            await using (var db = await factory.CreateDbContextAsync())
            {
                await db.GetService<IMigrator>().MigrateAsync("20260724100000_AddDebitCreditNotes");
                await db.Database.ExecuteSqlRawAsync("""
                    INSERT INTO Companies (Name, Address, CountryCode, VatNumber, Eik, BankIban, BankBic)
                    VALUES ('Test Supplier', 'Original supplier address', 'BG', 'BG123', '123', 'original iban', 'original bic');
                    INSERT INTO Customers (CompanyId, Name, Address, CountryCode, VatNumber, IsVatRegistered, Email, Phone)
                    VALUES (1, 'Test Customer', 'Customer address', 'BG', '', 0, '', '');
                    INSERT INTO Invoices (CompanyId, CustomerId, InvoiceNumber, IssueDate, IssuedAtUtc, Status, Currency,
                        SubTotal, TaxTotal, Total, CustomerNameSnapshot, CustomerAddressSnapshot, CustomerVatSnapshot, IssuedPdf)
                    VALUES (1, 1, 'legacy', GETDATE(), GETUTCDATE(), 1, 'BGN', 2.01, 0, 2.01, 'Test Customer', 'Customer address', '', 0x25504446);
                    INSERT INTO InvoiceLines (CompanyId, InvoiceId, Description, Qty, UnitPrice, TaxRate, VatType, LineTotal)
                    VALUES (1, 1, 'Legacy line', 1, 9999999999999999.99, 0, 0, 1.01);
                    """);
                await db.Database.MigrateAsync();
                var legacy = await db.Invoices.Include(i => i.Lines).SingleAsync();
                Equal(2.01m, legacy.SubTotal, "historical subtotal remains unchanged");
                Equal(9999999999999999.99m, legacy.Lines.Single().UnitPrice, "historical unit price remains unchanged");
                Equal<string?>(null, legacy.SupplierNameSnapshot, "historical supplier remains unknown");
                Equal<string?>(null, legacy.NoteReason, "historical reason remains unknown");
            }

            var context = new CompanyContext(factory, NullLogger<CompanyContext>.Instance);
            await context.SetCompanyAsync(1);
            var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Pdf:OutputDirectory"] = outputDirectory
            }).Build();
            var renderer = new InvoiceHtmlRenderer(new CurrencyDisplayOptions { DualCurrencyEnabled = false });
            var pdf = new PdfExportService(factory, renderer, config, NullLogger<PdfExportService>.Instance);
            var service = new InvoiceService(factory, context, pdf, NullLogger<InvoiceService>.Instance);
            var legacyPath = await pdf.ExportPdfAsync(1, Path.Combine(outputDirectory, "legacy.pdf"));
            if (!File.ReadAllBytes(legacyPath).SequenceEqual(new byte[] { 0x25, 0x50, 0x44, 0x46 }))
                throw new Exception("Historical stored PDF was not preserved.");
            try
            {
                await pdf.ExportPdfAsync(1, Path.Combine(outputDirectory, "legacy-regenerated.pdf"), regenerate: true);
                throw new Exception("Historical invoice without supplier snapshot was regenerated.");
            }
            catch (InvalidOperationException ex) when (ex.Message == InvoiceDesk.Resources.Strings.MessageHistoricalSupplierUnavailable)
            {
            }
            var draft = await service.CreateDraftAsync(1, 1);
            var vm = InvoiceViewModel.FromEntity(draft);
            vm.Lines.Add(new InvoiceLineViewModel { Description = "First", Qty = 1m, UnitPrice = 1.005m, VatType = VatType.VatExempt });
            vm.Lines.Add(new InvoiceLineViewModel { Description = "Second", Qty = 1m, UnitPrice = 1.005m, VatType = VatType.VatExempt });
            Equal(1.01m, vm.Lines[0].LineTotal, "UI line total");
            Equal(2.02m, vm.SubTotal, "UI subtotal");
            Equal(2.02m, vm.Total, "UI total");
            vm.Lines[0].UnitPrice = 1.015m;
            Equal(2.03m, vm.SubTotal, "UI totals update after editing");
            vm.Lines[0].UnitPrice = 1.005m;

            var invalid = vm.ToEntity();
            invalid.Lines.First().UnitPrice = 1.0055m;
            try
            {
                await service.SaveInvoiceAsync(invalid, invalid.Lines);
                throw new Exception("Excess precision was accepted.");
            }
            catch (InvalidOperationException ex) when (ex.Message == InvoiceDesk.Resources.Strings.MessageInvoicePrecision)
            {
            }

            var entity = vm.ToEntity();
            await service.SaveInvoiceAsync(entity, entity.Lines);
            await using (var db = await factory.CreateDbContextAsync())
            {
                var saved = await db.Invoices.Include(i => i.Lines).SingleAsync(i => i.Id == draft.Id);
                Equal(2.02m, saved.SubTotal, "stored draft subtotal");
                foreach (var line in saved.Lines)
                {
                    Equal(1.005m, line.UnitPrice, "stored unit price");
                    Equal(1.01m, line.LineTotal, "stored line total");
                }
            }

            await service.IssueInvoiceAsync(draft.Id);
            await using (var db = await factory.CreateDbContextAsync())
            {
                var issued = await db.Invoices.Include(i => i.Lines).SingleAsync(i => i.Id == draft.Id);
                Equal(2.02m, issued.SubTotal, "issued subtotal");
                Equal(2.02m, issued.Total, "issued total");
                Equal("Original supplier address", issued.SupplierAddressSnapshot, "issued supplier snapshot");
                var company = await db.Companies.SingleAsync();
                company.Address = "Changed supplier address";
                company.Name = "Changed supplier";
                await db.SaveChangesAsync();
            }

            var originalPath = await pdf.ExportPdfAsync(draft.Id, Path.Combine(outputDirectory, "original.pdf"));
            var originalBytes = await File.ReadAllBytesAsync(originalPath);
            foreach (var stage in new[] { "calling EnsureCoreWebView2Async", "waiting for HTML navigation", "PDF export: printing to" })
            {
                using var cancellation = new CancellationTokenSource();
                var windowsBefore = Application.Current.Windows.Count;
                var cancelLogger = new CancelOnStageLogger(cancellation, stage);
                var cancelPdf = new PdfExportService(factory, renderer, config, cancelLogger);
                try
                {
                    await cancelPdf.ExportPdfAsync(draft.Id, originalPath,
                        regenerate: true, cancellationToken: cancellation.Token);
                    throw new Exception("Cancelled PDF export unexpectedly succeeded.");
                }
                catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
                {
                }

                if (!cancelLogger.StageReached)
                    throw new Exception($"The cancellation did not reach {stage}.");
                Equal(windowsBefore, Application.Current.Windows.Count, "host window cleanup after cancellation");
                if (!originalBytes.SequenceEqual(await File.ReadAllBytesAsync(originalPath)))
                    throw new Exception("Cancelled export modified the original PDF.");
            }

            var regeneratedPath = await pdf.ExportPdfAsync(draft.Id, Path.Combine(outputDirectory, "regenerated.pdf"), regenerate: true);
            var repeatedPath = await pdf.ExportPdfAsync(draft.Id, Path.Combine(outputDirectory, "repeated.pdf"), regenerate: true);
            foreach (var path in new[] { originalPath, regeneratedPath, repeatedPath })
            {
                using var document = new PdfDocument(new PdfReader(path));
                var text = string.Join("\n", Enumerable.Range(1, document.GetNumberOfPages())
                    .Select(page => PdfTextExtractor.GetTextFromPage(document.GetPage(page))));
                Contains(text, "Original supplier address", path);
                Contains(text, "1.005", path);
                Contains(text, "1.01", path);
                Contains(text, "2.02", path);
                if (text.Split("1.01", StringSplitOptions.None).Length - 1 < 2)
                    throw new Exception("PDF does not contain both rounded line totals.");
                if (text.Contains("Changed supplier address", StringComparison.Ordinal))
                    throw new Exception("PDF contains the changed supplier address.");
            }
            if (Directory.EnumerateFiles(outputDirectory, ".InvoiceDesk-*.pdf").Any())
                throw new Exception("A temporary PDF was left behind.");

            foreach (var documentType in new[] { InvoiceDocumentType.DebitNote, InvoiceDocumentType.CreditNote })
            {
                var note = await service.CreateDraftAsync(1, 1, documentType, "REF-1", DateTime.Today);
                var noteVm = InvoiceViewModel.FromEntity(note);
                noteVm.NoteReason = "Adjustment & correction";
                noteVm.Notes = "Separate general note";
                noteVm.InvoiceLanguage = "en";
                noteVm.Lines.Add(new InvoiceLineViewModel { Description = "Correction", Qty = 1, UnitPrice = 1, VatType = VatType.VatExempt });
                var noteEntity = noteVm.ToEntity();
                await service.SaveInvoiceAsync(noteEntity, noteEntity.Lines);
                await using (var db = await factory.CreateDbContextAsync())
                {
                    var savedNote = await db.Invoices.Include(i => i.Lines).SingleAsync(i => i.Id == note.Id);
                    Equal("Adjustment & correction", InvoiceViewModel.FromEntity(savedNote).NoteReason, "reopened draft reason");
                    Equal("Separate general note", savedNote.Notes, "general notes remain separate");
                }

                await service.IssueInvoiceAsync(note.Id);
                await using (var db = await factory.CreateDbContextAsync())
                {
                    var issuedNote = await db.Invoices.Include(i => i.Lines).SingleAsync(i => i.Id == note.Id);
                    Equal("Adjustment & correction", issuedNote.NoteReason, "issued note reason");
                    var company = await db.Companies.SingleAsync();
                    var html = renderer.RenderHtml(company, issuedNote, issuedNote.Lines.ToList(), System.Globalization.CultureInfo.GetCultureInfo("bg"));
                    Contains(html, "Основание за издаване на известието", "Bulgarian reason label");
                    Contains(html, "Adjustment &amp; correction", "escaped reason");
                }
                foreach (var regenerate in new[] { false, true })
                {
                    var path = await pdf.ExportPdfAsync(note.Id, Path.Combine(outputDirectory, $"{documentType}-{regenerate}.pdf"), regenerate: regenerate);
                    using var document = new PdfDocument(new PdfReader(path));
                    var text = string.Join("\n", Enumerable.Range(1, document.GetNumberOfPages())
                        .Select(page => PdfTextExtractor.GetTextFromPage(document.GetPage(page))));
                    Contains(text, "Reason for issuing the note", "note PDF label");
                    Contains(text, "Adjustment & correction", "note PDF reason");
                    Contains(text, "Separate general note", "note PDF general notes");
                }
            }

            var (negativeBase, negativeVat) = InvoiceAmounts.CalculateLine(1m, -1.005m, 0.2m, VatType.Domestic);
            Equal(-1.01m, negativeBase, "negative midpoint");
            Equal(-0.20m, negativeVat, "VAT on rounded base");
            Console.WriteLine("PASS: SQL migration/save/issue, PDF cancellation cleanup and repeated export, supplier snapshot, precision and rounding.");
        }
        finally
        {
            await using var db = await factory.CreateDbContextAsync();
            await db.Database.EnsureDeletedAsync();
        }
    }

    private static void Equal<T>(T expected, T actual, string name)
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual))
            throw new Exception($"{name}: expected {expected}, got {actual}");
    }

    private static void Contains(string text, string expected, string name)
    {
        if (!text.Contains(expected, StringComparison.Ordinal))
            throw new Exception($"{name}: missing '{expected}' in PDF text: {text}");
    }

    private sealed class TestFactory(DbContextOptions<AppDbContext> options) : IDbContextFactory<AppDbContext>
    {
        public AppDbContext CreateDbContext() => new(options);
    }

    private sealed class CancelOnStageLogger(CancellationTokenSource cancellation, string stage) : ILogger<PdfExportService>
    {
        public bool StageReached { get; private set; }

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            if (formatter(state, exception).Contains(stage, StringComparison.Ordinal))
            {
                StageReached = true;
                cancellation.Cancel();
            }
        }
    }
}
