<#
.SYNOPSIS
  Builds the RDP Hub installer: runs the tests, publishes self-contained x64 and ARM64 builds,
  then compiles installer\RdpHub.iss with Inno Setup into installer\Output\RdpHub-Setup-<version>.exe (x64 + ARM64)
  and installer\Output\rdphub_arm64_setup_<version>.exe (ARM64 only).
  The app's own files, both installers and their uninstallers are signed with Azure Artifact Signing
  (account and certificate profile in tools\signing.json). Sign in first with "az login"; the account needs
  the "Artifact Signing Certificate Profile Signer" role. Needs the Windows SDK's signtool.exe and the
  Artifact Signing Client Tools (winget install -e --id Microsoft.Azure.ArtifactSigningClientTools).
.EXAMPLE
  powershell -File tools\build-installer.ps1
.EXAMPLE
  powershell -File tools\build-installer.ps1 -NoSign    # unsigned local build
#>
[CmdletBinding()]
param([switch]$SkipTests, [switch]$NoSign)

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

$timestampUrl = 'http://timestamp.acs.microsoft.com'
$signingMetadata = Join-Path $PSScriptRoot 'signing.json'
if (-not $NoSign) {
    # The Artifact Signing dlib is x64, so it needs the x64 signtool (10.0.22621 or later).
    $signtool = Get-ChildItem "${env:ProgramFiles(x86)}\Windows Kits\10\bin\*\x64\signtool.exe" -ErrorAction SilentlyContinue |
        Sort-Object { $_.Directory.Parent.Name -as [version] } | Select-Object -Last 1 -ExpandProperty FullName
    if (-not $signtool) { throw 'signtool.exe was not found. Install the Windows SDK signing tools, or pass -NoSign.' }
    $dlib = @(
        "$env:LOCALAPPDATA\Microsoft\MicrosoftArtifactSigningClientTools\Azure.CodeSigning.Dlib.dll",
        "$env:LOCALAPPDATA\Microsoft\MicrosoftTrustedSigningClientTools\Azure.CodeSigning.Dlib.dll"
    ) | Where-Object { Test-Path $_ } | Select-Object -First 1
    if (-not $dlib) { throw 'Artifact Signing Client Tools were not found. Run: winget install -e --id Microsoft.Azure.ArtifactSigningClientTools (or pass -NoSign).' }
}

# Signs only files that aren't already validly signed, so Microsoft's runtime files keep their own signatures.
function Invoke-Sign([string]$dir) {
    $unsigned = Get-ChildItem $dir -Recurse -Include *.exe, *.dll |
        Where-Object { (Get-AuthenticodeSignature $_.FullName).Status -ne 'Valid' } | ForEach-Object FullName
    if (-not $unsigned) { return }
    Invoke-Step "Sign $($unsigned.Count) file(s) in $dir" {
        & $signtool sign /q /fd SHA256 /tr $timestampUrl /td SHA256 /dlib $dlib /dmdf $signingMetadata @unsigned
    }
}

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
    if (-not $NoSign) { Invoke-Sign $out }
}

# Inno Setup signs the setup and uninstaller itself through the "artifact" sign tool ($q = quote, $f = file).
$isccSign = @()
if (-not $NoSign) {
    $isccSign = '/DSign', ('/Sartifact=$q{0}$q sign /q /fd SHA256 /tr {1} /td SHA256 /dlib $q{2}$q /dmdf $q{3}$q $f' -f
        $signtool, $timestampUrl, $dlib, $signingMetadata)
}
Invoke-Step 'Compile installer (x64 + ARM64)' { & $iscc /Q @isccSign installer\RdpHub.iss }
Invoke-Step 'Compile installer (ARM64 only)' { & $iscc /Q @isccSign /DArch=arm64 installer\RdpHub.iss }

foreach ($pattern in 'RdpHub-Setup-*.exe', 'rdphub_arm64_setup_*.exe') {
    $setup = Get-ChildItem installer\Output -Filter $pattern | Sort-Object LastWriteTime | Select-Object -Last 1
    Write-Host ("Installer: {0} ({1:N0} MB)" -f $setup.FullName, ($setup.Length / 1MB)) -ForegroundColor Green
    if (-not $NoSign) {
        $sig = Get-AuthenticodeSignature $setup.FullName
        if ($sig.Status -ne 'Valid') { throw "$($setup.Name) is not validly signed ($($sig.Status))." }
        Write-Host "  Signed by $($sig.SignerCertificate.Subject)" -ForegroundColor Green
    }
}
