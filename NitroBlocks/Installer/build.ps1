# Builds NitroBlocksStudio.exe and its installer, NitroBlocksStudio.msi. Needs the .NET 8 SDK; everything else is part of Windows.
#   powershell -ExecutionPolicy Bypass -File Installer\build.ps1 [-App <finished exe>] [-Out <folder>] [-Test]
# -Test makes "NitroBlocks Test", for trying out the installer without touching a NitroBlocks that's installed.
param([string]$App = "", [string]$Out = "", [switch]$Test)
$ErrorActionPreference = 'Stop'
$here = Split-Path -Parent $MyInvocation.MyCommand.Path
$project = Split-Path -Parent $here
if (-not $Out) { $Out = Join-Path $project 'dist' }
New-Item -ItemType Directory -Force $Out | Out-Null

if (-not $App) {
    dotnet publish (Join-Path $project 'NitroBlocks.csproj') -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -p:DebugType=none -o $Out
    if ($LASTEXITCODE -ne 0) { exit 1 }
    $App = Join-Path $Out 'NitroBlocksStudio.exe'
}

# The C# compiler that's part of Windows.
$csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$maker = Join-Path ([IO.Path]::GetTempPath()) "nb_makemsi_$PID.exe"
& $csc /nologo /target:exe /platform:x64 /optimize+ /r:System.dll /r:System.Core.dll /r:System.Drawing.dll "/out:$maker" (Join-Path $here 'MakeMsi.cs')
if ($LASTEXITCODE -ne 0) { exit 1 }
$msi = Join-Path $Out $(if ($Test) { 'NitroBlocksTest.msi' } else { 'NitroBlocksStudio.msi' })
$more = @(); if ($Test) { $more = @('test') }
& $maker $App (Join-Path $project 'Assets\app.ico') $msi @more
$code = $LASTEXITCODE
Remove-Item $maker
if ($code -ne 0) { exit 1 }
Write-Output "Made $msi"
