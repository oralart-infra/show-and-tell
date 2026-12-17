namespace ShowAndTell;

/// Where Show & Tell keeps its files. Apart from the capture store, so writing down an error never depends on
/// the captures having loaded.
static class AppPaths
{
    public static readonly string Folder =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Show & Tell");

    /// Its path, with the folder made if it's missing.
    public static string File(string name)
    {
        Directory.CreateDirectory(Folder);
        return Path.Combine(Folder, name);
    }

    /// Replaces a file all at once, so a crash or power cut mid-write never leaves it half written.
    public static void WriteAllText(string path, string text)
    {
        var temporary = path + ".tmp";
        System.IO.File.WriteAllText(temporary, text);
        System.IO.File.Move(temporary, path, overwrite: true);
    }

    /// Notes something unexpected in errors.txt.
    public static void LogError(Exception error) => System.IO.File.AppendAllText(File("errors.txt"), $"{DateTime.Now:s} {error}\n\n");
}
