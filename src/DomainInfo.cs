using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;

namespace BlogReader;

/// <summary>DNS + WHOIS lookup for the host of a blog's home page.</summary>
public static partial class DomainInfo
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);

    /// <summary>Returns a human-readable report. Individual lookup failures are written into
    /// the report instead of thrown.</summary>
    public static async Task<string> LookupAsync(string host, CancellationToken ct)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"호스트: {host}");

        if (IPAddress.TryParse(host, out var literal))
        {
            try { sb.AppendLine($"역방향 DNS: {(await Dns.GetHostEntryAsync(literal.ToString(), ct)).HostName}"); }
            catch (Exception ex) when (ex is not OperationCanceledException) { sb.AppendLine($"역방향 DNS: 조회 실패 — {ex.Message}"); }
            return sb.ToString();
        }

        try
        {
            var addresses = await Dns.GetHostAddressesAsync(host, ct);
            sb.AppendLine("IP 주소: " + (addresses.Length > 0 ? string.Join(", ", addresses.Select(a => a.ToString())) : "(없음)"));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            sb.AppendLine($"IP 주소: 조회 실패 — {ex.Message}");
        }

        sb.AppendLine();
        try
        {
            await AppendWhoisAsync(sb, host, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            sb.AppendLine("WHOIS 조회 실패 — " + (ex is OperationCanceledException ? "응답 시간 초과" : ex.Message));
            sb.AppendLine("(WHOIS는 TCP 43번 포트를 사용하므로 방화벽에서 막혀 있을 수 있습니다.)");
        }
        return sb.ToString();
    }

    private static async Task AppendWhoisAsync(StringBuilder sb, string host, CancellationToken ct)
    {
        string[] labels = host.TrimEnd('.').Split('.');
        if (labels.Length < 2)
        {
            sb.AppendLine("WHOIS: 등록 도메인이 아닙니다.");
            return;
        }

        // IANA names the WHOIS server of the top-level domain.
        string iana = await QueryAsync("whois.iana.org", labels[^1], ct);
        var refer = WhoisServerRegex().Match(iana);
        if (!refer.Success || !HostNameRegex().IsMatch(refer.Groups[1].Value))
        {
            sb.AppendLine($"WHOIS: .{labels[^1]} 최상위 도메인의 WHOIS 서버를 찾지 못했습니다.");
            return;
        }
        string server = refer.Groups[1].Value;

        // The registered domain is some suffix of the host (example.com, example.co.kr, ...).
        // Without a public-suffix list, try from the shortest suffix until the registry knows one.
        string domain = "", answer = "";
        for (int count = 2; count <= labels.Length; count++)
        {
            domain = string.Join('.', labels[^count..]);
            answer = await QueryAsync(server, domain, ct);
            if (DomainLineRegex().IsMatch(answer) && !NotFoundRegex().IsMatch(answer)) break;
        }

        sb.AppendLine($"WHOIS 서버: {server}");
        sb.AppendLine($"조회 도메인: {domain}");
        sb.AppendLine(new string('-', 60));
        sb.AppendLine(answer.Trim());
    }

    private static async Task<string> QueryAsync(string server, string query, CancellationToken ct)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(Timeout);
        using var client = new TcpClient();
        await client.ConnectAsync(server, 43, cts.Token);
        await using var stream = client.GetStream();
        await stream.WriteAsync(Encoding.ASCII.GetBytes(query + "\r\n"), cts.Token);

        using var ms = new MemoryStream();
        var buffer = new byte[8192];
        int read;
        while (ms.Length < 256 * 1024 && (read = await stream.ReadAsync(buffer, cts.Token)) > 0)
            ms.Write(buffer, 0, read);
        return Encoding.UTF8.GetString(ms.ToArray());
    }

    [GeneratedRegex(@"^whois:\s*(\S+)", RegexOptions.IgnoreCase | RegexOptions.Multiline)] private static partial Regex WhoisServerRegex();
    [GeneratedRegex(@"^[a-zA-Z0-9.-]+$")] private static partial Regex HostNameRegex();
    [GeneratedRegex(@"^\s*(domain name|domain|도메인이름)\s*:", RegexOptions.IgnoreCase | RegexOptions.Multiline)] private static partial Regex DomainLineRegex();
    [GeneratedRegex(@"no match|not found|no entries found|no data found|is not registered|above domain name is not", RegexOptions.IgnoreCase)] private static partial Regex NotFoundRegex();
}
