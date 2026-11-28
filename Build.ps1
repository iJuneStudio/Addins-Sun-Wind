[CmdletBinding()]
param([string]$RevitDir = "$env:ProgramFiles\Autodesk\Revit 2025")

$ErrorActionPreference = 'Stop'
$project = Join-Path $PSScriptRoot 'Source\SunWindStudy.csproj'
$api = Join-Path $RevitDir 'RevitAPI.dll'
if (!(Test-Path -LiteralPath $api) -or (Get-Item -LiteralPath $api).VersionInfo.FileMajorPart -ne 25) {
    throw 'Specify an installed Revit 2025 folder with -RevitDir.'
}
$compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
if (!(Test-Path -LiteralPath $compiler)) { throw 'The .NET Framework 4.x compiler is required for Setup.exe.' }
$artifacts = Join-Path $PSScriptRoot 'artifacts'
$addin = Join-Path $artifacts 'Addin'
New-Item -ItemType Directory -Force -Path $addin | Out-Null
dotnet build $project -c Release -o $addin "-p:RevitDir=$RevitDir"
if ($LASTEXITCODE -ne 0) { throw 'Add-in build failed.' }
$manifest = Join-Path $PSScriptRoot 'Addin\SunWindStudy.addin'
Copy-Item -LiteralPath $manifest -Destination $addin -Force
$version = (Get-Item -LiteralPath (Join-Path $addin 'SunWindStudy.dll')).VersionInfo.ProductVersion
$version = $version.Split('+')[0]
$setup = Join-Path $artifacts "SunWindStudy-Revit-2025-v$version-Setup.exe"
$source = Join-Path $PSScriptRoot 'InstallerSource\Setup.cs'
$dll = Join-Path $addin 'SunWindStudy.dll'
& $compiler /nologo /target:winexe /platform:x64 /optimize+ /codepage:65001 "/out:$setup" /r:System.Windows.Forms.dll /r:System.Drawing.dll /r:System.Xml.dll "/resource:$dll,SunWindStudy.dll" "/resource:$manifest,SunWindStudy.addin" $source
if ($LASTEXITCODE -ne 0) { throw 'Setup build failed.' }
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'Install.ps1'), (Join-Path $PSScriptRoot 'Uninstall.ps1') -Destination $artifacts -Force
Write-Output "Built $setup"
