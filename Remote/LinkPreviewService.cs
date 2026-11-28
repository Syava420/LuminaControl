using System;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace LuminaControl.Remote;

public sealed record DropLinkPreviewDto(
    string Title,
    string? Description,
    string? ImageUrl,
    string? SiteName
);

internal static partial class LinkPreviewService
{
    private const int MaxHtmlBytes = 256 * 1024;
    private static readonly SocketsHttpHandler Handler = new()
    {
        AllowAutoRedirect = false,
        AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate,
        ConnectTimeout = TimeSpan.FromSeconds(2),
        ConnectCallback = ConnectPublicOnlyAsync
    };

    private static readonly HttpClient Client = new(Handler)
    {
        Timeout = TimeSpan.FromSeconds(3.5)
    };

    static LinkPreviewService()
    {
        Client.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 LuminaControl-Drop/1.0");
    }

    public static async Task<DropLinkPreviewDto?> TryFetchAsync(string rawUrl, CancellationToken ct = default)
    {
        if (!Uri.TryCreate(rawUrl, UriKind.Absolute, out Uri? current))
            return null;

        try
        {
            for (int hops = 0; hops < 3; hops++)
            {
                if (!IsAllowedSchemeAndHost(current))
                    return null;

                using var req = new HttpRequestMessage(HttpMethod.Get, current);
                req.Headers.Accept.ParseAdd("text/html,application/xhtml+xml;q=0.9,*/*;q=0.1");

                using HttpResponseMessage res = await Client.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
                int status = (int)res.StatusCode;
                if (status is 301 or 302 or 303 or 307 or 308 && res.Headers.Location != null)
                {
                    Uri next = res.Headers.Location.IsAbsoluteUri
                        ? res.Headers.Location
                        : new Uri(current, res.Headers.Location);
                    current = next;
                    continue;
                }

                if (!res.IsSuccessStatusCode)
                    return null;

                string? mediaType = res.Content.Headers.ContentType?.MediaType;
                if (string.IsNullOrEmpty(mediaType) ||
                    (!mediaType.Contains("html", StringComparison.OrdinalIgnoreCase) &&
                     !mediaType.Contains("xml", StringComparison.OrdinalIgnoreCase)))
                {
                    return null;
                }

                string html = await ReadBoundedTextAsync(res.Content, ct).ConfigureAwait(false);
                return ParsePreview(html, current);
            }
        }
        catch { }

        return null;
    }

    private static async ValueTask<Stream> ConnectPublicOnlyAsync(SocketsHttpConnectionContext context, CancellationToken ct)
    {
        string host = context.DnsEndPoint.Host;
        IPAddress[] addresses = IPAddress.TryParse(host, out IPAddress? literal)
            ? [literal]
            : await Dns.GetHostAddressesAsync(host, ct).ConfigureAwait(false);

        foreach (IPAddress ip in addresses)
        {
            if (!IsPublicIpAddress(ip))
                throw new HttpRequestException("Blocked non-public address for link preview");
        }

        if (addresses.Length == 0)
            throw new HttpRequestException("No IP addresses resolved");

        var socket = new Socket(SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
        try
        {
            await socket.ConnectAsync(addresses, context.DnsEndPoint.Port, ct).ConfigureAwait(false);
            return new NetworkStream(socket, ownsSocket: true);
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }

    private static bool IsAllowedSchemeAndHost(Uri uri)
    {
        if (!string.Equals(uri.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
            return false;

        if (!string.IsNullOrEmpty(uri.UserInfo) || string.IsNullOrWhiteSpace(uri.Host))
            return false;

        string host = uri.Host.ToLowerInvariant();
        if (host is "localhost" or "localhost.localdomain" ||
            host.EndsWith(".local", StringComparison.Ordinal) ||
            host.EndsWith(".internal", StringComparison.Ordinal))
            return false;

        return !IPAddress.TryParse(host, out IPAddress? ip) || IsPublicIpAddress(ip);
    }

    private static bool IsPublicIpAddress(IPAddress ip)
    {
        if (ip.IsIPv4MappedToIPv6) ip = ip.MapToIPv4();
        if (IPAddress.IsLoopback(ip)) return false;

        if (ip.AddressFamily == AddressFamily.InterNetwork)
        {
            byte[] b = ip.GetAddressBytes();
            if (b[0] == 0 || b[0] == 10 || b[0] == 127) return false;
            if (b[0] == 169 && b[1] == 254) return false;
            if (b[0] == 172 && b[1] >= 16 && b[1] <= 31) return false;
            if (b[0] == 192 && b[1] == 168) return false;
            if (b[0] == 100 && b[1] >= 64 && b[1] <= 127) return false;
            if (b[0] >= 224) return false;
            return true;
        }

        if (ip.AddressFamily == AddressFamily.InterNetworkV6)
        {
            if (ip.Equals(IPAddress.IPv6None) || ip.Equals(IPAddress.IPv6Any)) return false;
            if (ip.IsIPv6LinkLocal || ip.IsIPv6Multicast || ip.IsIPv6SiteLocal) return false;
            byte[] b = ip.GetAddressBytes();
            if ((b[0] & 0xFE) == 0xFC) return false; // fc00::/7 ULA
            return true;
        }

        return false;
    }

    private static async Task<string> ReadBoundedTextAsync(HttpContent content, CancellationToken ct)
    {
        await using Stream stream = await content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        using var ms = new MemoryStream(16384);
        byte[] buf = new byte[8192];
        int remaining = MaxHtmlBytes;
        while (remaining > 0)
        {
            int read = await stream.ReadAsync(buf.AsMemory(0, Math.Min(buf.Length, remaining)), ct).ConfigureAwait(false);
            if (read <= 0) break;
            ms.Write(buf, 0, read);
            remaining -= read;
        }
        return Encoding.UTF8.GetString(ms.ToArray());
    }

    private static DropLinkPreviewDto? ParsePreview(string html, Uri baseUri)
    {
        if (string.IsNullOrWhiteSpace(html)) return null;

        string? title = FindMeta(html, "og:title") ?? FindMeta(html, "twitter:title") ?? FindHtmlTitle(html);
        if (string.IsNullOrWhiteSpace(title)) return null;

        string? desc = FindMeta(html, "og:description") ?? FindMeta(html, "description");
        string? site = FindMeta(html, "og:site_name") ?? baseUri.Host;
        string? rawImg = FindMeta(html, "og:image") ?? FindMeta(html, "twitter:image");
        string? imgUrl = ResolveImageUrl(rawImg, baseUri);

        return new DropLinkPreviewDto(
            Truncate(title, 140)!,
            Truncate(desc, 220),
            imgUrl,
            Truncate(site, 48)
        );
    }

    private static string? FindMeta(string html, string key)
    {
        foreach (Match m in MetaTagRegex().Matches(html))
        {
            string tag = m.Value;
            if (!AttrMatches(tag, key)) continue;
            Match contentMatch = ContentAttrRegex().Match(tag);
            if (!contentMatch.Success) continue;
            string decoded = WebUtility.HtmlDecode(contentMatch.Groups[1].Value).Trim();
            if (!string.IsNullOrWhiteSpace(decoded)) return decoded;
        }
        return null;
    }

    private static bool AttrMatches(string tag, string key)
    {
        foreach (Match m in NameOrPropAttrRegex().Matches(tag))
        {
            if (string.Equals(m.Groups[1].Value.Trim(), key, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    private static string? FindHtmlTitle(string html)
    {
        Match m = TitleRegex().Match(html);
        if (!m.Success) return null;
        string val = WebUtility.HtmlDecode(Regex.Replace(m.Groups[1].Value, @"\s+", " ")).Trim();
        return string.IsNullOrWhiteSpace(val) ? null : val;
    }

    private static string? ResolveImageUrl(string? raw, Uri baseUri)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        if (!Uri.TryCreate(baseUri, raw.Trim(), out Uri? resolved)) return null;
        return IsAllowedSchemeAndHost(resolved) ? resolved.AbsoluteUri : null;
    }

    private static string? Truncate(string? value, int maxLen)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        string clean = Regex.Replace(value, @"\s+", " ").Trim();
        return clean.Length <= maxLen ? clean : clean[..(maxLen - 1)] + "…";
    }

    [GeneratedRegex(@"<meta\b[^>]{1,600}>", RegexOptions.IgnoreCase)]
    private static partial Regex MetaTagRegex();

    [GeneratedRegex(@"(?:property|name)=[""']([^""']+)[""']", RegexOptions.IgnoreCase)]
    private static partial Regex NameOrPropAttrRegex();

    [GeneratedRegex(@"content=[""']([^""']*)[""']", RegexOptions.IgnoreCase)]
    private static partial Regex ContentAttrRegex();

    [GeneratedRegex(@"<title[^>]*>([\s\S]{1,300}?)</title>", RegexOptions.IgnoreCase)]
    private static partial Regex TitleRegex();
}
