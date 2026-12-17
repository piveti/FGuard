#Requires -RunAsAdministrator
$ErrorActionPreference = 'Stop'
$path = Join-Path ([Environment]::GetFolderPath('CommonApplicationData')) 'FGuard'
if (Test-Path -LiteralPath $path) {
    throw 'FGuard storage already exists. Back up and review its contents and permissions before initializing a fresh store.'
}
$acl = New-Object System.Security.AccessControl.DirectorySecurity
$acl.SetAccessRuleProtection($true, $false)
$admins = New-Object System.Security.Principal.SecurityIdentifier('S-1-5-32-544')
$system = New-Object System.Security.Principal.SecurityIdentifier('S-1-5-18')
$acl.SetOwner($admins)
foreach ($sid in @($admins, $system)) {
    $rule = New-Object System.Security.AccessControl.FileSystemAccessRule(
        $sid, 'FullControl', 'ContainerInherit,ObjectInherit', 'None', 'Allow')
    $acl.AddAccessRule($rule)
}
[System.IO.Directory]::CreateDirectory($path, $acl) | Out-Null
Write-Output "Protected storage created: $path"
