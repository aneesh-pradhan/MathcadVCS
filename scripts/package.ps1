# Builds the Microsoft Store package of XmcdHistory: x64 and ARM64 in one .msixupload file for Partner Center.
# It is not signed, as the Store signs it, so Windows won't install it as it is.
# Name, publisher and version come from src\XmcdHistory\Package.appxmanifest. Raise the version for every upload; the
# Store requires its last number to be 0.
$ErrorActionPreference = 'Stop'
$repo = Split-Path -Parent $PSScriptRoot
$app  = Join-Path $repo 'src\XmcdHistory'
$out  = Join-Path $repo 'artifacts\store'
[xml]$manifest = Get-Content (Join-Path $app 'Package.appxmanifest') -Raw
$identity = $manifest.Package.Identity
$version = $identity.Version

if (Test-Path $out) { Remove-Item $out -Recurse -Force }
$packages = Join-Path $out 'packages'
New-Item -ItemType Directory $packages | Out-Null

foreach ($arch in 'x64', 'arm64') {
    $build = Join-Path $out $arch
    dotnet publish (Join-Path $app 'XmcdHistory.csproj') -c Release -r "win-$arch" -p:Packaged=true -p:DebugType=embedded "-p:Platform=$arch" "-p:AppxPackageDir=$build\" --nologo -v quiet
    if ($LASTEXITCODE -ne 0) { throw "Building the $arch package failed ($LASTEXITCODE)" }
    $msix = @(Get-ChildItem $build -Recurse -Filter "XmcdHistory*_$arch.msix")
    if ($msix.Count -ne 1) { throw "Expected one $arch package in $build, found $($msix.Count)" }
    Copy-Item $msix[0].FullName (Join-Path $packages "XmcdHistory_${version}_$arch.msix")
    Remove-Item $build -Recurse -Force # the rest is for installing it by hand
}

$nuget = if ($env:NUGET_PACKAGES) { $env:NUGET_PACKAGES } else { Join-Path $env:USERPROFILE '.nuget\packages' }
$makeappx = Get-ChildItem (Join-Path $nuget 'microsoft.windows.sdk.buildtools') -Recurse -Filter makeappx.exe |
    Where-Object { $_.Directory.Name -eq 'x64' } | Sort-Object FullName | Select-Object -Last 1
if (-not $makeappx) { throw 'makeappx.exe was not found in the NuGet packages' }
$bundle = Join-Path $out "XmcdHistory_$version.msixbundle"
& $makeappx.FullName bundle /d $packages /p $bundle /bv $version /o | Out-Null
if ($LASTEXITCODE -ne 0) { throw "Bundling failed ($LASTEXITCODE)" }

# An .msixupload file is a zip file with the bundle in it.
$zip = Join-Path $out 'upload.zip'
Compress-Archive $bundle $zip
$upload = Join-Path $out "XmcdHistory_$version.msixupload"
Move-Item $zip $upload
Write-Host "Built $upload ($([math]::Round((Get-Item $upload).Length / 1MB)) MB)"
if ($identity.Name -like '*Placeholder*') { Write-Warning 'The manifest still has the placeholder identity, so Partner Center will reject this file.' }
