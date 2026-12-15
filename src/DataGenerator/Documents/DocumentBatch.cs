using DataGenerator.Rows;
using Microsoft.Data.SqlClient;

namespace DataGenerator.Documents;

/// <summary>
/// IDs handed out by the generator (KeepIdentity). One counter per IDENTITY column, kept across
/// batches. On a fresh tenant DB every counter starts at 1, like SQL would.
/// </summary>
public sealed class IdCounters
{
    private long _document, _reqLine, _poLine, _grLine, _invLine, _conLine, _clause;

    public long NextDocument() => ++_document;
    public long NextReqLine() => ++_reqLine;
    public long NextPoLine() => ++_poLine;
    public long NextGrLine() => ++_grLine;
    public long NextInvLine() => ++_invLine;
    public long NextConLine() => ++_conLine;
    public long NextClause() => ++_clause;
}

/// <summary>
/// One batch of complete documents (whole chains only) held in memory, then written in ONE
/// transaction: all 16 tables commit together or not at all, so a crash never leaves half a chain.
/// Tables are written parents first (foreign keys stay ON).
/// </summary>
public sealed class DocumentBatch
{
    public List<DocumentRow> Documents { get; } = [];
    public List<DocumentStakeholderRow> Stakeholders { get; } = [];
    public List<DocumentCategoryRow> Categories { get; } = [];
    public List<DocumentOrganisationRow> Organisations { get; } = [];
    public List<DocumentRegionRow> Regions { get; } = [];

    public List<ContractRow> Contracts { get; } = [];
    public List<ContractLineRow> ContractLines { get; } = [];
    public List<ContractClauseRow> ContractClauses { get; } = [];
    public List<RequisitionRow> Requisitions { get; } = [];
    public List<RequisitionLineRow> RequisitionLines { get; } = [];
    public List<PurchaseOrderRow> PurchaseOrders { get; } = [];
    public List<PurchaseOrderLineRow> PurchaseOrderLines { get; } = [];
    public List<GoodsReceiptRow> GoodsReceipts { get; } = [];
    public List<GoodsReceiptLineRow> GoodsReceiptLines { get; } = [];
    public List<InvoiceRow> Invoices { get; } = [];
    public List<InvoiceLineRow> InvoiceLines { get; } = [];

    public int DocumentCount => Documents.Count;

    public int RowCount =>
        Documents.Count + Stakeholders.Count + Categories.Count + Organisations.Count + Regions.Count +
        Contracts.Count + ContractLines.Count + ContractClauses.Count +
        Requisitions.Count + RequisitionLines.Count + PurchaseOrders.Count + PurchaseOrderLines.Count +
        GoodsReceipts.Count + GoodsReceiptLines.Count + Invoices.Count + InvoiceLines.Count;

    /// <summary>Writes everything in one transaction, then empties the batch. Returns rows written.</summary>
    public async Task<int> WriteAsync(string connectionString)
    {
        int rows = RowCount;
        if (rows == 0) return 0;

        await using var conn = new SqlConnection(connectionString);
        await conn.OpenAsync();
        using var tx = conn.BeginTransaction();   // not committed = rolled back when disposed

        // Parents first: Document -> its links -> headers -> lines (contract before PO, REQ before PO, PO before GR/INV).
        await BulkWriter.WriteAsync(conn, tx, "dbo.Document", Documents);
        await BulkWriter.WriteAsync(conn, tx, "dbo.Document_Stakeholder", Stakeholders);
        await BulkWriter.WriteAsync(conn, tx, "dbo.Document_Category", Categories);
        await BulkWriter.WriteAsync(conn, tx, "dbo.Document_Organisation", Organisations);
        await BulkWriter.WriteAsync(conn, tx, "dbo.Document_Region", Regions);
        await BulkWriter.WriteAsync(conn, tx, "dbo.Contract", Contracts);
        await BulkWriter.WriteAsync(conn, tx, "dbo.ContractLine", ContractLines);
        await BulkWriter.WriteAsync(conn, tx, "dbo.ContractClause", ContractClauses);
        await BulkWriter.WriteAsync(conn, tx, "dbo.Requisition", Requisitions);
        await BulkWriter.WriteAsync(conn, tx, "dbo.RequisitionLine", RequisitionLines);
        await BulkWriter.WriteAsync(conn, tx, "dbo.PurchaseOrder", PurchaseOrders);
        await BulkWriter.WriteAsync(conn, tx, "dbo.PurchaseOrderLine", PurchaseOrderLines);
        await BulkWriter.WriteAsync(conn, tx, "dbo.GoodsReceipt", GoodsReceipts);
        await BulkWriter.WriteAsync(conn, tx, "dbo.GoodsReceiptLine", GoodsReceiptLines);
        await BulkWriter.WriteAsync(conn, tx, "dbo.Invoice", Invoices);
        await BulkWriter.WriteAsync(conn, tx, "dbo.InvoiceLine", InvoiceLines);

        tx.Commit();
        Clear();
        return rows;
    }

    private void Clear()
    {
        Documents.Clear(); Stakeholders.Clear(); Categories.Clear(); Organisations.Clear(); Regions.Clear();
        Contracts.Clear(); ContractLines.Clear(); ContractClauses.Clear();
        Requisitions.Clear(); RequisitionLines.Clear(); PurchaseOrders.Clear(); PurchaseOrderLines.Clear();
        GoodsReceipts.Clear(); GoodsReceiptLines.Clear(); Invoices.Clear(); InvoiceLines.Clear();
    }
}
