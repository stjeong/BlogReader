namespace BlogReader;

public sealed class Folder
{
    public long Id;
    public long? ParentId;
    public string Name = "";
}

public sealed class Feed
{
    public long Id;
    public long? FolderId;
    public string Title = "";
    public string XmlUrl = "";
    public string? HtmlUrl;
    public string? ETag;
    public string? LastModified;
    public string? LastError;
}

public sealed class Article
{
    public long Id;
    public long FeedId;
    public string Title = "";
    public string Link = "";
    public string Author = "";
    public string Category = "";
    public DateTime Published; // local time
    public bool IsRead;
    public string FeedTitle = "";
}

public sealed class ParsedItem
{
    public string Guid = "";
    public string Title = "";
    public string Link = "";
    public string Author = "";
    public string Category = "";
    public DateTimeOffset? Published;
    public string Content = "";
}

public sealed class ParsedFeed
{
    public string Title = "";
    public string Link = "";
    public List<ParsedItem> Items = new();
}
