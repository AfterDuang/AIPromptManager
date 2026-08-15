[CmdletBinding()]
param()

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$script:Utf8NoBom = [System.Text.UTF8Encoding]::new($false)
$script:Prefix = 'AIPromptManager-portable-test-'
$script:TestRoot = Join-Path ([System.IO.Path]::GetTempPath()) (
    $script:Prefix + [Guid]::NewGuid().ToString('N') + ' unicode [#]')
$script:Publisher = Join-Path $PSScriptRoot 'Publish-Portable.ps1'
$script:Mode = 'Valid'
$script:Arguments = @()

function Write-Text([string] $Path, [string] $Text) {
    $parent = Split-Path -Parent $Path
    if (-not (Test-Path -LiteralPath $parent)) { New-Item -ItemType Directory -Path $parent -Force | Out-Null }
    [System.IO.File]::WriteAllText($Path, $Text, $script:Utf8NoBom)
}

function Write-X64Pe([string] $Path) {
    $bytes = New-Object byte[] 768
    $bytes[0] = 0x4D; $bytes[1] = 0x5A
    [System.BitConverter]::GetBytes([int] 0x80).CopyTo($bytes, 0x3C)
    $bytes[0x80] = 0x50; $bytes[0x81] = 0x45
    [System.BitConverter]::GetBytes([uint16] 0x8664).CopyTo($bytes, 0x84)
    [System.IO.File]::WriteAllBytes($Path, $bytes)
}

function Assert-True([bool] $Condition, [string] $Message) {
    if (-not $Condition) { throw "TEST ASSERTION FAILED: $Message" }
}

function Assert-Rejected([scriptblock] $Action, [string] $Pattern, [string] $Message) {
    $rejected = $false
    try { & $Action | Out-Null }
    catch { $rejected = $_.Exception.Message -like $Pattern }
    Assert-True $rejected $Message
}

function Assert-Parser([string] $Path) {
    $tokens = $null; $errors = $null
    [void][System.Management.Automation.Language.Parser]::ParseFile(
        (Resolve-Path -LiteralPath $Path).Path, [ref] $tokens, [ref] $errors)
    if ($errors.Count -gt 0) { throw "Parser error in $Path`: $($errors[0].Message)" }
}

function Write-FakePublish([string] $Root, [string] $Mode) {
    New-Item -ItemType Directory -Path $Root -Force | Out-Null
    Write-X64Pe (Join-Path $Root 'AIPromptManager.exe')
    foreach ($name in @(
            'AIPromptManager.dll', 'AIPromptManager.pri', 'AIPromptManager.deps.json',
            'AIPromptManager.runtimeconfig.json', 'Microsoft.UI.Xaml.dll',
            'Microsoft.WindowsAppRuntime.dll', 'coreclr.dll', 'hostfxr.dll',
            'hostpolicy.dll', 'System.Private.CoreLib.dll')) {
        Write-Text (Join-Path $Root $name) "fake:$name"
    }
    Write-Text (Join-Path $Root 'Assets\icon test.png') 'image'
    Write-Text (Join-Path $Root 'runtimes\win-x64\native\optional.dll') 'native'
    switch ($Mode) {
        'Pdb' { Write-Text (Join-Path $Root 'leaked.pdb') 'symbols' }
        'UserData' { Write-Text (Join-Path $Root 'Project\project.json') '{}' }
        'Obsolete' { Write-Text (Join-Path $Root 'runtime\payload.dll') 'old' }
        'Source' { Write-Text (Join-Path $Root 'source\renamed.dll') 'source' }
        'Providers' { Write-Text (Join-Path $Root 'Providers\provider.json') '{}' }
        'Bin' { Write-Text (Join-Path $Root 'bin\payload.dll') 'build' }
        'Obj' { Write-Text (Join-Path $Root 'obj\payload.dll') 'build' }
    }
}

function Get-ZipNames([string] $Path) {
    $stream = [System.IO.File]::OpenRead($Path)
    $archive = [System.IO.Compression.ZipArchive]::new(
        $stream, [System.IO.Compression.ZipArchiveMode]::Read, $false)
    try { return @($archive.Entries | ForEach-Object FullName) }
    finally { $archive.Dispose(); $stream.Dispose() }
}

try {
    New-Item -ItemType Directory -Path $script:TestRoot | Out-Null
    Assert-Parser $script:Publisher
    Assert-Parser $PSCommandPath
    . $script:Publisher

    $workspace = Join-Path $script:TestRoot 'workspace unicode [#]'
    $scripts = Join-Path $workspace 'scripts'
    $profiles = Join-Path $workspace 'Properties\PublishProfiles'
    New-Item -ItemType Directory -Path $scripts -Force | Out-Null
    New-Item -ItemType Directory -Path $profiles -Force | Out-Null
    Write-Text (Join-Path $workspace 'AIPromptManager.csproj') `
        '<Project><PropertyGroup><Version>1.2.0</Version></PropertyGroup></Project>'
    Write-Text (Join-Path $profiles 'win-x64.pubxml') '<Project />'
    Write-Text (Join-Path $workspace 'README.md') '# readme'
    Write-Text (Join-Path $workspace 'LICENSE.txt') 'license'
    $fakeMsBuild = Join-Path $script:TestRoot 'fake amd64 MSBuild.exe'
    Write-Text $fakeMsBuild 'not executed'

    function Get-VsAmd64MsBuildPath { return $fakeMsBuild }
    function Invoke-CheckedProcess([string] $FilePath, [string[]] $Arguments, [string] $Description) {
        if ($Description -ne 'Visual Studio amd64 MSBuild Publish') {
            throw "Unexpected process: $Description"
        }
        $script:Arguments = @($Arguments)
        $publishArgs = @($Arguments | Where-Object { $_ -like '/p:PublishDir=*' })
        if ($publishArgs.Count -ne 1) { throw 'Fake MSBuild did not receive one PublishDir.' }
        Write-FakePublish $publishArgs[0].Substring('/p:PublishDir='.Length) $script:Mode
    }

    $output = Join-Path $workspace 'artifacts unicode [#]'
    Invoke-PortablePackaging $scripts $workspace $output -NoRestore
    $zip = Join-Path $output 'AIPromptManager-1.2.0-win-x64-portable.zip'
    $sha = "$zip.sha256"
    $metadataPath = Join-Path $output 'package-metadata.json'
    foreach ($path in @($zip, $sha, $metadataPath)) {
        Assert-True (Test-Path -LiteralPath $path -PathType Leaf) "missing $path"
    }
    foreach ($argument in @('/t:Publish', '/p:PublishProfile=win-x64',
            '/p:Configuration=Release', '/p:Platform=x64', '/p:RuntimeIdentifier=win-x64',
            '/p:Restore=false')) {
        Assert-True ($script:Arguments -contains $argument) "missing MSBuild argument $argument"
    }
    Assert-True (@($script:Arguments | Where-Object { $_ -like '/p:Aipm*' }).Count -eq 0) `
        'obsolete custom property was supplied'

    $names = @(Get-ZipNames $zip)
    foreach ($name in @('AIPromptManager.exe', 'AIPromptManager.dll', 'AIPromptManager.pri',
            'AIPromptManager.deps.json', 'AIPromptManager.runtimeconfig.json', 'README.md', 'LICENSE.txt')) {
        Assert-True ($names -ccontains $name) "missing ZIP root entry $name"
    }
    Assert-True (@($names | Where-Object { $_ -match '(^|/)runtime/' }).Count -eq 0) `
        'obsolete singular subdirectory entered ZIP'
    Assert-True (@($names | Where-Object { [System.IO.Path]::GetExtension($_) -ieq '.pdb' }).Count -eq 0) `
        'PDB entered ZIP'

    $hash = Get-Sha256 $zip
    Assert-True ([System.IO.File]::ReadAllText($sha).Trim() -ceq
        "$hash  $([System.IO.Path]::GetFileName($zip))") 'external SHA mismatch'
    $metadata = [System.IO.File]::ReadAllText($metadataPath) | ConvertFrom-Json
    Assert-True ([int] $metadata.schemaVersion -eq 4) 'schemaVersion mismatch'
    Assert-True ([int] $metadata.layoutVersion -eq 4) 'layoutVersion mismatch'
    Assert-True ([string] $metadata.deploymentModel -ceq 'sdk-self-contained-folder') 'model mismatch'
    Assert-True ([string] $metadata.rootEntry -ceq 'AIPromptManager.exe') 'rootEntry mismatch'
    Assert-True ($null -eq $metadata.innerExecutable) 'innerExecutable is not null'
    Assert-True ([int] $metadata.fileCount -eq $names.Count) 'fileCount mismatch'
    Assert-True ([string] $metadata.sha256 -ceq $hash) 'metadata SHA mismatch'

    Assert-Rejected { Invoke-PortablePackaging $scripts $workspace $output -NoRestore } `
        '*Use -Force*' 'existing outputs were replaced without Force'

    foreach ($case in @(
            @{ Mode = 'Pdb'; Name = 'PDB' }, @{ Mode = 'UserData'; Name = 'user data' },
            @{ Mode = 'Obsolete'; Name = 'obsolete directory' }, @{ Mode = 'Source'; Name = 'source' },
            @{ Mode = 'Providers'; Name = 'provider data' }, @{ Mode = 'Bin'; Name = 'bin output' },
            @{ Mode = 'Obj'; Name = 'obj output' })) {
        $script:Mode = $case.Mode
        $caseOutput = Join-Path $workspace ("reject-" + $case.Mode)
        Assert-Rejected { Invoke-PortablePackaging $scripts $workspace $caseOutput -NoRestore } `
            '*Forbidden*' "accepted $($case.Name) pollution"
        Assert-True (@(Get-ChildItem $caseOutput -Filter '*.zip' -File -ErrorAction SilentlyContinue).Count -eq 0) `
            "committed ZIP after rejecting $($case.Name)"
    }
    $script:Mode = 'Valid'

    $lock = [System.IO.File]::Open((Join-Path $output '.publish-portable.lock'),
        [System.IO.FileMode]::OpenOrCreate, [System.IO.FileAccess]::ReadWrite, [System.IO.FileShare]::None)
    try {
        Assert-Rejected { Invoke-PortablePackaging $scripts $workspace $output -NoRestore -Force } `
            '*Another portable packaging process*' 'exclusive lock was ignored'
    }
    finally { $lock.Dispose() }

    Invoke-PortablePackaging $scripts $workspace $output -NoRestore -Force
    Assert-True (Test-Path -LiteralPath $zip -PathType Leaf) 'Force did not replace final ZIP'

    $transaction = Join-Path $script:TestRoot 'transaction'
    $newRoot = Join-Path $transaction 'new'
    $finalRoot = Join-Path $transaction 'final'
    $runRoot = Join-Path $transaction 'run'
    New-Item -ItemType Directory -Path $newRoot -Force | Out-Null
    New-Item -ItemType Directory -Path $finalRoot -Force | Out-Null
    New-Item -ItemType Directory -Path $runRoot -Force | Out-Null
    $newFiles = @(); $finalFiles = @()
    foreach ($name in @('package.zip', 'package.zip.sha256', 'package-metadata.json')) {
        $newPath = Join-Path $newRoot $name
        $finalPath = Join-Path $finalRoot $name
        Write-Text $newPath "new:$name"
        Write-Text $finalPath "old:$name"
        $newFiles += $newPath; $finalFiles += $finalPath
    }
    Assert-Rejected {
        Commit-Assets $newFiles $finalFiles (Join-Path $runRoot 'backup') $runRoot {
            throw 'injected validation failure'
        }
    } '*injected validation failure*' 'transaction validation failure was hidden'
    foreach ($path in $finalFiles) {
        Assert-True ([System.IO.File]::ReadAllText($path) -ceq
            "old:$([System.IO.Path]::GetFileName($path))") "rollback did not restore $path"
    }

    Assert-Rejected { Invoke-PortablePackaging $scripts $workspace (Split-Path -Parent $workspace) -NoRestore } `
        '*dedicated child*' 'output boundary accepted an external path'

    Write-Host "PASS: PowerShell $($PSVersionTable.PSVersion); isolated fake Publish, flat ZIP, .NET SHA-256, v4 metadata, pollution rejection, lock, Force, rollback, and boundary."
}
finally {
    if (Test-Path -LiteralPath $script:TestRoot) {
        $full = [System.IO.Path]::GetFullPath($script:TestRoot)
        if (-not [System.IO.Path]::GetFileName($full).StartsWith($script:Prefix,
                [System.StringComparison]::Ordinal)) { throw "Unsafe cleanup root: $full" }
        Remove-Item -LiteralPath $full -Recurse -Force
    }
}
