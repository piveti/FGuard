[CmdletBinding()]
param(
    [string]$Runtime = 'win-x64',
    [string]$RuntimeVersion = '',
    [string]$OfflineSource = '',
    [switch]$SelfContained,
    [switch]$Force
)

$ErrorActionPreference = 'Stop'
$repo = Split-Path -Parent $PSScriptRoot
$output = Join-Path $repo 'artifacts\installer\FGuard-Setup.exe'
if ((Test-Path -LiteralPath $output) -and !$Force) {
    throw 'O instalador já existe. Use -Force para substituí-lo.'
}
$tempRoot = [IO.Path]::GetFullPath([IO.Path]::GetTempPath()).TrimEnd([IO.Path]::DirectorySeparatorChar)
$stage = [IO.Path]::GetFullPath((Join-Path $tempRoot ('FGuard-package-' + [guid]::NewGuid().ToString('N'))))
if ([IO.Path]::GetDirectoryName($stage) -ne $tempRoot -or
    ![IO.Path]::GetFileName($stage).StartsWith('FGuard-package-')) { throw 'Área temporária inválida.' }
New-Item -ItemType Directory -Path $stage | Out-Null
try {
    $payload = Join-Path $stage 'payload'
    New-Item -ItemType Directory -Path $payload | Out-Null
    $options = @('-c', 'Release', '-r', $Runtime, '--self-contained', $SelfContained.IsPresent.ToString().ToLowerInvariant(), '-p:OfflineBuild=false', '-p:UseWpfUi=true', '-p:DebugType=None')
    if ($RuntimeVersion) { $options += "-p:RuntimeFrameworkVersion=$RuntimeVersion" }
    if ($OfflineSource) { $options += @('--source', $OfflineSource) }
    foreach ($part in @('App', 'Worker', 'Recovery')) {
        & dotnet publish (Join-Path $repo "FGuard.$part\FGuard.$part.csproj") @options -o (Join-Path $payload $part)
        if ($LASTEXITCODE -ne 0) { throw "Falha ao publicar $part." }
    }
    $support = Join-Path $payload 'Support'
    New-Item -ItemType Directory -Path $support | Out-Null
    foreach ($file in @('Initialize-Storage.ps1', 'Install-Service.ps1', 'Inspect-ValidationEnvironment.ps1')) {
        Copy-Item -LiteralPath (Join-Path $PSScriptRoot $file) -Destination $support
    }
    Copy-Item -LiteralPath (Join-Path $repo 'docs\validacao-2.6.md') -Destination $support
    $zip = Join-Path $stage 'payload.zip'
    [IO.Compression.ZipFile]::CreateFromDirectory($payload, $zip, [IO.Compression.CompressionLevel]::Optimal, $false)
    $setupOut = Join-Path $stage 'setup'
    $setupOptions = @('-p:PublishSingleFile=true', '-p:IncludeNativeLibrariesForSelfExtract=true',
        '-p:EnableCompressionInSingleFile=false', '-p:EnableSingleFileAnalyzer=false', "-p:PayloadPath=$zip")
    & dotnet publish (Join-Path $repo 'FGuard.Setup\FGuard.Setup.csproj') @options @setupOptions -o $setupOut
    if ($LASTEXITCODE -ne 0) { throw 'Falha ao compilar o instalador.' }
    $exe = Join-Path $setupOut 'FGuard-Setup.exe'
    if (!(Test-Path -LiteralPath $exe -PathType Leaf)) { throw 'Executável ausente.' }
    New-Item -ItemType Directory -Force -Path (Split-Path -Parent $output) | Out-Null
    Copy-Item -LiteralPath $exe -Destination $output -Force:$Force
    Get-Item -LiteralPath $output | Select-Object FullName, Length
    Get-FileHash -LiteralPath $output -Algorithm SHA256
}
finally {
    if ([IO.Directory]::Exists($stage) -and
        [IO.Path]::GetDirectoryName($stage) -eq $tempRoot -and
        [IO.Path]::GetFileName($stage).StartsWith('FGuard-package-')) {
        Remove-Item -LiteralPath $stage -Recurse -Force
    }
}
