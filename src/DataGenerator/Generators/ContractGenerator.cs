using System.Diagnostics;
using DataGenerator.Documents;
using DataGenerator.Rows;

namespace DataGenerator.Generators;

/// <summary>
/// Contracts (~3% of documents), generated BEFORE the chains because POs point to them.
/// Start dates from Jan of (as-of year - 3), 1-3 years long. Status from the dates: Active / Expired,
/// a few recent Draft. Draft contracts are never linked to POs. SpendToDate is set by SQL after
/// the load (sum of linked POs).
/// </summary>
public static class ContractGenerator
{
    public static async Task RunAsync(DocContext ctx)
    {
        var r = ctx.R;
        var batch = new DocumentBatch();
        var timer = Stopwatch.StartNew();
        int count = ctx.ContractCount;
        int spanDays = (int)(ctx.AsOf - ctx.ContractsFrom).TotalDays;

        for (int i = 0; i < count; i++)
        {
            var owner = ctx.PickBuyer();
            int supplierId = ctx.PickSupplier();
            var start = ctx.ContractsFrom.AddDays(r.Number(0, spanDays));
            var end = start.AddYears(r.Number(1, 3)).AddDays(-1);

            DocStatus status = ctx.AgeDays(start) <= 30 && r.Bool(0.3f) ? DocStatus.Draft
                             : end >= ctx.AsOf ? DocStatus.Active
                             : DocStatus.Expired;

            long docId = ctx.Ids.NextDocument();

            // Lines: 80% item lines (from the owner's category branch), 20% category-only service lines.
            int lineCount = r.Number(1, 10);
            var infos = new List<ContractLineInfo>(lineCount);
            decimal total = 0;
            int serviceLines = 0;
            for (int n = 1; n <= lineCount; n++)
            {
                var item = ctx.PickItem(owner.CategoryGrantId);
                long lineId = ctx.Ids.NextConLine();
                decimal price = ctx.Price();
                decimal? min = r.Bool(0.5f) ? r.Number(1, 100) : null;
                decimal? max = r.Bool(0.7f) ? (min ?? 0) + r.Number(100, 5000) : null;

                ContractLineInfo info;
                if (r.Bool(0.8f))
                {
                    info = new ContractLineInfo(lineId, item.ItemId, item.CategoryId, item.Name, item.UoMId, price);
                    batch.ContractLines.Add(new ContractLineRow(lineId, docId, (short)n, item.ItemId, item.CategoryId,
                                                                price, item.UoMId, min, max, start, end));
                }
                else
                {
                    int category = ctx.Data.CategoryTree.AncestorAtLevel(item.CategoryId, 3);
                    byte uom = r.Bool(0.6f) ? UoMs.Hour : UoMs.Each;
                    var text = DocText.ServiceLine(r, ctx.Family(item.CategoryId));
                    info = new ContractLineInfo(lineId, null, category, text, uom, price);
                    batch.ContractLines.Add(new ContractLineRow(lineId, docId, (short)n, null, category,
                                                                price, uom, min, max, start, end));
                    serviceLines++;
                }
                infos.Add(info);
                total += price * (max ?? min ?? 100);
            }

            int clauseCount = r.Number(3, 8);
            foreach (var (code, title, text) in r.Shuffle(DocText.Clauses).Take(clauseCount))
                batch.ContractClauses.Add(new ContractClauseRow(ctx.Ids.NextClause(), docId, code, title, text));

            bool isService = serviceLines * 2 > lineCount;
            var mapping = ctx.MakeMapping(infos.Select(x => x.CategoryId), owner.HomeOrgId, owner.HomeCityId, isContract: true);
            var family = ctx.Family(infos[0].CategoryId);
            var name = DocText.MaybeTypo(r, $"{family} {(isService ? "service" : "supply")} agreement {start.Year}");

            var stakeholders = new List<(long Id, StakeholderKind Kind, byte? Seq)> { (owner.GlobalUserId, StakeholderKind.ContractOwner, null) };
            long modifiedBy = owner.GlobalUserId;
            if (status != DocStatus.Draft)
            {
                var approver = ctx.PickNear(UserRole.Approver, owner.HomeOrgId, 1);
                stakeholders.Add((approver.GlobalUserId, StakeholderKind.Approver, 1));
                modifiedBy = approver.GlobalUserId;
            }

            var createdDay = start.AddDays(-r.Number(0, 14));
            if (createdDay < ctx.ContractsFrom) createdDay = ctx.ContractsFrom;

            batch.Contracts.Add(new ContractRow(docId, isService ? SubTypes.ConService : SubTypes.ConSupply, supplierId,
                                                start, end, AutoRenew: r.Bool(0.3f),
                                                NoticePeriodDays: (short)ctx.Weighted<int>([30, 60, 90], [0.4f, 0.4f, 0.2f]),
                                                PaymentTerms: r.ArrayElement(DocText.PaymentTerms), SpendToDate: 0m));
            ctx.AddDocument(batch, docId, DocType.Contract, name, status, owner.GlobalUserId, ctx.Created(createdDay),
                            modifiedBy, DocContext.Round2(total), mapping, stakeholders);

            if (status != DocStatus.Draft)
                ctx.RegisterContract(new ContractInfo(docId, supplierId, owner.GlobalUserId, start, end, infos.ToArray()));

            if (batch.DocumentCount >= ctx.Options.BatchDocs)
                await batch.WriteAsync(ctx.ConnectionString);
        }

        await batch.WriteAsync(ctx.ConnectionString);
        Console.WriteLine($"  Contracts: {count,9:N0} docs ({timer.Elapsed.TotalSeconds:N1} s)");
    }
}
