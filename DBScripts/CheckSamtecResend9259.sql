/*
    No inputs. Read-only. SQL Server 2008 R2.
    Run on the station's SQL Server. This checks local records only.
    Missing local signature or payment records cannot confirm a Samtec/POS outcome.
*/
USE [ASFuelControlDB];
GO
SET NOCOUNT ON;

IF DB_NAME() <> N'ASFuelControlDB'
BEGIN
    RAISERROR(N'The expected station database could not be selected.', 16, 1);
    RETURN;
END;

DECLARE @InvoiceId uniqueidentifier = 'e8597ade-0383-4a20-89de-359fc5d615da';
DECLARE @SigningState nvarchar(32), @SigningAttemptId uniqueidentifier;
DECLARE @Revision bigint, @LastDispatchUtc datetime2(7);
DECLARE @PaymentType int, @HasSignature bit, @HasQr bit, @IsPrinted bit;

IF NOT EXISTS (SELECT 1 FROM dbo.Invoice WHERE InvoiceId = @InvoiceId AND [Number] = 9259)
BEGIN
    RAISERROR(N'Invoice 9259 with the expected UID was not found on this server.', 16, 1);
    RETURN;
END;

SELECT @PaymentType = PaymentType,
    @HasSignature = CASE WHEN NULLIF(InvoiceSignature, N'') IS NULL THEN 0 ELSE 1 END,
    @HasQr = CASE WHEN NULLIF(QRCodeData, N'') IS NULL THEN 0 ELSE 1 END,
    @IsPrinted = ISNULL(IsPrinted, 0)
FROM dbo.Invoice WHERE InvoiceId = @InvoiceId;

SELECT TOP (1) @SigningAttemptId = a.AttemptId, @Revision = a.CurrentRevision, @SigningState = r.State
FROM dbo.FiscalAttempt AS a
INNER JOIN dbo.FiscalAttemptRevision AS r ON r.AttemptId = a.AttemptId AND r.Revision = a.CurrentRevision
WHERE a.DocumentKind = 1 AND a.DocumentId = @InvoiceId AND a.Family = 'Signing' AND a.Operation = 'Sign'
ORDER BY a.AttemptSequence DESC;

SELECT @LastDispatchUtc = MAX(RecordedUtc)
FROM dbo.FiscalAttemptRevision WHERE AttemptId = @SigningAttemptId AND State = N'Signing';

SELECT DB_NAME() AS DatabaseName, 9259 AS InvoiceNumber, @InvoiceId AS InvoiceId,
    @SigningAttemptId AS SigningAttemptId, @Revision AS CurrentRevision,
    @SigningState AS SigningState, @LastDispatchUtc AS LastDispatchUtc,
    @PaymentType AS HostPaymentType, @HasSignature AS HasSavedSignature, @HasQr AS HasSavedQr,
    @IsPrinted AS IsPrinted, SYSUTCDATETIME() AS DatabaseUtc,
    CASE
        WHEN @SigningState = N'Signed' OR @HasSignature = 1 OR @HasQr = 1
            THEN N'Existing signing evidence. Verify and continue the existing issuance.'
        WHEN @IsPrinted = 1 THEN N'Existing print evidence requires reconciliation.'
        WHEN @SigningState IN (N'Unknown', N'Signing')
            THEN N'Resend held. Confirm the original outcome with Samtec and the POS journal.'
        WHEN @SigningState IN (N'Rejected', N'FailedBeforeDispatch')
            THEN N'The local signing state changed. Review the invoice in the application.'
        ELSE N'Review the invoice before sending.'
    END AS NextAction;

SELECT a.Family, a.Operation, a.AttemptId, a.CurrentRevision, r.State, r.RecordedUtc
FROM dbo.FiscalAttempt AS a
LEFT JOIN dbo.FiscalAttemptRevision AS r ON r.AttemptId = a.AttemptId AND r.Revision = a.CurrentRevision
WHERE a.DocumentKind = 1 AND a.DocumentId = @InvoiceId
ORDER BY a.AttemptSequence DESC;
