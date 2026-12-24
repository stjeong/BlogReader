using System.Drawing.Drawing2D;

namespace BlogReader;

public sealed class BufferedListView : ListView
{
    public BufferedListView() => DoubleBuffered = true;

    /// <summary>With groups shown, the native Up/Down keys stop on a group header, which selects
    /// every item of that group. Move straight to the neighbouring item instead.</summary>
    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (ShowGroups && Groups.Count > 0 && e.KeyData is Keys.Up or Keys.Down && FocusedItem is { } current)
        {
            e.Handled = true;
            if (NeighbourInDisplayOrder(current, e.KeyData == Keys.Down) is { } target)
            {
                SelectedItems.Clear();
                target.Selected = true;
                target.Focused = true;
                target.EnsureVisible();
            }
            return;
        }
        base.OnKeyDown(e);
    }

    /// <summary>Items are shown group by group (in <see cref="ListView.Groups"/> order) and by index inside a group.</summary>
    private ListViewItem? NeighbourInDisplayOrder(ListViewItem current, bool down)
    {
        ListViewItem? best = null;
        foreach (ListViewItem item in Items) // nearest index in the same group
        {
            if (item.Group != current.Group || (down ? item.Index <= current.Index : item.Index >= current.Index)) continue;
            if (best == null || (down ? item.Index < best.Index : item.Index > best.Index)) best = item;
        }
        if (best != null || current.Group == null) return best;

        // otherwise the first (or last) item of the next non-empty group in that direction
        for (int g = Groups.IndexOf(current.Group) + (down ? 1 : -1); g >= 0 && g < Groups.Count; g += down ? 1 : -1)
        {
            foreach (ListViewItem item in Groups[g].Items)
                if (best == null || (down ? item.Index < best.Index : item.Index > best.Index)) best = item;
            if (best != null) return best;
        }
        return null;
    }

    private const int WM_NOTIFY = 0x004E, NM_CUSTOMDRAW = -12;
    private const int CDDS_PREPAINT = 0x1, CDDS_ITEMPREPAINT = 0x10001, CDRF_DODEFAULT = 0, CDRF_NOTIFYITEMDRAW = 0x20;
    private const int LVM_GETHEADER = 0x101F;

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    private struct NMHDR
    {
        public IntPtr hwndFrom;
        public UIntPtr idFrom;
        public int code;
    }

    // NMHDR is a nested struct so dwDrawStage lands after its 64-bit padding.
    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    private struct NMCUSTOMDRAW
    {
        public NMHDR hdr;
        public int dwDrawStage;
        public IntPtr hdc;
    }

    /// <summary>In the dark theme the column header is drawn dark, but its text stays black:
    /// set the text colour while the header draws its items.</summary>
    protected override void WndProc(ref Message m)
    {
        if (Theme.Dark && m.Msg == WM_NOTIFY)
        {
            var cd = System.Runtime.InteropServices.Marshal.PtrToStructure<NMCUSTOMDRAW>(m.LParam);
            if (cd.hdr.code == NM_CUSTOMDRAW && cd.hdr.hwndFrom == SendMessage(Handle, LVM_GETHEADER, IntPtr.Zero, IntPtr.Zero))
            {
                if (cd.dwDrawStage == CDDS_PREPAINT) { m.Result = CDRF_NOTIFYITEMDRAW; return; }
                if (cd.dwDrawStage == CDDS_ITEMPREPAINT)
                {
                    SetTextColor(cd.hdc, ColorTranslator.ToWin32(Theme.WindowText));
                    m.Result = CDRF_DODEFAULT;
                    return;
                }
            }
        }
        base.WndProc(ref m);
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern IntPtr SendMessage(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam);

    [System.Runtime.InteropServices.DllImport("gdi32.dll")]
    private static extern int SetTextColor(IntPtr hdc, int color);
}

/// <summary>Icons are drawn in code so they can be regenerated crisply at any DPI.</summary>
public static class Icons
{
    /// <summary>(Re)fills the list at the given pixel size. Keys keep their order, so image
    /// indices already handed to native tree/list items stay valid.</summary>
    public static void Fill(ImageList list, int size)
    {
        list.Images.Clear();
        list.ImageSize = new Size(size, size);
        list.Images.Add("folder", Draw(size, Folder));
        list.Images.Add("feed", Draw(size, g => FeedIcon(g, Color.FromArgb(240, 130, 30))));
        list.Images.Add("error", Draw(size, g =>
        {
            FeedIcon(g, Color.FromArgb(160, 160, 160));
            using var red = new SolidBrush(Color.FromArgb(215, 40, 40));
            g.FillEllipse(red, 8.5f, 8.5f, 7f, 7f);
            using var pen = new Pen(Color.White, 1.4f);
            g.DrawLine(pen, 12f, 10f, 12f, 12.4f);
            g.DrawLine(pen, 12f, 13.6f, 12f, 14.1f);
        }));
        list.Images.Add("view", Draw(size, Clock));
    }

    private static Bitmap Draw(int size, Action<Graphics> paint)
    {
        var bmp = new Bitmap(size, size);
        using var g = Graphics.FromImage(bmp);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        g.ScaleTransform(size / 16f, size / 16f);
        paint(g);
        return bmp;
    }

    private static void Folder(Graphics g)
    {
        using var back = new SolidBrush(Color.FromArgb(222, 170, 60));
        using var front = new SolidBrush(Color.FromArgb(250, 210, 100));
        g.FillRectangle(back, 1f, 2.5f, 6f, 3f);
        g.FillRectangle(back, 1f, 4f, 14f, 9.5f);
        g.FillRectangle(front, 1f, 6f, 14f, 7.5f);
    }

    private static void FeedIcon(Graphics g, Color color)
    {
        using var path = new GraphicsPath();
        const float r = 3f;
        path.AddArc(1, 1, r * 2, r * 2, 180, 90);
        path.AddArc(15 - r * 2, 1, r * 2, r * 2, 270, 90);
        path.AddArc(15 - r * 2, 15 - r * 2, r * 2, r * 2, 0, 90);
        path.AddArc(1, 15 - r * 2, r * 2, r * 2, 90, 90);
        path.CloseFigure();
        using var fill = new SolidBrush(color);
        g.FillPath(fill, path);
        g.FillEllipse(Brushes.White, 3.2f, 10f, 2.8f, 2.8f);
        using var pen = new Pen(Color.White, 1.6f);
        g.DrawArc(pen, 0.5f, 7.5f, 8f, 8f, 270, 90);
        g.DrawArc(pen, -3f, 4f, 15f, 15f, 270, 90);
    }

    private static void Clock(Graphics g)
    {
        using var fill = new SolidBrush(Color.FromArgb(225, 238, 252));
        using var rim = new Pen(Color.FromArgb(60, 110, 180), 1.4f);
        g.FillEllipse(fill, 1.5f, 1.5f, 13f, 13f);
        g.DrawEllipse(rim, 1.5f, 1.5f, 13f, 13f);
        using var hand = new Pen(Color.FromArgb(40, 70, 130), 1.3f);
        g.DrawLine(hand, 8f, 8f, 8f, 4.2f);
        g.DrawLine(hand, 8f, 8f, 11f, 9.5f);
    }
}

public static class Prompt
{
    /// <summary>Single-line text input dialog. Returns null when cancelled or left empty.</summary>
    public static string? Show(IWin32Window owner, string title, string label, string initial = "")
    {
        using var form = new Form
        {
            Text = title,
            FormBorderStyle = FormBorderStyle.FixedDialog,
            StartPosition = FormStartPosition.CenterParent,
            MinimizeBox = false,
            MaximizeBox = false,
            ShowInTaskbar = false,
            ShowIcon = false,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
        };
        form.SuspendLayout();

        var table = new TableLayoutPanel
        {
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            ColumnCount = 1,
            Padding = new Padding(12),
            Dock = DockStyle.Fill,
        };
        var text = new TextBox { Text = initial, Width = 460, Margin = new Padding(3, 6, 3, 12) };
        var ok = new Button { Text = "확인", DialogResult = DialogResult.OK, AutoSize = true };
        var cancel = new Button { Text = "취소", DialogResult = DialogResult.Cancel, AutoSize = true };
        var buttons = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.RightToLeft, Dock = DockStyle.Fill };
        buttons.Controls.Add(cancel);
        buttons.Controls.Add(ok);
        table.Controls.Add(new Label { Text = label, AutoSize = true, UseMnemonic = false });
        table.Controls.Add(text);
        table.Controls.Add(buttons);
        form.Controls.Add(table);
        form.AcceptButton = ok;
        form.CancelButton = cancel;

        form.AutoScaleDimensions = new SizeF(96F, 96F);
        form.AutoScaleMode = AutoScaleMode.Dpi;
        form.ResumeLayout(false);
        form.PerformLayout();

        if (form.ShowDialog(owner) != DialogResult.OK) return null;
        string value = text.Text.Trim();
        return value.Length > 0 ? value : null;
    }
}

public static class FeedPropertiesDialog
{
    public enum Result { Cancel, Ok, Delete }

    /// <summary>Shows a feed's details; name and feed URL are editable. "삭제" asks for
    /// confirmation and returns <see cref="Result.Delete"/>; the caller does the deleting.</summary>
    public static Result Show(IWin32Window owner, Feed feed, int total, int unread, out string title, out string xmlUrl)
    {
        using var form = new Form
        {
            Text = "블로그 속성",
            FormBorderStyle = FormBorderStyle.FixedDialog,
            StartPosition = FormStartPosition.CenterParent,
            MinimizeBox = false,
            MaximizeBox = false,
            ShowInTaskbar = false,
            ShowIcon = false,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
        };
        form.SuspendLayout();

        var table = new TableLayoutPanel
        {
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            ColumnCount = 2,
            Padding = new Padding(12),
            Dock = DockStyle.Fill,
        };
        table.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        table.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));

        static Label Caption(string text) => new() { Text = text, AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(3, 6, 12, 6) };
        static TextBox ReadOnly(string? text) => new() { Text = text ?? "", Width = 480, ReadOnly = true, BorderStyle = BorderStyle.None, Margin = new Padding(3, 6, 3, 6) };

        var titleBox = new TextBox { Text = feed.Title, Width = 480 };
        var urlBox = new TextBox { Text = feed.XmlUrl, Width = 392, Margin = new Padding(0, 0, 6, 0), Anchor = AnchorStyles.Left };
        var rescan = new Button { Text = "재검색", AutoSize = true, MinimumSize = new Size(82, 0), Margin = new Padding(0), Anchor = AnchorStyles.Left };
        var urlRow = new FlowLayoutPanel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, WrapContents = false, Margin = new Padding(3) };
        urlRow.Controls.Add(urlBox);
        urlRow.Controls.Add(rescan);
        rescan.Click += async (_, _) =>
        {
            // Search the home page (without one, the root of the feed's own site) and also the
            // address currently typed into the feed address box.
            string typed = urlBox.Text.Trim();
            string home = feed.HtmlUrl ?? "";
            if (home.Length == 0 && Uri.TryCreate(typed, UriKind.Absolute, out var current))
                home = current.GetLeftPart(UriPartial.Authority) + "/";
            var pages = new[] { home, typed }.Where(p => p.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            if (pages.Count == 0) return;

            var links = new List<FeedLink>();
            var failures = new List<string>();
            rescan.Enabled = false;
            form.UseWaitCursor = true;
            try
            {
                var lookups = pages.Select(p => Task.Run(() => FeedFetcher.FindFeedLinksAsync(p, CancellationToken.None))).ToList();
                for (int i = 0; i < pages.Count; i++)
                {
                    try
                    {
                        foreach (var link in await lookups[i])
                            if (!links.Any(l => string.Equals(l.Url, link.Url, StringComparison.OrdinalIgnoreCase))) links.Add(link);
                    }
                    catch (Exception ex)
                    {
                        failures.Add($"{pages[i]}\n  → {ex.Message}");
                    }
                }
            }
            finally
            {
                if (!form.IsDisposed)
                {
                    form.UseWaitCursor = false;
                    rescan.Enabled = true;
                }
            }
            if (form.IsDisposed || !form.Visible) return; // dialog was closed while searching

            string page = string.Join("\n", pages);
            if (links.Count == 0)
            {
                string detail = failures.Count > 0 ? "\n\n조회 실패:\n" + string.Join("\n", failures) : "";
                MessageBox.Show(form, $"다음 주소에서 피드 주소를 찾지 못했습니다.\n{page}{detail}", form.Text, MessageBoxButtons.OK,
                    failures.Count > 0 ? MessageBoxIcon.Warning : MessageBoxIcon.Information);
                return;
            }
            if (FeedLinkPicker.Show(form, page, links, urlBox.Text.Trim()) is { } chosen) urlBox.Text = chosen.Url;
        };
        table.Controls.Add(Caption("이름:"));
        table.Controls.Add(titleBox);
        table.Controls.Add(Caption("피드 주소:"));
        table.Controls.Add(urlRow);
        table.Controls.Add(Caption("홈페이지:"));
        var homeLink = new LinkLabel
        {
            Text = feed.HtmlUrl ?? "",
            AutoSize = true,
            MaximumSize = new Size(370, 0),
            UseMnemonic = false,
            Anchor = AnchorStyles.Left,
            Margin = new Padding(3, 6, 3, 6),
        };
        homeLink.LinkClicked += (_, _) =>
        {
            // Only http/https is ever handed to the shell.
            if (!Uri.TryCreate(feed.HtmlUrl, UriKind.Absolute, out var uri) ||
                (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps)) return;
            try
            {
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true });
                homeLink.LinkVisited = true;
            }
            catch (Exception ex)
            {
                MessageBox.Show(form, "브라우저를 열지 못했습니다.\n\n" + ex.Message, form.Text, MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        };
        homeLink.Margin = new Padding(0, 0, 8, 0);
        // The lookup is about the host of the home page link, so it needs a valid http/https link.
        string? homeHost = Uri.TryCreate(feed.HtmlUrl, UriKind.Absolute, out var homeUri) &&
                           (homeUri.Scheme == Uri.UriSchemeHttp || homeUri.Scheme == Uri.UriSchemeHttps) ? homeUri.IdnHost : null;
        var domainInfo = new Button { Text = "도메인 정보", AutoSize = true, Margin = new Padding(0), Anchor = AnchorStyles.Left, Enabled = homeHost != null };
        domainInfo.Click += async (_, _) =>
        {
            domainInfo.Enabled = false;
            form.UseWaitCursor = true;
            string report;
            try
            {
                report = await Task.Run(() => DomainInfo.LookupAsync(homeHost!, CancellationToken.None));
            }
            catch (Exception ex)
            {
                report = "도메인 정보를 조회하지 못했습니다.\n\n" + ex.Message;
            }
            if (form.IsDisposed || !form.Visible) return; // dialog was closed while looking up
            form.UseWaitCursor = false;
            domainInfo.Enabled = true;
            TextReportDialog.Show(form, "도메인 정보 — " + homeHost, report);
        };
        var homeRow = new FlowLayoutPanel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, WrapContents = false, Margin = new Padding(3) };
        homeRow.Controls.Add(homeLink);
        homeRow.Controls.Add(domainInfo);
        table.Controls.Add(homeRow);
        table.Controls.Add(Caption("저장된 글:"));
        table.Controls.Add(ReadOnly($"{total}개 (읽지 않음 {unread}개)"));
        table.Controls.Add(Caption("상태:"));
        table.Controls.Add(ReadOnly(feed.LastError == null ? "정상" : "오류 — " + feed.LastError));

        var ok = new Button { Text = "확인", DialogResult = DialogResult.OK, AutoSize = true };
        var cancel = new Button { Text = "취소", DialogResult = DialogResult.Cancel, AutoSize = true };
        var buttons = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.RightToLeft, Dock = DockStyle.Fill, Margin = new Padding(0, 10, 0, 0) };
        var delete = new Button { Text = "삭제", AutoSize = true, Margin = new Padding(3, 3, 24, 3) };
        bool deleteRequested = false;
        delete.Click += (_, _) =>
        {
            if (MessageBox.Show(form, $"'{feed.Title}' 구독과 저장된 글을 삭제할까요?", form.Text, MessageBoxButtons.OKCancel,
                    MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.OK) return;
            deleteRequested = true;
            form.DialogResult = DialogResult.Cancel; // closes the dialog; edits are discarded
        };
        buttons.Controls.Add(cancel);
        buttons.Controls.Add(ok);
        buttons.Controls.Add(delete);
        table.Controls.Add(buttons);
        table.SetColumnSpan(buttons, 2);
        form.Controls.Add(table);
        form.AcceptButton = ok;
        form.CancelButton = cancel;

        form.AutoScaleDimensions = new SizeF(96F, 96F);
        form.AutoScaleMode = AutoScaleMode.Dpi;
        form.ResumeLayout(false);
        form.PerformLayout();

        bool accepted = form.ShowDialog(owner) == DialogResult.OK;
        title = titleBox.Text.Trim();
        xmlUrl = urlBox.Text.Trim();
        if (title.Length == 0) title = feed.Title;
        if (xmlUrl.Length == 0) xmlUrl = feed.XmlUrl;
        return deleteRequested ? Result.Delete : accepted ? Result.Ok : Result.Cancel;
    }
}

public static class FeedLinkPicker
{
    /// <summary>Lists the feed addresses found on a page with check boxes (one feed has one
    /// address, so checking one unchecks the others). Returns the checked one, or null.</summary>
    public static FeedLink? Show(IWin32Window owner, string page, IReadOnlyList<FeedLink> links, string currentUrl)
    {
        using var form = new Form
        {
            Text = "피드 주소 재검색",
            FormBorderStyle = FormBorderStyle.FixedDialog,
            StartPosition = FormStartPosition.CenterParent,
            MinimizeBox = false,
            MaximizeBox = false,
            ShowInTaskbar = false,
            ShowIcon = false,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
        };
        form.SuspendLayout();

        var table = new TableLayoutPanel
        {
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            ColumnCount = 1,
            Padding = new Padding(12),
            Dock = DockStyle.Fill,
        };
        var message = new Label
        {
            Text = $"{page}\n에서 피드 주소 {links.Count}개를 찾았습니다. 새로 적용할 주소를 선택하세요.",
            AutoSize = true,
            MaximumSize = new Size(560, 0),
            UseMnemonic = false,
            Margin = new Padding(3, 0, 3, 8),
        };
        var list = new CheckedListBox
        {
            CheckOnClick = true,
            IntegralHeight = false,
            HorizontalScrollbar = true,
            Size = new Size(560, Math.Clamp(links.Count, 3, 10) * 20 + 8),
        };
        foreach (var link in links) list.Items.Add(link);

        var ok = new Button { Text = "적용", DialogResult = DialogResult.OK, AutoSize = true };
        var cancel = new Button { Text = "취소", DialogResult = DialogResult.Cancel, AutoSize = true };
        bool adjusting = false;
        list.ItemCheck += (_, e) =>
        {
            if (adjusting) return;
            adjusting = true;
            if (e.NewValue == CheckState.Checked)
                for (int i = 0; i < list.Items.Count; i++)
                    if (i != e.Index) list.SetItemChecked(i, false);
            adjusting = false;
            ok.Enabled = e.NewValue == CheckState.Checked;
        };
        // Pre-check the address in use if it is among the results, otherwise the first one.
        int initial = 0;
        for (int i = 0; i < links.Count; i++)
            if (string.Equals(links[i].Url, currentUrl, StringComparison.OrdinalIgnoreCase)) initial = i;
        list.SetItemChecked(initial, true);

        var buttons = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.RightToLeft, Dock = DockStyle.Fill, Margin = new Padding(0, 10, 0, 0) };
        buttons.Controls.Add(cancel);
        buttons.Controls.Add(ok);
        table.Controls.Add(message);
        table.Controls.Add(list);
        table.Controls.Add(buttons);
        form.Controls.Add(table);
        form.AcceptButton = ok;
        form.CancelButton = cancel;

        form.AutoScaleDimensions = new SizeF(96F, 96F);
        form.AutoScaleMode = AutoScaleMode.Dpi;
        form.ResumeLayout(false);
        form.PerformLayout();

        if (form.ShowDialog(owner) != DialogResult.OK || list.CheckedItems.Count == 0) return null;
        return (FeedLink)list.CheckedItems[0]!;
    }
}

public static class TextReportDialog
{
    /// <summary>Resizable window showing read-only, selectable monospace text.</summary>
    public static void Show(IWin32Window owner, string title, string text)
    {
        using var form = new Form
        {
            Text = title,
            StartPosition = FormStartPosition.CenterParent,
            MinimizeBox = false,
            ShowInTaskbar = false,
            ShowIcon = false,
        };
        form.SuspendLayout();

        var box = new TextBox
        {
            Multiline = true,
            ReadOnly = true,
            WordWrap = false,
            ScrollBars = ScrollBars.Both,
            Dock = DockStyle.Fill,
            BackColor = SystemColors.Window,
            Font = new Font("Consolas", 9.75f),
            Text = text.ReplaceLineEndings("\r\n"),
        };
        var close = new Button { Text = "닫기", DialogResult = DialogResult.Cancel, AutoSize = true, Anchor = AnchorStyles.Right };
        var bottom = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.RightToLeft, Dock = DockStyle.Bottom, Padding = new Padding(8) };
        bottom.Controls.Add(close);
        form.Controls.Add(box);
        form.Controls.Add(bottom);
        form.CancelButton = close;
        form.AcceptButton = close;

        form.AutoScaleDimensions = new SizeF(96F, 96F);
        form.AutoScaleMode = AutoScaleMode.Dpi;
        form.ClientSize = new Size(760, 560);
        form.MinimumSize = new Size(360, 240);
        form.ResumeLayout(false);
        form.PerformLayout();

        form.Shown += (_, _) => box.Select(0, 0);
        form.ShowDialog(owner);
        box.Font.Dispose();
    }
}

public static class AboutDialog
{
    public static void Show(IWin32Window owner)
    {
        string version = typeof(Program).Assembly.GetName().Version?.ToString(3) ?? "";
        using var form = new Form
        {
            Text = "BlogReader 정보",
            FormBorderStyle = FormBorderStyle.FixedDialog,
            StartPosition = FormStartPosition.CenterParent,
            MinimizeBox = false,
            MaximizeBox = false,
            ShowInTaskbar = false,
            ShowIcon = false,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
        };
        form.SuspendLayout();

        var table = new TableLayoutPanel
        {
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            ColumnCount = 2,
            Padding = new Padding(16),
            Dock = DockStyle.Fill,
        };
        table.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        table.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));

        using var largeIcon = new Icon(Program.AppIcon, 256, 256);
        using var iconImage = largeIcon.ToBitmap();
        // WinForms rescales only the inherited font on a DPI change, so the title font follows the form font.
        const float TitleFontRatio = 14f / 9f;
        var titleFont = new Font(form.Font.FontFamily, form.Font.SizeInPoints * TitleFontRatio, FontStyle.Bold);
        var picture = new PictureBox { Image = iconImage, SizeMode = PictureBoxSizeMode.Zoom, Size = new Size(64, 64), Margin = new Padding(0, 0, 16, 0) };
        var title = new Label { Text = $"BlogReader {version}", Font = titleFont, AutoSize = true, UseMnemonic = false, Margin = new Padding(3, 0, 3, 8) };
        var body = new Label
        {
            AutoSize = true,
            MaximumSize = new Size(440, 0),
            UseMnemonic = false,
            Margin = new Padding(3, 0, 3, 10),
            Text = "RSS/Atom 블로그를 구독해 읽는 Windows용 리더입니다.\n\n" +
                   "• 한 번 받아 온 글은 SQLite에 보관하고 다시 내려받지 않습니다.\n" +
                   "• 실행할 때와 이후 6시간마다 등록된 블로그의 새 글을 가져옵니다.\n" +
                   "• 폴더로 구독을 정리하고 OPML로 가져오거나 내보낼 수 있습니다.",
        };
        // A grey caption followed by the path as a link that opens the folder.
        FlowLayoutPanel FolderRow(string caption, string path)
        {
            var captionLabel = new Label { Text = caption + ":", AutoSize = true, UseMnemonic = false, ForeColor = SystemColors.GrayText, Margin = new Padding(3, 0, 0, 0) };
            var link = new LinkLabel
            {
                Text = path,
                AutoSize = true,
                MaximumSize = new Size(350, 0),
                UseMnemonic = false,
                Margin = new Padding(0, 0, 3, 0),
            };
            link.LinkClicked += (_, _) =>
            {
                if (FolderOpener.Open(path) is { } error)
                    MessageBox.Show(form, $"{caption}를 열지 못했습니다.\n\n" + error, form.Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            };
            var row = new FlowLayoutPanel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, WrapContents = false, Margin = new Padding(0) };
            row.Controls.Add(captionLabel);
            row.Controls.Add(link);
            return row;
        }
        var folderRow = FolderRow("데이터 폴더", Program.DataDir);
        var exeFolderRow = FolderRow("실행 폴더", Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory));
        var details = new Label
        {
            AutoSize = true,
            MaximumSize = new Size(440, 0),
            UseMnemonic = false,
            ForeColor = SystemColors.GrayText,
            Text = $"런타임: {System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription}",
        };
        var text = new FlowLayoutPanel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, FlowDirection = FlowDirection.TopDown, WrapContents = false, Margin = new Padding(0) };
        text.Controls.Add(title);
        text.Controls.Add(body);
        text.Controls.Add(folderRow);
        text.Controls.Add(exeFolderRow);
        text.Controls.Add(details);

        var close = new Button { Text = "닫기", DialogResult = DialogResult.Cancel, AutoSize = true };
        var buttons = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.RightToLeft, Dock = DockStyle.Fill, Margin = new Padding(0, 14, 0, 0) };
        buttons.Controls.Add(close);
        table.Controls.Add(picture);
        table.Controls.Add(text);
        table.Controls.Add(buttons);
        table.SetColumnSpan(buttons, 2);
        form.Controls.Add(table);
        form.AcceptButton = close;
        form.CancelButton = close;
        form.FontChanged += (_, _) =>
        {
            var old = titleFont;
            titleFont = new Font(form.Font.FontFamily, form.Font.SizeInPoints * TitleFontRatio, FontStyle.Bold);
            title.Font = titleFont;
            old.Dispose();
        };
        // The window takes the size Windows suggests for the new DPI; fit it to the content again afterwards.
        form.DpiChanged += (_, _) => form.BeginInvoke(() =>
        {
            if (!form.IsDisposed) form.ClientSize = table.GetPreferredSize(Size.Empty);
        });

        form.AutoScaleDimensions = new SizeF(96F, 96F);
        form.AutoScaleMode = AutoScaleMode.Dpi;
        form.ResumeLayout(false);
        form.PerformLayout();

        form.ShowDialog(owner);
        titleFont.Dispose();
    }
}

/// <summary>Opens a folder with TinyExplorer ("texp [path]") when it is on the Start menu, otherwise with Explorer.</summary>
public static class FolderOpener
{
    /// <summary>Returns null on success, otherwise the error message.</summary>
    public static string? Open(string folder)
    {
        string path = Path.TrimEndingDirectorySeparator(folder);
        if (IsTinyExplorerInstalled())
        {
            try
            {
                // texp may be a batch file on PATH, so it is started through cmd.
                var info = new System.Diagnostics.ProcessStartInfo("cmd.exe", $"/c texp \"{path}\"")
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                };
                using var process = System.Diagnostics.Process.Start(info);
                // cmd reports 9009 (or 1) when the texp command itself cannot be found.
                if (process != null && (!process.WaitForExit(1500) || process.ExitCode == 0)) return null;
            }
            catch
            {
                // Fall back to Explorer below.
            }
        }

        try
        {
            using var _ = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(path) { UseShellExecute = true });
            return null;
        }
        catch (Exception ex)
        {
            return ex.Message;
        }
    }

    private static bool IsTinyExplorerInstalled() => StartMenu.FindShortcut("TinyExplorer") != null;
}
