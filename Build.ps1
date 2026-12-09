#Requires -Version 5.1
<#
.SYNOPSIS
    Builds EasyEDA Loader+ and its one-file installer.

.DESCRIPTION
    Needs the .NET 8 SDK (https://dotnet.microsoft.com/download) and Altium Designer installed.
    Produces dist\EasyEDA-Loader-Plus-Setup.exe. Run that installer to add the plugin to Altium.

.PARAMETER AltiumSystemDir
    Altium's System folder, used to reference the Altium SDK and DevExpress assemblies.
    Defaults to the newest C:\Program Files\Altium\AD*\System.

.EXAMPLE
    .\Build.ps1
    .\Build.ps1 -AltiumSystemDir 'D:\Altium\AD26\System'
#>
[CmdletBinding()]
param(
    [string]$AltiumSystemDir
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

if (-not $AltiumSystemDir) {
    $AltiumSystemDir = Get-ChildItem 'C:\Program Files\Altium' -Directory -Filter 'AD*' -ErrorAction SilentlyContinue |
        Sort-Object Name -Descending | Select-Object -First 1 |
        ForEach-Object { Join-Path $_.FullName 'System' }
}
if (-not $AltiumSystemDir -or -not (Test-Path (Join-Path $AltiumSystemDir 'Altium.SDK.dll'))) {
    throw "Altium Designer not found. Pass -AltiumSystemDir '<Altium install>\System'."
}
if (-not (Get-Command dotnet -ErrorAction SilentlyContinue)) {
    throw 'The .NET 8 SDK is required: https://dotnet.microsoft.com/download'
}

Write-Host "Using Altium at $AltiumSystemDir" -ForegroundColor Cyan

dotnet build (Join-Path $PSScriptRoot 'EasyEDA-Loader\EasyEDA-Loader.csproj') -c Release -nologo -v minimal "-p:AltiumSystemDir=$AltiumSystemDir"
if ($LASTEXITCODE -ne 0) { throw 'Plugin build failed.' }

dotnet build (Join-Path $PSScriptRoot 'Installer\Installer.csproj') -c Release -nologo -v minimal
if ($LASTEXITCODE -ne 0) { throw 'Installer build failed.' }

$dist = Join-Path $PSScriptRoot 'dist'
New-Item -ItemType Directory -Path $dist -Force | Out-Null
Copy-Item (Join-Path $PSScriptRoot 'Installer\bin\Release\net48\EasyEDA-Loader-Plus-Setup.exe') $dist -Force

Write-Host ''
Write-Host "Done: $dist\EasyEDA-Loader-Plus-Setup.exe" -ForegroundColor Green
