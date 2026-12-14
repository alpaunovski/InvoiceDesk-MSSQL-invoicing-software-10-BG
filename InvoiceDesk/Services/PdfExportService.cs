using System.IO;
using System.Windows;
using System.Runtime.InteropServices;
using System.Windows.Controls;
using System.Globalization;
using InvoiceDesk.Data;
using InvoiceDesk.Helpers;
using InvoiceDesk.Models;
using InvoiceDesk.Rendering;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace InvoiceDesk.Services;

/// <summary>
/// Generates issued-invoice PDFs using WebView2 and persists the binary to the database for reuse.
/// </summary>
public class PdfExportService
{
    private static readonly TimeSpan WebViewTimeout = TimeSpan.FromSeconds(90);
    private readonly IDbContextFactory<AppDbContext> _dbFactory;
    private readonly InvoiceHtmlRenderer _renderer;
    private readonly IConfiguration _configuration;
    private readonly ILogger<PdfExportService> _logger;

    public PdfExportService(IDbContextFactory<AppDbContext> dbFactory, InvoiceHtmlRenderer renderer, IConfiguration configuration, ILogger<PdfExportService> logger)
    {
        _dbFactory = dbFactory;
        _renderer = renderer;
        _configuration = configuration;
        _logger = logger;
    }

    /// <summary>
    /// Generates (or rehydrates) the PDF for an issued invoice, writing to disk and storing bytes in the DB.
    /// </summary>
    public async Task<string> ExportPdfAsync(int invoiceId, string? targetPath = null, bool regenerate = false, CancellationToken cancellationToken = default)
    {
        await using var db = await _dbFactory.CreateDbContextAsync(cancellationToken);
        var invoice = await db.Invoices
            .Include(i => i.Lines)
            .Include(i => i.Company)
            .Include(i => i.Customer)
            .FirstOrDefaultAsync(i => i.Id == invoiceId, cancellationToken);

        if (invoice == null)
        {
            throw new InvalidOperationException("Invoice not found");
        }

        if (invoice.IssuedAtUtc == null)
        {
            throw new InvalidOperationException("Only issued invoices can be exported");
        }

        _logger.LogInformation("Export PDF requested for invoice {InvoiceId}", invoiceId);

        // Resolve output path (allow override), ensure directory exists and is writable.
        var outputDir = targetPath != null ? AppPaths.ResolvePath(Path.GetDirectoryName(targetPath)!) : GetOutputDirectory();
        Directory.CreateDirectory(outputDir);

        var fileName = targetPath != null ? Path.GetFileName(targetPath) : (invoice.IssuedPdfFileName ?? $"Invoice-{invoice.InvoiceNumber}.pdf");
        var outputPath = Path.Combine(outputDir, fileName);

        if (invoice.IssuedPdf != null && !regenerate)
        {
            // Reuse stored bytes instead of regenerating when available.
            await File.WriteAllBytesAsync(outputPath, invoice.IssuedPdf, cancellationToken);
            return outputPath;
        }

        try
        {
            if (invoice.SupplierNameSnapshot == null)
            {
                throw new InvalidOperationException(InvoiceDesk.Resources.Strings.MessageHistoricalSupplierUnavailable);
            }

            var invoiceCulture = new CultureInfo(string.IsNullOrWhiteSpace(invoice.InvoiceLanguage) ? "en" : invoice.InvoiceLanguage);
            var supplier = new Company
            {
                Name = invoice.SupplierNameSnapshot,
                Address = invoice.SupplierAddressSnapshot!,
                CountryCode = invoice.SupplierCountryCodeSnapshot!,
                VatNumber = invoice.SupplierVatNumberSnapshot!,
                Eik = invoice.SupplierEikSnapshot,
                BankIban = invoice.SupplierBankIbanSnapshot!,
                BankBic = invoice.SupplierBankBicSnapshot!,
                LogoPath = invoice.Company?.LogoPath
            };
            var html = _renderer.RenderHtml(supplier, invoice, invoice.Lines.ToList(), invoiceCulture);
            var bytes = await GeneratePdfBytesAsync(html, outputPath, cancellationToken);

            invoice.IssuedPdf = bytes;
            invoice.IssuedPdfFileName = fileName;
            invoice.IssuedPdfSha256 = HashHelper.ComputeSha256(bytes);
            invoice.IssuedPdfCreatedAtUtc = DateTime.UtcNow;

            await db.SaveChangesAsync(cancellationToken);
            _logger.LogInformation("Exported PDF for invoice {InvoiceId} to {Path}", invoiceId, outputPath);
            return outputPath;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Export PDF failed for invoice {InvoiceId}", invoiceId);
            throw;
        }
    }

    /// <summary>
    /// Regenerates the issued PDF and stores it; used right after issuing to guarantee a binary copy exists.
    /// </summary>
    public Task<string> GenerateAndStoreIssuedPdfAsync(int invoiceId, CancellationToken cancellationToken = default)
    {
        return ExportPdfAsync(invoiceId, null, true, cancellationToken);
    }

    private string GetOutputDirectory()
    {
        var configured = _configuration.GetSection("Pdf")?["OutputDirectory"];
        var targetDir = !string.IsNullOrWhiteSpace(configured) ? configured : "Exports";
        return AppPaths.ResolvePath(targetDir);
    }

    /// <summary>
    /// Renders HTML to PDF via a hidden WebView2 control, enforcing timeouts to avoid UI hangs.
    /// </summary>
    private async Task<byte[]> GeneratePdfBytesAsync(string html, string filePath, CancellationToken cancellationToken)
    {
        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher == null)
        {
            throw new InvalidOperationException("No WPF dispatcher available");
        }

        return await dispatcher.InvokeAsync(async () =>
        {
            _logger.LogInformation("PDF export: initializing WebView2");
            var diag = BuildWebView2Diagnostics();
            var availableVersion = CoreWebView2Environment.GetAvailableBrowserVersionString();
            if (string.IsNullOrWhiteSpace(availableVersion))
            {
                var message = $"WebView2 runtime not available. Install the Microsoft Edge WebView2 runtime for this architecture. Diagnostics: {diag}";
                _logger.LogError(message);
                throw new InvalidOperationException(message);
            }

            _logger.LogInformation("PDF export: WebView2 runtime version {Version}. {Diag}", availableVersion, diag);
            var userData = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "InvoiceDesk", "WebView2");
            Directory.CreateDirectory(userData);
            CoreWebView2Environment environment;
            try
            {
                // Keep a dedicated user data folder so the runtime can initialize in a service-like context.
                var environmentTask = CoreWebView2Environment.CreateAsync(userDataFolder: userData);
                await WaitForStageAsync(environmentTask, "WebView2 environment creation", cancellationToken);
                environment = await environmentTask;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "PDF export: failed to create WebView2 environment (userData: {UserData})", userData);
                throw;
            }

            // WebView2 needs a visible, sized visual tree even though the host stays off-screen.
            var hostWindow = new Window
            {
                Width = 1240,
                Height = 1754,
                Left = SystemParameters.VirtualScreenLeft - 1340,
                Top = SystemParameters.VirtualScreenTop - 1854,
                WindowStartupLocation = WindowStartupLocation.Manual,
                ShowActivated = false,
                ShowInTaskbar = false,
                WindowStyle = WindowStyle.None,
                Content = new Grid()
            };

            var webView = new WebView2
            {
                Width = 1240,
                Height = 1754
            };
            var temporaryPdfPath = Path.Combine(Path.GetDirectoryName(filePath)!, $".InvoiceDesk-{Guid.NewGuid():N}.pdf");

            try
            {
                ((Grid)hostWindow.Content!).Children.Add(webView);
                hostWindow.Show();
                webView.CoreWebView2InitializationCompleted += (_, args) =>
                {
                    if (args.IsSuccess)
                    {
                        _logger.LogInformation("PDF export: CoreWebView2InitializationCompleted success");
                    }
                    else
                    {
                        _logger.LogError(args.InitializationException, "PDF export: CoreWebView2InitializationCompleted failed");
                    }
                };

                _logger.LogInformation("PDF export: calling EnsureCoreWebView2Async");
                var ensureCoreTask = webView.EnsureCoreWebView2Async(environment);
                await WaitForStageAsync(ensureCoreTask, "WebView2 initialization", cancellationToken);
                _logger.LogInformation("PDF export: WebView2 ready (userData: {UserData})", userData);

                if (webView.CoreWebView2 == null)
                {
                    var state = $"CoreWebView2 null after EnsureCoreWebView2Async. Environment: {environment.BrowserVersionString}; userData: {userData}";
                    throw new InvalidOperationException(state);
                }

                // Track navigation so we only print once HTML is fully loaded.
                var navigationCompleted = new TaskCompletionSource<bool>();
                webView.NavigationCompleted += (_, args) =>
                {
                    if (args.IsSuccess)
                    {
                        navigationCompleted.TrySetResult(true);
                    }
                    else
                    {
                        navigationCompleted.TrySetException(new InvalidOperationException($"Navigation failed: {args.WebErrorStatus}"));
                    }
                };

                webView.NavigateToString(html);
                _logger.LogInformation("PDF export: waiting for HTML navigation");
                await WaitForStageAsync(navigationCompleted.Task, "PDF navigation", cancellationToken);
                _logger.LogInformation("PDF export: navigation complete");

                var settings = webView.CoreWebView2.Environment.CreatePrintSettings();
                settings.ShouldPrintBackgrounds = true;
                settings.ShouldPrintSelectionOnly = false;
                settings.ShouldPrintHeaderAndFooter = false;
                settings.MarginBottom = 0.5;
                settings.MarginTop = 0.5;
                settings.MarginLeft = 0.5;
                settings.MarginRight = 0.5;

                _logger.LogInformation("PDF export: printing to {Path}", filePath);
                var printTask = webView.CoreWebView2.PrintToPdfAsync(temporaryPdfPath, settings);
                await WaitForStageAsync(printTask, "PDF printing", cancellationToken);
                if (!await printTask)
                {
                    throw new InvalidOperationException("PDF export: WebView2 could not print the PDF.");
                }
                _logger.LogInformation("PDF export: print complete");

                var bytes = await File.ReadAllBytesAsync(temporaryPdfPath, cancellationToken);
                cancellationToken.ThrowIfCancellationRequested();
                File.Move(temporaryPdfPath, filePath, overwrite: true);
                _logger.LogInformation("PDF export: read back {Length} bytes", bytes.Length);
                return bytes;
            }
            finally
            {
                try
                {
                    webView.Dispose();
                }
                finally
                {
                    try
                    {
                        hostWindow.Close();
                    }
                    finally
                    {
                        if (File.Exists(temporaryPdfPath))
                        {
                            File.Delete(temporaryPdfPath);
                        }
                    }
                }
            }
        }).Task.Unwrap();
    }

    private static async Task WaitForStageAsync(Task task, string stage, CancellationToken cancellationToken)
    {
        try
        {
            await task.WaitAsync(WebViewTimeout, cancellationToken);
        }
        catch (TimeoutException ex)
        {
            throw new TimeoutException($"PDF export: {stage} timed out after {WebViewTimeout.TotalSeconds:0}s.", ex);
        }
    }

    private static string BuildWebView2Diagnostics()
    {
        var procArch = RuntimeInformation.ProcessArchitecture;
        var osArch = RuntimeInformation.OSArchitecture;
        return $"ProcessArch={procArch}, OSArch={osArch}, Is64BitProcess={Environment.Is64BitProcess}";
    }
}
