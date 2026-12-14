using InvoiceDesk.Models;

namespace InvoiceDesk.Helpers;

public static class InvoiceAmounts
{
    public static (decimal Base, decimal Vat) CalculateLine(decimal quantity, decimal unitPrice, decimal taxRate, VatType vatType)
    {
        var lineBase = Math.Round(quantity * unitPrice, 2, MidpointRounding.AwayFromZero);
        var vat = vatType == VatType.Domestic
            ? Math.Round(lineBase * taxRate, 2, MidpointRounding.AwayFromZero)
            : 0m;
        return (lineBase, vat);
    }
}
