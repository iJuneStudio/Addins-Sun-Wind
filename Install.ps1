[CmdletBinding()]
param([string]$RevitDir = "$env:ProgramFiles\Autodesk\Revit 2025")

$ErrorActionPreference = 'Stop'
if (!(Test-Path -LiteralPath (Join-Path $RevitDir 'RevitAPI.dll')) -or
    (Get-Item -LiteralPath (Join-Path $RevitDir 'RevitAPI.dll')).VersionInfo.FileMajorPart -ne 25) {
    throw 'Specify an installed Revit 2025 folder with -RevitDir.'
}
if (Get-Process Revit -ErrorAction SilentlyContinue) {
    throw 'Close Revit before installing or updating the add-in.'
}

$addinRoot = Join-Path $env:APPDATA 'Autodesk\Revit\Addins\2025'
$installDir = Join-Path $addinRoot 'SunWindStudy'
$manifestPath = Join-Path $addinRoot 'SunWindStudy.addin'
$sourceDir = Join-Path $PSScriptRoot 'Addin'
[xml]$manifest = Get-Content -LiteralPath (Join-Path $sourceDir 'SunWindStudy.addin') -Raw
$sourceDll = Join-Path $sourceDir 'SunWindStudy.dll'
if (!(Test-Path -LiteralPath $sourceDll)) { throw 'The distribution is missing SunWindStudy.dll.' }
New-Item -ItemType Directory -Force -Path $installDir | Out-Null
$assemblyPath = Join-Path $installDir 'SunWindStudy.dll'
Copy-Item -LiteralPath $sourceDll -Destination $assemblyPath -Force
foreach ($entry in $manifest.RevitAddIns.AddIn) { $entry.Assembly = $assemblyPath }
$tempManifest = Join-Path $addinRoot 'SunWindStudy.addin.tmp'
$manifest.Save($tempManifest)
Move-Item -LiteralPath $tempManifest -Destination $manifestPath -Force
Write-Output "Installed for the current user: $manifestPath"
