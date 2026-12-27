<#
.SYNOPSIS
  Builds the RDP Hub installer: runs the tests, publishes self-contained x64 and ARM64 builds,
  then compiles installer\RdpHub.iss with Inno Setup into installer\Output\RdpHub-Setup-<version>.exe (x64 + ARM64)
  and installer\Output\rdphub_arm64_setup_<version>.exe (ARM64 only).
  Signed installers are then copied to $ShareDir (\\ds118\installers\Quantex Secure\RDP Hub), replacing the older
  ones there, so the share always holds just the current version. -NoCopy skips that.
  The app's own files, both installers and their uninstallers are signed. Needs the Windows SDK's signtool.exe.
  - By default, with your GIBSON-CA code signing certificate (Cert:\CurrentUser\My). Only PCs that trust
    GIBSON-CA see it as valid, so this is for test builds.
  - With -Release, with Azure Artifact Signing (account and certificate profile in tools\signing.json). Sign in
    first with "az login"; the account needs the "Artifact Signing Certificate Profile Signer" role. Also needs the
    Artifact Signing Client Tools (winget install -e --id Microsoft.Azure.ArtifactSigningClientTools).
.EXAMPLE
  powershell -File tools\build-installer.ps1             # test build, GIBSON-CA signed
.EXAMPLE
  powershell -File tools\build-installer.ps1 -Release    # public release, Artifact Signing
.EXAMPLE
  powershell -File tools\build-installer.ps1 -NoSign     # unsigned
#>
[CmdletBinding()]
param(
    [switch]$SkipTests,
    [switch]$Release,
    [switch]$NoSign,
    [switch]$NoCopy,
    [string]$ShareDir = '\\ds118\installers\Quantex Secure\RDP Hub',
    # The GIBSON-CA certificate to use; by default the newest valid one in Cert:\CurrentUser\My.
    [string]$CertThumbprint
)

$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
Set-Location $root
if ($Release -and $NoSign) { throw 'Use -Release or -NoSign, not both.' }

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

# $signArgs go between "signtool sign" and the files to sign.
$signArgs = @()
if (-not $NoSign) {
    # The Artifact Signing dlib is x64, so it needs the x64 signtool (10.0.22621 or later).
    $signtool = Get-ChildItem "${env:ProgramFiles(x86)}\Windows Kits\10\bin\*\x64\signtool.exe" -ErrorAction SilentlyContinue |
        Sort-Object { $_.Directory.Parent.Name -as [version] } | Select-Object -Last 1 -ExpandProperty FullName
    if (-not $signtool) { throw 'signtool.exe was not found. Install the Windows SDK signing tools, or pass -NoSign.' }

    if ($Release) {
        $dlib = @(
            "$env:LOCALAPPDATA\Microsoft\MicrosoftArtifactSigningClientTools\Azure.CodeSigning.Dlib.dll",
            "$env:LOCALAPPDATA\Microsoft\MicrosoftTrustedSigningClientTools\Azure.CodeSigning.Dlib.dll"
        ) | Where-Object { Test-Path $_ } | Select-Object -First 1
        if (-not $dlib) { throw 'Artifact Signing Client Tools were not found. Run: winget install -e --id Microsoft.Azure.ArtifactSigningClientTools.' }
        $signArgs = '/fd', 'SHA256', '/tr', 'http://timestamp.acs.microsoft.com', '/td', 'SHA256',
            '/dlib', $dlib, '/dmdf', (Join-Path $PSScriptRoot 'signing.json')
        Write-Host 'Signing with Azure Artifact Signing (release).' -ForegroundColor Yellow
    } else {
        $cert = if ($CertThumbprint) {
            Get-Item "Cert:\CurrentUser\My\$CertThumbprint" -ErrorAction SilentlyContinue
        } else {
            Get-ChildItem Cert:\CurrentUser\My -CodeSigningCert |
                Where-Object { $_.Issuer -like 'CN=GIBSON-CA,*' -and $_.HasPrivateKey -and $_.NotAfter -gt (Get-Date) } |
                Sort-Object NotAfter | Select-Object -Last 1
        }
        if (-not $cert) { throw 'No GIBSON-CA code signing certificate was found in Cert:\CurrentUser\My. Pass -Release or -NoSign.' }
        # Timestamped so the signatures stay valid after the certificate expires.
        $signArgs = '/fd', 'SHA256', '/tr', 'http://timestamp.digicert.com', '/td', 'SHA256', '/sha1', $cert.Thumbprint
        Write-Host "Signing with $($cert.Subject) (test build)." -ForegroundColor Yellow
    }
}

# Signs only files that aren't already validly signed, so Microsoft's runtime files keep their own signatures.
function Invoke-Sign([string]$dir) {
    $unsigned = Get-ChildItem $dir -Recurse -Include *.exe, *.dll |
        Where-Object { (Get-AuthenticodeSignature $_.FullName).Status -ne 'Valid' } | ForEach-Object FullName
    if (-not $unsigned) { return }
    Invoke-Step "Sign $($unsigned.Count) file(s) in $dir" { & $signtool sign /q @signArgs @unsigned }
}

if (-not $SkipTests) {
    Invoke-Step 'Tests' { dotnet test tests\RdpHub.Core.Tests --nologo -v quiet }
}

# The installer carries its own copy of .NET, which Windows Update never patches: a release must have the latest one.
function Assert-CurrentRuntime([string]$dir) {
    $config = Get-Content (Join-Path $dir 'RdpHub.runtimeconfig.json') -Raw | ConvertFrom-Json
    $bundled = $config.runtimeOptions.includedFrameworks
    $channel = ([version]$bundled[0].version).ToString(2)
    try {
        $latest = Invoke-RestMethod "https://builds.dotnet.microsoft.com/dotnet/release-metadata/$channel/releases.json" -UseBasicParsing
    } catch {
        if ($Release) { throw "Couldn't check for the latest .NET $channel runtime: $($_.Exception.Message)" }
        Write-Warning "Couldn't check for the latest .NET $channel runtime: $($_.Exception.Message)"
        return
    }
    $old = $bundled | Where-Object { [version]$_.version -lt [version]$latest.'latest-runtime' }
    $problem = if ($latest.'support-phase' -eq 'eol') {
        ".NET $channel is out of support. Move the projects to a supported version."
    } elseif ($old) {
        "The build bundles .NET $($old[0].version), but $($latest.'latest-runtime') is out. Raise RuntimeFrameworkVersion in src\RdpHub\RdpHub.csproj."
    }
    if (-not $problem) { Write-Host "Bundles .NET $($bundled[0].version), the latest." -ForegroundColor Green; return }
    if ($Release) { throw $problem }
    Write-Warning $problem
}

foreach ($arch in 'x64', 'arm64') {
    $out = Join-Path $root "publish\$arch"
    if (Test-Path $out) { Remove-Item $out -Recurse -Force }
    # The app picks its PlatformTarget from the runtime; RdpHub.Core must stay AnyCPU, so no -p:PlatformTarget here.
    Invoke-Step "Publish $arch" {
        dotnet publish src\RdpHub -c Release -r "win-$arch" --self-contained true -o $out --nologo -v quiet
    }
    Assert-CurrentRuntime $out
    if (-not $NoSign) { Invoke-Sign $out }
}

# Inno Setup signs the setup and uninstaller itself through the "rdphub" sign tool ($q = quote, $f = file).
$isccSign = @()
if (-not $NoSign) {
    $quoted = ($signtool, 'sign', '/q') + $signArgs | ForEach-Object { if ($_ -match ' ') { "`$q$_`$q" } else { $_ } }
    $isccSign = '/DSign', "/Srdphub=$($quoted -join ' ') `$f"
}
Invoke-Step 'Compile installer (x64 + ARM64)' { & $iscc /Q @isccSign installer\RdpHub.iss }
Invoke-Step 'Compile installer (ARM64 only)' { & $iscc /Q @isccSign /DArch=arm64 installer\RdpHub.iss }

$patterns = 'RdpHub-Setup-*.exe', 'rdphub_arm64_setup_*.exe'
$setups = foreach ($pattern in $patterns) {
    $setup = Get-ChildItem installer\Output -Filter $pattern | Sort-Object LastWriteTime | Select-Object -Last 1
    Write-Host ("Installer: {0} ({1:N0} MB)" -f $setup.FullName, ($setup.Length / 1MB)) -ForegroundColor Green
    if (-not $NoSign) {
        $sig = Get-AuthenticodeSignature $setup.FullName
        if ($sig.Status -ne 'Valid') { throw "$($setup.Name) is not validly signed ($($sig.Status))." }
        Write-Host "  Signed by $($sig.SignerCertificate.Subject)" -ForegroundColor Green
    }
    $setup
}

# Unsigned builds stay local, so the share only ever holds installers people can run.
if ($NoCopy -or $NoSign) { return }
Write-Host "==> Copy to $ShareDir" -ForegroundColor Cyan
try {
    New-Item -ItemType Directory -Path $ShareDir -Force | Out-Null
    $setups | Copy-Item -Destination $ShareDir -Force
    # Older versions go once the new ones are in place, so the share is never left without an installer.
    Get-ChildItem $ShareDir -File | Where-Object {
        $name = $_.Name
        ($patterns | Where-Object { $name -like $_ }) -and $name -notin $setups.Name
    } | ForEach-Object {
        Remove-Item $_.FullName -Force
        Write-Host "  Removed older $($_.Name)"
    }
    $setups | ForEach-Object { Write-Host "  Copied $($_.Name)" -ForegroundColor Green }
} catch {
    # The installers are built and signed either way; only the copy failed.
    Write-Warning "Couldn't copy the installers to $ShareDir`: $($_.Exception.Message)"
}
