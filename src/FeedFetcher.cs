using System.Net;
using System.Text;
using System.Text.RegularExpressions;

namespace BlogReader;

public sealed class FetchResult
{
    public bool NotModified;
    public ParsedFeed? Feed;
    public string? ETag;
    public string? LastModified;
}

/// <summary>A feed advertised by a web page; Title is the link's title attribute (may be empty).</summary>
public sealed record FeedLink(string Url, string Title)
{
    public override string ToString() => Title.Length > 0 ? $"{Url}   —   {Title}" : Url;
}

public static partial class FeedFetcher
{
    private static readonly HttpClient Http = CreateClient();

    private static HttpClient CreateClient()
    {
        var client = new HttpClient(new SocketsHttpHandler
        {
            AutomaticDecompression = DecompressionMethods.All,
            PooledConnectionLifetime = TimeSpan.FromMinutes(5),
        })
        {
            Timeout = TimeSpan.FromSeconds(30),
            MaxResponseContentBufferSize = 20 * 1024 * 1024,
        };
        client.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", "Mozilla/5.0 (Windows NT 10.0; Win64; x64) BlogReader/1.0");
        client.DefaultRequestHeaders.TryAddWithoutValidation("Accept",
            "application/rss+xml, application/atom+xml, application/xml;q=0.9, text/xml;q=0.9, */*;q=0.5");
        return client;
    }

    /// <summary>Conditional GET: with the ETag / Last-Modified of the previous fetch the server
    /// can answer 304 and nothing is downloaded or parsed.</summary>
    public static async Task<FetchResult> FetchAsync(string url, string? etag, string? lastModified, CancellationToken ct)
    {
        var (response, data) = await GetAsync(url, etag, lastModified, ct).ConfigureAwait(false);
        using (response)
        {
            if (response.StatusCode == HttpStatusCode.NotModified) return new FetchResult { NotModified = true };
            return new FetchResult
            {
                Feed = FeedParser.Parse(data!, response.Content.Headers.ContentType?.CharSet),
                ETag = response.Headers.TryGetValues("ETag", out var e) ? e.FirstOrDefault() : null,
                LastModified = response.Content.Headers.TryGetValues("Last-Modified", out var m) ? m.FirstOrDefault() : null,
            };
        }
    }

    /// <summary>For "subscribe": accepts a feed URL or a blog home page that advertises its feed
    /// with &lt;link rel="alternate"&gt;. Returns the actual feed URL and its parsed content.</summary>
    public static async Task<(string Url, FetchResult Result)> DiscoverAsync(string url, CancellationToken ct)
    {
        url = url.Trim();
        if (!url.Contains("://")) url = "https://" + url;
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
            throw new FormatException("http/https 주소가 아닙니다.");

        var (response, data) = await GetAsync(url, null, null, ct).ConfigureAwait(false);
        using (response)
        {
            string? charset = response.Content.Headers.ContentType?.CharSet;
            try
            {
                return (url, new FetchResult
                {
                    Feed = FeedParser.Parse(data!, charset),
                    ETag = response.Headers.TryGetValues("ETag", out var e) ? e.FirstOrDefault() : null,
                    LastModified = response.Content.Headers.TryGetValues("Last-Modified", out var m) ? m.FirstOrDefault() : null,
                });
            }
            catch (Exception ex) when (ex is System.Xml.XmlException or FormatException)
            {
                var links = ExtractFeedLinks(DecodeHtml(data!, charset), response.RequestMessage?.RequestUri ?? uri);
                if (links.Count == 0) throw new FormatException("이 주소에서 RSS/Atom 피드를 찾지 못했습니다.");
                return (links[0].Url, await FetchAsync(links[0].Url, null, null, ct).ConfigureAwait(false));
            }
        }
    }

    /// <summary>GETs a page (normally the blog home page) and returns every feed it advertises
    /// with &lt;link rel="alternate" type="application/rss+xml|atom+xml"&gt;, in document order.
    /// If the page itself is a feed, that URL is the single result.</summary>
    public static async Task<List<FeedLink>> FindFeedLinksAsync(string pageUrl, CancellationToken ct)
    {
        if (!Uri.TryCreate(pageUrl, UriKind.Absolute, out var uri) || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
            throw new FormatException("http/https 주소가 아닙니다.");

        var (response, data) = await GetAsync(uri.AbsoluteUri, null, null, ct).ConfigureAwait(false);
        using (response)
        {
            string? charset = response.Content.Headers.ContentType?.CharSet;
            Uri finalUri = response.RequestMessage?.RequestUri ?? uri;
            try
            {
                var feed = FeedParser.Parse(data!, charset);
                return new List<FeedLink> { new(finalUri.AbsoluteUri, feed.Title) };
            }
            catch (Exception ex) when (ex is System.Xml.XmlException or FormatException)
            {
                return ExtractFeedLinks(DecodeHtml(data!, charset), finalUri);
            }
        }
    }

    private static string DecodeHtml(byte[] data, string? charset)
    {
        Encoding enc = Encoding.UTF8;
        if (!string.IsNullOrEmpty(charset))
        {
            try { enc = Encoding.GetEncoding(charset.Trim('"')); } catch (ArgumentException) { }
        }
        return enc.GetString(data);
    }

    private static List<FeedLink> ExtractFeedLinks(string html, Uri baseUri)
    {
        var result = new List<FeedLink>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (Match tag in LinkTagRegex().Matches(html))
        {
            string t = tag.Value;
            if (!FeedTypeRegex().IsMatch(t)) continue;
            var href = HrefRegex().Match(t);
            if (!href.Success) continue;
            string target = WebUtility.HtmlDecode(href.Groups[1].Value.Length > 0 ? href.Groups[1].Value : href.Groups[2].Value).Trim();
            if (!Uri.TryCreate(baseUri, target, out var feedUri)) continue;
            if (feedUri.Scheme != Uri.UriSchemeHttp && feedUri.Scheme != Uri.UriSchemeHttps) continue;
            if (!seen.Add(feedUri.AbsoluteUri)) continue;
            var title = TitleAttrRegex().Match(t);
            string name = title.Success ? WebUtility.HtmlDecode(title.Groups[1].Value.Length > 0 ? title.Groups[1].Value : title.Groups[2].Value).Trim() : "";
            result.Add(new FeedLink(feedUri.AbsoluteUri, name));
        }
        return result;
    }

    private static async Task<(HttpResponseMessage Response, byte[]? Data)> GetAsync(
        string url, string? etag, string? lastModified, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        if (!string.IsNullOrEmpty(etag)) request.Headers.TryAddWithoutValidation("If-None-Match", etag);
        if (!string.IsNullOrEmpty(lastModified)) request.Headers.TryAddWithoutValidation("If-Modified-Since", lastModified);

        var response = await Http.SendAsync(request, ct).ConfigureAwait(false);
        try
        {
            if (response.StatusCode == HttpStatusCode.NotModified) return (response, null);
            if (!response.IsSuccessStatusCode)
                throw new HttpRequestException($"HTTP {(int)response.StatusCode} {response.ReasonPhrase}");
            return (response, await response.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false));
        }
        catch
        {
            response.Dispose();
            throw;
        }
    }

    [GeneratedRegex("<link\\b[^>]*>", RegexOptions.IgnoreCase)] private static partial Regex LinkTagRegex();
    [GeneratedRegex("type\\s*=\\s*[\"']?application/(rss|atom)\\+xml", RegexOptions.IgnoreCase)] private static partial Regex FeedTypeRegex();
    [GeneratedRegex("\\btitle\\s*=\\s*(?:\"([^\"]*)\"|'([^']*)')", RegexOptions.IgnoreCase)] private static partial Regex TitleAttrRegex();
    [GeneratedRegex("href\\s*=\\s*(?:\"([^\"]*)\"|'([^']*)')", RegexOptions.IgnoreCase)] private static partial Regex HrefRegex();
}
