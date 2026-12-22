using System.Text;

namespace BlogReader;

internal static class Program
{
    /// <summary>Holds the SQLite database and the WebView2 profile: %LOCALAPPDATA%\BlogReader,
    /// or the directory named by the BLOGREADER_DATA environment variable.</summary>
    public static string DataDir { get; } =
        Environment.GetEnvironmentVariable("BLOGREADER_DATA") is { Length: > 0 } custom
            ? Path.GetFullPath(custom)
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "BlogReader");

    /// <summary>The application icon (app.ico), with all its sizes.</summary>
    public static Icon AppIcon { get; } = LoadIcon();

    private static Icon LoadIcon()
    {
        using var stream = typeof(Program).Assembly.GetManifestResourceStream("app.ico")!;
        return new Icon(stream);
    }

    [STAThread]
    private static void Main()
    {
        ApplicationConfiguration.Initialize();
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance); // euc-kr 등 레거시 인코딩 피드용
        if (!SingleInstance.TryAcquire()) return; // the running instance is in front now
        Directory.CreateDirectory(DataDir);
        Updater.CleanupLeftovers();

        try
        {
            using var db = new Database(Path.Combine(DataDir, "blogreader.db"));
            Application.Run(new MainForm(db));
        }
        finally
        {
            DeskInfo.Unregister();
            SingleInstance.Release(); // before the new version is started
        }

        try { ShutdownGuard.Finish(); } // starts the new version after an update
        catch (Exception ex)
        {
            MessageBox.Show("새 버전을 설치했지만 다시 시작하지 못했습니다. 프로그램을 직접 다시 실행해 주세요.\n\n" + ex.Message,
                "BlogReader", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }
}
