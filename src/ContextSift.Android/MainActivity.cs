using Android.App;
using Android.Content;
using Android.Graphics;
using Android.Graphics.Pdf;
using Android.OS;
using Android.Provider;
using Android.Views;
using Android.Widget;
using ContextSift.Core;
using ContextSift.Mobile;
using Path = System.IO.Path;
using Uri = Android.Net.Uri;

[assembly: UsesPermission(Android.Manifest.Permission.Internet)]

namespace ContextSift.Android;

[Activity(Label = "ContextSift", MainLauncher = true, Exported = true, Theme = "@style/ContextSiftTheme",
    ConfigurationChanges = global::Android.Content.PM.ConfigChanges.Orientation | global::Android.Content.PM.ConfigChanges.ScreenSize)]
public sealed class MainActivity : Activity
{
    private const int ImportRequest = 100;
    private const int ExportRequest = 101;
    private Workflow workflow = null!;
    private LinearLayout form = null!;
    private LinearLayout output = null!;
    private EditText paste = null!;
    private EditText focus = null!;
    private EditText url = null!;
    private EditText custom = null!;
    private Spinner length = null!;
    private TextView status = null!;
    private ScrollView scroll = null!;
    private string? exportText;
    private bool settingSource;
    private bool busy;

    protected override void OnCreate(Bundle? savedInstanceState)
    {
        base.OnCreate(savedInstanceState);
        workflow = new(Path.Combine(FilesDir!.AbsolutePath, "Pages"), ReadPdfAsync);
        scroll = new ScrollView(this) { FillViewport = true };
        var layout = Column();
        layout.SetPadding(Dp(20), Dp(20), Dp(20), Dp(30));
        layout.SetBackgroundColor(Color.Rgb(245, 249, 250));
        scroll.AddView(layout);
        layout.Drag += OnDocumentDrop;
        SetContentView(scroll);
        layout.AddView(Label("ContextSift", 30, true));

        form = Column();
        layout.AddView(form);
        AddButton(form, "Choose a document", PickFile);
        paste = Field(form, "Paste text", multiline: true);
        paste.TextChanged += (_, _) =>
        {
            if (settingSource)
                return;
            workflow.Reset();
            output.RemoveAllViews();
            status.Text = "";
        };
        url = Field(form, "Public website URL", type: global::Android.Text.InputTypes.ClassText |
            global::Android.Text.InputTypes.TextVariationUri);
        AddButton(form, "Import website", () => Run(async () =>
        {
            await workflow.FetchAsync(url.Text ?? "");
            SourceReady("Page imported and saved for offline use.");
        }));
        AddButton(form, "Open a saved page", ShowSaved);
        focus = Field(form, "Focus terms (optional)");
        focus.Hint = "Separate keywords or phrases with commas";
        form.AddView(Label("Length", 16, true));
        length = new Spinner(this);
        var choices = ArrayAdapter.CreateFromResource(this, Resource.Array.brief_lengths,
            global::Android.Resource.Layout.SimpleSpinnerItem);
        choices.SetDropDownViewResource(global::Android.Resource.Layout.SimpleSpinnerDropDownItem);
        length.Adapter = choices;
        form.AddView(length);
        length.SetSelection(1);
        custom = Field(form, "Custom word limit", type: global::Android.Text.InputTypes.ClassNumber);
        custom.Text = "300";
        custom.Visibility = ViewStates.Gone;
        length.ItemSelected += (_, _) => custom.Visibility = length.SelectedItemPosition == 3 ? ViewStates.Visible : ViewStates.Gone;
        AddButton(form, "Generate brief", () => Run(async () =>
        {
            var brief = await workflow.GenerateAsync(paste.Text ?? "", focus.Text ?? "", length.SelectedItemPosition, custom.Text ?? "");
            Render(brief);
        }));
        status = Label("", 15);
        status.AccessibilityLiveRegion = AccessibilityLiveRegion.Polite;
        layout.AddView(status);
        output = Column();
        layout.AddView(output);
    }

    private void PickFile()
    {
        using var intent = new Intent(Intent.ActionOpenDocument);
        intent.SetType("*/*");
        intent.AddCategory(Intent.CategoryOpenable);
        StartActivityForResult(intent, ImportRequest);
    }

    protected override void OnActivityResult(int requestCode, Result resultCode, Intent? data)
    {
        base.OnActivityResult(requestCode, resultCode, data);
        if (resultCode != Result.Ok || data?.Data is not { } uri)
        {
            if (requestCode == ExportRequest)
                exportText = null;
            return;
        }
        if (requestCode == ImportRequest)
            Run(() => ImportDocumentAsync(uri));
        else if (requestCode == ExportRequest && exportText is { } text)
        {
            exportText = null;
            Run(async () =>
            {
                await using var stream = ContentResolver!.OpenOutputStream(uri, "wt") ??
                    throw new InvalidDataException("Could not open the export destination.");
                await using var writer = new StreamWriter(stream);
                await writer.WriteAsync(text);
                status.Text = "Brief exported.";
            });
        }
    }

    private async Task ImportDocumentAsync(Uri uri)
    {
        var name = DisplayName(uri);
        await using var stream = ContentResolver!.OpenInputStream(uri) ??
            throw new InvalidDataException("The document could not be opened.");
        await workflow.ImportAsync(name, stream);
        SourceReady("Document loaded.");
    }

    private void OnDocumentDrop(object? sender, View.DragEventArgs args)
    {
        if (busy || args.Event is not { } drag)
            return;
        if (drag.Action == DragAction.Started)
        {
            args.Handled = drag.ClipDescription?.HasMimeType("application/*") == true ||
                drag.ClipDescription?.HasMimeType("text/*") == true;
            return;
        }
        if (drag.Action != DragAction.Drop || drag.ClipData?.GetItemAt(0)?.Uri is not { } uri)
            return;
        args.Handled = true;
        var permission = RequestDragAndDropPermissions(drag);
        Run(async () =>
        {
            try { await ImportDocumentAsync(uri); }
            finally { permission?.Release(); }
        });
    }

    private string DisplayName(Uri uri)
    {
        using var cursor = ContentResolver!.Query(uri, [IOpenableColumns.DisplayName], null, null, null);
        return cursor?.MoveToFirst() == true ? cursor.GetString(0) ?? "" : uri.LastPathSegment ?? "";
    }

    private void ShowSaved() => Run(async () =>
    {
        var pages = await workflow.SavedAsync();
        if (pages.Count == 0)
        {
            status.Text = "No saved pages yet.";
            return;
        }
        using var chooser = new AlertDialog.Builder(this);
        chooser.SetTitle("Saved pages");
        chooser.SetItems(pages.Select(page => $"{page.Title}\n{page.Url}").ToArray(), (_, selected) => Run(async () =>
            {
                await workflow.OpenSavedAsync(pages[selected.Which]);
                SourceReady("Saved page opened offline.");
            }));
        chooser.SetNegativeButton("Cancel", (_, _) => { });
        chooser.Show();
    });

    private void SourceReady(string message)
    {
        settingSource = true;
        paste.Text = "";
        settingSource = false;
        var source = workflow.Source!;
        output.RemoveAllViews();
        status.Text = $"{message}\n{source.Title} · {source.WordCount:N0} words" +
            (source.Warnings.Length > 0 ? "\n" + string.Join("\n", source.Warnings) : "");
    }

    private void Render(Brief brief)
    {
        output.RemoveAllViews();
        output.AddView(Label(brief.Source.Title, 24, true));
        output.AddView(Label($"{brief.Source.WordCount:N0} original words · {brief.CondensedWords:N0} brief words", 15));
        if (brief.Focus.Length > 0)
            output.AddView(Label("Focus: " + string.Join(", ", brief.Focus), 15));
        foreach (var message in brief.Messages)
            output.AddView(Label(message, 15));
        AddButton(output, "Copy brief", () => Copy(brief.Format()));
        AddButton(output, "Export TXT", () => Export(brief, false));
        AddButton(output, "Export Markdown", () => Export(brief, true));
        foreach (var section in brief.Excerpts.GroupBy(excerpt => excerpt.Block.Section))
        {
            output.AddView(Label(section.First().Block.Heading, 20, true));
            foreach (var excerpt in section)
            {
                if (excerpt.Category is { } category)
                    output.AddView(Label(category, 14, true));
                output.AddView(Label(excerpt.Text, 16));
                var row = new LinearLayout(this) { Orientation = Orientation.Horizontal };
                output.AddView(row);
                AddButton(row, excerpt.Reference, () =>
                {
                    using var dialog = new AlertDialog.Builder(this);
                    dialog.SetTitle(excerpt.Block.Reference);
                    dialog.SetMessage(workflow.Context(excerpt));
                    dialog.SetPositiveButton("Close", (_, _) => { });
                    dialog.Show();
                });
                AddButton(row, "Copy excerpt", () => Copy(excerpt.CopyText(brief.Source)));
            }
        }
        output.Post(() => scroll.SmoothScrollTo(0, output.Top));
    }

    private void Copy(string text)
    {
        var clipboard = (global::Android.Content.ClipboardManager)GetSystemService(ClipboardService)!;
        using var clip = ClipData.NewPlainText("ContextSift", text);
        clipboard.PrimaryClip = clip;
        Toast.MakeText(this, "Copied", ToastLength.Short)?.Show();
    }

    private void Export(Brief brief, bool markdown)
    {
        exportText = brief.Format(markdown);
        using var intent = new Intent(Intent.ActionCreateDocument);
        intent.AddCategory(Intent.CategoryOpenable);
        intent.SetType(markdown ? "text/markdown" : "text/plain");
        intent.PutExtra(Intent.ExtraTitle, markdown ? "ContextSift-brief.md" : "ContextSift-brief.txt");
        StartActivityForResult(intent, ExportRequest);
    }

    private async Task<PdfText> ReadPdfAsync(byte[] data, CancellationToken token)
    {
        var path = Path.Combine(CacheDir!.AbsolutePath, $"{Guid.NewGuid():N}.pdf");
        try
        {
            await File.WriteAllBytesAsync(path, data, token);
            using var file = new Java.IO.File(path);
            using var descriptor = ParcelFileDescriptor.Open(file, ParcelFileMode.ReadOnly)!;
            using var renderer = new PdfRenderer(descriptor);
            if (renderer.PageCount > 1500)
                throw new InvalidDataException("The PDF exceeds 1,500 pages.");
            var pages = new List<string>();
            var textLength = 0;
            for (var index = 0; index < renderer.PageCount; index++)
            {
                token.ThrowIfCancellationRequested();
                using var page = renderer.OpenPage(index);
                var text = string.Join("\n", page.TextContents.Select(part => part.Text));
                textLength += text.Length;
                if (textLength > 5_000_000)
                    throw new InvalidDataException("The PDF exceeds 5 million extracted characters.");
                pages.Add(text);
                page.Close();
            }
            return new(null, pages);
        }
        catch (Java.Lang.SecurityException error)
        {
            throw new InvalidDataException("The PDF is encrypted or has a password.", error);
        }
        catch (Java.IO.IOException error)
        {
            throw new InvalidDataException("Android could not open this PDF.", error);
        }
        finally
        {
            File.Delete(path);
        }
    }

    private async void Run(Func<Task> action)
    {
        if (busy)
            return;
        busy = true;
        Toggle(form, false);
        Toggle(output, false);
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
            Toggle(form, true);
            Toggle(output, true);
            busy = false;
        }
    }

    private static void Toggle(View view, bool enabled)
    {
        view.Enabled = enabled;
        if (view is ViewGroup group)
            for (var index = 0; index < group.ChildCount; index++)
                Toggle(group.GetChildAt(index)!, enabled);
    }

    private int Dp(int value) => (int)(value * Resources!.DisplayMetrics!.Density + 0.5f);
    private LinearLayout Column() => new(this) { Orientation = Orientation.Vertical };
    private TextView Label(string text, int size, bool bold = false)
    {
        var label = new TextView(this) { Text = text, TextSize = size };
        label.SetTextColor(Color.Rgb(22, 49, 62));
        label.SetPadding(0, Dp(6), 0, Dp(4));
        if (bold)
            label.SetTypeface(Typeface.Default, TypefaceStyle.Bold);
        return label;
    }

    private EditText Field(LinearLayout layout, string label, bool multiline = false,
        global::Android.Text.InputTypes type = global::Android.Text.InputTypes.ClassText)
    {
        layout.AddView(Label(label, 16, true));
        var view = new EditText(this) { ContentDescription = label };
        view.InputType = multiline ? type | global::Android.Text.InputTypes.TextFlagMultiLine : type;
        if (multiline)
        {
            view.SetMinLines(3);
            view.SetMaxLines(5);
        }
        view.SetFilters([new global::Android.Text.InputFilterLengthFilter(multiline ? 5_000_000 : 2_048)]);
        layout.AddView(view);
        return view;
    }

    private void AddButton(LinearLayout layout, string text, Action action)
    {
        var button = new Button(this) { Text = text };
        button.SetAllCaps(false);
        button.Click += (_, _) => action();
        layout.AddView(button);
    }
}
