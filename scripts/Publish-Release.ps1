[CmdletBinding()]
param(
    # Defaults to the version in Directory.Build.props; an explicit value must match it.
    [ValidatePattern('^\d+\.\d+\.\d+$')]
    [string]$Version,

    # Where the archives, SHA256SUMS.txt and release-notes.md are written.
    # Defaults to dist/release for -BuildOnly and to a temporary directory otherwise.
    [string]$OutputDirectory,

    # Build and package only: no git push, no tag, no GitHub release.
    [switch]$BuildOnly,

    # Do not push the commit or move the tag; publish the release for an existing tag.
    # This is what CI uses, where the tag already exists and GH_TOKEN is set.
    [switch]$NoPush
)

$ErrorActionPreference = 'Stop'
$repositoryRoot = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
$projectNames = @('SRDownloadAll', 'SRTimestampFixer', 'SRTimestampFileGen', 'SRTimestampFixerFakeTimes', 'srm')
$runtimeIdentifiers = @('linux-arm64', 'linux-x64', 'osx-arm64', 'osx-x64', 'win-x64')
$intermediateDirectory = Join-Path ([IO.Path]::GetTempPath()) (
    'SynthRiderzManager-release-' + [Guid]::NewGuid().ToString('N'))
if (-not $OutputDirectory) {
    $OutputDirectory = if ($BuildOnly) {
        Join-Path $repositoryRoot 'dist/release'
    }
    else {
        $intermediateDirectory
    }
}
$OutputDirectory = [IO.Path]::GetFullPath($OutputDirectory)
$notesPath = Join-Path $OutputDirectory 'release-notes.md'
$checksumsPath = Join-Path $OutputDirectory 'SHA256SUMS.txt'

function Invoke-CheckedCommand {
    param(
        [Parameter(Mandatory = $true)]
        [string]$Command,
        [Parameter(Mandatory = $true)]
        [string[]]$Arguments
    )

    & $Command @Arguments
    if ($LASTEXITCODE -ne 0) {
        throw "$Command failed with exit code $LASTEXITCODE."
    }
}

function Invoke-Git {
    param([Parameter(Mandatory = $true)][string[]]$Arguments)
    Invoke-CheckedCommand -Command 'git' -Arguments $Arguments
}

function Invoke-Gh {
    param([Parameter(Mandatory = $true)][string[]]$Arguments)
    Invoke-CheckedCommand -Command 'gh' -Arguments $Arguments
}

function Get-ProjectVersion {
    [xml]$buildProperties = Get-Content -LiteralPath (Join-Path $repositoryRoot 'Directory.Build.props') -Raw
    $projectVersion = $buildProperties.Project.PropertyGroup |
        ForEach-Object { $_.Version } |
        Where-Object { $_ } |
        Select-Object -First 1
    if (-not $projectVersion) {
        throw 'Directory.Build.props does not set a Version.'
    }
    return [string]$projectVersion
}

function Set-ZipFileMode {
    # Compress-Archive stores every entry as 0644, which leaves the published apphost
    # without its executable bit. Set 0755 for the executables and 0644 for everything else.
    param(
        [Parameter(Mandatory = $true)][string]$ZipPath,
        [Parameter(Mandatory = $true)][string[]]$ExecutableNames
    )

    Add-Type -AssemblyName System.IO.Compression.FileSystem -ErrorAction SilentlyContinue
    $archive = [System.IO.Compression.ZipFile]::Open(
        $ZipPath,
        [System.IO.Compression.ZipArchiveMode]::Update)
    try {
        foreach ($entry in $archive.Entries) {
            $mode = if ($ExecutableNames -contains $entry.FullName) { 0x81ED } else { 0x81A4 }
            $entry.ExternalAttributes = $mode -shl 16
        }
    }
    finally {
        $archive.Dispose()
    }
}

function Get-PreviousTag {
    param(
        [Parameter(Mandatory = $true)][string]$ReleaseTag,
        [Parameter(Mandatory = $true)][bool]$TagExists
    )

    $headCommit = ([string](& git rev-parse HEAD)).Trim()
    if ($TagExists) {
        $tagCommit = ([string](& git rev-parse "$ReleaseTag^{commit}")).Trim()
        if ($tagCommit -eq $headCommit) {
            # The tag names this commit already: describe the change since its parent.
            $startPoint = "$ReleaseTag^"
        }
        else {
            # A local release will move the tag to HEAD: everything since it is new.
            return $ReleaseTag
        }
    }
    else {
        $startPoint = 'HEAD'
    }

    $previousTag = & git describe --tags --match 'v[0-9]*' --abbrev=0 $startPoint 2>$null
    if ($LASTEXITCODE -ne 0 -or -not $previousTag) {
        return $null
    }
    return ([string]$previousTag).Trim()
}

function Write-ReleaseNotes {
    param(
        [Parameter(Mandatory = $true)][string]$ReleaseTag,
        [Parameter(Mandatory = $true)][bool]$TagExists,
        [Parameter(Mandatory = $true)][string[]]$AssetNames
    )

    $previousTag = Get-PreviousTag -ReleaseTag $ReleaseTag -TagExists $TagExists
    $readmeText = Get-Content -LiteralPath (Join-Path $repositoryRoot 'README.md') -Raw
    $versionSectionPattern = "(?ms)^## Version $([regex]::Escape($Version))\r?\n(.*?)(?=^## |\z)"
    $versionSection = [regex]::Match($readmeText, $versionSectionPattern)
    $highlights = @()
    if ($versionSection.Success) {
        $current = $null
        foreach ($line in ($versionSection.Groups[1].Value -split '\r?\n')) {
            if ($line -match '^\s*-\s+(.*)$') {
                if ($current) {
                    $highlights += $current
                }
                $current = $matches[1].Trim()
            }
            elseif ($current -and $line -match '^\s+\S') {
                $current += ' ' + $line.Trim()
            }
            elseif ($current) {
                $highlights += $current
                $current = $null
            }
        }
        if ($current) {
            $highlights += $current
        }
    }

    if ($highlights.Count -eq 0 -and $previousTag) {
        $highlights = @(git log --format='- %s' "$previousTag..HEAD")
        if ($LASTEXITCODE -ne 0) {
            throw "Unable to list commits between $previousTag and HEAD."
        }
    }
    if ($highlights.Count -eq 0) {
        $highlights = @('- Updated release assets.')
    }

    $notes = @(
        '## Highlights',
        ''
    ) + $highlights + @(
        '',
        '## Assets',
        ''
    ) + @($AssetNames | ForEach-Object { "- ``$_``" }) + @(
        '',
        'Verify a download with `sha256sum -c SHA256SUMS.txt` (Linux/macOS) or',
        '`Get-FileHash` (Windows). See the README for usage and feature details.'
    )

    $utf8WithoutBom = New-Object System.Text.UTF8Encoding($false)
    [IO.File]::WriteAllText($notesPath, (($notes -join "`n") + "`n"), $utf8WithoutBom)
}

Push-Location $repositoryRoot
try {
    if (-not (Get-Command dotnet -ErrorAction SilentlyContinue)) {
        throw 'The .NET SDK (dotnet) is required.'
    }
    if (-not $BuildOnly -and -not (Get-Command gh -ErrorAction SilentlyContinue)) {
        throw 'GitHub CLI (gh) is required.'
    }

    $projectVersion = Get-ProjectVersion
    if (-not $Version) {
        $Version = $projectVersion
    }
    elseif ($Version -ne $projectVersion) {
        throw "Version $Version does not match Directory.Build.props ($projectVersion). Raise the version there first."
    }

    $releaseTag = "v$Version"
    $versionAssetSuffix = $Version.Replace('.', '_')
    $tagExists = $false
    & git rev-parse --verify --quiet "refs/tags/$releaseTag" > $null
    if ($LASTEXITCODE -eq 0) {
        $tagExists = $true
    }

    if (-not $BuildOnly -and -not $NoPush) {
        Invoke-Gh -Arguments @('auth', 'status')
        Invoke-Git -Arguments @('rev-parse', '--is-inside-work-tree')
        $status = git status --porcelain
        if ($LASTEXITCODE -ne 0) {
            throw 'Unable to inspect git worktree status.'
        }
        if ($status) {
            throw 'Commit or stash all changes before publishing; the release script requires a clean worktree.'
        }

        Invoke-Git -Arguments @('fetch', 'origin', 'main', '--tags')
        & git merge-base --is-ancestor origin/main HEAD
        if ($LASTEXITCODE -ne 0) {
            throw 'HEAD must include the current origin/main history before release. Rebase or merge origin/main, then rerun.'
        }
    }
    if ($NoPush) {
        if (-not $tagExists) {
            throw "Tag $releaseTag does not exist. Push the tag before running the release with -NoPush."
        }
        $tagCommit = ([string](& git rev-parse "$releaseTag^{commit}")).Trim()
        $headCommit = ([string](& git rev-parse HEAD)).Trim()
        if ($tagCommit -ne $headCommit) {
            throw "HEAD ($headCommit) does not match $releaseTag ($tagCommit). Check out the tag before publishing."
        }
        & git ls-remote --exit-code --tags origin "refs/tags/$releaseTag" > $null 2>&1
        if ($LASTEXITCODE -ne 0) {
            throw "Tag $releaseTag is not on origin. Push the tag before publishing."
        }
    }

    Invoke-CheckedCommand -Command 'dotnet' -Arguments @(
        'build', 'SRTimestampManager.sln', '-c', 'Release', '-p:ContinuousIntegrationBuild=true')

    New-Item -ItemType Directory -Path $OutputDirectory -Force | Out-Null
    Get-ChildItem -LiteralPath $OutputDirectory -Filter '*.zip' -File -ErrorAction SilentlyContinue |
        Remove-Item -Force
    $assetNames = @()
    foreach ($runtimeIdentifier in $runtimeIdentifiers) {
        $packageDirectory = Join-Path $intermediateDirectory "package-$runtimeIdentifier"
        New-Item -ItemType Directory -Path $packageDirectory | Out-Null
        $executableNames = @()
        foreach ($projectName in $projectNames) {
            $projectPath = Join-Path $repositoryRoot "$projectName\$projectName.csproj"
            $publishDirectory = Join-Path $intermediateDirectory "$projectName-$runtimeIdentifier"
            $publishArguments = @(
                'publish',
                $projectPath,
                '-c', 'Release',
                '--self-contained', 'true',
                '-r', $runtimeIdentifier,
                '-p:ContinuousIntegrationBuild=true',
                "-p:Version=$Version",
                "-p:AssemblyVersion=$Version",
                "-p:FileVersion=$Version",
                '-o', $publishDirectory
            )
            Write-Host "Publishing $projectName for $runtimeIdentifier..."
            Invoke-CheckedCommand -Command 'dotnet' -Arguments $publishArguments

            $executableExtension = ''
            if ($runtimeIdentifier -eq 'win-x64') {
                $executableExtension = '.exe'
            }
            $publishedExecutable = Join-Path $publishDirectory ($projectName + $executableExtension)
            $executableName = "${projectName}-${runtimeIdentifier}${executableExtension}"
            $executablePath = Join-Path $publishDirectory $executableName
            if (-not (Test-Path -LiteralPath $publishedExecutable -PathType Leaf)) {
                throw "Published executable is missing: $publishedExecutable"
            }
            Move-Item -LiteralPath $publishedExecutable -Destination $executablePath
            $mappingPath = Join-Path $publishDirectory 'sr_timestamp_mapping.json'
            if (-not (Test-Path -LiteralPath $mappingPath -PathType Leaf)) {
                throw "Timestamp mapping file is missing: $mappingPath"
            }

            foreach ($publishedFile in Get-ChildItem -LiteralPath $publishDirectory -File |
                Where-Object { $_.Extension -ne '.pdb' }) {
                $destinationPath = Join-Path $packageDirectory $publishedFile.Name
                if (Test-Path -LiteralPath $destinationPath -PathType Leaf) {
                    $existingHash = (Get-FileHash -LiteralPath $destinationPath -Algorithm SHA256).Hash
                    $incomingHash = (Get-FileHash -LiteralPath $publishedFile.FullName -Algorithm SHA256).Hash
                    if ($existingHash -ne $incomingHash) {
                        throw "Conflicting $($publishedFile.Name) in the $runtimeIdentifier package."
                    }
                    continue
                }
                Copy-Item -LiteralPath $publishedFile.FullName -Destination $packageDirectory
            }
            $executableNames += $executableName
        }

        foreach ($executableName in $executableNames) {
            if (-not (Test-Path -LiteralPath (Join-Path $packageDirectory $executableName) -PathType Leaf)) {
                throw "Platform-named executable was not packaged: $executableName"
            }
        }

        $assetName = "SynthRiderzManager-${runtimeIdentifier}_v${versionAssetSuffix}.zip"
        $assetPath = Join-Path $OutputDirectory $assetName
        Compress-Archive -Path (Join-Path $packageDirectory '*') `
            -DestinationPath $assetPath -CompressionLevel Optimal
        if ($runtimeIdentifier -ne 'win-x64') {
            Set-ZipFileMode -ZipPath $assetPath -ExecutableNames $executableNames
        }
        $assetNames += $assetName
    }

    $assetFiles = @(Get-ChildItem -LiteralPath $OutputDirectory -Filter '*.zip' -File)
    if ($assetFiles.Count -ne $runtimeIdentifiers.Count) {
        throw "Expected $($runtimeIdentifiers.Count) release archives; found $($assetFiles.Count)."
    }

    $checksumLines = @(
        $assetFiles |
            Sort-Object Name |
            ForEach-Object { '{0}  {1}' -f (Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash.ToLowerInvariant(), $_.Name }
    )
    $utf8WithoutBom = New-Object System.Text.UTF8Encoding($false)
    # LF, not the platform newline: sha256sum -c on Linux reads the line verbatim.
    [IO.File]::WriteAllText($checksumsPath, (($checksumLines -join "`n") + "`n"), $utf8WithoutBom)

    Write-ReleaseNotes -ReleaseTag $releaseTag -TagExists $tagExists -AssetNames $assetNames

    # Verify before uploading. The Linux smoke test only runs where the archive can run.
    $python = Get-Command 'python3' -ErrorAction SilentlyContinue
    if (-not $python) {
        $python = Get-Command 'python' -ErrorAction SilentlyContinue
    }
    if ($python) {
        $verifyArguments = @('scripts/verify_release.py', '--directory', $OutputDirectory)
        if (-not $IsLinux) {
            $verifyArguments += '--skip-smoke-test'
        }
        Invoke-CheckedCommand -Command $python.Source -Arguments $verifyArguments
    }
    else {
        Write-Warning 'Python was not found; skipping release artifact verification.'
    }

    if ($BuildOnly) {
        Write-Host "Built $($assetFiles.Count) archives in $OutputDirectory"
        Write-Host "Checksums: $checksumsPath"
        Write-Host "Notes: $notesPath"
        return
    }

    if (-not $NoPush) {
        Invoke-Git -Arguments @('push', 'origin', 'HEAD:main')
        Invoke-Git -Arguments @('tag', '--force', $releaseTag, 'HEAD')
        Invoke-Git -Arguments @('push', '--force', 'origin', "refs/tags/$releaseTag")
        $tagExists = $true
    }

    $null = gh release view $releaseTag 2>$null
    $releaseExists = $LASTEXITCODE -eq 0
    if ($releaseExists) {
        Invoke-Gh -Arguments (@('release', 'upload', $releaseTag, '--clobber') + @($assetFiles | ForEach-Object { $_.FullName }))
        Invoke-Gh -Arguments @('release', 'upload', $releaseTag, '--clobber', $checksumsPath)
        Invoke-Gh -Arguments @('release', 'edit', $releaseTag, '--title', "SynthRiderzManager $releaseTag", '--notes-file', $notesPath)

        $releaseJson = gh release view $releaseTag --json assets
        if ($LASTEXITCODE -ne 0) {
            throw "Unable to inspect uploaded assets for $releaseTag."
        }
        $expectedAssetNames = @{}
        foreach ($assetFile in $assetFiles) {
            $expectedAssetNames[$assetFile.Name] = $true
        }
        $expectedAssetNames[(Split-Path -Leaf $checksumsPath)] = $true
        $releaseAssets = ($releaseJson | ConvertFrom-Json).assets
        foreach ($releaseAsset in $releaseAssets) {
            $isReleaseFile = $releaseAsset.name.EndsWith('.zip', [StringComparison]::OrdinalIgnoreCase) -or
                $releaseAsset.name -eq 'SHA256SUMS.txt'
            if ($isReleaseFile -and -not $expectedAssetNames.ContainsKey($releaseAsset.name)) {
                Invoke-Gh -Arguments @('release', 'delete-asset', $releaseTag, $releaseAsset.name, '--yes')
            }
        }
    }
    else {
        Invoke-Gh -Arguments (@(
                'release', 'create', $releaseTag,
                '--title', "SynthRiderzManager $releaseTag",
                '--notes-file', $notesPath) +
            @($assetFiles | ForEach-Object { $_.FullName }) +
            @($checksumsPath))
    }

    Invoke-Gh -Arguments @('release', 'view', $releaseTag, '--json', 'url,tagName,assets')
}
finally {
    Pop-Location
    if (Test-Path -LiteralPath $intermediateDirectory) {
        Remove-Item -LiteralPath $intermediateDirectory -Recurse -Force
    }
}
