using System.IO;
using System.Windows;
using System.Windows.Controls;
using ContextSift.Core;

namespace ContextSift.Windows;

internal static class WindowsVerification
{
    public static async Task RunAsync(MainWindow window, string folder)
    {
        var nativeClipboard = true;
        var clipboard = "";
        try { Clipboard.SetText("ContextSift clipboard verification"); }
        catch (UnauthorizedAccessException)
        {
            nativeClipboard = false;
            window.ClipboardWrite = text => clipboard = text;
        }
        string ReadClipboard() => nativeClipboard ? Clipboard.GetText() : clipboard;

        foreach (var extension in new[] { "txt", "md", "docx", "pdf" })
        {
            await window.ImportFileAsync(Path.Combine(folder, $"policy.{extension}"));
            window.FocusBox.Text = "ventilation";
            await window.GenerateAsync();
            var brief = window.CurrentBrief;
            Require(brief is not null, extension + ": " + window.Status.Text);
            var excerpt = brief!.Excerpts.FirstOrDefault(item => item.Text.Contains("must not", StringComparison.Ordinal));
            Require(excerpt is not null && excerpt.Text.Contains("unless", StringComparison.Ordinal),
                extension + " missing exception: " + brief.Format());
            Require(extension != "pdf" || excerpt!.Block.Page == 2, "PDF page number was lost.");
            var excerptRow = window.Excerpts.Children.OfType<WrapPanel>().First();
            ((Button)excerptRow.Children[0]).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Require(window.ContextPanel.IsExpanded && window.ContextText.Text.Contains(excerpt!.Text),
                "Reference button did not show context.");
            ((Button)excerptRow.Children[1]).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Require(ReadClipboard().Contains(excerpt!.Block.Reference, StringComparison.Ordinal),
                "Excerpt copy did not include its reference.");
        }
        await window.ImportFileAsync(Path.Combine(folder, "scanned.pdf"));
        Require(window.Status.Text.Contains("no extractable text", StringComparison.OrdinalIgnoreCase), "No scanned-PDF feedback.");

        const string paste = "# Shop policy\n\n## Installation\nThe ventilation system must not run unless the filter is installed.";
        if (nativeClipboard)
        {
            Clipboard.SetText(paste);
            window.PasteBox.Paste();
        }
        else
            window.PasteBox.Text = paste;
        await window.GenerateAsync();
        var pasted = window.CurrentBrief ?? throw new InvalidOperationException("Paste did not produce a brief.");
        window.CopyBrief();
        Require(ReadClipboard().ReplaceLineEndings("\n").TrimEnd() == pasted.Format().TrimEnd(), "Brief clipboard mismatch.");
        window.ExportTo(Path.Combine(folder, "export.txt"), false);
        window.ExportTo(Path.Combine(folder, "export.md"), true);
        Require(File.ReadAllText(Path.Combine(folder, "export.txt")) == pasted.Format(), "Plain text export mismatch.");
        Require(File.ReadAllText(Path.Combine(folder, "export.md")).StartsWith("# Shop policy\n"), "Markdown export mismatch.");

        await window.ImportFileAsync(Path.Combine(folder, "long.txt"));
        window.FocusBox.Text = "terminal deadline";
        await window.GenerateAsync();
        Require(window.CurrentBrief?.Excerpts.Any(item => item.Text.Contains("2040-08-19")) == true,
            "Long document did not find the end-of-file passage.");
        window.FocusBox.Text = "zzabsentword";
        await window.GenerateAsync();
        Require(window.CurrentBrief?.Messages.Any(message => message.Contains("No matches")) == true,
            "No missing-focus feedback.");

        File.WriteAllText(Path.Combine(folder, "windows-ui-result.txt"),
            "PASS: WPF TXT/Markdown/DOCX/PDF imports, page 2, scanned-PDF feedback, source button, excerpt copy, paste, brief copy, both exports, long-document focus, missing focus.\n" +
            (nativeClipboard ? "Native Windows clipboard passed." : "The sandbox denied native clipboard access. Paste input and copy payloads passed with an in-process clipboard."));
    }

    private static void Require(bool result, string message)
    {
        if (!result)
            throw new InvalidOperationException(message);
    }
}
