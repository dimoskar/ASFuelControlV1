-- SQL Server 2008 R2. Inspect the UTF-8 Samtec request inside the workflow
-- snapshot. The serialized field names, base64, UID and payment fields are ASCII.
SET NOCOUNT ON;
DECLARE @uid uniqueidentifier = 'e8597ade-0383-4a20-89de-359fc5d615da';
DECLARE @snapshot varchar(max), @encoded varchar(max), @wire varchar(max);
DECLARE @format int, @start int, @finish int, @payments int, @endPayments int;
DECLARE @xml xml = N'';

SELECT @snapshot = CONVERT(varchar(max), w.Payload)
FROM ASFuelControlDB.dbo.FiscalInvoiceWorkflow AS w
JOIN ASFuelControlDB.dbo.Invoice AS i ON i.InvoiceId = w.InvoiceId
WHERE i.InvoiceId = @uid AND i.[Number] = 9259;

SET @format = CHARINDEX('"PayloadFormat":"samtec-sign-json/v1"', @snapshot);
SET @start = CHARINDEX('"Payload":"', @snapshot, @format);
IF ISNULL(@format, 0) = 0 OR ISNULL(@start, 0) = 0
BEGIN
    RAISERROR('Cannot identify the saved Samtec signing payload.', 16, 1);
    RETURN;
END;
SET @start = @start + LEN('"Payload":"');
SET @finish = CHARINDEX('"', @snapshot, @start);
IF @finish <= @start
BEGIN
    RAISERROR('Invalid saved payload encoding.', 16, 1);
    RETURN;
END;
SET @encoded = SUBSTRING(@snapshot, @start, @finish - @start);
SET @wire = CONVERT(varchar(max), @xml.value('xs:base64Binary(sql:variable("@encoded"))', 'varbinary(max)'));
SET @payments = CHARINDEX('"Payments":[', @wire);
SET @endPayments = CHARINDEX(']', @wire, @payments);
IF CHARINDEX('"JobType":"Sign"', @wire) = 0
    OR CHARINDEX('"InvoiceUID":"' + LOWER(CONVERT(varchar(36), @uid)) + '"', LOWER(@wire) COLLATE Latin1_General_CI_AS) = 0
    OR @payments = 0 OR @endPayments <= @payments
BEGIN
    RAISERROR('Decoded payload does not identify this signing request and payment.', 16, 1);
    RETURN;
END;
SELECT @uid AS InvoiceUID, SUBSTRING(@wire, @payments, @endPayments - @payments + 1) AS SavedSamtecPayments;
