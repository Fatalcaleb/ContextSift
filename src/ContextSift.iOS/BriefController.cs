using ContextSift.Core;
using ContextSift.Mobile;
using Foundation;
using PdfKit;
using UIKit;
using UniformTypeIdentifiers;

namespace ContextSift.iOS;

internal sealed class BriefController : UIViewController
{
    private readonly Workflow workflow = new(Path.Combine(Environment.GetFolderPath(
        Environment.SpecialFolder.LocalApplicationData), "ContextSift", "Pages"), ReadPdfAsync);
    private readonly UIStackView form = Column();
    private readonly UIStackView output = Column();
    private readonly UILabel status = Label("", 15);
    private readonly UITextView paste = new() { Font = UIFont.SystemFontOfSize(16), AutocorrectionType = UITextAutocorrectionType.No };
    private readonly UITextField url = Field("https://example.com/article", UIKeyboardType.Url);
    private readonly UITextField focus = Field("Separate keywords or phrases with commas");
    private readonly UITextField custom = Field("1–10,000", UIKeyboardType.NumberPad);
    private readonly UISegmentedControl length = new(new[] { "Short", "Standard", "Detailed", "Custom" });
    private UIScrollView scroll = null!;
    private UIDocumentPickerViewController? picker;
    private bool busy;
    private bool settingSource;
    private string? exportDirectory;
    private DocumentDrop? documentDrop;

    public override void ViewDidLoad()
    {
        base.ViewDidLoad();
        Title = "ContextSift";
        View!.BackgroundColor = UIColor.SystemGroupedBackground;
        NavigationItem.RightBarButtonItem = new UIBarButtonItem("Done", UIBarButtonItemStyle.Plain, (_, _) => View.EndEditing(true));

        scroll = new UIScrollView { TranslatesAutoresizingMaskIntoConstraints = false, KeyboardDismissMode = UIScrollViewKeyboardDismissMode.OnDrag };
        var layout = Column();
        View.AddSubview(scroll);
        documentDrop = new DocumentDrop(this);
        scroll.AddInteraction(new UIDropInteraction(documentDrop));
        scroll.AddSubview(layout);
        NSLayoutConstraint.ActivateConstraints([
            scroll.TopAnchor.ConstraintEqualTo(View.SafeAreaLayoutGuide.TopAnchor),
            scroll.BottomAnchor.ConstraintEqualTo(View.KeyboardLayoutGuide.TopAnchor),
            scroll.LeadingAnchor.ConstraintEqualTo(View.LeadingAnchor),
            scroll.TrailingAnchor.ConstraintEqualTo(View.TrailingAnchor),
            layout.TopAnchor.ConstraintEqualTo(scroll.ContentLayoutGuide.TopAnchor, 16),
            layout.BottomAnchor.ConstraintEqualTo(scroll.ContentLayoutGuide.BottomAnchor, -24),
            layout.LeadingAnchor.ConstraintEqualTo(scroll.ContentLayoutGuide.LeadingAnchor, 18),
            layout.TrailingAnchor.ConstraintEqualTo(scroll.ContentLayoutGuide.TrailingAnchor, -18),
            layout.WidthAnchor.ConstraintEqualTo(scroll.FrameLayoutGuide.WidthAnchor, -36),
        ]);
        layout.AddArrangedSubview(form);
        AddButton(form, "Choose a document", PickDocument);
        form.AddArrangedSubview(Label("Paste text", 16, true));
        paste.AccessibilityLabel = "Paste text";
        paste.BackgroundColor = UIColor.SecondarySystemGroupedBackground;
        paste.Layer.CornerRadius = 8;
        paste.HeightAnchor.ConstraintEqualTo(100).Active = true;
        paste.Changed += (_, _) =>
        {
            if (settingSource)
                return;
            workflow.Reset();
            ClearOutput();
            status.Text = "";
        };
        form.AddArrangedSubview(paste);
        url.AccessibilityLabel = "Public website URL";
        form.AddArrangedSubview(Label("Public website URL", 16, true));
        form.AddArrangedSubview(url);
        AddButton(form, "Import website", () => Run(async () =>
        {
            await workflow.FetchAsync(url.Text ?? "");
            SourceReady("Page imported and saved for offline use.");
        }));
        AddButton(form, "Open a saved page", ShowSaved);
        focus.AccessibilityLabel = "Focus terms";
        form.AddArrangedSubview(Label("Focus terms (optional)", 16, true));
        form.AddArrangedSubview(focus);
        form.AddArrangedSubview(Label("Length", 16, true));
        length.SelectedSegment = 1;
        length.AccessibilityLabel = "Brief length";
        length.ValueChanged += (_, _) => custom.Hidden = length.SelectedSegment != 3;
        form.AddArrangedSubview(length);
        custom.Text = "300";
        custom.Hidden = true;
        custom.AccessibilityLabel = "Custom word limit";
        form.AddArrangedSubview(custom);
        AddButton(form, "Generate brief", () => Run(async () =>
        {
            var brief = await workflow.GenerateAsync(paste.Text ?? "", focus.Text ?? "", (int)length.SelectedSegment, custom.Text ?? "");
            Render(brief);
        }));
        layout.AddArrangedSubview(status);
        layout.AddArrangedSubview(output);
    }

    private void PickDocument()
    {
        picker = new UIDocumentPickerViewController(DocumentTypes().Select(type => type.Type).ToArray(), asCopy: true);
        picker.DidPickDocumentAtUrls += (_, args) =>
        {
            if (args.Urls.FirstOrDefault() is { } item)
                Run(async () =>
                {
                    var secured = item.StartAccessingSecurityScopedResource();
                    try
                    {
                        var path = item.Path ?? throw new InvalidDataException("The selected document has no local path.");
                        await using var stream = File.OpenRead(path);
                        await workflow.ImportAsync(Path.GetFileName(path), stream);
                        SourceReady("Document loaded.");
                    }
                    finally
                    {
                        if (secured)
                            item.StopAccessingSecurityScopedResource();
                    }
                });
            picker = null;
        };
        picker.WasCancelled += (_, _) => picker = null;
        PresentViewController(picker, true, null);
    }

    private static IEnumerable<(UTType Type, string Extension)> DocumentTypes()
    {
        foreach (var extension in new[] { "pdf", "docx", "md", "markdown" })
            if (UTType.CreateFromExtension(extension) is { } type)
                yield return (type, extension);
        yield return (UTTypes.PlainText, "txt");
    }

    private sealed class DocumentDrop(BriefController owner) : UIDropInteractionDelegate
    {
        public override bool CanHandleSession(UIDropInteraction interaction, IUIDropSession session) =>
            !owner.busy && session.Items.Length == 1 && DocumentTypes().Any(type =>
                session.Items[0].ItemProvider.HasItemConformingTo(type.Type.Identifier));

        public override UIDropProposal SessionDidUpdate(UIDropInteraction interaction, IUIDropSession session) =>
            new(UIDropOperation.Copy);

        public override void PerformDrop(UIDropInteraction interaction, IUIDropSession session)
        {
            var item = session.Items.FirstOrDefault()?.ItemProvider;
            if (item is null)
                return;
            var match = DocumentTypes().FirstOrDefault(type => item.HasItemConformingTo(type.Type.Identifier));
            if (match.Type is null)
                return;
            item.LoadFileRepresentation(match.Type.Identifier, (url, error) =>
            {
                try
                {
                    var path = url?.Path ?? throw new InvalidDataException(error?.LocalizedDescription ?? "Could not open the dropped document.");
                    using var input = File.OpenRead(path);
                    if (input.Length > DocumentImport.MaxFileBytes)
                        throw new InvalidDataException("The file exceeds 50 MB.");
                    using var buffer = new MemoryStream();
                    input.CopyTo(buffer);
                    var bytes = buffer.ToArray();
                    var name = item.SuggestedName ?? Path.GetFileName(path);
                    if (!Path.GetExtension(name).Equals("." + match.Extension, StringComparison.OrdinalIgnoreCase))
                        name += "." + match.Extension;
                    owner.BeginInvokeOnMainThread(() => owner.Run(async () =>
                    {
                        using var data = new MemoryStream(bytes);
                        await owner.workflow.ImportAsync(name, data);
                        owner.SourceReady("Document loaded.");
                    }));
                }
                catch (Exception failure) when (failure is IOException or InvalidDataException or UnauthorizedAccessException)
                {
                    owner.BeginInvokeOnMainThread(() => owner.status.Text = failure.Message);
                }
            });
        }
    }

    private void ShowSaved() => Run(async () =>
    {
        var pages = await workflow.SavedAsync();
        if (pages.Count == 0)
        {
            status.Text = "No saved pages yet.";
            return;
        }

        var chooser = UIAlertController.Create("Saved pages", null, UIAlertControllerStyle.Alert);
        foreach (var page in pages)
            chooser.AddAction(UIAlertAction.Create($"{page.Title} · {new Uri(page.Url).Host}", UIAlertActionStyle.Default,
                _ => Run(async () =>
                {
                    await workflow.OpenSavedAsync(page);
                    SourceReady("Saved page opened offline.");
                })));
        chooser.AddAction(UIAlertAction.Create("Cancel", UIAlertActionStyle.Cancel, null));
        PresentViewController(chooser, true, null);
    });

    private void SourceReady(string message)
    {
        settingSource = true;
        paste.Text = "";
        settingSource = false;
        var source = workflow.Source!;
        ClearOutput();
        status.Text = $"{message}\n{source.Title} · {source.WordCount:N0} words" +
            (source.Warnings.Length > 0 ? "\n" + string.Join("\n", source.Warnings) : "");
    }

    private void Render(Brief brief)
    {
        ClearOutput();
        output.AddArrangedSubview(Label(brief.Source.Title, 24, true));
        output.AddArrangedSubview(Label($"{brief.Source.WordCount:N0} original words · {brief.CondensedWords:N0} brief words", 15));
        if (brief.Focus.Length > 0)
            output.AddArrangedSubview(Label("Focus: " + string.Join(", ", brief.Focus), 15));
        foreach (var message in brief.Messages)
            output.AddArrangedSubview(Label(message, 15));
        AddButton(output, "Copy brief", () => Copy(brief.Format()));
        AddButton(output, "Export TXT", () => Export(brief, false));
        AddButton(output, "Export Markdown", () => Export(brief, true));
        foreach (var section in brief.Excerpts.GroupBy(excerpt => excerpt.Block.Section))
        {
            output.AddArrangedSubview(Label(section.First().Block.Heading, 20, true));
            foreach (var excerpt in section)
            {
                if (excerpt.Category is { } category)
                    output.AddArrangedSubview(Label(category, 14, true));
                output.AddArrangedSubview(Label(excerpt.Text, 16));
                var actions = new UIStackView { Axis = UILayoutConstraintAxis.Horizontal, Spacing = 10,
                    Distribution = UIStackViewDistribution.FillEqually };
                output.AddArrangedSubview(actions);
                AddButton(actions, excerpt.Reference, () => ShowContext(excerpt));
                AddButton(actions, "Copy excerpt", () => Copy(excerpt.CopyText(brief.Source)));
            }
        }
        View!.LayoutIfNeeded();
        var destination = output.ConvertRectToView(output.Bounds, scroll);
        destination.Height = 80;
        scroll.ScrollRectToVisible(destination, true);
    }

    private void ShowContext(Excerpt excerpt)
    {
        var viewer = new UIViewController { Title = "Source context" };
        var text = new UITextView
        {
            Editable = false, Font = UIFont.SystemFontOfSize(17), TranslatesAutoresizingMaskIntoConstraints = false,
            Text = excerpt.Block.Reference + "\n\n" + workflow.Context(excerpt)
        };
        viewer.View!.BackgroundColor = UIColor.SystemBackground;
        viewer.View.AddSubview(text);
        NSLayoutConstraint.ActivateConstraints([
            text.TopAnchor.ConstraintEqualTo(viewer.View.SafeAreaLayoutGuide.TopAnchor, 10),
            text.BottomAnchor.ConstraintEqualTo(viewer.View.SafeAreaLayoutGuide.BottomAnchor),
            text.LeadingAnchor.ConstraintEqualTo(viewer.View.LeadingAnchor, 14),
            text.TrailingAnchor.ConstraintEqualTo(viewer.View.TrailingAnchor, -14)
        ]);
        NavigationController?.PushViewController(viewer, true);
    }

    private void Copy(string text)
    {
        UIPasteboard.General.String = text;
        UIAccessibility.PostNotification(UIAccessibilityPostNotification.Announcement, new NSString("Copied"));
    }

    private void Export(Brief brief, bool markdown) => Run(async () =>
    {
        exportDirectory = Path.Combine(Path.GetTempPath(), $"contextsift-{Guid.NewGuid():N}");
        Directory.CreateDirectory(exportDirectory);
        var file = Path.Combine(exportDirectory, markdown ? "ContextSift-brief.md" : "ContextSift-brief.txt");
        await File.WriteAllTextAsync(file, brief.Format(markdown));
        picker = new UIDocumentPickerViewController([NSUrl.FromFilename(file)], asCopy: true);
        picker.DidPickDocumentAtUrls += (_, _) =>
        {
            CleanupExport();
            status.Text = "Brief exported.";
        };
        picker.WasCancelled += (_, _) => CleanupExport();
        PresentViewController(picker, true, null);
    });

    private void CleanupExport()
    {
        picker = null;
        if (exportDirectory is { } directory)
        {
            foreach (var file in Directory.EnumerateFiles(directory))
                File.Delete(file);
            Directory.Delete(directory);
            exportDirectory = null;
        }
    }

    private static Task<PdfText> ReadPdfAsync(byte[] data, CancellationToken token)
    {
        using var bytes = NSData.FromArray(data);
        using var document = new PdfDocument(bytes);
        if (document.IsLocked)
            throw new InvalidDataException("The PDF is encrypted or has a password.");
        if (document.PageCount > 1500)
            throw new InvalidDataException("The PDF exceeds 1,500 pages.");
        var pages = new List<string>();
        var length = 0;
        for (nint index = 0; index < document.PageCount; index++)
        {
            token.ThrowIfCancellationRequested();
            using var page = document.GetPage(index);
            var value = page?.Text ?? "";
            length += value.Length;
            if (length > 5_000_000)
                throw new InvalidDataException("The PDF exceeds 5 million extracted characters.");
            pages.Add(value);
        }
        return Task.FromResult(new PdfText(null, pages));
    }

    private async void Run(Func<Task> action)
    {
        if (busy)
            return;
        busy = true;
        View!.EndEditing(true);
        form.UserInteractionEnabled = output.UserInteractionEnabled = false;
        status.Text = "Working…";
        try
        {
            await action();
            if (status.Text == "Working…")
                status.Text = "";
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or
                                      ArgumentException or System.Xml.XmlException or System.Text.Json.JsonException)
        {
            status.Text = error.Message;
        }
        finally
        {
            form.UserInteractionEnabled = output.UserInteractionEnabled = true;
            busy = false;
        }
    }

    private void ClearOutput()
    {
        foreach (var view in output.ArrangedSubviews)
        {
            output.RemoveArrangedSubview(view);
            view.RemoveFromSuperview();
        }
    }

    private static UIStackView Column() => new() { Axis = UILayoutConstraintAxis.Vertical,
        Spacing = 8, TranslatesAutoresizingMaskIntoConstraints = false };
    private static UILabel Label(string text, int size, bool bold = false) => new() { Text = text,
        TextColor = UIColor.Label, Lines = 0, Font = bold ? UIFont.BoldSystemFontOfSize(size) : UIFont.SystemFontOfSize(size) };
    private static UITextField Field(string placeholder, UIKeyboardType keyboard = UIKeyboardType.Default) => new()
    {
        Placeholder = placeholder, KeyboardType = keyboard, BorderStyle = UITextBorderStyle.RoundedRect,
        AutocapitalizationType = UITextAutocapitalizationType.None, AutocorrectionType = UITextAutocorrectionType.No
    };

    private static void AddButton(UIStackView container, string title, Action action)
    {
        var configuration = UIButtonConfiguration.TintedButtonConfiguration;
        configuration.Title = title;
        configuration.BaseBackgroundColor = UIColor.SystemTeal;
        configuration.BaseForegroundColor = UIColor.Label;
        var button = new UIButton(UIButtonType.System) { Configuration = configuration };
        button.HeightAnchor.ConstraintGreaterThanOrEqualTo(44).Active = true;
        button.TouchUpInside += (_, _) => action();
        container.AddArrangedSubview(button);
    }
}
