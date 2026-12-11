using System.Diagnostics;
using System.Text;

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

/// <summary>"uNote로 열기": writes a post to a temporary html file and hands its path to uNote.</summary>
public static class NoteExporter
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

    /// <summary>Writes "제목_글ID.html" into the temporary folder (replacing an earlier copy of the same post).
    /// The document is the same one the rules feature saves: scripts are blocked by its CSP.</summary>
    public static string Save(Article article, string content)
    {
        Directory.CreateDirectory(TempDir);
        CleanupOld();
        var item = new ParsedItem { Title = article.Title, Link = article.Link, Author = article.Author, Content = content };
        string path = Path.Combine(TempDir, $"{SafeFileName(article.Title)}_{article.Id}.html");
        File.WriteAllText(path, ArticleExporter.BuildHtml(article.FeedTitle, item, article.Published), new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        return path;
    }

    /// <summary>Temporary copies older than a day are removed the next time the feature is used.</summary>
    private static void CleanupOld()
    {
        try
        {
            foreach (string file in Directory.EnumerateFiles(TempDir))
            {
                try { if (File.GetLastWriteTimeUtc(file) < DateTime.UtcNow.AddDays(-1)) File.Delete(file); }
                catch { /* still open somewhere: leave it */ }
            }
        }
        catch { /* best effort */ }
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
}
