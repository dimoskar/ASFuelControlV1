/*
    Adopt recorded direct-myDATA acceptance for the two original invoices.
    SQL Server 2008 R2 (10.50.1600). Run the entire file in one SSMS query window.
    Edit the settings in the OPERATOR SETTINGS section below the temporary procedures.

    1. Run with @Apply = 0 against the station database. Review both rows.
    2. Verify each MARK in the original myDATA environment against the displayed
       issuer, branch, issue date, series, number and UID, including cancellation.
    3. Preview uses the latest saved configuration by default. Check its revision,
       date, environment, user and credential profile against BOTH original sends.
       To preview a historical revision, set @ConfigurationRevision to its number.
    4. Fill in @ExpectedDatabase and set @VerifiedInMyData = 1 after verification.
       Set @Apply = 1 in the same SSMS connection to use the previewed revision.
       In another connection, specify that revision explicitly. Retry only the credits.

    This batch changes only the parents' journal and fiscal document leases.
    It makes no external calls. The journal identifies the legacy evidence and
    labels its normalized compatibility response; it records no HTTP exchange.
    Tested with synthetic invoices on LocalDB at compatibility level 100 and
    checked with the SQL Server 2008 grammar. Native build 10.50.1600 was unavailable.
*/
-- These helpers are local to this SSMS connection.
IF OBJECT_ID('tempdb..#LegacyUtf8') IS NOT NULL DROP PROCEDURE #LegacyUtf8;
IF OBJECT_ID('tempdb..#LegacySha256') IS NOT NULL DROP PROCEDURE #LegacySha256;
IF OBJECT_ID('tempdb..#LegacyJsonString') IS NOT NULL DROP PROCEDURE #LegacyJsonString;
IF OBJECT_ID('tempdb..#LegacyRouteFields') IS NOT NULL DROP PROCEDURE #LegacyRouteFields;
IF OBJECT_ID('tempdb..#LegacyReadString') IS NOT NULL DROP PROCEDURE #LegacyReadString;
GO
-- Read one JSON string token, advancing past its closing quote (SQL 2008 has no JSON functions).
CREATE PROCEDURE #LegacyReadString @json nvarchar(max), @pos int OUTPUT, @value nvarchar(max) OUTPUT
AS
BEGIN
    SET NOCOUNT ON;
    SET @value = N'';
    SET @pos = @pos + 1;
    DECLARE @quote int, @slash int, @escape nchar(1), @hex nvarchar(4);
    WHILE 1 = 1
    BEGIN
        SET @quote = CHARINDEX(N'"', @json COLLATE Latin1_General_BIN2, @pos);
        IF @quote = 0 RAISERROR('Unterminated configuration JSON string.', 16, 1);
        SET @slash = CHARINDEX(N'\', SUBSTRING(@json COLLATE Latin1_General_BIN2, @pos, @quote - @pos));
        IF @slash = 0
        BEGIN
            SET @value = @value + SUBSTRING(@json COLLATE Latin1_General_BIN2, @pos, @quote - @pos);
            SET @pos = @quote + 1;
            RETURN;
        END;
        SET @value = @value + SUBSTRING(@json COLLATE Latin1_General_BIN2, @pos, @slash - 1);
        SET @pos = @pos + @slash;
        SET @escape = SUBSTRING(@json COLLATE Latin1_General_BIN2, @pos, 1);
        IF @escape COLLATE Latin1_General_BIN2 = N'u'
        BEGIN
            SET @hex = SUBSTRING(@json COLLATE Latin1_General_BIN2, @pos + 1, 4);
            IF LEN(@hex) <> 4 OR @hex COLLATE Latin1_General_BIN2 LIKE N'%[^0-9A-Fa-f]%'
                RAISERROR('Invalid Unicode escape in configuration JSON.', 16, 1);
            SET @value = @value + NCHAR(CONVERT(int, CONVERT(binary(2), @hex, 2)));
            SET @pos = @pos + 4;
        END
        ELSE
        BEGIN
            IF @escape COLLATE Latin1_General_BIN2 NOT IN (N'"',N'\',N'/',N'b',N'f',N'n',N'r',N't')
                RAISERROR('Invalid escape in configuration JSON.', 16, 1);
            SET @value = @value + CASE @escape COLLATE Latin1_General_BIN2
                WHEN N'b' THEN NCHAR(8) WHEN N'f' THEN NCHAR(12) WHEN N'n' THEN NCHAR(10)
                WHEN N'r' THEN NCHAR(13) WHEN N't' THEN NCHAR(9) ELSE @escape END;
        END;
        SET @pos = @pos + 1;
    END;
END;
GO
-- Read only top-level members from the application's serialized configuration or route.
CREATE PROCEDURE #LegacyRouteFields @json nvarchar(max), @root bit
AS
BEGIN
    SET NOCOUNT ON;
    DECLARE @pos int = 1, @length int = DATALENGTH(@json) / 2, @start int, @depth int;
    DECLARE @key nvarchar(max), @value nvarchar(max), @ignored nvarchar(max), @kind nchar(1), @ch nchar(1);
    DECLARE @fields TABLE (Name nvarchar(50) COLLATE Latin1_General_BIN2 PRIMARY KEY, Kind nchar(1), Value nvarchar(max));
    WHILE UNICODE(SUBSTRING(@json COLLATE Latin1_General_BIN2, @pos, 1)) IN (9,10,13,32) SET @pos = @pos + 1;
    IF SUBSTRING(@json COLLATE Latin1_General_BIN2, @pos, 1) <> N'{' RAISERROR('Expected a configuration JSON object.', 16, 1);
    SET @pos = @pos + 1;
    WHILE @pos <= @length
    BEGIN
        WHILE UNICODE(SUBSTRING(@json COLLATE Latin1_General_BIN2, @pos, 1)) IN (9,10,13,32) SET @pos = @pos + 1;
        IF SUBSTRING(@json COLLATE Latin1_General_BIN2, @pos, 1) = N'}' BREAK;
        IF SUBSTRING(@json COLLATE Latin1_General_BIN2, @pos, 1) <> N'"' RAISERROR('Expected a configuration property name.', 16, 1);
        EXEC #LegacyReadString @json, @pos OUTPUT, @key OUTPUT;
        WHILE UNICODE(SUBSTRING(@json COLLATE Latin1_General_BIN2, @pos, 1)) IN (9,10,13,32) SET @pos = @pos + 1;
        IF SUBSTRING(@json COLLATE Latin1_General_BIN2, @pos, 1) <> N':' RAISERROR('Invalid configuration property.', 16, 1);
        SET @pos = @pos + 1;
        WHILE UNICODE(SUBSTRING(@json COLLATE Latin1_General_BIN2, @pos, 1)) IN (9,10,13,32) SET @pos = @pos + 1;
        SET @kind = SUBSTRING(@json COLLATE Latin1_General_BIN2, @pos, 1);
        SET @start = @pos;
        IF @kind = N'"'
            EXEC #LegacyReadString @json, @pos OUTPUT, @value OUTPUT;
        ELSE IF @kind IN (N'{', N'[')
        BEGIN
            SET @depth = 0;
            WHILE @pos <= @length
            BEGIN
                SET @ch = SUBSTRING(@json COLLATE Latin1_General_BIN2, @pos, 1);
                IF @ch = N'"'
                    EXEC #LegacyReadString @json, @pos OUTPUT, @ignored OUTPUT;
                ELSE
                BEGIN
                    IF @ch IN (N'{', N'[') SET @depth = @depth + 1;
                    IF @ch IN (N'}', N']') SET @depth = @depth - 1;
                    SET @pos = @pos + 1;
                END;
                IF @depth = 0 BREAK;
            END;
            IF @depth <> 0 RAISERROR('Incomplete nested configuration value.', 16, 1);
            SET @value = SUBSTRING(@json COLLATE Latin1_General_BIN2, @start, @pos - @start);
        END
        ELSE
        BEGIN
            WHILE @pos <= @length AND UNICODE(SUBSTRING(@json COLLATE Latin1_General_BIN2, @pos, 1)) NOT IN (9,10,13,32,44,125)
                SET @pos = @pos + 1;
            SET @value = SUBSTRING(@json COLLATE Latin1_General_BIN2, @start, @pos - @start);
        END;
        IF (@root = 1 AND @key COLLATE Latin1_General_BIN2 = N'DirectMyData') OR
           (@root = 0 AND @key COLLATE Latin1_General_BIN2 IN
             (N'ProviderKey',N'TestMode',N'Account',N'CredentialProfile',N'IssuerVat',N'IssuerBranch',N'MyDataBaseUrl'))
        BEGIN
            IF EXISTS (SELECT 1 FROM @fields WHERE Name = @key)
                RAISERROR('Duplicate direct myDATA configuration field.', 16, 1);
            INSERT @fields VALUES (@key, @kind, @value);
        END;
        WHILE UNICODE(SUBSTRING(@json COLLATE Latin1_General_BIN2, @pos, 1)) IN (9,10,13,32) SET @pos = @pos + 1;
        IF SUBSTRING(@json COLLATE Latin1_General_BIN2, @pos, 1) = N'}' BREAK;
        IF SUBSTRING(@json COLLATE Latin1_General_BIN2, @pos, 1) <> N',' RAISERROR('Invalid configuration JSON delimiter.', 16, 1);
        SET @pos = @pos + 1;
    END;
    IF SUBSTRING(@json COLLATE Latin1_General_BIN2, @pos, 1) <> N'}' RAISERROR('Incomplete configuration object.', 16, 1);
    SELECT Name, Kind, Value FROM @fields;
END;
GO
CREATE PROCEDURE #LegacyUtf8 @Text nvarchar(max), @Bytes varbinary(max) OUTPUT
AS
BEGIN
    SET NOCOUNT ON;
    DECLARE @i int = 1, @length int = DATALENGTH(@Text) / 2, @code int, @low int;
    DECLARE @chunk varbinary(8000) = 0x;
    SET @Bytes = 0x;
    WHILE @i <= @length
    BEGIN
        SET @code = UNICODE(SUBSTRING(@Text COLLATE Latin1_General_BIN2, @i, 1));
        SET @i = @i + 1;
        IF @code BETWEEN 55296 AND 56319
        BEGIN
            SET @low = UNICODE(SUBSTRING(@Text COLLATE Latin1_General_BIN2, @i, 1));
            IF @i > @length OR @low NOT BETWEEN 56320 AND 57343
                RAISERROR('Unpaired UTF-16 high surrogate in the archived request.', 16, 1);
            SET @code = 65536 + (@code - 55296) * 1024 + @low - 56320;
            SET @i = @i + 1;
        END;
        IF @code BETWEEN 56320 AND 57343
            RAISERROR('Unpaired UTF-16 low surrogate in the archived request.', 16, 1);

        SET @chunk = @chunk + CASE
            WHEN @code < 128 THEN CONVERT(varbinary(1), @code)
            WHEN @code < 2048 THEN CONVERT(varbinary(1), 192 + @code / 64)
                                 + CONVERT(binary(1), 128 + @code % 64)
            WHEN @code < 65536 THEN CONVERT(varbinary(1), 224 + @code / 4096)
                                  + CONVERT(binary(1), 128 + @code / 64 % 64)
                                  + CONVERT(binary(1), 128 + @code % 64)
            ELSE CONVERT(varbinary(1), 240 + @code / 262144)
               + CONVERT(binary(1), 128 + @code / 4096 % 64)
               + CONVERT(binary(1), 128 + @code / 64 % 64)
               + CONVERT(binary(1), 128 + @code % 64) END;
        IF DATALENGTH(@chunk) >= 7996
        BEGIN
            SET @Bytes = @Bytes + @chunk;
            SET @chunk = 0x;
        END;
    END;
    SET @Bytes = @Bytes + @chunk;
END;
GO
CREATE PROCEDURE #LegacyJsonString @Value nvarchar(max) OUTPUT
AS
BEGIN
    SET NOCOUNT ON;
    DECLARE @i int = 1, @length int = DATALENGTH(@Value) / 2, @code int, @ch nchar(1);
    DECLARE @quoted nvarchar(max) = N'"', @chunk nvarchar(4000) = N'';
    WHILE @i <= @length
    BEGIN
        SET @ch = SUBSTRING(@Value COLLATE Latin1_General_BIN2, @i, 1);
        SET @code = UNICODE(@ch);
        SET @chunk = @chunk + CASE WHEN @code = 34 THEN N'\"' WHEN @code = 92 THEN N'\\'
            WHEN @code < 32 THEN N'\u00' + CONVERT(nvarchar(2), CONVERT(binary(1), @code), 2)
            ELSE @ch END;
        IF DATALENGTH(@chunk) >= 7988
        BEGIN
            SET @quoted = @quoted + @chunk;
            SET @chunk = N'';
        END;
        SET @i = @i + 1;
    END;
    SET @Value = CASE WHEN @Value IS NULL THEN N'null' ELSE @quoted + @chunk + N'"' END;
END;
GO
CREATE PROCEDURE #LegacySha256 @Message varbinary(max), @Hex char(64) OUTPUT
AS
BEGIN
    SET NOCOUNT ON;
    -- SHA-256 words are unsigned 32-bit integers. BIGINT holds their intermediate sums.
    DECLARE @mod bigint = 4294967296, @mask bigint = 4294967295, @size bigint = DATALENGTH(@Message);
    DECLARE @constants varbinary(256) =
        0x428a2f9871374491b5c0fbcfe9b5dba53956c25b59f111f1923f82a4ab1c5ed5
      + 0xd807aa9812835b01243185be550c7dc372be5d7480deb1fe9bdc06a7c19bf174
      + 0xe49b69c1efbe47860fc19dc6240ca1cc2de92c6f4a7484aa5cb0a9dc76f988da
      + 0x983e5152a831c66db00327c8bf597fc7c6e00bf3d5a7914706ca635114292967
      + 0x27b70a852e1b21384d2c6dfc53380d13650a7354766a0abb81c2c92e92722c85
      + 0xa2bfe8a1a81a664bc24b8b70c76c51a3d192e819d6990624f40e3585106aa070
      + 0x19a4c1161e376c082748774c34b0bcb5391c0cb34ed8aa4a5b9cca4f682e6ff3
      + 0x748f82ee78a5636f84c878148cc7020890befffaa4506cebbef9a3f7c67178f2;
    DECLARE @zeroes binary(64) = 0x00, @offset bigint = 1;
    SET @Message = @Message + 0x80 + SUBSTRING(@zeroes, 1, (64 - (@size + 9) % 64) % 64)
                 + CONVERT(binary(8), @size * 8);

    DECLARE @h0 bigint = 1779033703, @h1 bigint = 3144134277, @h2 bigint = 1013904242, @h3 bigint = 2773480762,
            @h4 bigint = 1359893119, @h5 bigint = 2600822924, @h6 bigint = 528734635, @h7 bigint = 1541459225;
    DECLARE @a bigint, @b bigint, @c bigint, @d bigint, @e bigint, @f bigint, @g bigint, @h bigint;
    DECLARE @w varbinary(256), @x bigint, @y bigint, @s0 bigint, @s1 bigint,
            @word bigint, @t1 bigint, @t2 bigint, @round int;
    WHILE @offset <= DATALENGTH(@Message)
    BEGIN
        SELECT @w = SUBSTRING(@Message, @offset, 64), @round = 0,
               @a = @h0, @b = @h1, @c = @h2, @d = @h3, @e = @h4, @f = @h5, @g = @h6, @h = @h7;
        WHILE @round < 64
        BEGIN
            IF @round >= 16
            BEGIN
                SET @x = CONVERT(bigint, SUBSTRING(@w, 4 * (@round - 15) + 1, 4));
                SET @y = CONVERT(bigint, SUBSTRING(@w, 4 * (@round - 2) + 1, 4));
                SET @s0 = ((@x / 128) | ((@x % 128) * 33554432))
                        ^ ((@x / 262144) | ((@x % 262144) * 16384)) ^ (@x / 8);
                SET @s1 = ((@y / 131072) | ((@y % 131072) * 32768))
                        ^ ((@y / 524288) | ((@y % 524288) * 8192)) ^ (@y / 1024);
                SET @word = (@s0 + @s1 + CONVERT(bigint, SUBSTRING(@w, 4 * (@round - 16) + 1, 4))
                          + CONVERT(bigint, SUBSTRING(@w, 4 * (@round - 7) + 1, 4))) % @mod;
                SET @w = @w + CONVERT(binary(4), @word);
            END
            ELSE SET @word = CONVERT(bigint, SUBSTRING(@w, 4 * @round + 1, 4));

            SET @s1 = ((@e / 64) | ((@e % 64) * 67108864))
                    ^ ((@e / 2048) | ((@e % 2048) * 2097152))
                    ^ ((@e / 33554432) | ((@e % 33554432) * 128));
            SET @t1 = (@h + @s1 + ((@e & @f) ^ ((@e ^ @mask) & @g))
                    + CONVERT(bigint, SUBSTRING(@constants, 4 * @round + 1, 4)) + @word) % @mod;
            SET @s0 = ((@a / 4) | ((@a % 4) * 1073741824))
                    ^ ((@a / 8192) | ((@a % 8192) * 524288))
                    ^ ((@a / 4194304) | ((@a % 4194304) * 1024));
            SET @t2 = (@s0 + ((@a & @b) ^ (@a & @c) ^ (@b & @c))) % @mod;
            SET @h = @g;
            SET @g = @f;
            SET @f = @e;
            SET @e = (@d + @t1) % @mod;
            SET @d = @c;
            SET @c = @b;
            SET @b = @a;
            SET @a = (@t1 + @t2) % @mod;
            SET @round = @round + 1;
        END;
        SELECT @h0 = (@h0 + @a) % @mod, @h1 = (@h1 + @b) % @mod,
               @h2 = (@h2 + @c) % @mod, @h3 = (@h3 + @d) % @mod,
               @h4 = (@h4 + @e) % @mod, @h5 = (@h5 + @f) % @mod,
               @h6 = (@h6 + @g) % @mod, @h7 = (@h7 + @h) % @mod;
        SET @offset = @offset + 64;
    END;
    SET @Hex = LOWER(CONVERT(char(64), CONVERT(binary(4), @h0) + CONVERT(binary(4), @h1)
               + CONVERT(binary(4), @h2) + CONVERT(binary(4), @h3) + CONVERT(binary(4), @h4)
               + CONVERT(binary(4), @h5) + CONVERT(binary(4), @h6) + CONVERT(binary(4), @h7), 2));
END;
GO
-- OPERATOR SETTINGS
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
DECLARE @ExpectedDatabase sysname = N'';
DECLARE @ConfigurationRevision bigint = NULL; -- NULL previews latest; apply reuses preview
DECLARE @VerifiedInMyData bit = 0;         -- Operator confirmed both original MARKs and routes

IF @@TRANCOUNT <> 0
BEGIN
    RAISERROR('Run this batch outside any existing transaction.', 16, 1);
    RETURN;
END;

IF DB_ID() <= 4 OR (@ExpectedDatabase <> N'' AND DB_NAME() <> @ExpectedDatabase)
BEGIN
    RAISERROR('Select the station database and check @ExpectedDatabase.', 16, 1);
    RETURN;
END;

IF OBJECT_ID(N'dbo.Invoice', N'U') IS NULL OR OBJECT_ID(N'dbo.InvoiceRelation', N'U') IS NULL
   OR OBJECT_ID(N'dbo.MyDataInvoice', N'U') IS NULL OR OBJECT_ID(N'dbo.FiscalDocumentLease', N'U') IS NULL
   OR OBJECT_ID(N'dbo.FiscalAttempt', N'U') IS NULL OR OBJECT_ID(N'dbo.FiscalAttemptRevision', N'U') IS NULL
BEGIN
    RAISERROR('The required ASFuelControl tables are missing.', 16, 1);
    RETURN;
END;

IF @Apply IS NULL OR (@Apply = 1 AND (NULLIF(@ExpectedDatabase, N'') IS NULL OR ISNULL(@VerifiedInMyData, 0) <> 1))
BEGIN
    RAISERROR('Fill in @ExpectedDatabase and verify the original route and both myDATA MARKs before applying.', 16, 1);
    RETURN;
END;

IF OBJECT_ID('tempdb..#LegacyCreditPreview') IS NULL
    CREATE TABLE #LegacyCreditPreview (DatabaseId int PRIMARY KEY, ConfigurationRevision bigint NOT NULL);
IF @Apply = 0
    DELETE FROM #LegacyCreditPreview WHERE DatabaseId = DB_ID();
ELSE IF @ConfigurationRevision IS NULL
BEGIN
    SELECT @ConfigurationRevision = ConfigurationRevision FROM #LegacyCreditPreview WHERE DatabaseId = DB_ID();
    IF @ConfigurationRevision IS NULL
    BEGIN
        RAISERROR('Preview in this SSMS window or specify the verified configuration revision.', 16, 1);
        RETURN;
    END;
END;

DECLARE @Targets TABLE (
    PairNo int PRIMARY KEY,
    ParentId uniqueidentifier NOT NULL UNIQUE,
    CreditId uniqueidentifier NOT NULL UNIQUE,
    Mark bigint NOT NULL UNIQUE,
    ExpectedSentDate date NOT NULL,
    LegacyId uniqueidentifier NULL,
    Uid nvarchar(100) NULL,
    SentAt datetime NULL,
    QrUrl nvarchar(500) NULL,
    RequestText nvarchar(max) NULL,
    RequestXml xml NULL,
    IssuerVat nvarchar(40) NULL,
    Branch int NULL,
    Series nvarchar(max) NULL,
    ArchivedAA nvarchar(max) NULL,
    ArchivedDate nvarchar(max) NULL,
    InvoiceType nvarchar(20) NULL,
    AA int NULL,
    IssueDate date NULL,
    Payload varbinary(max) NULL,
    Sha256 char(64) NULL,
    ExistingAttemptId uniqueidentifier NULL,
    NewAttemptId uniqueidentifier NULL,
    SnapshotJson nvarchar(max) NULL
);

INSERT @Targets (PairNo, ParentId, CreditId, Mark, ExpectedSentDate)
VALUES
    (1, 'b342f7b3-a679-417e-acc4-ed69f589e22c', 'aad8dda9-e791-44a2-a322-5ed722e1d15a', 400015676066310, '20261015'),
    (2, '4f944786-21c5-424f-8895-fb8e9c33eb15', '98481a23-c6bc-44a2-b744-771ff0a17b9c', 400015704175118, '20261017');

BEGIN TRY
    BEGIN TRANSACTION;

    IF @Apply = 1
    BEGIN
        -- Lock both credits before either parent, as the credit workflow does.
        DECLARE @Resource nvarchar(255), @LockResult int;
        DECLARE invoiceLocks CURSOR LOCAL FAST_FORWARD FOR
            SELECT N'ASFuelControl.FiscalDocument:1:' + LOWER(REPLACE(CONVERT(nvarchar(36), InvoiceId), N'-', N''))
            FROM (SELECT CreditId AS InvoiceId, 0 AS LockPriority FROM @Targets
                  UNION ALL SELECT ParentId, 1 FROM @Targets) AS d
            ORDER BY LockPriority, InvoiceId;
        OPEN invoiceLocks;
        FETCH NEXT FROM invoiceLocks INTO @Resource;
        WHILE @@FETCH_STATUS = 0
        BEGIN
            EXEC @LockResult = sys.sp_getapplock @Resource = @Resource,
                @LockMode = 'Exclusive', @LockOwner = 'Transaction', @LockTimeout = 5000;
            IF @LockResult < 0
                RAISERROR('An invoice is busy; no import was applied.', 16, 1);
            FETCH NEXT FROM invoiceLocks INTO @Resource;
        END;
        CLOSE invoiceLocks;
        DEALLOCATE invoiceLocks;
    END;

    IF EXISTS (
        SELECT 1 FROM @Targets AS t
        LEFT JOIN dbo.Invoice AS p WITH (UPDLOCK, HOLDLOCK) ON p.InvoiceId = t.ParentId
        LEFT JOIN dbo.Invoice AS c WITH (UPDLOCK, HOLDLOCK) ON c.InvoiceId = t.CreditId
        WHERE p.InvoiceId IS NULL OR c.InvoiceId IS NULL OR p.Number <= 0
    )
        RAISERROR('The two expected parents and credits were not found, or a parent has no invoice number.', 16, 1);

    IF EXISTS (
        SELECT 1 FROM @Targets AS t
        WHERE 1 <> (SELECT COUNT(*) FROM dbo.InvoiceRelation AS r WITH (UPDLOCK, HOLDLOCK)
                    WHERE r.ChildInvoiceId = t.CreditId AND r.RelationType IN (0, 1))
           OR NOT EXISTS (SELECT 1 FROM dbo.InvoiceRelation AS r WITH (UPDLOCK, HOLDLOCK)
                          WHERE r.ChildInvoiceId = t.CreditId AND r.ParentInvoiceId = t.ParentId
                            AND r.RelationType IN (0, 1))
    )
        RAISERROR('A credit lacks its expected single fiscal parent link.', 16, 1);

    IF EXISTS (
        SELECT 1 FROM @Targets AS t
        WHERE 1 <> (SELECT COUNT(*) FROM dbo.MyDataInvoice AS m WITH (UPDLOCK, HOLDLOCK) WHERE m.InvoiceId = t.ParentId)
           OR EXISTS (SELECT 1 FROM dbo.MyDataInvoice AS m WITH (UPDLOCK, HOLDLOCK)
                      WHERE m.Mark = t.Mark AND m.InvoiceId <> t.ParentId)
    )
        RAISERROR('A legacy record or MARK is missing or ambiguous.', 16, 1);

    UPDATE t SET LegacyId = m.MyDataInvoiceId, Uid = UPPER(LTRIM(RTRIM(m.Uid))),
        SentAt = m.DateTimeSent, QrUrl = m.QrCodeUrl, RequestText = CONVERT(nvarchar(max), m.Data)
    FROM @Targets AS t
    JOIN dbo.MyDataInvoice AS m WITH (UPDLOCK, HOLDLOCK) ON m.InvoiceId = t.ParentId AND m.Mark = t.Mark
    WHERE m.Status = 3 AND CONVERT(date, m.DateTimeSent) = t.ExpectedSentDate
      AND NULLIF(LTRIM(RTRIM(m.ProviderUrl)), N'') IS NULL
      AND ISNULL(m.CancelationMark, 0) = 0 AND ISNULL(m.CanceledByMark, 0) = 0;

    IF EXISTS (
        SELECT 1 FROM @Targets WHERE LegacyId IS NULL OR RequestText IS NULL
           OR ISNULL(LEN(Uid), 0) <> 40 OR Uid COLLATE Latin1_General_100_BIN2 LIKE N'%[^0-9A-F]%'
    )
        RAISERROR('A parent lacks the expected uncancelled direct-myDATA legacy record, UID, or archived request.', 16, 1);

    IF EXISTS (
        SELECT 1 FROM @Targets AS t
        JOIN dbo.FiscalAttempt AS a WITH (UPDLOCK, HOLDLOCK)
            ON a.DocumentKind = 1 AND a.DocumentId = t.ParentId AND a.Family = 'Cancellation'
        LEFT JOIN dbo.FiscalAttemptRevision AS r ON r.AttemptId = a.AttemptId AND r.Revision = a.CurrentRevision
        WHERE r.State IS NULL OR r.State NOT IN (N'Rejected', N'FailedBeforeDispatch')
    )
        RAISERROR('A parent has a recorded or unresolved cancellation. Reconcile it before importing.', 16, 1);

    -- Strip the XML declaration for parsing Unicode text. Preserve RequestText.
    UPDATE t SET RequestXml = CONVERT(xml,
        CASE WHEN LEFT(s.Body, 5) = N'<?xml' AND CHARINDEX(N'?>', s.Body) > 0
             THEN STUFF(s.Body, 1, CHARINDEX(N'?>', s.Body) + 1, N'') ELSE s.Body END)
    FROM @Targets AS t
    CROSS APPLY (VALUES (CASE WHEN LEFT(t.RequestText, 1) = NCHAR(65279)
                              THEN STUFF(t.RequestText, 1, 1, N'') ELSE t.RequestText END)) AS s(Body);

    ;WITH XMLNAMESPACES (DEFAULT 'http://www.aade.gr/myDATA/invoice/v1.0')
    UPDATE t SET IssuerVat = RequestXml.value('(/InvoicesDoc/invoice/issuer/vatNumber/text())[1]', 'nvarchar(40)'),
        Branch = CASE WHEN b.BranchText COLLATE Latin1_General_BIN2 NOT LIKE N'%[^0-9]%'
                        AND LEN(b.BranchText) BETWEEN 1 AND 10
                        AND (LEN(b.BranchText) < 10 OR b.BranchText COLLATE Latin1_General_BIN2 <= N'2147483647')
                      THEN CONVERT(int, b.BranchText) END,
        Series = CASE WHEN RequestXml.exist('/InvoicesDoc/invoice/invoiceHeader/series') = 1
                      THEN ISNULL(RequestXml.value('(/InvoicesDoc/invoice/invoiceHeader/series/text())[1]', 'nvarchar(max)'), N'') END,
        InvoiceType = RequestXml.value('(/InvoicesDoc/invoice/invoiceHeader/invoiceType/text())[1]', 'nvarchar(20)'),
        ArchivedAA = RequestXml.value('(/InvoicesDoc/invoice/invoiceHeader/aa/text())[1]', 'nvarchar(max)'),
        ArchivedDate = RequestXml.value('(/InvoicesDoc/invoice/invoiceHeader/issueDate/text())[1]', 'nvarchar(max)')
    FROM @Targets AS t
    CROSS APPLY (SELECT RequestXml.value('(/InvoicesDoc/invoice/issuer/branch/text())[1]', 'nvarchar(max)')) AS b(BranchText)
    WHERE RequestXml.value('count(/InvoicesDoc/invoice)', 'int') = 1;

    -- PrintAgent sets AA and issueDate from the invoice number and transaction date.
    -- InvoiceHeader.AsXml writes "0" for a null or empty series. Keep the archived
    -- spelling in the routing context and retain support for an explicit empty element.
    DECLARE @issues TABLE (PairNo int, FieldName nvarchar(40), ExpectedValue nvarchar(max), ArchivedValue nvarchar(max));
    ;WITH XMLNAMESPACES (DEFAULT 'http://www.aade.gr/myDATA/invoice/v1.0')
    INSERT @issues
    SELECT t.PairNo, N'XML document', N'One invoice in the direct-myDATA InvoicesDoc namespace',
           ISNULL(t.RequestXml.value('local-name((/*)[1])', 'nvarchar(200)'), N'') + N' | '
           + ISNULL(t.RequestXml.value('namespace-uri((/*)[1])', 'nvarchar(500)'), N'') + N' | invoice count = '
           + CONVERT(nvarchar(20), t.RequestXml.value('count(/InvoicesDoc/invoice)', 'int'))
    FROM @Targets AS t WHERE t.RequestXml.value('count(/InvoicesDoc/invoice)', 'int') <> 1;

    ;WITH XMLNAMESPACES (DEFAULT 'http://www.aade.gr/myDATA/invoice/v1.0')
    INSERT @issues
    SELECT t.PairNo, v.FieldName, v.ExpectedValue, v.ArchivedValue
    FROM @Targets AS t JOIN dbo.Invoice AS p ON p.InvoiceId = t.ParentId
    CROSS APPLY (SELECT CONVERT(nvarchar(20), p.Number), CONVERT(nvarchar(10), p.TransactionDate, 23),
                        CASE WHEN ISNULL(DATALENGTH(p.Series), 0) = 0 THEN N'0' ELSE p.Series END) AS e(AA, IssueDate, Series)
    CROSS APPLY (VALUES
       (N'Issuer VAT', N'9 digits', t.IssuerVat,
        CASE WHEN DATALENGTH(t.IssuerVat) = 18 AND t.IssuerVat COLLATE Latin1_General_BIN2 NOT LIKE N'%[^0-9]%' THEN 1 END),
       (N'Issuer branch', N'Nonnegative integer', t.RequestXml.value('(/InvoicesDoc/invoice/issuer/branch/text())[1]', 'nvarchar(max)'),
        CASE WHEN t.Branch IS NOT NULL THEN 1 END),
       (N'Invoice type', N'Nonempty invoice type', t.InvoiceType, CASE WHEN NULLIF(t.InvoiceType, N'') IS NOT NULL THEN 1 END),
       (N'Invoice number', e.AA, t.ArchivedAA, CASE WHEN t.ArchivedAA COLLATE Latin1_General_BIN2 = e.AA THEN 1 END),
       (N'Issue date', e.IssueDate, t.ArchivedDate, CASE WHEN t.ArchivedDate COLLATE Latin1_General_BIN2 = e.IssueDate THEN 1 END),
       (N'Series', e.Series, t.Series,
        CASE WHEN (t.Series COLLATE Latin1_General_BIN2 = e.Series AND DATALENGTH(t.Series) = DATALENGTH(CONVERT(nvarchar(max), e.Series)))
               OR (DATALENGTH(t.Series) = 0 AND ISNULL(DATALENGTH(p.Series), 0) = 0) THEN 1 END)
    ) AS v(FieldName, ExpectedValue, ArchivedValue, Matches)
    WHERE v.Matches IS NULL AND NOT EXISTS (SELECT 1 FROM @issues AS i WHERE i.PairNo = t.PairNo AND i.FieldName = N'XML document');

    UPDATE t SET AA = p.Number, IssueDate = CONVERT(date, p.TransactionDate)
    FROM @Targets AS t JOIN dbo.Invoice AS p ON p.InvoiceId = t.ParentId
    WHERE NOT EXISTS (SELECT 1 FROM @issues AS i WHERE i.PairNo = t.PairNo);

    DECLARE @config nvarchar(max), @route nvarchar(max), @resolvedRevision bigint, @configUtc datetime2(3);
    DECLARE @fields TABLE (Name nvarchar(50) COLLATE Latin1_General_BIN2, Kind nchar(1), Value nvarchar(max));
    IF OBJECT_ID(N'dbo.FiscalConfiguration', N'U') IS NOT NULL
    BEGIN
        SELECT TOP (1) @config = ConfigurationJson, @resolvedRevision = Revision, @configUtc = CreatedUtc
        FROM dbo.FiscalConfiguration WITH (HOLDLOCK)
        WHERE @ConfigurationRevision IS NULL OR Revision = @ConfigurationRevision
        ORDER BY Revision DESC;
    END;
    IF @config IS NOT NULL
    BEGIN
        INSERT @fields EXEC #LegacyRouteFields @config, 1;
        SELECT @route = Value FROM @fields WHERE Name = N'DirectMyData' AND Kind = N'{';
        DELETE FROM @fields;
        IF @route IS NOT NULL INSERT @fields EXEC #LegacyRouteFields @route, 0;
    END;

    DECLARE @TestMode bit, @OriginalAccount nvarchar(200), @CredentialProfile nvarchar(200);
    DECLARE @provider nvarchar(max), @routeVat nvarchar(max), @routeBranch nvarchar(max), @savedUrl nvarchar(max);
    SELECT @TestMode = CASE Value COLLATE Latin1_General_BIN2 WHEN N'true' THEN 1 WHEN N'false' THEN 0 END
      FROM @fields WHERE Name = N'TestMode' AND Kind IN (N't', N'f');
    SELECT @OriginalAccount = Value FROM @fields WHERE Name = N'Account' AND Kind = N'"' AND DATALENGTH(Value) <= 400;
    SELECT @CredentialProfile = Value FROM @fields WHERE Name = N'CredentialProfile' AND Kind = N'"' AND DATALENGTH(Value) <= 400;
    SELECT @provider = Value FROM @fields WHERE Name = N'ProviderKey' AND Kind = N'"';
    SELECT @routeVat = Value FROM @fields WHERE Name = N'IssuerVat' AND Kind = N'"';
    SELECT @routeBranch = Value FROM @fields WHERE Name = N'IssuerBranch' AND Kind BETWEEN N'0' AND N'9';
    SELECT @savedUrl = Value FROM @fields WHERE Name = N'MyDataBaseUrl' AND Kind = N'"';
    DECLARE @BaseUrl nvarchar(150) = CASE @TestMode WHEN 1 THEN N'https://mydataapidev.aade.gr/'
                                                   WHEN 0 THEN N'https://mydatapi.aade.gr/myDATA/' END;
    DECLARE @routeIssue nvarchar(200);
    SET @routeIssue = CASE
        WHEN @resolvedRevision IS NULL THEN N'No matching saved configuration revision.'
        WHEN @route IS NULL THEN N'This configuration has no DirectMyData route.'
        WHEN ISNULL(@provider, N'') COLLATE Latin1_General_BIN2 <> N'myDATA' OR @TestMode IS NULL
          OR NULLIF(LTRIM(RTRIM(@OriginalAccount)), N'') IS NULL OR NULLIF(LTRIM(RTRIM(@CredentialProfile)), N'') IS NULL
            THEN N'The direct myDATA route has missing or invalid settings.'
        WHEN ISNULL(@savedUrl, N'') COLLATE Latin1_General_BIN2 <> @BaseUrl
            THEN N'The saved endpoint differs from the standard endpoint used by this import.'
        WHEN EXISTS (SELECT 1 FROM @Targets WHERE ISNULL(@routeVat, N'') <> IssuerVat
                         OR ISNULL(@routeBranch, N'') <> CONVERT(nvarchar(20), Branch))
            THEN N'The configured issuer or branch differs from an original invoice.'
    END;
    IF EXISTS (SELECT 1 FROM @issues)
    BEGIN
        SELECT t.PairNo, t.ParentId, t.Mark, i.FieldName, i.ExpectedValue, i.ArchivedValue,
               p.Series AS StoredSeries, t.Series AS ArchivedSeries, @resolvedRevision AS ConfigurationRevision,
               @TestMode AS TestMode, @OriginalAccount AS OriginalAccount, @CredentialProfile AS CredentialProfile,
               CASE WHEN i.PairNo IS NULL THEN N'Identity matched' ELSE N'Identity mismatch' END AS Result
        FROM @Targets AS t JOIN dbo.Invoice AS p ON p.InvoiceId = t.ParentId
        LEFT JOIN @issues AS i ON i.PairNo = t.PairNo ORDER BY t.PairNo, i.FieldName;
        IF @Apply = 1 RAISERROR('Invoice identity mismatch. See FieldName, ExpectedValue and ArchivedValue in Results.', 16, 1);
        ROLLBACK TRANSACTION;
        RETURN;
    END;
    DECLARE @CanApply bit = CASE WHEN @routeIssue IS NULL AND NULLIF(@ExpectedDatabase, N'') IS NOT NULL
                                      AND @VerifiedInMyData = 1 THEN 1 ELSE 0 END;
    IF @Apply = 1 AND @routeIssue IS NOT NULL RAISERROR('%s', 16, 1, @routeIssue);
    DECLARE @Scope nvarchar(400) = @BaseUrl + N'|' + @OriginalAccount;

    DECLARE @pair int = 1, @request nvarchar(max), @bytes varbinary(max), @hash char(64);
    WHILE @pair <= 2
    BEGIN
        SELECT @request = RequestText FROM @Targets WHERE PairNo = @pair;
        EXEC #LegacyUtf8 @request, @bytes OUTPUT;
        EXEC #LegacySha256 @bytes, @hash OUTPUT;
        UPDATE @Targets SET Payload = @bytes, Sha256 = @hash WHERE PairNo = @pair;
        SET @pair = @pair + 1;
    END;

    UPDATE t SET ExistingAttemptId = a.AttemptId
    FROM @Targets AS t
    CROSS APPLY (
        SELECT TOP (1) fa.AttemptId, fa.CurrentRevision, fa.BlocksNewAttempt, fa.RequestSha256, fa.RequestPayload, fa.Scope
        FROM dbo.FiscalAttempt AS fa WITH (UPDLOCK, HOLDLOCK)
        WHERE fa.DocumentKind = 1 AND fa.DocumentId = t.ParentId AND fa.Family = 'Submission'
        ORDER BY fa.AttemptSequence DESC
    ) AS a
    JOIN dbo.FiscalAttemptRevision AS r ON r.AttemptId = a.AttemptId AND r.Revision = a.CurrentRevision
    WHERE r.State = N'Accepted' AND a.BlocksNewAttempt = 1
      AND a.RequestSha256 = t.Sha256 AND a.RequestPayload = t.Payload
      AND (@CanApply = 0 OR a.Scope COLLATE Latin1_General_BIN2 = N'myDATA|' + @Scope)
      AND CHARINDEX(N'"LegacyMyDataInvoiceId":"' + LOWER(CONVERT(nvarchar(36), t.LegacyId)) + N'"', r.SnapshotJson COLLATE Latin1_General_BIN2) > 0
      AND CHARINDEX(N'"ReconciliationMark":"' + CONVERT(nvarchar(20), t.Mark) + N'"', r.SnapshotJson COLLATE Latin1_General_BIN2) > 0;

    IF EXISTS (
        SELECT 1 FROM @Targets AS t JOIN dbo.FiscalAttempt AS a WITH (UPDLOCK, HOLDLOCK)
            ON a.DocumentKind = 1 AND a.DocumentId = t.ParentId AND a.Family = 'Submission'
        WHERE t.ExistingAttemptId IS NULL
    )
        RAISERROR('A parent already has different submission history. Reconcile through its existing attempt.', 16, 1);

    IF EXISTS (
        SELECT 1 FROM @Targets AS t WHERE t.ExistingAttemptId IS NULL
          AND (EXISTS (SELECT 1 FROM dbo.FiscalAttempt AS a WITH (UPDLOCK, HOLDLOCK)
                       WHERE a.DocumentKind = 1 AND a.DocumentId = t.CreditId AND a.Family IN ('Submission', 'Cancellation'))
            OR EXISTS (SELECT 1 FROM dbo.MyDataInvoice AS m WITH (UPDLOCK, HOLDLOCK) WHERE m.InvoiceId = t.CreditId))
    )
        RAISERROR('A credit already has submission or cancellation history. Review that history first.', 16, 1);


    SELECT DB_NAME() AS DatabaseName, PairNo, ParentId, CreditId, Mark, Uid, IssuerVat, Branch,
           Series, AA AS InvoiceNumber, IssueDate, InvoiceType, SentAt, Sha256 AS RequestSha256,
           @resolvedRevision AS ConfigurationRevision, @configUtc AS ConfigurationCreatedUtc,
           @TestMode AS TestMode, @OriginalAccount AS OriginalAccount, @CredentialProfile AS CredentialProfile,
           CASE WHEN @routeIssue IS NOT NULL THEN @routeIssue WHEN ExistingAttemptId IS NOT NULL THEN N'Already imported'
                WHEN @CanApply = 1 THEN N'Ready' ELSE N'Awaiting database name and myDATA verification' END AS Result
    FROM @Targets ORDER BY PairNo;

    IF @Apply = 0
    BEGIN
        ROLLBACK TRANSACTION;
        IF @routeIssue IS NULL INSERT #LegacyCreditPreview VALUES (DB_ID(), @resolvedRevision);
        RETURN;
    END;

    DECLARE @NowUtc datetime2(7) = SYSUTCDATETIME();

    UPDATE @Targets SET NewAttemptId = NEWID() WHERE ExistingAttemptId IS NULL;

    UPDATE d SET FencingToken = FencingToken + 1
    FROM dbo.FiscalDocumentLease AS d WITH (UPDLOCK, HOLDLOCK)
    JOIN @Targets AS t ON d.DocumentKind = 1 AND d.DocumentId = t.ParentId
    WHERE t.NewAttemptId IS NOT NULL;

    INSERT dbo.FiscalDocumentLease (DocumentKind, DocumentId, FencingToken)
    SELECT 1, t.ParentId, 1 FROM @Targets AS t WHERE t.NewAttemptId IS NOT NULL
      AND NOT EXISTS (SELECT 1 FROM dbo.FiscalDocumentLease AS d WITH (UPDLOCK, HOLDLOCK)
                      WHERE d.DocumentKind = 1 AND d.DocumentId = t.ParentId);

    INSERT dbo.FiscalAttempt (AttemptId, DocumentKind, DocumentId, Family, Operation, Scope, PayloadFormat,
                              RequestPayload, RequestSha256, CreatedUtc, CurrentRevision, BlocksNewAttempt, OriginalAttemptId)
    SELECT NewAttemptId, 1, ParentId, 'Submission', 'Issue', N'myDATA|' + @Scope, N'xml; charset=utf-8',
           Payload, Sha256, @NowUtc, 0, 1, NULL
    FROM @Targets WHERE NewAttemptId IS NOT NULL;

    DECLARE @qProfile nvarchar(max) = @CredentialProfile, @qAccount nvarchar(max) = @OriginalAccount,
            @qScope nvarchar(max) = @Scope, @qLogin nvarchar(max) = ORIGINAL_LOGIN();
    EXEC #LegacyJsonString @qProfile OUTPUT;
    EXEC #LegacyJsonString @qAccount OUTPUT;
    EXEC #LegacyJsonString @qScope OUTPUT;
    EXEC #LegacyJsonString @qLogin OUTPUT;

    DECLARE @qSeries nvarchar(max), @qType nvarchar(max), @qRequest nvarchar(max), @qResponse nvarchar(max),
            @qContext nvarchar(max), @revision nvarchar(max), @responseXml xml;
    DECLARE @utcText nvarchar(34) = CONVERT(nvarchar(33), @NowUtc, 126) + N'Z';
    SET @pair = 1;
    WHILE @pair <= 2
    BEGIN
        IF EXISTS (SELECT 1 FROM @Targets WHERE PairNo = @pair AND NewAttemptId IS NOT NULL)
        BEGIN
            SELECT @qSeries = Series, @qType = InvoiceType, @qRequest = RequestText,
                   @responseXml = (SELECT N'LegacyMyDataInvoice' AS [@evidenceSource], N'Success' AS statusCode,
                        t.Mark AS invoiceMark, t.Uid AS invoiceUid, t.QrUrl AS qrUrl
                        FOR XML PATH('response'), ROOT('ResponseDoc'), TYPE)
            FROM @Targets AS t WHERE PairNo = @pair;
            SET @qResponse = CONVERT(nvarchar(max), @responseXml);
            EXEC #LegacyJsonString @qSeries OUTPUT;
            EXEC #LegacyJsonString @qType OUTPUT;
            EXEC #LegacyJsonString @qRequest OUTPUT;
            EXEC #LegacyJsonString @qResponse OUTPUT;

            SELECT @qContext = N'{"Version":1,"Route":{"ProviderKey":"myDATA","TestMode":'
                + CASE @TestMode WHEN 1 THEN N'true' ELSE N'false' END
                + N',"IssuerVat":"' + IssuerVat + N'","IssuerBranch":' + CONVERT(nvarchar(20), Branch)
                + N',"CredentialProfile":' + @qProfile + N',"Account":' + @qAccount
                + N',"MyDataBaseUrl":"' + @BaseUrl + N'"},"Identity":{"Series":' + @qSeries
                + N',"AA":"' + CONVERT(nvarchar(30), AA) + N'","IssueDate":"' + CONVERT(nvarchar(10), IssueDate, 23)
                + N'","InvoiceType":' + @qType + N'}}'
            FROM @Targets WHERE PairNo = @pair;
            EXEC #LegacyJsonString @qContext OUTPUT;

            SELECT @revision = N'{"RoutingContext":' + @qContext
                + N',"AttemptId":"' + LOWER(CONVERT(nvarchar(36), NewAttemptId))
                + N'","InvoiceId":"' + LOWER(CONVERT(nvarchar(36), ParentId)) + N'","Scope":' + @qScope
                + N',"RequestXml":' + @qRequest + N',"ResponseXml":' + @qResponse
                + N',"ReconciliationUid":"' + Uid + N'","ReconciliationMark":"' + CONVERT(nvarchar(20), Mark)
                + N'","State":"Accepted","StartedUtc":"' + @utcText + N'","CompletedUtc":"' + @utcText
                + N'","LegacyAcceptanceImport":{"LegacyMyDataInvoiceId":"' + LOWER(CONVERT(nvarchar(36), LegacyId))
                + N'","ImportedBy":' + @qLogin + N',"ImportedAtUtc":"' + @utcText
                + N'","LegacySentAtLocal":"' + CONVERT(nvarchar(23), SentAt, 126)
                + N'","ConfigurationRevision":' + CONVERT(nvarchar(20), @resolvedRevision)
                + N',"Source":"dbo.MyDataInvoice","LegacyStatus":3,"OperatorVerifiedInMyData":true,"LiveAADELookup":false}}'
            FROM @Targets WHERE PairNo = @pair;
            UPDATE @Targets SET SnapshotJson = @revision WHERE PairNo = @pair;
        END;
        SET @pair = @pair + 1;
    END;

    INSERT dbo.FiscalAttemptRevision (AttemptId, Revision, State, RecordedUtc, SnapshotJson, FencingToken)
    SELECT t.NewAttemptId, 0, N'Accepted', @NowUtc, t.SnapshotJson, d.FencingToken
    FROM @Targets AS t JOIN dbo.FiscalDocumentLease AS d ON d.DocumentKind = 1 AND d.DocumentId = t.ParentId
    WHERE t.NewAttemptId IS NOT NULL;

    COMMIT TRANSACTION;
    SELECT PairNo, ParentId, CreditId, Mark, COALESCE(NewAttemptId, ExistingAttemptId) AS AttemptId,
           CASE WHEN NewAttemptId IS NULL THEN N'Already imported' ELSE N'Imported' END AS Result
    FROM @Targets ORDER BY PairNo;
END TRY
BEGIN CATCH
    IF XACT_STATE() <> 0 ROLLBACK TRANSACTION;
    DECLARE @Error nvarchar(2048) = ERROR_MESSAGE();
    RAISERROR('%s', 16, 1, @Error);
    RETURN;
END CATCH;
