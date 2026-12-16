-- Run in the ASFuelControl station database. Both result sets are read-only.
DECLARE @InvoiceNumber int = 5409;
DECLARE @InvoiceDate date = '20261214';
-- Set this to the catalog invoice's ID if more than one type or series matches.
DECLARE @InvoiceId uniqueidentifier = NULL;

-- 1. Identify the catalog document and its editor settings.
SELECT i.InvoiceId, t.Abbreviation, i.Series, i.Number, i.TransactionDate,
       i.TotalAmount, t.Printable, t.DispenserType, t.IsLaserPrint
FROM dbo.Invoice AS i
JOIN dbo.InvoiceType AS t ON t.InvoiceTypeId = i.InvoiceTypeId
WHERE i.Number = @InvoiceNumber
  AND i.TransactionDate >= @InvoiceDate AND i.TransactionDate < DATEADD(day, 1, @InvoiceDate)
  AND (@InvoiceId IS NULL OR i.InvoiceId = @InvoiceId)
ORDER BY i.InvoiceId;

-- 2. Trace each invoice line to the sale, nozzle and pump.
-- The editor also follows parent-line links when a line has no sale of its own.
;WITH Targets AS (
    SELECT i.InvoiceId
    FROM dbo.Invoice AS i
    WHERE i.Number = @InvoiceNumber
      AND i.TransactionDate >= @InvoiceDate AND i.TransactionDate < DATEADD(day, 1, @InvoiceDate)
      AND (@InvoiceId IS NULL OR i.InvoiceId = @InvoiceId)
), LinePath AS (
    SELECT doc.InvoiceId, l.InvoiceLineId AS RootLineId,
           l.InvoiceLineId AS EvidenceLineId, 0 AS ParentDepth,
           CAST('/' + CONVERT(varchar(36), l.InvoiceLineId) + '/' AS varchar(max)) AS Visited
    FROM Targets AS doc
    JOIN dbo.InvoiceLine AS l ON l.InvoiceId = doc.InvoiceId
    UNION ALL
    SELECT p.InvoiceId, p.RootLineId, r.ParentLineId,
           p.ParentDepth + 1, CAST(p.Visited + CONVERT(varchar(36), r.ParentLineId) + '/' AS varchar(max))
    FROM LinePath AS p
    JOIN dbo.InvoiceLineRelation AS r ON r.ChildRelationId = p.EvidenceLineId
    WHERE CHARINDEX('/' + CONVERT(varchar(36), r.ParentLineId) + '/', p.Visited) = 0
)
SELECT p.InvoiceId, i.Number, p.RootLineId, root.Volume,
       p.ParentDepth, p.EvidenceLineId, l.SaleTransactionId, s.NozzleId,
       n.Name AS NozzleName, d.DispenserId, d.DispenserNumber,
       CASE WHEN l.SaleTransactionId IS NULL THEN 'No sale linked to this line'
            WHEN s.SalesTransactionId IS NULL THEN 'Linked sale row missing'
            WHEN n.NozzleId IS NULL THEN 'Sale nozzle missing'
            WHEN d.DispenserId IS NULL THEN 'Nozzle dispenser missing'
            WHEN n.FuelTypeId <> root.FuelTypeId THEN 'Pump found; nozzle fuel differs from invoice line'
            ELSE 'Pump and nozzle found' END AS Finding
FROM LinePath AS p
JOIN dbo.Invoice AS i ON i.InvoiceId = p.InvoiceId
JOIN dbo.InvoiceLine AS root ON root.InvoiceLineId = p.RootLineId
JOIN dbo.InvoiceLine AS l ON l.InvoiceLineId = p.EvidenceLineId
LEFT JOIN dbo.SalesTransaction AS s ON s.SalesTransactionId = l.SaleTransactionId
LEFT JOIN dbo.Nozzle AS n ON n.NozzleId = s.NozzleId
LEFT JOIN dbo.Dispenser AS d ON d.DispenserId = n.DispenserId
ORDER BY p.InvoiceId, p.RootLineId, p.ParentDepth, p.EvidenceLineId
OPTION (MAXRECURSION 0);
