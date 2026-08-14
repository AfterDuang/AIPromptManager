[CmdletBinding()]
param(
    [Parameter()]
    [string] $OutputDirectory,

    [Parameter()]
    [switch] $NoRestore,

    [Parameter()]
    [switch] $Force
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

Add-Type -AssemblyName System.Xml.Linq
Add-Type -AssemblyName System.IO.Compression
Add-Type -AssemblyName System.IO.Compression.FileSystem

$script:ProductName = 'AIPromptManager'
$script:LayoutVersion = 3
$script:MetadataSchemaVersion = 3
$script:DeploymentModel = 'launcher-runtime-folder'
$script:RootEntry = 'AIPromptManager.exe'
$script:InnerExecutable = 'runtime/AIPromptManager.exe'
$script:Utf8NoBom = [System.Text.UTF8Encoding]::new($false)
$script:OrdinalIgnoreCase = [System.StringComparer]::OrdinalIgnoreCase

function Get-NormalizedPath {
    param(
        [Parameter(Mandatory)] [string] $Path,
        [Parameter(Mandatory)] [string] $BasePath
    )

    if ([System.IO.Path]::IsPathRooted($Path)) {
        return [System.IO.Path]::GetFullPath($Path)
    }
    return [System.IO.Path]::GetFullPath((Join-Path $BasePath $Path))
}

function Test-PathsEqual {
    param(
        [Parameter(Mandatory)] [string] $FirstPath,
        [Parameter(Mandatory)] [string] $SecondPath
    )

    return [string]::Equals(
        [System.IO.Path]::GetFullPath($FirstPath).TrimEnd('\', '/'),
        [System.IO.Path]::GetFullPath($SecondPath).TrimEnd('\', '/'),
        [System.StringComparison]::OrdinalIgnoreCase)
}

function Test-PathWithinRoot {
    param(
        [Parameter(Mandatory)] [string] $CandidatePath,
        [Parameter(Mandatory)] [string] $RootPath
    )

    $root = [System.IO.Path]::GetFullPath($RootPath).TrimEnd('\', '/') + '\'
    $candidate = [System.IO.Path]::GetFullPath($CandidatePath)
    return $candidate.StartsWith($root, [System.StringComparison]::OrdinalIgnoreCase)
}

function Assert-SafeRelativePath {
    param([Parameter(Mandatory)] [string] $Path)

    if ([string]::IsNullOrWhiteSpace($Path) -or
        [System.IO.Path]::IsPathRooted($Path) -or
        $Path.IndexOf(':') -ge 0 -or
        $Path -match '[\x00-\x1f]') {
        throw "Unsafe relative path: '$Path'."
    }
    foreach ($segment in @($Path -split '[\\/]')) {
        if ([string]::IsNullOrWhiteSpace($segment) -or
            $segment -eq '.' -or
            $segment -eq '..' -or
            $segment.EndsWith('.', [System.StringComparison]::Ordinal) -or
            $segment.EndsWith(' ', [System.StringComparison]::Ordinal)) {
            throw "Unsafe relative path: '$Path'."
        }
    }
}

function Get-RelativePath {
    param(
        [Parameter(Mandatory)] [string] $BasePath,
        [Parameter(Mandatory)] [string] $Path
    )

    $base = [System.IO.Path]::GetFullPath($BasePath).TrimEnd('\', '/') + '\'
    $fullPath = [System.IO.Path]::GetFullPath($Path)
    if (-not (Test-PathWithinRoot -CandidatePath $fullPath -RootPath $BasePath)) {
        throw "Path '$fullPath' is outside '$base'."
    }
    $relative = [Uri]::UnescapeDataString(
        ([Uri]::new($base)).MakeRelativeUri([Uri]::new($fullPath)).ToString()).Replace(
        '/', [System.IO.Path]::DirectorySeparatorChar)
    Assert-SafeRelativePath -Path $relative
    return $relative
}

function Assert-PathChainHasNoReparsePoint {
    param(
        [Parameter(Mandatory)] [string] $Path,
        [Parameter(Mandatory)] [string] $BoundaryRoot
    )

    $boundary = [System.IO.Path]::GetFullPath($BoundaryRoot).TrimEnd('\', '/')
    $current = [System.IO.Path]::GetFullPath($Path).TrimEnd('\', '/')
    if (-not (Test-PathsEqual -FirstPath $current -SecondPath $boundary) -and
        -not (Test-PathWithinRoot -CandidatePath $current -RootPath $boundary)) {
        throw "Path '$current' is outside '$boundary'."
    }
    while ($true) {
        if (Test-Path -LiteralPath $current) {
            $item = Get-Item -LiteralPath $current -Force
            if (($item.Attributes -band [System.IO.FileAttributes]::ReparsePoint) -ne 0) {
                throw "Reparse-point paths are not allowed: $current"
            }
        }
        if (Test-PathsEqual -FirstPath $current -SecondPath $boundary) { break }
        $parent = Split-Path -Parent $current
        if ([string]::IsNullOrWhiteSpace($parent) -or
            (Test-PathsEqual -FirstPath $parent -SecondPath $current)) {
            throw "Could not validate the path chain for '$Path'."
        }
        $current = $parent
    }
}

function Assert-NoReparsePoints {
    param([Parameter(Mandatory)] [string] $RootPath)

    foreach ($item in @((Get-Item -LiteralPath $RootPath -Force)) +
        @(Get-ChildItem -LiteralPath $RootPath -Force -Recurse)) {
        if (($item.Attributes -band [System.IO.FileAttributes]::ReparsePoint) -ne 0) {
            throw "Reparse-point payload entries are not allowed: $($item.FullName)"
        }
    }
}

function Remove-OwnedDirectory {
    param(
        [Parameter(Mandatory)] [string] $Path,
        [Parameter(Mandatory)] [string] $AllowedRoot,
        [Parameter(Mandatory)] [string] $ExpectedLeafPrefix
    )

    $fullPath = [System.IO.Path]::GetFullPath($Path)
    if (-not (Test-PathWithinRoot -CandidatePath $fullPath -RootPath $AllowedRoot) -or
        -not ([System.IO.Path]::GetFileName($fullPath)).StartsWith(
            $ExpectedLeafPrefix, [System.StringComparison]::Ordinal)) {
        throw "Refusing to delete an unowned temporary directory: $fullPath"
    }
    if (Test-Path -LiteralPath $fullPath) {
        Assert-NoReparsePoints -RootPath $fullPath
        Remove-Item -LiteralPath $fullPath -Recurse -Force
    }
}

function Get-Sha256 {
    param([Parameter(Mandatory)] [string] $Path)
    return (Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash.ToLowerInvariant()
}

function Read-JsonDocument {
    param([Parameter(Mandatory)] [string] $Path)
    try {
        return [System.IO.File]::ReadAllText($Path, [System.Text.Encoding]::UTF8) |
            ConvertFrom-Json
    }
    catch {
        throw "Invalid JSON document '$Path': $($_.Exception.Message)"
    }
}

function Get-JsonValue {
    param(
        [Parameter(Mandatory)] [object] $Document,
        [Parameter(Mandatory)] [string] $Name
    )

    $property = $Document.PSObject.Properties[$Name]
    if ($null -eq $property) { throw "JSON property '$Name' is required." }
    return $property.Value
}

function Get-ProjectVersion {
    param([Parameter(Mandatory)] [string] $Path)

    $document = [System.Xml.Linq.XDocument]::Load($Path)
    $versions = @(
        $document.Descendants() |
            Where-Object { $_.Name.LocalName -ceq 'Version' } |
            ForEach-Object { $_.Value.Trim() } |
            Where-Object { -not [string]::IsNullOrWhiteSpace($_) })
    if ($versions.Count -ne 1) {
        throw "AIPromptManager.csproj must contain exactly one non-empty Version; found $($versions.Count)."
    }
    if ($versions[0] -notmatch '^(?:0|[1-9][0-9]*)\.(?:0|[1-9][0-9]*)\.(?:0|[1-9][0-9]*)$') {
        throw "Project Version '$($versions[0])' must be a stable three-part semantic version."
    }
    return $versions[0]
}

function Get-VsAmd64MsBuildPath {
    $vswhereCandidates = [System.Collections.Generic.List[string]]::new()
    $pathCommand = Get-Command -Name 'vswhere.exe' -CommandType Application -ErrorAction SilentlyContinue |
        Select-Object -First 1
    if ($null -ne $pathCommand) { $vswhereCandidates.Add($pathCommand.Source) }
    if (-not [string]::IsNullOrWhiteSpace(${env:ProgramFiles(x86)})) {
        $vswhereCandidates.Add((Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer\vswhere.exe'))
    }

    foreach ($vswherePath in $vswhereCandidates) {
        if (-not (Test-Path -LiteralPath $vswherePath -PathType Leaf)) { continue }
        $results = @(& $vswherePath -latest -products '*' -requires Microsoft.Component.MSBuild -find 'MSBuild\**\Bin\amd64\MSBuild.exe')
        if ($LASTEXITCODE -ne 0) { continue }
        foreach ($result in $results) {
            $candidate = ([string] $result).Trim()
            if (-not [string]::IsNullOrWhiteSpace($candidate) -and
                (Test-Path -LiteralPath $candidate -PathType Leaf) -and
                [System.IO.Path]::GetFileName((Split-Path -Parent $candidate)) -ieq 'amd64') {
                return [System.IO.Path]::GetFullPath($candidate)
            }
        }
    }
    throw 'Visual Studio amd64 MSBuild.exe was not found through vswhere.'
}

function Get-DotNetPath {
    $command = Get-Command -Name 'dotnet.exe' -CommandType Application -ErrorAction SilentlyContinue |
        Select-Object -First 1
    if ($null -eq $command -or -not (Test-Path -LiteralPath $command.Source -PathType Leaf)) {
        throw 'dotnet.exe was not found on PATH; restore cannot continue.'
    }
    return [System.IO.Path]::GetFullPath($command.Source)
}

function Invoke-CheckedProcess {
    param(
        [Parameter(Mandatory)] [string] $FilePath,
        [Parameter(Mandatory)] [string[]] $Arguments,
        [Parameter(Mandatory)] [string] $Description
    )

    & $FilePath @Arguments
    if ($LASTEXITCODE -ne 0) {
        throw "$Description failed with exit code $LASTEXITCODE."
    }
}

function Test-ForbiddenPayloadPath {
    param([Parameter(Mandatory)] [string] $RelativePath)

    foreach ($segment in @($RelativePath -split '[\\/]')) {
        if ($segment -ieq 'Project' -or $segment -ieq 'Projects' -or
            $segment -ieq 'Providers' -or $segment -ieq 'bin' -or
            $segment -ieq 'obj' -or $segment -ieq 'source' -or
            $segment -ieq 'src' -or $segment -ieq '.git') { return $true }
    }

    $fileName = [System.IO.Path]::GetFileName($RelativePath)
    if ($fileName -ieq 'provider-settings.v1.dat' -or
        $fileName -ieq 'provider-settings.v1.dat.bak' -or
        $fileName -ieq 'application-storage-location.v1.json' -or
        $fileName -ieq 'storage-bootstrap.v1.json' -or
        $fileName -ieq 'storage-bootstrap.v1.json.bak' -or
        $fileName -ieq 'project.json' -or $fileName -ieq 'project.json.bak') { return $true }

    return [System.IO.Path]::GetExtension($fileName) -in @(
        '.pdb', '.cs', '.xaml', '.csproj', '.sln', '.slnx', '.vcxproj',
        '.cpp', '.c', '.h', '.rc', '.ps1', '.psm1', '.psd1', '.yml', '.yaml')
}

function Assert-ChecksumManifest {
    param(
        [Parameter(Mandatory)] [string] $LayoutRoot,
        [Parameter(Mandatory)] [string] $ChecksumPath
    )

    $expected = [System.Collections.Generic.HashSet[string]]::new($script:OrdinalIgnoreCase)
    foreach ($file in @(Get-ChildItem -LiteralPath $LayoutRoot -File -Recurse -Force)) {
        $relative = (Get-RelativePath -BasePath $LayoutRoot -Path $file.FullName).Replace('\', '/')
        if ($relative -cne 'SHA256SUMS.txt') { [void] $expected.Add($relative) }
    }

    $observed = [System.Collections.Generic.HashSet[string]]::new($script:OrdinalIgnoreCase)
    foreach ($line in [System.IO.File]::ReadAllLines($ChecksumPath, [System.Text.Encoding]::UTF8)) {
        if ($line -notmatch '^(?<hash>[0-9a-f]{64})  (?<path>.+)$') {
            throw "Invalid SHA256SUMS.txt line: $line"
        }
        $manifestPath = $Matches.path
        Assert-SafeRelativePath -Path $manifestPath
        if ($manifestPath.IndexOf('\') -ge 0 -or
            $manifestPath -ceq 'SHA256SUMS.txt' -or
            -not $observed.Add($manifestPath)) {
            throw "Forbidden or duplicate checksum path: $manifestPath"
        }
        $payloadPath = Get-NormalizedPath -Path $manifestPath.Replace('/', '\') -BasePath $LayoutRoot
        if (-not (Test-PathWithinRoot -CandidatePath $payloadPath -RootPath $LayoutRoot) -or
            -not (Test-Path -LiteralPath $payloadPath -PathType Leaf) -or
            (Get-Sha256 -Path $payloadPath) -cne $Matches.hash) {
            throw "SHA-256 verification failed: $manifestPath"
        }
    }
    if ($expected.Count -ne $observed.Count) {
        throw 'SHA256SUMS.txt must cover every layout file except itself.'
    }
    foreach ($path in $expected) {
        if (-not $observed.Contains($path)) { throw "SHA256SUMS.txt is missing: $path" }
    }
}

function Assert-LayoutMetadata {
    param(
        [Parameter(Mandatory)] [string] $MetadataPath,
        [Parameter(Mandatory)] [string] $LayoutRoot
    )

    $metadata = Read-JsonDocument -Path $MetadataPath
    $expectedStrings = [ordered]@{
        product = $script:ProductName
        architecture = 'x64'
        runtimeIdentifier = 'win-x64'
        deploymentModel = $script:DeploymentModel
        rootEntry = $script:RootEntry
        innerExecutable = $script:InnerExecutable
        layoutDirectoryName = [System.IO.Path]::GetFileName($LayoutRoot.TrimEnd('\', '/'))
    }
    if ([int] (Get-JsonValue -Document $metadata -Name 'layoutVersion') -ne $script:LayoutVersion) {
        throw 'Layout metadata must declare layoutVersion 3.'
    }
    foreach ($entry in $expectedStrings.GetEnumerator()) {
        if ([string] (Get-JsonValue -Document $metadata -Name $entry.Key) -cne [string] $entry.Value) {
            throw "Layout metadata property '$($entry.Key)' does not match layout v3."
        }
    }

    $files = @(Get-ChildItem -LiteralPath $LayoutRoot -File -Recurse -Force)
    $totalBytes = [long] (($files | Measure-Object -Property Length -Sum).Sum)
    $runtimeFiles = @(Get-ChildItem -LiteralPath (Join-Path $LayoutRoot 'runtime') -File -Recurse -Force)
    if ([long] (Get-JsonValue -Document $metadata -Name 'fileCount') -ne $files.Count -or
        [long] (Get-JsonValue -Document $metadata -Name 'totalBytes') -ne $totalBytes -or
        [long] (Get-JsonValue -Document $metadata -Name 'runtimeFileCount') -ne $runtimeFiles.Count -or
        [long] (Get-JsonValue -Document $metadata -Name 'excludedPdbCount') -lt 0 -or
        [string] (Get-JsonValue -Document $metadata -Name 'checksumManifestSha256') -cne
            (Get-Sha256 -Path (Join-Path $LayoutRoot 'SHA256SUMS.txt'))) {
        throw 'Layout metadata file accounting or checksum does not match layout v3.'
    }
}

function Assert-StructuredLayout {
    param(
        [Parameter(Mandatory)] [string] $LayoutRoot,
        [Parameter(Mandatory)] [string] $LayoutMetadataPath
    )

    if (-not (Test-Path -LiteralPath $LayoutRoot -PathType Container) -or
        -not (Test-Path -LiteralPath $LayoutMetadataPath -PathType Leaf)) {
        throw 'The win-x64 profile did not create the portable layout and its external metadata.'
    }
    Assert-NoReparsePoints -RootPath $LayoutRoot
    if (((Get-Item -LiteralPath $LayoutMetadataPath -Force).Attributes -band
            [System.IO.FileAttributes]::ReparsePoint) -ne 0) {
        throw 'Layout metadata must not be a reparse point.'
    }

    $expectedRoot = [ordered]@{
        'AIPromptManager.exe' = $false
        'README.md' = $false
        'LICENSE.txt' = $false
        'SHA256SUMS.txt' = $false
        'runtime' = $true
    }
    $rootItems = @(Get-ChildItem -LiteralPath $LayoutRoot -Force)
    if ($rootItems.Count -ne $expectedRoot.Count) {
        throw 'Portable layout v3 must contain exactly five root entries.'
    }
    foreach ($item in $rootItems) {
        if (-not $expectedRoot.Contains($item.Name) -or
            $item.PSIsContainer -ne [bool] $expectedRoot[$item.Name]) {
            throw "Unexpected portable root entry: $($item.Name)"
        }
    }

    foreach ($requiredFile in @(
            'runtime\AIPromptManager.exe',
            'runtime\AIPromptManager.dll',
            'runtime\AIPromptManager.pri',
            'runtime\AIPromptManager.deps.json',
            'runtime\AIPromptManager.runtimeconfig.json',
            'runtime\Microsoft.UI.Xaml.dll',
            'runtime\Microsoft.WindowsAppRuntime.dll',
            'runtime\coreclr.dll',
            'runtime\hostfxr.dll',
            'runtime\hostpolicy.dll',
            'runtime\System.Private.CoreLib.dll')) {
        if (-not (Test-Path -LiteralPath (Join-Path $LayoutRoot $requiredFile) -PathType Leaf)) {
            throw "Portable layout v3 is missing core payload: $requiredFile"
        }
    }
    foreach ($file in @(Get-ChildItem -LiteralPath $LayoutRoot -File -Recurse -Force)) {
        $relative = Get-RelativePath -BasePath $LayoutRoot -Path $file.FullName
        if (Test-ForbiddenPayloadPath -RelativePath $relative) {
            throw "Portable layout contains PDB, user data, or source: $($relative.Replace('\', '/'))"
        }
    }
    Assert-ChecksumManifest -LayoutRoot $LayoutRoot -ChecksumPath (Join-Path $LayoutRoot 'SHA256SUMS.txt')
    Assert-LayoutMetadata -MetadataPath $LayoutMetadataPath -LayoutRoot $LayoutRoot
}

function New-PortableZip {
    param(
        [Parameter(Mandatory)] [string] $LayoutRoot,
        [Parameter(Mandatory)] [string] $ZipPath
    )

    $stream = [System.IO.File]::Open(
        $ZipPath, [System.IO.FileMode]::CreateNew,
        [System.IO.FileAccess]::ReadWrite, [System.IO.FileShare]::None)
    try {
        $archive = [System.IO.Compression.ZipArchive]::new(
            $stream, [System.IO.Compression.ZipArchiveMode]::Create, $true)
        try {
            foreach ($file in @(Get-ChildItem -LiteralPath $LayoutRoot -File -Recurse -Force |
                    Sort-Object -Property FullName)) {
                $entryName = (Get-RelativePath -BasePath $LayoutRoot -Path $file.FullName).Replace('\', '/')
                Assert-SafeRelativePath -Path $entryName
                [System.IO.Compression.ZipFileExtensions]::CreateEntryFromFile(
                    $archive, $file.FullName, $entryName,
                    [System.IO.Compression.CompressionLevel]::Optimal) | Out-Null
            }
        }
        finally { $archive.Dispose() }
    }
    finally { $stream.Dispose() }
}

function Assert-ZipLayoutAndChecksums {
    param([Parameter(Mandatory)] [string] $ZipPath)

    $archive = [System.IO.Compression.ZipFile]::OpenRead($ZipPath)
    try {
        $entries = [System.Collections.Generic.Dictionary[string, System.IO.Compression.ZipArchiveEntry]]::new(
            $script:OrdinalIgnoreCase)
        foreach ($entry in $archive.Entries) {
            if ([string]::IsNullOrEmpty($entry.Name) -or $entry.FullName.IndexOf('\') -ge 0) {
                throw "ZIP contains a directory entry or non-portable separator: $($entry.FullName)"
            }
            Assert-SafeRelativePath -Path $entry.FullName
            if ($entries.ContainsKey($entry.FullName)) { throw "Duplicate ZIP entry: $($entry.FullName)" }
            $entries.Add($entry.FullName, $entry)

            $segments = @($entry.FullName -split '/')
            if ($segments.Count -eq 1) {
                if ($entry.FullName -cne 'AIPromptManager.exe' -and
                    $entry.FullName -cne 'README.md' -and
                    $entry.FullName -cne 'LICENSE.txt' -and
                    $entry.FullName -cne 'SHA256SUMS.txt') {
                    throw "Unexpected ZIP root file: $($entry.FullName)"
                }
            }
            elseif ($segments[0] -cne 'runtime') {
                throw "Unexpected ZIP root directory: $($segments[0])"
            }
            if (Test-ForbiddenPayloadPath -RelativePath $entry.FullName) {
                throw "ZIP contains PDB, user data, or source: $($entry.FullName)"
            }
        }

        foreach ($required in @(
                'AIPromptManager.exe', 'README.md', 'LICENSE.txt', 'SHA256SUMS.txt',
                'runtime/AIPromptManager.exe', 'runtime/AIPromptManager.dll',
                'runtime/AIPromptManager.pri', 'runtime/AIPromptManager.deps.json',
                'runtime/AIPromptManager.runtimeconfig.json', 'runtime/Microsoft.UI.Xaml.dll',
                'runtime/Microsoft.WindowsAppRuntime.dll', 'runtime/coreclr.dll',
                'runtime/hostfxr.dll', 'runtime/hostpolicy.dll',
                'runtime/System.Private.CoreLib.dll')) {
            if (-not $entries.ContainsKey($required)) { throw "ZIP is missing core payload: $required" }
        }

        $checksumStream = $entries['SHA256SUMS.txt'].Open()
        $reader = [System.IO.StreamReader]::new($checksumStream, [System.Text.Encoding]::UTF8, $true)
        try { $checksumText = $reader.ReadToEnd() }
        finally { $reader.Dispose(); $checksumStream.Dispose() }

        $observed = [System.Collections.Generic.HashSet[string]]::new($script:OrdinalIgnoreCase)
        foreach ($line in @($checksumText -split '\r?\n' |
                Where-Object { -not [string]::IsNullOrWhiteSpace($_) })) {
            if ($line -notmatch '^(?<hash>[0-9a-f]{64})  (?<path>.+)$') {
                throw "Invalid ZIP checksum line: $line"
            }
            $entryPath = $Matches.path
            Assert-SafeRelativePath -Path $entryPath
            if ($entryPath.IndexOf('\') -ge 0 -or
                $entryPath -ceq 'SHA256SUMS.txt' -or
                -not $observed.Add($entryPath) -or
                -not $entries.ContainsKey($entryPath)) {
                throw "Forbidden, duplicate, or missing ZIP checksum path: $entryPath"
            }
            $entryStream = $entries[$entryPath].Open()
            try {
                $hasher = [System.Security.Cryptography.SHA256]::Create()
                try {
                    $actual = ([System.BitConverter]::ToString(
                            $hasher.ComputeHash($entryStream))).Replace('-', '').ToLowerInvariant()
                }
                finally { $hasher.Dispose() }
            }
            finally { $entryStream.Dispose() }
            if ($actual -cne $Matches.hash) { throw "ZIP entry SHA-256 mismatch: $entryPath" }
        }
        if ($entries.Count -ne ($observed.Count + 1)) {
            throw 'ZIP SHA256SUMS.txt must cover every file except itself.'
        }
    }
    finally { $archive.Dispose() }
}

function Assert-ExternalSha256 {
    param(
        [Parameter(Mandatory)] [string] $ZipPath,
        [Parameter(Mandatory)] [string] $Sha256Path,
        [Parameter(Mandatory)] [string] $ExpectedHash
    )

    $lines = [System.IO.File]::ReadAllLines($Sha256Path, [System.Text.Encoding]::UTF8)
    if ($lines.Count -ne 1 -or
        $lines[0] -cne "$ExpectedHash  $([System.IO.Path]::GetFileName($ZipPath))" -or
        (Get-Sha256 -Path $ZipPath) -cne $ExpectedHash) {
        throw 'External ZIP SHA-256 file does not match the ZIP.'
    }
}

function Assert-PackageMetadata {
    param(
        [Parameter(Mandatory)] [string] $MetadataPath,
        [Parameter(Mandatory)] [string] $Version,
        [Parameter(Mandatory)] [string] $ZipRelativePath,
        [Parameter(Mandatory)] [string] $Sha256RelativePath,
        [Parameter(Mandatory)] [string] $ExpectedHash
    )

    $metadata = Read-JsonDocument -Path $MetadataPath
    $expected = [ordered]@{
        product = $script:ProductName
        version = $Version
        configuration = 'Release'
        platform = 'x64'
        runtimeIdentifier = 'win-x64'
        deploymentModel = $script:DeploymentModel
        rootEntry = $script:RootEntry
        innerExecutable = $script:InnerExecutable
        zipPath = $ZipRelativePath
        sha256Path = $Sha256RelativePath
        sha256 = $ExpectedHash
    }
    if ([int] (Get-JsonValue -Document $metadata -Name 'schemaVersion') -ne $script:MetadataSchemaVersion -or
        [int] (Get-JsonValue -Document $metadata -Name 'layoutVersion') -ne $script:LayoutVersion) {
        throw 'package-metadata.json must declare schemaVersion/layoutVersion 3.'
    }
    foreach ($entry in $expected.GetEnumerator()) {
        if ([string] (Get-JsonValue -Document $metadata -Name $entry.Key) -cne [string] $entry.Value) {
            throw "package-metadata.json property '$($entry.Key)' does not match the portable asset."
        }
    }
}

function Commit-PortableAssets {
    param(
        [Parameter(Mandatory)] [string[]] $SourcePaths,
        [Parameter(Mandatory)] [string[]] $DestinationPaths,
        [Parameter(Mandatory)] [string] $BackupDirectory,
        [Parameter(Mandatory)] [string] $RunRoot,
        [Parameter(Mandatory)] [scriptblock] $ValidateInstalled
    )

    if ($SourcePaths.Count -ne $DestinationPaths.Count) { throw 'Asset transaction path counts differ.' }
    $backups = [System.Collections.Generic.List[object]]::new()
    $installed = [System.Collections.Generic.List[string]]::new()
    $committed = $false
    $rollbackFailures = [System.Collections.Generic.List[string]]::new()
    try {
        $existingIndexes = @(0..($DestinationPaths.Count - 1) |
            Where-Object { Test-Path -LiteralPath $DestinationPaths[$_] })
        if ($existingIndexes.Count -gt 0) { New-Item -ItemType Directory -Path $BackupDirectory | Out-Null }
        foreach ($index in $existingIndexes) {
            $backupPath = Join-Path $BackupDirectory ([System.IO.Path]::GetFileName($DestinationPaths[$index]))
            Move-Item -LiteralPath $DestinationPaths[$index] -Destination $backupPath
            $backups.Add([pscustomobject]@{ FinalPath = $DestinationPaths[$index]; BackupPath = $backupPath })
        }
        for ($index = 0; $index -lt $SourcePaths.Count; $index++) {
            if (Test-Path -LiteralPath $DestinationPaths[$index]) {
                throw "Asset destination became occupied: $($DestinationPaths[$index])"
            }
            Move-Item -LiteralPath $SourcePaths[$index] -Destination $DestinationPaths[$index]
            $installed.Add($DestinationPaths[$index])
        }
        & $ValidateInstalled
        $committed = $true
    }
    finally {
        if (-not $committed) {
            for ($index = $installed.Count - 1; $index -ge 0; $index--) {
                try {
                    if (Test-Path -LiteralPath $installed[$index] -PathType Leaf) {
                        Remove-Item -LiteralPath $installed[$index] -Force
                    }
                }
                catch { $rollbackFailures.Add("remove '$($installed[$index])': $($_.Exception.Message)") }
            }
            for ($index = $backups.Count - 1; $index -ge 0; $index--) {
                try {
                    if (Test-Path -LiteralPath $backups[$index].BackupPath -PathType Leaf) {
                        if (Test-Path -LiteralPath $backups[$index].FinalPath) {
                            throw "destination is occupied"
                        }
                        Move-Item -LiteralPath $backups[$index].BackupPath -Destination $backups[$index].FinalPath
                    }
                }
                catch { $rollbackFailures.Add("restore '$($backups[$index].FinalPath)': $($_.Exception.Message)") }
            }
            if ($rollbackFailures.Count -gt 0) {
                $sentinel = Join-Path $RunRoot '.rollback-incomplete'
                [System.IO.File]::WriteAllLines($sentinel, $rollbackFailures.ToArray(), $script:Utf8NoBom)
                foreach ($failure in $rollbackFailures) { [Console]::Error.WriteLine("Rollback incomplete: $failure") }
            }
        }
    }
}

function Invoke-PortablePackaging {
param(
    [Parameter(Mandatory)] [string] $ScriptRoot,
    [Parameter(Mandatory)] [string] $WorkingDirectory,
    [Parameter()] [string] $OutputDirectory,
    [Parameter()] [switch] $NoRestore,
    [Parameter()] [switch] $Force
)

$workspaceRoot = [System.IO.Path]::GetFullPath((Join-Path $ScriptRoot '..'))
$projectPath = Join-Path $workspaceRoot 'AIPromptManager.csproj'
$publishProfilePath = Join-Path $workspaceRoot 'Properties\PublishProfiles\win-x64.pubxml'

foreach ($requiredInput in @($projectPath, $publishProfilePath)) {
    if (-not (Test-Path -LiteralPath $requiredInput -PathType Leaf)) {
        throw "Required portable publishing input not found: $requiredInput"
    }
    Assert-PathChainHasNoReparsePoint -Path $requiredInput -BoundaryRoot $workspaceRoot
}
if ([string]::IsNullOrWhiteSpace($OutputDirectory)) {
    $OutputDirectory = Join-Path $workspaceRoot 'artifacts'
}
$outputRoot = Get-NormalizedPath -Path $OutputDirectory -BasePath $WorkingDirectory
if (-not (Test-PathWithinRoot -CandidatePath $outputRoot -RootPath $workspaceRoot) -or
    (Test-PathsEqual -FirstPath $outputRoot -SecondPath $workspaceRoot)) {
    throw "OutputDirectory must be a dedicated child of the project workspace: $outputRoot"
}
Assert-PathChainHasNoReparsePoint -Path $outputRoot -BoundaryRoot $workspaceRoot

$version = Get-ProjectVersion -Path $projectPath
$assetName = "$($script:ProductName)-$version-win-x64-portable"
$finalZipPath = Join-Path $outputRoot "$assetName.zip"
$finalHashPath = "$finalZipPath.sha256"
$finalMetadataPath = Join-Path $outputRoot 'package-metadata.json'
$finalPaths = @($finalZipPath, $finalHashPath, $finalMetadataPath)

New-Item -ItemType Directory -Path $outputRoot -Force | Out-Null
Assert-PathChainHasNoReparsePoint -Path $outputRoot -BoundaryRoot $workspaceRoot
$lockPath = Join-Path $outputRoot '.publish-portable.lock'
$lockStream = $null
try {
    try {
        $lockStream = [System.IO.FileStream]::new(
            $lockPath, [System.IO.FileMode]::OpenOrCreate,
            [System.IO.FileAccess]::ReadWrite, [System.IO.FileShare]::None,
            4096, [System.IO.FileOptions]::DeleteOnClose)
        $lockBytes = $script:Utf8NoBom.GetBytes("pid=$PID`nstartedUtc=$([DateTime]::UtcNow.ToString('O'))`n")
        $lockStream.SetLength(0)
        $lockStream.Write($lockBytes, 0, $lockBytes.Length)
        $lockStream.Flush($true)
    }
    catch [System.IO.IOException] {
        throw "Another portable packaging process owns OutputDirectory '$outputRoot'."
    }

    $existingPaths = @($finalPaths | Where-Object { Test-Path -LiteralPath $_ })
    if ($existingPaths.Count -gt 0 -and -not $Force) {
        throw "Output assets already exist. Use -Force to replace only: $($existingPaths -join ', ')"
    }
    foreach ($path in $existingPaths) {
        if (-not (Test-Path -LiteralPath $path -PathType Leaf)) {
            throw "Refusing to replace a non-file output asset: $path"
        }
        Assert-PathChainHasNoReparsePoint -Path $path -BoundaryRoot $workspaceRoot
    }

    $workRoot = Join-Path $outputRoot '.portable-work'
    Assert-PathChainHasNoReparsePoint -Path $workRoot -BoundaryRoot $workspaceRoot
    $runPrefix = 'run-'
    $runRoot = Join-Path $workRoot ($runPrefix + [Guid]::NewGuid().ToString('N'))
    New-Item -ItemType Directory -Path $runRoot -Force | Out-Null
    $layoutRoot = Join-Path $runRoot 'layout'
    $layoutMetadataPath = Join-Path $runRoot 'layout-metadata.json'
    $temporaryZipPath = Join-Path $runRoot "$assetName.zip"
    $temporaryHashPath = "$temporaryZipPath.sha256"
    $temporaryMetadataPath = Join-Path $runRoot 'package-metadata.json'
    try {
        $msbuildPath = Get-VsAmd64MsBuildPath
        if (-not $NoRestore) {
            Invoke-CheckedProcess -FilePath (Get-DotNetPath) -Arguments @(
                'restore', $projectPath, '-r', 'win-x64') -Description 'dotnet restore -r win-x64'
        }

        $publishStartedUtc = [DateTime]::UtcNow
        $publishArguments = @(
            $projectPath,
            '/t:Publish',
            '/p:PublishProfile=win-x64',
            '/p:Configuration=Release',
            '/p:Platform=x64',
            '/p:RuntimeIdentifier=win-x64',
            "/p:PublishDir=$layoutRoot",
            "/p:PublishUrl=$layoutRoot",
            "/p:AipmPortableOutputDir=$layoutRoot",
            "/p:AipmPortableMetadataPath=$layoutMetadataPath")
        if ($NoRestore) { $publishArguments += '/p:Restore=false' }
        Invoke-CheckedProcess -FilePath $msbuildPath -Arguments $publishArguments `
            -Description 'Visual Studio amd64 MSBuild Publish'

        Assert-StructuredLayout -LayoutRoot $layoutRoot -LayoutMetadataPath $layoutMetadataPath
        if ((Get-Item -LiteralPath $layoutMetadataPath -Force).LastWriteTimeUtc -lt
            $publishStartedUtc.AddSeconds(-2)) {
            throw 'Layout metadata was not refreshed by this Publish invocation.'
        }

        New-PortableZip -LayoutRoot $layoutRoot -ZipPath $temporaryZipPath
        Assert-ZipLayoutAndChecksums -ZipPath $temporaryZipPath
        $zipHash = Get-Sha256 -Path $temporaryZipPath
        [System.IO.File]::WriteAllText(
            $temporaryHashPath,
            "$zipHash  $([System.IO.Path]::GetFileName($finalZipPath))`n",
            $script:Utf8NoBom)

        $zipRelativePath = (Get-RelativePath -BasePath $workspaceRoot -Path $finalZipPath).Replace('\', '/')
        $hashRelativePath = (Get-RelativePath -BasePath $workspaceRoot -Path $finalHashPath).Replace('\', '/')
        $metadata = [ordered]@{
            schemaVersion = $script:MetadataSchemaVersion
            layoutVersion = $script:LayoutVersion
            product = $script:ProductName
            version = $version
            configuration = 'Release'
            platform = 'x64'
            runtimeIdentifier = 'win-x64'
            deploymentModel = $script:DeploymentModel
            rootEntry = $script:RootEntry
            innerExecutable = $script:InnerExecutable
            zipPath = $zipRelativePath
            sha256Path = $hashRelativePath
            sha256 = $zipHash
        }
        [System.IO.File]::WriteAllText(
            $temporaryMetadataPath, "$(($metadata | ConvertTo-Json -Depth 3))`n", $script:Utf8NoBom)
        Assert-ExternalSha256 -ZipPath $temporaryZipPath -Sha256Path $temporaryHashPath -ExpectedHash $zipHash
        Assert-PackageMetadata -MetadataPath $temporaryMetadataPath -Version $version `
            -ZipRelativePath $zipRelativePath -Sha256RelativePath $hashRelativePath -ExpectedHash $zipHash

        $validation = {
            Assert-ZipLayoutAndChecksums -ZipPath $finalZipPath
            Assert-ExternalSha256 -ZipPath $finalZipPath -Sha256Path $finalHashPath -ExpectedHash $zipHash
            Assert-PackageMetadata -MetadataPath $finalMetadataPath -Version $version `
                -ZipRelativePath $zipRelativePath -Sha256RelativePath $hashRelativePath -ExpectedHash $zipHash
        }
        Commit-PortableAssets `
            -SourcePaths @($temporaryZipPath, $temporaryHashPath, $temporaryMetadataPath) `
            -DestinationPaths $finalPaths `
            -BackupDirectory (Join-Path $runRoot 'previous-assets') `
            -RunRoot $runRoot `
            -ValidateInstalled $validation

        Write-Host "Portable asset created: $finalZipPath"
        Write-Host "SHA-256: $zipHash"
    }
    finally {
        if (-not (Test-Path -LiteralPath (Join-Path $runRoot '.rollback-incomplete')) -and
            (Test-Path -LiteralPath $runRoot)) {
            Remove-OwnedDirectory -Path $runRoot -AllowedRoot $workRoot -ExpectedLeafPrefix $runPrefix
        }
        if (Test-Path -LiteralPath $workRoot -PathType Container) {
            if (@(Get-ChildItem -LiteralPath $workRoot -Force).Count -eq 0) {
                Remove-Item -LiteralPath $workRoot -Force
            }
        }
    }
}
finally {
    if ($null -ne $lockStream) { $lockStream.Dispose() }
}
}

Invoke-PortablePackaging `
    -ScriptRoot $PSScriptRoot `
    -WorkingDirectory $PWD.Path `
    -OutputDirectory $OutputDirectory `
    -NoRestore:$NoRestore `
    -Force:$Force
