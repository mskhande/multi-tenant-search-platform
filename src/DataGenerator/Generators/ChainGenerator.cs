using System.Diagnostics;
using DataGenerator.Documents;
using DataGenerator.Rows;

namespace DataGenerator.Generators;

/// <summary>
/// P2P document chains, written in batches of whole chains (session 8 design).
/// Chain mix: full REQ-PO-GR-INV 50%, REQ only 15%, REQ-PO 10%, REQ-PO-GR 5%, PO-GR-INV 15%, INV only 5%.
/// A chain stops at the last step dated on or before the as-of day, so recent chains are unfinished.
/// Statuses are DERIVED from the facts (what exists, received / invoiced quantities), never random
/// on their own; early-stage statuses (Draft, Submitted) appear mostly in the last 30 days.
/// Every document of a chain shares one tree mapping, the requester's people and the supplier.
/// </summary>
public static class ChainGenerator
{
    private enum ChainKind { Full, ReqOnly, ReqPo, ReqPoGr, PoGrInv, InvOnly }

    private static readonly ChainKind[] Kinds =
        [ChainKind.Full, ChainKind.ReqOnly, ChainKind.ReqPo, ChainKind.ReqPoGr, ChainKind.PoGrInv, ChainKind.InvOnly];
    private static readonly float[] KindWeights = [0.50f, 0.15f, 0.10f, 0.05f, 0.15f, 0.05f];

    private const float ContractLinkShare = 0.4f;   // ~40% of POs link to a contract
    private const float PartialDeliveryShare = 0.2f; // ~20% of POs get 2-3 receipts (and invoices)
    private const float DisputedShare = 0.05f;       // ~5% of invoices
    private const int RecentDays = 30;               // early-stage statuses live here

    /// <summary>One PO line while the chain is being built (receipts and invoices fill the quantities).</summary>
    private sealed class PoLinePlan
    {
        public required long LineId { get; init; }
        public required LineSpec Spec { get; init; }
        public required decimal Price { get; init; }
        public long? ReqLineId { get; init; }
        public decimal Received { get; set; }
        public decimal Invoiced { get; set; }
    }

    private sealed record ReceiptLine(PoLinePlan Plan, decimal Quantity);
    private sealed record Receipt(DateTime Date, List<ReceiptLine> Lines);

    public static async Task RunAsync(DocContext ctx)
    {
        var batch = new DocumentBatch();
        var timer = Stopwatch.StartNew();
        int batchNo = 0;
        long rowsWritten = 0;

        while (ctx.DocsGenerated < ctx.Options.Docs)
        {
            BuildChain(ctx, batch);
            if (batch.DocumentCount >= ctx.Options.BatchDocs)
            {
                rowsWritten += await batch.WriteAsync(ctx.ConnectionString);
                Console.WriteLine($"  Batch {++batchNo,3}: {ctx.DocsGenerated,10:N0} docs, {rowsWritten,12:N0} rows  ({timer.Elapsed:mm\\:ss})");
            }
        }
        if (batch.DocumentCount > 0)
        {
            rowsWritten += await batch.WriteAsync(ctx.ConnectionString);
            Console.WriteLine($"  Batch {++batchNo,3}: {ctx.DocsGenerated,10:N0} docs, {rowsWritten,12:N0} rows  ({timer.Elapsed:mm\\:ss})");
        }
    }

    // ===================================================================== one chain
    private static void BuildChain(DocContext ctx, DocumentBatch b)
    {
        var r = ctx.R;
        var kind = ctx.Weighted(Kinds, KindWeights);
        var start = ctx.SampleChainStart();

        if (kind == ChainKind.InvOnly)
        {
            BuildNonPoInvoice(ctx, b, start);
            return;
        }

        bool hasReq = kind != ChainKind.PoGrInv;
        bool hasPoStage = kind != ChainKind.ReqOnly;
        bool hasGrStage = kind is ChainKind.Full or ChainKind.ReqPoGr or ChainKind.PoGrInv;
        bool hasInvStage = kind is ChainKind.Full or ChainKind.PoGrInv;

        // People: the buyer first (category specialism decides the items), requester from the buyer's org area.
        var buyer = ctx.PickBuyer();
        var requester = r.Bool(0.9f) ? ctx.PickNear(UserRole.Requester, buyer.HomeOrgId, 2) : ctx.PickAny(UserRole.Requester);

        var contract = hasPoStage && r.Bool(ContractLinkShare) ? ctx.FindContract(buyer, start) : null;
        int supplierId = contract?.SupplierId ?? ctx.PickSupplier();

        int lineCount = ctx.LineCount();
        var specs = new List<LineSpec>(lineCount);
        for (int i = 0; i < lineCount; i++)
            specs.Add(ctx.MakeLine(buyer.CategoryGrantId, contract));

        var mapping = ctx.MakeMapping(specs.Select(s => s.CategoryId), requester.HomeOrgId, requester.HomeCityId, isContract: false);
        var city = ctx.Data.RegionTree.NodeName(requester.HomeCityId);
        var family = ctx.Family(specs[0].CategoryId);
        var name = DocText.MaybeTypo(r, DocText.DocumentName(r, family, city));
        decimal taxRate = ctx.TaxRate();
        var terms = r.ArrayElement(DocText.PaymentTerms);

        var poDate = hasReq ? start.AddDays(r.Number(1, 7)) : start;
        bool poHappens = hasPoStage && poDate <= ctx.AsOf;

        long[]? reqLineIds = null;
        if (hasReq)
            reqLineIds = BuildRequisition(ctx, b, specs, start, poHappens, requester, buyer, supplierId, mapping, name, family, city);
        if (!poHappens)
            return;

        // ---- Purchase order: plan the lines; receipts and invoices fill the quantities, then the PO is written.
        long poId = ctx.Ids.NextDocument();
        var plans = new List<PoLinePlan>(specs.Count);
        for (int i = 0; i < specs.Count; i++)
        {
            var s = specs[i];
            decimal price = s.ContractLineId is not null
                ? s.UnitPrice                                                         // contract price, exactly
                : DocContext.Round2(s.UnitPrice * (decimal)(1 + r.Double(-0.05, 0.05))); // within 5% of the estimate
            plans.Add(new PoLinePlan { LineId = ctx.Ids.NextPoLine(), Spec = s, Price = price, ReqLineId = reqLineIds?[i] });
        }

        // ---- Goods receipts (1, or 2-3 for partial deliveries), only up to the as-of day.
        var receipts = new List<Receipt>();
        bool anyReceipt = false;
        if (hasGrStage)
        {
            var receiver = ctx.PickNear(UserRole.Receiver, requester.HomeOrgId, 3);
            int receiptCount = r.Bool(PartialDeliveryShare) ? r.Number(2, 3) : 1;
            var parts = SplitQuantities(ctx, plans, receiptCount);
            var grDate = poDate.AddDays(r.Number(7, 28));

            for (int g = 0; g < receiptCount; g++)
            {
                if (g > 0) grDate = grDate.AddDays(r.Number(7, 21));
                if (grDate > ctx.AsOf) break;
                if (!parts[g].Any(q => q > 0)) continue;

                bool draft = ctx.AgeDays(grDate) <= 7 && r.Bool(0.3f);   // a recent receipt not yet posted
                var lines = BuildGoodsReceipt(ctx, b, poId, grDate, draft, plans, parts[g], receiver, buyer, mapping, name);
                anyReceipt = true;
                if (draft) break;                                         // nothing after an unposted receipt

                foreach (var line in lines) line.Plan.Received += line.Quantity;
                receipts.Add(new Receipt(grDate, lines));
            }
        }

        // ---- Invoices: one per posted receipt, dated 0-30 days after it.
        if (hasInvStage)
        {
            foreach (var receipt in receipts)
            {
                var invDate = receipt.Date.AddDays(r.Number(0, 30));
                if (invDate > ctx.AsOf) continue;
                BuildPoInvoice(ctx, b, receipt, invDate, supplierId, taxRate, terms, requester, buyer, mapping, name);
            }
        }

        BuildPurchaseOrder(ctx, b, poId, poDate, anyReceipt, plans, contract, supplierId, taxRate, terms,
                           hasReq ? requester : null, buyer, mapping, name);
    }

    // ===================================================================== requisition
    private static long[] BuildRequisition(DocContext ctx, DocumentBatch b, List<LineSpec> specs, DateTime day, bool poHappens,
                                           GeneratedUser requester, GeneratedUser buyer, int supplierId, Mapping mapping,
                                           string name, string family, string city)
    {
        var r = ctx.R;
        long docId = ctx.Ids.NextDocument();

        DocStatus status = poHappens ? DocStatus.Closed : StoppedRequisitionStatus(ctx, day);

        bool onBehalf = r.Bool(0.1f);                       // a buyer raises it for the requester
        var creator = onBehalf ? buyer : requester;
        var stakeholders = new List<(long Id, StakeholderKind Kind, byte? Seq)> { (requester.GlobalUserId, StakeholderKind.Requester, null) };
        if (onBehalf) stakeholders.Add((requester.GlobalUserId, StakeholderKind.OnBehalfOf, null));

        var approvers = status == DocStatus.Draft ? new List<GeneratedUser>() : ctx.PickApprovers(requester.HomeOrgId, r.Number(1, 2));
        for (int i = 0; i < approvers.Count; i++)
            stakeholders.Add((approvers[i].GlobalUserId, StakeholderKind.Approver, (byte)(i + 1)));
        if (r.Bool(0.1f))
            stakeholders.Add((ctx.PickNear(UserRole.Requester, requester.HomeOrgId, 3).GlobalUserId, StakeholderKind.Observer, null));

        var lineIds = new long[specs.Count];
        decimal total = 0;
        for (int i = 0; i < specs.Count; i++)
        {
            var s = specs[i];
            lineIds[i] = ctx.Ids.NextReqLine();
            decimal amount = DocContext.Round2(s.Quantity * s.UnitPrice);
            total += amount;
            b.RequisitionLines.Add(new RequisitionLineRow(
                lineIds[i], docId, (short)(i + 1), s.ItemId, s.Description, s.CategoryId, s.Quantity, s.UoMId,
                EstimatedUnitPrice: s.UnitPrice, LineAmount: amount,
                SuggestedSupplierId: r.Bool(0.6f) ? supplierId : null,
                OrderedQuantity: poHappens ? s.Quantity : 0m,
                ConversionStatus: (byte)(poHappens ? ConversionStatus.Converted : ConversionStatus.NotConverted)));
        }

        byte? budget = status switch
        {
            DocStatus.Draft => null,
            DocStatus.Rejected => (byte)(r.Bool(0.5f) ? BudgetCheckStatus.Failed : BudgetCheckStatus.Passed),
            _ => (byte)BudgetCheckStatus.Passed,
        };
        var team = ctx.Data.OrgTree.NodeName(ctx.Data.OrgTree.AncestorAtLevel(requester.HomeOrgId, 3));
        b.Requisitions.Add(new RequisitionRow(
            docId, specs.All(s => s.ItemId is null) ? SubTypes.ReqServices : SubTypes.ReqGoods, requester.GlobalUserId,
            RequiredByDate: day.AddDays(r.Number(14, 60)),
            Justification: DocText.MaybeTypo(r, DocText.Justification(r, family, team, city)),
            ShipToAddressId: null, BudgetCheckStatus: budget));

        long modifiedBy = approvers.Count > 0 && status is DocStatus.Approved or DocStatus.Closed
            ? approvers[^1].GlobalUserId : creator.GlobalUserId;
        ctx.AddDocument(b, docId, DocType.Requisition, name, status, creator.GlobalUserId, ctx.Created(day),
                        modifiedBy, total, mapping, stakeholders);
        return lineIds;
    }

    /// <summary>A requisition that never became a PO: recent = still in progress; old = rejected / cancelled (some approved, never ordered).</summary>
    private static DocStatus StoppedRequisitionStatus(DocContext ctx, DateTime day) =>
        ctx.AgeDays(day) <= RecentDays
            ? ctx.Weighted<DocStatus>([DocStatus.Draft, DocStatus.Submitted, DocStatus.Approved], [0.3f, 0.4f, 0.3f])
            : ctx.Weighted<DocStatus>([DocStatus.Rejected, DocStatus.Cancelled, DocStatus.Approved], [0.45f, 0.40f, 0.15f]);

    // ===================================================================== goods receipt
    /// <summary>Splits each line's quantity over the receipts (integers; small lines arrive in the last one).</summary>
    private static decimal[][] SplitQuantities(DocContext ctx, List<PoLinePlan> plans, int receiptCount)
    {
        var parts = new decimal[receiptCount][];
        for (int g = 0; g < receiptCount; g++) parts[g] = new decimal[plans.Count];

        if (receiptCount == 1)
        {
            for (int i = 0; i < plans.Count; i++) parts[0][i] = plans[i].Spec.Quantity;
            return parts;
        }

        var weights = Enumerable.Range(0, receiptCount).Select(_ => ctx.R.Double(0.5, 1.5)).ToArray();
        double weightSum = weights.Sum();
        for (int i = 0; i < plans.Count; i++)
        {
            decimal quantity = plans[i].Spec.Quantity, left = quantity;
            for (int g = 0; g < receiptCount - 1; g++)
            {
                decimal share = Math.Min(left, Math.Floor(quantity * (decimal)(weights[g] / weightSum)));
                parts[g][i] = share;
                left -= share;
            }
            parts[receiptCount - 1][i] = left;
        }
        return parts;
    }

    private static List<ReceiptLine> BuildGoodsReceipt(DocContext ctx, DocumentBatch b, long poId, DateTime day, bool draft,
                                                       List<PoLinePlan> plans, decimal[] quantities, GeneratedUser receiver,
                                                       GeneratedUser buyer, Mapping mapping, string name)
    {
        var r = ctx.R;
        long docId = ctx.Ids.NextDocument();
        var lines = new List<ReceiptLine>();
        decimal value = 0;
        short lineNumber = 0;

        for (int i = 0; i < plans.Count; i++)
        {
            decimal q = quantities[i];
            if (q <= 0) continue;
            decimal rejected = r.Bool(0.03f) ? Math.Min(q, r.Number(1, 2)) : 0m;
            b.GoodsReceiptLines.Add(new GoodsReceiptLineRow(
                ctx.Ids.NextGrLine(), docId, ++lineNumber, plans[i].LineId, q,
                AcceptedQuantity: q - rejected, RejectedQuantity: rejected,
                RejectionReason: rejected > 0 ? r.ArrayElement(DocText.RejectionReasons) : null));
            value += q * plans[i].Price;
            lines.Add(new ReceiptLine(plans[i], q));
        }

        b.GoodsReceipts.Add(new GoodsReceiptRow(docId, SubTypes.GrStandard, poId, day, receiver.GlobalUserId,
                                                r.Bool(0.9f) ? $"DN-{r.Number(10000, 99999)}" : null));
        var stakeholders = new List<(long Id, StakeholderKind Kind, byte? Seq)>
        {
            (receiver.GlobalUserId, StakeholderKind.Receiver, null),
            (buyer.GlobalUserId, StakeholderKind.Buyer, null),
        };
        ctx.AddDocument(b, docId, DocType.GoodsReceipt, $"Receipt: {name}", draft ? DocStatus.Draft : DocStatus.Received,
                        receiver.GlobalUserId, ctx.Created(day), receiver.GlobalUserId, DocContext.Round2(value), mapping, stakeholders);
        return lines;
    }

    // ===================================================================== invoices
    private static void BuildPoInvoice(DocContext ctx, DocumentBatch b, Receipt receipt, DateTime day, int supplierId,
                                       decimal taxRate, string terms, GeneratedUser requester, GeneratedUser buyer,
                                       Mapping mapping, string name)
    {
        var r = ctx.R;
        long docId = ctx.Ids.NextDocument();
        bool disputed = r.Bool(DisputedShare);
        int disputedLine = disputed ? r.Number(0, receipt.Lines.Count - 1) : -1;

        decimal subTotal = 0, tax = 0;
        for (int k = 0; k < receipt.Lines.Count; k++)
        {
            var (plan, received) = receipt.Lines[k];
            decimal quantity = received, price = plan.Price;
            decimal? quantityVariance = null, priceVariance = null;
            var match = MatchStatus.Matched;
            if (k == disputedLine)
            {
                if (r.Bool(0.5f))
                {
                    decimal higher = DocContext.Round2(price * (decimal)(1 + r.Double(0.03, 0.15)));
                    priceVariance = higher - price;
                    price = higher;
                }
                else
                {
                    int extra = r.Number(1, 3);
                    quantityVariance = extra;
                    quantity += extra;
                }
                match = MatchStatus.Disputed;
            }

            decimal amount = DocContext.Round2(quantity * price);
            decimal lineTax = DocContext.Round2(amount * taxRate);
            b.InvoiceLines.Add(new InvoiceLineRow(ctx.Ids.NextInvLine(), docId, (short)(k + 1), plan.LineId, plan.Spec.Description,
                                                  quantity, price, amount, lineTax, (byte)match, quantityVariance, priceVariance));
            plan.Invoiced += quantity;
            subTotal += amount;
            tax += lineTax;
        }

        var status = disputed ? DocStatus.Submitted : InvoiceStatusByAge(ctx, day);
        var payment = status == DocStatus.Approved && ctx.AgeDays(day) > 45 ? PaymentStatus.Paid : PaymentStatus.Unpaid;
        var apClerk = ctx.PickNear(UserRole.ApClerk, requester.HomeOrgId, 2);
        var approver = ctx.PickNear(UserRole.Approver, requester.HomeOrgId, 1);
        var number = ctx.NextSupplierInvoiceNumber(supplierId, day);

        var stakeholders = new List<(long Id, StakeholderKind Kind, byte? Seq)>
        {
            (apClerk.GlobalUserId, StakeholderKind.ApClerk, null),
            (buyer.GlobalUserId, StakeholderKind.Buyer, null),
        };
        if (status != DocStatus.Received) stakeholders.Add((approver.GlobalUserId, StakeholderKind.Approver, 1));

        b.Invoices.Add(new InvoiceRow(docId, SubTypes.InvPoBased, supplierId, number, day, day.AddDays(DocText.PaymentDays(terms)),
                                      subTotal, tax, (byte)(disputed ? MatchStatus.Disputed : MatchStatus.Matched), (byte)payment));
        ctx.AddDocument(b, docId, DocType.Invoice, $"{number}: {name}", status, apClerk.GlobalUserId, ctx.Created(day),
                        status == DocStatus.Approved ? approver.GlobalUserId : apClerk.GlobalUserId,
                        subTotal + tax, mapping, stakeholders);
    }

    /// <summary>Non-PO invoice (services, utilities): no order lines, own AP clerk, own mapping.</summary>
    private static void BuildNonPoInvoice(DocContext ctx, DocumentBatch b, DateTime day)
    {
        var r = ctx.R;
        var apClerk = ctx.PickAny(UserRole.ApClerk);
        int supplierId = ctx.PickServiceSupplier();
        long docId = ctx.Ids.NextDocument();
        decimal taxRate = ctx.TaxRate();
        var terms = r.ArrayElement(DocText.PaymentTerms);

        int lineCount = r.Number(1, 3);
        var categories = new List<int>(lineCount);
        decimal subTotal = 0, tax = 0;
        string firstLine = "";
        for (int k = 0; k < lineCount; k++)
        {
            var description = $"{r.ArrayElement(DocText.UtilityLines)}, {day:MMM yyyy}";
            if (k == 0) firstLine = description;
            decimal amount = ctx.Price();
            decimal lineTax = DocContext.Round2(amount * taxRate);
            b.InvoiceLines.Add(new InvoiceLineRow(ctx.Ids.NextInvLine(), docId, (short)(k + 1), OrderLineId: null, Description: description,
                                                  Quantity: 1m, UnitPrice: amount, LineAmount: amount, TaxAmount: lineTax,
                                                  MatchStatus: null, QuantityVariance: null, PriceVariance: null));
            subTotal += amount;
            tax += lineTax;
            categories.Add(ctx.Data.CategoryTree.AncestorAtLevel(ctx.PickItem(null).CategoryId, 2));
        }

        var mapping = ctx.MakeMapping(categories, apClerk.HomeOrgId, apClerk.HomeCityId, isContract: false);
        var status = InvoiceStatusByAge(ctx, day);
        var payment = status == DocStatus.Approved && ctx.AgeDays(day) > 45 ? PaymentStatus.Paid : PaymentStatus.Unpaid;
        var approver = ctx.PickNear(UserRole.Approver, apClerk.HomeOrgId, 1);
        var number = ctx.NextSupplierInvoiceNumber(supplierId, day);

        var stakeholders = new List<(long Id, StakeholderKind Kind, byte? Seq)> { (apClerk.GlobalUserId, StakeholderKind.ApClerk, null) };
        if (status != DocStatus.Received) stakeholders.Add((approver.GlobalUserId, StakeholderKind.Approver, 1));

        b.Invoices.Add(new InvoiceRow(docId, SubTypes.InvNonPo, supplierId, number, day, day.AddDays(DocText.PaymentDays(terms)),
                                      subTotal, tax, MatchStatus: null, PaymentStatus: (byte)payment));
        ctx.AddDocument(b, docId, DocType.Invoice, $"{number}: {firstLine}", status, apClerk.GlobalUserId, ctx.Created(day),
                        status == DocStatus.Approved ? approver.GlobalUserId : apClerk.GlobalUserId,
                        subTotal + tax, mapping, stakeholders);
    }

    /// <summary>Very recent = just received, then submitted, then approved.</summary>
    private static DocStatus InvoiceStatusByAge(DocContext ctx, DateTime day) => ctx.AgeDays(day) switch
    {
        <= 3 => DocStatus.Received,
        <= 10 => DocStatus.Submitted,
        _ => DocStatus.Approved,
    };

    // ===================================================================== purchase order (written last: needs the quantities)
    private static void BuildPurchaseOrder(DocContext ctx, DocumentBatch b, long poId, DateTime day, bool anyReceipt,
                                           List<PoLinePlan> plans, ContractInfo? contract, int supplierId, decimal taxRate,
                                           string terms, GeneratedUser? requester, GeneratedUser buyer, Mapping mapping, string name)
    {
        var r = ctx.R;
        bool allReceived = plans.All(p => p.Received >= p.Spec.Quantity);
        bool allInvoiced = plans.All(p => p.Invoiced >= p.Spec.Quantity);
        decimal received = plans.Sum(p => p.Received);

        DocStatus status;
        if (!anyReceipt) status = PoStatusWithoutReceipt(ctx, day);
        else if (!allReceived) status = received > 0 ? DocStatus.PartiallyReceived : DocStatus.SentToSupplier;   // only an unposted receipt
        else status = allInvoiced ? DocStatus.Closed : DocStatus.Received;

        decimal subTotal = 0;
        for (int i = 0; i < plans.Count; i++)
        {
            var p = plans[i];
            var s = p.Spec;
            var lineStatus = p.Received <= 0 ? PoLineStatus.Open
                           : p.Received < s.Quantity ? PoLineStatus.PartiallyReceived
                           : p.Invoiced >= s.Quantity ? PoLineStatus.Closed
                           : PoLineStatus.Received;
            decimal amount = DocContext.Round2(s.Quantity * p.Price);
            subTotal += amount;
            b.PurchaseOrderLines.Add(new PurchaseOrderLineRow(
                p.LineId, poId, (short)(i + 1), p.ReqLineId, s.ContractLineId, s.ItemId, s.Description, s.CategoryId,
                s.Quantity, s.UoMId, p.Price, amount, p.Received, p.Invoiced, (byte)lineStatus));
        }
        decimal tax = DocContext.Round2(subTotal * taxRate);

        var stakeholders = new List<(long Id, StakeholderKind Kind, byte? Seq)> { (buyer.GlobalUserId, StakeholderKind.Buyer, null) };
        if (requester is not null) stakeholders.Add((requester.GlobalUserId, StakeholderKind.Requester, null));
        int orgForApprovers = requester?.HomeOrgId ?? buyer.HomeOrgId;
        var approvers = status == DocStatus.Draft ? new List<GeneratedUser>() : ctx.PickApprovers(orgForApprovers, r.Number(1, 2));
        for (int i = 0; i < approvers.Count; i++)
            stakeholders.Add((approvers[i].GlobalUserId, StakeholderKind.Approver, (byte)(i + 1)));

        byte subType = contract is not null && r.Bool(0.5f) ? SubTypes.PoBlanket : SubTypes.PoStandard;
        b.PurchaseOrders.Add(new PurchaseOrderRow(poId, subType, supplierId, contract?.DocumentId, day,
                                                  RequiredByDate: day.AddDays(r.Number(14, 45)), PaymentTerms: terms,
                                                  ShipToAddressId: null, BillToAddressId: null, SubTotal: subTotal, TaxAmount: tax));
        ctx.AddDocument(b, poId, DocType.PurchaseOrder, name, status, buyer.GlobalUserId, ctx.Created(day),
                        buyer.GlobalUserId, subTotal + tax, mapping, stakeholders);
    }

    /// <summary>No receipt: recent = anywhere from Draft to Sent; old = open (sent, never received) or cancelled.</summary>
    private static DocStatus PoStatusWithoutReceipt(DocContext ctx, DateTime day) =>
        ctx.AgeDays(day) <= RecentDays
            ? ctx.Weighted<DocStatus>([DocStatus.Draft, DocStatus.Submitted, DocStatus.Approved, DocStatus.SentToSupplier], [0.15f, 0.15f, 0.20f, 0.50f])
            : ctx.Weighted<DocStatus>([DocStatus.SentToSupplier, DocStatus.Cancelled], [0.9f, 0.1f]);
}
