[CmdletBinding()]
param(
    [Parameter(Mandatory)]
    [string] $LayoutDirectory,

    [Parameter(Mandatory)]
    [string] $MetadataPath
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$script:LayoutVersion = 3
$script:ProductName = 'AIPromptManager'
$script:RuntimeIdentifier = 'win-x64'
$script:DeploymentModel = 'launcher-runtime-folder'
$script:RootEntry = 'AIPromptManager.exe'
$script:InnerExecutable = 'runtime/AIPromptManager.exe'
$script:Utf8NoBom = [System.Text.UTF8Encoding]::new($false)
$script:OrdinalIgnoreCase = [System.StringComparer]::OrdinalIgnoreCase

function Get-FullPath {
    param([string] $Path, [string] $BasePath)
    if ([System.IO.Path]::IsPathRooted($Path)) { return [System.IO.Path]::GetFullPath($Path) }
    return [System.IO.Path]::GetFullPath((Join-Path $BasePath $Path))
}

function Test-PathWithinRoot {
    param([string] $Path, [string] $Root)
    $prefix = [System.IO.Path]::GetFullPath($Root).TrimEnd('\', '/') + '\'
    return [System.IO.Path]::GetFullPath($Path).StartsWith(
        $prefix,
        [System.StringComparison]::OrdinalIgnoreCase)
}

function Get-RelativePath {
    param([string] $Root, [string] $Path)
    $base = [System.IO.Path]::GetFullPath($Root).TrimEnd('\', '/') + '\'
    return [Uri]::UnescapeDataString(
        ([Uri]::new($base)).MakeRelativeUri(
            [Uri]::new([System.IO.Path]::GetFullPath($Path))).ToString())
}

function Assert-NoReparsePoint {
    param([System.IO.FileSystemInfo] $Item)
    if (($Item.Attributes -band [System.IO.FileAttributes]::ReparsePoint) -ne 0) {
        throw "Portable asset must not be a reparse point: $($Item.FullName)"
    }
}

function Assert-SafeRelativePath {
    param([string] $Path)
    if ([string]::IsNullOrWhiteSpace($Path) -or
        [System.IO.Path]::IsPathRooted($Path) -or
        $Path.IndexOf('\') -ge 0 -or $Path.IndexOf(':') -ge 0 -or
        $Path.IndexOf('|') -ge 0 -or $Path -match '[\x00-\x1f]') {
        throw "Unsafe checksum path: '$Path'."
    }
    foreach ($segment in @($Path -split '/')) {
        if ([string]::IsNullOrWhiteSpace($segment) -or
            $segment -eq '.' -or $segment -eq '..' -or
            $segment.EndsWith('.', [System.StringComparison]::Ordinal) -or
            $segment.EndsWith(' ', [System.StringComparison]::Ordinal)) {
            throw "Unsafe checksum path: '$Path'."
        }
    }
}

function Get-PollutionReason {
    param([string] $RelativePath)
    $segments = @($RelativePath -split '/')
    foreach ($segment in $segments) {
        if ($segment -ieq 'Project' -or $segment -ieq 'Providers' -or
            $segment -ieq 'bin' -or $segment -ieq 'obj' -or
            $segment -ieq 'source' -or $segment -ieq 'src' -or
            $segment -ieq '.git') { return "forbidden path segment '$segment'" }
        if ([System.IO.Path]::GetExtension($segment) -ieq '.pdb') { return 'PDB path' }
    }
    $name = $segments[$segments.Count - 1]
    if ($name -ieq 'provider-settings.v1.dat' -or
        $name -ieq 'provider-settings.v1.dat.bak' -or
        $name -ieq 'application-storage-location.v1.json' -or
        $name -ieq 'storage-bootstrap.v1.json' -or
        $name -ieq 'storage-bootstrap.v1.json.bak' -or
        $name -ieq 'project.json' -or $name -ieq 'project.json.bak') {
        return "user-data file '$name'"
    }
    if ([System.IO.Path]::GetExtension($name) -in @(
            '.pdb', '.cs', '.xaml', '.csproj', '.sln', '.slnx',
            '.vcxproj', '.cpp', '.c', '.h', '.rc', '.ps1', '.psm1',
            '.psd1', '.yml', '.yaml')) { return "source or build file '$name'" }
    return $null
}

function Get-Sha256 {
    param([string] $Path)
    return (Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash.ToLowerInvariant()
}

function Assert-X64Pe {
    param([string] $Path)
    $stream = [System.IO.File]::Open($Path, [System.IO.FileMode]::Open,
        [System.IO.FileAccess]::Read, [System.IO.FileShare]::Read)
    try {
        $reader = [System.IO.BinaryReader]::new($stream)
        try {
            if ($stream.Length -lt 0x88 -or $reader.ReadUInt16() -ne 0x5A4D) {
                throw "Executable is not a PE file: $Path"
            }
            $stream.Position = 0x3C
            $peOffset = $reader.ReadInt32()
            if ($peOffset -lt 0 -or ($peOffset + 6) -gt $stream.Length) {
                throw "Executable has an invalid PE header: $Path"
            }
            $stream.Position = $peOffset
            if ($reader.ReadUInt32() -ne 0x00004550 -or $reader.ReadUInt16() -ne 0x8664) {
                throw "Executable is not x64 PE: $Path"
            }
        }
        finally { $reader.Dispose() }
    }
    finally { $stream.Dispose() }
}

function Write-AtomicJson {
    param([string] $Path, [object] $Document)

    $parent = Split-Path -Parent $Path
    if (-not (Test-Path -LiteralPath $parent -PathType Container)) {
        New-Item -ItemType Directory -Path $parent -Force | Out-Null
    }
    if (((Get-Item -LiteralPath $parent -Force).Attributes -band
            [System.IO.FileAttributes]::ReparsePoint) -ne 0) {
        throw "Metadata parent must not be a reparse point: $parent"
    }
    if (Test-Path -LiteralPath $Path) {
        if (-not (Test-Path -LiteralPath $Path -PathType Leaf) -or
            ((Get-Item -LiteralPath $Path -Force).Attributes -band
                [System.IO.FileAttributes]::ReparsePoint) -ne 0) {
            throw "MetadataPath is not a replaceable plain file: $Path"
        }
    }

    $temporaryPath = Join-Path $parent ('.metadata-' + [Guid]::NewGuid().ToString('N') + '.tmp')
    $backupPath = Join-Path $parent ('.metadata-' + [Guid]::NewGuid().ToString('N') + '.bak')
    try {
        [System.IO.File]::WriteAllText(
            $temporaryPath,
            "$(($Document | ConvertTo-Json -Depth 4))`n",
            $script:Utf8NoBom)
        if (Test-Path -LiteralPath $Path) {
            [System.IO.File]::Replace($temporaryPath, $Path, $backupPath, $true)
        }
        else {
            [System.IO.File]::Move($temporaryPath, $Path)
        }
    }
    finally {
        foreach ($temporary in @($temporaryPath, $backupPath)) {
            if (Test-Path -LiteralPath $temporary -PathType Leaf) {
                Remove-Item -LiteralPath $temporary -Force
            }
        }
    }
}

$invocationBase = $PWD.Path
$layoutRoot = Get-FullPath -Path $LayoutDirectory -BasePath $invocationBase
$metadataFullPath = Get-FullPath -Path $MetadataPath -BasePath $invocationBase
if (-not (Test-Path -LiteralPath $layoutRoot -PathType Container)) {
    throw "LayoutDirectory does not exist: $layoutRoot"
}
if (Test-PathWithinRoot -Path $metadataFullPath -Root $layoutRoot) {
    throw 'MetadataPath must be outside LayoutDirectory.'
}

$rootContract = [ordered]@{
    'AIPromptManager.exe' = $false
    'README.md' = $false
    'LICENSE.txt' = $false
    'SHA256SUMS.txt' = $false
    'runtime' = $true
}
$rootItems = @(Get-ChildItem -LiteralPath $layoutRoot -Force)
foreach ($item in $rootItems) {
    Assert-NoReparsePoint -Item $item
    if ($item.Name -ceq 'Project' -and $item.PSIsContainer) { continue }
    if (-not $rootContract.Contains($item.Name) -or
        $item.PSIsContainer -ne [bool] $rootContract[$item.Name]) {
        throw "Unexpected portable root entry: $($item.Name)"
    }
}
foreach ($entry in $rootContract.GetEnumerator()) {
    $path = Join-Path $layoutRoot $entry.Key
    if (-not (Test-Path -LiteralPath $path) -or
        (Test-Path -LiteralPath $path -PathType Container) -ne [bool] $entry.Value) {
        throw "Portable layout is missing required root entry: $($entry.Key)"
    }
}

$requiredRuntimeFiles = @(
    'AIPromptManager.exe', 'AIPromptManager.dll', 'AIPromptManager.pri',
    'AIPromptManager.deps.json', 'AIPromptManager.runtimeconfig.json',
    'Microsoft.UI.Xaml.dll', 'Microsoft.WindowsAppRuntime.dll', 'coreclr.dll',
    'hostfxr.dll', 'hostpolicy.dll', 'System.Private.CoreLib.dll')
$runtimeRoot = Join-Path $layoutRoot 'runtime'
foreach ($requiredFile in $requiredRuntimeFiles) {
    if (-not (Test-Path -LiteralPath (Join-Path $runtimeRoot $requiredFile) -PathType Leaf)) {
        throw "Portable runtime is missing core payload: $requiredFile"
    }
}

$assetFiles = [System.Collections.Generic.List[System.IO.FileInfo]]::new()
foreach ($rootFileName in @('AIPromptManager.exe', 'README.md', 'LICENSE.txt', 'SHA256SUMS.txt')) {
    $assetFiles.Add((Get-Item -LiteralPath (Join-Path $layoutRoot $rootFileName) -Force))
}
foreach ($item in @(Get-Item -LiteralPath $runtimeRoot -Force) +
    @(Get-ChildItem -LiteralPath $runtimeRoot -Force -Recurse)) {
    Assert-NoReparsePoint -Item $item
    if (-not $item.PSIsContainer) { $assetFiles.Add($item) }
}

$assetPaths = [System.Collections.Generic.HashSet[string]]::new($script:OrdinalIgnoreCase)
foreach ($file in $assetFiles) {
    $relative = Get-RelativePath -Root $layoutRoot -Path $file.FullName
    Assert-SafeRelativePath -Path $relative
    if (-not $assetPaths.Add($relative)) { throw "Duplicate portable asset path: $relative" }
    $pollutionReason = Get-PollutionReason -RelativePath $relative
    if ($null -ne $pollutionReason) { throw "Portable asset contains ${pollutionReason}: $relative" }
}
Assert-X64Pe -Path (Join-Path $layoutRoot 'AIPromptManager.exe')
Assert-X64Pe -Path (Join-Path $runtimeRoot 'AIPromptManager.exe')

$checksumPath = Join-Path $layoutRoot 'SHA256SUMS.txt'
$expectedChecksums = [System.Collections.Generic.HashSet[string]]::new($script:OrdinalIgnoreCase)
foreach ($file in $assetFiles) {
    $relative = Get-RelativePath -Root $layoutRoot -Path $file.FullName
    if ($relative -cne 'SHA256SUMS.txt') { [void] $expectedChecksums.Add($relative) }
}
$observedChecksums = [System.Collections.Generic.HashSet[string]]::new($script:OrdinalIgnoreCase)
foreach ($line in [System.IO.File]::ReadAllLines($checksumPath, [System.Text.Encoding]::UTF8)) {
    if ($line -notmatch '^(?<hash>[0-9a-f]{64})  (?<path>.+)$') {
        throw "Invalid SHA256SUMS.txt line: $line"
    }
    $relative = $Matches.path
    Assert-SafeRelativePath -Path $relative
    if ($relative -ceq 'SHA256SUMS.txt' -or
        $relative -ieq 'Project' -or $relative.StartsWith('Project/', [System.StringComparison]::OrdinalIgnoreCase) -or
        -not $observedChecksums.Add($relative) -or
        -not $expectedChecksums.Contains($relative)) {
        throw "Forbidden, duplicate, or unknown checksum path: $relative"
    }
    $path = [System.IO.Path]::GetFullPath((Join-Path $layoutRoot $relative.Replace('/', '\')))
    if (-not (Test-PathWithinRoot -Path $path -Root $layoutRoot) -or
        -not (Test-Path -LiteralPath $path -PathType Leaf) -or
        (Get-Sha256 -Path $path) -cne $Matches.hash) {
        throw "Checksum verification failed: $relative"
    }
}
if ($observedChecksums.Count -ne $expectedChecksums.Count) {
    throw 'SHA256SUMS.txt does not cover every portable asset except itself.'
}
foreach ($relative in $expectedChecksums) {
    if (-not $observedChecksums.Contains($relative)) { throw "SHA256SUMS.txt is missing: $relative" }
}

$runtimeFiles = @($assetFiles | Where-Object {
        (Get-RelativePath -Root $layoutRoot -Path $_.FullName).StartsWith(
            'runtime/', [System.StringComparison]::OrdinalIgnoreCase) })
$assetBytes = [long] (($assetFiles | Measure-Object -Property Length -Sum).Sum)
$metadata = [ordered]@{
    layoutVersion = $script:LayoutVersion
    product = $script:ProductName
    architecture = 'x64'
    runtimeIdentifier = $script:RuntimeIdentifier
    deploymentModel = $script:DeploymentModel
    rootEntry = $script:RootEntry
    innerExecutable = $script:InnerExecutable
    layoutDirectoryName = [System.IO.Path]::GetFileName($layoutRoot.TrimEnd('\', '/'))
    fileCount = $assetFiles.Count
    totalBytes = $assetBytes
    runtimeFileCount = $runtimeFiles.Count
    excludedPdbCount = 0
    checksumManifestSha256 = Get-Sha256 -Path $checksumPath
}
Write-AtomicJson -Path $metadataFullPath -Document $metadata
Write-Host "Portable layout v3 verified; metadata created: $metadataFullPath"
