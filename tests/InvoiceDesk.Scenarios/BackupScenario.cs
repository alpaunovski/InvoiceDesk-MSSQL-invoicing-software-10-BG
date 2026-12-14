using System.IO;
using InvoiceDesk.Data;
using InvoiceDesk.Helpers;
using InvoiceDesk.Models;
using InvoiceDesk.Rendering;
using InvoiceDesk.Services;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;

internal static class BackupScenario
{
    public static async Task RunAsync(string directory)
    {
        var databaseName = "InvoiceDeskBackupTest_" + Guid.NewGuid().ToString("N");
        var builder = new SqlConnectionStringBuilder
        {
            DataSource = @"(localdb)\MSSQLLocalDB",
            InitialCatalog = databaseName,
            IntegratedSecurity = true,
            TrustServerCertificate = true,
            ConnectTimeout = 90
        };
        var options = new DbContextOptionsBuilder<AppDbContext>().UseSqlServer(builder.ConnectionString).Options;
        IDbContextFactory<AppDbContext> factory = new TestFactory(options);
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:Default"] = builder.ConnectionString,
            ["Backup:Directory"] = directory,
            ["Pdf:OutputDirectory"] = directory
        }).Build();
        var initializer = new AppDbInitializer(factory, NullLogger<AppDbInitializer>.Instance);
        var backup = new DatabaseBackupService(config, NullLogger<DatabaseBackupService>.Instance);
        var archive = Path.Combine(directory, $"{databaseName}.zip");

        try
        {
            await initializer.InitializeAsync();
            await using (var db = await factory.CreateDbContextAsync())
            {
                var company = await db.Companies.SingleAsync();
                Equal(1, company.NextInvoiceNumber, "fresh installation numbering");
                company.InvoiceNumberPrefix = "TEST";
                company.NextInvoiceNumber = 41;
                db.Customers.Add(new Customer { Company = company, Name = "Backup customer", Address = "Backup address", CountryCode = "BG" });
                await db.SaveChangesAsync();
            }

            var context = new CompanyContext(factory, NullLogger<CompanyContext>.Instance);
            await context.SetCompanyAsync(1);
            var renderer = new InvoiceHtmlRenderer(new CurrencyDisplayOptions { DualCurrencyEnabled = false });
            var pdf = new PdfExportService(factory, renderer, config, NullLogger<PdfExportService>.Instance);
            var invoices = new InvoiceService(factory, context, pdf, NullLogger<InvoiceService>.Instance);
            var first = await invoices.CreateDraftAsync(1, 1);
            await invoices.SaveInvoiceAsync(first, new[] { new InvoiceLine { Description = "Restored line", Qty = 1, UnitPrice = 5, VatType = VatType.VatExempt } });
            var issued = await invoices.IssueInvoiceAsync(first.Id);
            Equal("TEST41", issued.InvoiceNumber, "first issued number");
            await backup.BackupToZipAsync(archive);

            await using (var db = await factory.CreateDbContextAsync())
                await db.Database.EnsureDeletedAsync();

            var dataPath = Path.Combine(directory, databaseName + "-target.mdf");
            var logPath = Path.Combine(directory, databaseName + "-target.ldf");
            var master = new SqlConnectionStringBuilder(builder.ConnectionString) { InitialCatalog = "master" };
            await using (var connection = new SqlConnection(master.ConnectionString))
            {
                await connection.OpenAsync();
                await using var command = connection.CreateCommand();
                command.CommandText = $"CREATE DATABASE [{databaseName}] ON PRIMARY (NAME = N'{databaseName}', FILENAME = N'{Escape(dataPath)}') LOG ON (NAME = N'{databaseName}_log', FILENAME = N'{Escape(logPath)}')";
                await command.ExecuteNonQueryAsync();
            }
            await initializer.InitializeAsync();
            await backup.RestoreFromZipAsync(archive);
            await initializer.InitializeAsync();

            await using (var db = await factory.CreateDbContextAsync())
            {
                var restored = await db.Invoices.Include(i => i.Lines).SingleAsync();
                Equal("TEST41", restored.InvoiceNumber, "restored invoice number");
                Equal("Restored line", restored.Lines.Single().Description, "restored line");
                if (restored.IssuedPdf == null || restored.IssuedPdf.Length == 0)
                    throw new Exception("Restored invoice PDF is missing.");
                Equal(42, (await db.Companies.SingleAsync()).NextInvoiceNumber, "restored counter");
                var physical = await db.Database.SqlQueryRaw<string>("SELECT physical_name AS Value FROM sys.database_files WHERE type = 0").SingleAsync();
                Equal(dataPath, physical, "restore uses destination data path");
            }

            var next = await invoices.CreateDraftAsync(1, 1);
            await invoices.SaveInvoiceAsync(next, new[] { new InvoiceLine { Description = "Next line", Qty = 1, UnitPrice = 2, VatType = VatType.VatExempt } });
            var nextIssued = await invoices.IssueInvoiceAsync(next.Id);
            Equal("TEST42", nextIssued.InvoiceNumber, "number after restore");
            Console.WriteLine("PASS: clean database, portable backup/restore, old invoice/PDF and next invoice number.");
        }
        finally
        {
            await using var db = await factory.CreateDbContextAsync();
            await db.Database.EnsureDeletedAsync();
        }
    }

    private static string Escape(string value) => value.Replace("'", "''");

    private static void Equal<T>(T expected, T actual, string name)
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual))
            throw new Exception($"{name}: expected {expected}, got {actual}");
    }

    private sealed class TestFactory(DbContextOptions<AppDbContext> options) : IDbContextFactory<AppDbContext>
    {
        public AppDbContext CreateDbContext() => new(options);
    }
}
