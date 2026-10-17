<#
.SYNOPSIS
  Builds the RDP Hub installer: runs the tests, publishes self-contained x64 and ARM64 builds,
  then compiles installer\RdpHub.iss with Inno Setup into installer\Output\RdpHub-Setup-<version>.exe (x64 + ARM64)
  and installer\Output\rdphub_arm64_setup_<version>.exe (ARM64 only).
.EXAMPLE
  powershell -File tools\build-installer.ps1
#>
[CmdletBinding()]
param([switch]$SkipTests)

$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
Set-Location $root

function Invoke-Step([string]$name, [scriptblock]$action) {
    Write-Host "==> $name" -ForegroundColor Cyan
    & $action
    if ($LASTEXITCODE -ne 0) { throw "$name failed (exit code $LASTEXITCODE)." }
}

$iscc = @(
    "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe",
    "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe",
    "$env:ProgramFiles\Inno Setup 6\ISCC.exe"
) | Where-Object { Test-Path $_ } | Select-Object -First 1
if (-not $iscc) { throw 'Inno Setup 6 (ISCC.exe) was not found. Install it from https://jrsoftware.org/isdl.php.' }

if (-not $SkipTests) {
    Invoke-Step 'Tests' { dotnet test tests\RdpHub.Core.Tests --nologo -v quiet }
}

foreach ($arch in 'x64', 'arm64') {
    $out = Join-Path $root "publish\$arch"
    if (Test-Path $out) { Remove-Item $out -Recurse -Force }
    # The app picks its PlatformTarget from the runtime; RdpHub.Core must stay AnyCPU, so no -p:PlatformTarget here.
    Invoke-Step "Publish $arch" {
        dotnet publish src\RdpHub -c Release -r "win-$arch" --self-contained true -o $out --nologo -v quiet
    }
}

Invoke-Step 'Compile installer (x64 + ARM64)' { & $iscc /Q installer\RdpHub.iss }
Invoke-Step 'Compile installer (ARM64 only)' { & $iscc /Q /DArch=arm64 installer\RdpHub.iss }

foreach ($pattern in 'RdpHub-Setup-*.exe', 'rdphub_arm64_setup_*.exe') {
    $setup = Get-ChildItem installer\Output -Filter $pattern | Sort-Object LastWriteTime | Select-Object -Last 1
    Write-Host ("Installer: {0} ({1:N0} MB)" -f $setup.FullName, ($setup.Length / 1MB)) -ForegroundColor Green
}
