using System.Diagnostics;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;

namespace BlogReader;

/// <summary>Looks up programs by their Start menu shortcut.</summary>
public static class StartMenu
{
    /// <summary>Returns the first "name*.lnk" in the user's or the common Start menu, or null.</summary>
    public static string? FindShortcut(string name)
    {
        foreach (var special in new[] { Environment.SpecialFolder.Programs, Environment.SpecialFolder.CommonPrograms })
        {
            try
            {
                string dir = Environment.GetFolderPath(special);
                if (dir.Length == 0 || !Directory.Exists(dir)) continue;
                var options = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, MatchCasing = MatchCasing.CaseInsensitive };
                if (Directory.EnumerateFiles(dir, name + "*.lnk", options).FirstOrDefault() is { } path) return path;
            }
            catch
            {
                // An unreadable Start menu folder counts as "not installed".
            }
        }
        return null;
    }
}

/// <summary>"uNote로 열기": writes a post to a temporary Markdown file and hands its path to uNote.</summary>
public static partial class NoteExporter
{
    public const string ProgramName = "uNote";

    private static string TempDir => Path.Combine(Path.GetTempPath(), "BlogReader", "uNote");

    public static bool IsAvailable => StartMenu.FindShortcut(ProgramName) != null;

    /// <summary>Saves the post and starts uNote with the file path. Returns the path.</summary>
    public static string Open(Article article, string content)
    {
        string shortcut = StartMenu.FindShortcut(ProgramName) ?? throw new InvalidOperationException("시작 메뉴에서 uNote를 찾지 못했습니다.");
        string path = Save(article, content);
        // Starting the shortcut itself passes the argument on to whatever it points at.
        using var _ = Process.Start(new ProcessStartInfo(shortcut) { UseShellExecute = true, Arguments = $"\"{path}\"" });
        return path;
    }

    /// <summary>Writes "제목_글ID.md" into the temporary folder (replacing an earlier copy of the same post).</summary>
    public static string Save(Article article, string content)
    {
        Directory.CreateDirectory(TempDir);
        CleanupOld();
        string path = Path.Combine(TempDir, $"{SafeFileName(article.Title)}_{article.Id}.md");
        File.WriteAllText(path, BuildMarkdown(article, content), new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
        return path;
    }

    /// <summary>Temporary copies older than a day are removed the next time the feature is used.</summary>
    private static void CleanupOld()
    {
        try
        {
            foreach (string file in Directory.EnumerateFiles(TempDir, "*.md"))
            {
                try { if (File.GetLastWriteTimeUtc(file) < DateTime.UtcNow.AddDays(-1)) File.Delete(file); }
                catch { /* still open somewhere: leave it */ }
            }
        }
        catch { /* best effort */ }
    }

    /// <summary>The post as Markdown whose body is the post's own html (Markdown renders raw html).
    /// Line breaks outside &lt;pre&gt; are folded so blank or indented html lines are not read as Markdown.</summary>
    internal static string BuildMarkdown(Article article, string content)
    {
        static string E(string s) => WebUtility.HtmlEncode(s);
        if (!content.Contains('<')) content = E(content).Replace("\n", "<br>");
        content = Sanitize(content);

        var sb = new StringBuilder();
        sb.Append("<h1>").Append(E(article.Title)).Append("</h1>\n\n");
        sb.Append("<p>");
        if (article.FeedTitle.Length > 0) sb.Append("블로그: ").Append(E(article.FeedTitle)).Append("<br>");
        if (article.Author.Length > 0) sb.Append("작성자: ").Append(E(article.Author)).Append("<br>");
        sb.Append("날짜: ").Append(article.Published.ToString("yyyy-MM-dd HH:mm"));
        if (Uri.TryCreate(article.Link, UriKind.Absolute, out var uri) && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps))
            sb.Append("<br>원문: <a href=\"").Append(E(uri.AbsoluteUri)).Append("\">").Append(E(uri.AbsoluteUri)).Append("</a>");
        sb.Append("</p>\n\n<hr>\n\n");

        int pos = 0;
        foreach (Match pre in PreBlock().Matches(content))
        {
            AppendFolded(sb, content[pos..pre.Index]);
            sb.Append(pre.Value.Replace("\r\n", "\n")).Append("\n\n"); // a <pre> block keeps its lines, on lines of its own
            pos = pre.Index + pre.Length;
        }
        AppendFolded(sb, content[pos..]);
        return sb.ToString();
    }

    private static void AppendFolded(StringBuilder sb, string html)
    {
        string folded = LineBreaks().Replace(html, " ").Trim();
        if (folded.Length > 0) sb.Append(folded).Append("\n\n");
    }

    /// <summary>Feed content is untrusted and uNote's preview is a browser view: drop what could run.</summary>
    private static string Sanitize(string html)
    {
        html = ActiveElements().Replace(html, "");
        html = ActiveTags().Replace(html, "");
        html = EventAttributes().Replace(html, "");
        return ScriptUrls().Replace(html, "$1#");
    }

    private static string SafeFileName(string name)
    {
        var sb = new StringBuilder(name.Length);
        char[] invalid = Path.GetInvalidFileNameChars();
        foreach (char c in name) sb.Append(Array.IndexOf(invalid, c) >= 0 || char.IsControl(c) ? '_' : c);
        string result = sb.ToString().Trim().TrimEnd('.');
        if (result.Length > 60) result = result[..60].TrimEnd().TrimEnd('.');
        return result.Length > 0 ? result : "post";
    }

    [GeneratedRegex(@"<pre\b.*?</pre\s*>", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex PreBlock();

    [GeneratedRegex(@"\s*[\r\n]+\s*")]
    private static partial Regex LineBreaks();

    [GeneratedRegex(@"<(script|style|iframe|object|embed|noscript)\b.*?</\1\s*>", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex ActiveElements();

    [GeneratedRegex(@"</?(script|iframe|object|embed|link|meta|base|form)\b[^>]*>", RegexOptions.IgnoreCase)]
    private static partial Regex ActiveTags();

    [GeneratedRegex(@"\son\w+\s*=\s*(""[^""]*""|'[^']*'|[^\s>]+)", RegexOptions.IgnoreCase)]
    private static partial Regex EventAttributes();

    [GeneratedRegex(@"((?:href|src)\s*=\s*[""']?)\s*(?:javascript|vbscript|data:text/html)[^""'\s>]*", RegexOptions.IgnoreCase)]
    private static partial Regex ScriptUrls();
}
