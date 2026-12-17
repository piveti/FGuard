[CmdletBinding()]
param([switch]$IncludePolicySummary)

# Read-only inventory. Does not install services, change policies or request elevation.
$ErrorActionPreference = 'Stop'
$version = Get-ItemProperty -LiteralPath 'HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion'
$report = [ordered]@{
    Product = $version.ProductName
    Edition = $version.EditionID
    DisplayVersion = $version.DisplayVersion
    Build = "$($version.CurrentBuildNumber).$($version.UBR)"
    Architecture = [System.Runtime.InteropServices.RuntimeInformation]::OSArchitecture.ToString()
    Services = @(
        foreach ($name in @('AppIDSvc', 'FGuard')) {
            $service = Get-Service -Name $name -ErrorAction SilentlyContinue
            @{ Name = $name; Status = if ($service) { $service.Status.ToString() } else { 'Unavailable' } }
        }
    )
}
if ($IncludePolicySummary) {
    foreach ($scope in @('Local', 'Effective')) {
        try {
            $xml = if ($scope -eq 'Local') { Get-AppLockerPolicy -Local -Xml }
                else { Get-AppLockerPolicy -Effective -Xml }
            $policy = [xml]$xml
            $report["Policy$scope"] = @($policy.AppLockerPolicy.RuleCollection | ForEach-Object {
                @{ Type = $_.Type; EnforcementMode = $_.EnforcementMode }
            })
        } catch { $report["Policy$scope"] = 'Unavailable' }
    }
}
$report | ConvertTo-Json -Depth 5
