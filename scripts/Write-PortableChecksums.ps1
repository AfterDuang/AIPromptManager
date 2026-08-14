[CmdletBinding()]
param(
    [Parameter(Mandatory)]
    [string] $InputManifestPath,

    [Parameter(Mandatory)]
    [string] $OutputPath
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$script:Utf8NoBom = [System.Text.UTF8Encoding]::new($false)
$script:OrdinalIgnoreCase = [System.StringComparer]::OrdinalIgnoreCase

function Get-FullPath {
    param([string] $Path, [string] $BasePath)

    if ([System.IO.Path]::IsPathRooted($Path)) {
        return [System.IO.Path]::GetFullPath($Path)
    }
    return [System.IO.Path]::GetFullPath((Join-Path $BasePath $Path))
}

function Assert-PlainFile {
    param([string] $Path, [string] $Description)

    if (-not (Test-Path -LiteralPath $Path -PathType Leaf)) {
        throw "$Description is not a file: $Path"
    }
    if (((Get-Item -LiteralPath $Path -Force).Attributes -band
            [System.IO.FileAttributes]::ReparsePoint) -ne 0) {
        throw "$Description must not be a reparse point: $Path"
    }
}

function Assert-SafeRelativePath {
    param([string] $Path)

    if ([string]::IsNullOrWhiteSpace($Path) -or
        [System.IO.Path]::IsPathRooted($Path) -or
        $Path.IndexOf('\') -ge 0 -or
        $Path.IndexOf(':') -ge 0 -or
        $Path.IndexOf('|') -ge 0 -or
        $Path -match '[\x00-\x1f]') {
        throw "Unsafe slash-relative target path: '$Path'."
    }

    $invalidNameCharacters = [System.IO.Path]::GetInvalidFileNameChars()
    foreach ($segment in @($Path -split '/')) {
        if ([string]::IsNullOrWhiteSpace($segment) -or
            $segment -eq '.' -or
            $segment -eq '..' -or
            $segment.EndsWith('.', [System.StringComparison]::Ordinal) -or
            $segment.EndsWith(' ', [System.StringComparison]::Ordinal) -or
            $segment.IndexOfAny($invalidNameCharacters) -ge 0 -or
            $segment -match '^(?i:CON|PRN|AUX|NUL|COM[1-9]|LPT[1-9])(?:\..*)?$') {
            throw "Unsafe slash-relative target path: '$Path'."
        }
    }
}

function Get-PollutionReason {
    param([string] $RelativePath, [string] $SourcePath)

    $segments = @($RelativePath -split '/')
    if ($segments[0] -ieq 'Project') { return 'Project user-data path' }
    foreach ($segment in $segments) {
        if ($segment -ieq 'Providers' -or $segment -ieq 'bin' -or
            $segment -ieq 'obj' -or $segment -ieq 'source' -or
            $segment -ieq 'src' -or $segment -ieq '.git') {
            return "forbidden path segment '$segment'"
        }
        if ([System.IO.Path]::GetExtension($segment) -ieq '.pdb') {
            return 'PDB path'
        }
    }

    $targetName = $segments[$segments.Count - 1]
    $sourceName = [System.IO.Path]::GetFileName($SourcePath)
    foreach ($name in @($targetName, $sourceName)) {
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
                '.psd1', '.yml', '.yaml')) {
            return "source or build file '$name'"
        }
    }
    return $null
}

function Assert-LayoutTarget {
    param([string] $RelativePath)

    $segments = @($RelativePath -split '/')
    if ($segments.Count -eq 1) {
        if ($RelativePath -cne 'AIPromptManager.exe' -and
            $RelativePath -cne 'README.md' -and
            $RelativePath -cne 'LICENSE.txt') {
            throw "Unexpected portable root mapping: $RelativePath"
        }
    }
    elseif ($segments[0] -cne 'runtime') {
        throw "Portable payload mapping must target runtime/: $RelativePath"
    }
}

function Get-Sha256 {
    param([string] $Path)
    return (Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash.ToLowerInvariant()
}

function Write-AtomicLines {
    param([string] $Path, [string[]] $Lines)

    $parent = Split-Path -Parent $Path
    if (-not (Test-Path -LiteralPath $parent -PathType Container)) {
        throw "Output parent directory does not exist: $parent"
    }
    if (((Get-Item -LiteralPath $parent -Force).Attributes -band
            [System.IO.FileAttributes]::ReparsePoint) -ne 0) {
        throw "Output parent must not be a reparse point: $parent"
    }
    if (Test-Path -LiteralPath $Path) {
        Assert-PlainFile -Path $Path -Description 'Checksum output'
    }

    $temporaryPath = Join-Path $parent ('.checksum-' + [Guid]::NewGuid().ToString('N') + '.tmp')
    $backupPath = Join-Path $parent ('.checksum-' + [Guid]::NewGuid().ToString('N') + '.bak')
    try {
        [System.IO.File]::WriteAllLines($temporaryPath, $Lines, $script:Utf8NoBom)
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
$manifestFullPath = Get-FullPath -Path $InputManifestPath -BasePath $invocationBase
$outputFullPath = Get-FullPath -Path $OutputPath -BasePath $invocationBase
Assert-PlainFile -Path $manifestFullPath -Description 'Input manifest'
if ([System.IO.Path]::GetFileName($outputFullPath) -cne 'SHA256SUMS.txt') {
    throw 'OutputPath must name SHA256SUMS.txt.'
}
if ([string]::Equals($manifestFullPath, $outputFullPath,
        [System.StringComparison]::OrdinalIgnoreCase)) {
    throw 'OutputPath must not overwrite InputManifestPath.'
}

$targets = [System.Collections.Generic.HashSet[string]]::new($script:OrdinalIgnoreCase)
$hashes = [System.Collections.Generic.Dictionary[string, string]]::new($script:OrdinalIgnoreCase)
$lines = [System.IO.File]::ReadAllLines($manifestFullPath, [System.Text.Encoding]::UTF8)
if ($lines.Count -eq 0) { throw 'Input manifest must contain at least one mapping.' }

for ($lineIndex = 0; $lineIndex -lt $lines.Count; $lineIndex++) {
    $line = $lines[$lineIndex]
    $separatorIndex = $line.IndexOf('|')
    if ($separatorIndex -le 0 -or
        $separatorIndex -ne $line.LastIndexOf('|') -or
        $separatorIndex -eq ($line.Length - 1)) {
        throw "Manifest line $($lineIndex + 1) must contain exactly one '|' separator."
    }

    $sourceText = $line.Substring(0, $separatorIndex)
    $relativePath = $line.Substring($separatorIndex + 1).Replace('\', '/')
    if (-not [System.IO.Path]::IsPathRooted($sourceText)) {
        throw "Manifest sourcePath must be absolute at line $($lineIndex + 1)."
    }
    $sourcePath = [System.IO.Path]::GetFullPath($sourceText)
    Assert-PlainFile -Path $sourcePath -Description "Manifest sourcePath at line $($lineIndex + 1)"
    Assert-SafeRelativePath -Path $relativePath
    $pollutionReason = Get-PollutionReason -RelativePath $relativePath -SourcePath $sourcePath
    if ($null -ne $pollutionReason) {
        throw "Manifest mapping contains $pollutionReason at line $($lineIndex + 1)."
    }
    Assert-LayoutTarget -RelativePath $relativePath
    if (-not $targets.Add($relativePath)) {
        throw "Manifest contains a duplicate target path: $relativePath"
    }

    $sourceHash = Get-Sha256 -Path $sourcePath
    $hashes.Add($relativePath, $sourceHash)
}

$orderedPaths = @($targets)
[Array]::Sort($orderedPaths, [System.StringComparer]::Ordinal)
$checksumLines = @($orderedPaths | ForEach-Object { "$($hashes[$_])  $_" })
Write-AtomicLines -Path $outputFullPath -Lines $checksumLines
Write-Host "Portable checksum manifest created: $outputFullPath"
