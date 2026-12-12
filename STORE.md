# Microsoft Store submission

Register at [Microsoft Store for developers](https://storedeveloper.microsoft.com/) and reserve the listing name in Partner Center. In the reserved app, open **Product management → Product identity** and copy these three values exactly.

- Package/Identity/Name
- Package/Identity/Publisher
- Package/Properties/PublisherDisplayName

Build the unsigned x64 package with PowerShell 7, the Windows SDK, and the Windows PDF build dependencies from the README. Pass the reserved display name with `-DisplayName` if it differs from ContextSift.

~~~powershell
./tools/Build-Store.ps1 -PackageName 'NAME_FROM_PARTNER_CENTER' -Publisher 'CN=PUBLISHER_FROM_PARTNER_CENTER' -PublisherDisplayName 'DISPLAY_NAME_FROM_PARTNER_CENTER'
~~~

Upload the `*-store-x64.msix` from `artifacts` on the submission's **Packages** page. The separate `-Preview` build uses a local test identity and cannot be submitted under a real listing. Microsoft signs the Store package after certification. The Store build suppresses the GitHub updater and gets its app updates through Microsoft Store.

## Listing draft

**Short description**

Create compact, source-linked briefs from documents, pasted text, and public web pages.

**Description**

ContextSift helps you find the important passages in a document and keep the source in reach. Open a PDF, DOCX, TXT, or Markdown file, paste text, or import a public web page. Choose a brief length and optionally enter a few focus terms. Open any citation to see the excerpt in context, then copy or export the brief.

Documents and pasted text are processed on your device using deterministic rules, without an AI model or an account. Imported web pages can be reopened offline.

**Features**

- Generate source-linked briefs from documents and pasted text.
- Focus on keywords or phrases and choose a length.
- Open citations to see the original excerpt and surrounding text.
- Copy a full brief or an individual excerpt.
- Export plain text or Markdown.
- Import public web pages and reopen them offline.

**Privacy policy URL**

https://github.com/Fatalcaleb/ContextSift/blob/main/PRIVACY.md

**Certification notes**

The package declares `runFullTrust` because ContextSift is a WPF desktop application. It uses standard Windows file access for user-selected documents and exports. It launches the bundled, local PDF text reader for PDFs. The Store build does not use a separate installer or updater. The local workflow uses no account or network connection. Website import is optional and user initiated.

Use a current screenshot of the desktop app for the English (United States) listing. Review the privacy answers and content-rating questionnaire in Partner Center before submission. Check that the package identity and reserved display name match the listing.
