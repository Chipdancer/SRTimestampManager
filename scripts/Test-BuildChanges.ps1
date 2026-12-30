[CmdletBinding()]
param(
    # Skip the five-archive package build when only source checks are wanted.
    [switch]$SkipPackage
)

$ErrorActionPreference = 'Stop'
$repositoryRoot = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))

function Invoke-Checked {
    param(
        [Parameter(Mandatory = $true)][string]$Command,
        [Parameter(Mandatory = $true)][string[]]$Arguments
    )

    & $Command @Arguments
    if ($LASTEXITCODE -ne 0) {
        throw "$Command failed with exit code $LASTEXITCODE."
    }
}

Push-Location $repositoryRoot
try {
    Invoke-Checked -Command 'dotnet' -Arguments @(
        'format', 'SynthRiderzManager.sln', '--verify-no-changes')
    Invoke-Checked -Command 'dotnet' -Arguments @(
        'format', 'analyzers', 'SynthRiderzManager.sln', '--verify-no-changes')
    Invoke-Checked -Command 'dotnet' -Arguments @(
        'build', 'SynthRiderzManager.sln', '-c', 'Release', '-warnaserror')
    Invoke-Checked -Command 'dotnet' -Arguments @(
        'test', 'SynthRiderzManager.sln', '-c', 'Release', '--no-build')

    $python = Get-Command 'python3' -ErrorAction SilentlyContinue
    if (-not $python) {
        $python = Get-Command 'python' -ErrorAction Stop
    }
    Invoke-Checked -Command $python.Source -Arguments @(
        '-m', 'unittest', 'discover', '-s', 'scripts', '-p', 'test_*.py')

    if (-not $SkipPackage) {
        Invoke-Checked -Command 'pwsh' -Arguments @(
            './scripts/Publish-Release.ps1', '-BuildOnly')
        Invoke-Checked -Command $python.Source -Arguments @(
            './scripts/verify_release.py', '--directory', 'dist/release')
    }

    Write-Host 'Build-change checks passed.'
}
finally {
    Pop-Location
}
