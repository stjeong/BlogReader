using System.Xml;
using System.Xml.Linq;

namespace BlogReader;

public static class Opml
{
    /// <summary>Adds the feeds of an OPML file, recreating its folder structure.
    /// Feeds already subscribed (same xmlUrl) are skipped. Returns (added, skipped).</summary>
    public static (int Added, int Skipped) Import(string path, Database db)
    {
        XDocument doc;
        using (var xr = XmlReader.Create(path, new XmlReaderSettings { DtdProcessing = DtdProcessing.Ignore, XmlResolver = null }))
            doc = XDocument.Load(xr);

        var body = doc.Root?.Elements().FirstOrDefault(e => e.Name.LocalName == "body")
                   ?? throw new FormatException("OPML 파일이 아닙니다 (body 요소 없음).");

        var folders = db.GetFolders();
        var known = new HashSet<string>(db.GetFeeds().Select(f => f.XmlUrl), StringComparer.OrdinalIgnoreCase);
        int added = 0, skipped = 0;

        void Walk(XElement parent, long? folderId)
        {
            foreach (var o in parent.Elements().Where(e => e.Name.LocalName == "outline"))
            {
                string name = (Attr(o, "title") ?? Attr(o, "text") ?? "").Trim();
                string? xmlUrl = Attr(o, "xmlUrl")?.Trim();
                if (!string.IsNullOrEmpty(xmlUrl))
                {
                    if (!known.Add(xmlUrl)) { skipped++; continue; }
                    db.AddFeed(name.Length > 0 ? name : xmlUrl, xmlUrl, Attr(o, "htmlUrl")?.Trim(), folderId);
                    added++;
                }
                else
                {
                    if (name.Length == 0) name = "(이름 없음)";
                    var folder = folders.FirstOrDefault(f => f.ParentId == folderId && f.Name == name);
                    if (folder == null)
                    {
                        folder = new Folder { Id = db.AddFolder(name, folderId), ParentId = folderId, Name = name };
                        folders.Add(folder);
                    }
                    Walk(o, folder.Id);
                }
            }
        }

        Walk(body, null);
        return (added, skipped);
    }

    public static void Export(string path, Database db)
    {
        var folders = db.GetFolders();
        var feeds = db.GetFeeds();

        IEnumerable<XElement> Children(long? folderId) =>
            folders.Where(f => f.ParentId == folderId).OrderBy(f => f.Name, StringComparer.CurrentCultureIgnoreCase)
                .Select(f => new XElement("outline", new XAttribute("text", f.Name), new XAttribute("title", f.Name), Children(f.Id)))
            .Concat(feeds.Where(f => f.FolderId == folderId).OrderBy(f => f.Title, StringComparer.CurrentCultureIgnoreCase)
                .Select(f => new XElement("outline",
                    new XAttribute("type", "rss"),
                    new XAttribute("text", f.Title),
                    new XAttribute("title", f.Title),
                    new XAttribute("xmlUrl", f.XmlUrl),
                    string.IsNullOrEmpty(f.HtmlUrl) ? null : new XAttribute("htmlUrl", f.HtmlUrl))));

        new XDocument(
            new XElement("opml", new XAttribute("version", "2.0"),
                new XElement("head",
                    new XElement("title", "BlogReader subscriptions"),
                    new XElement("dateCreated", DateTime.UtcNow.ToString("r"))),
                new XElement("body", Children(null)))).Save(path);
    }

    private static string? Attr(XElement e, string name) =>
        e.Attributes().FirstOrDefault(a => string.Equals(a.Name.LocalName, name, StringComparison.OrdinalIgnoreCase))?.Value;
}
