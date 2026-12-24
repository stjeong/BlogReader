using System.Runtime.InteropServices;

namespace BlogReader;

/// <summary>
/// The colours of the light and dark theme of the main window. Controls read them when they paint;
/// <see cref="MainForm"/> re-applies them when the theme is switched. The theme follows DeskInfo's
/// "다크 테마" setting (see MainForm's theme messages); without DeskInfo it stays light.
/// </summary>
internal static class Theme
{
    public static bool Dark { get; set; }

    private static Color Pick(Color light, Color dark) => Dark ? dark : light;

    public static Color Window => Pick(SystemColors.Window, Color.FromArgb(32, 32, 32));
    public static Color WindowText => Pick(SystemColors.WindowText, Color.FromArgb(230, 230, 230));
    public static Color Control => Pick(SystemColors.Control, Color.FromArgb(43, 43, 43));
    public static Color ControlText => Pick(SystemColors.ControlText, Color.FromArgb(230, 230, 230));
    public static Color GrayText => Pick(SystemColors.GrayText, Color.FromArgb(150, 150, 150));
    public static Color Border => Pick(Color.FromArgb(210, 213, 218), Color.FromArgb(70, 70, 70));
    public static Color Splitter => Pick(SystemColors.Control, Color.FromArgb(55, 55, 55));
    public static Color InputBackground => Pick(SystemColors.Window, Color.FromArgb(51, 51, 51));

    public static Color Accent => Pick(Color.FromArgb(70, 100, 170), Color.FromArgb(110, 150, 230));
    public static Color CaptionBackground => Pick(Color.FromArgb(70, 100, 170), Color.FromArgb(48, 66, 110));
    public static Color CaptionText => Pick(Color.White, Color.FromArgb(235, 235, 235));
    public static Color HintBackground => Pick(Color.FromArgb(255, 244, 206), Color.FromArgb(67, 53, 25));
    public static Color ByLine => Pick(Color.FromArgb(40, 60, 140), Color.FromArgb(140, 175, 240));

    public static Color RibbonBackground => Pick(Color.FromArgb(245, 246, 247), Color.FromArgb(43, 43, 43));
    public static Color ButtonHover => Pick(Color.FromArgb(229, 241, 251), Color.FromArgb(62, 62, 66));
    public static Color ButtonHoverBorder => Pick(Color.FromArgb(160, 205, 245), Color.FromArgb(90, 90, 96));
    public static Color ButtonPressed => Pick(Color.FromArgb(204, 228, 247), Color.FromArgb(75, 90, 120));
    public static Color ButtonPressedBorder => Pick(Color.FromArgb(0, 120, 215), Color.FromArgb(110, 150, 230));

    private static Color MenuBackground => Color.FromArgb(43, 43, 43);  // dark theme only
    private static Color MenuHighlight => Color.FromArgb(65, 65, 65);   // dark theme only

    /// <summary>Title bar: dark or light. Needs the handle.</summary>
    public static void ApplyTitleBar(Form form)
    {
        if (!form.IsHandleCreated) return;
        int dark = Dark ? 1 : 0;
        // Fails harmlessly on Windows versions without dark title bars.
        _ = DwmSetWindowAttribute(form.Handle, DWMWA_USE_IMMERSIVE_DARK_MODE, ref dark, sizeof(int));
    }

    /// <summary>Menus, context menus and the status strip.</summary>
    public static void ApplyTo(ToolStrip strip)
    {
        if (Dark) strip.Renderer = new DarkRenderer();
        else strip.RenderMode = ToolStripRenderMode.ManagerRenderMode;
        strip.BackColor = Pick(Color.Empty, MenuBackground);
        strip.ForeColor = Pick(Color.Empty, ControlText);
    }

    /// <summary>Scroll bars, tree glyphs, selection and tooltips are drawn by Windows; this selects
    /// their light or dark look. Needs the handle.</summary>
    public static void ApplyNativeTheme(Control control)
    {
        if (!control.IsHandleCreated) return;
        // null restores the default look the control had before.
        // The list view gets the items-view look: Explorer's one draws lines between the columns.
        _ = SetWindowTheme(control.Handle, !Dark ? null : control is ListView ? "DarkMode_ItemsView" : "DarkMode_Explorer", null);
        if (control is ListView)
        {
            // Its header text stays dark there; BufferedListView recolours it.
            // The column header is a separate window with its own theme.
            IntPtr header = SendMessage(control.Handle, LVM_GETHEADER, IntPtr.Zero, IntPtr.Zero);
            if (header != IntPtr.Zero)
            {
                _ = SetWindowTheme(header, Dark ? "DarkMode_ItemsView" : null, null);
                _ = InvalidateRect(header, IntPtr.Zero, true);
            }
        }
    }

    private const int DWMWA_USE_IMMERSIVE_DARK_MODE = 20;
    private const int LVM_GETHEADER = 0x101F;

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

    [DllImport("uxtheme.dll", CharSet = CharSet.Unicode)]
    private static extern int SetWindowTheme(IntPtr hwnd, string? subAppName, string? subIdList);

    [DllImport("user32.dll")]
    private static extern IntPtr SendMessage(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool InvalidateRect(IntPtr hwnd, IntPtr rect, [MarshalAs(UnmanagedType.Bool)] bool erase);

    private sealed class DarkRenderer() : ToolStripProfessionalRenderer(new DarkColors())
    {
        protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
        {
            e.TextColor = e.Item.Enabled ? ControlText : GrayText;
            base.OnRenderItemText(e);
        }

        protected override void OnRenderToolStripBorder(ToolStripRenderEventArgs e)
        {
            // The base renderer draws a bright line along the top of a status strip.
            if (e.ToolStrip is not StatusStrip) { base.OnRenderToolStripBorder(e); return; }
            using var pen = new Pen(Border);
            e.Graphics.DrawLine(pen, 0, 0, e.ToolStrip.Width, 0);
        }

        protected override void OnRenderArrow(ToolStripArrowRenderEventArgs e)
        {
            e.ArrowColor = ControlText;
            base.OnRenderArrow(e);
        }
    }

    private sealed class DarkColors : ProfessionalColorTable
    {
        public DarkColors() => UseSystemColors = false;

        public override Color MenuStripGradientBegin => MenuBackground;
        public override Color MenuStripGradientEnd => MenuBackground;
        public override Color ToolStripDropDownBackground => MenuBackground;
        public override Color ImageMarginGradientBegin => MenuBackground;
        public override Color ImageMarginGradientMiddle => MenuBackground;
        public override Color ImageMarginGradientEnd => MenuBackground;
        public override Color MenuBorder => Border;
        public override Color MenuItemBorder => MenuHighlight;
        public override Color MenuItemSelected => MenuHighlight;
        public override Color MenuItemSelectedGradientBegin => MenuHighlight;
        public override Color MenuItemSelectedGradientEnd => MenuHighlight;
        public override Color MenuItemPressedGradientBegin => MenuHighlight;
        public override Color MenuItemPressedGradientMiddle => MenuHighlight;
        public override Color MenuItemPressedGradientEnd => MenuHighlight;
        public override Color SeparatorDark => Border;
        public override Color SeparatorLight => MenuBackground;
        public override Color StatusStripGradientBegin => MenuBackground;
        public override Color StatusStripGradientEnd => MenuBackground;
        public override Color CheckBackground => MenuHighlight;
        public override Color CheckSelectedBackground => MenuHighlight;
        public override Color CheckPressedBackground => MenuHighlight;
    }
}
