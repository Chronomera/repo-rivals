param(
    [string]$GameDirectory = $env:REPO_GAME_DIR,
    [string]$RivalsPublicPoolOrigin = '',
    [switch]$DownloadDependencies
)

$ErrorActionPreference = 'Stop'
. "$PSScriptRoot/Paths.ps1"

function Write-VerifiedPackage([string]$Zip, [System.Collections.IDictionary]$Files) {
    $pending = Join-Path (Split-Path -Parent $Zip) ('.' + [Guid]::NewGuid().ToString('N') + '.zip')
    try {
        $archive = [IO.Compression.ZipFile]::Open($pending, [IO.Compression.ZipArchiveMode]::Create)
        try {
            foreach ($file in $Files.GetEnumerator()) {
                [void][IO.Compression.ZipFileExtensions]::CreateEntryFromFile($archive, $file.Value, $file.Key)
            }
        } finally { $archive.Dispose() }
        $archive = [IO.Compression.ZipFile]::OpenRead($pending)
        try {
            $entries = @($archive.Entries | ForEach-Object FullName | Sort-Object)
            if (Compare-Object $entries @($Files.Keys | Sort-Object)) { throw 'Unexpected package contents.' }
        } finally { $archive.Dispose() }
        Move-Item -LiteralPath $pending -Destination $Zip -Force
        $entries | ForEach-Object { Write-Output "PACKAGED $_" }
        Get-FileHash -LiteralPath $Zip | Format-List Algorithm, Hash, Path
    } finally {
        if (Test-Path -LiteralPath $pending) { Remove-Item -LiteralPath $pending }
    }
}

$buildEnvironment = @{
    DOTNET_CLI_HOME = (Join-Path $script:RepoRoot '.local/dotnet')
    DOTNET_CLI_TELEMETRY_OPTOUT = '1'
    DOTNET_GENERATE_ASPNET_CERTIFICATE = 'false'
    DOTNET_NOLOGO = '1'
    DOTNET_ADD_GLOBAL_TOOLS_TO_PATH = 'false'
}
$previousEnvironment = @{}
Push-Location -LiteralPath $script:RepoRoot
try {
    $publicPoolArgs = @()
    if ($RivalsPublicPoolOrigin) {
        [Uri]$origin = $null
        if (![Uri]::TryCreate($RivalsPublicPoolOrigin, [UriKind]::Absolute, [ref]$origin) -or
            $origin.Scheme -ne 'https' -or $origin.IsLoopback -or !$origin.Host -or
            $origin.UserInfo -or $origin.Query -or $origin.Fragment -or $origin.AbsolutePath -ne '/') {
            throw 'RivalsPublicPoolOrigin must be the bare HTTPS origin of a verified public pool.'
        }
        $publicPoolArgs = @("-p:RivalsPublicPoolOrigin=$($origin.GetLeftPart([UriPartial]::Authority))")
    }
    $game = Find-RepoGame $GameDirectory
    $managed = Join-Path $game 'REPO_Data/Managed'
    $core = Get-PinnedLoader -Download:$DownloadDependencies
    if ((Get-FileHash -LiteralPath (Join-Path $managed 'Assembly-CSharp.dll')).Hash -ne $script:GameHash) {
        throw 'Unsupported Assembly-CSharp.dll. Run Inspect-Game.ps1 before reviewing a new build.'
    }
    $unity = (Get-Item -LiteralPath (Join-Path $game 'UnityPlayer.dll')).VersionInfo.ProductVersion
    if ($unity -notmatch '^6000\.3\.28f1\b' -or !(Test-Path -LiteralPath (Join-Path $game 'MonoBleedingEdge'))) {
        throw 'Unexpected Unity or scripting runtime.'
    }

    foreach ($key in $buildEnvironment.Keys) {
        $previousEnvironment[$key] = [Environment]::GetEnvironmentVariable($key)
        [Environment]::SetEnvironmentVariable($key, $buildEnvironment[$key])
    }

    dotnet build ./src/Rivals.Plugin/Rivals.Plugin.csproj -c Release --disable-build-servers "-p:RepoGameDirectory=$game" "-p:RepoLoaderCore=$core" @publicPoolArgs
    if ($LASTEXITCODE) { throw 'Plugin build failed.' }

    dotnet build ./tests/Rivals.Checks/Rivals.Checks.csproj -c Release --disable-build-servers "-p:RepoGameDirectory=$game" "-p:RepoLoaderCore=$core"
    if ($LASTEXITCODE) { throw 'Check runner build failed.' }

    $build = Join-Path $script:RepoRoot 'src/Rivals.Plugin/bin/Release/netstandard2.1'
    $plugin = Join-Path $build 'Rivals.dll'
    $artifactRoot = Join-Path $script:RepoRoot 'artifacts'
    $fixtureRoot = Join-Path $artifactRoot ('fixtures/' + [Guid]::NewGuid().ToString('N'))
    dotnet ./tests/Rivals.Checks/bin/Release/net11.0/Rivals.Checks.dll $managed $plugin $fixtureRoot
    if ($LASTEXITCODE) { throw 'Feasibility checks failed.' }

    $verifiedFixtures = @(Get-ChildItem -LiteralPath $fixtureRoot -Directory |
        Where-Object { Test-Path -LiteralPath (Join-Path $_.FullName 'verified.json') -PathType Leaf })
    if (!$verifiedFixtures.Count) { throw 'No completed two-run fixture was recorded.' }
    foreach ($fixture in $verifiedFixtures) {
        dotnet ./tests/Rivals.Checks/bin/Release/net11.0/Rivals.Checks.dll --reopen-fixture $fixture.FullName
        if ($LASTEXITCODE) { throw 'Independent fixture reopen failed.' }
    }
    $settlements = @(Get-ChildItem -LiteralPath $fixtureRoot -Directory |
        Where-Object { Test-Path -LiteralPath (Join-Path $_.FullName 'settlements-verified.json') -PathType Leaf })
    if ($settlements.Count -ne 2) { throw 'Both departure orders must produce settled fixture saves.' }
    foreach ($fixture in $settlements) {
        dotnet ./tests/Rivals.Checks/bin/Release/net11.0/Rivals.Checks.dll --reopen-settlements $fixture.FullName
        if ($LASTEXITCODE) { throw 'Independent settlement reopen failed.' }
    }
    $recoveries = @(Get-ChildItem -LiteralPath $fixtureRoot -Directory |
        Where-Object { Test-Path -LiteralPath (Join-Path $_.FullName 'recovery-verified.json') -PathType Leaf })
    if ($recoveries.Count -ne 1) { throw 'Mission startup rollback must produce both unchanged fixture saves.' }
    dotnet ./tests/Rivals.Checks/bin/Release/net11.0/Rivals.Checks.dll --reopen-recovery $recoveries[0].FullName
    if ($LASTEXITCODE) { throw 'Independent startup recovery reopen failed.' }

    $coordinator = Join-Path $script:RepoRoot '.local/discovery-host'
    dotnet publish ./src/Rivals.DiscoveryHost/Rivals.DiscoveryHost.csproj -c Release --disable-build-servers --no-self-contained -o $coordinator
    if ($LASTEXITCODE) { throw 'Local coordinator publish failed.' }

    $metadata = Get-Content -Raw -LiteralPath './package/manifest.json' | ConvertFrom-Json
    $version = $metadata.version_number
    if ($version -notmatch '^(0|[1-9]\d*)\.(0|[1-9]\d*)\.(0|[1-9]\d*)$' -or
        $metadata.name -cnotmatch '^[A-Za-z0-9_]{1,128}$' -or
        [string]::IsNullOrWhiteSpace($metadata.description) -or $metadata.description.Length -gt 250) {
        throw 'Invalid Thunderstore package metadata.'
    }
    $icon = Join-Path $script:RepoRoot 'package/icon.png'
    $iconBytes = [IO.File]::ReadAllBytes($icon)
    if ($iconBytes.Length -lt 24 -or [Convert]::ToHexString($iconBytes[0..23]) -ne '89504E470D0A1A0A0000000D494844520000010000000100') {
        throw 'Thunderstore requires a 256 by 256 PNG icon.'
    }
    $title = 'R.E.P.O Rivals'
    $plugins = "BepInEx/plugins/$title"
    $packageFiles = [ordered]@{
        "$plugins/Rivals.dll" = $plugin
        "$plugins/Rivals.Rules.dll" = Join-Path $build 'Rivals.Rules.dll'
        'README.md' = Join-Path $script:RepoRoot 'package/README.md'
        'CHANGELOG.md' = Join-Path $script:RepoRoot 'CHANGELOG.md'
        'LOCAL_TEST.md' = Join-Path $script:RepoRoot 'LOCAL_TEST.md'
        'INTERNET_TEST.md' = Join-Path $script:RepoRoot 'INTERNET_TEST.md'
        'manifest.json' = Join-Path $script:RepoRoot 'package/manifest.json'
        'icon.png' = $icon
    }
    $poolFiles = [ordered]@{
        'Rivals.DiscoveryHost.dll' = Join-Path $coordinator 'Rivals.DiscoveryHost.dll'
        'Rivals.DiscoveryHost.deps.json' = Join-Path $coordinator 'Rivals.DiscoveryHost.deps.json'
        'Rivals.DiscoveryHost.runtimeconfig.json' = Join-Path $coordinator 'Rivals.DiscoveryHost.runtimeconfig.json'
        'Rivals.Rules.dll' = Join-Path $coordinator 'Rivals.Rules.dll'
        'INTERNET_TEST.md' = Join-Path $script:RepoRoot 'INTERNET_TEST.md'
    }
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    Write-VerifiedPackage (Join-Path $artifactRoot "$title-$version.zip") $packageFiles
    Write-VerifiedPackage (Join-Path $artifactRoot "Rivals Discovery Host-$version.zip") $poolFiles
} finally {
    foreach ($key in $previousEnvironment.Keys) {
        [Environment]::SetEnvironmentVariable($key, $previousEnvironment[$key])
    }
    Pop-Location
}
