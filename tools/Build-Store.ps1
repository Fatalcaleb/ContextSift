param(
    [string]$PackageName = "",
    [string]$Publisher = "",
    [string]$PublisherDisplayName = "",
    [string]$DisplayName = "ContextSift",
    [string]$MakeAppxPath = "",
    [string]$JavaHome = $env:JAVA_HOME,
    [string]$PdfDependencies = "",
    [string]$RestoreSource = "",
    [switch]$Preview
)

$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
$root = Split-Path -Parent $PSScriptRoot
Set-Location -LiteralPath $root

if ($Preview) {
    if ($PackageName -or $Publisher -or $PublisherDisplayName -or $DisplayName -ne 'ContextSift') {
        throw 'Use -Preview without publisher or package identity values.'
    }
    $PackageName = 'ContextSift.PackagingPreview'
    $Publisher = 'CN=ContextSift Packaging Preview'
    $PublisherDisplayName = 'ContextSift Packaging Preview'
} elseif ($PackageName -notmatch '^[A-Za-z0-9.-]{3,50}$' -or
          $Publisher -notmatch '(?i)^CN=\S' -or
          [string]::IsNullOrWhiteSpace($PublisherDisplayName) -or
          [string]::IsNullOrWhiteSpace($DisplayName)) {
    throw 'Copy Package/Identity/Name, Package/Identity/Publisher, and Package/Properties/PublisherDisplayName from Partner Center.'
}

if (!$MakeAppxPath) {
    $toolsDirectory = Join-Path ([Environment]::GetFolderPath('ProgramFilesX86')) 'Windows Kits/10/bin'
    $sdk = Get-ChildItem -LiteralPath $toolsDirectory -Directory |
        Where-Object { $_.Name -as [version] } |
        Sort-Object { [version]$_.Name } -Descending |
        Where-Object { Test-Path -LiteralPath (Join-Path $_.FullName 'x64/makeappx.exe') } |
        Select-Object -First 1
    if (!$sdk) { throw 'Install the Windows SDK or pass -MakeAppxPath.' }
    $MakeAppxPath = Join-Path $sdk.FullName 'x64/makeappx.exe'
}
$MakeAppxPath = (Resolve-Path -LiteralPath $MakeAppxPath).Path

$payloadBuild = @{
    StorePayload = $true
    JavaHome = $JavaHome
    PdfDependencies = $PdfDependencies
    RestoreSource = $RestoreSource
}
& (Join-Path $PSScriptRoot 'Build-Windows.ps1') @payloadBuild

$payload = Join-Path $root 'artifacts/windows-store-x64'
$assets = Join-Path $payload 'Assets'
New-Item -ItemType Directory -Force -Path $assets | Out-Null
Add-Type -AssemblyName System.Drawing
$icon = [Drawing.Icon]::new((Join-Path $root 'src/ContextSift.Windows/Assets/ContextSift.ico'), 256, 256)
$original = $icon.ToBitmap()
try {
    $logos = @{ 'StoreLogo.png' = 50; 'Square44x44Logo.png' = 44; 'Square150x150Logo.png' = 150 }
    foreach ($logo in $logos.GetEnumerator()) {
        $size = $logo.Value
        $bitmap = [Drawing.Bitmap]::new($size, $size)
        $graphics = [Drawing.Graphics]::FromImage($bitmap)
        try {
            $graphics.InterpolationMode = [Drawing.Drawing2D.InterpolationMode]::HighQualityBicubic
            $graphics.DrawImage($original, 0, 0, $size, $size)
            $bitmap.Save((Join-Path $assets $logo.Key), [Drawing.Imaging.ImageFormat]::Png)
        } finally {
            $graphics.Dispose()
            $bitmap.Dispose()
        }
    }
} finally {
    $original.Dispose()
    $icon.Dispose()
}

$project = [xml](Get-Content -LiteralPath 'src/ContextSift.Windows/ContextSift.Windows.csproj' -Raw)
$version = $project.SelectSingleNode('/Project/PropertyGroup/Version').InnerText
if ($version -cnotmatch '^\d+\.\d+\.\d+$') { throw 'Set a three-part Windows version in the project file.' }
$manifest = [xml](Get-Content -LiteralPath (Join-Path $PSScriptRoot 'Store/AppxManifest.xml') -Raw)
$manifest.Package.Identity.SetAttribute('Name', $PackageName)
$manifest.Package.Identity.SetAttribute('Publisher', $Publisher)
$manifest.Package.Identity.SetAttribute('Version', "$version.0")
$manifest.Package.Properties.DisplayName = $DisplayName
$manifest.Package.Properties.PublisherDisplayName = $PublisherDisplayName
$visuals = $manifest.Package.Applications.Application.ChildNodes |
    Where-Object LocalName -eq 'VisualElements' | Select-Object -First 1
$visuals.SetAttribute('DisplayName', $DisplayName)
$manifest.Save((Join-Path $payload 'AppxManifest.xml'))

$edition = if ($Preview) { 'preview' } else { 'store' }
$output = Join-Path $root "artifacts/ContextSift-$version-$edition-x64.msix"
& $MakeAppxPath pack /d $payload /p $output /o
Write-Output $output
