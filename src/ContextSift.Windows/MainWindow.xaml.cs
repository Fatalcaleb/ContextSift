using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using ContextSift.Core;
using Microsoft.Win32;

namespace ContextSift.Windows;

public partial class MainWindow : Window
{
    private readonly PageCache cache = new(Path.Combine(Environment.GetFolderPath(
        Environment.SpecialFolder.LocalApplicationData), "ContextSift", "Pages"));
    private SourceDocument? source;
    private Brief? brief;
    private bool busy;
    private bool loadingSource;
    private bool pasted;
    internal Action<string> ClipboardWrite { private get; set; } = Clipboard.SetText;

    public MainWindow()
    {
        InitializeComponent();
    }

    private async void BrowseClick(object sender, RoutedEventArgs args)
    {
        var picker = new OpenFileDialog
        {
            Filter = "Supported documents|*.pdf;*.docx;*.txt;*.md;*.markdown|All files|*.*",
            CheckFileExists = true
        };
        if (picker.ShowDialog(this) == true)
            await ImportFileAsync(picker.FileName);
    }

    private void OnDragOver(object sender, DragEventArgs args)
    {
        if (!args.Data.GetDataPresent(DataFormats.FileDrop))
            return;
        args.Effects = busy ? DragDropEffects.None : DragDropEffects.Copy;
        args.Handled = true;
    }

    private async void OnDrop(object sender, DragEventArgs args)
    {
        if (args.Data.GetData(DataFormats.FileDrop) is not string[] files)
            return;
        args.Handled = true;
        if (files.Length == 1)
            await ImportFileAsync(files[0]);
        else
            Status.Text = "Drop one document at a time.";
    }

    internal Task ImportFileAsync(string path) => RunAsync("Reading document…", async () =>
    {
        var imported = await Task.Run(async () =>
        {
            await using var input = File.OpenRead(path);
            return await DocumentImport.OpenAsync(Path.GetFileName(path), input, WindowsPdf.ReadAsync);
        });
        SetSource(imported);
    });

    private async void WebClick(object sender, RoutedEventArgs args)
    {
        var url = UrlBox.Text;
        await RunAsync("Fetching public page…", async () =>
        {
            using var reader = new WebImport();
            var document = await Task.Run(() => reader.FetchAsync(url));
            await cache.SaveAsync(document);
            SetSource(document, "Page imported and saved for offline use.");
        });
    }

    private async void SavedClick(object sender, RoutedEventArgs args)
    {
        await RunAsync("Reading saved pages…", async () =>
        {
            var entries = await cache.ListAsync();
            if (entries.Count == 0)
            {
                Status.Text = "No saved pages yet.";
                return;
            }
            var picker = new Window
            {
                Owner = this, Title = "Saved pages", Width = 620, Height = 400,
                WindowStartupLocation = WindowStartupLocation.CenterOwner
            };
            var layout = new DockPanel { Margin = new Thickness(14) };
            var list = new ListBox { ItemsSource = entries.Select(entry => $"{entry.Title}\n{entry.Url}"), SelectedIndex = 0 };
            var open = new Button { Content = "Open page", IsDefault = true, Margin = new Thickness(0, 9, 0, 0) };
            open.Click += (_, _) => { if (list.SelectedIndex >= 0) picker.DialogResult = true; };
            list.MouseDoubleClick += (_, _) => { if (list.SelectedIndex >= 0) picker.DialogResult = true; };
            DockPanel.SetDock(open, Dock.Bottom);
            layout.Children.Add(open);
            layout.Children.Add(list);
            picker.Content = layout;
            if (picker.ShowDialog() == true)
                SetSource(await cache.OpenAsync(entries[list.SelectedIndex].Path), "Saved page opened offline.");
            else
                Status.Text = "";
        });
    }

    private void SetSource(SourceDocument input, string? message = null)
    {
        source = input;
        pasted = false;
        loadingSource = true;
        PasteBox.Clear();
        loadingSource = false;
        ResetResult();
        BriefTitle.Text = input.Title;
        Counts.Text = $"{input.WordCount:N0} original words";
        Messages.Text = string.Join("\n", input.Warnings);
        Status.Text = message ?? "Source loaded. Choose your settings and generate a brief.";
    }

    private void PasteChanged(object sender, TextChangedEventArgs args)
    {
        if (loadingSource || Excerpts is null)
            return;
        pasted = true;
        source = null;
        ResetResult();
        Status.Text = "";
    }

    private void ResetResult()
    {
        brief = null;
        OutputActions.IsEnabled = false;
        ContextPanel.Visibility = Visibility.Collapsed;
        Excerpts.Children.Clear();
        Messages.Text = "";
        BriefTitle.Text = "Brief";
        Counts.Text = "";
    }

    private void LengthChanged(object sender, SelectionChangedEventArgs args)
    {
        if (CustomBox is not null)
            CustomBox.IsEnabled = LengthBox.SelectedIndex == 3;
    }

    private async void GenerateClick(object sender, RoutedEventArgs args) => await GenerateAsync();

    internal Task GenerateAsync() => RunAsync("Building brief…", async () =>
    {
        var limit = LengthBox.SelectedIndex switch
        {
            0 => BriefBuilder.Short,
            2 => BriefBuilder.Detailed,
            3 when int.TryParse(CustomBox.Text, NumberStyles.None, CultureInfo.InvariantCulture, out var customLimit) => customLimit,
            3 => 0,
            _ => BriefBuilder.Standard
        };
        if (limit is < 1 or > BriefBuilder.MaximumLimit)
            throw new InvalidDataException("Enter a word limit from 1 to 10,000.");
        var text = PasteBox.Text;
        var focus = FocusBox.Text;
        var localSource = source;
        if (!pasted && localSource is null)
            throw new InvalidDataException("Choose a file, paste text, or import a web page first.");
        var result = await Task.Run(() => BriefBuilder.Generate(localSource ?? DocumentImport.FromText(text), focus, limit));
        Render(result);
        Status.Text = "";
    });

    private void Render(Brief result)
    {
        ResetResult();
        brief = result;
        BriefTitle.Text = result.Source.Title;
        Counts.Text = $"{result.Source.WordCount:N0} original words  ·  {result.CondensedWords:N0} brief words";
        var labels = new List<string>();
        if (result.Focus.Length > 0)
            labels.Add("Focus: " + string.Join(", ", result.Focus));
        labels.AddRange(result.Messages);
        Messages.Text = string.Join("\n", labels);
        OutputActions.IsEnabled = true;
        foreach (var group in result.Excerpts.GroupBy(excerpt => excerpt.Block.Section))
        {
            Excerpts.Children.Add(new TextBlock
            {
                Text = group.First().Block.Heading, FontSize = 18, FontWeight = FontWeights.SemiBold,
                Margin = new Thickness(0, 13, 0, 4)
            });
            foreach (var excerpt in group)
            {
                var text = new TextBlock { Text = excerpt.Text, LineHeight = 21, Margin = new Thickness(0, 0, 9, 4) };
                var row = new WrapPanel { Margin = new Thickness(0, 0, 0, 13) };
                var reference = new Button { Content = excerpt.Reference, ToolTip = excerpt.Block.Reference };
                reference.Click += (_, _) => OpenContext(excerpt);
                row.Children.Add(reference);
                var copy = new Button { Content = "Copy excerpt", Padding = new Thickness(7, 4, 7, 4) };
                copy.Click += (_, _) => Copy(excerpt.CopyText(result.Source), "Excerpt and reference copied.");
                row.Children.Add(copy);
                if (excerpt.Category is { } category)
                    row.Children.Add(new TextBlock
                    {
                        Text = category, Foreground = Brushes.Teal, Margin = new Thickness(4, 5, 0, 0)
                    });
                Excerpts.Children.Add(text);
                Excerpts.Children.Add(row);
            }
        }
    }

    internal void OpenContext(Excerpt excerpt)
    {
        if (brief is null)
            return;
        var blocks = brief.Source.Blocks;
        var index = excerpt.Block.Id - 1;
        var start = Math.Max(0, index - 1);
        var end = Math.Min(blocks.Length - 1, index + (excerpt.IncludesNextBlock ? 2 : 1));
        var context = string.Join("\n\n", blocks[start..(end + 1)].Select(block => $"[{block.Reference}]\n{block.Text}"));
        ContextReference.Text = excerpt.Block.Reference;
        ContextText.Text = context;
        ContextPanel.Visibility = Visibility.Visible;
        ContextPanel.IsExpanded = true;
        var selected = context.IndexOf(excerpt.Block.Text, StringComparison.Ordinal);
        if (selected >= 0)
        {
            var primaryLength = Math.Min(excerpt.Text.Length, excerpt.Block.Text.Length - excerpt.Offset);
            ContextText.Focus();
            ContextText.Select(selected + excerpt.Offset, primaryLength);
            ContextText.ScrollToLine(Math.Max(0, ContextText.GetLineIndexFromCharacterIndex(selected + excerpt.Offset) - 1));
        }
    }

    private void CopyBriefClick(object sender, RoutedEventArgs args) => CopyBrief();
    internal void CopyBrief()
    {
        if (brief is not null)
            Copy(brief.Format(), "Brief copied.");
    }

    private void Copy(string text, string success)
    {
        try
        {
            ClipboardWrite(text);
            Status.Text = success;
        }
        catch (Exception error) when (error is System.Runtime.InteropServices.ExternalException or UnauthorizedAccessException)
        {
            Status.Text = "The clipboard is busy. Try copying again.";
        }
    }

    private void ExportTextClick(object sender, RoutedEventArgs args) => Export(false);
    private void ExportMarkdownClick(object sender, RoutedEventArgs args) => Export(true);

    private void Export(bool markdown)
    {
        if (brief is null)
            return;
        var picker = new SaveFileDialog
        {
            FileName = "ContextSift-brief", AddExtension = true, DefaultExt = markdown ? ".md" : ".txt",
            Filter = markdown ? "Markdown|*.md" : "Plain text|*.txt"
        };
        if (picker.ShowDialog(this) != true)
            return;
        try
        {
            ExportTo(picker.FileName, markdown);
            Status.Text = "Brief exported.";
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            Status.Text = error.Message;
        }
    }

    internal void ExportTo(string path, bool markdown) => File.WriteAllText(path, brief!.Format(markdown));
    internal Brief? CurrentBrief => brief;

    private async Task RunAsync(string pending, Func<Task> operation)
    {
        if (busy)
            return;
        busy = true;
        Inputs.IsEnabled = false;
        Status.Text = pending;
        try
        {
            await operation();
        }
        catch (Exception error) when (error is InvalidDataException or IOException or UnauthorizedAccessException or FormatException or
                                      ArgumentException or System.Xml.XmlException or System.Text.Json.JsonException)
        {
            Status.Text = error.Message;
        }
        finally
        {
            Inputs.IsEnabled = true;
            busy = false;
        }
    }
}
