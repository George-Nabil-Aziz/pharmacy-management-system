using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Pharmacy.Modules.Inventory.Contracts;
using Pharmacy.Modules.Procurement.Infrastructure.Endpoints;
using Pharmacy.Modules.Procurement.Infrastructure.Orders;
using Pharmacy.Modules.Procurement.Infrastructure.Invoices;
using Pharmacy.Modules.Procurement.Infrastructure.Receipts;
using Pharmacy.Modules.Procurement.Infrastructure.SupplierReturns;
using Pharmacy.Modules.Procurement.Infrastructure.Suppliers;

namespace Pharmacy.Modules.Procurement.Infrastructure;

/// <summary>Registers the Procurement module: its services and its endpoints.</summary>
public static class ProcurementModule
{
    public static IServiceCollection AddProcurementModule(this IServiceCollection services)
        => services
            .AddSingleton<SupplierService>()
            .AddSingleton<SupplierContactService>()
            .AddSingleton<ReceiptReader>()
            .AddSingleton<ReceiptDraftService>()
            .AddSingleton<ReceiptPostingService>()
            .AddSingleton<ReceiptQueries>()
            .AddSingleton<IStockDocumentNumbers, ReceiptNumbers>()
            .AddSingleton<PurchaseHistory>()
            .AddSingleton<PurchaseOrderReader>()
            .AddSingleton<PurchaseOrderDraftService>()
            .AddSingleton<PurchaseOrderWorkflow>()
            .AddSingleton<PurchaseOrderQueries>()
            .AddSingleton<SupplierReturnQueries>()
            .AddSingleton<SupplierReturnService>()
            .AddSingleton<IStockDocumentNumbers, SupplierReturnNumbers>()
            .AddSingleton<InvoiceReader>()
            .AddSingleton<InvoiceDraftService>()
            .AddSingleton<InvoicePostingService>()
            .AddSingleton<InvoiceQueries>();

    public static IEndpointRouteBuilder MapProcurementEndpoints(this IEndpointRouteBuilder app)
        => app.MapSupplierEndpoints().MapReceiptEndpoints().MapPurchaseOrderEndpoints().MapSupplierReturnEndpoints().MapInvoiceEndpoints();
}
