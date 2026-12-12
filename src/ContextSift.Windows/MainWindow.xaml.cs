using System.Globalization;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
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
    private Button? contextOrigin;
    internal Action<string> ClipboardWrite { private get; set; } = Clipboard.SetText;

    public MainWindow()
    {
        InitializeComponent();
        if (Program.UsesStoreUpdates)
            UpdatesButton.Visibility = Visibility.Collapsed;
    }

    private void UpdatesClick(object sender, RoutedEventArgs args) => new UpdateWindow { Owner = this }.ShowDialog();

    internal async Task CheckForUpdateOnStartupAsync()
    {
        try
        {
            var token = UpdateCredentials.Read() ?? "";
            using var updater = new GitHubUpdater();
            if (await updater.CheckAsync(UpdateWindow.InstalledVersion, token, CancellationToken.None) is { } latest)
            {
                UpdatesButton.Content = "Update available";
                UpdatesButton.ToolTip = $"ContextSift {latest.Version} is available";
            }
        }
        catch (Exception error) when (error is System.ComponentModel.Win32Exception or InvalidDataException or IOException or
                                      System.Net.Http.HttpRequestException or OperationCanceledException or System.Text.Json.JsonException)
        {
            // Startup checks should never interrupt offline use. The update dialog shows errors on demand.
        }
    }

    private async void BrowseClick(object sender, RoutedEventArgs args)
    {
        if (busy)
            return;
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
        var supported = !busy && args.Data.GetData(DataFormats.FileDrop) is string[] paths && paths is [var path] &&
            Path.GetExtension(path).ToLowerInvariant() is ".pdf" or ".docx" or ".txt" or ".md" or ".markdown";
        args.Effects = supported ? DragDropEffects.Copy : DragDropEffects.None;
        ShowDropFeedback(supported);
        args.Handled = true;
    }

    private void OnDragLeave(object sender, DragEventArgs args) => ShowDropFeedback(false);

    private void ShowDropFeedback(bool ready)
    {
        DropZone.BorderBrush = (Brush)FindResource(ready ? "Accent" : "Line");
        DropHint.Text = ready ? "Release to open this document" : "Drop a document here";
    }

    private async void OnDrop(object sender, DragEventArgs args)
    {
        if (args.Data.GetData(DataFormats.FileDrop) is not string[] files)
            return;
        args.Handled = true;
        ShowDropFeedback(false);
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
        SetSource(imported, sourceTab: 0);
    });

    private async void WebClick(object sender, RoutedEventArgs args)
    {
        var url = UrlBox.Text;
        await RunAsync("Fetching public page…", async () =>
        {
            using var reader = new WebImport();
            var document = await Task.Run(() => reader.FetchAsync(url));
            await cache.SaveAsync(document);
            SetSource(document, "Page imported and saved for offline use.", sourceTab: 2);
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
                MinWidth = 420, MinHeight = 260, FontFamily = FontFamily, FontSize = FontSize,
                Background = (Brush)FindResource("Panel"), WindowStartupLocation = WindowStartupLocation.CenterOwner
            };
            var layout = new DockPanel { Margin = new Thickness(18) };
            var list = new ListBox { BorderBrush = (Brush)FindResource("Line") };
            AutomationProperties.SetName(list, "Saved website pages");
            foreach (var entry in entries)
            {
                var item = new StackPanel { Margin = new Thickness(5) };
                item.Children.Add(new TextBlock { Text = entry.Title, FontWeight = FontWeights.SemiBold });
                item.Children.Add(new TextBlock { Text = entry.Url, FontSize = 12, Margin = new Thickness(0, 2, 0, 0) });
                list.Items.Add(new ListBoxItem { Content = item });
            }
            list.SelectedIndex = 0;
            var open = new Button { Content = "Open page", IsDefault = true, Style = (Style)FindResource("PrimaryButton") };
            var cancel = new Button
            {
                Content = "Cancel", IsCancel = true, Style = (Style)FindResource(typeof(Button)),
                Margin = new Thickness(0, 0, 8, 0)
            };
            open.Click += (_, _) => { if (list.SelectedIndex >= 0) picker.DialogResult = true; };
            list.MouseDoubleClick += (_, _) => { if (list.SelectedIndex >= 0) picker.DialogResult = true; };
            var actions = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0) };
            actions.Children.Add(cancel);
            actions.Children.Add(open);
            DockPanel.SetDock(actions, Dock.Bottom);
            layout.Children.Add(actions);
            layout.Children.Add(list);
            picker.Content = layout;
            if (picker.ShowDialog() == true)
                SetSource(await cache.OpenAsync(entries[list.SelectedIndex].Path), "Saved page opened offline.", sourceTab: 2);
            else
                Status.Text = "";
        });
    }

    private void SetSource(SourceDocument input, string? message = null, int sourceTab = 0)
    {
        source = input;
        pasted = false;
        loadingSource = true;
        PasteBox.Clear();
        loadingSource = false;
        SourceTabs.SelectedIndex = sourceTab;
        ResetResult();
        SourceCard.Visibility = Visibility.Visible;
        SourceName.Text = input.Title;
        EmptyTitle.Text = "Ready to generate";
        EmptyHint.Text = $"{input.WordCount:N0} words in the source. Choose Generate brief to continue.";
        Status.Text = input.Warnings.Length > 0 ? string.Join(" ", input.Warnings) : message ?? "Document loaded.";
    }

    private void PasteChanged(object sender, TextChangedEventArgs args)
    {
        if (loadingSource || Excerpts is null)
            return;
        pasted = !string.IsNullOrWhiteSpace(PasteBox.Text);
        source = null;
        ResetResult();
        SourceCard.Visibility = pasted ? Visibility.Visible : Visibility.Collapsed;
        SourceName.Text = pasted ? "Pasted text" : "";
        if (pasted)
        {
            EmptyTitle.Text = "Ready to generate";
            EmptyHint.Text = "Choose Generate brief to use your pasted text.";
        }
        Status.Text = "";
    }

    private void SourceTabChanged(object sender, SelectionChangedEventArgs args)
    {
        if (args.Source == SourceTabs && SourceTabs.SelectedIndex == 1 && IsLoaded)
            Dispatcher.InvokeAsync(() => PasteBox.Focus(), System.Windows.Threading.DispatcherPriority.Input);
    }

    private void ResetResult()
    {
        brief = null;
        contextOrigin = null;
        OutputActions.IsEnabled = false;
        OutputActions.Visibility = Visibility.Collapsed;
        ContextPanel.Visibility = Visibility.Collapsed;
        BriefScroll.Visibility = Visibility.Collapsed;
        EmptyState.Visibility = Visibility.Visible;
        EmptyTitle.Text = "Choose a source to begin";
        EmptyHint.Text = "Open a document, paste text, or import a public web page.";
        Excerpts.Children.Clear();
        Messages.Text = "";
        BriefTitle.Text = "Brief";
        Counts.Text = "";
    }

    private void LengthChanged(object sender, SelectionChangedEventArgs args)
    {
        if (CustomBox is not null)
            CustomBox.Visibility = LengthBox.SelectedIndex == 3 ? Visibility.Visible : Visibility.Collapsed;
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
        EmptyState.Visibility = Visibility.Collapsed;
        BriefScroll.Visibility = Visibility.Visible;
        BriefScroll.ScrollToTop();
        BriefTitle.Text = result.Source.Title;
        Counts.Text = $"{result.Source.WordCount:N0} original words  ·  {result.CondensedWords:N0} brief words";
        FocusSummary.Text = result.Focus.Length == 0 ? "" : "Focus: " + string.Join(", ", result.Focus);
        FocusSummary.Visibility = result.Focus.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        Messages.Text = string.Join("\n", result.Messages);
        Messages.Visibility = result.Messages.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        OutputActions.Visibility = Visibility.Visible;
        OutputActions.IsEnabled = true;
        foreach (var group in result.Excerpts.GroupBy(excerpt => excerpt.Block.Section))
        {
            var heading = new TextBlock
            {
                Text = group.First().Block.Heading, FontSize = 19, FontWeight = FontWeights.SemiBold,
                Margin = new Thickness(0, 18, 0, 8)
            };
            AutomationProperties.SetHeadingLevel(heading, AutomationHeadingLevel.Level4);
            Excerpts.Children.Add(heading);
            foreach (var excerpt in group)
            {
                var text = new TextBlock { Text = excerpt.Text, FontSize = 15, LineHeight = 24, Margin = new Thickness(0, 0, 0, 9) };
                var row = new WrapPanel();
                var reference = new Button
                {
                    Content = excerpt.Reference, ToolTip = excerpt.Block.Reference,
                    Style = (Style)FindResource("ReferenceButton"), Margin = new Thickness(0, 0, 7, 0)
                };
                AutomationProperties.SetName(reference, $"Open source context for {excerpt.Block.Reference}");
                reference.Click += (_, _) => OpenContext(excerpt, reference);
                row.Children.Add(reference);
                var copy = new Button { Content = "Copy excerpt", MinHeight = 32, FontSize = 13, Padding = new Thickness(10, 4, 10, 4) };
                AutomationProperties.SetName(copy, $"Copy excerpt from {excerpt.Block.Reference}");
                copy.Click += (_, _) => Copy(excerpt.CopyText(result.Source), "Excerpt and reference copied.");
                row.Children.Add(copy);
                if (excerpt.Category is { } category)
                    row.Children.Add(new TextBlock
                    {
                        Text = category, Style = (Style)FindResource("Caption"),
                        VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(9, 0, 0, 0)
                    });
                var passage = new StackPanel();
                passage.Children.Add(text);
                passage.Children.Add(row);
                Excerpts.Children.Add(new Border
                {
                    Background = (Brush)FindResource("Tint"), BorderBrush = (Brush)FindResource("Line"),
                    BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(8),
                    Margin = new Thickness(0, 0, 0, 9), Padding = new Thickness(13, 10, 13, 10), Child = passage
                });
            }
        }
    }

    private void OpenContext(Excerpt excerpt, Button origin)
    {
        if (brief is null)
            return;
        var blocks = brief.Source.Blocks;
        var index = excerpt.Block.Id - 1;
        var start = Math.Max(0, index - 1);
        var end = Math.Min(blocks.Length - 1, index + (excerpt.IncludesNextBlock ? 2 : 1));
        var context = new StringBuilder();
        var selected = 0;
        for (var position = start; position <= end; position++)
        {
            if (position > start)
                context.Append("\r\n\r\n");
            var block = blocks[position];
            context.Append('[').Append(block.Reference).Append("]\r\n");
            if (position == index)
                selected = context.Length + excerpt.Offset;
            context.Append(block.Text);
        }
        contextOrigin = origin;
        ContextReference.Text = excerpt.Block.Reference;
        ContextText.Text = context.ToString();
        ContextPanel.Visibility = Visibility.Visible;
        ContextPanel.UpdateLayout();
        var primaryLength = Math.Min(excerpt.Text.Length, excerpt.Block.Text.Length - excerpt.Offset);
        ContextText.Focus();
        ContextText.Select(selected, primaryLength);
        ContextText.ScrollToLine(Math.Max(0, ContextText.GetLineIndexFromCharacterIndex(selected) - 1));
    }

    private void CloseContextClick(object sender, RoutedEventArgs args) => CloseContext();

    internal void CloseContext()
    {
        ContextPanel.Visibility = Visibility.Collapsed;
        contextOrigin?.Focus();
        contextOrigin = null;
    }

    private void ExportMenuClick(object sender, RoutedEventArgs args)
    {
        if (ExportButton.ContextMenu is not { } menu)
            return;
        menu.PlacementTarget = ExportButton;
        menu.IsOpen = true;
    }

    private async void OnShortcut(object sender, KeyEventArgs args)
    {
        if (args.Key == Key.Escape && ContextPanel.Visibility == Visibility.Visible)
            CloseContext();
        else if (Keyboard.Modifiers == ModifierKeys.Control && args.Key == Key.O && !busy)
            BrowseClick(this, new RoutedEventArgs());
        else if (Keyboard.Modifiers == ModifierKeys.Control && args.Key == Key.Enter && !busy)
        {
            args.Handled = true;
            await GenerateAsync();
            return;
        }
        else if (Keyboard.Modifiers == (ModifierKeys.Control | ModifierKeys.Shift) && args.Key == Key.C && !busy)
            CopyBrief();
        else
            return;
        args.Handled = true;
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
        BusyIndicator.Visibility = Visibility.Visible;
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
            BusyIndicator.Visibility = Visibility.Collapsed;
            busy = false;
        }
    }
}
