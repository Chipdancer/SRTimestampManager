param(
    [Parameter(Mandatory = $true)]
    [ValidatePattern('^\d+\.\d+\.\d+$')]
    [string]$Version
)

$ErrorActionPreference = 'Stop'
$repositoryRoot = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
$releaseTag = "v$Version"
$versionAssetSuffix = $Version.Replace('.', '_')
$projectNames = @('SRDownloadAll', 'SRTimestampFixer')
$runtimeIdentifiers = @('linux-arm64', 'linux-x64', 'osx-arm64', 'osx-x64', 'win-x64')
$releaseDirectory = Join-Path ([IO.Path]::GetTempPath()) (
    'SRTimestampManager-release-' + [Guid]::NewGuid().ToString('N'))
$assetDirectory = Join-Path $releaseDirectory 'assets'
$notesPath = Join-Path $releaseDirectory 'release-notes.md'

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

Push-Location $repositoryRoot
try {
    if (-not (Get-Command dotnet -ErrorAction SilentlyContinue)) {
        throw 'The .NET SDK (dotnet) is required.'
    }
    if (-not (Get-Command gh -ErrorAction SilentlyContinue)) {
        throw 'GitHub CLI (gh) is required.'
    }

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

    Invoke-CheckedCommand -Command 'dotnet' -Arguments @('build', 'SRTimestampManager.sln', '-c', 'Release')

    New-Item -ItemType Directory -Path $assetDirectory -Force | Out-Null
    foreach ($projectName in $projectNames) {
        $projectPath = Join-Path $repositoryRoot "$projectName\$projectName.csproj"
        foreach ($runtimeIdentifier in $runtimeIdentifiers) {
            $publishDirectory = Join-Path $releaseDirectory "$projectName-$runtimeIdentifier"
            $publishArguments = @(
                'publish',
                $projectPath,
                '-c', 'Release',
                '--self-contained', 'true',
                '-r', $runtimeIdentifier,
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
            $executableName = "${projectName}_${runtimeIdentifier}${executableExtension}"
            $executablePath = Join-Path $publishDirectory $executableName
            if (-not (Test-Path -LiteralPath $publishedExecutable -PathType Leaf)) {
                throw "Published executable is missing: $publishedExecutable"
            }
            Move-Item -LiteralPath $publishedExecutable -Destination $executablePath
            $mappingPath = Join-Path $publishDirectory 'sr_timestamp_mapping.json'
            if (-not (Test-Path -LiteralPath $mappingPath -PathType Leaf)) {
                throw "Timestamp mapping file is missing: $mappingPath"
            }

            $packageDirectory = Join-Path $releaseDirectory "package-$projectName-$runtimeIdentifier"
            New-Item -ItemType Directory -Path $packageDirectory | Out-Null
            foreach ($publishedFile in Get-ChildItem -LiteralPath $publishDirectory -File |
                Where-Object { $_.Extension -ne '.pdb' }) {
                Copy-Item -LiteralPath $publishedFile.FullName -Destination $packageDirectory
            }
            if (-not (Test-Path -LiteralPath (Join-Path $packageDirectory $executableName) -PathType Leaf)) {
                throw "Platform-named executable was not packaged: $executableName"
            }

            $assetName = '{0}-{1}_v{2}.zip' -f $projectName, $runtimeIdentifier, $versionAssetSuffix
            $assetPath = Join-Path $assetDirectory $assetName
            Compress-Archive -Path (Join-Path $packageDirectory '*') `
                -DestinationPath $assetPath -CompressionLevel Optimal
        }
    }

    $assetFiles = @(Get-ChildItem -LiteralPath $assetDirectory -Filter '*.zip' -File)
    if ($assetFiles.Count -ne ($projectNames.Count * $runtimeIdentifiers.Count)) {
        throw "Expected $($projectNames.Count * $runtimeIdentifiers.Count) release archives; found $($assetFiles.Count)."
    }

    $previousTag = $null
    & git show-ref --verify --quiet "refs/tags/$releaseTag"
    if ($LASTEXITCODE -eq 0) {
        $previousTag = $releaseTag
    }
    else {
        & git describe --tags --match 'v[0-9]*' --abbrev=0 HEAD
        if ($LASTEXITCODE -eq 0) {
            $previousTag = [string](& git describe --tags --match 'v[0-9]*' --abbrev=0 HEAD)
            if ($LASTEXITCODE -ne 0) {
                throw 'Unable to find the previous release tag.'
            }
            $previousTag = $previousTag.Trim()
        }
    }

    $readmeText = Get-Content -LiteralPath (Join-Path $repositoryRoot 'README.md') -Raw
    $versionSectionPattern = "(?ms)^## Version $([regex]::Escape($Version))\r?\n(.*?)(?=^## |\z)"
    $versionSection = [regex]::Match($readmeText, $versionSectionPattern)
    $releaseHighlights = @()
    if ($versionSection.Success) {
        $releaseHighlights = @(
            $versionSection.Groups[1].Value -split '\r?\n' |
                Where-Object { $_ -match '^\s*-\s+' } |
                ForEach-Object { $_.Trim() }
        )
    }

    if ($releaseHighlights.Count -eq 0 -and $previousTag) {
        $releaseHighlights = @(git log --format='- %s' "$previousTag..HEAD")
        if ($LASTEXITCODE -ne 0) {
            throw "Unable to list commits since $previousTag."
        }
    }
    if ($releaseHighlights.Count -eq 0) {
        $releaseHighlights = @('- Updated release assets.')
    }
    $notes = @(
        '## Highlights',
        ''
    ) + $releaseHighlights + @(
        '',
        'See the README for usage and feature details.'
    )
    $utf8WithoutBom = New-Object System.Text.UTF8Encoding($false)
    [IO.File]::WriteAllText(
        $notesPath,
        (($notes -join [Environment]::NewLine) + [Environment]::NewLine),
        $utf8WithoutBom)

    Invoke-Git -Arguments @('push', 'origin', 'HEAD:main')
    Invoke-Git -Arguments @('tag', '--force', $releaseTag, 'HEAD')
    Invoke-Git -Arguments @('push', '--force', 'origin', "refs/tags/$releaseTag")

    $null = gh release view $releaseTag 2>$null
    $releaseExists = $LASTEXITCODE -eq 0
    if ($releaseExists) {
        Invoke-Gh -Arguments (@('release', 'upload', $releaseTag, '--clobber') + @($assetFiles | ForEach-Object { $_.FullName }))
        Invoke-Gh -Arguments @('release', 'edit', $releaseTag, '--title', "SRTimestampManager $releaseTag", '--notes-file', $notesPath)

        $releaseJson = gh release view $releaseTag --json assets
        if ($LASTEXITCODE -ne 0) {
            throw "Unable to inspect uploaded assets for $releaseTag."
        }
        $expectedAssetNames = @{}
        foreach ($assetFile in $assetFiles) {
            $expectedAssetNames[$assetFile.Name] = $true
        }
        $releaseAssets = ($releaseJson | ConvertFrom-Json).assets
        foreach ($releaseAsset in $releaseAssets) {
            $isProjectArchive = $false
            foreach ($projectName in $projectNames) {
                if ($releaseAsset.name.StartsWith("$projectName-", [StringComparison]::OrdinalIgnoreCase) -and
                    $releaseAsset.name.EndsWith('.zip', [StringComparison]::OrdinalIgnoreCase)) {
                    $isProjectArchive = $true
                    break
                }
            }
            if ($isProjectArchive -and -not $expectedAssetNames.ContainsKey($releaseAsset.name)) {
                Invoke-Gh -Arguments @('release', 'delete-asset', $releaseTag, $releaseAsset.name, '--yes')
            }
        }
    }
    else {
        Invoke-Gh -Arguments (@('release', 'create', $releaseTag, '--title', "SRTimestampManager $releaseTag", '--notes-file', $notesPath) + @($assetFiles | ForEach-Object { $_.FullName }))
    }

    Invoke-Gh -Arguments @('release', 'view', $releaseTag, '--json', 'url,tagName,assets')
}
finally {
    Pop-Location
    if (Test-Path -LiteralPath $releaseDirectory) {
        Remove-Item -LiteralPath $releaseDirectory -Recurse -Force
    }
}
