using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;
using ContextSift.Core;

namespace ContextSift.Windows;

internal static class WindowsPdf
{
    public static async Task<PdfText> ReadAsync(byte[] data, CancellationToken cancellationToken)
    {
        var tool = Path.Combine(AppContext.BaseDirectory, "pdf");
        var java = Path.Combine(tool, "runtime", "bin", "java.exe");
        if (!File.Exists(java))
            throw new InvalidDataException("The PDF reader is missing. Reinstall ContextSift or rebuild the Windows package.");

        var input = Path.Combine(Path.GetTempPath(), $"contextsift-{Guid.NewGuid():N}.pdf");
        try
        {
            await File.WriteAllBytesAsync(input, data, cancellationToken);
            var launch = new ProcessStartInfo(java)
            {
                WorkingDirectory = tool, UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardOutput = true, RedirectStandardError = true, StandardOutputEncoding = Encoding.UTF8
            };
            foreach (var argument in new[] { "-Xmx384m", "-Dfile.encoding=UTF-8", "-cp",
                Path.Combine(tool, "lib", "*"), "ContextSiftPdf", input })
                launch.ArgumentList.Add(argument);
            using var process = Process.Start(launch) ?? throw new InvalidDataException("Could not start the PDF reader.");
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(75));
            var standardError = process.StandardError.ReadToEndAsync(timeout.Token);
            try
            {
                var json = await process.StandardOutput.ReadToEndAsync(timeout.Token);
                await process.WaitForExitAsync(timeout.Token);
                await standardError;
                return process.ExitCode switch
                {
                    0 => JsonSerializer.Deserialize<PdfText>(json) ?? throw new InvalidDataException("The PDF reader returned no data."),
                    2 => throw new InvalidDataException("The PDF is encrypted or has a password."),
                    3 => throw new InvalidDataException("The PDF exceeds 1,500 pages or 5 million extracted characters."),
                    _ => throw new InvalidDataException("The PDF could not be read. It may be damaged or use an unsupported font or format.")
                };
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                throw new InvalidDataException("PDF extraction took too long.");
            }
            finally
            {
                if (!process.HasExited)
                {
                    process.Kill(entireProcessTree: true);
                    await process.WaitForExitAsync();
                }
            }
        }
        finally
        {
            File.Delete(input);
        }
    }
}
