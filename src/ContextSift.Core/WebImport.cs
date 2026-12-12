using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;
using HtmlAgilityPack;

namespace ContextSift.Core;

public sealed class WebImport : IDisposable
{
    private static readonly TimeSpan Deadline = TimeSpan.FromSeconds(20);
    private const int MaxBytes = 4 * 1024 * 1024;
    private const int MaxRedirects = 4;
    private readonly HttpClient client;

    public WebImport() : this(new SocketsHttpHandler
    {
        AllowAutoRedirect = false,
        UseProxy = false,
        UseCookies = false,
        AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate | DecompressionMethods.Brotli,
        MaxResponseHeadersLength = 32,
        ConnectTimeout = TimeSpan.FromSeconds(7),
        ConnectCallback = ConnectPublicAsync
    })
    {
    }

    internal WebImport(HttpMessageHandler handler)
    {
        client = new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
    }

    public async Task<SourceDocument> FetchAsync(string input, CancellationToken cancellationToken = default)
    {
        if (!Uri.TryCreate(input.Trim(), UriKind.Absolute, out var url))
            throw new InvalidDataException("Enter a full public HTTP or HTTPS URL.");
        using var timer = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timer.CancelAfter(Deadline);
        try
        {
            for (var redirect = 0; redirect <= MaxRedirects; redirect++)
            {
                ValidateUrl(url);
                using var request = new HttpRequestMessage(HttpMethod.Get, url)
                {
                    Version = HttpVersion.Version11,
                    VersionPolicy = HttpVersionPolicy.RequestVersionExact
                };
                request.Headers.UserAgent.ParseAdd("ContextSift/1.0");
                request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/html"));
                using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timer.Token);
                var status = (int)response.StatusCode;
                if (status is 301 or 302 or 303 or 307 or 308)
                {
                    if (redirect == MaxRedirects)
                        throw new InvalidDataException("The website sent too many redirects.");
                    if (response.Headers.Location is not { } location || !Uri.TryCreate(url, location, out var target))
                        throw new InvalidDataException("The website sent an invalid redirect.");
                    if (url.Scheme == "https" && target.Scheme == "http")
                        throw new InvalidDataException("The website redirected from HTTPS to HTTP.");
                    url = target;
                    continue;
                }
                if (status is 401 or 402 or 403 or 407 or 451)
                    throw new InvalidDataException("The website requires sign-in, payment, or permission to read this page.");
                if (!response.IsSuccessStatusCode)
                    throw new InvalidDataException($"The website returned HTTP {status}.");
                var type = response.Content.Headers.ContentType;
                if (type?.MediaType is { } mediaType && mediaType is not ("text/html" or "application/xhtml+xml"))
                    throw new InvalidDataException("The URL did not return an HTML page.");
                if (response.Content.Headers.ContentLength > MaxBytes)
                    throw new InvalidDataException("The page exceeds the 4 MB download limit.");
                await using var stream = await response.Content.ReadAsStreamAsync(timer.Token);
                var bytes = await DocumentImport.ReadBoundedAsync(stream, MaxBytes, "The page exceeds the 4 MB download limit.", timer.Token);
                var html = Decode(bytes, type?.CharSet);
                return Extract(html, new UriBuilder(url) { Fragment = "" }.Uri.AbsoluteUri);
            }
            throw new InvalidDataException("The website sent too many redirects.");
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new InvalidDataException("The website request timed out after 20 seconds.");
        }
        catch (HttpRequestException error) when (error.InnerException is InvalidDataException detail)
        {
            throw new InvalidDataException(detail.Message, error);
        }
        catch (HttpRequestException error)
        {
            throw new InvalidDataException("Could not reach the website. Check the connection and address.", error);
        }
    }

    private static string Decode(byte[] bytes, string? charset)
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        charset ??= Regex.Match(Encoding.Latin1.GetString(bytes.AsSpan(0, Math.Min(bytes.Length, 4096))),
            @"<meta\b[^>]*charset\s*=\s*[""']?\s*([-\w]+)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant).Groups[1].Value;
        Encoding encoding;
        try
        {
            encoding = string.IsNullOrWhiteSpace(charset) ? Encoding.UTF8 : Encoding.GetEncoding(charset.Trim('"', '\''));
        }
        catch (ArgumentException)
        {
            encoding = Encoding.UTF8;
        }
        using var reader = new StreamReader(new MemoryStream(bytes), encoding, detectEncodingFromByteOrderMarks: true);
        return reader.ReadToEnd();
    }

    private static void ValidateUrl(Uri url)
    {
        if (url.Scheme is not ("http" or "https") || url.UserInfo.Length != 0 || url.Host.Length == 0)
            throw new InvalidDataException("Enter a public HTTP or HTTPS URL without credentials.");
        var host = url.IdnHost.TrimEnd('.').Trim('[', ']');
        if (IPAddress.TryParse(host, out var address))
        {
            if (!IsPublic(address))
                throw new InvalidDataException("Private, loopback, and reserved web addresses are blocked.");
        }
        else if (!host.Contains('.') || host.EndsWith(".localhost", StringComparison.OrdinalIgnoreCase) ||
                 host.EndsWith(".local", StringComparison.OrdinalIgnoreCase) ||
                 host.EndsWith(".internal", StringComparison.OrdinalIgnoreCase) ||
                 host.EndsWith(".home.arpa", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Local web addresses are blocked.");
    }

    private static async ValueTask<Stream> ConnectPublicAsync(SocketsHttpConnectionContext context, CancellationToken token)
    {
        var endpoint = context.DnsEndPoint;
        var host = endpoint.Host.TrimEnd('.').Trim('[', ']');
        var addresses = IPAddress.TryParse(host, out var literal) ? [literal] : await Dns.GetHostAddressesAsync(host, token);
        if (addresses.Length == 0 || addresses.Any(address => !IsPublic(address)))
            throw new InvalidDataException("This hostname resolves to a private or reserved address and was blocked.");
        SocketException? failure = null;
        foreach (var address in addresses)
        {
            token.ThrowIfCancellationRequested();
            var socket = new Socket(address.AddressFamily, SocketType.Stream, ProtocolType.Tcp);
            try
            {
                await socket.ConnectAsync(new IPEndPoint(address, endpoint.Port), token);
                return new NetworkStream(socket, ownsSocket: true);
            }
            catch (SocketException error)
            {
                socket.Dispose();
                failure = error;
            }
            catch
            {
                socket.Dispose();
                throw;
            }
        }
        throw failure ?? new SocketException((int)SocketError.HostUnreachable);
    }

    internal static bool IsPublic(IPAddress input)
    {
        var address = input.IsIPv4MappedToIPv6 ? input.MapToIPv4() : input;
        var bytes = address.GetAddressBytes();
        if (bytes.Length == 4)
        {
            var (a, b, c) = (bytes[0], bytes[1], bytes[2]);
            return a is > 0 and < 224 and not (10 or 127) &&
                !(a == 100 && b is >= 64 and <= 127) &&
                !(a == 169 && b == 254) && !(a == 172 && b is >= 16 and <= 31) &&
                !(a == 192 && (b == 168 || b == 0 && c is 0 or 2 || b == 88 && c == 99)) &&
                !(a == 198 && (b is 18 or 19 || b == 51 && c == 100)) &&
                !(a == 203 && b == 0 && c == 113);
        }
        return (bytes[0] & 0xe0) == 0x20 &&
            !(bytes[0] == 0x20 && bytes[1] == 0x02) &&
            !(bytes[0] == 0x20 && bytes[1] == 0x01 &&
              ((bytes[2] & 0xfe) == 0 || bytes[2] == 0x0d && bytes[3] == 0xb8)) &&
            !(bytes[0] == 0x3f && (bytes[1] & 0xf0) == 0xf0);
    }

    private static readonly Regex Clutter = new(
        @"(?:^|[\s_-])(?:ad|ads|advertisement|advertising|nav|navigation|sidebar|cookie|consent|promo|related|social|share|menu|newsletter|breadcrumb|boilerplate)(?:$|[\s_-])",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex SignIn = new(@"^(?:log\s*in|sign\s*in|sign on|access denied|please authenticate)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    public static SourceDocument Extract(string html, string url)
    {
        var document = new HtmlDocument { OptionMaxNestedChildNodes = 200 };
        document.LoadHtml(html);
        var root = document.DocumentNode;
        var title = Clean(root.SelectSingleNode("//title")?.InnerText ?? "");
        var loginForm = root.SelectSingleNode("//input[translate(@type,'PASSWORD','password')='password']") is not null;
        var removable = root.Descendants().Where(node =>
            node.Name is "script" or "style" or "nav" or "footer" or "aside" or "noscript" or "svg" or
                "iframe" or "template" or "form" or "dialog" ||
            node.Attributes["hidden"] is not null ||
            node.GetAttributeValue("aria-hidden", "") == "true" ||
            node.GetAttributeValue("role", "") is "navigation" or "banner" or "contentinfo" ||
            (node.Name is "div" or "section" or "header" or "ul" &&
             Clutter.IsMatch(node.GetAttributeValue("class", "") + " " + node.Id))).ToArray();
        foreach (var node in removable)
            node.Remove();

        var signInHeading = root.Descendants("h1").Any(node => SignIn.IsMatch(Clean(node.InnerText)));
        var candidates = root.SelectNodes("//main|//article|//*[@role='main']");
        var main = candidates?.OrderByDescending(node => node.Descendants("p").Sum(p => Clean(p.InnerText).Length))
            .ThenByDescending(node => node.Name == "article").FirstOrDefault()
            ?? root.SelectSingleNode("//body") ?? root;
        var h1 = Clean(main.Descendants("h1").FirstOrDefault()?.InnerText ?? "");
        var source = new SourceBuilder(h1.Length > 0 ? h1 : title.Length > 0 ? title : new Uri(url).Host);
        Visit(main, source);
        var result = source.Build(url);
        if ((loginForm || SignIn.IsMatch(title) || signInHeading) &&
            (result.WordCount < 150 || signInHeading && SignIn.IsMatch(title)))
            throw new InvalidDataException("This page appears to require sign-in to read.");
        if (result.Blocks.All(block => block.Kind == BlockKind.Heading))
            throw new InvalidDataException("The page has no readable article text. It may require JavaScript or sign-in.");
        return DocumentImport.RequireText(result);
    }

    private static void Visit(HtmlNode parent, SourceBuilder source)
    {
        var loose = new StringBuilder();
        void Flush()
        {
            source.Add(Clean(loose.ToString()));
            loose.Clear();
        }
        foreach (var node in parent.ChildNodes)
        {
            var kind = node.Name switch
            {
                "h1" or "h2" or "h3" or "h4" or "h5" or "h6" => BlockKind.Heading,
                "li" or "dt" or "dd" => BlockKind.ListItem,
                "tr" => BlockKind.TableRow,
                "p" or "pre" or "figcaption" => BlockKind.Paragraph,
                _ => (BlockKind?)null
            };
            if (kind is not null)
            {
                Flush();
                if (node.Name == "tr")
                    source.Add(string.Join(" | ", node.ChildNodes.Where(cell => cell.Name is "td" or "th")
                        .Select(cell => Clean(ReadableText(cell)))), kind.Value);
                else
                {
                    source.Add(Clean(ReadableText(node)), kind.Value, isTitle: node.Name == "h1");
                    if (node.Name == "li")
                        foreach (var list in node.ChildNodes.Where(child => child.Name is "ul" or "ol"))
                            Visit(list, source);
                }
            }
            else if (node.Name is "div" or "section" or "article" or "main" or "blockquote" or "ul" or "ol" or
                     "table" or "thead" or "tbody" or "tfoot" or "header" or "figure" or "dl")
            {
                Flush();
                Visit(node, source);
            }
            else if (node.Name == "br")
                loose.Append(' ');
            else if (node.NodeType is HtmlNodeType.Text || node.Name is "a" or "strong" or "em" or "span" or "b" or "i" or "code")
                loose.Append(ReadableText(node));
        }
        Flush();
    }

    private static string ReadableText(HtmlNode node) => node.NodeType switch
    {
        HtmlNodeType.Text => ((HtmlTextNode)node).Text,
        HtmlNodeType.Comment => "",
        _ when node.Name is "br" or "ul" or "ol" => " ",
        _ => string.Concat(node.ChildNodes.Select(ReadableText))
    };

    private static string Clean(string value) => TextRules.Space.Replace(WebUtility.HtmlDecode(value), " ").Trim();
    public void Dispose() => client.Dispose();
}
