param([string]$IndexPath)

$ErrorActionPreference = 'Stop'
$indexUrl = 'https://thunderstore.io/c/repo/api/v1/package/'
$index = if ($IndexPath) {
    Get-Content -LiteralPath $IndexPath -Raw
} else {
    (Invoke-WebRequest -Uri $indexUrl -UseBasicParsing -TimeoutSec 60).Content
}

$packages = ConvertFrom-Json -InputObject $index
$clientSide = @($packages | Where-Object {
    $_.categories -contains 'Client-side' -and $_.categories -notcontains 'Server-side'
})
if (!$clientSide.Count -or ($clientSide | Where-Object full_name -NotMatch '^[a-zA-Z0-9_]+-[a-zA-Z0-9_]+$')) {
    throw 'The Thunderstore index did not contain valid client-side package names.'
}

[string[]]$names = @($clientSide | Select-Object -ExpandProperty full_name -Unique)
[Array]::Sort($names, [StringComparer]::OrdinalIgnoreCase)
$output = Join-Path $PSScriptRoot '../src/Rivals.Plugin/ClientSidePackages.txt'
$header = "# Thunderstore R.E.P.O. packages tagged Client-side without Server-side."
[IO.File]::WriteAllLines($output, [string[]](@($header) + $names))
Write-Output "Recorded $($names.Length) client-side packages."
