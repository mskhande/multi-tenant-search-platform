/* =====================================================================
   load-tests/get-data.sql    Read-only. Run by run.ps1 in Tenant_Acme.
   Picks the users, suppliers, codes and document IDs for the load test and
   returns them as one JSON text. Always the same ones for the same data
   (ordered by a hash), so two runs can be compared.
   ===================================================================== */
SET NOCOUNT ON;

DECLARE @json NVARCHAR(MAX);

WITH Person AS (
    SELECT u.GlobalUserId, u.Email,
           CASE WHEN u.GlobalUserId % 10000000000 IN (2, 15) THEN 'admin'          -- platform + tenant admin
                WHEN u.GlobalUserId % 10000000000 < 16       THEN NULL             -- planted test users: too few documents
                WHEN a.Po = 1 AND a.Inv = 1 THEN 'approver'
                WHEN a.Po = 1               THEN 'buyer'
                WHEN a.Inv = 1              THEN 'apclerk'
                WHEN a.Gr = 1               THEN 'receiver'
                ELSE 'requester' END AS Role
    FROM dbo.[User] u
    CROSS APPLY (SELECT MAX(CASE WHEN x.ActivityId = 2001 THEN 1 ELSE 0 END) AS Po,
                        MAX(CASE WHEN x.ActivityId = 3001 THEN 1 ELSE 0 END) AS Gr,
                        MAX(CASE WHEN x.ActivityId = 4001 THEN 1 ELSE 0 END) AS Inv
                 FROM dbo.UserActivity x WHERE x.GlobalUserId = u.GlobalUserId) a
    WHERE u.IsActive = 1
), Ranked AS (
    SELECT Email, Role, ROW_NUMBER() OVER (PARTITION BY Role ORDER BY HASHBYTES('MD5', CAST(GlobalUserId AS VARBINARY(8)))) AS Nr
    FROM Person
    WHERE Role IS NOT NULL AND Email COLLATE Latin1_General_BIN NOT LIKE '%[^A-Za-z0-9.@_-]%'
)
SELECT @json = (
    SELECT
        JSON_QUERY((SELECT Email AS email, Role AS role FROM Ranked
                    WHERE Nr <= CASE Role WHEN 'buyer' THEN 15 WHEN 'approver' THEN 5 ELSE 10 END
                    ORDER BY Role, Nr FOR JSON PATH)) AS users,
        JSON_QUERY((SELECT TOP (25) Name AS name FROM dbo.Supplier
                    WHERE IsActive = 1 AND Name NOT LIKE N'ZZ %' AND Name COLLATE Latin1_General_BIN NOT LIKE N'%[^A-Za-z0-9 ]%'
                    ORDER BY HASHBYTES('MD5', CAST(SupplierId AS VARBINARY(4))) FOR JSON PATH)) AS suppliers,
        JSON_QUERY((SELECT TOP (300) DocumentId AS id, DocumentCode AS code FROM dbo.Document
                    WHERE IsDeleted = 0 AND DocumentId > 188
                    ORDER BY HASHBYTES('MD5', CAST(DocumentId AS VARBINARY(8))) FOR JSON PATH)) AS documents
    FOR JSON PATH, WITHOUT_ARRAY_WRAPPER);

SELECT @json;
GO
