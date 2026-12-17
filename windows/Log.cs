namespace ShowAndTell;

/// What happened at each step, for checking the test app: %LOCALAPPDATA%\Show & Tell\log.txt.
static class Log
{
    private static readonly string Folder =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Show & Tell");

    public static void Write(string message)
    {
        Directory.CreateDirectory(Folder);
        File.AppendAllText(Path.Combine(Folder, "log.txt"), $"{DateTime.Now:HH:mm:ss.fff} {message}\n");
    }
}
