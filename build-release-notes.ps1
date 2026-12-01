<#
.SYNOPSIS
  Writes the notes for one GitHub release: docs/release-notes/<tag>.md (what changed, if that file exists)
  followed by docs/RELEASE-NOTES.md (download and setup steps). Used by the GitHub workflows.
#>
param(
    [Parameter(Mandatory)] [string]$Tag,
    [Parameter(Mandatory)] [string]$RepoUrl,
    [Parameter(Mandatory)] [string]$OutFile
)

$ErrorActionPreference = 'Stop'
Set-Location $PSScriptRoot

$parts = @()
$versionNotes = "docs/release-notes/$Tag.md"
if (Test-Path $versionNotes) { $parts += (Get-Content $versionNotes -Raw).Trim() }
$parts += (Get-Content docs/RELEASE-NOTES.md -Raw).Trim()

New-Item -ItemType Directory -Force (Split-Path $OutFile) | Out-Null
($parts -join "`n`n---`n`n").Replace('{{REPO}}', $RepoUrl) | Set-Content $OutFile -Encoding utf8
