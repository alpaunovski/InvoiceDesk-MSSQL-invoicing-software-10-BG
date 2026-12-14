using InvoiceDesk.Data;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace InvoiceDesk.Migrations;

[DbContext(typeof(AppDbContext))]
[Migration("20261214000000_AddSupplierSnapshotsAndUnitPricePrecision")]
public partial class AddSupplierSnapshotsAndUnitPricePrecision : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AlterColumn<decimal>(
            name: "UnitPrice", table: "InvoiceLines", type: "decimal(19,3)", precision: 19, scale: 3,
            nullable: false, oldClrType: typeof(decimal), oldType: "decimal(18,2)", oldPrecision: 18, oldScale: 2);

        migrationBuilder.AddColumn<string>(name: "SupplierNameSnapshot", table: "Invoices", type: "nvarchar(200)", maxLength: 200, nullable: true);
        migrationBuilder.AddColumn<string>(name: "SupplierAddressSnapshot", table: "Invoices", type: "nvarchar(400)", maxLength: 400, nullable: true);
        migrationBuilder.AddColumn<string>(name: "SupplierCountryCodeSnapshot", table: "Invoices", type: "nvarchar(8)", maxLength: 8, nullable: true);
        migrationBuilder.AddColumn<string>(name: "SupplierVatNumberSnapshot", table: "Invoices", type: "nvarchar(50)", maxLength: 50, nullable: true);
        migrationBuilder.AddColumn<string>(name: "SupplierEikSnapshot", table: "Invoices", type: "nvarchar(13)", maxLength: 13, nullable: true);
        migrationBuilder.AddColumn<string>(name: "SupplierBankIbanSnapshot", table: "Invoices", type: "nvarchar(64)", maxLength: 64, nullable: true);
        migrationBuilder.AddColumn<string>(name: "SupplierBankBicSnapshot", table: "Invoices", type: "nvarchar(32)", maxLength: 32, nullable: true);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(name: "SupplierNameSnapshot", table: "Invoices");
        migrationBuilder.DropColumn(name: "SupplierAddressSnapshot", table: "Invoices");
        migrationBuilder.DropColumn(name: "SupplierCountryCodeSnapshot", table: "Invoices");
        migrationBuilder.DropColumn(name: "SupplierVatNumberSnapshot", table: "Invoices");
        migrationBuilder.DropColumn(name: "SupplierEikSnapshot", table: "Invoices");
        migrationBuilder.DropColumn(name: "SupplierBankIbanSnapshot", table: "Invoices");
        migrationBuilder.DropColumn(name: "SupplierBankBicSnapshot", table: "Invoices");

        migrationBuilder.AlterColumn<decimal>(
            name: "UnitPrice", table: "InvoiceLines", type: "decimal(18,2)", precision: 18, scale: 2,
            nullable: false, oldClrType: typeof(decimal), oldType: "decimal(19,3)", oldPrecision: 19, oldScale: 3);
    }
}
