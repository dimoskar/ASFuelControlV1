# Run in 32-bit Windows PowerShell after building ASFuelControl.Windows in Release.
# Exercise the desktop transformation code on detached lines, without a site database.
$ErrorActionPreference = 'Stop'
$release = Join-Path $PSScriptRoot '../ASFuelControl.Windows/bin/Release'
$desktop = [Reflection.Assembly]::LoadFrom((Resolve-Path "$release/ASFuelControl.Windows.exe"))
$data = [Reflection.Assembly]::LoadFrom((Resolve-Path "$release/ASFuelControl.Data.dll"))
$editor = $desktop.GetType('ASFuelControl.Windows.ViewModels.InvoiceDetailsViewModel', $true)
$flags = [Reflection.BindingFlags]'Static, NonPublic'
$price = $editor.GetMethod('ApplyAuthoritativeSourcePricing', $flags)
$preserve = $editor.GetMethod('PreserveSourceFiscalAmountsWhenUnchanged', $flags)
$source = New-Object ASFuelControl.Data.InvoiceLine
$sale = New-Object ASFuelControl.Data.SalesTransaction
$sale.UnitPrice = 2.01900d
$source.SalesTransaction = $sale
$source.UnitPriceWhole = 1.62800d
$source.UnitPriceRetail = 2.01900d
$source.Volume = 120
$source.TotalPrice = 155.69d
$source.DiscountAmount = $source.DiscountAmountRetail = $source.DiscountAmountWhole = 39.67d
$target = New-Object ASFuelControl.Windows.ViewModels.InvoiceLineViewModel
$target.Volume = 120
$target.DiscountAmount = $target.DiscountAmountWhole = $target.DiscountAmountRetail = 49.20d
$price.Invoke($null, @($target.PSObject.BaseObject, $source.PSObject.BaseObject, $true, $true))
if (!$preserve.Invoke($null, @($target.PSObject.BaseObject, $source.PSObject.BaseObject, $true, $false, $true, $true, $true, $true))) {
    throw 'Full VAT-exempt credit failed to preserve the issued amounts.'
}
if ($target.UnitPrice -ne 1.628d -or $target.UnitPriceWhole -ne 1.628d -or $target.UnitPriceRetail -ne 1.628d -or
    $target.DiscountAmount -ne 39.67d -or $target.DiscountAmountWhole -ne 39.67d -or $target.DiscountAmountRetail -ne 39.67d -or
    $target.TotalPrice -ne 155.69d -or $target.VatAmount -ne 0) { throw 'Incorrect full credit amounts.' }
$source.SalesTransaction = $null
if (!$preserve.Invoke($null, @($target.PSObject.BaseObject, $source.PSObject.BaseObject, $false, $false, $false, $true, $true, $true))) {
    throw 'Full credit without a dispenser link lost its saved amounts.'
}
if ($preserve.Invoke($null, @($target.PSObject.BaseObject, $source.PSObject.BaseObject, $false, $false, $false, $true, $false, $true))) {
    throw 'An explicit discount edit was overwritten.'
}
$target.Volume = 60
if ($preserve.Invoke($null, @($target.PSObject.BaseObject, $source.PSObject.BaseObject, $false, $false, $false, $true, $true, $true))) {
    throw 'A partial credit inherited the full discount.'
}
$source.SalesTransaction = $sale
$source.VatPercentage = 24
$source.VatAmount = 37.37d
$price.Invoke($null, @($target.PSObject.BaseObject, $source.PSObject.BaseObject, $true, $true))
if ($target.UnitPriceRetail -ne 2.019d) { throw 'Taxable credit lost its original price basis.' }
Write-Output 'PASS full VAT-exempt credit, detached source, discount edit, partial credit and taxable price'
