using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Text;
using TinyWebViewClient;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace BlogReader;

public sealed partial class MainForm : Form
{
    /// <summary>What the article list currently shows. Built by a factory so date ranges are
    /// re-evaluated on every reload.</summary>
    private sealed record Source(string Caption, long[]? FeedIds, DateTime? From, DateTime? To, bool UnreadOnly, string? Search);

    private const int WM_DPICHANGED = 0x02E0;
    private const int DateColumn = 3;

    private readonly Database _db;

    private readonly SplitContainer _mainSplit = new() { Dock = DockStyle.Fill, FixedPanel = FixedPanel.Panel1 };
    private readonly SplitContainer _leftSplit = new() { Dock = DockStyle.Fill, Orientation = Orientation.Horizontal, FixedPanel = FixedPanel.Panel1 };
    private readonly SplitContainer _rightSplit = new() { Dock = DockStyle.Fill, Orientation = Orientation.Horizontal, FixedPanel = FixedPanel.Panel1 };
    private readonly TreeView _viewTree = new() { Dock = DockStyle.Fill, HideSelection = false, BorderStyle = BorderStyle.None, ShowLines = true };
    private readonly TreeView _feedTree = new() { Dock = DockStyle.Fill, HideSelection = false, BorderStyle = BorderStyle.None, AllowDrop = true, ShowNodeToolTips = true };
    private readonly BufferedListView _list = new() { Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true, HideSelection = false, BorderStyle = BorderStyle.None };
    // The article body: TinyWebView.exe inside _view, or WebView2 when the settings say so (created on demand).
    // The viewer is in its own folder, away from the runtime files of a self-contained BlogReader (see the csproj).
    private readonly TinyWebViewHost _view = new()
    {
        Dock = DockStyle.Fill,
        ExePath = Path.Combine(AppContext.BaseDirectory, "viewer", "TinyWebView.exe"),
    };
    private WebView2? _web;
    private bool _useWebView, _webReady;
    // Above the article when the viewer could not show all of it: what is missing, and a link to the browser.
    private readonly Panel _hintPanel = new() { Dock = DockStyle.Top, Visible = false };
    private readonly Label _hintLabel = new() { Dock = DockStyle.Fill, AutoEllipsis = true, TextAlign = ContentAlignment.MiddleLeft, UseMnemonic = false };
    private readonly LinkLabel _hintLink = new() { Dock = DockStyle.Right, Text = "브라우저에서 열기", TextAlign = ContentAlignment.MiddleCenter, UseMnemonic = false };
    private string _statusBeforeHover = "";
    private bool _hovering;
    private readonly Label _viewCaption = MakeCaption("보기");
    private readonly Label _feedCaption = MakeCaption("피드");
    private readonly Label _listCaption = MakeCaption("글 목록");
    private readonly Label _fromLabel = new() { Dock = DockStyle.Top, AutoEllipsis = true, TextAlign = ContentAlignment.MiddleLeft, UseMnemonic = false };
    private readonly Label _titleLabel = new() { Dock = DockStyle.Top, AutoEllipsis = true, TextAlign = ContentAlignment.MiddleLeft, UseMnemonic = false };
    private readonly ToolStripStatusLabel _status = new() { Spring = true, TextAlign = ContentAlignment.MiddleLeft };
    private readonly Ribbon _ribbon = new("홈");
    private readonly TextBox _searchBox = new() { Width = 200, PlaceholderText = "검색어 입력 후 Enter" };
    private readonly RibbonButton _updateButton = new("모두 업데이트", RibbonIcons.Update);
    private readonly RibbonButton _subscribeButton = new("구독 추가", RibbonIcons.Subscribe) { Enabled = false };
    private readonly RibbonButton _openButton = new("브라우저에서 열기", RibbonIcons.Browser) { Enabled = false };
    private readonly System.Windows.Forms.Timer _selectTimer = new() { Interval = 80 };

    // Automatic full update. The timer only polls a deadline once a minute, so the schedule
    // stays right across sleep/resume instead of relying on one 6-hour timer interval.
    private static readonly TimeSpan AutoUpdateInterval = TimeSpan.FromHours(6);
    private readonly System.Windows.Forms.Timer _autoUpdateTimer = new() { Interval = 60_000 };
    private DateTime _nextAutoUpdateUtc = DateTime.UtcNow + AutoUpdateInterval;

    // Window title without the "new version" note; also the caption of message boxes.
    private readonly string _appTitle = $"BlogReader {Updater.CurrentVersion}"; // csproj <Version>
    // Background check for a newer GitHub release: once after startup, then daily (same polling timer).
    private static readonly TimeSpan VersionCheckInterval = TimeSpan.FromDays(1);
    private DateTime _nextVersionCheckUtc;

    private readonly Dictionary<long, TreeNode> _feedNodes = new();
    private TreeNode _unreadViewNode = null!;
    private List<Folder> _folders = new();
    private List<Feed> _feeds = new();
    private List<Article> _articles = new();
    private Func<Source>? _sourceFactory;
    private long? _currentArticleId;
    private int _sortColumn = DateColumn;
    private bool _sortDescending = true;

    // Sizes are kept in 96-DPI units and re-applied in absolute terms on every DPI change,
    // so repeated monitor round trips cannot accumulate rounding drift.
    private readonly int[] _columnWidths = { 400, 120, 130, 115, 120 };
    private int _mainSplitDistance = 260, _leftSplitDistance = 200, _rightSplitDistance = 300;
    private bool _loaded, _applyingDpi, _inDpiChange, _populating, _updating, _readerOnly;
    private MenuStrip _menu = null!;
    private StatusStrip _statusStrip = null!;
    private readonly ImageList _images = new() { ColorDepth = ColorDepth.Depth32Bit };
    private Font? _boldFont, _titleFont;
    private string? _pendingHtml;
    private CancellationTokenSource? _cts;

    public MainForm(Database db)
    {
        _db = db;
        Text = _appTitle;
        Icon = Program.AppIcon;
        StartPosition = FormStartPosition.CenterScreen;
        SuspendLayout();

        // The image list exists before any node/item is created; ApplyDpi refills it in place.
        Icons.Fill(_images, 16);
        _viewTree.ImageList = _images;
        _feedTree.ImageList = _images;
        _list.SmallImageList = _images;

        // ---- menu ----
        var menu = _menu = new MenuStrip();
        var file = new ToolStripMenuItem("파일(&F)");
        file.DropDownItems.Add("OPML 가져오기(&I)...", null, (_, _) => ImportOpml());
        file.DropDownItems.Add("OPML 내보내기(&E)...", null, (_, _) => ExportOpml());
        file.DropDownItems.Add(new ToolStripSeparator());
        file.DropDownItems.Add("끝내기(&X)", null, (_, _) => Close());
        var feed = new ToolStripMenuItem("피드(&D)");
        feed.DropDownItems.Add(new ToolStripMenuItem("구독 추가(&S)...", null, async (_, _) => await SubscribeAsync()) { ShortcutKeys = Keys.Control | Keys.N });
        feed.DropDownItems.Add("새 폴더(&N)...", null, (_, _) => NewFolder());
        feed.DropDownItems.Add(new ToolStripSeparator());
        feed.DropDownItems.Add(new ToolStripMenuItem("모두 업데이트(&U)", null, async (_, _) => await UpdateFeedsAsync(_feeds)) { ShortcutKeys = Keys.F9 });
        feed.DropDownItems.Add("선택 항목 업데이트", null, async (_, _) => await UpdateFeedsAsync(FeedsUnder(_feedTree.SelectedNode)));
        feed.DropDownItems.Add(new ToolStripSeparator());
        feed.DropDownItems.Add(new ToolStripMenuItem("목록을 모두 읽음으로 표시(&M)", null, (_, _) => MarkListRead()) { ShortcutKeys = Keys.Control | Keys.M });
        feed.DropDownItems.Add(new ToolStripMenuItem("이름 변경(&R)...", null, (_, _) => RenameSelected()) { ShortcutKeys = Keys.F2 });
        feed.DropDownItems.Add("삭제(&L)...", null, (_, _) => DeleteSelected());
        menu.Items.Add(file);
        menu.Items.Add(feed);
        var settings = new ToolStripMenuItem("설정(&S)");
        settings.DropDownItems.Add("설정(&O)...", null, (_, _) =>
        {
            if (!SettingsDialog.Show(this, _db, _feeds)) return;
            ApplyViewerSetting();
            _status.Text = "설정을 저장했습니다.";
        });
        settings.DropDownItems.Add(BuildThemeMenu());
        menu.Items.Add(settings);
        var help = new ToolStripMenuItem("도움말(&H)");
        help.DropDownItems.Add("최신 버전 업데이트(&U)...", null, async (_, _) => await CheckForUpdateAsync());
        help.DropDownItems.Add(new ToolStripSeparator());
        help.DropDownItems.Add("BlogReader 정보(&A)...", null, (_, _) => AboutDialog.Show(this));
        menu.Items.Add(help);

        // ---- ribbon ----
        _subscribeButton.Click += async (_, _) => await SubscribeAsync();
        _updateButton.Click += async (_, _) => await UpdateFeedsAsync(_feeds);
        var markRead = new RibbonButton("모두 읽음", RibbonIcons.MarkRead);
        markRead.Click += (_, _) => MarkListRead();
        _openButton.Click += (_, _) => OpenSelectedInBrowser();
        _searchBox.KeyDown += (_, e) =>
        {
            if (e.KeyCode != Keys.Enter) return;
            e.SuppressKeyPress = true;
            Search(_searchBox.Text.Trim());
        };
        _ribbon.AddGroup("구독", _subscribeButton, _updateButton);
        _ribbon.AddGroup("글", markRead, _openButton);
        _ribbon.AddGroup("검색", _searchBox);

        var statusStrip = _statusStrip = new StatusStrip();
        // Keys the viewer does not use itself come back to _view and reach ProcessCmdKey from there.
        _view.LinkClicked += OpenExternal;
        _view.StatusTextChanged += ShowHoverStatus;
        _view.Reported += ShowViewerHint;
        _hintLink.LinkClicked += (_, _) => OpenCurrentInBrowser();
        _hintPanel.Controls.Add(_hintLabel);
        _hintPanel.Controls.Add(_hintLink);
        statusStrip.Items.Add(_status);

        // ---- views tree ----
        var recent = _viewTree.Nodes.Add("최근");
        recent.Tag = "recent";
        foreach (var (key, text) in new[] { ("today", "오늘"), ("yesterday", "어제"), ("thisweek", "이번 주"), ("lastweek", "지난 주"), ("thismonth", "이번 달"), ("lastmonth", "지난 달") })
            recent.Nodes.Add(text).Tag = key;
        _unreadViewNode = _viewTree.Nodes.Add("읽지 않음");
        _unreadViewNode.Tag = "unread";
        _viewTree.Nodes.Add("전체 글").Tag = "all";
        foreach (TreeNode n in AllNodes(_viewTree.Nodes)) n.ImageKey = n.SelectedImageKey = n.Tag is "recent" ? "folder" : "view";
        recent.Expand();
        _viewTree.AfterSelect += (_, e) =>
        {
            if (e.Node?.Tag is not string key) return;
            _feedTree.SelectedNode = null;
            ShowSource(() => ViewSource(key));
        };
        _viewTree.MouseDown += (_, e) =>
        {
            // Right-clicking a node selects it, so the menu acts on the view that is shown.
            if (e.Button == MouseButtons.Right && _viewTree.GetNodeAt(e.Location) is { } node) _viewTree.SelectedNode = node;
        };
        var viewMenu = new ContextMenuStrip();
        viewMenu.Items.Add("읽음으로 표시", null, (_, _) => MarkNodeRead(_viewTree.SelectedNode, true));
        viewMenu.Items.Add("읽지 않음으로 표시", null, (_, _) => MarkNodeRead(_viewTree.SelectedNode, false));
        viewMenu.Opening += (_, e) => e.Cancel = _viewTree.SelectedNode == null;
        _viewTree.ContextMenuStrip = viewMenu;

        // ---- feeds tree ----
        _feedTree.AfterSelect += (_, e) =>
        {
            if (e.Node == null) return;
            _viewTree.SelectedNode = null;
            var node = e.Node;
            ShowSource(() => FeedSource(node));
        };
        _feedTree.MouseDown += (_, e) =>
        {
            if (e.Button == MouseButtons.Right) _feedTree.SelectedNode = _feedTree.GetNodeAt(e.Location);
        };
        _feedTree.ItemDrag += (_, e) =>
        {
            if (e.Item is TreeNode n && e.Button == MouseButtons.Left) _feedTree.DoDragDrop(n, DragDropEffects.Move);
        };
        _feedTree.DragOver += (_, e) => e.Effect = TryGetDrop(e, out TreeNode _, out long? _) ? DragDropEffects.Move : DragDropEffects.None;
        _feedTree.DragDrop += (_, e) =>
        {
            if (!TryGetDrop(e, out var src, out long? folderId)) return;
            if (src.Tag is Feed f) _db.MoveFeed(f.Id, folderId);
            else if (src.Tag is Folder d) _db.MoveFolder(d.Id, folderId);
            RebuildFeedTree();
        };
        var feedMenu = new ContextMenuStrip();
        feedMenu.Items.Add("업데이트", null, async (_, _) => await UpdateFeedsAsync(_feedTree.SelectedNode == null ? _feeds : FeedsUnder(_feedTree.SelectedNode)));
        var readItem = feedMenu.Items.Add("읽음으로 표시", null, (_, _) => MarkNodeRead(_feedTree.SelectedNode, true));
        var unreadItem = feedMenu.Items.Add("읽지 않음으로 표시", null, (_, _) => MarkNodeRead(_feedTree.SelectedNode, false));
        var addSeparator = new ToolStripSeparator();
        feedMenu.Items.Add(addSeparator);
        var subscribeItem = feedMenu.Items.Add("구독 추가...", null, async (_, _) => await SubscribeAsync());
        var newFolderItem = feedMenu.Items.Add("새 폴더...", null, (_, _) => NewFolder());
        feedMenu.Items.Add(new ToolStripSeparator());
        feedMenu.Items.Add("이름 변경...", null, (_, _) => RenameSelected());
        feedMenu.Items.Add("삭제...", null, (_, _) => DeleteSelected());
        var propertiesSeparator = new ToolStripSeparator();
        feedMenu.Items.Add(propertiesSeparator);
        var addRuleItem = feedMenu.Items.Add("규칙 추가...", null, (_, _) => AddRuleForSelectedFeed());
        var propertiesItem = feedMenu.Items.Add("속성...", null, (_, _) => ShowFeedProperties());
        feedMenu.Opening += (_, _) =>
        {
            // Blog (feed) items get "속성" instead of the folder-level "구독 추가" / "새 폴더".
            bool isFeed = _feedTree.SelectedNode?.Tag is Feed;
            readItem.Enabled = unreadItem.Enabled = _feedTree.SelectedNode != null;
            addSeparator.Visible = subscribeItem.Visible = newFolderItem.Visible = !isFeed;
            propertiesSeparator.Visible = addRuleItem.Visible = propertiesItem.Visible = isFeed;
        };
        _feedTree.ContextMenuStrip = feedMenu;

        // ---- article list ----
        foreach (string header in new[] { "제목", "작성자", "블로그", "날짜", "분류" }) _list.Columns.Add(header);
        _list.ColumnWidthChanged += (_, e) =>
        {
            if (_loaded && !_applyingDpi && !_inDpiChange)
                _columnWidths[e.ColumnIndex] = ToLogical(_list.Columns[e.ColumnIndex].Width);
        };
        _list.ColumnClick += (_, e) =>
        {
            if (_sortColumn == e.Column) _sortDescending = !_sortDescending;
            else { _sortColumn = e.Column; _sortDescending = e.Column == DateColumn; }
            PopulateList(_currentArticleId);
        };
        _list.SelectedIndexChanged += (_, _) =>
        {
            if (_populating) return;
            _selectTimer.Stop();
            _selectTimer.Start();
        };
        _selectTimer.Tick += (_, _) =>
        {
            _selectTimer.Stop();
            var item = _list.FocusedItem is { Selected: true } fi ? fi : _list.SelectedItems.Count > 0 ? _list.SelectedItems[0] : null;
            if (item != null) ShowArticle(item);
        };
        _list.DoubleClick += (_, _) => OpenSelectedInBrowser();
        var listMenu = new ContextMenuStrip();
        listMenu.Items.Add("브라우저에서 열기", null, (_, _) => OpenSelectedInBrowser());
        var noteItem = listMenu.Items.Add("uNote로 열기", null, (_, _) => OpenSelectedInNote());
        // Offered only while uNote is on the Start menu.
        listMenu.Opening += (_, _) => noteItem.Visible = NoteExporter.IsAvailable;
        listMenu.Items.Add("링크 복사", null, (_, _) =>
        {
            if (SelectedArticles().FirstOrDefault() is { Link.Length: > 0 } a) Clipboard.SetText(a.Link);
        });
        listMenu.Items.Add("블로그로 이동", null, (_, _) =>
        {
            // Selects the post's blog in the feed tree, which then lists that blog's posts.
            if (SelectedArticles().FirstOrDefault() is not { } a || !_feedNodes.TryGetValue(a.FeedId, out var node)) return;
            _feedTree.SelectedNode = node;
            node.EnsureVisible();
            _feedTree.Focus();
        });
        listMenu.Items.Add(new ToolStripSeparator());
        listMenu.Items.Add("읽음으로 표시", null, (_, _) => SetSelectedRead(true));
        listMenu.Items.Add("읽지 않음으로 표시", null, (_, _) => SetSelectedRead(false));
        _list.ContextMenuStrip = listMenu;

        // ---- layout (Fill control first, then the Top-docked ones from bottom to top) ----
        _leftSplit.Panel1.Controls.Add(_viewTree);
        _leftSplit.Panel1.Controls.Add(_viewCaption);
        _leftSplit.Panel2.Controls.Add(_feedTree);
        _leftSplit.Panel2.Controls.Add(_feedCaption);
        _rightSplit.Panel1.Controls.Add(_list);
        _rightSplit.Panel1.Controls.Add(_listCaption);
        _rightSplit.Panel2.Controls.Add(_view);
        _rightSplit.Panel2.Controls.Add(_hintPanel);
        _rightSplit.Panel2.Controls.Add(_titleLabel);
        _rightSplit.Panel2.Controls.Add(_fromLabel);
        _mainSplit.Panel1.Controls.Add(_leftSplit);
        _mainSplit.Panel2.Controls.Add(_rightSplit);
        _mainSplit.SplitterMoved += (_, _) => { if (TrackSplit) _mainSplitDistance = ToLogical(_mainSplit.SplitterDistance); };
        _leftSplit.SplitterMoved += (_, _) => { if (TrackSplit) _leftSplitDistance = ToLogical(_leftSplit.SplitterDistance); };
        _rightSplit.SplitterMoved += (_, _) => { if (TrackSplit) _rightSplitDistance = ToLogical(_rightSplit.SplitterDistance); };

        Controls.Add(_mainSplit);
        Controls.Add(_ribbon);
        Controls.Add(menu);
        Controls.Add(statusStrip);
        MainMenuStrip = menu;

        AutoScaleDimensions = new SizeF(96F, 96F);
        AutoScaleMode = AutoScaleMode.Dpi;
        ClientSize = new Size(1280, 860);
        ResumeLayout(false);
        PerformLayout();
    }

    private static Label MakeCaption(string text) => new()
    {
        Text = text, Dock = DockStyle.Top, AutoEllipsis = true, TextAlign = ContentAlignment.MiddleLeft, UseMnemonic = false,
    }; // colours: ApplyTheme

    private bool TrackSplit => _loaded && !_applyingDpi && !_inDpiChange && WindowState != FormWindowState.Minimized;

    // ================= startup / shutdown =================

    protected override async void OnLoad(EventArgs e)
    {
        base.OnLoad(e);
        ApplyDpi();
        ApplyTheme();
        _loaded = true;
        RebuildFeedTree();
        _viewTree.SelectedNode = _unreadViewNode;
        ApplyViewerSetting();
        _autoUpdateTimer.Tick += async (_, _) =>
        {
            if (DateTime.UtcNow >= _nextVersionCheckUtc) _ = CheckLatestVersionQuietlyAsync();
            if (DateTime.UtcNow >= _nextAutoUpdateUtc) await UpdateFeedsAsync(_feeds);
        };
        _autoUpdateTimer.Start();
        Application.Idle += OnApplicationIdle;
        _ = CheckLatestVersionQuietlyAsync();
        await UpdateFeedsAsync(_feeds); // 실행 시 등록된 블로그를 돌면서 새 글 수집
    }

    /// <summary>Ribbon buttons follow the selection: "구독 추가" needs a folder selected in the feed tree
    /// (the new feed goes under it), "브라우저에서 열기" needs an article selected in the list.</summary>
    private void OnApplicationIdle(object? sender, EventArgs e)
    {
        _subscribeButton.Enabled = _feedTree.SelectedNode?.Tag is Folder;
        _openButton.Enabled = _list.SelectedItems.Count > 0;
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        Application.Idle -= OnApplicationIdle;
        _cts?.Cancel();
        base.OnFormClosing(e);
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        if (IsHandleCreated) SingleInstance.Unmark(Handle);
        ShutdownGuard.Arm(); // destroying the window comes next, and that can hang
        _view.Stop();        // the viewer process ends before its parent window goes
        base.OnFormClosed(e);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _selectTimer.Dispose();
            _autoUpdateTimer.Dispose();
            _images.Dispose();
            _boldFont?.Dispose();
            _titleFont?.Dispose();
        }
        base.Dispose(disposing);
    }

    // ================= DPI =================

    protected override void WndProc(ref Message m)
    {
        if (HandleThemeMessage(ref m)) return;
        if (m.Msg == WM_DPICHANGED)
        {
            // WinForms resizes the window and rescales fonts while handling this message.
            // Ignore the splitter/column events it causes, then lay out from the logical sizes.
            _inDpiChange = true;
            try { base.WndProc(ref m); }
            finally { _inDpiChange = false; }
            if (_loaded) ApplyDpi();
            return;
        }
        base.WndProc(ref m);
    }

    private int ToLogical(int pixels) => (int)Math.Round(pixels * 96.0 / DeviceDpi);
    private int ToDevice(int logical) => (int)Math.Round(logical * DeviceDpi / 96.0);

    /// <summary>Sets everything that depends on the DPI in absolute terms: icons, derived fonts,
    /// column widths and splitter positions.</summary>
    private void ApplyDpi()
    {
        _applyingDpi = true;
        try
        {
            Icons.Fill(_images, ToDevice(16));

            var oldBold = _boldFont;
            var oldTitle = _titleFont;
            _boldFont = new Font(Font, FontStyle.Bold);
            _titleFont = new Font(Font.FontFamily, Font.SizeInPoints + 1.5f, FontStyle.Bold);
            _viewCaption.Font = _feedCaption.Font = _listCaption.Font = _boldFont;
            _titleLabel.Font = _titleFont;
            SizeLabel(_viewCaption, 3, 3);
            SizeLabel(_feedCaption, 3, 3);
            SizeLabel(_listCaption, 3, 3);
            SizeLabel(_fromLabel, 5, 1);
            SizeLabel(_titleLabel, 2, 6);
            _hintLabel.Padding = new Padding(ToDevice(4), 0, 0, 0);
            _hintPanel.Height = TextRenderer.MeasureText("가Ag", _hintLabel.Font).Height + ToDevice(8);
            _hintLink.Width = TextRenderer.MeasureText(_hintLink.Text, _hintLink.Font).Width + ToDevice(24);
            foreach (ListViewItem item in _list.Items) StyleItem(item);
            RefreshUnread(force: true);
            oldBold?.Dispose();
            oldTitle?.Dispose();

            for (int i = 0; i < _columnWidths.Length; i++) _list.Columns[i].Width = ToDevice(_columnWidths[i]);
            SetSplit(_mainSplit, _mainSplitDistance);
            SetSplit(_leftSplit, _leftSplitDistance);
            SetSplit(_rightSplit, _rightSplitDistance);
        }
        finally { _applyingDpi = false; }
        _ribbon.Relayout(DeviceDpi);
    }

    /// <summary>Docked labels get an explicit height from their current font.</summary>
    private void SizeLabel(Label label, int padTop, int padBottom)
    {
        label.Padding = new Padding(ToDevice(4), ToDevice(padTop), ToDevice(4), ToDevice(padBottom));
        label.Height = TextRenderer.MeasureText("가Ag", label.Font).Height + label.Padding.Vertical;
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (keyData == Keys.F11 || (keyData == Keys.Escape && _readerOnly)) // Esc only leaves the expanded view
        {
            ToggleReaderOnly();
            return true;
        }
        return base.ProcessCmdKey(ref msg, keyData);
    }

    /// <summary>F11: the article pane (bottom right) takes the whole window; F11 again restores the layout.
    /// Does nothing while no article is shown.</summary>
    private void ToggleReaderOnly()
    {
        // Nothing to enlarge while the article pane is still empty; leaving the mode always works.
        if (!_readerOnly && _currentArticleId == null) return;
        _readerOnly = !_readerOnly;
        _applyingDpi = true; // the splitters keep their stored positions while panels are collapsed
        SuspendLayout();
        try
        {
            _menu.Visible = _ribbon.Visible = _statusStrip.Visible = !_readerOnly;
            _mainSplit.Panel1Collapsed = _readerOnly;
            _rightSplit.Panel1Collapsed = _readerOnly;
        }
        finally
        {
            ResumeLayout(true);
            _applyingDpi = false;
        }
        if (!_readerOnly) ApplyDpi(); // restores the splitter positions from the logical sizes

        // Expanded: the article view takes the keyboard (scrolling, find, copy). Restored: always the article list.
        Control target = _readerOnly ? ArticleView : _list;
        BeginInvoke(() => { if (!IsDisposed) target.Focus(); });
    }

    private void SetSplit(SplitContainer split, int logicalDistance)
    {
        int extent = split.Orientation == Orientation.Vertical ? split.Width : split.Height;
        int max = extent - split.Panel2MinSize - split.SplitterWidth;
        if (split.Panel1Collapsed || max < split.Panel1MinSize) return; // collapsed (F11) or too small to lay out (e.g. minimized)
        split.SplitterDistance = Math.Clamp(ToDevice(logicalDistance), split.Panel1MinSize, max);
    }

    // ================= feed tree =================

    private static IEnumerable<TreeNode> AllNodes(TreeNodeCollection nodes)
    {
        foreach (TreeNode n in nodes)
        {
            yield return n;
            foreach (var child in AllNodes(n.Nodes)) yield return child;
        }
    }

    private void RebuildFeedTree(long? selectFeedId = null)
    {
        _folders = _db.GetFolders();
        _feeds = _db.GetFeeds();
        _feedTree.BeginUpdate();
        _feedTree.Nodes.Clear();
        _feedNodes.Clear();
        AddChildren(_feedTree.Nodes, null);
        _feedTree.ExpandAll();
        _feedTree.EndUpdate();
        RefreshUnread(force: true);
        if (selectFeedId != null && _feedNodes.TryGetValue(selectFeedId.Value, out var node))
        {
            _feedTree.SelectedNode = node;
            node.EnsureVisible();
        }
        else if (_feedTree.Nodes.Count > 0) _feedTree.Nodes[0].EnsureVisible();
    }

    private void AddChildren(TreeNodeCollection nodes, long? parentId)
    {
        foreach (var folder in _folders.Where(f => f.ParentId == parentId).OrderBy(f => f.Name, StringComparer.CurrentCultureIgnoreCase))
        {
            var node = new TreeNode(folder.Name) { Tag = folder, ImageKey = "folder", SelectedImageKey = "folder" };
            nodes.Add(node);
            AddChildren(node.Nodes, folder.Id);
        }
        foreach (var feed in _feeds.Where(f => f.FolderId == parentId).OrderBy(f => f.Title, StringComparer.CurrentCultureIgnoreCase))
        {
            var node = new TreeNode(feed.Title) { Tag = feed };
            nodes.Add(node);
            _feedNodes[feed.Id] = node;
        }
    }

    /// <summary>Updates unread counts, bold state and error marks of every tree node.</summary>
    private void RefreshUnread(bool force = false)
    {
        var counts = _db.GetUnreadCounts();
        int total = 0;
        _feedTree.BeginUpdate();
        foreach (TreeNode n in _feedTree.Nodes) total += UpdateNode(n, counts, force);
        _feedTree.EndUpdate();
        SetNode(_unreadViewNode, total > 0 ? $"읽지 않음 ({total})" : "읽지 않음", total > 0, force);
    }

    private int UpdateNode(TreeNode node, Dictionary<long, int> counts, bool force)
    {
        if (node.Tag is Feed feed)
        {
            int unread = counts.GetValueOrDefault(feed.Id);
            string text = feed.Title + (unread > 0 ? $" ({unread})" : "") + (feed.LastError != null ? " (오류)" : "");
            node.ImageKey = node.SelectedImageKey = feed.LastError != null ? "error" : "feed";
            node.ToolTipText = feed.LastError != null ? $"{feed.XmlUrl}\n{feed.LastError}" : feed.XmlUrl;
            SetNode(node, text, unread > 0, force);
            return unread;
        }
        int sum = 0;
        foreach (TreeNode child in node.Nodes) sum += UpdateNode(child, counts, force);
        string name = ((Folder)node.Tag!).Name;
        SetNode(node, sum > 0 ? $"{name} ({sum})" : name, sum > 0, force);
        return sum;
    }

    private void SetNode(TreeNode node, string text, bool bold, bool force)
    {
        if (!force && node.Text == text && (node.NodeFont != null) == bold) return;
        node.NodeFont = bold ? _boldFont : null;
        node.Text = text; // re-assigning after the font change makes the tree re-measure the label
    }

    private List<Feed> FeedsUnder(TreeNode? node)
    {
        var result = new List<Feed>();
        if (node == null) return result;
        if (node.Tag is Feed f) result.Add(f);
        foreach (TreeNode child in AllNodes(node.Nodes))
            if (child.Tag is Feed cf) result.Add(cf);
        return result;
    }

    private long? SelectedFolderId() => _feedTree.SelectedNode?.Tag switch
    {
        Folder d => d.Id,
        Feed f => f.FolderId,
        _ => null,
    };

    private bool TryGetDrop(DragEventArgs e, out TreeNode source, out long? targetFolderId)
    {
        targetFolderId = null;
        source = (e.Data?.GetData(typeof(TreeNode)) as TreeNode)!;
        if (source == null || source.TreeView != _feedTree) return false;

        var target = _feedTree.GetNodeAt(_feedTree.PointToClient(new Point(e.X, e.Y)));
        var folderNode = target?.Tag is Feed ? target.Parent : target;
        if (source.Tag is Folder)
            for (var n = folderNode; n != null; n = n.Parent)
                if (n == source) return false; // a folder cannot move into itself
        targetFolderId = (folderNode?.Tag as Folder)?.Id;
        return true;
    }

    private void NewFolder()
    {
        if (Prompt.Show(this, "새 폴더", "폴더 이름:") is not { } name) return;
        _db.AddFolder(name, SelectedFolderId());
        RebuildFeedTree();
    }

    private void RenameSelected()
    {
        switch (_feedTree.SelectedNode?.Tag)
        {
            case Feed f when Prompt.Show(this, "이름 변경", "피드 이름:", f.Title) is { } name:
                _db.RenameFeed(f.Id, name);
                RebuildFeedTree(f.Id);
                ReloadList(true);
                break;
            case Folder d when Prompt.Show(this, "이름 변경", "폴더 이름:", d.Name) is { } name:
                _db.RenameFolder(d.Id, name);
                RebuildFeedTree();
                break;
        }
    }

    /// <summary>Feed context menu "규칙 추가": the same rule window as in the settings, with
    /// the blog fixed. A blog has one rule, so an existing one is shown and replaced.</summary>
    private void AddRuleForSelectedFeed()
    {
        if (_feedTree.SelectedNode?.Tag is not Feed feed) return;
        if (RuleDialog.Show(this, new[] { feed }, _db.GetRuleFolder(feed.Id) ?? "") is not { } rule) return;
        _db.SetRule(feed.Id, rule.Folder);
        _status.Text = $"규칙 추가됨 — '{feed.Title}'의 새 글을 {rule.Folder}에 저장합니다.";
    }

    private void ShowFeedProperties()
    {
        if (_feedTree.SelectedNode?.Tag is not Feed feed) return;
        var (total, unread) = _db.GetArticleCounts(feed.Id);
        var result = FeedPropertiesDialog.Show(this, feed, total, unread, out string title, out string xmlUrl);
        if (result == FeedPropertiesDialog.Result.Delete) // already confirmed in the dialog
        {
            _db.DeleteFeed(feed.Id);
            RemoveFeedTreeNode(_feedNodes[feed.Id]);
            return;
        }
        if (result != FeedPropertiesDialog.Result.Ok) return;
        if (title == feed.Title && xmlUrl == feed.XmlUrl) return;

        if (!Uri.TryCreate(xmlUrl, UriKind.Absolute, out var uri) || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            MessageBox.Show(this, "피드 주소는 http/https 주소여야 합니다.", _appTitle, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }
        if (_feeds.Any(f => f.Id != feed.Id && string.Equals(f.XmlUrl, xmlUrl, StringComparison.OrdinalIgnoreCase)))
        {
            MessageBox.Show(this, "같은 주소의 피드를 이미 구독 중입니다.", _appTitle, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }
        _db.UpdateFeed(feed.Id, title, xmlUrl, urlChanged: xmlUrl != feed.XmlUrl);
        RebuildFeedTree(feed.Id);
    }

    private void DeleteSelected()
    {
        var node = _feedTree.SelectedNode;
        switch (node?.Tag)
        {
            case Feed f:
                if (!Confirm($"'{f.Title}' 구독과 저장된 글을 삭제할까요?")) return;
                _db.DeleteFeed(f.Id);
                break;
            case Folder d:
                if (!Confirm($"'{d.Name}' 폴더와 그 안의 모든 피드, 저장된 글을 삭제할까요?")) return;
                _db.DeleteFolder(d.Id);
                break;
            default:
                return;
        }
        RemoveFeedTreeNode(node);
    }

    /// <summary>Removes just this node (already deleted from the database) and moves the
    /// selection to the previous sibling, else the next one, else the parent folder.</summary>
    private void RemoveFeedTreeNode(TreeNode node)
    {
        var successor = node.PrevNode ?? node.NextNode ?? node.Parent;

        foreach (var feed in FeedsUnder(node))
        {
            _feeds.Remove(feed);
            _feedNodes.Remove(feed.Id);
        }
        if (node.Tag is Folder folder) _folders.Remove(folder);
        foreach (TreeNode child in AllNodes(node.Nodes))
            if (child.Tag is Folder sub) _folders.Remove(sub);

        // Clear the selection first so the tree does not pick a node of its own on removal;
        // selecting the successor then raises AfterSelect once and reloads the article list.
        _feedTree.SelectedNode = null;
        node.Remove();
        RefreshUnread();
        if (successor != null)
        {
            _feedTree.SelectedNode = successor;
            successor.EnsureVisible();
        }
        else // the tree is empty now
        {
            _viewTree.SelectedNode = _unreadViewNode;
            ReloadList(false);
        }
    }

    private bool Confirm(string message) =>
        MessageBox.Show(this, message, _appTitle, MessageBoxButtons.OKCancel, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) == DialogResult.OK;

    // ================= article list =================

    private static Source ViewSource(string key)
    {
        DateTime today = DateTime.Today;
        int sinceWeekStart = ((int)today.DayOfWeek - (int)CultureInfo.CurrentCulture.DateTimeFormat.FirstDayOfWeek + 7) % 7;
        DateTime week = today.AddDays(-sinceWeekStart);
        DateTime month = new(today.Year, today.Month, 1);
        return key switch
        {
            "today" => new Source("오늘", null, today, null, false, null),
            "yesterday" => new Source("어제", null, today.AddDays(-1), today, false, null),
            "thisweek" => new Source("이번 주", null, week, null, false, null),
            "lastweek" => new Source("지난 주", null, week.AddDays(-7), week, false, null),
            "thismonth" => new Source("이번 달", null, month, null, false, null),
            "lastmonth" => new Source("지난 달", null, month.AddMonths(-1), month, false, null),
            "recent" => new Source("최근 2주", null, today.AddDays(-14), null, false, null),
            "unread" => new Source("읽지 않음", null, null, null, true, null),
            _ => new Source("전체 글", null, null, null, false, null),
        };
    }

    private Source FeedSource(TreeNode node)
    {
        long[] ids = FeedsUnder(node).Select(f => f.Id).ToArray();
        string caption = node.Tag is Feed f ? f.Title : ((Folder)node.Tag!).Name;
        return new Source(caption, ids, null, null, false, null);
    }

    private void Search(string query)
    {
        if (query.Length == 0) return;
        _viewTree.SelectedNode = null;
        _feedTree.SelectedNode = null;
        ShowSource(() => new Source($"검색 결과: {query}", null, null, null, false, query));
    }

    private void ShowSource(Func<Source> factory)
    {
        _sourceFactory = factory;
        ReloadList(false);
    }

    private void ReloadList(bool keepSelection)
    {
        if (_sourceFactory == null) return;
        var src = _sourceFactory();
        _articles = _db.GetArticles(src.FeedIds, src.From, src.To, src.UnreadOnly, src.Search);
        _listCaption.Text = $"{src.Caption} — {_articles.Count}개";
        PopulateList(keepSelection ? _currentArticleId : null);
    }

    private void PopulateList(long? selectId)
    {
        Comparison<Article> cmp = _sortColumn switch
        {
            0 => (a, b) => string.Compare(a.Title, b.Title, StringComparison.CurrentCultureIgnoreCase),
            1 => (a, b) => string.Compare(a.Author, b.Author, StringComparison.CurrentCultureIgnoreCase),
            2 => (a, b) => string.Compare(a.FeedTitle, b.FeedTitle, StringComparison.CurrentCultureIgnoreCase),
            4 => (a, b) => string.Compare(a.Category, b.Category, StringComparison.CurrentCultureIgnoreCase),
            _ => (a, b) => a.Published.CompareTo(b.Published),
        };
        // Tie-break on id so the order is stable.
        _articles.Sort((a, b) =>
        {
            int c = cmp(a, b);
            if (c == 0) c = a.Id.CompareTo(b.Id);
            return _sortDescending ? -c : c;
        });

        bool grouped = _sortColumn == DateColumn;
        var groups = new Dictionary<string, ListViewGroup>();
        var items = new ListViewItem[_articles.Count];
        ListViewItem? selected = null;

        _populating = true;
        _list.BeginUpdate();
        try
        {
            _list.Items.Clear();
            _list.Groups.Clear();
            _list.ShowGroups = grouped;
            for (int i = 0; i < items.Length; i++)
            {
                var a = _articles[i];
                var item = new ListViewItem(new[] { a.Title, a.Author, a.FeedTitle, a.Published.ToString("yyyy-MM-dd HH:mm"), a.Category })
                {
                    Tag = a,
                    ImageKey = "feed",
                };
                StyleItem(item);
                if (grouped)
                {
                    string key = GroupName(a.Published);
                    if (!groups.TryGetValue(key, out var group))
                    {
                        groups[key] = group = new ListViewGroup(key);
                        _list.Groups.Add(group);
                    }
                    item.Group = group;
                }
                if (a.Id == selectId) selected = item;
                items[i] = item;
            }
            _list.Items.AddRange(items);
            if (selected != null)
            {
                selected.Selected = true;
                selected.Focused = true;
                selected.EnsureVisible();
            }
        }
        finally
        {
            _list.EndUpdate();
            _populating = false;
        }
    }

    private static string GroupName(DateTime published)
    {
        DateTime today = DateTime.Today, day = published.Date;
        int sinceWeekStart = ((int)today.DayOfWeek - (int)CultureInfo.CurrentCulture.DateTimeFormat.FirstDayOfWeek + 7) % 7;
        DateTime week = today.AddDays(-sinceWeekStart);
        if (day >= today) return "오늘";
        if (day == today.AddDays(-1)) return "어제";
        if (day >= week) return day.ToString("dddd");
        if (day >= week.AddDays(-7)) return "지난 주";
        return day.ToString("yyyy년 M월");
    }

    private void StyleItem(ListViewItem item) =>
        item.Font = ((Article)item.Tag!).IsRead || _boldFont == null ? _list.Font : _boldFont;

    private IEnumerable<Article> SelectedArticles() =>
        _list.SelectedItems.Cast<ListViewItem>().Select(i => (Article)i.Tag!);

    private void SetSelectedRead(bool read)
    {
        var items = _list.SelectedItems.Cast<ListViewItem>().ToList();
        _db.SetRead(items.Select(i => ((Article)i.Tag!).Id).ToList(), read);
        foreach (var item in items)
        {
            ((Article)item.Tag!).IsRead = read;
            StyleItem(item);
        }
        RefreshUnread();
    }

    /// <summary>"읽음으로 표시" / "읽지 않음으로 표시" on a view or feed tree node: marks every post of
    /// that node, also those past the list's row limit, and updates the list in place.</summary>
    private void MarkNodeRead(TreeNode? node, bool read)
    {
        if (node == null) return;
        var src = node.TreeView == _viewTree ? ViewSource((string)node.Tag!) : FeedSource(node);
        _db.SetRead(src.FeedIds, src.From, src.To, src.UnreadOnly, src.Search, read);
        // Right-clicking selected the node, so the list shows its posts.
        foreach (var a in _articles) a.IsRead = read;
        foreach (ListViewItem item in _list.Items) StyleItem(item);
        RefreshUnread();
    }

    private void MarkListRead()
    {
        var unread = _articles.Where(a => !a.IsRead).ToList();
        if (unread.Count == 0) return;
        _db.SetRead(unread.Select(a => a.Id).ToList(), true);
        foreach (var a in unread) a.IsRead = true;
        foreach (ListViewItem item in _list.Items) StyleItem(item);
        RefreshUnread();
    }

    // ================= reading pane =================

    /// <summary>The control that shows the article body.</summary>
    private Control ArticleView => _useWebView && _web != null ? _web : _view;

    /// <summary>Reads "설정 > 일반 > 본문 뷰어" and shows the chosen viewer.</summary>
    private void ApplyViewerSetting()
    {
        bool useWebView = _db.GetSetting(SettingsDialog.ViewerSettingKey) == SettingsDialog.ViewerWebView2;
        if (useWebView && _web == null)
        {
            _web = new WebView2 { Dock = DockStyle.Fill };
            _web.KeyDown += (_, e) =>
            {
                // Keys pressed inside WebView2 do not reach ProcessCmdKey.
                if (e.KeyData == Keys.F11 || (e.KeyData == Keys.Escape && _readerOnly)) { e.Handled = true; ToggleReaderOnly(); }
            };
            _rightSplit.Panel2.Controls.Add(_web);
            _rightSplit.Panel2.Controls.SetChildIndex(_web, 0); // docked last: fills what the labels leave
            _ = InitWebAsync();
        }
        _useWebView = useWebView;
        if (_web != null) _web.Visible = useWebView;
        _view.Visible = !useWebView;
        if (useWebView) _hintPanel.Visible = false;
        ApplyWebTheme();

        // Show the current article in the viewer that is now visible.
        if (_currentArticleId is { } id && _articles.FirstOrDefault(a => a.Id == id) is { } article) Navigate(article, _db.GetContent(id));
    }

    private async Task InitWebAsync()
    {
        try
        {
            var env = await CoreWebView2Environment.CreateAsync(null, Path.Combine(Program.DataDir, "WebView2"));
            await _web!.EnsureCoreWebView2Async(env);
            var core = _web.CoreWebView2;
            // Feed content is untrusted: no scripts, and it never navigates the pane itself.
            core.Settings.IsScriptEnabled = false;
            core.Settings.AreDevToolsEnabled = false;
            core.Settings.AreDefaultScriptDialogsEnabled = false;
            _webReady = true;
            ApplyWebTheme();
            core.NavigationStarting += (_, e) =>
            {
                if (e.Uri.StartsWith("data:", StringComparison.OrdinalIgnoreCase) || e.Uri.StartsWith("about:", StringComparison.OrdinalIgnoreCase)) return;
                e.Cancel = true;
                if (e.IsUserInitiated) OpenExternal(e.Uri);
            };
            core.NewWindowRequested += (_, e) =>
            {
                e.Handled = true;
                if (e.IsUserInitiated) OpenExternal(e.Uri);
            };
            if (_pendingHtml != null) NavigateWeb(_pendingHtml);
        }
        catch (Exception ex)
        {
            _status.Text = "WebView2를 초기화하지 못했습니다: " + ex.Message;
        }
    }

    private void Navigate(Article a, string content)
    {
        if (_useWebView)
        {
            NavigateWeb(BuildHtml(a, content, fullPage: true));
            return;
        }
        _hintPanel.Visible = false; // the viewer reports on the new document
        _view.SetHtml(BuildHtml(a, content, fullPage: false), IsWebUrl(a.Link, out var uri) ? uri!.AbsoluteUri : null);
        if (_view.StartError != null) _status.Text = "TinyWebView.exe를 실행하지 못했습니다: " + _view.StartError;
    }

    private void NavigateWeb(string html)
    {
        if (!_webReady)
        {
            _pendingHtml = html;
            return;
        }
        _pendingHtml = null;
        try { _web!.NavigateToString(html); }
        catch (ArgumentException) // NavigateToString is limited to about 2 MB
        {
            _web!.NavigateToString("<p style='font-family:sans-serif'>본문이 너무 커서 표시할 수 없습니다. 브라우저에서 열어 주세요.</p>");
        }
    }

    /// <summary>The viewer told what it could not show: says so above the article, with a link that
    /// opens the post in the browser.</summary>
    private void ShowViewerHint(IReadOnlyList<string> codes)
    {
        if (_useWebView || _currentArticleId == null || codes.Count == 0)
        {
            _hintPanel.Visible = false;
            return;
        }
        var kinds = new List<string>();
        void Add(string kind) { if (!kinds.Contains(kind)) kinds.Add(kind); }
        foreach (string code in codes)
        {
            switch (code)
            {
                case "iframe" or "object": Add("임베드된 콘텐츠"); break;
                case "video" or "audio": Add("동영상·오디오"); break;
                case "svg" or "canvas": Add("SVG·캔버스 그림"); break;
                case "math": Add("수식"); break;
                case "form": Add("입력 양식"); break;
                case "image": Add("불러오지 못한 그림"); break;
            }
        }
        string text = codes.Contains("empty")
            ? "이 글의 본문을 표시하지 못했습니다. 웹 브라우저에서 읽는 것이 좋습니다."
            : kinds.Count == 0 ? "" : $"표시하지 못한 내용이 있습니다({string.Join(", ", kinds)}). 웹 브라우저에서 읽는 것이 좋습니다.";
        _hintLabel.Text = text;
        _hintPanel.Visible = text.Length > 0;
    }

    /// <summary>The address under the mouse in the viewer goes to the status bar, and what was there comes back afterwards.</summary>
    private void ShowHoverStatus(string url)
    {
        if (url.Length > 0)
        {
            if (!_hovering) _statusBeforeHover = _status.Text ?? "";
            _hovering = true;
            _status.Text = url;
        }
        else if (_hovering)
        {
            _hovering = false;
            _status.Text = _statusBeforeHover;
        }
    }

    private void OpenCurrentInBrowser()
    {
        if (_currentArticleId is { } id && _articles.FirstOrDefault(a => a.Id == id) is { } article) OpenExternal(article.Link);
    }

    private void ShowArticle(ListViewItem item)
    {
        var a = (Article)item.Tag!;
        if (_currentArticleId != a.Id)
        {
            _currentArticleId = a.Id;
            _fromLabel.Text = $"작성자: {a.Author}     블로그: {a.FeedTitle}     {a.Published:yyyy-MM-dd HH:mm}";
            _titleLabel.Text = a.Title;
            Navigate(a, _db.GetContent(a.Id));
        }
        if (!a.IsRead)
        {
            _db.SetRead(new[] { a.Id }, true);
            a.IsRead = true;
            StyleItem(item);
            RefreshUnread();
        }
    }

    /// <summary>The article as HTML. <paramref name="fullPage"/>: a whole page with its style sheet, for
    /// WebView2. Otherwise only the body; TinyWebView has the reading styles built in.</summary>
    private static string BuildHtml(Article a, string content, bool fullPage)
    {
        if (!content.Contains('<')) content = WebUtility.HtmlEncode(content).Replace("\n", "<br>");
        bool hasLink = IsWebUrl(a.Link, out var uri);
        string link = hasLink ? WebUtility.HtmlEncode(uri!.AbsoluteUri) : "";
        if (!fullPage)
        {
            return hasLink
                ? $"<div data-chrome style=\"font-size:13px;color:#666;border-bottom:1px solid #e2e2e2;padding-bottom:8px;margin-bottom:14px\">원문: <a href=\"{link}\">{link}</a></div>{content}"
                : content;
        }

        var sb = new StringBuilder("<!DOCTYPE html><html><head><meta charset=\"utf-8\">");
        if (hasLink) sb.Append("<base href=\"").Append(link).Append("\">");
        sb.Append("""
            <style>
            body { font-family: 'Segoe UI', 'Malgun Gothic', sans-serif; font-size: 15px; line-height: 1.65; margin: 14px 18px; color: #1b1b1b; overflow-wrap: break-word; }
            img, video, iframe, table { max-width: 100%; }
            img, video { height: auto; }
            pre { overflow: auto; background: #f4f4f4; padding: 10px; border-radius: 4px; }
            code { font-family: Consolas, 'D2Coding', monospace; }
            blockquote { border-left: 3px solid #ccc; margin-left: 0; padding-left: 14px; color: #555; }
            a { color: #0b57d0; }
            .src { font-size: 13px; color: #666; border-bottom: 1px solid #e2e2e2; padding-bottom: 8px; }
            :root { color-scheme: light dark; }
            @media (prefers-color-scheme: dark) {
              body { color: #e0e0e0; background: #202020; }
              pre { background: #2d2d2d; }
              blockquote { border-left-color: #555; color: #aaa; }
              a { color: #8ab4f8; }
              .src { color: #999; border-bottom-color: #444; }
            }
            </style></head><body>
            """);
        if (hasLink) sb.Append("<div class=\"src\">원문: <a href=\"").Append(link).Append("\">").Append(link).Append("</a></div>");
        return sb.Append(content).Append("</body></html>").ToString();
    }

    private static bool IsWebUrl(string? url, out Uri? uri) =>
        Uri.TryCreate(url, UriKind.Absolute, out uri) && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps);

    /// <summary>Opens a link in the default browser. Only http/https is ever handed to the shell.</summary>
    private void OpenExternal(string? url)
    {
        if (!IsWebUrl(url, out var uri)) return;
        try { Process.Start(new ProcessStartInfo(uri!.AbsoluteUri) { UseShellExecute = true }); }
        catch (Exception ex) { _status.Text = "브라우저를 열지 못했습니다: " + ex.Message; }
    }

    /// <summary>Saves the selected post to a temporary file and passes the path to uNote.</summary>
    private void OpenSelectedInNote()
    {
        if (SelectedArticles().FirstOrDefault() is not { } a) return;
        try
        {
            string path = NoteExporter.Open(a, _db.GetContent(a.Id));
            _status.Text = "uNote로 열었습니다: " + path;
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, "uNote로 열지 못했습니다.\n\n" + ex.Message, _appTitle, MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    private void OpenSelectedInBrowser()
    {
        if (SelectedArticles().FirstOrDefault() is { } a) OpenExternal(a.Link);
    }

    // ================= updating / subscribing =================

    private async Task UpdateFeedsAsync(IReadOnlyList<Feed> feeds)
    {
        // Any full update (startup, manual or automatic) restarts the 6-hour countdown.
        if (ReferenceEquals(feeds, _feeds)) _nextAutoUpdateUtc = DateTime.UtcNow + AutoUpdateInterval;
        if (_updating || feeds.Count == 0) return;
        _updating = true;
        _ruleSavedCount = 0;
        _ruleError = null;
        _updateButton.Enabled = false;
        _cts = new CancellationTokenSource();
        var ct = _cts.Token;
        int done = 0, totalNew = 0, errors = 0;
        _status.Text = $"업데이트 중... (0/{feeds.Count})";

        try
        {
            using var gate = new SemaphoreSlim(6);
            // The lambda runs on the UI thread; only the download/parse/store part is offloaded.
            var tasks = feeds.Select(async feed =>
            {
                await gate.WaitAsync(ct);
                try
                {
                    int added = 0;
                    string? error = null;
                    FetchResult? result = null;
                    try
                    {
                        (result, added) = await Task.Run(() => FetchAndStoreAsync(feed, ct), ct);
                    }
                    catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
                    catch (Exception ex)
                    {
                        error = ex is TaskCanceledException ? "응답 시간 초과" : ex.Message;
                        _db.SetFeedError(feed.Id, error);
                    }

                    if (IsDisposed) return;
                    if (result is { NotModified: false })
                    {
                        feed.ETag = result.ETag;
                        feed.LastModified = result.LastModified;
                    }
                    feed.LastError = error;
                    if (error != null) errors++;
                    totalNew += added;
                    done++;
                    _status.Text = $"업데이트 중... ({done}/{feeds.Count}) {feed.Title}";
                    if (added > 0 || error != null || _feedNodes.TryGetValue(feed.Id, out var n) && n.ImageKey == "error")
                        RefreshUnread();
                }
                finally { gate.Release(); }
            }).ToList();

            try { await Task.WhenAll(tasks); }
            catch (OperationCanceledException) { }
        }
        finally
        {
            _updating = false;
            _cts.Dispose();
            _cts = null;
        }

        if (IsDisposed) return;
        _updateButton.Enabled = true;
        _status.Text = $"업데이트 완료 ({DateTime.Now:HH:mm}) — 새 글 {totalNew}개" + (errors > 0 ? $", 오류 {errors}개" : "")
            + (_ruleSavedCount > 0 ? $", 규칙으로 저장 {_ruleSavedCount}개" : "")
            + (_ruleError != null ? $", 규칙 저장 실패 — {_ruleError}" : "");
        if (totalNew > 0) ReloadList(true);
    }

    private async Task<(FetchResult Result, int Added)> FetchAndStoreAsync(Feed feed, CancellationToken ct)
    {
        var result = await FeedFetcher.FetchAsync(feed.XmlUrl, feed.ETag, feed.LastModified, ct).ConfigureAwait(false);
        if (result.NotModified)
        {
            if (feed.LastError != null) _db.SetFeedError(feed.Id, null);
            return (result, 0);
        }
        var added = _db.InsertArticles(feed.Id, result.Feed!.Items); // already stored items are ignored
        _db.SetFeedFetched(feed.Id, result.ETag, result.LastModified);

        // Rule: save each new post of this blog as an html file. A failure here (bad folder,
        // no permission) is reported in the status bar but does not fail the feed update.
        if (added.Count > 0 && _db.GetRuleFolder(feed.Id) is { } folder)
        {
            try
            {
                foreach (var item in added)
                {
                    ArticleExporter.Save(folder, feed.Title, item);
                    Interlocked.Increment(ref _ruleSavedCount);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
            {
                _ruleError = $"{feed.Title}: {ex.Message}";
            }
        }
        return (result, added.Count);
    }

    private async Task SubscribeAsync()
    {
        long? folderId = SelectedFolderId();
        string caption = _folders.FirstOrDefault(d => d.Id == folderId) is { } folder ? $"구독 추가 — {folder.Name}" : "구독 추가";
        if (Prompt.Show(this, caption, "블로그 또는 RSS/Atom 피드 주소:") is not { } input) return;
        UseWaitCursor = true;
        _status.Text = "피드를 확인하는 중...";
        try
        {
            var (url, result) = await Task.Run(() => FeedFetcher.DiscoverAsync(input, CancellationToken.None));
            if (_feeds.Any(f => string.Equals(f.XmlUrl, url, StringComparison.OrdinalIgnoreCase)))
            {
                MessageBox.Show(this, "이미 구독 중인 피드입니다.", _appTitle, MessageBoxButtons.OK, MessageBoxIcon.Information);
                _status.Text = "";
                return;
            }
            var parsed = result.Feed!;
            long id = _db.AddFeed(parsed.Title.Length > 0 ? parsed.Title : url, url, parsed.Link.Length > 0 ? parsed.Link : null, folderId);
            int added = _db.InsertArticles(id, parsed.Items).Count;
            _db.SetFeedFetched(id, result.ETag, result.LastModified);
            RebuildFeedTree(id);
            _status.Text = $"구독 추가됨 — 글 {added}개";
        }
        catch (Exception ex)
        {
            _status.Text = "";
            MessageBox.Show(this, "구독을 추가하지 못했습니다.\n\n" + ex.Message, _appTitle, MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        finally { UseWaitCursor = false; }
    }

    // ================= self-update =================

    private bool _checkingUpdate;
    private int _ruleSavedCount;            // html files written by rules during the current update
    private volatile string? _ruleError;    // last rule failure during the current update

    /// <summary>Background check: only updates the title bar, never interrupts. Failures
    /// (offline, rate limit, ...) are ignored until the next daily check.</summary>
    private async Task CheckLatestVersionQuietlyAsync()
    {
        _nextVersionCheckUtc = DateTime.UtcNow + VersionCheckInterval;
        try
        {
            var release = await Task.Run(() => Updater.GetLatestAsync(CancellationToken.None));
            if (!IsDisposed) ShowLatestInTitle(release);
        }
        catch (Exception)
        {
        }
    }

    private void ShowLatestInTitle(ReleaseInfo? release) =>
        Text = release != null && release.Version > Updater.CurrentVersion
            ? $"{_appTitle} — 새 버전 {release.Version} 있음 (도움말 > 최신 버전 업데이트)"
            : _appTitle;

    private async Task CheckForUpdateAsync()
    {
        if (_checkingUpdate) return;
        _checkingUpdate = true;
        try
        {
            _status.Text = "최신 버전 확인 중...";
            ReleaseInfo? release;
            try
            {
                release = await Task.Run(() => Updater.GetLatestAsync(CancellationToken.None));
            }
            catch (Exception ex)
            {
                _status.Text = "";
                MessageBox.Show(this, "최신 버전을 확인하지 못했습니다.\n\n" + ex.Message, _appTitle, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            _status.Text = "";

            ShowLatestInTitle(release);
            var current = Updater.CurrentVersion;
            if (release == null)
            {
                MessageBox.Show(this, $"아직 게시된 릴리스가 없습니다.\n현재 버전: {current}", _appTitle, MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            if (release.Version <= current)
            {
                MessageBox.Show(this, $"최신 버전을 사용하고 있습니다.\n현재 버전: {current}\n최신 릴리스: {release.Version}", _appTitle, MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }

            // Cannot replace the files in place (MSIX install, read-only folder, no zip asset):
            // offer the release page instead.
            string reason = "";
            if (release.ZipUrl == null) reason = "이 릴리스에는 자동 설치용 zip 파일이 없습니다.";
            if (reason.Length > 0 || !Updater.CanSelfUpdate(out reason))
            {
                if (MessageBox.Show(this, $"새 버전 {release.Version}이 있습니다. (현재 {current})\n\n{reason}\n\n릴리스 페이지를 열까요?",
                        _appTitle, MessageBoxButtons.OKCancel, MessageBoxIcon.Information) == DialogResult.OK)
                    OpenExternal(release.PageUrl);
                return;
            }

            if (MessageBox.Show(this, $"새 버전 {release.Version}이 있습니다. (현재 {current})\n\n다운로드해 설치한 뒤 프로그램을 다시 시작할까요?",
                    _appTitle, MessageBoxButtons.OKCancel, MessageBoxIcon.Question) != DialogResult.OK) return;

            try
            {
                var progress = new Progress<string>(text => { if (!IsDisposed) _status.Text = text; });
                await Task.Run(() => Updater.DownloadAndApplyAsync(release, progress, CancellationToken.None));
            }
            catch (Exception ex)
            {
                _status.Text = "";
                MessageBox.Show(this, "업데이트하지 못했습니다. 기존 버전을 그대로 사용합니다.\n\n" + ex.Message, _appTitle, MessageBoxButtons.OK, MessageBoxIcon.Error);
                return;
            }

            // The new version starts after this instance is gone, so the two never share a WebView2.
            ShutdownGuard.RestartOnExit(Updater.Restart);
            Close();
        }
        finally { _checkingUpdate = false; }
    }

    // ================= OPML =================

    private async void ImportOpml()
    {
        using var dialog = new OpenFileDialog { Title = "OPML 가져오기", Filter = "OPML (*.opml;*.xml)|*.opml;*.xml|모든 파일 (*.*)|*.*" };
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        try
        {
            var known = _feeds.Select(f => f.Id).ToHashSet();
            var (added, skipped) = Opml.Import(dialog.FileName, _db);
            RebuildFeedTree();
            MessageBox.Show(this, $"피드 {added}개를 추가했습니다." + (skipped > 0 ? $"\n이미 구독 중인 {skipped}개는 건너뛰었습니다." : ""),
                _appTitle, MessageBoxButtons.OK, MessageBoxIcon.Information);
            await UpdateFeedsAsync(_feeds.Where(f => !known.Contains(f.Id)).ToList());
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, "OPML을 가져오지 못했습니다.\n\n" + ex.Message, _appTitle, MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    private void ExportOpml()
    {
        using var dialog = new SaveFileDialog { Title = "OPML 내보내기", Filter = "OPML (*.opml)|*.opml", FileName = "subscriptions.opml" };
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        try
        {
            Opml.Export(dialog.FileName, _db);
            _status.Text = "OPML 내보내기 완료: " + dialog.FileName;
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, "OPML을 내보내지 못했습니다.\n\n" + ex.Message, _appTitle, MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }
}
