using DataGenerator.Documents;
using DataGenerator.Rows;

namespace DataGenerator.Generators;

/// <summary>
/// The 188 planted leak-test documents (docs/test-data.md section 6): 155 POs, 8 invoices,
/// 25 contracts, all in the ZZ-Test branch. No randomness. Written BEFORE the random documents,
/// so their DocumentIds are always 1..188, whatever --docs is.
/// Codes use the reserved range (900001+) and are final: the post-load renumber skips them.
/// PostLoad compares every group with the specification (count, mappings, creator, stakeholders).
/// </summary>
public static class PlantedDocuments
{
    private const string SupplierName = "ZZ Test Supplier";
    private const decimal Amount = 1000m;
    private static readonly DateTime Day = new(2026, 6, 1);
    private static readonly DateTime CreatedOn = Day.AddHours(9);   // UTC

    /// <summary>One row of the tables in test-data.md section 6. Org = null: mapping left out on purpose.</summary>
    private sealed record Group(
        string Code, DocType Type, int Count, int Category, int? Org, int Region,
        long Creator = PlantedUsers.Planter, long? Stakeholder = null);

    public static async Task RunAsync(TenantContext tenant, GeneratedData data, IdCounters ids)
    {
        if (tenant.DatabaseName != "Tenant_Acme")
        {
            Console.WriteLine("  none (planted documents exist only in Tenant_Acme)");
            return;
        }

        int supplierId = data.SupplierIds.Max() + 1;   // not added to data.SupplierIds: random documents never use it
        var conn = DbConnections.ForDatabase(tenant.DatabaseName);
        await BulkWriter.WriteAsync(conn, "dbo.Supplier", new[] { new SupplierRow(supplierId, SupplierName) });

        var batch = new DocumentBatch();
        var nextCode = new Dictionary<DocType, int>();
        long firstId = 0, lastId = 0;
        foreach (var g in Groups(data))
            for (int i = 1; i <= g.Count; i++)
            {
                lastId = AddDocument(batch, ids, tenant.TenantId, g, $"ZZ-{g.Code}-{i:D3}", nextCode, supplierId);
                if (firstId == 0) firstId = lastId;
            }

        int pos = batch.PurchaseOrders.Count, invoices = batch.Invoices.Count, contracts = batch.Contracts.Count;
        await batch.WriteAsync(conn);   // one transaction
        Console.WriteLine($"  {pos + invoices + contracts} docs: {pos} POs, {invoices} invoices, {contracts} contracts (DocumentIds {firstId}..{lastId})");
    }

    private static List<Group> Groups(GeneratedData data)
    {
        ZzTestNodes c = data.ZzCategory, o = data.ZzOrg, r = data.ZzRegion;
        const DocType PO = DocType.PurchaseOrder, INV = DocType.Invoice, CON = DocType.Contract;
        return
        [
            //   code   type count category org    region
            new("P01", PO,  40,  c.A,     o.A,   r.A),
            new("P02", PO,  10,  c.A1,    o.A1,  r.A1),                                              // child of A
            new("P03", PO,   5,  c.A1a,   o.A1a, r.A1a),                                             // grandchild of A
            new("P04", PO,   5,  c.Zz,    o.Zz,  r.Zz),                                              // parent of A
            new("P05", PO,  25,  c.A,     o.B,   r.A),                                               // wrong org
            new("P06", PO,   8,  c.A,     null,  r.A),                                               // missing org mapping
            new("P07", PO,  12,  c.B,     o.B,   r.B),
            new("P08", PO,   9,  c.B1,    o.B1,  r.B1),
            new("P09", PO,   4,  c.B1a,   o.B1a, r.B1a),
            new("P10", PO,   7,  c.B2,    o.B2,  r.B2),
            new("P11", PO,  12,  c.B2,    o.B2,  r.B2, Creator: PlantedUsers.SemiUser),
            new("P12", PO,   5,  c.B2,    o.B2,  r.B2, Stakeholder: PlantedUsers.SemiUser),
            new("P13", PO,   3,  c.B2,    o.B2,  r.B2, Creator: PlantedUsers.NoActivityUser),
            new("P14", PO,   6,  c.B2,    o.B2,  r.B2, Creator: PlantedUsers.RestrictedBuyer),
            new("P15", PO,   4,  c.B2,    o.B2,  r.B2, Creator: PlantedUsers.MissingGrantBuyer),

            new("I01", INV,  6,  c.A,     o.A,   r.A),
            new("I02", INV,  2,  c.B2,    o.B2,  r.B2, Creator: PlantedUsers.PoOnlyUser),

            new("C01", CON,  5,  c.A,     o.A,   r.B1),
            new("C02", CON,  3,  c.A,     o.A,   r.B1a),
            new("C03", CON,  4,  c.A,     o.A,   r.B),
            new("C04", CON,  2,  c.A,     o.A,   r.Zz),
            new("C05", CON,  6,  c.A,     o.A,   r.B2),
            new("C06", CON,  5,  c.A,     o.A,   r.A),
        ];
    }

    private static long AddDocument(DocumentBatch b, IdCounters ids, int tenantId, Group g, string name,
                                    Dictionary<DocType, int> nextCode, int supplierId)
    {
        long docId = ids.NextDocument();
        long creator = UserKey.Build(tenantId, g.Creator);

        int number = nextCode.GetValueOrDefault(g.Type, DocumentCodes.PlantedRangeStart);
        nextCode[g.Type] = number + 1;
        var (prefix, status) = g.Type switch
        {
            DocType.PurchaseOrder => ("PO", DocStatus.SentToSupplier),
            DocType.Invoice => ("INV", DocStatus.Received),
            DocType.Contract => ("CON", DocStatus.Active),
            _ => throw new InvalidOperationException($"No planted documents of type {g.Type}.")
        };

        b.Documents.Add(new DocumentRow(docId, $"{prefix}-{Day.Year}-{number}", (int)g.Type, name, (byte)status,
                                        creator, DocumentCodes.Currency, Amount, 0, CreatedOn, CreatedOn, creator));
        b.Categories.Add(new DocumentCategoryRow(docId, g.Category));
        if (g.Org is int org) b.Organisations.Add(new DocumentOrganisationRow(docId, org));
        b.Regions.Add(new DocumentRegionRow(docId, g.Region));
        if (g.Stakeholder is long person)
            b.Stakeholders.Add(new DocumentStakeholderRow(docId, UserKey.Build(tenantId, person), (byte)StakeholderKind.Approver, 1));

        var line = $"{name} planted test line";
        switch (g.Type)
        {
            case DocType.PurchaseOrder:
                b.PurchaseOrders.Add(new PurchaseOrderRow(docId, SubTypes.PoStandard, supplierId, null, Day,
                    RequiredByDate: null, PaymentTerms: null, ShipToAddressId: null, BillToAddressId: null,
                    SubTotal: Amount, TaxAmount: 0m));
                b.PurchaseOrderLines.Add(new PurchaseOrderLineRow(ids.NextPoLine(), docId, 1, null, null, null, line,
                    g.Category, Quantity: 1m, UoMs.Each, UnitPrice: Amount, LineAmount: Amount,
                    ReceivedQuantity: 0m, InvoicedQuantity: 0m, LineStatus: (byte)PoLineStatus.Open));
                break;

            case DocType.Invoice:
                b.Invoices.Add(new InvoiceRow(docId, SubTypes.InvNonPo, supplierId, name, Day, DueDate: null,
                    SubTotal: Amount, TaxAmount: 0m, MatchStatus: null, PaymentStatus: (byte)PaymentStatus.Unpaid));
                b.InvoiceLines.Add(new InvoiceLineRow(ids.NextInvLine(), docId, 1, OrderLineId: null, line,
                    Quantity: 1m, UnitPrice: Amount, LineAmount: Amount, TaxAmount: 0m,
                    MatchStatus: null, QuantityVariance: null, PriceVariance: null));
                break;

            case DocType.Contract:
                var end = Day.AddYears(1).AddDays(-1);
                b.Contracts.Add(new ContractRow(docId, SubTypes.ConSupply, supplierId, Day, end,
                    AutoRenew: false, NoticePeriodDays: null, PaymentTerms: null, SpendToDate: 0m));
                b.ContractLines.Add(new ContractLineRow(ids.NextConLine(), docId, 1, ItemId: null, CategoryId: g.Category,
                    AgreedUnitPrice: Amount, UoMs.Each, MinQuantity: null, MaxQuantity: null, ValidFrom: Day, ValidTo: end));
                break;
        }
        return docId;
    }
}
