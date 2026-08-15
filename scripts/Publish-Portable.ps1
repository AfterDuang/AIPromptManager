[CmdletBinding()]
param(
    [string] $OutputDirectory,
    [switch] $NoRestore,
    [switch] $Force
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Xml.Linq
Add-Type -AssemblyName System.IO.Compression
Add-Type -AssemblyName System.IO.Compression.FileSystem

$script:ProductName = 'AIPromptManager'
$script:SchemaVersion = 4
$script:LayoutVersion = 4
$script:DeploymentModel = 'sdk-self-contained-folder'
$script:RootEntry = 'AIPromptManager.exe'
$script:Utf8NoBom = [System.Text.UTF8Encoding]::new($false)
$script:OrdinalIgnoreCase = [System.StringComparer]::OrdinalIgnoreCase

function Get-FullPath([string] $Path, [string] $BasePath) {
    if ([System.IO.Path]::IsPathRooted($Path)) { return [System.IO.Path]::GetFullPath($Path) }
    return [System.IO.Path]::GetFullPath((Join-Path $BasePath $Path))
}

function Test-PathInside([string] $Path, [string] $Root) {
    $rootPath = [System.IO.Path]::GetFullPath($Root).TrimEnd('\', '/') + '\'
    return [System.IO.Path]::GetFullPath($Path).StartsWith(
        $rootPath, [System.StringComparison]::OrdinalIgnoreCase)
}

function Get-RelativePath([string] $Root, [string] $Path) {
    if (-not (Test-PathInside $Path $Root)) { throw "Path is outside root: $Path" }
    $rootUri = [Uri]::new([System.IO.Path]::GetFullPath($Root).TrimEnd('\', '/') + '\')
    $pathUri = [Uri]::new([System.IO.Path]::GetFullPath($Path))
    return [Uri]::UnescapeDataString($rootUri.MakeRelativeUri($pathUri).ToString()).Replace('/', '\')
}

function Assert-NoReparsePoint([string] $Root) {
    foreach ($item in @((Get-Item -LiteralPath $Root -Force)) +
        @(Get-ChildItem -LiteralPath $Root -Force -Recurse)) {
        if (($item.Attributes -band [System.IO.FileAttributes]::ReparsePoint) -ne 0) {
            throw "Reparse-point path is not allowed: $($item.FullName)"
        }
    }
}

function Remove-OwnedRun([string] $Path, [string] $WorkRoot) {
    $fullPath = [System.IO.Path]::GetFullPath($Path)
    if (-not (Test-PathInside $fullPath $WorkRoot) -or
        -not [System.IO.Path]::GetFileName($fullPath).StartsWith(
            'run-', [System.StringComparison]::Ordinal)) {
        throw "Refusing to remove unowned temporary directory: $fullPath"
    }
    if (Test-Path -LiteralPath $fullPath) {
        Assert-NoReparsePoint $fullPath
        Remove-Item -LiteralPath $fullPath -Recurse -Force
    }
}

function Get-Sha256([string] $Path) {
    $stream = [System.IO.File]::OpenRead($Path)
    $algorithm = [System.Security.Cryptography.SHA256]::Create()
    try {
        return ([System.BitConverter]::ToString($algorithm.ComputeHash($stream))).Replace('-', '').ToLowerInvariant()
    }
    finally {
        $algorithm.Dispose()
        $stream.Dispose()
    }
}

function Get-ProjectVersion([string] $ProjectPath) {
    $document = [System.Xml.Linq.XDocument]::Load($ProjectPath)
    $versions = @($document.Descendants() |
        Where-Object { $_.Name.LocalName -ceq 'Version' } |
        ForEach-Object { $_.Value.Trim() } |
        Where-Object { -not [string]::IsNullOrWhiteSpace($_) })
    if ($versions.Count -ne 1 -or
        $versions[0] -notmatch '^(?:0|[1-9][0-9]*)\.(?:0|[1-9][0-9]*)\.(?:0|[1-9][0-9]*)$') {
        throw 'AIPromptManager.csproj must contain exactly one stable three-part Version.'
    }
    return $versions[0]
}

function Get-VsAmd64MsBuildPath {
    $candidates = [System.Collections.Generic.List[string]]::new()
    $command = Get-Command vswhere.exe -CommandType Application -ErrorAction SilentlyContinue |
        Select-Object -First 1
    if ($null -ne $command) { $candidates.Add($command.Source) }
    if (-not [string]::IsNullOrWhiteSpace(${env:ProgramFiles(x86)})) {
        $candidates.Add((Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer\vswhere.exe'))
    }
    foreach ($vswhere in $candidates) {
        if (-not (Test-Path -LiteralPath $vswhere -PathType Leaf)) { continue }
        $results = @(& $vswhere -latest -products '*' -requires Microsoft.Component.MSBuild -find 'MSBuild\**\Bin\amd64\MSBuild.exe')
        if ($LASTEXITCODE -ne 0) { continue }
        foreach ($result in $results) {
            $path = ([string] $result).Trim()
            if ((Test-Path -LiteralPath $path -PathType Leaf) -and
                [System.IO.Path]::GetFileName((Split-Path -Parent $path)) -ieq 'amd64') {
                return [System.IO.Path]::GetFullPath($path)
            }
        }
    }
    throw 'Visual Studio amd64 MSBuild.exe was not found through vswhere.'
}

function Get-DotNetPath {
    $command = Get-Command dotnet.exe -CommandType Application -ErrorAction SilentlyContinue |
        Select-Object -First 1
    if ($null -eq $command) { throw 'dotnet.exe was not found on PATH.' }
    return $command.Source
}

function Invoke-CheckedProcess([string] $FilePath, [string[]] $Arguments, [string] $Description) {
    & $FilePath @Arguments
    if ($LASTEXITCODE -ne 0) { throw "$Description failed with exit code $LASTEXITCODE." }
}

function Test-ForbiddenPayload([string] $RelativePath) {
    foreach ($segment in @($RelativePath -split '[\\/]')) {
        if ($segment -in @('Project', 'Projects', 'Providers', 'bin', 'obj', 'source', 'src', '.git', 'runtime')) {
            return $true
        }
    }
    return [System.IO.Path]::GetExtension($RelativePath) -in @(
        '.pdb', '.cs', '.xaml', '.csproj', '.sln', '.slnx', '.vcxproj',
        '.props', '.targets', '.pubxml', '.ps1', '.cmd', '.bat', '.user', '.suo')
}

function Get-PeMachine([string] $Path) {
    $stream = [System.IO.File]::OpenRead($Path)
    $reader = [System.IO.BinaryReader]::new($stream)
    try {
        if ($stream.Length -lt 0x88 -or $reader.ReadUInt16() -ne 0x5A4D) { throw "Invalid PE: $Path" }
        $stream.Position = 0x3C
        $offset = $reader.ReadInt32()
        if ($offset -lt 0x40 -or ([long] $offset + 6) -gt $stream.Length) { throw "Invalid PE: $Path" }
        $stream.Position = $offset
        if ($reader.ReadUInt32() -ne 0x00004550) { throw "Invalid PE: $Path" }
        return $reader.ReadUInt16()
    }
    finally {
        $reader.Dispose()
        $stream.Dispose()
    }
}

function Assert-StandardPublish([string] $PublishRoot) {
    if (-not (Test-Path -LiteralPath $PublishRoot -PathType Container)) {
        throw "Publish did not create: $PublishRoot"
    }
    Assert-NoReparsePoint $PublishRoot
    $required = @(
        'AIPromptManager.exe', 'AIPromptManager.dll', 'AIPromptManager.pri',
        'AIPromptManager.deps.json', 'AIPromptManager.runtimeconfig.json',
        'Microsoft.UI.Xaml.dll', 'Microsoft.WindowsAppRuntime.dll',
        'coreclr.dll', 'hostfxr.dll', 'hostpolicy.dll', 'System.Private.CoreLib.dll',
        'README.md', 'LICENSE.txt')
    foreach ($name in $required) {
        if (-not (Test-Path -LiteralPath (Join-Path $PublishRoot $name) -PathType Leaf)) {
            throw "Required standard publish root file is missing: $name"
        }
    }
    if ((Get-PeMachine (Join-Path $PublishRoot $script:RootEntry)) -ne 0x8664) {
        throw 'AIPromptManager.exe is not x64.'
    }
    $files = @(Get-ChildItem -LiteralPath $PublishRoot -File -Recurse -Force)
    foreach ($file in $files) {
        $relative = Get-RelativePath $PublishRoot $file.FullName
        if (Test-ForbiddenPayload $relative) {
            throw "Forbidden source, build, user-data, symbol, or obsolete path entered publish output: $relative"
        }
    }
    return $files.Count
}

function New-PortableZip([string] $PublishRoot, [string] $ZipPath) {
    $stream = [System.IO.File]::Open($ZipPath, [System.IO.FileMode]::CreateNew)
    $archive = [System.IO.Compression.ZipArchive]::new(
        $stream, [System.IO.Compression.ZipArchiveMode]::Create, $false)
    try {
        foreach ($file in @(Get-ChildItem -LiteralPath $PublishRoot -File -Recurse -Force |
                Sort-Object FullName)) {
            $name = (Get-RelativePath $PublishRoot $file.FullName).Replace('\', '/')
            $entry = $archive.CreateEntry($name, [System.IO.Compression.CompressionLevel]::Optimal)
            $input = [System.IO.File]::OpenRead($file.FullName)
            $output = $entry.Open()
            try { $input.CopyTo($output) }
            finally { $output.Dispose(); $input.Dispose() }
        }
    }
    finally { $archive.Dispose(); $stream.Dispose() }
}

function Assert-PortableZip([string] $ZipPath) {
    $stream = [System.IO.File]::OpenRead($ZipPath)
    $archive = [System.IO.Compression.ZipArchive]::new(
        $stream, [System.IO.Compression.ZipArchiveMode]::Read, $false)
    try {
        $entries = @($archive.Entries | Where-Object { -not $_.FullName.EndsWith('/') })
        $names = [System.Collections.Generic.HashSet[string]]::new($script:OrdinalIgnoreCase)
        foreach ($entry in $entries) {
            $name = $entry.FullName.Replace('\', '/')
            if ($name.StartsWith('/') -or $name -match '(^|/)\.\.(/|$)' -or -not $names.Add($name)) {
                throw "Unsafe or duplicate ZIP entry: $name"
            }
            if (Test-ForbiddenPayload $name) { throw "Forbidden path entered portable ZIP: $name" }
        }
        foreach ($name in @(
                'AIPromptManager.exe', 'AIPromptManager.dll', 'AIPromptManager.pri',
                'AIPromptManager.deps.json', 'AIPromptManager.runtimeconfig.json',
                'README.md', 'LICENSE.txt')) {
            if (-not $names.Contains($name)) { throw "Required ZIP root file is missing: $name" }
        }
        return $entries.Count
    }
    finally { $archive.Dispose(); $stream.Dispose() }
}

function Read-Metadata([string] $Path) {
    try { return [System.IO.File]::ReadAllText($Path, [System.Text.Encoding]::UTF8) | ConvertFrom-Json }
    catch { throw "Invalid package metadata: $($_.Exception.Message)" }
}

function Assert-Assets([string] $ZipPath, [string] $HashPath, [string] $MetadataPath,
    [string] $Version, [string] $ZipRelative, [string] $HashRelative, [string] $ExpectedHash) {
    $fileCount = Assert-PortableZip $ZipPath
    $line = [System.IO.File]::ReadAllText($HashPath, [System.Text.Encoding]::UTF8).Trim()
    if ($line -cne "$ExpectedHash  $([System.IO.Path]::GetFileName($ZipPath))" -or
        (Get-Sha256 $ZipPath) -cne $ExpectedHash) { throw 'External SHA-256 does not match ZIP.' }
    $metadata = Read-Metadata $MetadataPath
    $expected = [ordered]@{
        schemaVersion = 4; layoutVersion = 4; product = $script:ProductName; version = $Version
        configuration = 'Release'; platform = 'x64'; runtimeIdentifier = 'win-x64'
        deploymentModel = $script:DeploymentModel; rootEntry = $script:RootEntry
        fileCount = $fileCount; zipPath = $ZipRelative; sha256Path = $HashRelative; sha256 = $ExpectedHash
    }
    foreach ($pair in $expected.GetEnumerator()) {
        $property = $metadata.PSObject.Properties[$pair.Key]
        if ($null -eq $property -or [string] $property.Value -cne [string] $pair.Value) {
            throw "Package metadata mismatch: $($pair.Key)"
        }
    }
    $inner = $metadata.PSObject.Properties['innerExecutable']
    if ($null -eq $inner -or $null -ne $inner.Value) { throw 'innerExecutable must be JSON null.' }
}

function Commit-Assets([string[]] $Sources, [string[]] $Destinations, [string] $BackupRoot,
    [string] $RunRoot, [scriptblock] $Validate) {
    $backups = [System.Collections.Generic.List[object]]::new()
    $installed = [System.Collections.Generic.List[string]]::new()
    $committed = $false
    try {
        $existing = @(0..($Destinations.Count - 1) | Where-Object { Test-Path -LiteralPath $Destinations[$_] })
        if ($existing.Count -gt 0) { New-Item -ItemType Directory -Path $BackupRoot | Out-Null }
        foreach ($index in $existing) {
            $backup = Join-Path $BackupRoot ([System.IO.Path]::GetFileName($Destinations[$index]))
            Move-Item -LiteralPath $Destinations[$index] -Destination $backup
            $backups.Add([pscustomobject]@{ Final = $Destinations[$index]; Backup = $backup })
        }
        for ($index = 0; $index -lt $Sources.Count; $index++) {
            Move-Item -LiteralPath $Sources[$index] -Destination $Destinations[$index]
            $installed.Add($Destinations[$index])
        }
        & $Validate
        $committed = $true
    }
    finally {
        if (-not $committed) {
            foreach ($path in @($installed)) {
                if (Test-Path -LiteralPath $path -PathType Leaf) { Remove-Item -LiteralPath $path -Force }
            }
            foreach ($item in @($backups)) {
                if (Test-Path -LiteralPath $item.Backup -PathType Leaf) {
                    Move-Item -LiteralPath $item.Backup -Destination $item.Final
                }
            }
        }
    }
}

function Invoke-PortablePackaging([string] $ScriptRoot, [string] $WorkingDirectory,
    [string] $OutputDirectory, [switch] $NoRestore, [switch] $Force) {
    $workspace = [System.IO.Path]::GetFullPath((Join-Path $ScriptRoot '..'))
    $project = Join-Path $workspace 'AIPromptManager.csproj'
    $profile = Join-Path $workspace 'Properties\PublishProfiles\win-x64.pubxml'
    foreach ($path in @($project, $profile, (Join-Path $workspace 'README.md'), (Join-Path $workspace 'LICENSE.txt'))) {
        if (-not (Test-Path -LiteralPath $path -PathType Leaf)) { throw "Required input is missing: $path" }
    }
    if ([string]::IsNullOrWhiteSpace($OutputDirectory)) { $OutputDirectory = Join-Path $workspace 'artifacts' }
    $output = Get-FullPath $OutputDirectory $WorkingDirectory
    if (-not (Test-PathInside $output $workspace)) { throw 'OutputDirectory must be a dedicated child of the workspace.' }
    $version = Get-ProjectVersion $project
    $baseName = "$($script:ProductName)-$version-win-x64-portable"
    $finalZip = Join-Path $output "$baseName.zip"
    $finalHash = "$finalZip.sha256"
    $finalMetadata = Join-Path $output 'package-metadata.json'
    $destinations = @($finalZip, $finalHash, $finalMetadata)
    New-Item -ItemType Directory -Path $output -Force | Out-Null

    $lock = $null
    try {
        try {
            $lock = [System.IO.FileStream]::new((Join-Path $output '.publish-portable.lock'),
                [System.IO.FileMode]::OpenOrCreate, [System.IO.FileAccess]::ReadWrite,
                [System.IO.FileShare]::None, 4096, [System.IO.FileOptions]::DeleteOnClose)
        }
        catch [System.IO.IOException] { throw 'Another portable packaging process owns OutputDirectory.' }
        $existing = @($destinations | Where-Object { Test-Path -LiteralPath $_ })
        if ($existing.Count -gt 0 -and -not $Force) { throw 'Output assets exist. Use -Force to replace them.' }
        foreach ($path in $existing) {
            if (-not (Test-Path -LiteralPath $path -PathType Leaf)) { throw "Refusing to replace non-file: $path" }
        }

        $work = Join-Path $output '.portable-work'
        $run = Join-Path $work ('run-' + [Guid]::NewGuid().ToString('N'))
        New-Item -ItemType Directory -Path $run -Force | Out-Null
        try {
            $publish = Join-Path $run 'publish'
            if (-not $NoRestore) {
                Invoke-CheckedProcess (Get-DotNetPath) @('restore', $project, '-r', 'win-x64') 'dotnet restore'
            }
            $arguments = @($project, '/t:Publish', '/p:PublishProfile=win-x64',
                '/p:Configuration=Release', '/p:Platform=x64', '/p:RuntimeIdentifier=win-x64',
                "/p:PublishDir=$publish", "/p:PublishUrl=$publish")
            if ($NoRestore) { $arguments += '/p:Restore=false' }
            Invoke-CheckedProcess (Get-VsAmd64MsBuildPath) $arguments 'Visual Studio amd64 MSBuild Publish'
            [System.IO.File]::Copy((Join-Path $workspace 'README.md'), (Join-Path $publish 'README.md'), $true)
            [System.IO.File]::Copy((Join-Path $workspace 'LICENSE.txt'), (Join-Path $publish 'LICENSE.txt'), $true)
            $count = Assert-StandardPublish $publish
            $tempZip = Join-Path $run "$baseName.zip"
            $tempHash = "$tempZip.sha256"
            $tempMetadata = Join-Path $run 'package-metadata.json'
            New-PortableZip $publish $tempZip
            if ((Assert-PortableZip $tempZip) -ne $count) { throw 'ZIP file count differs from publish output.' }
            $hash = Get-Sha256 $tempZip
            [System.IO.File]::WriteAllText($tempHash,
                "$hash  $([System.IO.Path]::GetFileName($finalZip))`n", $script:Utf8NoBom)
            $zipRelative = (Get-RelativePath $workspace $finalZip).Replace('\', '/')
            $hashRelative = (Get-RelativePath $workspace $finalHash).Replace('\', '/')
            $metadata = [ordered]@{
                schemaVersion = 4; layoutVersion = 4; product = $script:ProductName; version = $version
                configuration = 'Release'; platform = 'x64'; runtimeIdentifier = 'win-x64'
                deploymentModel = $script:DeploymentModel; rootEntry = $script:RootEntry
                innerExecutable = $null; fileCount = $count; zipPath = $zipRelative
                sha256Path = $hashRelative; sha256 = $hash
            }
            [System.IO.File]::WriteAllText($tempMetadata,
                "$($metadata | ConvertTo-Json -Depth 3)`n", $script:Utf8NoBom)
            Assert-Assets $tempZip $tempHash $tempMetadata $version $zipRelative $hashRelative $hash
            $validate = { Assert-Assets $finalZip $finalHash $finalMetadata $version $zipRelative $hashRelative $hash }
            Commit-Assets @($tempZip, $tempHash, $tempMetadata) $destinations (Join-Path $run 'backup') $run $validate
            Write-Host "Portable asset created: $finalZip"
            Write-Host "SHA-256: $hash"
        }
        finally {
            if (Test-Path -LiteralPath $run) { Remove-OwnedRun $run $work }
            if ((Test-Path -LiteralPath $work) -and @(Get-ChildItem -LiteralPath $work -Force).Count -eq 0) {
                Remove-Item -LiteralPath $work -Force
            }
        }
    }
    finally { if ($null -ne $lock) { $lock.Dispose() } }
}

if ($MyInvocation.InvocationName -ne '.') {
    Invoke-PortablePackaging $PSScriptRoot $PWD.Path $OutputDirectory -NoRestore:$NoRestore -Force:$Force
}
