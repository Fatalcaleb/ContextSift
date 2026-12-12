# ContextSift

ContextSift creates compact, source-linked briefs from PDF, DOCX, TXT, Markdown, pasted text, and public web pages. It extracts and ranks original passages with deterministic rules. File processing, summarization, and saved pages work on the device and require no account.

## Use the app

1. Drop or choose a document, or paste text. To import a web page, enter its public URL and choose **Import**. Use **Open a saved page** to work with it offline.
2. Enter optional keywords or phrases separated by commas. Choose **Short** (120 words), **Standard** (300), **Detailed** (650), or a custom budget from 1 to 10,000.
3. Select **Generate brief**. Select a citation to see the source block and nearby text. **Copy excerpt** includes the source title and citation. **Copy brief**, **Export TXT**, and **Export Markdown** produce portable text with references.

On Windows, use the **File**, **Paste**, or **Web** tab to choose a source. The **Export** menu offers plain text and Markdown. Keyboard shortcuts are **Ctrl+O** to open a file, **Ctrl+Enter** to generate a brief, **Ctrl+Shift+C** to copy it, and **Esc** to close the source context and return to the reference.

The budget includes the title, focus line, section headings, and references. The app skips excerpts that cannot fit intact. It displays a message when the title and source details alone exceed the selected limit. Most source references identify the source heading and numbered block. PDF references also give the physical page number.

Web import fetches HTML after you press **Import**. It caps the response body at 4 MB, the chain at four redirects, and the request at 20 seconds. It validates the destination, connects directly to the checked public address, and revalidates redirects. The cache stores extracted text, source references, and the public URL. Signed-in pages and pages that require script rendering may be unavailable.

PDFs need a text layer. Extraction order and table structure depend on the PDF. Check glyph warnings and figures against the original. The Windows, Android, and iPhone PDF adapters can extract layout differently. The ranking and formatting core uses the same rules on each platform when given the same extracted text.

## Build Windows x64

Requirements are Windows, PowerShell 7, the .NET 9 SDK, and a Windows x64 JDK 21 with `javac`, `jar`, and `jlink`. Put the following original artifacts from Maven Central in a directory of your choice:

- `org.apache.pdfbox:pdfbox:2.0.31`
- `org.apache.pdfbox:fontbox:2.0.31`
- `commons-logging:commons-logging:1.2`

Pass the directory and JDK path to the packaging script. The script can also use the matching JARs from a local Android Studio and Gradle install when available.

~~~powershell
./tools/Build-Windows.ps1 -JavaHome 'C:\path\to\jdk-21' -PdfDependencies 'C:\path\to\jars'
~~~

Run `artifacts/ContextSift-Setup.exe` to install for the current user. Launch **ContextSift** from Start. The build includes the .NET Desktop runtime and Java PDF reader. Saved pages are under `%LOCALAPPDATA%\ContextSift\Pages`.

### Signing for public Windows downloads

The default build is unsigned. For direct GitHub downloads, use a public-trust signing identity from [Microsoft Artifact Signing](https://learn.microsoft.com/azure/artifact-signing/quickstart) or a trusted commercial code-signing provider. A valid signature displays a verified publisher. Microsoft Defender SmartScreen can still flag a newly published download while it builds reputation.

After the signing provider verifies your identity, use the Windows SDK x64 SignTool with one of these options:

- For Microsoft Artifact Signing, pass `-SignToolPath`, `-ArtifactSigningDlibPath`, and `-ArtifactSigningMetadataPath`. Use the client library and metadata for your account and certificate profile.
- For a code-signing certificate in your Windows user certificate store, pass `-SignToolPath`, `-SigningCertificateThumbprint`, and `-TimestampUrl` from your provider's documentation.

The build signs and verifies the ContextSift app and uninstaller before packing them. It then signs and verifies the installer. Publish the signed installer after the signing step so GitHub records the checksum for the final bytes that the updater will download.

For the separately packaged Microsoft Store edition, see [Microsoft Store submission](STORE.md).

### Windows updates

Install an updater-enabled Windows build once using the setup file. ContextSift checks GitHub Releases at startup and on demand from **Updates**. When a newer stable release is available, choose **Download and install**. ContextSift checks the download size and GitHub's SHA-256 digest before launching the installer. The installed app closes and reopens after the update. Saved pages remain in their own directory.

Public releases require no token. For the private repository, open **Authentication for a private release** and enter a fine-grained GitHub personal access token scoped to `Fatalcaleb/ContextSift` with **Contents: Read-only**. **Remember token and check at startup** saves the token in Windows Credential Manager. GitHub asset redirects never receive the token. Documents and saved pages are available offline.

To publish a Windows update, bump `<Version>` in `ContextSift.Windows.csproj`, rebuild and verify the installer, and [publish a GitHub Release](https://github.com/Fatalcaleb/ContextSift/releases/new). Use a stable tag matching the built version (for example, `v1.2.0`) and attach `ContextSift-Setup.exe` under that exact name. A commit, tag by itself, or source-code ZIP is insufficient. Keep the previous installer available for recovery. A separate public distribution repository can be used by pointing `GitHubUpdater.Repository` at it before building the initial installer.

## Build Android

Android 15 (API 35) or newer enables the platform PDF text extractor. Install the .NET 9 SDK, the `android` workload, Android SDK Platform 35 and its build tools, and the JDK required by the workload (JDK 17 for the .NET 9 API 35 workload used here).

~~~powershell
dotnet workload install android
dotnet build src/ContextSift.Android -c Release -p:AndroidSdkDirectory=C:\path\to\Android\Sdk -p:JavaSdkDirectory=C:\path\to\jdk-17
~~~

The APK is under `src/ContextSift.Android/bin/Release/net9.0-android35.0/`. Add `-p:RuntimeIdentifier=android-arm64` to build for ARM64 phones only, or `-p:RuntimeIdentifier=android-x64` for an x64 emulator. The delivered ARM64 APK uses a development signing key for sideloading. Use `adb install -r <signed-apk>` or open it on the device. For distribution, use a dedicated signing keystore and the Android MSBuild signing properties. Keep the keystore and credentials outside version control. Use a local source and a local export destination when testing in airplane mode.

## Build iPhone

Use a Mac with Xcode compatible with the .NET 9 iOS 18.2 workload. The deployment target is iOS 16. The UI uses UIKit and PDF extraction uses PDFKit.

~~~sh
dotnet workload install ios
dotnet build src/ContextSift.iOS -c Debug -p:RuntimeIdentifier=iossimulator-arm64
~~~

Use `iossimulator-x64` on an Intel Mac. Install the generated `.app` on a booted simulator with `xcrun simctl install booted <app-path>`, then launch it with `xcrun simctl launch booted com.contextsift.app`.

For a physical iPhone, use `ios-arm64` and set an app identifier registered to your Apple Developer team. Configure a certificate and matching provisioning profile in Xcode or through `CodesignKey` and `CodesignProvision`. Add `-p:BuildIpa=true` when publishing a signed device build.

## Source and verification

`src/ContextSift.Core` handles import, ranking, formatting, and the offline web cache. Each platform supplies a PDF text adapter and native file, clipboard, and sharing controls.

Run the verification program to generate fixtures and test the core. The optional live run uses the app's actual HTTP client.

~~~powershell
dotnet run --project tests/ContextSift.Verify
dotnet run --project tests/ContextSift.Verify -- --live
~~~

After building Windows, run `artifacts/windows-x64/ContextSift.exe --verify artifacts/verification` in an interactive Windows session. The report is `artifacts/verification/windows-ui-result.txt`. See [VERIFICATION.md](VERIFICATION.md) for the delivery test record.
