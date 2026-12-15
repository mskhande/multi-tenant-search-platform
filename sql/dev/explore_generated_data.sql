/* =====================================================================
   explore_generated_data.sql   (dev helper, read-only)
   Eyeball the data the generator created. Run in Tenant_Acme.
   Each numbered block runs on its own: select the whole block,
   then Ctrl+Shift+E. (Blocks 2, 11 and 12 must be selected completely.)
   ===================================================================== */

/* ---- 1. Documents per type and status ----------------------------- */
SELECT t.DocTypeName, s.Name AS Status, COUNT(*) AS Docs
FROM dbo.Document d
JOIN dbo.DocumentType t ON t.DocTypeId = d.DocTypeId
JOIN dbo.Status s       ON s.StatusId  = d.StatusId
GROUP BY t.DocTypeId, t.DocTypeName, s.StatusId, s.Name
ORDER BY t.DocTypeId, s.StatusId;


/* ---- 2. One full chain: REQ -> PO -> receipts -> invoices ---------- */
/*      (first Closed PO that came from a requisition; change TOP/ORDER to see others) */
DECLARE @po BIGINT =
    (SELECT TOP 1 po.DocumentId
     FROM dbo.PurchaseOrder po
     JOIN dbo.Document d ON d.DocumentId = po.DocumentId
     WHERE d.StatusId = 8
       AND EXISTS (SELECT 1 FROM dbo.PurchaseOrderLine pl
                   WHERE pl.DocumentId = po.DocumentId AND pl.RequisitionLineId IS NOT NULL)
     ORDER BY po.DocumentId);

SELECT x.Step, d.DocumentCode, d.DocumentName, s.Name AS Status, d.CreatedOn, d.TotalAmount
FROM (SELECT 'REQ' AS Step, rl.DocumentId FROM dbo.PurchaseOrderLine pl
      JOIN dbo.RequisitionLine rl ON rl.LineId = pl.RequisitionLineId WHERE pl.DocumentId = @po
      UNION
      SELECT 'PO', @po
      UNION
      SELECT 'GR', gr.DocumentId FROM dbo.GoodsReceipt gr WHERE gr.OrderDocumentId = @po
      UNION
      SELECT 'INV', il.DocumentId FROM dbo.InvoiceLine il
      JOIN dbo.PurchaseOrderLine pl ON pl.LineId = il.OrderLineId WHERE pl.DocumentId = @po) x
JOIN dbo.Document d ON d.DocumentId = x.DocumentId
JOIN dbo.Status s   ON s.StatusId   = d.StatusId
ORDER BY d.CreatedOn;

-- its PO lines: ordered vs received vs invoiced
SELECT LineNumber, Description, Quantity, ReceivedQuantity, InvoicedQuantity, LineStatus, UnitPrice, LineAmount
FROM dbo.PurchaseOrderLine WHERE DocumentId = @po ORDER BY LineNumber;


/* ---- 3. Volume per month (growth + quarter-end spikes, March biggest) */
SELECT YEAR(CreatedOn) AS Yr, MONTH(CreatedOn) AS Mon, COUNT(*) AS Docs
FROM dbo.Document
WHERE DocTypeId <> 5                       -- contracts follow their own dates
GROUP BY YEAR(CreatedOn), MONTH(CreatedOn)
ORDER BY Yr, Mon;


/* ---- 4. Codes: first / last per type and year (numbers follow dates) */
SELECT DocTypeId, YEAR(CreatedOn) AS Yr, COUNT(*) AS Docs,
       MIN(DocumentCode) AS FirstCode, MAX(DocumentCode) AS LastCode
FROM dbo.Document
GROUP BY DocTypeId, YEAR(CreatedOn)
ORDER BY DocTypeId, Yr;

SELECT * FROM dbo.DocumentNumbering;       -- NextNumber continues after the 2026 codes


/* ---- 5. Early-stage statuses are mostly recent (last 30 days) ----- */
SELECT t.DocTypeName, s.Name AS Status,
       SUM(CASE WHEN d.CreatedOn >= '2026-11-15' THEN 1 ELSE 0 END) AS Last30Days,
       COUNT(*) AS Total
FROM dbo.Document d
JOIN dbo.DocumentType t ON t.DocTypeId = d.DocTypeId
JOIN dbo.Status s       ON s.StatusId  = d.StatusId
WHERE d.StatusId IN (1, 2)                 -- Draft, Submitted
GROUP BY t.DocTypeId, t.DocTypeName, s.StatusId, s.Name
ORDER BY t.DocTypeId, s.StatusId;


/* ---- 6. Star buyer: his POs by status (demo query) ---------------- */
SELECT s.Name AS Status, COUNT(*) AS POs
FROM dbo.Document d
JOIN dbo.[User] u ON u.GlobalUserId = d.CreatorId
JOIN dbo.Status s ON s.StatusId     = d.StatusId
WHERE u.FirstName = N'Manas' AND u.LastName = N'Khande' AND d.DocTypeId = 2
GROUP BY s.StatusId, s.Name
ORDER BY COUNT(*) DESC;


/* ---- 7. Suppliers 80/20: share of documents per fifth of suppliers  */
WITH s AS (SELECT SupplierId, COUNT(*) AS Docs
           FROM (SELECT SupplierId FROM dbo.PurchaseOrder
                 UNION ALL SELECT SupplierId FROM dbo.Invoice
                 UNION ALL SELECT SupplierId FROM dbo.Contract) x
           GROUP BY SupplierId),
     q AS (SELECT Docs, NTILE(5) OVER (ORDER BY Docs DESC) AS Fifth FROM s)
SELECT Fifth, SUM(Docs) AS Docs,
       CAST(100.0 * SUM(Docs) / SUM(SUM(Docs)) OVER () AS DECIMAL(5, 1)) AS PctOfDocs
FROM q GROUP BY Fifth ORDER BY Fifth;


/* ---- 8. Amounts: long tail (median vs P90 vs max) ----------------- */
SELECT DISTINCT t.DocTypeName,
       PERCENTILE_CONT(0.5) WITHIN GROUP (ORDER BY d.TotalAmount) OVER (PARTITION BY d.DocTypeId) AS Median,
       PERCENTILE_CONT(0.9) WITHIN GROUP (ORDER BY d.TotalAmount) OVER (PARTITION BY d.DocTypeId) AS P90,
       MAX(d.TotalAmount) OVER (PARTITION BY d.DocTypeId) AS MaxAmount
FROM dbo.Document d
JOIN dbo.DocumentType t ON t.DocTypeId = d.DocTypeId;


/* ---- 9. Typos for the fuzzy-search demo --------------------------- */
SELECT TOP 20 DocumentCode, DocumentName
FROM dbo.Document
WHERE DocumentName LIKE N'%labtop%' OR DocumentName LIKE N'%maintainance%'
   OR DocumentName LIKE N'%equipmnet%' OR DocumentName LIKE N'%quaterly%';


/* ---- 10. Disputed invoices (~5%) ---------------------------------- */
SELECT COUNT(*) AS Invoices,
       SUM(CASE WHEN MatchStatus = 2 THEN 1 ELSE 0 END) AS Disputed,
       CAST(100.0 * SUM(CASE WHEN MatchStatus = 2 THEN 1 ELSE 0 END) / COUNT(*) AS DECIMAL(5, 1)) AS PctDisputed
FROM dbo.Invoice WHERE SubTypeId = 1;      -- PO-based

SELECT TOP 10 d.DocumentCode, i.SupplierInvoiceNumber, il.Description, il.QuantityVariance, il.PriceVariance
FROM dbo.InvoiceLine il
JOIN dbo.Invoice i  ON i.DocumentId = il.DocumentId
JOIN dbo.Document d ON d.DocumentId = il.DocumentId
WHERE il.MatchStatus = 2
ORDER BY d.DocumentId;


/* ---- 11. Tree mapping levels PER DOCUMENT (target: L1 5 / L2 12 / L3 18 / leaf 65) */
-- Category: one level per document = the deepest of its mapped categories.
-- (Small known drift: non-PO invoices map at L2, and an all-service-lines document
--  picked "leaf" shows as L3, because service lines are L3 by design.)
WITH lv AS (SELECT CategoryId, 0 AS Lvl FROM dbo.Category WHERE CategoryId = 2
            UNION ALL
            SELECT c.CategoryId, lv.Lvl + 1 FROM dbo.Category c JOIN lv ON c.ParentId = lv.CategoryId),
     perDoc AS (SELECT dc.DocumentId, MAX(lv.Lvl) AS Lvl
                FROM dbo.Document_Category dc JOIN lv ON lv.CategoryId = dc.CategoryId
                GROUP BY dc.DocumentId)
SELECT 'Category' AS Tree, Lvl AS MappedLevel, COUNT(*) AS Docs,
       CAST(100.0 * COUNT(*) / SUM(COUNT(*)) OVER () AS DECIMAL(5, 1)) AS PctOfDocs
FROM perDoc
GROUP BY Lvl ORDER BY Lvl;

-- Organisation: exactly one mapping per document, so this is a direct per-document count.
WITH lv AS (SELECT OrgId, 0 AS Lvl FROM dbo.Organisation WHERE OrgId = 2
            UNION ALL
            SELECT o.OrgId, lv.Lvl + 1 FROM dbo.Organisation o JOIN lv ON o.ParentId = lv.OrgId)
SELECT 'Organisation' AS Tree, lv.Lvl AS MappedLevel, COUNT(*) AS Docs,
       CAST(100.0 * COUNT(*) / SUM(COUNT(*)) OVER () AS DECIMAL(5, 1)) AS PctOfDocs
FROM dbo.Document_Organisation x JOIN lv ON lv.OrgId = x.OrgId
GROUP BY lv.Lvl ORDER BY lv.Lvl;


/* ---- 12. Preview of the session-10 claim: ancestors vs descendants  */
/*      IDs a document carries: our pathIds (nodes + ancestors, no    */
/*      duplicates) vs the rejected design (all descendants).         */
IF OBJECT_ID('tempdb..#closure') IS NOT NULL DROP TABLE #closure;
WITH closure AS (SELECT CategoryId AS NodeId, CategoryId AS AncestorId, ParentId FROM dbo.Category
                 UNION ALL
                 SELECT cl.NodeId, c.CategoryId, c.ParentId
                 FROM closure cl JOIN dbo.Category c ON c.CategoryId = cl.ParentId)
SELECT NodeId, AncestorId INTO #closure FROM closure OPTION (MAXRECURSION 10);

CREATE CLUSTERED INDEX IX_closure_Node ON #closure (NodeId);   -- speeds up the per-document join

WITH descLen AS (SELECT AncestorId AS NodeId, COUNT(*) - 1 AS Ids FROM #closure GROUP BY AncestorId),
     -- ours = what pathIds really stores: mapped nodes + all ancestors, each ID once (DISTINCT)
     ours    AS (SELECT dc.DocumentId, COUNT(DISTINCT cl.AncestorId) AS Ids
                 FROM dbo.Document_Category dc
                 JOIN #closure cl ON cl.NodeId = dc.CategoryId
                 GROUP BY dc.DocumentId),
     -- rejected design: every descendant of every mapped node
     descs   AS (SELECT dc.DocumentId, SUM(ds.Ids) AS Ids
                 FROM dbo.Document_Category dc
                 JOIN descLen ds ON ds.NodeId = dc.CategoryId
                 GROUP BY dc.DocumentId)
SELECT CAST(AVG(1.0 * o.Ids) AS DECIMAL(10, 1))                       AS AvgIdsPerDoc_Ours,
       CAST(AVG(1.0 * d.Ids) AS DECIMAL(10, 1))                       AS AvgIdsPerDoc_Descendants,
       SUM(CAST(o.Ids AS BIGINT))                                     AS TotalIds_Ours,
       SUM(CAST(d.Ids AS BIGINT))                                     AS TotalIds_Descendants,
       CAST(1.0 * SUM(CAST(d.Ids AS BIGINT)) / SUM(CAST(o.Ids AS BIGINT)) AS DECIMAL(10, 1)) AS TimesBigger
FROM ours o
JOIN descs d ON d.DocumentId = o.DocumentId;
-- pathIds include the technical root and business root, as in ADR-004. Category tree only.
