using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace BlogReader;

/// <summary>Tolerant RSS 0.9x/1.0/2.0 and Atom parser.</summary>
public static partial class FeedParser
{
    private static readonly XmlReaderSettings Settings = new()
    {
        DtdProcessing = DtdProcessing.Ignore,
        XmlResolver = null,
        CheckCharacters = false,
    };

    public static ParsedFeed Parse(byte[] data, string? charsetHint)
    {
        XDocument doc;
        try
        {
            using var ms = new MemoryStream(data);
            using var xr = XmlReader.Create(ms, Settings);
            doc = XDocument.Load(xr);
        }
        catch (XmlException)
        {
            // Second chance for sloppy feeds: bare '&', HTML entities, control characters.
            string text = Sanitize(Decode(data, charsetHint));
            using var xr = XmlReader.Create(new StringReader(text), Settings);
            doc = XDocument.Load(xr);
        }

        var root = doc.Root ?? throw new FormatException("빈 문서입니다.");
        return root.Name.LocalName switch
        {
            "feed" => ParseAtom(root),
            "rss" or "RDF" => ParseRss(root),
            _ => throw new FormatException("RSS/Atom 피드가 아닙니다."),
        };
    }

    // ---- RSS / RDF ----

    private static ParsedFeed ParseRss(XElement root)
    {
        var feed = new ParsedFeed();
        var channel = root.Descendants().FirstOrDefault(e => e.Name.LocalName == "channel");
        if (channel != null)
        {
            feed.Title = Clean(Val(channel, "title"));
            feed.Link = LinkOf(channel);
        }

        foreach (var item in root.Descendants().Where(e => e.Name.LocalName == "item"))
        {
            var it = new ParsedItem
            {
                Title = Clean(Val(item, "title")),
                Link = LinkOf(item),
                Author = Clean(Val(item, "creator") ?? Val(item, "author")),
                Category = Clean(string.Join(", ", Els(item, "category").Select(c => c.Value.Trim()).Where(c => c.Length > 0).Distinct())),
                Published = ParseDate(Val(item, "pubDate") ?? Val(item, "date") ?? Val(item, "published") ?? Val(item, "updated")),
                Content = Val(item, "encoded") ?? Val(item, "description") ?? Val(item, "content") ?? "",
            };
            string guid = Val(item, "guid")?.Trim() ?? "";
            if (it.Link.Length == 0 && guid.StartsWith("http", StringComparison.OrdinalIgnoreCase)) it.Link = guid;
            it.Guid = MakeGuid(guid, it);
            feed.Items.Add(it);
        }
        return feed;
    }

    private static string LinkOf(XElement parent)
    {
        foreach (var l in Els(parent, "link"))
        {
            string v = l.Value.Trim();
            if (v.Length == 0) v = l.Attribute("href")?.Value.Trim() ?? "";
            if (v.Length > 0) return v;
        }
        return "";
    }

    // ---- Atom ----

    private static ParsedFeed ParseAtom(XElement root)
    {
        var feed = new ParsedFeed { Title = Clean(Val(root, "title")), Link = AtomLink(root) };
        string feedAuthor = Clean(El(root, "author") is { } fa ? Val(fa, "name") : null);

        foreach (var entry in Els(root, "entry"))
        {
            var it = new ParsedItem
            {
                Title = Clean(Val(entry, "title")),
                Link = AtomLink(entry),
                Author = El(entry, "author") is { } a ? Clean(Val(a, "name")) : feedAuthor,
                Category = Clean(string.Join(", ", Els(entry, "category")
                    .Select(c => (c.Attribute("label") ?? c.Attribute("term"))?.Value.Trim() ?? "").Where(c => c.Length > 0).Distinct())),
                Published = ParseDate(Val(entry, "published") ?? Val(entry, "updated")),
                Content = AtomText(El(entry, "content") ?? El(entry, "summary")),
            };
            it.Guid = MakeGuid(Val(entry, "id")?.Trim() ?? "", it);
            feed.Items.Add(it);
        }
        return feed;
    }

    private static string AtomLink(XElement parent)
    {
        var links = Els(parent, "link").ToList();
        var best = links.FirstOrDefault(l => (l.Attribute("rel")?.Value ?? "alternate") == "alternate") ?? links.FirstOrDefault();
        return best?.Attribute("href")?.Value.Trim() ?? "";
    }

    private static string AtomText(XElement? e)
    {
        if (e == null) return "";
        return e.Attribute("type")?.Value == "xhtml"
            ? string.Concat(e.Nodes().Select(n => n.ToString(SaveOptions.DisableFormatting)))
            : e.Value;
    }

    // ---- helpers ----

    /// <summary>Children with the given local name; ones in the parent's own namespace first
    /// (so &lt;title&gt; wins over &lt;media:title&gt;).</summary>
    private static IEnumerable<XElement> Els(XElement parent, string local) =>
        parent.Elements().Where(e => e.Name.LocalName == local)
            .OrderBy(e => e.Name.Namespace == parent.Name.Namespace ? 0 : 1);

    private static XElement? El(XElement parent, string local) => Els(parent, local).FirstOrDefault();

    private static string? Val(XElement parent, string local) => El(parent, local)?.Value;

    private static string MakeGuid(string guid, ParsedItem it)
    {
        if (guid.Length > 0) return guid;
        if (it.Link.Length > 0) return it.Link;
        byte[] hash = SHA1.HashData(Encoding.UTF8.GetBytes(it.Title + "\n" + it.Published?.ToUnixTimeSeconds() + "\n" + it.Content));
        return "sha1:" + Convert.ToHexString(hash);
    }

    /// <summary>Plain single-line text: tags stripped, entities decoded, whitespace collapsed.</summary>
    private static string Clean(string? s)
    {
        if (string.IsNullOrWhiteSpace(s)) return "";
        s = WebUtility.HtmlDecode(TagRegex().Replace(s, ""));
        return WhitespaceRegex().Replace(s, " ").Trim();
    }

    private static readonly (string Name, string Offset)[] TimeZones =
    {
        ("UTC", "+0000"), ("GMT", "+0000"), ("UT", "+0000"), ("Z", "+0000"),
        ("EST", "-0500"), ("EDT", "-0400"), ("CST", "-0600"), ("CDT", "-0500"),
        ("MST", "-0700"), ("MDT", "-0600"), ("PST", "-0800"), ("PDT", "-0700"),
        ("KST", "+0900"), ("JST", "+0900"),
    };

    private static readonly string[] DateFormats =
    {
        "ddd, d MMM yyyy H:m:s zzz", "ddd, d MMM yyyy H:m zzz", "d MMM yyyy H:m:s zzz", "d MMM yyyy H:m zzz",
        "ddd, d MMM yyyy H:m:s", "d MMM yyyy H:m:s",
    };

    public static DateTimeOffset? ParseDate(string? s)
    {
        if (string.IsNullOrWhiteSpace(s)) return null;
        s = WhitespaceRegex().Replace(s, " ").Trim();
        foreach (var (name, offset) in TimeZones)
        {
            if (s.EndsWith(" " + name, StringComparison.OrdinalIgnoreCase))
            {
                s = s[..^name.Length] + offset;
                break;
            }
        }
        const DateTimeStyles styles = DateTimeStyles.AssumeUniversal | DateTimeStyles.AllowWhiteSpaces;
        if (DateTimeOffset.TryParse(s, CultureInfo.InvariantCulture, styles, out var d)) return d;
        if (DateTimeOffset.TryParseExact(s, DateFormats, CultureInfo.InvariantCulture, styles, out d)) return d;
        int comma = s.IndexOf(','); // unknown/misspelled weekday name
        if (comma >= 0 && DateTimeOffset.TryParse(s[(comma + 1)..], CultureInfo.InvariantCulture, styles, out d)) return d;
        return null;
    }

    private static string Decode(byte[] data, string? charsetHint)
    {
        string head = Encoding.ASCII.GetString(data, 0, Math.Min(data.Length, 200));
        string? name = EncodingDeclRegex().Match(head) is { Success: true } m ? m.Groups[1].Value : charsetHint;
        Encoding enc = Encoding.UTF8;
        if (!string.IsNullOrEmpty(name))
        {
            try { enc = Encoding.GetEncoding(name); } catch (ArgumentException) { }
        }
        string text = enc.GetString(data);
        return text.Length > 0 && text[0] == '﻿' ? text[1..] : text;
    }

    private static string Sanitize(string text)
    {
        text = ControlCharRegex().Replace(text, "");
        text = NamedEntityRegex().Replace(text, m =>
        {
            string name = m.Groups[1].Value;
            if (name is "amp" or "lt" or "gt" or "quot" or "apos") return m.Value;
            string decoded = WebUtility.HtmlDecode(m.Value);
            return decoded != m.Value ? decoded : "&amp;" + name + ";";
        });
        return BareAmpRegex().Replace(text, "&amp;");
    }

    [GeneratedRegex("<[^>]+>")] private static partial Regex TagRegex();
    [GeneratedRegex(@"\s+")] private static partial Regex WhitespaceRegex();
    [GeneratedRegex("""encoding\s*=\s*["']([\w.-]+)["']""")] private static partial Regex EncodingDeclRegex();
    [GeneratedRegex(@"[\x00-\x08\x0B\x0C\x0E-\x1F]")] private static partial Regex ControlCharRegex();
    [GeneratedRegex("&([a-zA-Z][a-zA-Z0-9]*);")] private static partial Regex NamedEntityRegex();
    [GeneratedRegex("&(?!(?:[a-zA-Z][a-zA-Z0-9]*|#[0-9]+|#x[0-9a-fA-F]+);)")] private static partial Regex BareAmpRegex();
}
