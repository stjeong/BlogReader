using System.Runtime.InteropServices;
using System.Text;

namespace BlogReader;

/// <summary>
/// Registers this process in DeskInfo's program list by sending WM_COPYDATA to the DeskInfo window
/// (the commands DeskInfo's MainForm.CopyData.cs defines):
/// <list type="bullet">
/// <item><see cref="CMD_ADD_PROGRAM"/> with <c>{ "name": "BlogReader", "pid": &lt;pid&gt; }</c> once the window is known,</item>
/// <item><see cref="CMD_DEL_PROGRAM"/> with <c>{ "pid": &lt;pid&gt; }</c> at exit.</item>
/// </list>
/// The DeskInfo window handle comes in the lParam of "sysnet.DeskInfo.SetCurrentTheme", which DeskInfo
/// sends in answer to the theme question at start and whenever its theme changes.
/// </summary>
public static class DeskInfo
{
    private const int CMD_ADD_PROGRAM = 1;
    private const int CMD_DEL_PROGRAM = 2;
    private const string ProgramName = "BlogReader";

    /// <summary>The DeskInfo window from the last theme message, or zero.</summary>
    private static IntPtr _window;
    /// <summary>The DeskInfo window this process is registered with, or zero.</summary>
    private static IntPtr _registeredWith;

    /// <summary>Called with the lParam of each "SetCurrentTheme" message: keeps the window and
    /// registers with it unless already registered there (a restarted DeskInfo has a new window).</summary>
    public static void SetWindow(IntPtr window)
    {
        if (window == IntPtr.Zero) return; // an older DeskInfo sends no handle
        _window = window;
        if (_registeredWith == window) return;
        int pid = Environment.ProcessId;
        if (Send(window, CMD_ADD_PROGRAM, $$"""{"name":"{{ProgramName}}","pid":{{pid}}}"""))
            _registeredWith = window;
    }

    /// <summary>At exit: removes this process from the DeskInfo it was registered with.</summary>
    public static void Unregister()
    {
        if (_registeredWith == IntPtr.Zero) return;
        Send(_registeredWith, CMD_DEL_PROGRAM, $$"""{"pid":{{Environment.ProcessId}}}""");
        _registeredWith = IntPtr.Zero;
    }

    /// <summary>Sends the command; true when DeskInfo answered 1 (done). DeskInfo is optional, so a
    /// missing, refusing or hung window only gives false.</summary>
    private static bool Send(IntPtr window, int command, string json)
    {
        if (!IsWindow(window)) return false;
        byte[] bytes = Encoding.UTF8.GetBytes(json);
        IntPtr buffer = Marshal.AllocHGlobal(bytes.Length);
        try
        {
            Marshal.Copy(bytes, 0, buffer, bytes.Length);
            var data = new COPYDATASTRUCT { dwData = command, cbData = bytes.Length, lpData = buffer };
            // With a timeout, so a hung DeskInfo cannot freeze the start or the exit.
            IntPtr sent = SendMessageTimeout(window, WM_COPYDATA, IntPtr.Zero, ref data, SMTO_ABORTIFHUNG, 3000, out IntPtr result);
            return sent != IntPtr.Zero && result == 1;
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    private const int WM_COPYDATA = 0x004A;
    private const int SMTO_ABORTIFHUNG = 0x0002;

    [StructLayout(LayoutKind.Sequential)]
    private struct COPYDATASTRUCT
    {
        public IntPtr dwData;
        public int cbData;
        public IntPtr lpData;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr SendMessageTimeout(IntPtr hwnd, int msg, IntPtr wParam, ref COPYDATASTRUCT lParam,
        int flags, int timeout, out IntPtr result);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindow(IntPtr hwnd);
}
