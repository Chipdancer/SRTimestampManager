<#
.SYNOPSIS
Turns on the repository's git hooks for this clone.

.DESCRIPTION
Git does not share hooks through a clone, so each working copy runs this once. It points
core.hooksPath at .githooks, where pre-commit checks formatting and analyzers before a
commit is made (and refuses a staged merge conflict marker or debugger breakpoint).
#>
[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'
$repositoryRoot = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
$hook = Join-Path $repositoryRoot '.githooks/pre-commit'
if (-not (Test-Path -LiteralPath $hook -PathType Leaf)) {
    throw "No hook at $hook"
}

& git -C $repositoryRoot config core.hooksPath .githooks
if ($LASTEXITCODE -ne 0) {
    throw 'Unable to set core.hooksPath.'
}

# Windows ignores the executable bit; Unix needs it for git to run the hook.
if (Get-Command chmod -ErrorAction SilentlyContinue) {
    & chmod +x $hook
}
& git -C $repositoryRoot update-index --chmod=+x .githooks/pre-commit 2>$null

Write-Host 'core.hooksPath is .githooks: pre-commit now runs dotnet format and the conflict checks.'
