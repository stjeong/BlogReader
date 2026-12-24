using Microsoft.Win32;

namespace BlogReader;

/// <summary>"Run at startup": a value under HKCU\Software\Microsoft\Windows\CurrentVersion\Run.</summary>
public static class StartupRegistration
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "BlogReader";

    private static string Command => $"\"{Environment.ProcessPath}\"";

    /// <summary>True when the Run value exists and points at this executable.</summary>
    public static bool IsEnabled
    {
        get
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKey);
            return key?.GetValue(ValueName) is string value && string.Equals(value, Command, StringComparison.OrdinalIgnoreCase);
        }
    }

    public static void Set(bool enabled)
    {
        using var key = Registry.CurrentUser.CreateSubKey(RunKey);
        if (enabled) key.SetValue(ValueName, Command, RegistryValueKind.String);
        else key.DeleteValue(ValueName, throwOnMissingValue: false);
    }
}

public static class SettingsDialog
{
    /// <summary>Which control shows the article body: <see cref="ViewerBuiltIn"/> (default) or <see cref="ViewerWebView2"/>.</summary>
    public const string ViewerSettingKey = "viewer";
    public const string ViewerBuiltIn = "builtin";
    public const string ViewerWebView2 = "webview2";

    /// <summary>Shows the settings window (tabs: 일반, 규칙). On OK the startup registration and
    /// the rules are saved; returns true when that happened.</summary>
    public static bool Show(IWin32Window owner, Database db, IReadOnlyList<Feed> feeds)
    {
        using var form = new Form
        {
            Text = "설정",
            FormBorderStyle = FormBorderStyle.FixedDialog,
            StartPosition = FormStartPosition.CenterParent,
            MinimizeBox = false,
            MaximizeBox = false,
            ShowInTaskbar = false,
            ShowIcon = false,
            Padding = new Padding(10, 10, 10, 0),
        };
        form.SuspendLayout();

        // ---- 일반 ----
        bool startupWasEnabled = StartupRegistration.IsEnabled;
        var runAtStartup = new CheckBox { Text = "Run at startup", AutoSize = true, Checked = startupWasEnabled, Margin = new Padding(3, 3, 3, 2) };
        var runHint = new Label
        {
            Text = "Windows에 로그인할 때 BlogReader를 자동으로 실행합니다.",
            AutoSize = true,
            ForeColor = SystemColors.GrayText,
            Margin = new Padding(22, 0, 3, 3),
        };
        bool webViewWasChosen = db.GetSetting(ViewerSettingKey) == ViewerWebView2;
        var viewerCaption = new Label { Text = "본문 뷰어:", AutoSize = true, Margin = new Padding(3, 18, 3, 4) };
        var viewer = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 260, Margin = new Padding(3, 0, 3, 2) };
        viewer.Items.Add("내장 뷰어 (TinyWebView)");
        viewer.Items.Add("WebView2 (Microsoft Edge)");
        viewer.SelectedIndex = webViewWasChosen ? 1 : 0;
        var viewerHint = new Label
        {
            Text = "내장 뷰어는 가볍고 빠르지만 동영상, 임베드된 콘텐츠, SVG, 수식은 표시하지 않습니다.\n그런 글에는 브라우저에서 열라는 안내가 글 위에 나타납니다.",
            AutoSize = true,
            ForeColor = SystemColors.GrayText,
            Margin = new Padding(3, 2, 3, 3),
        };
        var generalLayout = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, Padding = new Padding(12) };
        generalLayout.Controls.Add(runAtStartup);
        generalLayout.Controls.Add(runHint);
        generalLayout.Controls.Add(viewerCaption);
        generalLayout.Controls.Add(viewer);
        generalLayout.Controls.Add(viewerHint);
        var generalPage = new TabPage("일반") { UseVisualStyleBackColor = true };
        generalPage.Controls.Add(generalLayout);

        // ---- 규칙 ----
        var ruleHint = new Label
        {
            Text = "아래 블로그에 새 글이 올 때마다 그 글을 지정한 폴더에 html 파일로 저장합니다.\n파일 이름: 블로그이름_날짜_시간.html",
            AutoSize = true,
            Margin = new Padding(3, 0, 3, 8),
        };
        var list = new ListView { View = View.Details, FullRowSelect = true, HideSelection = false, MultiSelect = false, Dock = DockStyle.Fill, Margin = new Padding(3, 3, 8, 3) };
        list.Columns.Add("블로그");
        list.Columns.Add("저장 폴더");
        var add = new Button { Text = "추가...", AutoSize = true, MinimumSize = new Size(90, 0) };
        var edit = new Button { Text = "편집...", AutoSize = true, MinimumSize = new Size(90, 0), Enabled = false };
        var remove = new Button { Text = "삭제", AutoSize = true, MinimumSize = new Size(90, 0), Enabled = false };
        var ruleButtons = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false, Margin = new Padding(0) };
        ruleButtons.Controls.AddRange(new Control[] { add, edit, remove });

        var rulesLayout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 2, Padding = new Padding(12) };
        rulesLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        rulesLayout.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        rulesLayout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        rulesLayout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        rulesLayout.Controls.Add(ruleHint, 0, 0);
        rulesLayout.SetColumnSpan(ruleHint, 2);
        rulesLayout.Controls.Add(list, 0, 1);
        rulesLayout.Controls.Add(ruleButtons, 1, 1);
        var rulesPage = new TabPage("규칙") { UseVisualStyleBackColor = true };
        rulesPage.Controls.Add(rulesLayout);

        void AddRow(Feed feed, string folder) => list.Items.Add(new ListViewItem(new[] { feed.Title, folder }) { Tag = feed });
        var saved = db.GetRules();
        foreach (var feed in feeds.Where(f => saved.ContainsKey(f.Id)).OrderBy(f => f.Title, StringComparer.CurrentCultureIgnoreCase))
            AddRow(feed, saved[feed.Id]);

        void EditSelected()
        {
            if (list.SelectedItems.Count == 0) return;
            var item = list.SelectedItems[0];
            if (RuleDialog.Show(form, new[] { (Feed)item.Tag! }, item.SubItems[1].Text) is { } rule) item.SubItems[1].Text = rule.Folder;
        }
        list.SelectedIndexChanged += (_, _) => edit.Enabled = remove.Enabled = list.SelectedItems.Count > 0;
        list.DoubleClick += (_, _) => EditSelected();
        edit.Click += (_, _) => EditSelected();
        remove.Click += (_, _) =>
        {
            if (list.SelectedItems.Count > 0) list.Items.Remove(list.SelectedItems[0]);
        };
        add.Click += (_, _) =>
        {
            var used = list.Items.Cast<ListViewItem>().Select(i => ((Feed)i.Tag!).Id).ToHashSet();
            var available = feeds.Where(f => !used.Contains(f.Id)).OrderBy(f => f.Title, StringComparer.CurrentCultureIgnoreCase).ToList();
            if (available.Count == 0)
            {
                MessageBox.Show(form, feeds.Count == 0 ? "구독 중인 블로그가 없습니다." : "모든 블로그에 이미 규칙이 있습니다.", form.Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            if (RuleDialog.Show(form, available, "") is not { } rule) return;
            AddRow(rule.Feed, rule.Folder);
            list.Items[^1].Selected = true;
        };

        // ---- window ----
        var tabs = new TabControl { Dock = DockStyle.Fill };
        tabs.TabPages.Add(generalPage);
        tabs.TabPages.Add(rulesPage);
        var ok = new Button { Text = "확인", DialogResult = DialogResult.OK, AutoSize = true };
        var cancel = new Button { Text = "취소", DialogResult = DialogResult.Cancel, AutoSize = true };
        var buttons = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.RightToLeft, Dock = DockStyle.Bottom, Padding = new Padding(0, 8, 0, 8) };
        buttons.Controls.Add(cancel);
        buttons.Controls.Add(ok);
        form.Controls.Add(tabs);
        form.Controls.Add(buttons);
        form.AcceptButton = ok;
        form.CancelButton = cancel;

        form.AutoScaleDimensions = new SizeF(96F, 96F);
        form.AutoScaleMode = AutoScaleMode.Dpi;
        form.ClientSize = new Size(640, 400);
        form.ResumeLayout(false);
        form.PerformLayout();
        form.Load += (_, _) =>
        {
            // List columns are not auto-scaled; size them for the DPI the dialog opened at.
            float scale = form.DeviceDpi / 96f;
            list.Columns[0].Width = (int)(180 * scale);
            list.Columns[1].Width = (int)(300 * scale);
        };

        if (form.ShowDialog(owner) != DialogResult.OK) return false;

        try
        {
            if (runAtStartup.Checked != startupWasEnabled) StartupRegistration.Set(runAtStartup.Checked);
        }
        catch (Exception ex)
        {
            MessageBox.Show(owner, "시작 프로그램 등록을 변경하지 못했습니다.\n\n" + ex.Message, form.Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
        if ((viewer.SelectedIndex == 1) != webViewWasChosen) db.SetSetting(ViewerSettingKey, viewer.SelectedIndex == 1 ? ViewerWebView2 : ViewerBuiltIn);
        db.ReplaceRules(list.Items.Cast<ListViewItem>().Select(i => (((Feed)i.Tag!).Id, i.SubItems[1].Text)));
        return true;
    }
}

public static class RuleDialog
{
    /// <summary>Picks a blog (from <paramref name="feeds"/>; a single entry is shown fixed) and
    /// the folder its new posts are saved to. Returns null when cancelled.</summary>
    public static (Feed Feed, string Folder)? Show(IWin32Window owner, IReadOnlyList<Feed> feeds, string folder)
    {
        using var form = new Form
        {
            Text = "규칙",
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
            ColumnCount = 3,
            Padding = new Padding(12),
            Dock = DockStyle.Fill,
        };
        for (int i = 0; i < 3; i++) table.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));

        static Label Caption(string text) => new() { Text = text, AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(3, 6, 12, 6) };

        var blog = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 420, Enabled = feeds.Count > 1 };
        foreach (var feed in feeds) blog.Items.Add(feed.Title);
        blog.SelectedIndex = 0;
        var folderBox = new TextBox { Text = folder, Width = 320, Anchor = AnchorStyles.Left };
        var browse = new Button { Text = "찾아보기...", AutoSize = true, Anchor = AnchorStyles.Left };
        browse.Click += (_, _) =>
        {
            using var dialog = new FolderBrowserDialog { Description = "새 글을 저장할 폴더", UseDescriptionForTitle = true, ShowNewFolderButton = true };
            if (Directory.Exists(folderBox.Text.Trim())) dialog.SelectedPath = folderBox.Text.Trim();
            if (dialog.ShowDialog(form) == DialogResult.OK) folderBox.Text = dialog.SelectedPath;
        };

        table.Controls.Add(Caption("블로그:"), 0, 0);
        table.Controls.Add(blog, 1, 0);
        table.SetColumnSpan(blog, 2);
        table.Controls.Add(Caption("저장 폴더:"), 0, 1);
        table.Controls.Add(folderBox, 1, 1);
        table.Controls.Add(browse, 2, 1);

        var ok = new Button { Text = "확인", DialogResult = DialogResult.OK, AutoSize = true };
        var cancel = new Button { Text = "취소", DialogResult = DialogResult.Cancel, AutoSize = true };
        var buttons = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.RightToLeft, Dock = DockStyle.Fill, Margin = new Padding(0, 10, 0, 0) };
        buttons.Controls.Add(cancel);
        buttons.Controls.Add(ok);
        table.Controls.Add(buttons, 0, 2);
        table.SetColumnSpan(buttons, 3);
        form.Controls.Add(table);
        form.AcceptButton = ok;
        form.CancelButton = cancel;

        form.FormClosing += (_, e) =>
        {
            if (form.DialogResult != DialogResult.OK) return;
            string path = folderBox.Text.Trim();
            if (path.Length > 0 && Path.IsPathFullyQualified(path)) return;
            MessageBox.Show(form, "저장 폴더를 전체 경로로 지정해 주세요. (예: D:\\Blog)", form.Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            e.Cancel = true;
        };

        form.AutoScaleDimensions = new SizeF(96F, 96F);
        form.AutoScaleMode = AutoScaleMode.Dpi;
        form.ResumeLayout(false);
        form.PerformLayout();

        if (form.ShowDialog(owner) != DialogResult.OK) return null;
        return (feeds[blog.SelectedIndex], folderBox.Text.Trim());
    }
}
