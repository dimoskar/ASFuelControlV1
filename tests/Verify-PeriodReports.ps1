# Run in 32-bit Windows PowerShell after building ASFuelControl.Windows in Release.
param([string]$OutputDirectory)
$ErrorActionPreference = 'Stop'
$bin = Join-Path $PSScriptRoot '..\ASFuelControl.Windows\bin\Release'
foreach ($name in 'Telerik.Reporting','ASFuelControl.Common','ASFuelControl.Data','ASFuelControl.Reports') {
    $assembly = [Reflection.Assembly]::LoadFrom((Join-Path $bin "$name.dll"))
}
$load = $assembly.GetType('ASFuelControl.Reports.PeriodReportData').GetMethod('Load')
$constructor = $assembly.GetType('ASFuelControl.Reports.PeriodReport').GetConstructors()[0]
$instance = 'PeriodReports_' + [guid]::NewGuid().ToString('N')
$created = $false
try {
    SqlLocalDB.exe create $instance | Out-Null
    if ($LASTEXITCODE) { throw 'Could not create the isolated test instance.' }
    $created = $true
    SqlLocalDB.exe start $instance | Out-Null
    $cs = "Data Source=(localdb)\$instance;Initial Catalog=tempdb;Integrated Security=True;Connect Timeout=15"
    $cx = New-Object Data.SqlClient.SqlConnection $cs
    $cx.Open()
    $cmd = $cx.CreateCommand()
    $cmd.CommandText = @'
CREATE TABLE dbo.[Option] (OptionId uniqueidentifier DEFAULT NEWID(), OptionKey nvarchar(100), OptionValue ntext, Description nvarchar(100));
INSERT dbo.[Option] (OptionKey, OptionValue) VALUES ('CompanyName',N'Δοκιμαστικό πρατήριο'), ('CompanyTIN','000000000'),
 ('CompanyTaxOffice',N'ΑΘΗΝΩΝ'),('CompanyAddress',N'Οδός Δοκιμής 12'),('CompanyCity',N'Αθήνα'),('CompanyPostalCode','10000'),
 ('CompanyOccupation',N'Πρατήριο υγρών καυσίμων'),('CompanyPhone','2100000000');
CREATE TABLE dbo.InvoiceType (InvoiceTypeId int, Description nvarchar(100), TransactionType int, IsInternal bit, TransactionSign int, IsCancelation bit);
CREATE TABLE dbo.Invoice (InvoiceId int, InvoiceTypeId int, Number int, TransactionDate datetime, TraderId uniqueidentifier, VehicleId int, VehiclePlateNumber nvarchar(50), IsEuromat bit);
CREATE TABLE dbo.InvoiceLine (InvoiceLineId int IDENTITY, InvoiceId int, FuelTypeId uniqueidentifier, Volume decimal(18,3), TotalPrice decimal(18,2), VatAmount decimal(18,2), VatPercentage decimal(18,2), UnitPrice decimal(18,5), DiscountAmount decimal(18,2));
CREATE TABLE dbo.InvoiceRelation (ParentInvoiceId int, RelationType int);
CREATE TABLE dbo.Trader (TraderId uniqueidentifier, Name nvarchar(100), TaxRegistrationNumber nvarchar(40));
CREATE TABLE dbo.Vehicle (VehicleId int, PlateNumber nvarchar(20));
CREATE TABLE dbo.FuelType (FuelTypeId uniqueidentifier, Name nvarchar(80));
DECLARE @fuel uniqueidentifier=NEWID(), @other uniqueidentifier=NEWID(), @customer uniqueidentifier=NEWID();
INSERT dbo.FuelType VALUES (@fuel,'Diesel'),(@other,N'ΑΜΟΛΥΒΔΗ 95');
INSERT dbo.Trader VALUES (@customer,N'ΕΤΑΙΡΕΙΑ ΔΟΚΙΜΑΣΤΙΚΩΝ ΣΥΝΑΛΛΑΓΩΝ','012345678');
INSERT dbo.InvoiceType VALUES (1,N'Τιμολόγιο Πωλήσεων',0,NULL,1,0),(2,N'Πιστωτικό Δελτίο Λιανικών',0,0,0,0),
 (3,N'Εσωτερικό',0,1,1,0),(4,N'Αγορά',1,0,1,0),(5,N'Απόδειξη Εσόδου',0,0,NULL,0),(6,N'Πιστωτικό',0,0,-1,0);
INSERT dbo.Invoice VALUES (1,1,301,'20241201',@customer,NULL,'ABC 1234',NULL),(2,2,101,'20241201',NULL,NULL,NULL,0),
 (3,3,200,'20241201',@customer,NULL,NULL,0),(4,4,201,'20241201',@customer,NULL,NULL,0),
 (5,5,401,'20241201',@customer,NULL,NULL,1),(6,5,402,'20241201',@customer,NULL,NULL,0),
 (7,5,403,'20241231 23:59:59.997',NULL,NULL,NULL,0),(8,1,302,'20250101',@customer,NULL,NULL,0),
 (9,6,102,'20241202',NULL,NULL,NULL,0);
INSERT dbo.InvoiceRelation VALUES (6,1),(1,2);
INSERT dbo.InvoiceLine SELECT InvoiceId,@fuel,10,12.40,2.40,24,1.24,0 FROM dbo.Invoice;
INSERT dbo.InvoiceLine VALUES (1,@other,20,23.56,4.56,24,1.24,1.24);
'@
    $null = $cmd.ExecuteNonQuery()
    [ASFuelControl.Data.DatabaseModel]::CurrentUserId = [guid]::NewGuid()
    [ASFuelControl.Data.Implementation.OptionHandler]::ConnectionString = $cs
    $first = [datetime]'2024-12-01'
    $last = [datetime]'2024-12-31'
    $daily = $load.Invoke($null,@($cs,$false,$first,$last,$null,$null))
    $wholesale = $load.Invoke($null,@($cs,$true,$first,$last,$null,$null))
    if ($daily.Rows.Count -ne 5 -or $daily.Compute('Sum(Amount)','') -ne 23.56 -or $daily.Compute('Sum(Litres)','') -ne 20) { throw 'Incorrect outflow filters or credit signs' }
    if ($wholesale.Rows.Count -ne 4 -or $wholesale.Compute('Sum(Amount)','') -ne 60.76) { throw 'Incorrect wholesale filters' }
    $cmd.CommandText = "SELECT FuelTypeId FROM dbo.FuelType WHERE Name <> 'Diesel'"
    $fuel = $cmd.ExecuteScalar()
    $cmd.CommandText = 'SELECT TraderId FROM dbo.Trader'
    $trader = $cmd.ExecuteScalar()
    $filtered = $load.Invoke($null,@($cs,$true,$first,$first,$fuel,$trader))
    if ($filtered.Rows.Count -ne 1 -or $filtered.Rows[0].Price -ne 1 -or $filtered.Rows[0].Discount -ne 1 -or $filtered.Rows[0].Net -ne 20) { throw 'Incorrect wholesale price, discount or fuel filter' }
    $empty = $load.Invoke($null,@($cs,$true,$first,$last,$null,[guid]::NewGuid()))
    if ($empty.Rows.Count) { throw 'Incorrect customer filter' }

    # Exercise repeated page headers, multiple invoices per type, and non-terminating pre-VAT unit prices.
    $cmd.CommandText = @'
DECLARE @n int = 0;
WHILE @n < 60
BEGIN
    INSERT dbo.Invoice SELECT 20+@n,1,500+@n,DATEADD(day,@n/2,'20241201'),TraderId,NULL,'ABC 1234',0 FROM dbo.Trader;
    INSERT dbo.InvoiceLine SELECT 20+@n,FuelTypeId,10,17.48,3.38,24,1.748,0 FROM dbo.FuelType WHERE Name='Diesel';
    SET @n = @n + 1;
END
'@
    $null = $cmd.ExecuteNonQuery()
    $wholesale = $load.Invoke($null,@($cs,$true,$first,$last,$null,$null))
    if ($wholesale.Rows.Count -ne 64 -or $wholesale.Compute('Sum(Amount)','') -ne 1109.56) { throw 'Incorrect multi-page register' }
    $month = $load.Invoke($null,@($cs,$false,$first,$last,$null,$null))
    if ($month.Compute('Sum(Movements)','') -ne 65 -or $month.Compute('Sum(Amount)','') -ne 1072.36) { throw 'Incorrect monthly summary' }
    foreach ($file in 'outflows','wholesale','month') {
        $isWholesale = $file -eq 'wholesale'
        if ($isWholesale) {
            $data = $wholesale
            $title = 'Παραστατικά Χονδρικής'
            $criteria = 'Όλα τα καύσιμα'
        } else {
            $data = $daily
            if ($file -eq 'month') { $data = $month }
            $title = 'Εκροές Περιόδου'
            $criteria = ''
        }
        $report = $constructor.Invoke(@($data,$title,$first,$last,$isWholesale,$criteria))
        try {
            $processor = New-Object Telerik.Reporting.Processing.ReportProcessor
            $source = New-Object Telerik.Reporting.InstanceReportSource
            $source.ReportDocument = $report
            $result = $processor.RenderReport('PDF',$source,$null)
            if ($result.HasErrors -or !$result.DocumentBytes.Length) { throw ($result.Errors -join ' ') }
            if ($OutputDirectory) {
                [IO.File]::WriteAllBytes((Join-Path $OutputDirectory "$file.pdf"),$result.DocumentBytes)
            }
        } finally {
            $report.Dispose()
        }
    }
    Write-Output 'Period report filters, credit signs, amounts and PDF rendering passed.'
} finally {
    if ($cx) { $cx.Dispose() }
    if ($created) {
        SqlLocalDB.exe stop $instance -k | Out-Null
        SqlLocalDB.exe delete $instance | Out-Null
    }
}
