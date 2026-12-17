$ErrorActionPreference = 'Stop'
# Load only pure functions. Never execute the policy script.
$source = Join-Path $PSScriptRoot '..\FGuard.Worker\Reconcile.ps1'
$tokens = $null; $errors = $null
$ast = [Management.Automation.Language.Parser]::ParseFile($source,[ref]$tokens,[ref]$errors)
if ($errors.Count) { throw ($errors | Out-String) }
foreach ($name in @('Hash-Text','Is-Owned','Assert-Backup','Assert-PolicyVersion')) {
    $fn = $ast.Find({ param($n) $n -is [Management.Automation.Language.FunctionDefinitionAst] -and $n.Name -eq $name }, $true)
    if (!$fn) { throw "Função ausente: $name" }
    . ([scriptblock]::Create($fn.Extent.Text))
}
function Check([bool]$ok, [string]$name) {
    if (!$ok) { throw "FAIL: $name" }
    Write-Output "PASS: $name"
}
function Rejects([scriptblock]$operation) {
    try { & $operation; return $false } catch { return $true }
}
$id = [guid]::NewGuid().ToString()
$doc = [xml]("<AppLockerPolicy><RuleCollection Type='Exe'><FilePathRule Id='{$id}' Name='FGuard.Managed.$id' Description='FGuard managed rule v1' Action='Deny'/><FilePathRule Id='{00000000-0000-0000-0000-000000000001}' Name='Corporate' Description='' Action='Deny'/></RuleCollection></AppLockerPolicy>")
$nodes = @($doc.AppLockerPolicy.RuleCollection.ChildNodes)
Check (Is-Owned $nodes[0]) 'Reconhece regra FGuard'
Check (!(Is-Owned $nodes[1])) 'Preserva regra externa'
foreach ($node in $nodes) { if (Is-Owned $node) { [void]$node.ParentNode.RemoveChild($node) } }
Check ($doc.AppLockerPolicy.RuleCollection.ChildNodes.Count -eq 1) 'Remoção seletiva em XML simulado'
$policy = $doc.OuterXml
Assert-Backup @{policy=$policy; hash=(Hash-Text $policy)}
Check (Rejects { Assert-Backup @{policy=$policy; hash='invalid'} }) 'Backup inválido rejeitado'
Assert-PolicyVersion $policy $policy
Check (Rejects { Assert-PolicyVersion $policy ($policy + 'changed') }) 'Alteração concorrente rejeitada'
# Simulated failed write: the original policy remains unchanged.
$fake = @{ policy=$policy }
try {
    Assert-PolicyVersion $policy $fake.policy
    throw 'Falha simulada antes da gravação'
} catch {}
Check ($fake.policy -eq $policy) 'Falha simulada preserva política'

