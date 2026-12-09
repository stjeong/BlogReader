<#
.SYNOPSIS
    Builds the Release packages: BlogReader-<version>-win-x64.zip and .msix.

.DESCRIPTION
    Publishes a self-contained win-x64 build (no .NET runtime needed on the target PC),
    zips it, and packs the same files into an MSIX with MakeAppx from the Windows SDK.

    The MSIX is signed only when a certificate is supplied through the environment:
      MSIX_CERT_PFX_BASE64  base64 of a .pfx code-signing certificate
      MSIX_CERT_PASSWORD    its password
    Without them the MSIX is left unsigned (Windows will not install it until it is signed).

    Used by .github/workflows/release.yml; also runs locally: pwsh packaging/build-package.ps1
#>
param(
    [string]$OutputDir = (Join-Path $PSScriptRoot '..\artifacts')
)

$ErrorActionPreference = 'Stop'
$root = Resolve-Path (Join-Path $PSScriptRoot '..')
$project = Join-Path $root 'src\BlogReader.csproj'
$rid = 'win-x64'

function Find-SdkTool([string]$name) {
    $tool = Get-ChildItem "${env:ProgramFiles(x86)}\Windows Kits\10\bin\*\x64\$name" -ErrorAction SilentlyContinue |
        Sort-Object { [version]$_.Directory.Parent.Name } | Select-Object -Last 1
    if (-not $tool) { throw "$name not found. Install the Windows SDK." }
    $tool.FullName
}

# ---- version: the csproj <Version> is the single source ----
$version = ([xml](Get-Content $project -Raw)).Project.PropertyGroup.Version | Where-Object { $_ } | Select-Object -First 1
if ($version -notmatch '^\d+\.\d+\.\d+$') { throw "Unexpected <Version> in csproj: '$version'" }
Write-Host "BlogReader $version"

New-Item -ItemType Directory -Force $OutputDir | Out-Null
$OutputDir = (Resolve-Path $OutputDir).Path
$work = Join-Path $OutputDir '_work'
if (Test-Path $work) { Remove-Item $work -Recurse -Force }
$publish = Join-Path $work 'publish'

# ---- publish ----
dotnet publish $project -c Release -r $rid --self-contained true -o $publish -p:DebugType=none --nologo
if ($LASTEXITCODE -ne 0) { throw 'dotnet publish failed.' }

# ---- zip ----
$zip = Join-Path $OutputDir "BlogReader-$version-$rid.zip"
if (Test-Path $zip) { Remove-Item $zip -Force }
Compress-Archive -Path (Join-Path $publish '*') -DestinationPath $zip
Write-Host "Created $zip"

# ---- msix layout: published files + logos + manifest ----
$layout = Join-Path $work 'msix'
Copy-Item $publish $layout -Recurse
Copy-Item (Join-Path $PSScriptRoot 'Assets') (Join-Path $layout 'Assets') -Recurse

$pfx = $null
$publisher = $null
if ($env:MSIX_CERT_PFX_BASE64) {
    $pfx = Join-Path $work 'signing.pfx'
    [IO.File]::WriteAllBytes($pfx, [Convert]::FromBase64String($env:MSIX_CERT_PFX_BASE64))
    $password = ConvertTo-SecureString ([string]$env:MSIX_CERT_PASSWORD) -AsPlainText -Force
    # The manifest publisher must be exactly the certificate subject, or signing fails.
    $publisher = (Get-PfxData -FilePath $pfx -Password $password).EndEntityCertificates[0].Subject
}

$manifest = [xml](Get-Content (Join-Path $PSScriptRoot 'AppxManifest.xml') -Raw)
$manifest.Package.Identity.Version = "$version.0"
if ($publisher) { $manifest.Package.Identity.Publisher = $publisher }
$manifest.Save((Join-Path $layout 'AppxManifest.xml'))

# ---- pack ----
$msix = Join-Path $OutputDir "BlogReader-$version-$rid.msix"
& (Find-SdkTool 'makeappx.exe') pack /d $layout /p $msix /o | Select-Object -Last 3
if ($LASTEXITCODE -ne 0) { throw 'makeappx pack failed.' }

# ---- sign (optional) ----
if ($pfx) {
    & (Find-SdkTool 'signtool.exe') sign /fd SHA256 /f $pfx /p ([string]$env:MSIX_CERT_PASSWORD) /tr http://timestamp.digicert.com /td SHA256 $msix
    if ($LASTEXITCODE -ne 0) { throw 'signtool sign failed.' }
    Write-Host "Created $msix (signed as '$publisher')"
} else {
    Write-Warning "No signing certificate (MSIX_CERT_PFX_BASE64): $msix is UNSIGNED and cannot be installed as is."
}

Remove-Item $work -Recurse -Force
if ($env:GITHUB_OUTPUT) { "version=$version" >> $env:GITHUB_OUTPUT }
