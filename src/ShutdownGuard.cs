using System.Diagnostics;

namespace BlogReader;

/// <summary>
/// Makes sure this process really ends once the main window has closed, and starts the updated
/// program only when it does.
/// <para>Destroying the window can block forever inside Windows (seen in the text input framework:
/// DestroyWindow → msctf → CoreMessaging!AlpcConnection::PingAndWait). The process then stays behind
/// without a window. Its WebView2 windows belong to the browser process that every BlogReader with the
/// same data directory shares, which ties the input queues together, so the leftover process also keeps
/// the window of a newer one from being activated.</para>
/// </summary>
internal static class ShutdownGuard
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(5);
    private static readonly ManualResetEventSlim Finished = new();
    private static readonly object Gate = new();
    private static Action? _restart;
    private static int _armed;

    /// <summary>Runs <paramref name="restart"/> when this instance has shut down.</summary>
    public static void RestartOnExit(Action restart)
    {
        lock (Gate) _restart = restart;
    }

    /// <summary>Called when the main window has closed, before it is destroyed. If the shutdown does
    /// not reach <see cref="Finish"/> in time, the restart is done from here and the process is killed.</summary>
    public static void Arm()
    {
        if (Interlocked.Exchange(ref _armed, 1) != 0) return;
        new Thread(() =>
        {
            if (Finished.Wait(Timeout)) return;
            try { DeskInfo.Unregister(); } catch { /* about to be killed */ }
            // Not Environment.Exit: that runs shutdown code, which can block as well.
            using var self = Process.GetCurrentProcess();
            try { RunRestart(); }
            catch { /* no window left to report it in */ }
            finally { self.Kill(); }
        })
        { IsBackground = true, Name = "Shutdown guard" }.Start();
    }

    /// <summary>The normal end of the shutdown: stops the guard and does the requested restart.
    /// Throws when the program cannot be started.</summary>
    public static void Finish()
    {
        Finished.Set();
        RunRestart();
    }

    private static void RunRestart()
    {
        // Under the lock, so the guard cannot kill the process halfway through a start.
        lock (Gate)
        {
            var restart = _restart;
            _restart = null;
            restart?.Invoke();
        }
    }
}
