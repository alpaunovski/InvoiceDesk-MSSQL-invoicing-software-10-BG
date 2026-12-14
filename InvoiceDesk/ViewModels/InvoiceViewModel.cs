using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using InvoiceDesk.Helpers;
using InvoiceDesk.Models;

namespace InvoiceDesk.ViewModels;

public partial class InvoiceViewModel : ObservableObject
{
    private readonly HashSet<InvoiceLineViewModel> observedLines = new();

    public InvoiceViewModel()
    {
        AttachLines(Lines);
    }

    [ObservableProperty]
    private int id;

    [ObservableProperty]
    private int companyId;

    [ObservableProperty]
    private int customerId;

    [ObservableProperty]
    private string invoiceNumber = string.Empty;

    [ObservableProperty]
    private DateTime issueDate = DateTime.Today;

    [ObservableProperty]
    private InvoiceStatus status = InvoiceStatus.Draft;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsInvoice))]
    [NotifyPropertyChangedFor(nameof(IsDebitNote))]
    [NotifyPropertyChangedFor(nameof(IsCreditNote))]
    [NotifyPropertyChangedFor(nameof(RequiresRefInvoice))]
    private InvoiceDocumentType documentType = InvoiceDocumentType.Invoice;

    [ObservableProperty]
    private string? refInvoiceNumber;

    [ObservableProperty]
    private DateTime? refInvoiceDate;

    [ObservableProperty]
    private string? noteReason;

    [ObservableProperty]
    private string invoiceLanguage = "en";

    [ObservableProperty]
    private string currency = "BGN";

    [ObservableProperty]
    private decimal subTotal;

    [ObservableProperty]
    private decimal taxTotal;

    [ObservableProperty]
    private decimal total;

    [ObservableProperty]
    private string customerNameSnapshot = string.Empty;

    [ObservableProperty]
    private string customerAddressSnapshot = string.Empty;

    [ObservableProperty]
    private string customerVatSnapshot = string.Empty;

    [ObservableProperty]
    private string? notes;

    [ObservableProperty]
    private ObservableCollection<InvoiceLineViewModel> lines = new();

    public bool IsDraft => Status == InvoiceStatus.Draft;
    public bool IsIssued => Status == InvoiceStatus.Issued;
    public bool IsInvoice => DocumentType == InvoiceDocumentType.Invoice;
    public bool IsDebitNote => DocumentType == InvoiceDocumentType.DebitNote;
    public bool IsCreditNote => DocumentType == InvoiceDocumentType.CreditNote;
    public bool RequiresRefInvoice => DocumentType == InvoiceDocumentType.DebitNote || DocumentType == InvoiceDocumentType.CreditNote;

    partial void OnLinesChanging(ObservableCollection<InvoiceLineViewModel> value)
    {
        Lines.CollectionChanged -= OnLinesCollectionChanged;
        foreach (var line in observedLines)
        {
            line.PropertyChanged -= OnLinePropertyChanged;
        }
        observedLines.Clear();
    }

    partial void OnLinesChanged(ObservableCollection<InvoiceLineViewModel> value) => AttachLines(value);

    private void AttachLines(ObservableCollection<InvoiceLineViewModel> collection)
    {
        collection.CollectionChanged += OnLinesCollectionChanged;
        SyncLineSubscriptions();
    }

    private void OnLinesCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        SyncLineSubscriptions();
        RecalculateTotals();
    }

    private void SyncLineSubscriptions()
    {
        foreach (var line in observedLines.Except(Lines).ToList())
        {
            line.PropertyChanged -= OnLinePropertyChanged;
            observedLines.Remove(line);
        }
        foreach (var line in Lines)
        {
            if (observedLines.Add(line))
            {
                line.PropertyChanged += OnLinePropertyChanged;
            }
        }
    }

    private void OnLinePropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(InvoiceLineViewModel.Qty) or nameof(InvoiceLineViewModel.UnitPrice)
            or nameof(InvoiceLineViewModel.TaxRate) or nameof(InvoiceLineViewModel.VatType))
        {
            RecalculateTotals();
        }
    }

    public void RecalculateTotals(bool normalizeTaxRates = false)
    {
        decimal subtotal = 0m;
        decimal tax = 0m;
        foreach (var line in Lines)
        {
            var normalizedRate = line.TaxRate > 1m
                ? Math.Round(line.TaxRate / 100m, 4, MidpointRounding.AwayFromZero)
                : Math.Max(line.TaxRate, 0m);
            if (normalizeTaxRates && line.TaxRate != normalizedRate)
            {
                line.TaxRate = normalizedRate;
            }

            var (baseAmount, vat) = InvoiceAmounts.CalculateLine(line.Qty, line.UnitPrice, normalizedRate, line.VatType);
            line.LineTotal = baseAmount + vat;
            subtotal += baseAmount;
            tax += vat;
        }

        SubTotal = subtotal;
        TaxTotal = tax;
        Total = subtotal + tax;
    }

    public static InvoiceViewModel FromEntity(Invoice invoice)
    {
        return new InvoiceViewModel
        {
            Id = invoice.Id,
            CompanyId = invoice.CompanyId,
            CustomerId = invoice.CustomerId,
            InvoiceNumber = invoice.InvoiceNumber,
            IssueDate = invoice.IssueDate,
            Status = invoice.Status,
            DocumentType = invoice.DocumentType,
            RefInvoiceNumber = invoice.RefInvoiceNumber,
            RefInvoiceDate = invoice.RefInvoiceDate,
            NoteReason = invoice.NoteReason,
            InvoiceLanguage = string.IsNullOrWhiteSpace(invoice.InvoiceLanguage) ? "en" : invoice.InvoiceLanguage,
            Currency = CurrencyHelper.NormalizeCurrencyOrDefault(invoice.Currency),
            SubTotal = invoice.SubTotal,
            TaxTotal = invoice.TaxTotal,
            Total = invoice.Total,
            CustomerNameSnapshot = invoice.CustomerNameSnapshot,
            CustomerAddressSnapshot = invoice.CustomerAddressSnapshot,
            CustomerVatSnapshot = invoice.CustomerVatSnapshot,
            Notes = invoice.Notes,
            Lines = new ObservableCollection<InvoiceLineViewModel>(invoice.Lines.Select(InvoiceLineViewModel.FromEntity))
        };
    }

    public Invoice ToEntity()
    {
        return new Invoice
        {
            Id = Id,
            CompanyId = CompanyId,
            CustomerId = CustomerId,
            InvoiceNumber = InvoiceNumber,
            IssueDate = IssueDate,
            Status = Status,
            DocumentType = DocumentType,
            RefInvoiceNumber = RefInvoiceNumber,
            RefInvoiceDate = RefInvoiceDate,
            NoteReason = NoteReason,
            InvoiceLanguage = string.IsNullOrWhiteSpace(InvoiceLanguage) ? "en" : InvoiceLanguage,
            Currency = CurrencyHelper.NormalizeCurrencyOrDefault(Currency),
            SubTotal = SubTotal,
            TaxTotal = TaxTotal,
            Total = Total,
            CustomerNameSnapshot = CustomerNameSnapshot,
            CustomerAddressSnapshot = CustomerAddressSnapshot,
            CustomerVatSnapshot = CustomerVatSnapshot,
            Notes = Notes,
            Lines = Lines.Select(l => l.ToEntity(CompanyId)).ToList()
        };
    }
}
