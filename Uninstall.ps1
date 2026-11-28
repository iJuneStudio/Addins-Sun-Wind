[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'
if (Get-Process Revit -ErrorAction SilentlyContinue) {
    throw 'Close Revit before uninstalling the add-in.'
}

$addinRoot = Join-Path $env:APPDATA 'Autodesk\Revit\Addins\2025'
$installDir = Join-Path $addinRoot 'SunWindStudy'
foreach ($file in @((Join-Path $addinRoot 'SunWindStudy.addin'), (Join-Path $installDir 'SunWindStudy.dll'))) {
    if (Test-Path -LiteralPath $file -PathType Leaf) { Remove-Item -LiteralPath $file }
}
if ((Test-Path -LiteralPath $installDir -PathType Container) -and
    !(Get-ChildItem -LiteralPath $installDir -Force | Select-Object -First 1)) {
    [IO.Directory]::Delete($installDir)
}
Write-Output 'Removed Sun & Wind Study for the current user.'
