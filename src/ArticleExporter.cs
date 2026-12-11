using System.Net;
using System.Text;

namespace BlogReader;

/// <summary>Saves a post as a standalone html file for the "규칙" (rules) feature.</summary>
public static class ArticleExporter
{
    /// <summary>Writes "블로그이름_yyyyMMdd_HHmmss.html" (the post's publication time; "_2", "_3"...
    /// is appended when that name is taken) into <paramref name="folder"/> and returns the path.</summary>
    public static string Save(string folder, string blogName, ParsedItem item)
    {
        Directory.CreateDirectory(folder);
        DateTime published = item.Published?.LocalDateTime ?? DateTime.Now;
        string baseName = $"{SafeFileName(blogName)}_{published:yyyyMMdd_HHmmss}";
        byte[] html = Encoding.UTF8.GetBytes(BuildHtml(blogName, item, published));

        for (int n = 1; ; n++)
        {
            string path = Path.Combine(folder, (n == 1 ? baseName : $"{baseName}_{n}") + ".html");
            try
            {
                using var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write);
                file.Write(html);
                return path;
            }
            catch (IOException) when (File.Exists(path) && n < 1000)
            {
                // name taken (another post of the same second): try the next suffix
            }
        }
    }

    private static string SafeFileName(string name)
    {
        var sb = new StringBuilder(name.Length);
        char[] invalid = Path.GetInvalidFileNameChars();
        foreach (char c in name) sb.Append(Array.IndexOf(invalid, c) >= 0 ? '_' : c);
        string result = sb.ToString().Trim().TrimEnd('.');
        if (result.Length > 80) result = result[..80].TrimEnd();
        return result.Length > 0 ? result : "blog";
    }

    internal static string BuildHtml(string blogName, ParsedItem item, DateTime published)
    {
        static string E(string s) => WebUtility.HtmlEncode(s);
        string content = item.Content;
        if (!content.Contains('<')) content = E(content).Replace("\n", "<br>");
        bool hasLink = Uri.TryCreate(item.Link, UriKind.Absolute, out var uri) && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps);

        var sb = new StringBuilder("<!DOCTYPE html>\n<html>\n<head>\n<meta charset=\"utf-8\">\n");
        // Feed content is untrusted and this file will be opened from disk: never run its scripts.
        sb.Append("<meta http-equiv=\"Content-Security-Policy\" content=\"script-src 'none'; object-src 'none'\">\n");
        sb.Append("<title>").Append(E(item.Title)).Append("</title>\n");
        if (hasLink) sb.Append("<base href=\"").Append(E(uri!.AbsoluteUri)).Append("\">\n"); // relative images/links keep working
        sb.Append("""
            <style>
            body { font-family: 'Segoe UI', 'Malgun Gothic', sans-serif; font-size: 15px; line-height: 1.65; margin: 24px auto; padding: 0 18px; max-width: 900px; color: #1b1b1b; overflow-wrap: break-word; }
            img, video, iframe, table { max-width: 100%; }
            img, video { height: auto; }
            pre { overflow: auto; background: #f4f4f4; padding: 10px; border-radius: 4px; }
            code { font-family: Consolas, 'D2Coding', monospace; }
            blockquote { border-left: 3px solid #ccc; margin-left: 0; padding-left: 14px; color: #555; }
            a { color: #0b57d0; }
            .meta { font-size: 13px; color: #666; border-bottom: 1px solid #e2e2e2; padding-bottom: 8px; margin-bottom: 16px; }
            </style>
            </head>
            <body>

            """);
        sb.Append("<h1>").Append(E(item.Title)).Append("</h1>\n<div class=\"meta\">").Append(E(blogName));
        if (item.Author.Length > 0) sb.Append(" · ").Append(E(item.Author));
        sb.Append(" · ").Append(published.ToString("yyyy-MM-dd HH:mm"));
        if (hasLink)
        {
            string link = E(uri!.AbsoluteUri);
            sb.Append("<br>원문: <a href=\"").Append(link).Append("\">").Append(link).Append("</a>");
        }
        sb.Append("</div>\n").Append(content).Append("\n</body>\n</html>\n");
        return sb.ToString();
    }
}
