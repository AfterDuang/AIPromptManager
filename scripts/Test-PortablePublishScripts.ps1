[CmdletBinding()]
param()

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$script:Utf8NoBom = [System.Text.UTF8Encoding]::new($false)
$script:TestPrefix = 'AIPromptManager-portable-scripts-'
$script:UnicodeWord = -join @([char] 0x4E2D, [char] 0x6587)
$script:TestRoot = Join-Path ([System.IO.Path]::GetTempPath()) (
    $script:TestPrefix + [Guid]::NewGuid().ToString('N') + " $($script:UnicodeWord) [#]")
$script:ChecksumWriter = Join-Path $PSScriptRoot 'Write-PortableChecksums.ps1'
$script:LayoutValidator = Join-Path $PSScriptRoot 'Test-PortablePublishLayout.ps1'

function Write-TestText {
    param([string] $Path, [string] $Text)
    $parent = Split-Path -Parent $Path
    if (-not (Test-Path -LiteralPath $parent -PathType Container)) {
        New-Item -ItemType Directory -Path $parent -Force | Out-Null
    }
    [System.IO.File]::WriteAllText($Path, $Text, $script:Utf8NoBom)
}

function New-FakeX64Pe {
    param([string] $Path)
    $parent = Split-Path -Parent $Path
    if (-not (Test-Path -LiteralPath $parent -PathType Container)) {
        New-Item -ItemType Directory -Path $parent -Force | Out-Null
    }
    $bytes = New-Object byte[] 768
    $bytes[0] = 0x4D
    $bytes[1] = 0x5A
    [System.BitConverter]::GetBytes([int] 0x80).CopyTo($bytes, 0x3C)
    $bytes[0x80] = 0x50
    $bytes[0x81] = 0x45
    [System.BitConverter]::GetBytes([uint16] 0x8664).CopyTo($bytes, 0x84)
    [System.IO.File]::WriteAllBytes($Path, $bytes)
}

function Assert-Test {
    param([bool] $Condition, [string] $Message)
    if (-not $Condition) { throw "TEST ASSERTION FAILED: $Message" }
}

function Assert-Rejected {
    param([scriptblock] $Action, [string] $Pattern, [string] $Message)
    $rejected = $false
    try { & $Action | Out-Null }
    catch { $rejected = $_.Exception.Message -like $Pattern }
    Assert-Test -Condition $rejected -Message $Message
}

function Assert-ParserClean {
    param([string] $Path)
    $tokens = $null
    $errors = $null
    [void] [System.Management.Automation.Language.Parser]::ParseFile(
        (Resolve-Path -LiteralPath $Path).Path,
        [ref] $tokens,
        [ref] $errors)
    if ($errors.Count -gt 0) { throw "Parser error in '$Path': $($errors[0].Message)" }
}

function Write-Manifest {
    param([string] $Path, [string[]] $Lines)
    [System.IO.File]::WriteAllLines($Path, $Lines, $script:Utf8NoBom)
}

function Get-ProjectFingerprint {
    param([string] $ProjectRoot)
    return @(
        Get-ChildItem -LiteralPath $ProjectRoot -File -Recurse -Force |
            ForEach-Object {
                $relative = $_.FullName.Substring($ProjectRoot.Length).TrimStart('\', '/')
                "$relative=$((Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash)"
            } |
            Sort-Object)
}

try {
    New-Item -ItemType Directory -Path $script:TestRoot | Out-Null
    $sourceRoot = Join-Path $script:TestRoot "MSBuild input $($script:UnicodeWord) [#]"
    $stagingRoot = Join-Path $script:TestRoot 'checksum staging'
    $layoutRoot = Join-Path $script:TestRoot "publish $($script:UnicodeWord)"
    $metadataPath = Join-Path $script:TestRoot "external $($script:UnicodeWord) metadata.json"
    $manifestPath = Join-Path $script:TestRoot "mapping $($script:UnicodeWord) manifest.txt"
    New-Item -ItemType Directory -Path $sourceRoot | Out-Null
    New-Item -ItemType Directory -Path $stagingRoot | Out-Null
    New-Item -ItemType Directory -Path $layoutRoot | Out-Null

    foreach ($scriptPath in @($script:ChecksumWriter, $script:LayoutValidator, $PSCommandPath)) {
        Assert-ParserClean -Path $scriptPath
    }

    $launcherSource = Join-Path $sourceRoot "launcher $($script:UnicodeWord) [x64].exe"
    $innerSource = Join-Path $sourceRoot "runtime sources\inner $($script:UnicodeWord) app.exe"
    New-FakeX64Pe -Path $launcherSource
    New-FakeX64Pe -Path $innerSource
    $mapping = [System.Collections.Generic.List[object]]::new()
    $mapping.Add([pscustomobject]@{ Source = $launcherSource; Relative = 'AIPromptManager.exe' })

    $textMappings = [ordered]@{
        "README $($script:UnicodeWord) #1.md" = 'README.md'
        "LICENSE $($script:UnicodeWord) (test).txt" = 'LICENSE.txt'
        'runtime sources\app.dll' = 'runtime/AIPromptManager.dll'
        'runtime sources\app.pri' = 'runtime/AIPromptManager.pri'
        'runtime sources\app.deps.json' = 'runtime/AIPromptManager.deps.json'
        'runtime sources\app.runtimeconfig.json' = 'runtime/AIPromptManager.runtimeconfig.json'
        'runtime sources\Microsoft.UI.Xaml.dll' = 'runtime/Microsoft.UI.Xaml.dll'
        'runtime sources\Microsoft.WindowsAppRuntime.dll' = 'runtime/Microsoft.WindowsAppRuntime.dll'
        'runtime sources\coreclr.dll' = 'runtime/coreclr.dll'
        'runtime sources\hostfxr.dll' = 'runtime/hostfxr.dll'
        'runtime sources\hostpolicy.dll' = 'runtime/hostpolicy.dll'
        'runtime sources\System.Private.CoreLib.dll' = 'runtime/System.Private.CoreLib.dll'
        "runtime sources\Assets\icon $($script:UnicodeWord) #1.png" = "runtime/Assets/icon $($script:UnicodeWord) #1.png"
    }
    foreach ($entry in $textMappings.GetEnumerator()) {
        $source = Join-Path $sourceRoot $entry.Key
        Write-TestText -Path $source -Text "fake:$($entry.Value)`n"
        $mapping.Add([pscustomobject]@{ Source = $source; Relative = [string] $entry.Value })
    }
    $mapping.Add([pscustomobject]@{ Source = $innerSource; Relative = 'runtime/AIPromptManager.exe' })

    $manifestLines = @(
        $mapping | ForEach-Object {
            $manifestRelative = $_.Relative.Replace('/', '\')
            "$($_.Source)|$manifestRelative"
        })
    Write-Manifest -Path $manifestPath -Lines $manifestLines
    $stagedChecksumPath = Join-Path $stagingRoot 'SHA256SUMS.txt'
    & $script:ChecksumWriter -InputManifestPath $manifestPath -OutputPath $stagedChecksumPath | Out-Host

    foreach ($record in $mapping) {
        $destination = Join-Path $layoutRoot $record.Relative.Replace('/', '\')
        $parent = Split-Path -Parent $destination
        if (-not (Test-Path -LiteralPath $parent -PathType Container)) {
            New-Item -ItemType Directory -Path $parent -Force | Out-Null
        }
        Copy-Item -LiteralPath $record.Source -Destination $destination
    }
    Copy-Item -LiteralPath $stagedChecksumPath -Destination (Join-Path $layoutRoot 'SHA256SUMS.txt')

    $projectRoot = Join-Path $layoutRoot 'Project'
    Write-TestText -Path (Join-Path $projectRoot 'project.json') -Text '{"user":"data"}'
    Write-TestText -Path (Join-Path $projectRoot 'notes.cs') -Text 'user-authored content'
    Write-TestText -Path (Join-Path $projectRoot 'debug.pdb') -Text 'user data allowed only under Project'
    $projectFingerprint = @(Get-ProjectFingerprint -ProjectRoot $projectRoot)

    & $script:LayoutValidator -LayoutDirectory $layoutRoot -MetadataPath $metadataPath | Out-Host
    $metadata = [System.IO.File]::ReadAllText($metadataPath, [System.Text.Encoding]::UTF8) |
        ConvertFrom-Json
    $assetFiles = @(
        Get-ChildItem -LiteralPath $layoutRoot -File -Recurse -Force |
            Where-Object { -not $_.FullName.StartsWith(
                    $projectRoot + '\',
                    [System.StringComparison]::OrdinalIgnoreCase) })
    $runtimeFiles = @(Get-ChildItem -LiteralPath (Join-Path $layoutRoot 'runtime') -File -Recurse)
    Assert-Test -Condition ([int] $metadata.layoutVersion -eq 3) -Message 'layoutVersion differs'
    Assert-Test -Condition ([string] $metadata.deploymentModel -ceq 'launcher-runtime-folder') -Message 'deploymentModel differs'
    Assert-Test -Condition ([string] $metadata.rootEntry -ceq 'AIPromptManager.exe') -Message 'rootEntry differs'
    Assert-Test -Condition ([string] $metadata.innerExecutable -ceq 'runtime/AIPromptManager.exe') -Message 'innerExecutable differs'
    Assert-Test -Condition ([int] $metadata.fileCount -eq $assetFiles.Count) -Message 'fileCount includes or misses files'
    Assert-Test -Condition ([int] $metadata.runtimeFileCount -eq $runtimeFiles.Count) -Message 'runtimeFileCount differs'
    Assert-Test -Condition ([int] $metadata.excludedPdbCount -eq 0) -Message 'final PDB count is not zero'
    Assert-Test -Condition (@(Compare-Object $projectFingerprint @(Get-ProjectFingerprint $projectRoot)).Count -eq 0) -Message 'Project user data changed'
    foreach ($line in [System.IO.File]::ReadAllLines((Join-Path $layoutRoot 'SHA256SUMS.txt'))) {
        Assert-Test -Condition ($line.IndexOf('\') -lt 0) -Message 'checksum path was not slash-normalized'
        Assert-Test -Condition ($line -notlike '*Project/*') -Message 'Project user data entered checksums'
    }

    $stableChecksumHash = (Get-FileHash -LiteralPath $stagedChecksumPath -Algorithm SHA256).Hash
    $stableMetadataHash = (Get-FileHash -LiteralPath $metadataPath -Algorithm SHA256).Hash

    $invalidCases = @(
        @{ Name = 'multiple delimiter'; Lines = @("$launcherSource|runtime/A.exe|extra"); Pattern = '*exactly one*' },
        @{ Name = 'target traversal'; Lines = @("$launcherSource|runtime\..\escape.exe"); Pattern = '*Unsafe slash-relative*' },
        @{ Name = 'Project mapping'; Lines = @("$launcherSource|Project\project.json"); Pattern = '*Project user-data*' },
        @{ Name = 'duplicate normalized target'; Lines = @(
                "$launcherSource|runtime\Same.exe",
                "$innerSource|runtime/same.exe"); Pattern = '*duplicate target*' }
    )
    foreach ($case in $invalidCases) {
        Write-Manifest -Path $manifestPath -Lines $case.Lines
        Assert-Rejected -Action {
            & $script:ChecksumWriter -InputManifestPath $manifestPath -OutputPath $stagedChecksumPath
        } -Pattern $case.Pattern -Message "writer accepted $($case.Name)"
        Assert-Test -Condition ((Get-FileHash -LiteralPath $stagedChecksumPath -Algorithm SHA256).Hash -ceq $stableChecksumHash) -Message "writer changed checksum after $($case.Name)"
    }

    $sourceCodePath = Join-Path $sourceRoot 'renamed-source.cs'
    Write-TestText -Path $sourceCodePath -Text 'source content'
    Write-Manifest -Path $manifestPath -Lines @("$sourceCodePath|runtime/renamed.dll")
    Assert-Rejected -Action {
        & $script:ChecksumWriter -InputManifestPath $manifestPath -OutputPath $stagedChecksumPath
    } -Pattern '*source or build file*' -Message 'writer accepted renamed source code'

    $tamperedPath = Join-Path $layoutRoot 'runtime\coreclr.dll'
    $originalTamperedBytes = [System.IO.File]::ReadAllBytes($tamperedPath)
    Write-TestText -Path $tamperedPath -Text 'tampered'
    Assert-Rejected -Action {
        & $script:LayoutValidator -LayoutDirectory $layoutRoot -MetadataPath $metadataPath
    } -Pattern '*Checksum verification failed*' -Message 'validator accepted checksum mismatch'
    Assert-Test -Condition ((Get-FileHash -LiteralPath $metadataPath -Algorithm SHA256).Hash -ceq $stableMetadataHash) -Message 'failed validation changed metadata'
    [System.IO.File]::WriteAllBytes($tamperedPath, $originalTamperedBytes)

    $pdbPath = Join-Path $layoutRoot 'runtime\leaked.pdb'
    Write-TestText -Path $pdbPath -Text 'symbols'
    Assert-Rejected -Action {
        & $script:LayoutValidator -LayoutDirectory $layoutRoot -MetadataPath $metadataPath
    } -Pattern '*PDB path*' -Message 'validator accepted runtime PDB'
    Remove-Item -LiteralPath $pdbPath -Force

    Write-TestText -Path (Join-Path $projectRoot 'later user file.txt') -Text 'new mutable user data'
    & $script:LayoutValidator -LayoutDirectory $layoutRoot -MetadataPath $metadataPath | Out-Null
    Assert-Test -Condition ((Get-FileHash -LiteralPath $metadataPath -Algorithm SHA256).Hash -ceq $stableMetadataHash) -Message 'Project user data affected metadata'

    Write-Host "PASS: PowerShell $($PSVersionTable.PSVersion); parser, delimiter protocol, Unicode/special paths, slash normalization, duplicate/traversal/pollution rejection, Project exclusion, checksums, and metadata v3."
}
finally {
    if (Test-Path -LiteralPath $script:TestRoot) {
        $fullRoot = [System.IO.Path]::GetFullPath($script:TestRoot)
        if (-not ([System.IO.Path]::GetFileName($fullRoot)).StartsWith(
                $script:TestPrefix,
                [System.StringComparison]::Ordinal)) {
            throw "Refusing to clean unexpected test root: $fullRoot"
        }
        Remove-Item -LiteralPath $fullRoot -Recurse -Force
    }
}
