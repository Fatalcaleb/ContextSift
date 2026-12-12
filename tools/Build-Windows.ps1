param(
    [string]$JavaHome = $env:JAVA_HOME,
    [string]$PdfDependencies = "",
    [string]$RestoreSource = "",
    [string]$SignToolPath = "",
    [string]$SigningCertificateThumbprint = "",
    [string]$ArtifactSigningDlibPath = "",
    [string]$ArtifactSigningMetadataPath = "",
    [string]$TimestampUrl = "",
    [switch]$StorePayload
)
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
$root = Split-Path -Parent $PSScriptRoot
Set-Location -LiteralPath $root
$iconPath = Join-Path $root 'src/ContextSift.Windows/Assets/ContextSift.ico'

$signArguments = @()
if ($ArtifactSigningDlibPath -or $ArtifactSigningMetadataPath) {
    if (!$ArtifactSigningDlibPath -or !$ArtifactSigningMetadataPath -or $SigningCertificateThumbprint) {
        throw 'Pass both Artifact Signing paths, or pass a certificate thumbprint.'
    }
    if (!$TimestampUrl) { $TimestampUrl = 'http://timestamp.acs.microsoft.com' }
    $signArguments = @('/dlib', (Resolve-Path -LiteralPath $ArtifactSigningDlibPath).Path,
        '/dmdf', (Resolve-Path -LiteralPath $ArtifactSigningMetadataPath).Path)
} elseif ($SigningCertificateThumbprint) {
    $thumbprint = $SigningCertificateThumbprint.Replace(' ', '')
    if ($thumbprint -notmatch '^[a-fA-F0-9]{40}$') { throw 'Enter the certificate thumbprint shown by Windows.' }
    $signArguments = @('/sha1', $thumbprint)
}
if ($signArguments.Count -gt 0) {
    if (!$SignToolPath) { throw 'Pass the path to the Windows SDK x64 SignTool executable.' }
    if ($TimestampUrl -notmatch '^https?://') { throw 'Pass the RFC 3161 timestamp URL from your signing provider.' }
    $SignToolPath = (Resolve-Path -LiteralPath $SignToolPath).Path
}

function Protect-Executable([string]$File) {
    if ($signArguments.Count -eq 0) { return }
    & $SignToolPath sign /fd SHA256 /tr $TimestampUrl /td SHA256 @signArguments $File
    & $SignToolPath verify /pa /tw $File
}
$out = Join-Path $root $(if ($StorePayload) { 'artifacts/windows-store-x64' } else { 'artifacts/windows-x64' })
$pdf = Join-Path $out 'pdf'
$lib = Join-Path $pdf 'lib'
$runtime = Join-Path $pdf 'runtime'
$work = Join-Path $root $(if ($StorePayload) { 'artifacts/windows-store-build' } else { 'artifacts/windows-build' })
New-Item -ItemType Directory -Force -Path $lib,$work | Out-Null

$arguments = @('publish', 'src/ContextSift.Windows', '-c', 'Release', '-r', 'win-x64',
    '--self-contained', 'true', '-p:RuntimeFrameworkVersion=9.0.4', '-o', $out)
if ($RestoreSource) { $arguments += "-p:RestoreSources=$RestoreSource" }
$arguments += "-p:ContextSiftStoreBuild=$($StorePayload.IsPresent.ToString().ToLowerInvariant())"
& dotnet @arguments

if ($PdfDependencies) {
    $jars = @(
        (Join-Path $PdfDependencies 'pdfbox-2.0.31.jar')
        (Join-Path $PdfDependencies 'fontbox-2.0.31.jar')
        (Join-Path $PdfDependencies 'commons-logging-1.2.jar')
    )
} else {
    $gemini = 'C:\Program Files\Android\Android Studio\plugins\gemini\lib'
    $logging = Get-ChildItem (Join-Path $env:USERPROFILE '.gradle\caches\modules-2\files-2.1\commons-logging\commons-logging\1.2') -Filter 'commons-logging-1.2.jar' -File -Recurse -ErrorAction SilentlyContinue | Select-Object -First 1
    if (!$logging) { throw 'Provide -PdfDependencies with the three Apache JAR files listed in README.md.' }
    $jars = @((Join-Path $gemini 'pdfbox-2.0.31.jar'), (Join-Path $gemini 'fontbox-2.0.31.jar'), $logging.FullName)
}
foreach ($jar in $jars) { Copy-Item -LiteralPath $jar -Destination $lib -Force }
$classpath = $jars -join ';'
& (Join-Path $JavaHome 'bin/javac.exe') --release 17 -encoding UTF-8 -cp $classpath -d $work tools/pdf/ContextSiftPdf.java
& (Join-Path $JavaHome 'bin/jar.exe') --create --file (Join-Path $lib 'extractor.jar') -C $work ContextSiftPdf.class -C $work 'ContextSiftPdf$ExtractionLimit.class'
if (!(Test-Path -LiteralPath $runtime)) {
    & (Join-Path $JavaHome 'bin/jlink.exe') --add-modules java.desktop,java.logging --bind-services --strip-debug --no-header-files --no-man-pages --compress=zip-6 --output $runtime
}
Copy-Item -LiteralPath 'THIRD-PARTY.md' -Destination $out -Force
if ($StorePayload) {
    Write-Output $out
    return
}
$csc = Join-Path $env:windir 'Microsoft.NET/Framework64/v4.0.30319/csc.exe'
$setupSource = Join-Path $PSScriptRoot 'Setup.cs'
$project = [xml](Get-Content 'src/ContextSift.Windows/ContextSift.Windows.csproj' -Raw)
$version = $project.Project.PropertyGroup.Version
if ($version -cnotmatch '^\d+\.\d+\.\d+$') { throw 'Set a three-part Windows version in the project file.' }
$versionSource = Join-Path $work 'SetupVersion.cs'
Set-Content -LiteralPath $versionSource -Value "[assembly: System.Reflection.AssemblyVersion(`"$version.0`" )]" -Encoding utf8
& $csc /nologo /target:winexe /platform:x64 /optimize+ /define:UNINSTALLER "/win32icon:$iconPath" "/out:$out/Uninstall.exe" /r:System.Windows.Forms.dll $setupSource $versionSource
foreach ($name in @('ContextSift.exe', 'ContextSift.dll', 'ContextSift.Core.dll', 'Uninstall.exe')) {
    Protect-Executable (Join-Path $out $name)
}
$zip = Join-Path $work 'payload.zip'
if (Test-Path -LiteralPath $zip) { Remove-Item -LiteralPath $zip }
[IO.Compression.ZipFile]::CreateFromDirectory($out, $zip, [IO.Compression.CompressionLevel]::Optimal, $false)
$setup = Join-Path $root 'artifacts/ContextSift-Setup.exe'
& $csc /nologo /target:winexe /platform:x64 /optimize+ "/win32icon:$iconPath" "/out:$setup" "/resource:$zip,ContextSift.Payload" /r:System.Windows.Forms.dll /r:System.IO.Compression.dll /r:System.IO.Compression.FileSystem.dll /r:Microsoft.CSharp.dll $setupSource $versionSource
Protect-Executable $setup
Write-Output $setup
