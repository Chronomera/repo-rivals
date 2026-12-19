param(
    [string]$GameDirectory = $env:REPO_GAME_DIR,
    [string[]]$Targets,
    [switch]$Fields,
    [switch]$Flow
)

$ErrorActionPreference = 'Stop'
. "$PSScriptRoot/Paths.ps1"
$game = Find-RepoGame $GameDirectory
$managed = Join-Path $game 'REPO_Data/Managed'
$core = Get-PinnedLoader
Add-Type -Path (Join-Path $core 'Mono.Cecil.dll')
if (!$Targets) {
    $Targets = @('Assembly-CSharp', 'Facepunch.Steamworks.Win64', 'Photon3Unity3D', 'PhotonRealtime', 'PhotonUnityNetworking', 'PhotonVoice.API', 'PhotonVoice', 'PhotonVoice.PUN', 'netstandard')
}

function Format-Method($Method) {
    $Method.FullName
    if (!$Flow -or !$Method.HasBody) { return }
    foreach ($instruction in $Method.Body.Instructions) {
        if ($instruction.OpCode.OperandType -eq 'InlineString') {
            '  IL_{0:x4} {1} [string omitted]' -f $instruction.Offset, $instruction.OpCode
        } else {
            "  $instruction"
        }
    }
}

foreach ($target in $Targets) {
    $parts = $target.Split(':', 2)
    $assemblyName, $typeName = if ($parts.Length -eq 2) { $parts } elseif (Test-Path (Join-Path $managed "$target.dll")) { @($target, '') } else { @('Assembly-CSharp', $target) }
    $typeName, $methodName = $typeName.Split('=', 2)
    $dll = Join-Path $managed "$assemblyName.dll"
    $assembly = [Mono.Cecil.AssemblyDefinition]::ReadAssembly($dll)
    try {
        if (!$typeName) {
            $framework = $assembly.CustomAttributes | Where-Object { $_.AttributeType.Name -eq 'TargetFrameworkAttribute' } | ForEach-Object { $_.ConstructorArguments[0].Value }
            '{0} {1} {2} SHA256 {3}' -f $assembly.Name.Name, $assembly.Name.Version, $framework, (Get-FileHash -LiteralPath $dll).Hash
            continue
        }
        $type = $assembly.MainModule.GetType($typeName)
        if (!$type) { throw "Type $typeName not found in $assemblyName." }
        if ($Fields) { $type.Fields | ForEach-Object { $_.FullName } }
        $methods = $type.Methods | Where-Object { !$methodName -or $_.Name -match "^(?:$methodName)$" }
        foreach ($method in $methods) {
            Format-Method $method
            if (!$Flow) { continue }
            # Resolve iterator implementations via attribute or their constructor reference.
            $stateMachine = $method.CustomAttributes | Where-Object { $_.AttributeType.Name -eq 'IteratorStateMachineAttribute' } | Select-Object -First 1
            $stateType = if ($stateMachine) { $stateMachine.ConstructorArguments[0].Value } elseif ($method.ReturnType.FullName -eq 'System.Collections.IEnumerator' -and $method.HasBody) {
                $method.Body.Instructions | Where-Object { $_.OpCode.Name -eq 'newobj' -and $null -ne $_.Operand.DeclaringType.DeclaringType -and $_.Operand.DeclaringType.DeclaringType.FullName -eq $type.FullName } | Select-Object -First 1 | ForEach-Object { $_.Operand.DeclaringType }
            }
            if ($stateType) {
                $stateType.Resolve().Methods | Where-Object Name -eq MoveNext | ForEach-Object { Format-Method $_ }
            }
        }
    } finally {
        $assembly.Dispose()
    }
}
