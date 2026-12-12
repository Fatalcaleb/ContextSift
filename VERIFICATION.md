# ContextSift verification

| Platform | Verified | Limits of verification |
| --- | --- | --- |
| Shared core | TXT, Markdown, and DOCX extraction, headings and tables, a source with more than 100,000 words, focus at the end of the source, repeatable output, missing and omitted focus passages, negation and cross-paragraph exceptions. | PDF layout differs across platform PDF readers. |
| Windows x64 | Built the self-contained installer, extracted its payload, and launched the packaged WPF program with networking disabled. Verified all four file formats, PDF page references and image-only feedback, clickable excerpt context, text input, both copy payloads, both export files, long-document focus, and no-match feedback. | The session denied native clipboard access, so clipboard payloads were verified with an in-process clipboard. The automated run exercised the import and export handlers. The modal OS pickers, Start-menu registration, and a native drag gesture were not exercised in this session. |
| Website import | HTML title, headings, text, lists and tables, navigation and ad removal, public redirect flow, blocked local and reserved targets, blocked redirect, sign-in status, download limit, cache write, and offline reopen and regeneration. | HTTP response fixtures covered the import pipeline. Live HTTPS to example.com failed because DNS/network access was disabled. |
| Android | Built a signed ARM64 APK for API 35. Android's `apksigner` verified its v3 signature, and `aapt` confirmed the package ID, launch activity, API level, and ARM64 native code. | ADB could not create its local socket pair in this session, so the APK was not installed or run on an emulator. |
| iPhone | The iOS 18.2 target compiled against the installed managed SDK. | App bundling, signing, and execution require a Mac with Xcode and an Apple simulator or device. |

For an on-device acceptance run, use the four generated documents, open a source reference, copy an excerpt, and export both formats. Generate a brief with an absent term and with a tight word budget. Import a public article, switch the device to airplane mode, and reopen the saved article with different focus terms.
