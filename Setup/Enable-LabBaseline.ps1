#Requires -RunAsAdministrator
[CmdletBinding(SupportsShouldProcess=$true, ConfirmImpact='High')]
param()
$ErrorActionPreference = 'Stop'
$store = Join-Path ([Environment]::GetFolderPath('CommonApplicationData')) 'FGuard'
if (!(Test-Path -LiteralPath $store)) { throw 'Initialize protected storage first.' }
if ((Get-CimInstance Win32_ComputerSystem).PartOfDomain) { throw 'Domain joined computers are not supported.' }
if ((Get-Service AppIDSvc).Status -ne 'Running') { throw 'Application Identity must be running. Configure it in the test VM first.' }
$original = Get-AppLockerPolicy -Local -Xml
$xml = [xml]$original
foreach ($c in @($xml.AppLockerPolicy.RuleCollection)) {
    if ($c.ChildNodes.Count -gt 0) { throw 'Existing AppLocker rules found. Review them manually; this lab script will not replace them.' }
}
$backup = Join-Path $store ('baseline-before-' + (Get-Date -Format 'yyyyMMdd-HHmmss') + '.xml')
if (!$PSCmdlet.ShouldProcess('Local AppLocker policy', 'Back up and enable an allow-all executable baseline for a disposable test VM')) { return }
[IO.File]::WriteAllText($backup, $original)
$c = $xml.AppLockerPolicy.RuleCollection | Where-Object { $_.Type -eq 'Exe' }
if (!$c) {
    $c = $xml.CreateElement('RuleCollection')
    $c.SetAttribute('Type', 'Exe')
    [void]$xml.AppLockerPolicy.AppendChild($c)
}
$c.SetAttribute('EnforcementMode', 'Enabled')
$rule = $xml.CreateElement('FilePathRule')
$rule.SetAttribute('Id', '{' + [guid]::NewGuid().ToString() + '}')
$rule.SetAttribute('Name', 'FGuard lab baseline - allow all')
$rule.SetAttribute('Description', 'Disposable test VM only')
$rule.SetAttribute('UserOrGroupSid', 'S-1-1-0')
$rule.SetAttribute('Action', 'Allow')
$conditions = $xml.CreateElement('Conditions')
$condition = $xml.CreateElement('FilePathCondition')
$condition.SetAttribute('Path', '*')
[void]$conditions.AppendChild($condition)
[void]$rule.AppendChild($conditions)
[void]$c.AppendChild($rule)
$temp = Join-Path $store ('baseline-' + [guid]::NewGuid() + '.xml')
try {
    $xml.Save($temp)
    Set-AppLockerPolicy -XmlPolicy $temp
    Write-Output "Baseline applied. Original policy backup: $backup"
} finally {
    if (Test-Path -LiteralPath $temp) { Remove-Item -LiteralPath $temp -Force }
}
