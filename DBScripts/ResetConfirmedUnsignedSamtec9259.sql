/* SQL Server 2008 R2. Run on ASFuelControlDB. Preview first, then change
   @Apply to 1 after reviewing the result. Applying records the operator's
   confirmation that Samtec verified this UID was unsigned. No device I/O.
   Refresh invoice 9259 after commit and use the application's issuance action.
*/
SET NOCOUNT ON;
SET XACT_ABORT ON;
SET ANSI_NULLS ON;
SET ANSI_PADDING ON;
SET ANSI_WARNINGS ON;
SET ARITHABORT ON;
SET CONCAT_NULL_YIELDS_NULL ON;
SET QUOTED_IDENTIFIER ON;
SET NUMERIC_ROUNDABORT OFF;

DECLARE @Apply bit = 0;
DECLARE @uid uniqueidentifier = 'e8597ade-0383-4a20-89de-359fc5d615da';
DECLARE @attempt uniqueidentifier = '0db36f89-8d6b-40a7-90c3-9fe3b17e1452';
DECLARE @originalHash char(64) = '6e50dfa2b385de8a0b46fc4ca88e5859bd16c68d780742195099b9387bc6ea1f';
DECLARE @resource nvarchar(255) = N'ASFuelControl.FiscalDocument:1:e8597ade03834a2089de359fc5d615da';

IF DB_NAME() <> N'ASFuelControlDB' OR @@TRANCOUNT <> 0 OR @Apply IS NULL
BEGIN
    RAISERROR('Select ASFuelControlDB and run outside an existing transaction.', 16, 1);
    RETURN;
END;

BEGIN TRY
    BEGIN TRANSACTION;
    DECLARE @lock int;
    EXEC @lock = sys.sp_getapplock @Resource=@resource, @LockMode='Exclusive',
        @LockOwner='Transaction', @LockTimeout=5000;
    IF @lock < 0 RAISERROR('Invoice is busy. Refresh and retry later.', 16, 1);

    IF OBJECT_ID(N'dbo.Samtec9259AttemptArchive') IS NOT NULL
        OR OBJECT_ID(N'dbo.Samtec9259RevisionArchive') IS NOT NULL
        RAISERROR('An archive already exists. This reset is one-time.', 16, 1);

    IF NOT EXISTS (
        SELECT 1 FROM dbo.Invoice i WITH (UPDLOCK,HOLDLOCK)
        JOIN dbo.InvoiceType t WITH (HOLDLOCK) ON t.InvoiceTypeId=i.InvoiceTypeId
        WHERE i.InvoiceId=@uid AND i.[Number]=9259 AND ISNULL(i.Series,N'')=N''
          AND t.OfficialEnumerator=222 AND i.TransactionDate>='20261211' AND i.TransactionDate<'20261212'
          AND i.PaymentType=0 AND i.TotalAmount=87.01 AND ISNULL(i.IsPrinted,0)=0
          AND NULLIF(i.InvoiceSignature,N'') IS NULL AND NULLIF(i.QRCodeData,N'') IS NULL)
        OR EXISTS (SELECT 1 FROM dbo.MyDataInvoice WITH (UPDLOCK,HOLDLOCK) WHERE InvoiceId=@uid)
        RAISERROR('Invoice identity, credit terms, print status or myDATA history changed.', 16, 1);

    DECLARE @scope nvarchar(1024);
    SELECT @scope=a.Scope FROM dbo.FiscalAttempt a WITH (UPDLOCK,HOLDLOCK)
    WHERE a.DocumentKind=1 AND a.DocumentId=@uid AND a.AttemptId=@attempt
        AND a.Family='Signing' AND a.Operation='Sign' AND a.PayloadFormat='samtec-sign-json/v1'
        AND a.RequestSha256=@originalHash AND a.CurrentRevision=8 AND a.BlocksNewAttempt=1;
    IF @scope IS NULL
        OR EXISTS (SELECT 1 FROM dbo.FiscalAttempt WITH (UPDLOCK,HOLDLOCK)
                   WHERE DocumentKind=1 AND DocumentId=@uid AND AttemptId<>@attempt)
        OR EXISTS (SELECT 1 FROM dbo.FiscalAttempt WITH (UPDLOCK,HOLDLOCK) WHERE OriginalAttemptId=@attempt)
        RAISERROR('The expected sole blocking attempt at revision 8 is no longer eligible.', 16, 1);

    DECLARE @revisions int;
    SELECT @revisions=COUNT(*) FROM dbo.FiscalAttemptRevision WITH (UPDLOCK,HOLDLOCK) WHERE AttemptId=@attempt;
    IF @revisions<>9
        OR EXISTS (SELECT 1 FROM dbo.FiscalAttemptRevision WHERE AttemptId=@attempt AND (State=N'Signed' OR Revision NOT BETWEEN 0 AND 8))
        OR NOT EXISTS (SELECT 1 FROM dbo.FiscalAttemptRevision WHERE AttemptId=@attempt AND Revision=7 AND State=N'Rejected'
                       AND CHARINDEX(N'ManualSamtecReconciliation', SnapshotJson)>0)
        OR NOT EXISTS (SELECT 1 FROM dbo.FiscalAttemptRevision WHERE AttemptId=@attempt AND Revision=8 AND State=N'Unknown'
                       AND CHARINDEX(N'The recorded device response remains unconfirmed: JsonReaderException', SnapshotJson)>0)
        RAISERROR('The recorded reconciliation and local parser failure no longer match.', 16, 1);

    -- Read the existing serializer layout. Fail closed on a different layout.
    DECLARE @snapshot varchar(max), @workflowHash char(64), @sign int, @format int, @payload int, @end int, @scopeStart int;
    SELECT @snapshot=CONVERT(varchar(max),Payload), @workflowHash=PayloadSha256
    FROM dbo.FiscalInvoiceWorkflow WITH (UPDLOCK,HOLDLOCK) WHERE InvoiceId=@uid;
    SET @sign=CHARINDEX('"Signing":{',@snapshot);
    SET @scopeStart=CHARINDEX('"Scope":',@snapshot,@sign);
    SET @format=CHARINDEX(',"PayloadFormat":"samtec-sign-json/v1"',@snapshot,@scopeStart);
    SET @payload=CHARINDEX('"Payload":"',@snapshot,@format);
    IF @snapshot IS NULL OR @sign=0 OR @scopeStart<=@sign OR @format<=@scopeStart OR @payload<=@format
        OR CHARINDEX('"Payment":null,"Invoice":',LEFT(@snapshot,@sign))=0
        RAISERROR('Cannot identify the expected signing workflow without a separate POS route.',16,1);
    SET @scopeStart=@scopeStart+LEN('"Scope":');
    -- The snapshot is UTF-8 and the journal scope is NVARCHAR. Decode UTF-8
    -- through an XML text node so non-ASCII device names also compare exactly.
    DECLARE @rawScope varchar(max)=SUBSTRING(@snapshot,@scopeStart,@format-@scopeStart);
    DECLARE @scopeXml xml=CONVERT(xml,CONVERT(varbinary(max),'<?xml version="1.0" encoding="UTF-8"?><s>'+
        REPLACE(REPLACE(REPLACE(@rawScope,'&','&amp;'),'<','&lt;'),'>','&gt;')+'</s>'));
    DECLARE @savedScope nvarchar(1024)=@scopeXml.value('(/s/text())[1]','nvarchar(1024)');
    IF @savedScope IS NULL OR @savedScope COLLATE Latin1_General_BIN2 <> @scope COLLATE Latin1_General_BIN2
        RAISERROR('Saved signing destination differs from the original Samtec scope.',16,1);

    SET @payload=@payload+LEN('"Payload":"');
    SET @end=CHARINDEX('"',@snapshot,@payload);
    IF @end<=@payload RAISERROR('Missing saved signing payload.',16,1);
    DECLARE @encoded varchar(max)=SUBSTRING(@snapshot,@payload,@end-@payload);
    DECLARE @decoder xml=N'';
    DECLARE @wire varchar(max)=CONVERT(varchar(max),@decoder.value('xs:base64Binary(sql:variable("@encoded"))','varbinary(max)'));
    DECLARE @credit varchar(200)='"Payments":[{"Type":5,"Description":null,"EftposTID":null,"EftposTransType":0,"Value":87.01,"PrintLine":null}]';
    IF @wire IS NULL OR CHARINDEX('"JobType":"Sign"',@wire)=0
        OR CHARINDEX('"InvoiceUID":"e8597ade-0383-4a20-89de-359fc5d615da"',@wire COLLATE Latin1_General_CI_AS)=0
        OR CHARINDEX('"InvoiceNo":"9259"',@wire)=0 OR CHARINDEX(@credit,@wire)=0
        RAISERROR('The saved request is no longer the verified credit request for invoice 9259.',16,1);

    IF @Apply=1
    BEGIN
        SELECT a.*, SYSUTCDATETIME() AS ArchivedUtc, ORIGINAL_LOGIN() AS ArchivedBy,
            N'Operator reports Samtec confirmed this UID unsigned; release saved credit request.' AS ResetReason,
            @workflowHash AS SavedWorkflowSha256
        INTO dbo.Samtec9259AttemptArchive FROM dbo.FiscalAttempt a WHERE a.AttemptId=@attempt;
        IF @@ROWCOUNT<>1 RAISERROR('Attempt archive count mismatch.',16,1);
        SELECT r.* INTO dbo.Samtec9259RevisionArchive FROM dbo.FiscalAttemptRevision r WHERE r.AttemptId=@attempt;
        IF @@ROWCOUNT<>@revisions RAISERROR('Revision archive count mismatch.',16,1);

        DELETE FROM dbo.FiscalAttemptRevision WHERE AttemptId=@attempt;
        IF @@ROWCOUNT<>@revisions RAISERROR('Revision removal count mismatch.',16,1);
        DELETE FROM dbo.FiscalAttempt WHERE AttemptId=@attempt AND DocumentId=@uid AND DocumentKind=1
            AND Family='Signing' AND Operation='Sign' AND CurrentRevision=8 AND BlocksNewAttempt=1;
        IF @@ROWCOUNT<>1 RAISERROR('Attempt removal count mismatch.',16,1);
    END;
    COMMIT TRANSACTION;
    SELECT CASE @Apply WHEN 1 THEN 'Applied' ELSE 'Preview' END AS Result,
        @uid AS InvoiceUID, @attempt AS OriginalAttempt, @revisions AS RevisionCount,
        @scope AS SigningScope, @credit AS SavedPayment;
END TRY
BEGIN CATCH
    IF XACT_STATE()<>0 ROLLBACK TRANSACTION;
    DECLARE @error nvarchar(2048)=ERROR_MESSAGE();
    RAISERROR(N'%s',16,1,@error);
END CATCH;
