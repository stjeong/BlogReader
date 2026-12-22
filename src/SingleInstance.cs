using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

namespace BlogReader;

/// <summary>
/// Lets only one BlogReader run per data directory. A second start brings the window of the running
/// one to the front and ends.
/// </summary>
internal static class SingleInstance
{
    /// <summary>How long a start waits for an instance that holds the lock but shows no window: one
    /// that is still starting, or one that is shutting down (<see cref="ShutdownGuard"/> ends a hung
    /// shutdown after 5 seconds, and an update starts the new version while the old one still runs).</summary>
    private static readonly TimeSpan WaitForOther = TimeSpan.FromSeconds(15);

    // The same name for the mutex and for the property that marks the main window.
    private static readonly string Name = "BlogReader." + Convert.ToHexString(
        SHA256.HashData(Encoding.UTF8.GetBytes(Program.DataDir.ToUpperInvariant())), 0, 8);

    private static Mutex? _mutex;

    /// <summary>True when this process is the only instance and may run. False when another one is
    /// running; its window has then been brought to the front, if it has one.
    /// Call <see cref="Release"/> on the same thread.</summary>
    public static bool TryAcquire()
    {
        var mutex = new Mutex(false, @"Local\" + Name);
        var deadline = Environment.TickCount64 + (long)WaitForOther.TotalMilliseconds;
        while (true)
        {
            bool owned;
            try { owned = mutex.WaitOne(0); }
            catch (AbandonedMutexException) { owned = true; } // the other instance was killed
            if (owned)
            {
                _mutex = mutex;
                return true;
            }

            if (FindMainWindow() is var window && window != IntPtr.Zero)
            {
                Activate(window);
                break;
            }
            if (Environment.TickCount64 >= deadline) break;
            Thread.Sleep(200);
        }
        mutex.Dispose();
        return false;
    }

    /// <summary>Lets the next instance start. Needed before an update starts the new version.</summary>
    public static void Release()
    {
        if (Interlocked.Exchange(ref _mutex, null) is not { } mutex) return;
        try { mutex.ReleaseMutex(); } catch (ApplicationException) { /* not owned by this thread */ }
        mutex.Dispose();
    }

    /// <summary>Marks <paramref name="window"/> as the main window that a second start activates.</summary>
    public static void Mark(IntPtr window) => SetProp(window, Name, 1);

    /// <summary>Removes the mark, so that a window that is closing is not activated.</summary>
    public static void Unmark(IntPtr window) => RemoveProp(window, Name);

    private static IntPtr FindMainWindow()
    {
        var found = IntPtr.Zero;
        EnumWindows((hwnd, _) =>
        {
            if (GetProp(hwnd, Name) == IntPtr.Zero || !IsWindowVisible(hwnd)) return true;
            found = hwnd;
            return false;
        }, IntPtr.Zero);
        return found;
    }

    private static void Activate(IntPtr window)
    {
        if (IsIconic(window)) ShowWindow(window, SW_RESTORE);
        // With a dialog open the main window is disabled; the dialog is the window to activate.
        var popup = GetLastActivePopup(window);
        SetForegroundWindow(popup != IntPtr.Zero && IsWindowVisible(popup) ? popup : window);
    }

    private const int SW_RESTORE = 9;

    private delegate bool EnumWindowsProc(IntPtr hwnd, IntPtr lParam);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumWindows(EnumWindowsProc callback, IntPtr lParam);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetProp(IntPtr hwnd, string name, IntPtr data);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr GetProp(IntPtr hwnd, string name);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr RemoveProp(IntPtr hwnd, string name);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindowVisible(IntPtr hwnd);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsIconic(IntPtr hwnd);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ShowWindow(IntPtr hwnd, int command);

    [DllImport("user32.dll")]
    private static extern IntPtr GetLastActivePopup(IntPtr hwnd);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetForegroundWindow(IntPtr hwnd);
}
