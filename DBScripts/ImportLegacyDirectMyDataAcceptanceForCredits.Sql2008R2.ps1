#requires -Version 5.1
<#
.SYNOPSIS
Imports the two recorded direct-myDATA acceptances into the shared journal on SQL Server 2008 R2.
.DESCRIPTION
Preview is the default. Confirm both MARKs against the displayed invoice identities and verify
the cancellation status in the original myDATA environment before using -Apply -VerifiedInMyData.
Use the original myDATA user ID and the ASFuelControl credential profile name. The two originals
must use the same route. Do not enter myDATA passwords or keys. -SqlCredential is optional and
only for the connection to SQL Server. By default the script uses Windows authentication.
.EXAMPLE
.\ImportLegacyDirectMyDataAcceptanceForCredits.Sql2008R2.ps1 -Server '.\INSTANCE' -Database 'ASFuelControlDB'
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)] [ValidateNotNullOrEmpty()] [string] $Server,
    [Parameter(Mandatory)] [ValidateNotNullOrEmpty()] [string] $Database,
    [System.Management.Automation.PSCredential] $SqlCredential,
    [ValidateSet('Production', 'Test')] [string] $Environment,
    [ValidateLength(0,200)] [string] $OriginalAccount,
    [ValidateLength(0,200)] [string] $CredentialProfile,
    [switch] $VerifiedInMyData,
    [switch] $Apply
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
if ($Apply -and (!$VerifiedInMyData -or !$Environment -or
        [string]::IsNullOrWhiteSpace($OriginalAccount) -or [string]::IsNullOrWhiteSpace($CredentialProfile))) {
    throw 'Apply requires operator verification in myDATA, the original environment, user ID and credential profile.'
}

$targets = @(
    [pscustomobject]@{ Parent = [guid]'b342f7b3-a679-417e-acc4-ed69f589e22c'; Credit = [guid]'aad8dda9-e791-44a2-a322-5ed722e1d15a'; Mark = [long]400015676066310; SentDate = '2026-10-15' }
    [pscustomobject]@{ Parent = [guid]'4f944786-21c5-424f-8895-fb8e9c33eb15'; Credit = [guid]'98481a23-c6bc-44a2-b744-771ff0a17b9c'; Mark = [long]400015704175118; SentDate = '2026-10-17' }
)

function New-ImportCommand($Transaction, [string] $Sql, [hashtable] $Values = @{}) {
    $command = $Transaction.Connection.CreateCommand()
    $command.Transaction = $Transaction
    $command.CommandText = $Sql
    $command.CommandTimeout = 30
    foreach ($entry in $Values.GetEnumerator()) {
        $type = if ($entry.Value -is [guid]) { [System.Data.SqlDbType]::UniqueIdentifier }
            elseif ($entry.Value -is [long]) { [System.Data.SqlDbType]::BigInt }
            elseif ($entry.Value -is [byte[]]) { [System.Data.SqlDbType]::VarBinary }
            elseif ($entry.Value -is [datetime]) { [System.Data.SqlDbType]::DateTime2 }
            else { [System.Data.SqlDbType]::NVarChar }
        if ($type -in @([System.Data.SqlDbType]::NVarChar, [System.Data.SqlDbType]::VarBinary)) {
            $parameter = $command.Parameters.Add($entry.Key, $type, -1)
        }
        else {
            $parameter = $command.Parameters.Add($entry.Key, $type)
        }
        if ($type -eq [System.Data.SqlDbType]::DateTime2) { $parameter.Scale = 7 }
        $parameter.Value = $entry.Value
    }
    return $command
}

function Invoke-ImportScalar($Transaction, [string] $Sql, [hashtable] $Values = @{}) {
    $command = New-ImportCommand $Transaction $Sql $Values
    try { return $command.ExecuteScalar() }
    finally { $command.Dispose() }
}

function Get-ArchivedInvoiceIdentity([string] $RequestText) {
    $settings = [System.Xml.XmlReaderSettings]::new()
    $settings.DtdProcessing = [System.Xml.DtdProcessing]::Prohibit
    $settings.XmlResolver = $null
    $document = [System.Xml.XmlDocument]::new()
    $document.XmlResolver = $null
    $inputText = [System.IO.StringReader]::new($RequestText.TrimStart([char]0xFEFF))
    $reader = [System.Xml.XmlReader]::Create($inputText, $settings)
    try { $document.Load($reader) }
    finally { $reader.Dispose(); $inputText.Dispose() }

    $namespaces = [System.Xml.XmlNamespaceManager]::new($document.NameTable)
    $namespaces.AddNamespace('inv', 'http://www.aade.gr/myDATA/invoice/v1.0')
    $invoices = $document.SelectNodes('/inv:InvoicesDoc/inv:invoice', $namespaces)
    if ($invoices.Count -ne 1) { throw 'The archived XML must contain exactly one direct-myDATA invoice.' }
    $values = @{}
    $paths = @{
        Vat = 'inv:issuer/inv:vatNumber'; Branch = 'inv:issuer/inv:branch'
        Series = 'inv:invoiceHeader/inv:series'; AA = 'inv:invoiceHeader/inv:aa'
        IssueDate = 'inv:invoiceHeader/inv:issueDate'; Type = 'inv:invoiceHeader/inv:invoiceType'
    }
    foreach ($name in $paths.Keys) {
        $nodes = $invoices[0].SelectNodes($paths[$name], $namespaces)
        if ($nodes.Count -eq 1) { $values[$name] = $nodes[0].InnerText }
        elseif ($nodes.Count -eq 0 -and $name -eq 'Series') { $values[$name] = '' }
        else { throw "The archived invoice has a missing or ambiguous $name field." }
    }
    [int] $branch = 0
    [int] $number = 0
    [datetime] $date = [datetime]::MinValue
    $invariant = [Globalization.CultureInfo]::InvariantCulture
    if ($values.Vat -cnotmatch '^[0-9]{9}$' -or $values.Branch -cnotmatch '^[0-9]+$' -or
        ![int]::TryParse($values.Branch, [ref] $branch) -or $values.AA -cnotmatch '^[0-9]+$' -or
        ![int]::TryParse($values.AA, [ref] $number) -or $number -le 0 -or
        ![datetime]::TryParseExact($values.IssueDate, 'yyyy-MM-dd', $invariant, [Globalization.DateTimeStyles]::None, [ref] $date) -or
        [string]::IsNullOrWhiteSpace($values.Type)) {
        throw 'The archived direct-myDATA XML has invalid invoice identity fields.'
    }
    return [pscustomobject]@{ Vat = $values.Vat; Branch = $branch; Series = $values.Series; AA = $values.AA; Number = $number; IssueDate = $date; Type = $values.Type }
}

$readEvidence = @'
IF NOT EXISTS (SELECT 1 FROM dbo.Invoice WHERE InvoiceId = @Parent AND Number > 0)
   OR NOT EXISTS (SELECT 1 FROM dbo.Invoice WHERE InvoiceId = @Credit)
BEGIN
    RAISERROR(N'The expected parent and credit were not found, or the parent has no number.', 16, 1);
    RETURN;
END;
IF (SELECT COUNT(*) FROM dbo.InvoiceRelation WHERE ChildInvoiceId = @Credit AND RelationType IN (0,1)) <> 1
   OR NOT EXISTS (SELECT 1 FROM dbo.InvoiceRelation WHERE ParentInvoiceId = @Parent AND ChildInvoiceId = @Credit AND RelationType IN (0,1))
BEGIN
    RAISERROR(N'The credit lacks its expected single fiscal parent.', 16, 1);
    RETURN;
END;
IF (SELECT COUNT(*) FROM dbo.MyDataInvoice WHERE InvoiceId = @Parent) <> 1
   OR EXISTS (SELECT 1 FROM dbo.MyDataInvoice WHERE Mark = @Mark AND InvoiceId <> @Parent)
BEGIN
    RAISERROR(N'The expected legacy record or MARK is missing or ambiguous.', 16, 1);
    RETURN;
END;
IF EXISTS (
    SELECT 1 FROM dbo.FiscalAttempt AS a
    LEFT JOIN dbo.FiscalAttemptRevision AS r ON r.AttemptId = a.AttemptId AND r.Revision = a.CurrentRevision
    WHERE a.DocumentKind = 1 AND a.DocumentId = @Parent AND a.Family = 'Cancellation'
      AND (r.State IS NULL OR r.State NOT IN (N'Rejected', N'FailedBeforeDispatch'))
)
BEGIN
    RAISERROR(N'The parent has a recorded or unresolved cancellation.', 16, 1);
    RETURN;
END;
SELECT i.Number, i.Series, i.TransactionDate, m.MyDataInvoiceId, m.Uid, m.DateTimeSent,
       CONVERT(nvarchar(max), m.Data) AS RequestText, m.QrCodeUrl,
       a.AttemptId, a.BlocksNewAttempt, a.State, a.SnapshotJson,
       CASE WHEN EXISTS (SELECT 1 FROM dbo.FiscalAttempt
                         WHERE DocumentKind = 1 AND DocumentId = @Credit AND Family IN ('Submission','Cancellation'))
                  OR EXISTS (SELECT 1 FROM dbo.MyDataInvoice WHERE InvoiceId = @Credit) THEN 1 ELSE 0 END AS CreditHasHistory
FROM dbo.Invoice AS i
JOIN dbo.MyDataInvoice AS m ON m.InvoiceId = i.InvoiceId
OUTER APPLY (
    SELECT TOP (1) fa.AttemptId, fa.BlocksNewAttempt, r.State, r.SnapshotJson
    FROM dbo.FiscalAttempt AS fa
    LEFT JOIN dbo.FiscalAttemptRevision AS r ON r.AttemptId = fa.AttemptId AND r.Revision = fa.CurrentRevision
    WHERE fa.DocumentKind = 1 AND fa.DocumentId = i.InvoiceId AND fa.Family = 'Submission'
    ORDER BY fa.AttemptSequence DESC
) AS a
WHERE i.InvoiceId = @Parent AND m.Mark = @Mark AND m.Status = 3
  AND CONVERT(date, m.DateTimeSent) = CONVERT(date, @SentDate, 23)
  AND NULLIF(LTRIM(RTRIM(m.ProviderUrl)), N'') IS NULL
  AND ISNULL(m.CancelationMark, 0) = 0 AND ISNULL(m.CanceledByMark, 0) = 0;
'@

$writeEvidence = @'
UPDATE dbo.FiscalDocumentLease SET FencingToken = FencingToken + 1
WHERE DocumentKind = 1 AND DocumentId = @Parent;
IF @@ROWCOUNT = 0
    INSERT dbo.FiscalDocumentLease (DocumentKind, DocumentId, FencingToken) VALUES (1, @Parent, 1);
DECLARE @Fence bigint;
SELECT @Fence = FencingToken FROM dbo.FiscalDocumentLease WHERE DocumentKind = 1 AND DocumentId = @Parent;

INSERT dbo.FiscalAttempt
    (AttemptId, DocumentKind, DocumentId, Family, Operation, Scope, PayloadFormat,
     RequestPayload, RequestSha256, CreatedUtc, CurrentRevision, BlocksNewAttempt, OriginalAttemptId)
VALUES (@Attempt, 1, @Parent, 'Submission', 'Issue', @JournalScope, N'xml; charset=utf-8', @Payload, @Hash, @Now, 0, 1, NULL);

INSERT dbo.FiscalAttemptRevision (AttemptId, Revision, State, RecordedUtc, SnapshotJson, FencingToken)
VALUES (@Attempt, 0, N'Accepted', @Now, @Snapshot, @Fence);
'@

function Get-ImportPlan($Transaction, $Target) {
    $command = New-ImportCommand $Transaction $readEvidence @{
        '@Parent' = $Target.Parent; '@Credit' = $Target.Credit; '@Mark' = $Target.Mark; '@SentDate' = $Target.SentDate
    }
    try {
        $reader = $command.ExecuteReader()
        try {
            if (!$reader.Read()) { throw 'No uncancelled legacy row matches the expected direct-myDATA MARK and sent date.' }
            $row = @{}
            for ($i = 0; $i -lt $reader.FieldCount; $i++) {
                $row[$reader.GetName($i)] = if ($reader.IsDBNull($i)) { $null } else { $reader.GetValue($i) }
            }
            if ($reader.Read()) { throw 'More than one legacy acceptance was returned.' }
        }
        finally { $reader.Dispose() }
    }
    finally { $command.Dispose() }

    $uid = ([string] $row.Uid).Trim().ToUpperInvariant()
    if ($uid -cnotmatch '^[0-9A-F]{40}$' -or [string]::IsNullOrWhiteSpace($row.RequestText)) {
        throw 'The legacy record is missing a valid UID or the archived XML request.'
    }
    $identity = Get-ArchivedInvoiceIdentity $row.RequestText
    if ($identity.Number -ne $row.Number -or $identity.IssueDate -ne $row.TransactionDate.Date -or
        $identity.Series -cne [string] $row.Series) {
        throw 'The archived request number, series or issue date differs from the original invoice.'
    }

    if ($row.AttemptId) {
        $snapshot = ConvertFrom-Json -InputObject $row.SnapshotJson
        $proof = $snapshot.PSObject.Properties['LegacyAcceptanceImport']
        $markPath = $snapshot.PSObject.Properties['ReconciliationMark']
        if ($row.State -cne 'Accepted' -or !$row.BlocksNewAttempt -or !$proof -or !$markPath -or
            !$proof.Value.PSObject.Properties['LegacyMyDataInvoiceId'] -or
            $proof.Value.LegacyMyDataInvoiceId -ine $row.MyDataInvoiceId.ToString('D') -or
            [string] $markPath.Value -cne $Target.Mark.ToString([Globalization.CultureInfo]::InvariantCulture)) {
            throw 'The parent already has different submission history. Reconcile that attempt instead.'
        }
    }
    elseif ($row.CreditHasHistory) { throw 'The credit already has submission or cancellation history. Review it first.' }

    $utf8 = [System.Text.UTF8Encoding]::new($false, $true)
    $payload = $utf8.GetBytes($row.RequestText)
    $sha = [System.Security.Cryptography.SHA256]::Create()
    try { $hash = [BitConverter]::ToString($sha.ComputeHash($payload)).Replace('-', '').ToLowerInvariant() }
    finally { $sha.Dispose() }
    return [pscustomobject]@{ Target = $Target; Legacy = $row; Identity = $identity; Uid = $uid; Payload = $payload; Hash = $hash }
}

function Write-ImportPlan($Transaction, $Plan, [datetime] $Now, [string] $Operator) {
    $attempt = [guid]::NewGuid()
    $testMode = $Environment -eq 'Test'
    $baseUrl = if ($testMode) { 'https://mydataapidev.aade.gr/' } else { 'https://mydatapi.aade.gr/myDATA/' }
    $scope = "$baseUrl|$($OriginalAccount.Trim())"
    $identity = $Plan.Identity
    $date = $identity.IssueDate.ToString('yyyy-MM-dd', [Globalization.CultureInfo]::InvariantCulture)
    $mark = $Plan.Target.Mark.ToString([Globalization.CultureInfo]::InvariantCulture)
    $context = ConvertTo-Json -Depth 6 -Compress -InputObject @{
        Version = 1
        Route = @{ ProviderKey = 'myDATA'; TestMode = $testMode; IssuerVat = $identity.Vat; IssuerBranch = $identity.Branch
                   CredentialProfile = $CredentialProfile.Trim(); Account = $OriginalAccount.Trim(); MyDataBaseUrl = $baseUrl }
        Identity = @{ Series = $identity.Series; AA = $identity.AA; IssueDate = $date; InvoiceType = $identity.Type }
    }
    $response = [System.Xml.XmlDocument]::new()
    $response.LoadXml('<ResponseDoc><response evidenceSource="LegacyMyDataInvoice" /></ResponseDoc>')
    $responseFields = [ordered]@{ statusCode = 'Success'; invoiceMark = $mark; invoiceUid = $Plan.Uid }
    if ($Plan.Legacy.QrCodeUrl) { $responseFields['qrUrl'] = $Plan.Legacy.QrCodeUrl }
    foreach ($key in $responseFields.Keys) {
        $element = $response.CreateElement($key)
        $element.InnerText = $responseFields[$key]
        [void] $response.DocumentElement.FirstChild.AppendChild($element)
    }
    $timestamp = $Now.ToString('o', [Globalization.CultureInfo]::InvariantCulture)
    $snapshot = ConvertTo-Json -Depth 8 -Compress -InputObject @{
        RoutingContext = $context; AttemptId = $attempt.ToString('D'); InvoiceId = $Plan.Target.Parent.ToString('D')
        Scope = $scope; RequestXml = $Plan.Legacy.RequestText; ResponseXml = $response.OuterXml
        ReconciliationUid = $Plan.Uid; ReconciliationMark = $mark; State = 'Accepted'
        StartedUtc = $timestamp; CompletedUtc = $timestamp
        LegacyAcceptanceImport = @{ LegacyMyDataInvoiceId = $Plan.Legacy.MyDataInvoiceId.ToString('D')
            ImportedBy = $Operator; ImportedAtUtc = $timestamp; LegacySentAtLocal = $Plan.Legacy.DateTimeSent.ToString('o')
            Source = 'dbo.MyDataInvoice'; LegacyStatus = 3; OperatorVerifiedInMyData = $true; LiveAADELookup = $false }
    }
    $command = New-ImportCommand $Transaction $writeEvidence @{
        '@Parent' = $Plan.Target.Parent; '@Attempt' = $attempt; '@JournalScope' = "myDATA|$scope"
        '@Payload' = $Plan.Payload; '@Hash' = $Plan.Hash; '@Now' = $Now; '@Snapshot' = $snapshot
    }
    try { [void] $command.ExecuteNonQuery() }
    finally { $command.Dispose() }
    return $attempt
}

$builder = [System.Data.SqlClient.SqlConnectionStringBuilder]::new()
$builder['Data Source'] = $Server
$builder['Initial Catalog'] = $Database
$builder['Integrated Security'] = !$SqlCredential
$builder['Application Name'] = 'ASFuelControl Legacy Direct myDATA Import'
$builder['Pooling'] = $false
$connection = [System.Data.SqlClient.SqlConnection]::new($builder.ConnectionString)
try {
    if ($SqlCredential) {
        $password = $SqlCredential.Password.Copy()
        $password.MakeReadOnly()
        $connection.Credential = [System.Data.SqlClient.SqlCredential]::new($SqlCredential.UserName, $password)
    }
    $connection.Open()
    $transaction = $connection.BeginTransaction([System.Data.IsolationLevel]::Serializable)
    try {
        $operator = Invoke-ImportScalar $transaction 'SELECT CASE WHEN DB_ID() > 4 AND DB_NAME() = @Database THEN ORIGINAL_LOGIN() END;' @{ '@Database' = $Database }
        if (!$operator -or $operator -is [DBNull]) { throw 'Select the station database rather than a system database.' }

        if ($Apply) {
            # The credit workflow locks the child before loading the original.
            $lockOrder = @($targets.Credit | Sort-Object) + @($targets.Parent | Sort-Object)
            foreach ($id in $lockOrder) {
                $resource = 'ASFuelControl.FiscalDocument:1:' + $id.ToString('N')
                $lockResult = Invoke-ImportScalar $transaction @'
DECLARE @Result int;
EXEC @Result = sys.sp_getapplock @Resource = @Name, @LockMode = 'Exclusive', @LockOwner = 'Transaction', @LockTimeout = 5000;
SELECT @Result;
'@ @{ '@Name' = $resource }
                if ($lockResult -lt 0) { throw 'An invoice is busy. No import was applied.' }
            }
        }

        $plans = @(foreach ($target in $targets) {
            try { Get-ImportPlan $transaction $target }
            catch { throw "MARK $($target.Mark) ($($target.Parent)): $($_.Exception.Message)" }
        })
        $now = [datetime]::UtcNow
        $results = @(foreach ($plan in $plans) {
            $attempt = $plan.Legacy.AttemptId
            $status = 'Preview'
            if ($attempt) { $status = 'Already imported' }
            elseif ($Apply) { $attempt = Write-ImportPlan $transaction $plan $now $operator; $status = 'Imported' }
            [pscustomobject]@{
                Database = $Database; Result = $status; ParentInvoiceId = $plan.Target.Parent; CreditInvoiceId = $plan.Target.Credit
                Mark = $plan.Target.Mark; Uid = $plan.Uid; IssuerVat = $plan.Identity.Vat; Branch = $plan.Identity.Branch
                Series = $plan.Identity.Series; Number = $plan.Identity.AA; IssueDate = $plan.Identity.IssueDate.ToString('yyyy-MM-dd')
                InvoiceType = $plan.Identity.Type; LegacySentAt = $plan.Legacy.DateTimeSent; AttemptId = $attempt; RequestSha256 = $plan.Hash
            }
        })
        if ($Apply) { $transaction.Commit() } else { $transaction.Rollback() }
        $results
    }
    catch {
        if ($transaction.Connection) { $transaction.Rollback() }
        throw
    }
    finally { $transaction.Dispose() }
}
finally { $connection.Dispose() }
