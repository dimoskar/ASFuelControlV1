/*
    Run in SSMS against the site's ASFuelControl database. Read-only.
    Set @InvoiceId if known, or use the number, date, type and series below.
    A blank series matches both NULL and an empty series. NULL disables the series filter.
    The default inputs identify sales invoice 495 from 30 November 2026.

    For a Samtec comparison, use the Signing row with CurrentState = Signed.
    OutcomeJson contains the raw device Response and its signature/QR when saved.
    RequestPayloadBase64 preserves the original UTF-8 bytes, including Greek text.
    Copy the full cell, then decode it locally in PowerShell:
      [Text.Encoding]::UTF8.GetString([Convert]::FromBase64String((Get-Clipboard -Raw)))
*/

SET NOCOUNT ON;

DECLARE @InvoiceId uniqueidentifier = NULL;
DECLARE @Number int = 495;
DECLARE @InvoiceDate date = '20261130';
DECLARE @OfficialType int = 165;
DECLARE @Series nvarchar(10) = N'';

IF OBJECT_ID(N'dbo.Invoice', N'U') IS NULL OR OBJECT_ID(N'dbo.InvoiceType', N'U') IS NULL
BEGIN
    RAISERROR(N'Select the site ASFuelControl database in SSMS.', 16, 1);
    RETURN;
END;

IF @InvoiceId IS NULL
BEGIN
    DECLARE @MatchCount int;

    SELECT TOP (2) @InvoiceId = i.InvoiceId
    FROM dbo.Invoice AS i
    INNER JOIN dbo.InvoiceType AS t ON t.InvoiceTypeId = i.InvoiceTypeId
    WHERE i.Number = @Number
      AND i.TransactionDate >= @InvoiceDate
      AND i.TransactionDate < DATEADD(day, 1, @InvoiceDate)
      AND t.OfficialEnumerator = @OfficialType
      AND (@Series IS NULL OR ISNULL(i.Series, N'') = @Series);
    SET @MatchCount = @@ROWCOUNT;

    IF @MatchCount <> 1
    BEGIN
        RAISERROR(N'Invoice filters must match exactly one row. Check the inputs or set @InvoiceId.', 16, 1);
        RETURN;
    END;
END;

IF NOT EXISTS (SELECT 1 FROM dbo.Invoice WHERE InvoiceId = @InvoiceId)
BEGIN
    RAISERROR(N'The invoice was not found in the selected database.', 16, 1);
    RETURN;
END;

SELECT DB_NAME() AS DatabaseName, i.InvoiceId, i.[Number], i.Series, i.TransactionDate,
       t.OfficialEnumerator AS OfficialType, t.Description AS InvoiceType,
       i.TotalAmount, i.InvoiceSignature, i.QRCodeData, i.IsPrinted
FROM dbo.Invoice AS i
INNER JOIN dbo.InvoiceType AS t ON t.InvoiceTypeId = i.InvoiceTypeId
WHERE i.InvoiceId = @InvoiceId;

IF OBJECT_ID(N'dbo.FiscalAttempt', N'U') IS NOT NULL
   AND OBJECT_ID(N'dbo.FiscalAttemptRevision', N'U') IS NOT NULL
BEGIN
    EXEC sys.sp_executesql N'
        SELECT a.Family, a.Operation, a.AttemptId, a.PayloadFormat, a.Scope AS FiscalScope,
               r.State AS CurrentState, a.CreatedUtc, r.RecordedUtc, a.RequestSha256,
               DATALENGTH(a.RequestPayload) AS RequestPayloadBytes,
               (SELECT a.RequestPayload AS [text()] FOR XML PATH(''''), BINARY BASE64) AS RequestPayloadBase64,
               r.SnapshotJson AS OutcomeJson
        FROM dbo.FiscalAttempt AS a
        INNER JOIN dbo.FiscalAttemptRevision AS r
            ON r.AttemptId = a.AttemptId AND r.Revision = a.CurrentRevision
        WHERE a.DocumentKind = 1
          AND a.DocumentId = @InvoiceId
          AND a.Family IN (''Signing'', ''Submission'')
        ORDER BY a.AttemptSequence DESC;

        IF @@ROWCOUNT = 0
            PRINT N''No signing or submission attempts were recorded for this invoice.'';',
        N'@InvoiceId uniqueidentifier', @InvoiceId;
END;
ELSE
BEGIN
    PRINT N'The fiscal attempt journal is unavailable. See the saved invoice signature and QR above.';
END;

IF OBJECT_ID(N'dbo.MyDataInvoice', N'U') IS NOT NULL
BEGIN
    EXEC sys.sp_executesql N'
        SELECT m.Mark, m.Uid, m.Status, m.DateTimeSent, m.CanceledByMark, m.CancelationMark
        FROM dbo.MyDataInvoice AS m
        WHERE m.InvoiceId = @InvoiceId AND m.Mark > 0
        ORDER BY m.DateTimeSent DESC, m.MyDataInvoiceId;

        IF @@ROWCOUNT = 0
            PRINT N''No positive myDATA MARK was recorded in the invoice projection.'';',
        N'@InvoiceId uniqueidentifier', @InvoiceId;
END;
