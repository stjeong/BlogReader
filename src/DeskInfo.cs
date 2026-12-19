using System.Diagnostics;

namespace BlogReader;

/// <summary>Tells DeskInfo, when its Start menu shortcut exists, that this process is running:
/// "DeskInfo --add-program BlogReader [pid]" at start and "DeskInfo --del-program [pid]" at exit.</summary>
public static class DeskInfo
{
    public const string ProgramName = "DeskInfo";

    /// <summary>The shortcut that registered this process, so exit deregisters with the same one.</summary>
    private static string? _shortcut;

    public static void Register()
    {
        _shortcut = StartMenu.FindShortcut(ProgramName);
        if (_shortcut != null && !Run(_shortcut, $"--add-program BlogReader {Environment.ProcessId}"))
            _shortcut = null;
    }

    public static void Unregister()
    {
        if (_shortcut == null) return;
        Run(_shortcut, $"--del-program {Environment.ProcessId}");
        _shortcut = null;
    }

    /// <summary>Starts the shortcut, which passes the arguments on to DeskInfo.exe. DeskInfo is
    /// optional: a failure is ignored.</summary>
    private static bool Run(string shortcut, string arguments)
    {
        try
        {
            using var _ = Process.Start(new ProcessStartInfo(shortcut) { UseShellExecute = true, Arguments = arguments });
            return true;
        }
        catch
        {
            return false;
        }
    }
}
