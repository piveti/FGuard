#Requires -RunAsAdministrator
param(
    [Parameter(Mandatory=$true)][string]$WorkerDirectory,
    [switch]$Enforce
)
$ErrorActionPreference = 'Stop'
$dir = [IO.Path]::GetFullPath($WorkerDirectory).TrimEnd('\')
$programFiles = [Environment]::GetFolderPath('ProgramFiles').TrimEnd('\') + '\'
if (!$dir.StartsWith($programFiles, [StringComparison]::OrdinalIgnoreCase)) {
    throw 'Publish the worker into an administrator-protected directory under Program Files first.'
}
$exe = Join-Path $dir 'FGuard.Worker.exe'
if (!(Test-Path -LiteralPath $exe -PathType Leaf) -or !(Test-Path -LiteralPath (Join-Path $dir 'Reconcile.ps1'))) {
    throw 'Published executable or Reconcile.ps1 missing.'
}
if (Get-Service -Name FGuard -ErrorAction SilentlyContinue) { throw 'FGuard service already exists.' }
$store = Join-Path ([Environment]::GetFolderPath('CommonApplicationData')) 'FGuard'
if (!(Test-Path -LiteralPath $store)) { throw 'Run Initialize-Storage.ps1 first.' }
$binary = '"' + $exe + '"'
if ($Enforce) { $binary += ' --enforce' }
New-Service -Name FGuard -DisplayName 'FGuard' -BinaryPathName $binary -StartupType Manual | Out-Null
Write-Output 'Service registered, not started. Review configuration before starting it.'
