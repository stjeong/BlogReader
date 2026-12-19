using System.Runtime.InteropServices;
using Microsoft.Web.WebView2.Core;

namespace BlogReader;

/// <summary>
/// Follows DeskInfo's "다크 테마" setting through the two window messages DeskInfo registers:
/// <list type="bullet">
/// <item>When the main window is created it broadcasts <c>"sysnet.DeskInfo.GetCurrentTheme"</c> with its
/// HWND in wParam; DeskInfo answers with <c>"sysnet.DeskInfo.SetCurrentTheme"</c>.</item>
/// <item><c>"sysnet.DeskInfo.SetCurrentTheme"</c> (wParam 1 = dark, 0 = light) switches the theme; DeskInfo
/// also broadcasts it whenever the setting changes.</item>
/// </list>
/// </summary>
public sealed partial class MainForm
{
    private static readonly uint WM_USER_GET_CURRENT_THEME = RegisterWindowMessage("sysnet.DeskInfo.GetCurrentTheme");
    private static readonly uint WM_USER_SET_CURRENT_THEME = RegisterWindowMessage("sysnet.DeskInfo.SetCurrentTheme");

    private static readonly IntPtr HWND_BROADCAST = new(0xFFFF);

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        Theme.ApplyTitleBar(this);
        // Posted, so a busy or hung window never blocks the start.
        if (WM_USER_GET_CURRENT_THEME != 0) PostMessage(HWND_BROADCAST, WM_USER_GET_CURRENT_THEME, Handle, IntPtr.Zero);
    }

    /// <summary>Handles "SetCurrentTheme"; returns false for any other message.</summary>
    private bool HandleThemeMessage(ref Message m)
    {
        if (WM_USER_SET_CURRENT_THEME == 0 || (uint)m.Msg != WM_USER_SET_CURRENT_THEME) return false;
        bool dark = m.WParam != IntPtr.Zero;
        m.Result = 1;
        if (dark != Theme.Dark)
        {
            Theme.Dark = dark;
            if (_loaded) ApplyTheme(); // otherwise OnLoad applies it
        }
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

    /// <summary>The article page has light and dark styles; the WebView picks one from the preferred
    /// colour scheme, so a switch needs no reload.</summary>
    private void ApplyWebTheme()
    {
        _web.DefaultBackgroundColor = Theme.Window;
        if (_web.CoreWebView2 is { } core)
            core.Profile.PreferredColorScheme = Theme.Dark ? CoreWebView2PreferredColorScheme.Dark : CoreWebView2PreferredColorScheme.Light;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint RegisterWindowMessage(string name);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PostMessage(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);
}
