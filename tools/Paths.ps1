Set-StrictMode -Version Latest

$script:RepoRoot = Split-Path -Parent $PSScriptRoot
$script:LoaderVersion = '5.4.2305'
$script:LoaderHash = 'F99B6302B6BDCA5BAB26F275C261CCA448B29BBAC34EAA5CBEBB42C4246FB244'
$script:GameHash = 'FD720445EA0F5912062E71C9CABC90CDB17D95576112E48A4758BAA29B5E878A'

function Find-RepoGame([string]$Override) {
    if ($Override) {
        $candidates = @($Override)
    } else {
        $registeredSteam = try { Get-ItemPropertyValue -LiteralPath 'HKCU:\Software\Valve\Steam' -Name SteamPath -ErrorAction Stop } catch { $null }
        $steam = @($registeredSteam, "${env:ProgramFiles(x86)}\Steam") | Where-Object { $_ } | Select-Object -Unique
        $libraries = foreach ($root in $steam) {
            $root
            $vdf = Join-Path $root 'steamapps/libraryfolders.vdf'
            if (Test-Path -LiteralPath $vdf -PathType Leaf) {
                foreach ($entry in [regex]::Matches((Get-Content -Raw -LiteralPath $vdf), '"path"\s+"([^"]+)"')) {
                    $entry.Groups[1].Value.Replace('\\', '\')
                }
            }
        }
        $candidates = $libraries | Select-Object -Unique | ForEach-Object { Join-Path $_ 'steamapps/common/REPO' }
    }

    foreach ($candidate in $candidates) {
        if ((Test-Path -LiteralPath (Join-Path $candidate 'REPO.exe') -PathType Leaf) -and
            (Test-Path -LiteralPath (Join-Path $candidate 'REPO_Data/Managed/Assembly-CSharp.dll') -PathType Leaf)) {
            return (Resolve-Path -LiteralPath $candidate).Path
        }
    }
    throw 'R.E.P.O. was not found. Set REPO_GAME_DIR or pass -GameDirectory.'
}

function Get-PinnedLoader([switch]$Download) {
    $cache = Join-Path $script:RepoRoot '.local'
    $archive = Join-Path $cache "BepInEx-BepInExPack-$script:LoaderVersion.zip"
    if (!(Test-Path -LiteralPath $archive -PathType Leaf)) {
        if (!$Download) { throw 'Pinned loader archive missing. Run tools/Build.ps1 -DownloadDependencies.' }
        New-Item -ItemType Directory -Force -Path $cache | Out-Null
        Invoke-WebRequest -Uri "https://thunderstore.io/package/download/BepInEx/BepInExPack/$script:LoaderVersion/" -OutFile "$archive.partial" -ErrorAction Stop
        if ((Get-FileHash -LiteralPath "$archive.partial").Hash -ne $script:LoaderHash) { throw 'Pinned download checksum mismatch.' }
        Move-Item -LiteralPath "$archive.partial" -Destination $archive
    }
    if ((Get-FileHash -LiteralPath $archive).Hash -ne $script:LoaderHash) { throw 'Pinned loader checksum mismatch.' }
    $destination = Join-Path $cache "loader-$script:LoaderVersion"
    $core = Join-Path $destination 'BepInExPack/BepInEx/core'
    if (!(Test-Path -LiteralPath $core -PathType Container)) {
        # A second inspector or build may have the working DLLs open. Extract a fresh copy
        # once, then publish the directory atomically instead of replacing DLLs in use.
        $unpacked = Join-Path $cache ("loader-unpack-" + [guid]::NewGuid().ToString('N'))
        Expand-Archive -LiteralPath $archive -DestinationPath $unpacked
        try { [IO.Directory]::Move($unpacked, $destination) }
        catch [IO.IOException] {
            if (!(Test-Path -LiteralPath $core -PathType Container)) { throw }
        }
    }

    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $zip = [IO.Compression.ZipFile]::OpenRead($archive)
    try {
        foreach ($entry in $zip.Entries | Where-Object { $_.FullName -match '^BepInExPack/BepInEx/core/[^/]+\.dll$' }) {
            $entryStream = $entry.Open()
            try { $expected = (Get-FileHash -InputStream $entryStream).Hash }
            finally { $entryStream.Dispose() }
            $path = Join-Path $core $entry.Name
            if (!(Test-Path -LiteralPath $path -PathType Leaf) -or (Get-FileHash -LiteralPath $path).Hash -ne $expected) {
                throw "Extracted loader cache differs from the pinned archive ($($entry.Name))."
            }
        }
    } finally { $zip.Dispose() }
    return $core
}
