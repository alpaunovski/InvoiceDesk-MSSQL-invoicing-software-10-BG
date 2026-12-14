<#
.SYNOPSIS
    Builds InvoiceDesk and compiles the Inno Setup installer.
.DESCRIPTION
    1. Publishes InvoiceDesk in Release mode for win-x64.
    2. (Optional) Downloads prerequisite payloads to tools/installer/Payloads for bundling.
    3. Invokes ISCC (Inno Setup Compiler) to build InvoiceDesk-Setup.exe.
#>

[CmdletBinding()]
param (
    [switch]$DownloadPayloads
)

$ErrorActionPreference = "Stop"

$scriptDir = Split-Path -Parent $MyInvocation.MyCommand.Path
$rootDir = [System.IO.Path]::GetFullPath((Join-Path $scriptDir "..\.."))
$projectFile = Join-Path $rootDir "InvoiceDesk\InvoiceDesk.csproj"
$publishDir = Join-Path $rootDir "InvoiceDesk\bin\Release\net8.0-windows\win-x64\publish"
$issFile = Join-Path $scriptDir "InvoiceDesk.iss"
$payloadsDir = Join-Path $scriptDir "Payloads"

Write-Host "==> Publishing InvoiceDesk (Release win-x64)..." -ForegroundColor Green
dotnet publish $projectFile -c Release -r win-x64 --self-contained false -o $publishDir
if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed with exit code $LASTEXITCODE." }

if ($DownloadPayloads) {
    Write-Host "==> Downloading offline installer payloads..." -ForegroundColor Green
    if (-not (Test-Path $payloadsDir)) {
        New-Item -ItemType Directory -Path $payloadsDir | Out-Null
    }
    
    $localDbUrl = "https://download.microsoft.com/download/6/d/f/6df2ef5b-235c-4b38-89cb-d3d98797dbfc/SqlLocalDB.msi"
    $dotnetUrl  = "https://aka.ms/dotnet/8.0/windowsdesktop-runtime-win-x64.exe"
    $wv2Url     = "https://go.microsoft.com/fwlink/p/?LinkId=2124703"

    Write-Host "Downloading SQL Server LocalDB..." -ForegroundColor Cyan
    Invoke-WebRequest -Uri $localDbUrl -OutFile (Join-Path $payloadsDir "SqlLocalDB.msi")
    
    Write-Host "Downloading .NET 8 Desktop Runtime..." -ForegroundColor Cyan
    Invoke-WebRequest -Uri $dotnetUrl  -OutFile (Join-Path $payloadsDir "windowsdesktop-runtime-8.0-win-x64.exe") -MaximumRedirection 5
    
    Write-Host "Downloading Microsoft Edge WebView2..." -ForegroundColor Cyan
    Invoke-WebRequest -Uri $wv2Url     -OutFile (Join-Path $payloadsDir "MicrosoftEdgeWebview2Setup.exe") -MaximumRedirection 5
}

$isccPaths = @(
    "C:\Program Files (x86)\Inno Setup 7\ISCC.exe",
    "C:\Program Files\Inno Setup 7\ISCC.exe",
    "C:\Program Files (x86)\Inno Setup 6\ISCC.exe",
    "C:\Program Files\Inno Setup 6\ISCC.exe"
)

$isccPath = $isccPaths | Where-Object { Test-Path $_ } | Select-Object -First 1

if (-not $isccPath) {
    $commandInPath = Get-Command iscc -ErrorAction SilentlyContinue
    if ($commandInPath) { $isccPath = $commandInPath.Source }
}

if ($isccPath) {
    Write-Host "==> Compiling installer with Inno Setup ($isccPath)..." -ForegroundColor Green
    & $isccPath $issFile
    if ($LASTEXITCODE -ne 0) { throw "Inno Setup compilation failed with exit code $LASTEXITCODE." }
    Write-Host "==> Installer compiled successfully!" -ForegroundColor Green
} else {
    Write-Host "==> Inno Setup Compiler (ISCC.exe) not found on PATH or standard directories." -ForegroundColor Yellow
    Write-Host "    You can compile '$issFile' manually using Inno Setup GUI Compiler." -ForegroundColor Yellow
    throw "Inno Setup Compiler was not found."
}
