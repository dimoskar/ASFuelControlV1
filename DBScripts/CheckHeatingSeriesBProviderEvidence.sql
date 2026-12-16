/*
    Evidence inventory for the 56 ΑΠΛ.Θ series Β candidates from the station preview.
    SQL Server 2016+ with tempdb compatibility 130+; the station may stay at 100.
    Run in SSMS after setting @ExpectedDatabase. Uses only session-local temp tables.
    Returns one summary row per original, evidence pointers, and source coverage.
    It does not retrieve provider status live, expose document bodies, or authorize resend.
*/
SET NOCOUNT ON;
DECLARE @ExpectedDatabase sysname = N'';

IF DB_ID() <= 4 OR @ExpectedDatabase = N'' OR DB_NAME() <> @ExpectedDatabase
BEGIN
    RAISERROR('Select the station database and set @ExpectedDatabase.', 16, 1);
    RETURN;
END;

IF OBJECT_ID(N'dbo.Invoice', N'U') IS NULL OR OBJECT_ID(N'dbo.InvoiceType', N'U') IS NULL
BEGIN
    RAISERROR('The selected database does not contain ASFuelControl invoices.', 16, 1);
    RETURN;
END;

IF ISNULL((SELECT compatibility_level FROM sys.databases WHERE database_id = DB_ID(N'tempdb')), 0) < 130
BEGIN
    RAISERROR('This report requires SQL Server 2016 or later and tempdb compatibility level 130 or later.', 16, 1);
    RETURN;
END;

-- Use the exact IDs rather than relying on a number range alone.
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

CREATE TABLE #HeatingEvidenceTargets
(
    Number int NOT NULL PRIMARY KEY,
    InvoiceId uniqueidentifier NOT NULL UNIQUE,
    IssueDate date NOT NULL,
    MatchStatus varchar(24) NOT NULL,
    WorkflowStatus varchar(32) NULL,
    HasRelations bit NULL
);

INSERT #HeatingEvidenceTargets (Number, InvoiceId, IssueDate, MatchStatus)
SELECT e.Number, e.InvoiceId, e.IssueDate,
       CASE WHEN i.InvoiceId IS NULL THEN 'Invoice ID not found'
            WHEN i.Number = e.Number AND CONVERT(date, i.TransactionDate) = e.IssueDate
                 AND i.Series COLLATE Latin1_General_100_BIN2 = N'Β'
                 AND t.Abbreviation IN (N'ΑΠΛ.Θ', N'ΑΠΛ.Θ.') THEN 'Matched'
            ELSE 'Invoice identity differs' END
FROM @Expected AS e
LEFT JOIN dbo.Invoice AS i ON i.InvoiceId = e.InvoiceId
LEFT JOIN dbo.InvoiceType AS t ON t.InvoiceTypeId = i.InvoiceTypeId;

IF OBJECT_ID(N'dbo.FiscalInvoiceWorkflow', N'U') IS NOT NULL
    EXEC sys.sp_executesql N'
        UPDATE t SET WorkflowStatus =
            CASE WHEN w.InvoiceId IS NULL THEN ''Missing''
                 WHEN DATALENGTH(w.Payload) = 0 THEN ''Empty payload''
                 WHEN LOWER(CONVERT(char(64), HASHBYTES(''SHA2_256'', w.Payload), 2)) = w.PayloadSha256
                      THEN ''Present, fingerprint matches''
                 ELSE ''Fingerprint mismatch'' END
        FROM #HeatingEvidenceTargets AS t
        LEFT JOIN dbo.FiscalInvoiceWorkflow AS w ON w.InvoiceId = t.InvoiceId
        WHERE t.MatchStatus = ''Matched'';';

IF OBJECT_ID(N'dbo.InvoiceRelation', N'U') IS NOT NULL
    EXEC sys.sp_executesql N'
        UPDATE t SET HasRelations = CASE WHEN EXISTS
            (SELECT 1 FROM dbo.InvoiceRelation AS link
             WHERE link.ParentInvoiceId = t.InvoiceId OR link.ChildInvoiceId = t.InvoiceId) THEN 1 ELSE 0 END
        FROM #HeatingEvidenceTargets AS t WHERE t.MatchStatus = ''Matched'';';

CREATE TABLE #HeatingEvidenceRaw
(
    InvoiceId uniqueidentifier NOT NULL,
    SourceName varchar(24) NOT NULL,
    SourceId uniqueidentifier NOT NULL,
    EventAt datetime2(7) NULL,
    RecordedState nvarchar(32) NULL,
    ScopeOrDestination nvarchar(1024) NULL,
    RequestText nvarchar(max) NULL,
    ResponseText nvarchar(max) NULL,
    JournalSnapshot nvarchar(max) NULL,
    JournalRequestBytes bigint NULL,
    RequestHashMatches bit NULL,
    LocalMark bigint NULL,
    LegacyUidPresent bit NULL,
    LocalCancellation bit NOT NULL DEFAULT (0),
    ArchiveId uniqueidentifier NULL,
    PayloadPurged bit NOT NULL DEFAULT (0)
);

IF OBJECT_ID(N'dbo.FiscalAttempt', N'U') IS NOT NULL AND OBJECT_ID(N'dbo.FiscalAttemptRevision', N'U') IS NOT NULL
    EXEC sys.sp_executesql N'
        INSERT #HeatingEvidenceRaw (InvoiceId, SourceName, SourceId, EventAt, RecordedState, ScopeOrDestination,
            JournalSnapshot, JournalRequestBytes, RequestHashMatches, LocalCancellation)
        SELECT a.DocumentId, CASE WHEN a.Family = ''Submission'' THEN ''Shared submission'' ELSE ''Shared cancellation'' END,
            a.AttemptId, a.CreatedUtc, r.State, a.Scope, r.SnapshotJson,
            CASE WHEN a.Family = ''Submission'' THEN DATALENGTH(a.RequestPayload) END,
            CASE WHEN a.Family = ''Submission'' AND DATALENGTH(a.RequestPayload) > 0
                 THEN CASE WHEN LOWER(CONVERT(char(64), HASHBYTES(''SHA2_256'', a.RequestPayload), 2)) = a.RequestSha256
                      THEN 1 ELSE 0 END END,
            CASE WHEN a.Family = ''Cancellation'' AND (r.State IS NULL OR r.State NOT IN (N''Rejected'', N''FailedBeforeDispatch''))
                 THEN 1 ELSE 0 END
        FROM #HeatingEvidenceTargets AS t
        JOIN dbo.FiscalAttempt AS a ON a.DocumentId = t.InvoiceId AND a.DocumentKind = 1
        LEFT JOIN dbo.FiscalAttemptRevision AS r ON r.AttemptId = a.AttemptId AND r.Revision = a.CurrentRevision
        WHERE t.MatchStatus = ''Matched'' AND (a.Family = ''Cancellation'' OR (a.Family = ''Submission'' AND a.Operation = ''Issue''));';

IF OBJECT_ID(N'dbo.FiscalHttpExchange', N'U') IS NOT NULL
BEGIN
    DECLARE @HttpJoin nvarchar(350) = N'h.InvoiceId = t.InvoiceId';
    IF COL_LENGTH(N'dbo.FiscalHttpExchange', N'DocumentKind') IS NOT NULL
       AND COL_LENGTH(N'dbo.FiscalHttpExchange', N'DocumentId') IS NOT NULL
        SET @HttpJoin = @HttpJoin + N' OR (h.DocumentKind = 1 AND h.DocumentId = t.InvoiceId)';
    DECLARE @HttpSql nvarchar(max) = N'
        INSERT #HeatingEvidenceRaw (InvoiceId, SourceName, SourceId, EventAt, RequestText, ResponseText)
        SELECT t.InvoiceId, ''Fiscal HTTP log'', h.ExchangeId, h.StartedUtc, h.RequestJson, h.ResponseJson
        FROM #HeatingEvidenceTargets AS t JOIN dbo.FiscalHttpExchange AS h ON (' + @HttpJoin + N')
        WHERE t.MatchStatus = ''Matched'';';
    EXEC sys.sp_executesql @HttpSql;
END;

IF OBJECT_ID(N'dbo.MyDataInvoice', N'U') IS NOT NULL
    EXEC sys.sp_executesql N'
        INSERT #HeatingEvidenceRaw (InvoiceId, SourceName, SourceId, EventAt, RecordedState, RequestText,
            LocalMark, LegacyUidPresent, LocalCancellation)
        SELECT m.InvoiceId, ''Legacy myDATA'', m.MyDataInvoiceId, m.DateTimeSent, CONVERT(nvarchar(32), m.Status),
            CONVERT(nvarchar(max), m.Data), m.Mark,
            CASE WHEN NULLIF(LTRIM(RTRIM(m.Uid)), N'''') IS NULL THEN 0 ELSE 1 END,
            CASE WHEN m.CancelationMark > 0 OR m.CanceledByMark > 0 THEN 1 ELSE 0 END
        FROM #HeatingEvidenceTargets AS t JOIN dbo.MyDataInvoice AS m ON m.InvoiceId = t.InvoiceId
        WHERE t.MatchStatus = ''Matched'';';

IF OBJECT_ID(N'dbo.MyDataInvoiceHistory', N'U') IS NOT NULL
    EXEC sys.sp_executesql N'
        INSERT #HeatingEvidenceRaw (InvoiceId, SourceName, SourceId, EventAt, RecordedState, RequestText,
            LocalMark, LegacyUidPresent, LocalCancellation)
        SELECT m.InvoiceId, ''Legacy myDATA history'', m.MyDataInvoiceId, m.DateTimeSent, CONVERT(nvarchar(32), m.Status),
            CONVERT(nvarchar(max), m.Data), m.Mark,
            CASE WHEN NULLIF(LTRIM(RTRIM(m.Uid)), N'''') IS NULL THEN 0 ELSE 1 END,
            CASE WHEN m.CancelationMark > 0 OR m.CanceledByMark > 0 THEN 1 ELSE 0 END
        FROM #HeatingEvidenceTargets AS t JOIN dbo.MyDataInvoiceHistory AS m ON m.InvoiceId = t.InvoiceId
        WHERE t.MatchStatus = ''Matched'';';

IF OBJECT_ID(N'dbo.OutboundSubmission', N'U') IS NOT NULL AND OBJECT_ID(N'dbo.OutboundSubmissionAttempt', N'U') IS NOT NULL
BEGIN
    DECLARE @ArchiveExpression nvarchar(80) = N'NULL';
    DECLARE @PurgeExpression nvarchar(100) = N'0';
    IF COL_LENGTH(N'dbo.OutboundSubmissionAttempt', N'ArchiveId') IS NOT NULL
        SET @ArchiveExpression = N'a.ArchiveId';
    IF COL_LENGTH(N'dbo.OutboundSubmissionAttempt', N'PayloadPurgedUtc') IS NOT NULL
        SET @PurgeExpression = N'CASE WHEN a.PayloadPurgedUtc IS NOT NULL THEN 1 ELSE 0 END';

    DECLARE @OutboundSql nvarchar(max) = N'
        INSERT #HeatingEvidenceRaw (InvoiceId, SourceName, SourceId, EventAt, RecordedState, ScopeOrDestination,
            RequestText, ResponseText, ArchiveId, PayloadPurged)
        SELECT t.InvoiceId, ''Outbound audit'', a.AttemptId, a.StartedUtc, a.Outcome, s.Destination,
            a.RequestPayload, a.ResponsePayload, ' + @ArchiveExpression + N', ' + @PurgeExpression + N'
        FROM #HeatingEvidenceTargets AS t
        JOIN dbo.OutboundSubmission AS s ON s.EntityId = t.InvoiceId AND s.EntityType = N''Invoice''
        JOIN dbo.OutboundSubmissionAttempt AS a ON a.OutboundSubmissionId = s.OutboundSubmissionId
        WHERE t.MatchStatus = ''Matched'' AND s.Destination IN (N''Invoice Provider'', N''AADE MyData'');';
    EXEC sys.sp_executesql @OutboundSql;
END;

CREATE TABLE #HeatingEvidenceFacts
(
    InvoiceId uniqueidentifier NOT NULL,
    SourceName varchar(24) NOT NULL,
    SourceId uniqueidentifier NOT NULL,
    EventAt datetime2(7) NULL,
    RecordedState nvarchar(32) NULL,
    Provider nvarchar(32) NULL,
    Environment nvarchar(24) NULL,
    HttpStatus int NULL,
    RequestStatus varchar(60) NOT NULL,
    AcceptanceStatus varchar(60) NOT NULL,
    Mark bigint NULL,
    HasUid bit NOT NULL,
    HasStoredRequestBody bit NOT NULL,
    HasStoredResponseBody bit NOT NULL,
    RequestHashMatches bit NULL,
    HasProviderRoute bit NOT NULL,
    HasIssueEndpoint bit NOT NULL,
    LocalCancellation bit NOT NULL,
    ArchiveId uniqueidentifier NULL,
    PayloadPurged bit NOT NULL
);

-- The JSON operations compile in tempdb so the station can be at level 100.
-- Only this session's temporary tables are visible to the parser.
EXEC tempdb.sys.sp_executesql N'
INSERT #HeatingEvidenceFacts (InvoiceId, SourceName, SourceId, EventAt, RecordedState, Provider, Environment, HttpStatus,
    RequestStatus, AcceptanceStatus, Mark, HasUid, HasStoredRequestBody, HasStoredResponseBody, RequestHashMatches,
    HasProviderRoute, HasIssueEndpoint, LocalCancellation, ArchiveId, PayloadPurged)
SELECT e.InvoiceId, e.SourceName, e.SourceId, e.EventAt, e.RecordedState, scope.Provider, scope.Environment, answer.HttpStatus,
    CASE
        WHEN e.SourceName = ''Shared submission'' AND e.RequestHashMatches = 0 THEN ''Journal request fingerprint mismatch''
        WHEN e.SourceName = ''Shared submission'' AND e.RequestHashMatches = 1 AND flags.HasIssueShape = 1
            THEN ''Original provider request in journal''
        WHEN e.SourceName = ''Shared submission'' AND e.JournalRequestBytes > 0 THEN ''Journal payload needs format review''
        WHEN e.SourceName = ''Fiscal HTTP log'' AND req.Method = ''POST'' AND flags.HasIssueShape = 1
            THEN ''Provider issue request in HTTP log''
        WHEN e.SourceName IN (''Legacy myDATA'', ''Legacy myDATA history'', ''Outbound audit'')
             AND LTRIM(e.RequestText) LIKE N''<%'' THEN ''Legacy XML, check against provider request''
        WHEN e.ArchiveId IS NOT NULL THEN ''Check outbound archive''
        WHEN e.PayloadPurged = 1 THEN ''Outbound body purged''
        ELSE ''No issue request identified''
    END,
    CASE
        WHEN e.SourceName = ''Shared submission'' AND e.RecordedState = N''Accepted'' AND review.ProviderResponseAccepted = 1
            THEN ''Accepted provider submission in journal''
        WHEN e.SourceName = ''Shared submission'' AND e.RecordedState = N''Accepted''
            THEN ''Accepted journal, provider response incomplete''
        WHEN e.SourceName = ''Fiscal HTTP log'' AND req.Method = ''POST'' AND flags.HasIssueShape = 1
             AND answer.HttpStatus BETWEEN 200 AND 299 AND review.ProviderResponseAccepted = 1
            THEN ''Provider acceptance response in HTTP log''
        WHEN e.SourceName = ''Fiscal HTTP log'' AND review.ProviderResponseAccepted = 1
            THEN ''Provider reply found, match to original''
        WHEN e.SourceName IN (''Legacy myDATA'', ''Legacy myDATA history'') AND e.RecordedState = N''3'' AND e.LocalMark > 0
            THEN ''Legacy accepted MARK, verify with provider''
        WHEN e.SourceName = ''Outbound audit'' AND e.RecordedState = N''Accepted''
            THEN ''Legacy audit accepted, verify with provider''
        ELSE ''No provider acceptance identified''
    END,
    CASE WHEN providerFields.Mark > 0 THEN providerFields.Mark WHEN e.LocalMark > 0 THEN e.LocalMark
         WHEN auditFields.Mark > 0 THEN auditFields.Mark END,
    CASE WHEN providerFields.Uid IS NOT NULL OR e.LegacyUidPresent = 1 OR auditFields.Uid IS NOT NULL THEN 1 ELSE 0 END,
    CASE WHEN e.JournalRequestBytes > 0 OR NULLIF(LTRIM(RTRIM(CASE WHEN e.SourceName = ''Fiscal HTTP log''
            THEN req.Body ELSE e.RequestText END)), N'''') IS NOT NULL THEN 1 ELSE 0 END,
    CASE WHEN NULLIF(LTRIM(RTRIM(COALESCE(journal.ResponseJson, journal.ResponseXml, answer.Body,
            CASE WHEN e.SourceName = ''Outbound audit'' THEN e.ResponseText END))), N'''') IS NOT NULL THEN 1 ELSE 0 END,
    e.RequestHashMatches,
    CASE WHEN scope.Provider IN (N''iTimologia'', N''Ilyda.Direct'')
          AND scope.Environment IN (N''Test'', N''Production'')
          AND LEN(JSON_VALUE(route.JsonBody, ''$.Route.IssuerVat'')) = 9
          AND TRY_CAST(JSON_VALUE(route.JsonBody, ''$.Route.IssuerBranch'') AS int) >= 0
          AND NULLIF(JSON_VALUE(route.JsonBody, ''$.Route.Account''), N'''') IS NOT NULL
          AND NULLIF(JSON_VALUE(route.JsonBody, ''$.Route.CredentialProfile''), N'''') IS NOT NULL THEN 1 ELSE 0 END,
    CASE WHEN (e.SourceName = ''Fiscal HTTP log'' AND req.Method = ''POST'' AND flags.HasIssueShape = 1
                       AND req.Endpoint LIKE N''https://%'')
               OR (e.SourceName = ''Shared submission'' AND journal.Endpoint LIKE N''https://%'') THEN 1 ELSE 0 END,
    CASE WHEN e.LocalCancellation = 1 OR flags.ResponseCancelled = 1 THEN 1 ELSE 0 END,
    e.ArchiveId, e.PayloadPurged
FROM #HeatingEvidenceRaw AS e
JOIN #HeatingEvidenceTargets AS target ON target.InvoiceId = e.InvoiceId
OUTER APPLY OPENJSON(CASE WHEN ISJSON(e.JournalSnapshot) = 1 THEN e.JournalSnapshot ELSE N''{}'' END)
    WITH (RequestJson nvarchar(max), ResponseJson nvarchar(max), ResponseXml nvarchar(max),
          RoutingContext nvarchar(max), Endpoint nvarchar(4000)) AS journal
OUTER APPLY OPENJSON(CASE WHEN e.SourceName = ''Fiscal HTTP log'' AND ISJSON(e.RequestText) = 1 THEN e.RequestText ELSE N''{}'' END)
    WITH (Body nvarchar(max), Integration nvarchar(32), Environment nvarchar(24), Method nvarchar(10), Endpoint nvarchar(4000)) AS req
OUTER APPLY OPENJSON(CASE WHEN e.SourceName = ''Fiscal HTTP log'' AND ISJSON(e.ResponseText) = 1 THEN e.ResponseText ELSE N''{}'' END)
    WITH (Body nvarchar(max), HttpStatus int) AS answer
CROSS APPLY (VALUES (TRY_CONVERT(xml, CASE WHEN e.SourceName = ''Outbound audit'' AND e.RecordedState = N''Accepted''
    THEN e.ResponseText END))) AS audit(ResponseXml)
CROSS APPLY (VALUES (
    TRY_CAST(COALESCE(audit.ResponseXml.value(''(/*:InvoiceResponse/*:Mark/text())[1]'', ''nvarchar(50)''),
                      audit.ResponseXml.value(''(/*:ResponseDoc/*:response/*:invoiceMark/text())[1]'', ''nvarchar(50)'')) AS bigint),
    NULLIF(COALESCE(audit.ResponseXml.value(''(/*:InvoiceResponse/*:Uid/text())[1]'', ''nvarchar(128)''),
                    audit.ResponseXml.value(''(/*:ResponseDoc/*:response/*:invoiceUid/text())[1]'', ''nvarchar(128)'')), N'''')
)) AS auditFields(Mark, Uid)
CROSS APPLY (VALUES (
    CASE WHEN ISJSON(COALESCE(journal.RequestJson, req.Body)) = 1 THEN COALESCE(journal.RequestJson, req.Body) ELSE N''{}'' END,
    CASE WHEN ISJSON(COALESCE(journal.ResponseJson, answer.Body)) = 1 THEN COALESCE(journal.ResponseJson, answer.Body) ELSE N''{}'' END,
    CASE WHEN ISJSON(journal.RoutingContext) = 1 THEN journal.RoutingContext ELSE N''{}'' END
)) AS route(RequestBody, ResponseBody, JsonBody)
CROSS APPLY (VALUES (
    COALESCE(JSON_VALUE(route.JsonBody, ''$.Route.ProviderKey''),
         CASE WHEN e.ScopeOrDestination LIKE N''iTimologia|%'' THEN N''iTimologia''
              WHEN e.ScopeOrDestination LIKE N''Ilyda.Direct|%'' THEN N''Ilyda.Direct'' END, req.Integration),
    CASE JSON_VALUE(route.JsonBody, ''$.Route.TestMode'')
         WHEN N''true'' THEN N''Test'' WHEN N''false'' THEN N''Production'' ELSE req.Environment END
)) AS scope(Provider, Environment)
CROSS APPLY (VALUES (
    CASE WHEN scope.Provider = N''iTimologia'' AND JSON_QUERY(route.RequestBody, ''$.invoice_header'') IS NOT NULL
              AND JSON_QUERY(route.RequestBody, ''$.invoice_summary'') IS NOT NULL
              AND TRY_CAST(JSON_VALUE(route.RequestBody, ''$.invoice_header.aa'') AS int) = target.Number
              AND JSON_VALUE(route.RequestBody, ''$.invoice_header.series'') COLLATE Latin1_General_100_BIN2 = N''Β''
              AND TRY_CAST(LEFT(JSON_VALUE(route.RequestBody, ''$.invoice_header.issue_date''), 10) AS date) = target.IssueDate
              AND (JSON_VALUE(route.RequestBody, ''$.ext_system_id'') IS NULL
                   OR LOWER(REPLACE(JSON_VALUE(route.RequestBody, ''$.ext_system_id''), N''-'', N''''))
                        = LOWER(REPLACE(CONVERT(nvarchar(36), e.InvoiceId), N''-'', N''''))) THEN 1
         WHEN scope.Provider = N''Ilyda.Direct'' AND JSON_VALUE(route.RequestBody, ''$.invoiceNumber'') IS NOT NULL
              AND JSON_QUERY(route.RequestBody, ''$.docTotal'') IS NOT NULL
              AND TRY_CAST(JSON_VALUE(route.RequestBody, ''$.serialNumber'') AS int) = target.Number
              AND JSON_VALUE(route.RequestBody, ''$.seriesNumber'') COLLATE Latin1_General_100_BIN2 = N''Β''
              AND TRY_CAST(LEFT(JSON_VALUE(route.RequestBody, ''$.invoiceIssueDate''), 10) AS date) = target.IssueDate
              AND EXISTS (SELECT 1 FROM OPENJSON(route.RequestBody, ''$.additionalSupportDocs'')
                          WITH (Description nvarchar(100) ''$.description'', ReferenceData nvarchar(max) ''$.reference'')
                          WHERE Description = N''##InvoicesDoc##'' AND NULLIF(ReferenceData, N'''') IS NOT NULL) THEN 1
         ELSE 0 END,
    CASE WHEN COALESCE(NULLIF(JSON_VALUE(route.ResponseBody, ''$.data.cancelled_by_mark''), N''''), N''0'') <> N''0''
              OR COALESCE(NULLIF(JSON_VALUE(route.ResponseBody, ''$.invoiceMarking.cancellationMark''), N''''), N''0'') <> N''0''
         THEN 1 ELSE 0 END
)) AS flags(HasIssueShape, ResponseCancelled)
CROSS APPLY (VALUES (
    TRY_CAST(CASE scope.Provider WHEN N''iTimologia'' THEN JSON_VALUE(route.ResponseBody, ''$.data.mark'')
                                 WHEN N''Ilyda.Direct'' THEN JSON_VALUE(route.ResponseBody, ''$.invoiceMarking.mark'') END AS bigint),
    NULLIF(LTRIM(RTRIM(CASE scope.Provider WHEN N''iTimologia'' THEN JSON_VALUE(route.ResponseBody, ''$.data.uid'')
                                         WHEN N''Ilyda.Direct'' THEN JSON_VALUE(route.ResponseBody, ''$.invoiceMarking.invoiceIdentifier'') END)), N'''')
)) AS providerFields(Mark, Uid)
CROSS APPLY (VALUES (CASE WHEN flags.ResponseCancelled = 0 AND providerFields.Mark > 0 AND providerFields.Uid IS NOT NULL AND
    ((scope.Provider = N''iTimologia'' AND
        (JSON_VALUE(route.ResponseBody, ''$.data.ext_system_id'') IS NULL
         OR LOWER(REPLACE(JSON_VALUE(route.ResponseBody, ''$.data.ext_system_id''), N''-'', N''''))
            = LOWER(REPLACE(CONVERT(nvarchar(36), e.InvoiceId), N''-'', N''''))))
    OR (scope.Provider = N''Ilyda.Direct''
        AND NULLIF(LTRIM(RTRIM(JSON_VALUE(route.ResponseBody, ''$.invoiceMarking.verificationHash''))), N'''') IS NOT NULL
        AND (COALESCE(JSON_VALUE(route.ResponseBody, ''$.invoiceNumber''), JSON_VALUE(route.ResponseBody, ''$.invoiceMarking.invoiceNumber'')) IS NULL
             OR JSON_VALUE(route.RequestBody, ''$.invoiceNumber'') COLLATE Latin1_General_100_BIN2 =
                COALESCE(JSON_VALUE(route.ResponseBody, ''$.invoiceNumber''), JSON_VALUE(route.ResponseBody, ''$.invoiceMarking.invoiceNumber'')))
        AND NOT EXISTS (SELECT 1 FROM OPENJSON(route.ResponseBody, ''$.errors'')
                        WITH (Fatal nvarchar(10) ''$.fatal'', Code nvarchar(10) ''$.code'')
                        WHERE Fatal = N''true'' OR Code IN (N''MQ001'', N''MQ002''))))
    THEN 1 ELSE 0 END)) AS review(ProviderResponseAccepted)
WHERE e.SourceName <> ''Fiscal HTTP log'' OR flags.HasIssueShape = 1 OR providerFields.Mark > 0
      OR flags.ResponseCancelled = 1;';

-- 1. One summary row per exact source invoice. Findings are local observations.
WITH Evidence AS
(
    SELECT f.InvoiceId,
        MAX(CASE WHEN f.RequestStatus = 'Original provider request in journal' THEN 1 ELSE 0 END) AS JournalRequest,
        MAX(CASE WHEN f.RequestStatus = 'Provider issue request in HTTP log' THEN 1 ELSE 0 END) AS HttpRequest,
        MAX(CASE WHEN f.RequestStatus = 'Legacy XML, check against provider request' THEN 1 ELSE 0 END) AS LegacyRequest,
        MAX(CASE WHEN f.ArchiveId IS NOT NULL THEN 1 ELSE 0 END) AS HasArchive,
        MAX(CASE WHEN f.AcceptanceStatus = 'Accepted provider submission in journal' THEN 1 ELSE 0 END) AS JournalAcceptance,
        MAX(CASE WHEN f.AcceptanceStatus = 'Provider acceptance response in HTTP log' THEN 1 ELSE 0 END) AS HttpAcceptance,
        MAX(CASE WHEN f.AcceptanceStatus IN ('Legacy accepted MARK, verify with provider', 'Legacy audit accepted, verify with provider',
            'Accepted journal, provider response incomplete', 'Provider reply found, match to original') THEN 1 ELSE 0 END) AS AcceptanceLead,
        MAX(CASE WHEN (f.RequestStatus = 'Original provider request in journal' AND f.AcceptanceStatus = 'Accepted provider submission in journal')
                   OR (f.RequestStatus = 'Provider issue request in HTTP log' AND f.AcceptanceStatus = 'Provider acceptance response in HTTP log')
                 THEN 1 ELSE 0 END) AS PairedEvidence,
        MAX(CASE WHEN f.HasProviderRoute = 1 AND f.AcceptanceStatus = 'Accepted provider submission in journal'
                   AND (f.Provider <> N'iTimologia' OR f.HasIssueEndpoint = 1) THEN 1 ELSE 0 END) AS HistoricalRoute,
        MAX(CAST(f.LocalCancellation AS int)) AS LocalCancellation,
        MAX(CASE WHEN f.RequestStatus = 'Journal request fingerprint mismatch' THEN 1 ELSE 0 END) AS RequestHashMismatch,
        COUNT(DISTINCT f.Mark) AS DistinctMarks,
        MAX(f.Mark) AS AnyMark
    FROM #HeatingEvidenceFacts AS f GROUP BY f.InvoiceId
)
SELECT t.Number, N'Β' AS Series, t.IssueDate, t.InvoiceId, t.MatchStatus,
       CASE WHEN t.MatchStatus = 'Matched' THEN ISNULL(t.WorkflowStatus, 'Source table unavailable') END AS WorkflowSnapshot,
       CASE WHEN t.MatchStatus <> 'Matched' THEN NULL
            WHEN e.JournalRequest = 1 THEN 'Journal provider request'
            WHEN e.HttpRequest = 1 THEN 'HTTP issue body; verify original fidelity'
            WHEN e.LegacyRequest = 1 THEN 'Legacy XML only'
            WHEN e.HasArchive = 1 THEN 'Check outbound archive'
            ELSE 'No provider issue body identified' END AS OriginalRequest,
       CASE WHEN t.MatchStatus <> 'Matched' THEN NULL
            WHEN e.JournalAcceptance = 1 THEN 'Accepted provider journal'
            WHEN e.HttpAcceptance = 1 THEN 'HTTP acceptance response'
            WHEN e.AcceptanceLead = 1 THEN 'Evidence lead; verify acceptance'
            ELSE 'No local provider acceptance identified' END AS AcceptanceEvidence,
       CASE WHEN e.DistinctMarks = 1 THEN e.AnyMark END AS LocalMark,
       ISNULL(e.DistinctMarks, 0) AS DistinctLocalMarks,
       CASE WHEN t.MatchStatus = 'Matched' THEN CONVERT(bit, ISNULL(e.PairedEvidence, 0)) END AS SameRecordRequestAndAcceptance,
       t.HasRelations,
       CASE WHEN t.MatchStatus = 'Matched' THEN CONVERT(bit, ISNULL(e.LocalCancellation, 0)) END AS HasLocalCancellationEvidence,
       CASE WHEN t.MatchStatus <> 'Matched' THEN t.MatchStatus ELSE
           STUFF(
             CASE WHEN ISNULL(t.WorkflowStatus, '') <> 'Present, fingerprint matches' THEN '; Original or reviewed workflow snapshot' ELSE '' END
             + CASE WHEN ISNULL(e.JournalRequest, 0) = 0 AND ISNULL(e.HttpRequest, 0) = 0 THEN '; Original provider issue request'
                    WHEN ISNULL(e.JournalRequest, 0) = 0 THEN '; Verify HTTP request against original' ELSE '' END
             + CASE WHEN ISNULL(e.JournalAcceptance, 0) = 0 AND ISNULL(e.HttpAcceptance, 0) = 0 THEN '; Verified provider acceptance and MARK/UID' ELSE '' END
             + CASE WHEN ISNULL(e.PairedEvidence, 0) = 0 AND (e.JournalAcceptance = 1 OR e.HttpAcceptance = 1)
                    THEN '; Match acceptance to original request' ELSE '' END
             + CASE WHEN ISNULL(e.HistoricalRoute, 0) = 0 THEN '; Original provider route, account and environment (and iTimologia endpoint)' ELSE '' END
             + CASE WHEN e.DistinctMarks > 1 THEN '; Reconcile conflicting MARKs' ELSE '' END
             + CASE WHEN e.RequestHashMismatch = 1 THEN '; Reconcile journal request fingerprint mismatch' ELSE '' END
             + CASE WHEN e.LocalCancellation = 1 OR t.HasRelations = 1 THEN '; Reconcile cancellation or linked invoices' ELSE '' END
             + '; Confirm current status in original provider environment',
             1, 2, '') END AS StillMissingOrNeedsReview
FROM #HeatingEvidenceTargets AS t LEFT JOIN Evidence AS e ON e.InvoiceId = t.InvoiceId
ORDER BY t.Number;

-- 2. Source IDs for follow-up in the station's diagnostic tools. No document bodies.
SELECT t.Number, f.*
FROM #HeatingEvidenceFacts AS f JOIN #HeatingEvidenceTargets AS t ON t.InvoiceId = f.InvoiceId
ORDER BY t.Number, f.SourceName, f.EventAt, f.SourceId;

-- 3. Distinguish an unavailable source from an available source with no matching rows.
SELECT coverage.SourceName, coverage.SourceAvailable
FROM (VALUES
    ('Shared workflow', CASE WHEN OBJECT_ID(N'dbo.FiscalInvoiceWorkflow', N'U') IS NOT NULL THEN 1 ELSE 0 END),
    ('Shared journal', CASE WHEN OBJECT_ID(N'dbo.FiscalAttempt', N'U') IS NOT NULL AND OBJECT_ID(N'dbo.FiscalAttemptRevision', N'U') IS NOT NULL THEN 1 ELSE 0 END),
    ('Fiscal HTTP log', CASE WHEN OBJECT_ID(N'dbo.FiscalHttpExchange', N'U') IS NOT NULL THEN 1 ELSE 0 END),
    ('Legacy myDATA', CASE WHEN OBJECT_ID(N'dbo.MyDataInvoice', N'U') IS NOT NULL THEN 1 ELSE 0 END),
    ('Legacy myDATA history', CASE WHEN OBJECT_ID(N'dbo.MyDataInvoiceHistory', N'U') IS NOT NULL THEN 1 ELSE 0 END),
    ('Outbound audit', CASE WHEN OBJECT_ID(N'dbo.OutboundSubmission', N'U') IS NOT NULL AND OBJECT_ID(N'dbo.OutboundSubmissionAttempt', N'U') IS NOT NULL THEN 1 ELSE 0 END),
    ('Invoice relations', CASE WHEN OBJECT_ID(N'dbo.InvoiceRelation', N'U') IS NOT NULL THEN 1 ELSE 0 END)
) AS coverage(SourceName, SourceAvailable);

DROP TABLE #HeatingEvidenceFacts;
DROP TABLE #HeatingEvidenceRaw;
DROP TABLE #HeatingEvidenceTargets;
