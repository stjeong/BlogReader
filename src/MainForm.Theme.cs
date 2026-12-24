using System.Runtime.InteropServices;
using Microsoft.Web.WebView2.Core;

namespace BlogReader;

/// <summary>
/// Follows DeskInfo's "다크 테마" setting through the two window messages DeskInfo registers:
/// <list type="bullet">
/// <item>When the main window is created it broadcasts <c>"sysnet.DeskInfo.GetCurrentTheme"</c> with its
/// HWND in wParam; DeskInfo answers with <c>"sysnet.DeskInfo.SetCurrentTheme"</c>.</item>
/// <item><c>"sysnet.DeskInfo.SetCurrentTheme"</c> (wParam 1 = dark, 0 = light) switches the theme; DeskInfo
/// also broadcasts it whenever the setting changes. Its lParam is the DeskInfo window, which
/// <see cref="DeskInfo"/> uses to register this process.</item>
/// </list>
/// The "설정 > 테마" menu picks Light, Dark or 기본; only 기본 follows DeskInfo. The choice is kept
/// in the database's settings table.
/// </summary>
public sealed partial class MainForm
{
    private static readonly uint WM_USER_GET_CURRENT_THEME = RegisterWindowMessage("sysnet.DeskInfo.GetCurrentTheme");
    private static readonly uint WM_USER_SET_CURRENT_THEME = RegisterWindowMessage("sysnet.DeskInfo.SetCurrentTheme");

    private static readonly IntPtr HWND_BROADCAST = new(0xFFFF);

    private enum ThemeMode { Light, Dark, Default }

    private const string ThemeSettingKey = "theme";
    private ThemeMode _themeMode;
    /// <summary>DeskInfo's setting from its last answer or broadcast; light until it answers.</summary>
    private bool _deskInfoDark;
    private readonly List<(ToolStripMenuItem Item, ThemeMode Mode)> _themeItems = new();

    /// <summary>"테마" with the checkable Light / Dark / 기본 items. Reads the saved choice.</summary>
    private ToolStripMenuItem BuildThemeMenu()
    {
        _themeMode = _db.GetSetting(ThemeSettingKey) switch
        {
            "light" => ThemeMode.Light,
            "dark" => ThemeMode.Dark,
            _ => ThemeMode.Default,
        };
        Theme.Dark = _themeMode == ThemeMode.Dark;

        var menu = new ToolStripMenuItem("테마(&T)");
        foreach (var (text, mode) in new[] { ("Light", ThemeMode.Light), ("Dark", ThemeMode.Dark), ("기본", ThemeMode.Default) })
        {
            var item = new ToolStripMenuItem(text) { Checked = mode == _themeMode };
            item.Click += (_, _) => SetThemeMode(mode);
            menu.DropDownItems.Add(item);
            _themeItems.Add((item, mode));
        }
        menu.DropDownItems[^1].ToolTipText = "DeskInfo의 다크 테마 설정을 따릅니다.";
        return menu;
    }

    private void SetThemeMode(ThemeMode mode)
    {
        _themeMode = mode;
        foreach (var (item, m) in _themeItems) item.Checked = m == mode;
        _db.SetSetting(ThemeSettingKey, mode switch { ThemeMode.Light => "light", ThemeMode.Dark => "dark", _ => "default" });
        UpdateTheme();
        // Ask again: DeskInfo may have started or changed since its last answer.
        if (mode == ThemeMode.Default) RequestDeskInfoTheme();
    }

    /// <summary>Switches to the theme the mode (and for 기본, DeskInfo) calls for, if it differs.</summary>
    private void UpdateTheme()
    {
        bool dark = _themeMode switch { ThemeMode.Light => false, ThemeMode.Dark => true, _ => _deskInfoDark };
        if (dark == Theme.Dark) return;
        Theme.Dark = dark;
        if (_loaded) ApplyTheme(); // otherwise OnLoad applies it
    }

    private void RequestDeskInfoTheme()
    {
        // Posted, so a busy or hung window never blocks this one.
        if (WM_USER_GET_CURRENT_THEME != 0 && IsHandleCreated) PostMessage(HWND_BROADCAST, WM_USER_GET_CURRENT_THEME, Handle, IntPtr.Zero);
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        SingleInstance.Mark(Handle);
        Theme.ApplyTitleBar(this);
        // Always asked, so switching to 기본 later shows DeskInfo's theme at once.
        RequestDeskInfoTheme();
    }

    /// <summary>Handles "SetCurrentTheme": remembers DeskInfo's setting, which only 기본 follows.
    /// Returns false for any other message.</summary>
    private bool HandleThemeMessage(ref Message m)
    {
        if (WM_USER_SET_CURRENT_THEME == 0 || (uint)m.Msg != WM_USER_SET_CURRENT_THEME) return false;
        _deskInfoDark = m.WParam != IntPtr.Zero;
        m.Result = 1;
        // Registering sends a message back: after this one is handled, not inside it.
        IntPtr deskInfoWindow = m.LParam;
        BeginInvoke(() => DeskInfo.SetWindow(deskInfoWindow));
        UpdateTheme();
        return true;
    }

    /// <summary>Applies the current theme to everything in the main window.</summary>
    private void ApplyTheme()
    {
        SuspendLayout();
        try
        {
            BackColor = Theme.Control;
            ForeColor = Theme.ControlText;
            Theme.ApplyTitleBar(this);

            foreach (var split in new[] { _mainSplit, _leftSplit, _rightSplit }) split.BackColor = Theme.Splitter;
            foreach (var tree in new[] { _viewTree, _feedTree })
            {
                tree.BackColor = Theme.Window;
                tree.ForeColor = Theme.WindowText;
                tree.LineColor = Theme.Dark ? Color.FromArgb(110, 110, 110) : Color.Black;
                Theme.ApplyNativeTheme(tree);
            }
            _list.BackColor = Theme.Window;
            _list.ForeColor = Theme.WindowText;
            Theme.ApplyNativeTheme(_list);

            foreach (var caption in new[] { _viewCaption, _feedCaption, _listCaption })
            {
                caption.BackColor = Theme.CaptionBackground;
                caption.ForeColor = Theme.CaptionText;
            }
            _fromLabel.BackColor = _titleLabel.BackColor = Theme.Window;
            _hintPanel.BackColor = _hintLabel.BackColor = _hintLink.BackColor = Theme.HintBackground;
            _hintLabel.ForeColor = Theme.WindowText;
            _hintLink.LinkColor = _hintLink.ActiveLinkColor = _hintLink.VisitedLinkColor = Theme.ByLine;
            _fromLabel.ForeColor = Theme.ByLine;
            _titleLabel.ForeColor = Theme.WindowText;

            _ribbon.BackColor = Theme.RibbonBackground;
            _searchBox.BorderStyle = Theme.Dark ? BorderStyle.FixedSingle : BorderStyle.Fixed3D; // the 3D border stays white
            _searchBox.BackColor = Theme.InputBackground;
            _searchBox.ForeColor = Theme.WindowText;
            _ribbon.Relayout(DeviceDpi); // the border style changes the box height
            _ribbon.Invalidate(true);

            Theme.ApplyTo(_menu);
            Theme.ApplyTo(_statusStrip);
            foreach (var menu in new[] { _viewTree.ContextMenuStrip, _feedTree.ContextMenuStrip, _list.ContextMenuStrip })
                if (menu != null) Theme.ApplyTo(menu);

            ApplyWebTheme();
        }
        finally { ResumeLayout(true); }
        Invalidate(true);
    }

    /// <summary>The article viewer follows the theme. TinyWebView takes the colours; the WebView2 page has
    /// light and dark styles and picks one from the preferred colour scheme. Neither needs a reload.</summary>
    private void ApplyWebTheme()
    {
        _view.SetTheme(Theme.Dark, Theme.Window, Theme.WindowText);
        if (_web == null) return;
        _web.DefaultBackgroundColor = Theme.Window;
        if (_webReady && _web.CoreWebView2 is { } core)
            core.Profile.PreferredColorScheme = Theme.Dark ? CoreWebView2PreferredColorScheme.Dark : CoreWebView2PreferredColorScheme.Light;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint RegisterWindowMessage(string name);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PostMessage(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);
}
