/*
    Read-only legacy route inventory for the 56 ΑΠΛ.Θ series Β invoices.
    SQL Server 2008 R2 or later. Run the entire batch in SSMS after setting
    @ExpectedDatabase. All temporary tables are local to the session.

    The legacy PrintAgent stored AADE InvoicesDoc XML for direct myDATA and
    serialized InvoiceModel XML for provider sends. Only accepted legacy rows
    (status 3, positive MARK and UID) drive the summary. A provider URL alone
    is a lead. The direct sender could leave an older ProviderUrl unchanged,
    so a direct root with a nonempty ProviderUrl is reported as a conflict.
    URL output is limited to the host (and any port); it omits paths and tokens.
    This checks local historical evidence, not the current provider status.
*/
SET NOCOUNT ON;
DECLARE @ExpectedDatabase sysname = N'';

IF DB_ID() <= 4 OR @ExpectedDatabase = N'' OR DB_NAME() <> @ExpectedDatabase
BEGIN
    RAISERROR('Select the station database and set @ExpectedDatabase.', 16, 1);
    RETURN;
END;

IF OBJECT_ID(N'dbo.Invoice', N'U') IS NULL OR OBJECT_ID(N'dbo.InvoiceType', N'U') IS NULL
   OR OBJECT_ID(N'dbo.MyDataInvoice', N'U') IS NULL
BEGIN
    RAISERROR('The selected database does not contain the required ASFuelControl tables.', 16, 1);
    RETURN;
END;

DECLARE @Expected TABLE (Number int PRIMARY KEY, InvoiceId uniqueidentifier UNIQUE, IssueDate date);
INSERT @Expected (Number, InvoiceId, IssueDate)
VALUES
    (1, '458F2ACC-7CF8-4A90-908A-0F3C105476F6', '20261015'),
    (2, '796455A9-7D76-47B9-B612-A27B6CD0099A', '20261015'),
    (3, '5A6EF82A-3A6D-45B2-8663-7F3ACC8AA9DC', '20261015'),
    (4, '96805F4E-887F-4A0B-9C3B-3398DCFC4934', '20261016'),
    (5, 'E490C497-C0CF-44C2-A014-A89191B5181E', '20261016'),
    (6, '6A13EDC3-7905-4799-ACB6-987F4FC90C7A', '20261016'),
    (7, '5856DE9A-8324-4056-9B91-55DB807DE40B', '20261016'),
    (8, '9C966AD1-5B8B-4EEA-9332-5AE69241114D', '20261016'),
    (9, '06369365-B24C-4E25-A18C-F2D39A83CC3D', '20261016'),
    (10, '6C456097-7B8E-4328-8FAB-D931B6973C6E', '20261016'),
    (11, 'D3C66268-EAF1-4CE8-9622-E6998DEE9801', '20261016'),
    (12, '76CE12F9-43E0-448E-9FA2-068B2D8A1859', '20261016'),
    (13, 'D879AA03-A3EC-40D9-B17A-2C52740B69EE', '20261016'),
    (14, '744EEBDF-746B-4E8E-9834-729E20522032', '20261017'),
    (15, '5A2FB41D-F73F-49F5-9484-FA464B7F7A39', '20261018'),
    (16, 'A53791F5-11E8-479A-AE46-9E93D15989A7', '20261019'),
    (17, '9A2A4DED-054C-4AA9-8A69-E30F099D24FD', '20261019'),
    (18, '207C3915-D6A7-4E50-A68F-5996C5F69806', '20261019'),
    (19, 'D8C2A531-20F7-418F-963B-2B485B3DD7BB', '20261019'),
    (20, '047DE18E-E438-441F-B72B-5A3A3A863255', '20261019'),
    (21, 'A6996292-5802-4FB0-96BF-289A5E769CC4', '20261019'),
    (22, '712D9DC4-C63F-403D-BD64-C822D2F03757', '20261019'),
    (23, '865462AE-916B-48A8-BBBA-3F96AB4EB13C', '20261020'),
    (24, '6FEC724B-986F-4595-871F-B73F02C95789', '20261020'),
    (25, 'A30AD5CC-7B0F-44D6-A2FA-9ED590F680A0', '20261020'),
    (26, '6D680CBE-561C-4C26-A530-2B35D196D922', '20261021'),
    (27, '5175972F-BDBB-44D6-9160-7200CC202757', '20261022'),
    (28, 'F7760112-920A-4EE8-ABDF-36B00CD69748', '20261022'),
    (29, '59D61DCE-583D-4328-B0BD-1455C085C6CD', '20261023'),
    (30, '30EE6480-E016-4793-860B-5EA419D0B087', '20261023'),
    (31, '8AF486C4-D652-46D1-98FF-035C2BE0F8F8', '20261023'),
    (32, '8D97533B-9907-4F11-8C7E-C24887470C6D', '20261024'),
    (33, '52761819-2BC1-4ABE-84AC-8852BCA26C2B', '20261024'),
    (34, '9486A08D-DAEC-478D-9391-F555640097C1', '20261024'),
    (35, '3D4DC1AB-9943-4E9A-AD43-D6BF0755AEEF', '20261024'),
    (36, 'DFDD8436-1A38-4888-ACC7-89CD5276160B', '20261024'),
    (37, '534D9BFB-8936-451C-AF37-4A9EE5F6CA65', '20261024'),
    (38, '5D5E0904-1801-42F2-91A1-C8085525864F', '20261024'),
    (39, 'FEAA4C9C-5B47-4423-9DC9-0CCBB6BC03D2', '20261024'),
    (40, '4A019353-8DB8-49F3-BC24-CA090D55F32F', '20261024'),
    (41, '158F06E5-5DEE-4500-A786-E7F3F3D08599', '20261024'),
    (42, '0F380F2B-EC5F-4FC3-B7C5-C0E60E399D95', '20261024'),
    (43, '54DF6A29-570A-4DF1-96AE-0754D2A9D40D', '20261025'),
    (44, '7D4617A4-6DB3-4468-80AE-B3E30B2941D9', '20261025'),
    (45, '18590473-8078-4A4C-8B1B-34E23298CB3D', '20261027'),
    (46, '443C8EAA-B99E-4B65-9585-664FCD1CD4EE', '20261027'),
    (47, '76053C0E-EF52-4E44-9967-583D593318E9', '20261027'),
    (48, '71833DBE-76FA-4A43-859F-8FF540102B90', '20261029'),
    (49, '90DF7FB3-33DD-4F0E-8083-7C41A27C8A20', '20261029'),
    (50, '6D72C61B-5B01-476D-82E0-E639EA278277', '20261029'),
    (51, 'E852425F-888E-469B-AE9B-8E43CAA9193E', '20261030'),
    (52, 'C4B7820F-CC3F-44C5-A7CB-8C656DFC0344', '20261030'),
    (53, '50A0CA60-CB8E-4866-A976-CCD493851AF2', '20261030'),
    (54, '574E71C4-1CF1-43C7-A141-D52529F40A05', '20261030'),
    (55, 'FED0D98C-E151-47B4-8343-B240064F7F59', '20261031'),
    (56, 'AB0B679E-ABEB-45A2-9873-C3CD7EE9FE18', '20261031');

CREATE TABLE #HeatingRouteTargets
(
    Number int NOT NULL PRIMARY KEY,
    InvoiceId uniqueidentifier NOT NULL UNIQUE,
    IssueDate date NOT NULL,
    MatchStatus varchar(24) NOT NULL
);

INSERT #HeatingRouteTargets (Number, InvoiceId, IssueDate, MatchStatus)
SELECT e.Number, e.InvoiceId, e.IssueDate,
       CASE WHEN i.InvoiceId IS NULL THEN 'Invoice ID not found'
            WHEN i.Number = e.Number AND CONVERT(date, i.TransactionDate) = e.IssueDate
                 AND i.Series COLLATE Latin1_General_100_BIN2 = N'Β'
                 AND t.Abbreviation IN (N'ΑΠΛ.Θ', N'ΑΠΛ.Θ.') THEN 'Matched'
            ELSE 'Invoice identity differs' END
FROM @Expected AS e
LEFT JOIN dbo.Invoice AS i ON i.InvoiceId = e.InvoiceId
LEFT JOIN dbo.InvoiceType AS t ON t.InvoiceTypeId = i.InvoiceTypeId;

CREATE TABLE #HeatingRouteRows
(
    RowId int IDENTITY(1,1) PRIMARY KEY,
    InvoiceId uniqueidentifier NOT NULL,
    SourceName varchar(24) NOT NULL,
    LegacyRowId uniqueidentifier NOT NULL,
    SentAt datetime NULL,
    LegacyStatus int NULL,
    Mark bigint NULL,
    HasUid bit NOT NULL,
    HasCancellation bit NOT NULL,
    Payload nvarchar(max) NULL,
    HasProviderUrl bit NULL,
    ProviderUrlHost nvarchar(300) NULL,
    XmlRoot nvarchar(128) NULL,
    XmlNamespace nvarchar(400) NULL,
    XmlStatus varchar(28) NULL
);

-- When ProviderUrl is absent on older schemas, report it as unavailable.
-- That is distinct from a recorded blank URL.
DECLARE @CurrentHasUrl bit = CASE WHEN COL_LENGTH(N'dbo.MyDataInvoice', N'ProviderUrl') IS NULL THEN 0 ELSE 1 END;
DECLARE @HistoryAvailable bit = CASE WHEN OBJECT_ID(N'dbo.MyDataInvoiceHistory', N'U') IS NULL THEN 0 ELSE 1 END;
DECLARE @Sources TABLE (SourceName varchar(24), TableName sysname, HasUrl bit);
INSERT @Sources (SourceName, TableName, HasUrl)
VALUES ('MyDataInvoice', 'MyDataInvoice', @CurrentHasUrl);
IF @HistoryAvailable = 1
    INSERT @Sources (SourceName, TableName, HasUrl)
    VALUES ('MyDataInvoiceHistory', 'MyDataInvoiceHistory',
        CASE WHEN COL_LENGTH(N'dbo.MyDataInvoiceHistory', N'ProviderUrl') IS NULL THEN 0 ELSE 1 END);

DECLARE @SourceName varchar(24), @TableName sysname, @HasUrl bit, @UrlSql nvarchar(200), @ReadSql nvarchar(max);
DECLARE sources CURSOR LOCAL FAST_FORWARD FOR SELECT SourceName, TableName, HasUrl FROM @Sources;
OPEN sources;
FETCH NEXT FROM sources INTO @SourceName, @TableName, @HasUrl;
WHILE @@FETCH_STATUS = 0
BEGIN
    SET @UrlSql = CASE WHEN @HasUrl = 1 THEN N'CONVERT(nvarchar(max), m.ProviderUrl)' ELSE N'NULL' END;
    SET @ReadSql = N'
        INSERT #HeatingRouteRows (InvoiceId, SourceName, LegacyRowId, SentAt, LegacyStatus, Mark, HasUid,
            HasCancellation, Payload, HasProviderUrl, ProviderUrlHost)
        SELECT m.InvoiceId, @source, m.MyDataInvoiceId, m.DateTimeSent, m.Status, m.Mark,
            CASE WHEN NULLIF(LTRIM(RTRIM(m.Uid)), N'''') IS NULL THEN 0 ELSE 1 END,
            CASE WHEN m.CancelationMark > 0 OR m.CanceledByMark > 0 THEN 1 ELSE 0 END,
            CONVERT(nvarchar(max), m.Data),
            CASE WHEN @hasUrl = 0 THEN NULL WHEN url.Value IS NULL THEN 0 ELSE 1 END,
            CASE WHEN LEN(host.Value) BETWEEN 1 AND 300
                       AND host.Value COLLATE Latin1_General_100_BIN2 NOT LIKE N''%[^A-Za-z0-9.:-]%''
                       AND CHARINDEX(N''@'', host.Value) = 0 THEN LOWER(host.Value) END
        FROM #HeatingRouteTargets AS t
        JOIN dbo.' + QUOTENAME(@TableName) + N' AS m ON m.InvoiceId = t.InvoiceId
        CROSS APPLY (VALUES (NULLIF(LTRIM(RTRIM(' + @UrlSql + N')), N''''))) AS url(Value)
        CROSS APPLY (VALUES (CASE WHEN url.Value LIKE N''https://%'' THEN SUBSTRING(url.Value, 9, 4000)
                                  WHEN url.Value LIKE N''http://%'' THEN SUBSTRING(url.Value, 8, 4000) END)) AS authority(Value)
        CROSS APPLY (VALUES (LEFT(authority.Value, PATINDEX(N''%[/?#\]%'', ISNULL(authority.Value, N'''') + N''/'') - 1))) AS host(Value)
        WHERE t.MatchStatus = ''Matched'';';
    EXEC sys.sp_executesql @ReadSql, N'@source varchar(24), @hasUrl bit', @SourceName, @HasUrl;
    FETCH NEXT FROM sources INTO @SourceName, @TableName, @HasUrl;
END;
CLOSE sources;
DEALLOCATE sources;

-- Parse each body independently. Malformed legacy XML must not abort the 56-row report.
-- Removing the declaration avoids encoding conflicts when the archived text is Unicode.
DECLARE @RowId int, @Payload nvarchar(max), @Xml xml, @Root nvarchar(128), @Namespace nvarchar(400);
DECLARE @Status varchar(28), @FirstContent int, @DeclarationEnd int;
DECLARE @NonWhitespace nvarchar(20) = N'%[^ ' + NCHAR(9) + NCHAR(10) + NCHAR(13) + NCHAR(65279) + N']%';
DECLARE xmlRows CURSOR LOCAL FAST_FORWARD FOR SELECT RowId, Payload FROM #HeatingRouteRows;
OPEN xmlRows;
FETCH NEXT FROM xmlRows INTO @RowId, @Payload;
WHILE @@FETCH_STATUS = 0
BEGIN
    SELECT @Xml = NULL, @Root = NULL, @Namespace = NULL, @Status = 'Missing XML',
           @FirstContent = PATINDEX(@NonWhitespace, ISNULL(@Payload, N'') COLLATE Latin1_General_100_BIN2);

    IF @FirstContent > 0
    BEGIN
        SET @Payload = SUBSTRING(@Payload, @FirstContent, LEN(@Payload));
        IF LEFT(@Payload, 5) = N'<?xml' AND SUBSTRING(@Payload, 6, 1) IN (N' ', NCHAR(9), NCHAR(10), NCHAR(13))
        BEGIN
            SET @DeclarationEnd = CHARINDEX(N'?>', @Payload);
            IF @DeclarationEnd > 0 SET @Payload = STUFF(@Payload, 1, @DeclarationEnd + 1, N'');
        END;

        BEGIN TRY
            SET @Xml = CONVERT(xml, @Payload);
            IF @Xml.value('count(/*)', 'int') = 1
            BEGIN
                SELECT @Root = @Xml.value('local-name((/*)[1])', 'nvarchar(128)'),
                       @Namespace = @Xml.value('namespace-uri((/*)[1])', 'nvarchar(400)'),
                       @Status = 'Parsed';
            END
            ELSE SET @Status = 'No single XML root';
        END TRY
        BEGIN CATCH
            SET @Status = 'Invalid XML';
        END CATCH;
    END;

    UPDATE #HeatingRouteRows
    SET XmlRoot = @Root, XmlNamespace = @Namespace, XmlStatus = @Status
    WHERE RowId = @RowId;
    FETCH NEXT FROM xmlRows INTO @RowId, @Payload;
END;
CLOSE xmlRows;
DEALLOCATE xmlRows;

CREATE TABLE #HeatingRouteFindings
(
    RowId int NOT NULL PRIMARY KEY,
    IsAcceptedLegacyRow bit NOT NULL,
    RouteClue varchar(32) NOT NULL
);

INSERT #HeatingRouteFindings (RowId, IsAcceptedLegacyRow, RouteClue)
SELECT r.RowId,
       CASE WHEN r.LegacyStatus = 3 AND r.Mark > 0 AND r.HasUid = 1 THEN 1 ELSE 0 END,
       CASE WHEN r.XmlRoot COLLATE Latin1_General_100_BIN2 = N'InvoicesDoc'
                 AND r.XmlNamespace COLLATE Latin1_General_100_BIN2 = N'http://www.aade.gr/myDATA/invoice/v1.0'
                 AND r.HasProviderUrl = 1 THEN 'Direct root with provider URL'
            WHEN r.XmlRoot COLLATE Latin1_General_100_BIN2 = N'InvoicesDoc'
                 AND r.XmlNamespace COLLATE Latin1_General_100_BIN2 = N'http://www.aade.gr/myDATA/invoice/v1.0' THEN 'Direct myDATA'
            WHEN r.XmlRoot COLLATE Latin1_General_100_BIN2 = N'InvoiceModel'
                 AND r.XmlNamespace = N'' THEN 'Via provider'
            WHEN r.HasProviderUrl = 1 THEN 'Provider URL only'
            ELSE 'Unknown' END
FROM #HeatingRouteRows AS r;

-- 1. One summary row per original. Compare all accepted legacy rows, not just the latest.
WITH Evidence AS
(
    SELECT r.InvoiceId,
           COUNT(*) AS LegacyRows,
           SUM(CASE WHEN f.IsAcceptedLegacyRow = 1 THEN 1 ELSE 0 END) AS AcceptedRows,
           COUNT(DISTINCT CASE WHEN f.IsAcceptedLegacyRow = 1 THEN r.Mark END) AS AcceptedMarkCount,
           MAX(CASE WHEN f.IsAcceptedLegacyRow = 1 THEN r.Mark END) AS AcceptedMark,
           MAX(CASE WHEN f.IsAcceptedLegacyRow = 1 AND f.RouteClue = 'Direct myDATA' THEN 1 ELSE 0 END) AS HasDirectRoot,
           MAX(CASE WHEN f.IsAcceptedLegacyRow = 1 AND f.RouteClue = 'Via provider' THEN 1 ELSE 0 END) AS HasProviderRoot,
           MAX(CASE WHEN f.IsAcceptedLegacyRow = 1 AND f.RouteClue = 'Direct root with provider URL' THEN 1 ELSE 0 END) AS HasContradiction,
           MAX(CASE WHEN f.IsAcceptedLegacyRow = 1 AND f.RouteClue = 'Provider URL only' THEN 1 ELSE 0 END) AS HasUrlOnly,
           COUNT(DISTINCT CASE WHEN f.IsAcceptedLegacyRow = 1 THEN r.XmlRoot END) AS AcceptedRootCount,
           MAX(CASE WHEN f.IsAcceptedLegacyRow = 1 THEN r.XmlRoot END) AS AcceptedRoot,
           COUNT(DISTINCT CASE WHEN f.IsAcceptedLegacyRow = 1 THEN r.ProviderUrlHost END) AS ProviderHostCount,
           MAX(CASE WHEN f.IsAcceptedLegacyRow = 1 THEN r.ProviderUrlHost END) AS ProviderUrlHost,
           COUNT(CASE WHEN f.IsAcceptedLegacyRow = 1 AND r.HasProviderUrl IS NOT NULL THEN 1 END) AS AcceptedUrlChecks,
           MAX(CASE WHEN f.IsAcceptedLegacyRow = 1 THEN CONVERT(int, r.HasProviderUrl) END) AS HasProviderUrl,
           MAX(CONVERT(int, r.HasCancellation)) AS HasLocalCancellation
    FROM #HeatingRouteRows AS r JOIN #HeatingRouteFindings AS f ON f.RowId = r.RowId
    GROUP BY r.InvoiceId
)
SELECT t.Number, N'Β' AS Series, t.IssueDate, t.InvoiceId, t.MatchStatus,
       CASE WHEN t.MatchStatus <> 'Matched' THEN 'Not classified'
            WHEN ISNULL(e.LegacyRows, 0) = 0 THEN 'No legacy row'
            WHEN e.AcceptedRows = 0 THEN 'No accepted legacy row'
            WHEN e.HasContradiction = 1 OR (e.HasDirectRoot = 1 AND (e.HasProviderRoot = 1 OR e.HasUrlOnly = 1))
                 THEN 'Conflicting route evidence'
            WHEN e.AcceptedMarkCount > 1 THEN 'Multiple accepted MARKs: review'
            WHEN e.HasDirectRoot = 1 THEN 'Direct myDATA'
            WHEN e.HasProviderRoot = 1 THEN 'Via provider'
            WHEN e.HasUrlOnly = 1 THEN 'Provider URL only: verify route'
            ELSE 'Inconclusive XML evidence' END AS OriginalRoute,
       CASE WHEN e.AcceptedRootCount = 1 THEN e.AcceptedRoot END AS XmlRoot,
       CASE WHEN e.ProviderHostCount = 1 THEN e.ProviderUrlHost END AS ProviderUrlHost,
       CASE WHEN e.AcceptedRows > 0 AND e.AcceptedUrlChecks = 0 THEN 'Column unavailable'
            WHEN e.HasProviderUrl = 1 THEN 'Present'
            WHEN e.AcceptedUrlChecks < e.AcceptedRows THEN 'Blank where available'
            WHEN e.HasProviderUrl = 0 THEN 'Blank' END AS ProviderUrlStatus,
       ISNULL(e.AcceptedRows, 0) AS AcceptedLegacyRows,
       CASE WHEN e.AcceptedMarkCount = 1 THEN e.AcceptedMark END AS AcceptedMark,
       ISNULL(e.AcceptedMarkCount, 0) AS DistinctAcceptedMarks,
       CONVERT(bit, ISNULL(e.HasLocalCancellation, 0)) AS HasLocalCancellation
FROM #HeatingRouteTargets AS t LEFT JOIN Evidence AS e ON e.InvoiceId = t.InvoiceId
ORDER BY t.Number;

-- 2. Source-specific metadata, including failed or unresolved historical rows.
SELECT t.Number, r.InvoiceId, r.SourceName, r.LegacyRowId, r.SentAt, r.LegacyStatus, r.Mark, r.HasUid,
       f.IsAcceptedLegacyRow, r.XmlStatus, r.XmlRoot, r.XmlNamespace,
       r.HasProviderUrl, r.ProviderUrlHost, f.RouteClue, r.HasCancellation
FROM #HeatingRouteRows AS r
JOIN #HeatingRouteFindings AS f ON f.RowId = r.RowId
JOIN #HeatingRouteTargets AS t ON t.InvoiceId = r.InvoiceId
ORDER BY t.Number, r.SentAt, r.LegacyRowId;

DROP TABLE #HeatingRouteFindings;
DROP TABLE #HeatingRouteRows;
DROP TABLE #HeatingRouteTargets;
