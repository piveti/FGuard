$ErrorActionPreference = 'Stop'
[Console]::InputEncoding = New-Object System.Text.UTF8Encoding($false)
[Console]::OutputEncoding = New-Object System.Text.UTF8Encoding($false)
try {
    $request = [Console]::In.ReadToEnd() | ConvertFrom-Json
    $store = Join-Path ([Environment]::GetFolderPath('CommonApplicationData')) 'FGuard'
    $trusted = @('S-1-5-18','S-1-5-32-544','S-1-5-80-956008885-3418522649-1831038044-1853292631-2271478464')
    $identity = [Security.Principal.WindowsIdentity]::GetCurrent()
    $principal = New-Object Security.Principal.WindowsPrincipal($identity)
    if (!$principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) { throw 'Exige administrador.' }
    foreach ($item in @((Get-Item -LiteralPath $store)) + @(Get-ChildItem -LiteralPath $store -Force -Recurse)) {
        if ($item.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw 'Ponto de nova análise no armazenamento.' }
        $acl = Get-Acl -LiteralPath $item.FullName
        if ($acl.GetOwner([Security.Principal.SecurityIdentifier]).Value -notin $trusted) { throw 'Proprietário inseguro.' }
        foreach ($ace in $acl.GetAccessRules($true,$true,[Security.Principal.SecurityIdentifier])) {
            $danger = [Security.AccessControl.FileSystemRights]::Write -bor [Security.AccessControl.FileSystemRights]::Delete -bor [Security.AccessControl.FileSystemRights]::DeleteSubdirectoriesAndFiles -bor [Security.AccessControl.FileSystemRights]::ChangePermissions -bor [Security.AccessControl.FileSystemRights]::TakeOwnership
            if ($ace.AccessControlType -eq 'Allow' -and ($ace.FileSystemRights -band $danger) -and $ace.IdentityReference.Value -notin $trusted) { throw 'Armazenamento gravável por usuário não autorizado.' }
        }
    }
    function Read-Policy { return [string](Get-AppLockerPolicy -Local -Xml) }
    function Hash-Text([string]$value) {
        $sha = [Security.Cryptography.SHA256]::Create()
        try { return [BitConverter]::ToString($sha.ComputeHash([Text.Encoding]::UTF8.GetBytes($value))).Replace('-','') }
        finally { $sha.Dispose() }
    }
    function Is-Owned($node) {
        if ($node.LocalName -ne 'FilePathRule' -or $node.Description -ne 'FGuard managed rule v1' -or $node.Action -ne 'Deny') { return $false }
        $id = [guid]::Empty
        return ($node.Name -match '^FGuard\.Managed\.([0-9a-fA-F-]{36})$' -and [guid]::TryParse($Matches[1],[ref]$id) -and ([guid]$node.Id -eq $id))
    }
    function Assert-Backup($backup) {
        if (!$backup.policy -or (Hash-Text $backup.policy) -ne $backup.hash) { throw 'Hash do backup inválido.' }
        $document = New-Object Xml.XmlDocument
        $document.XmlResolver = $null
        $document.LoadXml($backup.policy)
        if ($document.DocumentElement.Name -ne 'AppLockerPolicy') { throw 'Documento de política inválido.' }
    }
    function Assert-PolicyVersion([string]$expected, [string]$current) {
        if ((Hash-Text $expected) -ne (Hash-Text $current)) { throw 'Política alterada por outro administrador. Operação cancelada.' }
    }
    function Validate-Target([string]$raw, [string]$sid) {
        $null = New-Object Security.Principal.SecurityIdentifier($sid)
        if ($sid -notmatch '^S-1-5-21-\d+-\d+-\d+-\d+$' -and $sid -notmatch '^S-1-12-1-\d+-\d+-\d+-\d+$') { throw 'SID de usuário inválido.' }
        if (![IO.Path]::IsPathRooted($raw) -or $raw -match '[*?%]' -or $raw.StartsWith('\\')) { throw 'Caminho inválido.' }
        $path = [IO.Path]::GetFullPath($raw)
        $win = [Environment]::GetFolderPath('Windows').TrimEnd('\') + '\'
        $guard = (Split-Path -Parent $PSScriptRoot).TrimEnd('\') + '\'
        if ($path.StartsWith($win,[StringComparison]::OrdinalIgnoreCase) -or $path.StartsWith($guard,[StringComparison]::OrdinalIgnoreCase) -or $path.StartsWith($store.TrimEnd('\') + '\',[StringComparison]::OrdinalIgnoreCase) -or ![IO.File]::Exists($path) -or ! $path.EndsWith('.exe',[StringComparison]::OrdinalIgnoreCase)) { throw 'Executável protegido ou inválido.' }
        $item = Get-Item -LiteralPath $path
        while ($item) {
            if ($item.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw 'Ponto de nova análise no caminho.' }
            if ($item -is [IO.FileInfo]) { $item = $item.Directory } else { $item = $item.Parent }
        }
        $stream = [IO.File]::OpenRead($path)
        try {
            if ($stream.ReadByte() -ne 0x4D -or $stream.ReadByte() -ne 0x5A) { throw 'Arquivo sem cabeçalho executável.' }
        } finally { $stream.Dispose() }
        $null = Get-Acl -LiteralPath $path
        return $path
    }
    $before = Read-Policy
    $xml = New-Object Xml.XmlDocument
    $xml.XmlResolver = $null
    $xml.LoadXml($before)
    $collection = $xml.SelectSingleNode("/AppLockerPolicy/RuleCollection[@Type='Exe']")
    $owned = @()
    if ($collection) { $owned = @($collection.ChildNodes | Where-Object { Is-Owned $_ }) }
    $action = [string]$request.action
    if ($action -eq 'list') {
        @{status='Consulta concluída.'; policy=$before; owned=@($owned | ForEach-Object { $_.OuterXml }); events=@()} | ConvertTo-Json -Depth 6 -Compress
        exit 0
    }
    if ($action -notin @('sync','remove','restore')) { throw 'Operação inválida.' }
    if ((Get-CimInstance Win32_ComputerSystem).PartOfDomain) { throw 'Alterações recusadas em máquina de domínio. Consulte o administrador.' }
    if (!$collection) {
        if ($action -eq 'remove') { @{status='Nenhuma regra FGuard encontrada.'; events=@()} | ConvertTo-Json -Compress; exit 0 }
        throw 'Coleção Exe ausente.'
    }
    $desired = @()
    if ($action -eq 'sync') {
        $desired = @($request.rules | Where-Object { $_ })
        if ($desired.Count -gt 0) {
            if ($collection.EnforcementMode -ne 'Enabled') { throw 'Coleção Exe precisa estar habilitada.' }
            $baseline = @($collection.FilePathRule | Where-Object { $_.Action -eq 'Allow' -and $_.UserOrGroupSid -eq 'S-1-1-0' -and $_.Conditions.FilePathCondition.Path -eq '*' })
            if (!$baseline.Count) { throw 'Base local Allow Everyone * ausente.' }
        }
        foreach ($r in $desired) {
            $null = [guid]::Parse($r.Id)
            $null = Validate-Target $r.ExecutablePath $r.UserSid
        }
    }
    if ($action -eq 'restore') {
        $backupPath = [IO.Path]::GetFullPath([string]$request.backup)
        if ([IO.Path]::GetDirectoryName($backupPath) -ne $store -or ! $backupPath.EndsWith('.policy.json')) { throw 'Backup fora do armazenamento.' }
        $backup = Get-Content -LiteralPath $backupPath -Raw -Encoding UTF8 | ConvertFrom-Json
        Assert-Backup $backup
        $saved = New-Object Xml.XmlDocument
        $saved.XmlResolver = $null
        $saved.LoadXml($backup.policy)
        $savedOwn = @($saved.SelectNodes("/AppLockerPolicy/RuleCollection[@Type='Exe']/*") | Where-Object { Is-Owned $_ })
        if ($savedOwn.Count -gt 0) {
            $baseline = @($collection.FilePathRule | Where-Object { $_.Action -eq 'Allow' -and $_.UserOrGroupSid -eq 'S-1-1-0' -and $_.Conditions.FilePathCondition.Path -eq '*' })
            if ($collection.EnforcementMode -ne 'Enabled' -or !$baseline.Count) { throw 'Coleção atual sem base segura para restauração.' }
        }
        foreach ($node in $savedOwn) { $null = Validate-Target $node.Conditions.FilePathCondition.Path $node.UserOrGroupSid }
    }
    foreach ($node in $owned) { [void]$collection.RemoveChild($node) }
    if ($action -eq 'restore') {
        foreach ($node in $savedOwn) {
            if ($xml.SelectSingleNode("//*[@Id='$($node.Id)']")) { throw 'Colisão de identificador.' }
            [void]$collection.AppendChild($xml.ImportNode($node,$true))
        }
    }
    foreach ($r in $desired) {
        $id = ([guid]$r.Id).ToString()
        if ($xml.SelectSingleNode("//*[@Id='{$id}']")) { throw 'Colisão de identificador.' }
        $node = $xml.CreateElement('FilePathRule')
        $node.SetAttribute('Id','{' + $id + '}')
        $node.SetAttribute('Name','FGuard.Managed.' + $id)
        $node.SetAttribute('Description','FGuard managed rule v1')
        $node.SetAttribute('UserOrGroupSid',[string]$r.UserSid)
        $node.SetAttribute('Action','Deny')
        $conditions = $xml.CreateElement('Conditions')
        $condition = $xml.CreateElement('FilePathCondition')
        $condition.SetAttribute('Path',(Validate-Target $r.ExecutablePath $r.UserSid))
        [void]$conditions.AppendChild($condition)
        [void]$node.AppendChild($conditions)
        [void]$collection.AppendChild($node)
    }
    $backupFile = $null
    if ((Hash-Text $xml.OuterXml) -ne (Hash-Text $before)) {
        $backupFile = Join-Path $store ((Get-Date -Format 'yyyyMMddTHHmmssfffffffZ') + '-' + [guid]::NewGuid() + '.policy.json')
        @{policy=$before; hash=(Hash-Text $before)} | ConvertTo-Json -Compress | Set-Content -LiteralPath $backupFile -Encoding UTF8
        $check = Get-Content -LiteralPath $backupFile -Raw -Encoding UTF8 | ConvertFrom-Json
        Assert-Backup $check
        $temp = Join-Path $store (([guid]::NewGuid().ToString()) + '.xml')
        try {
            $xml.Save($temp)
            Assert-PolicyVersion $before (Read-Policy)
            Set-AppLockerPolicy -XmlPolicy $temp
            $after = [xml](Read-Policy)
            $actual = @($after.SelectNodes("/AppLockerPolicy/RuleCollection[@Type='Exe']/*") | Where-Object { Is-Owned $_ })
            $expected = $desired.Count
            if ($action -eq 'restore') { $expected = $savedOwn.Count }
            if ($actual.Count -ne $expected) { throw 'Verificação da política falhou. Use a recuperação.' }
        } finally { if (Test-Path -LiteralPath $temp) { Remove-Item -LiteralPath $temp -Force } }
    }
    $events = @()
    foreach ($event in @(Get-WinEvent -FilterHashtable @{LogName='Microsoft-Windows-AppLocker/EXE and DLL'; Id=8003,8004} -MaxEvents 100 -ErrorAction SilentlyContinue)) {
        if (!$event) { continue }
        $ev = [xml]$event.ToXml()
        $data = @{}
        foreach ($item in $ev.Event.EventData.Data) { $data[[string]$item.Name] = [string]$item.'#text' }
        $name = [string]$data['RuleName']
        if ($name.StartsWith('FGuard.Managed.')) {
            $events += @{key='applocker:' + $event.RecordId + ':' + $event.TimeCreated.ToUniversalTime().Ticks; id=$name.Substring(15); kind=if ($event.Id -eq 8004) {'Block'} else {'Audit'}}
        }
    }
    @{status='Política local verificada.'; backup=$backupFile; events=@($events)} | ConvertTo-Json -Depth 6 -Compress
} catch { [Console]::Error.WriteLine($_.Exception.Message); exit 1 }

