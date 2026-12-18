using System.Media;
using Microsoft.Win32;

namespace ShowAndTell;

/// Plays the sound chosen in Settings, each loaded once so it starts straight away.
static class Sounds
{
    private static readonly Dictionary<SendSound, SoundPlayer> Loaded = [];

    public static string Title(SendSound sound) => sound switch
    {
        SendSound.Off => "None",
        SendSound.Button => "Button",
        SendSound.Tap3 => "Tap 3",
        SendSound.Tap4 => "Tap 4",
        _ => "Tap 5",
    };

    public static void Play(SendSound sound)
    {
        if (sound == SendSound.Off) return;
        if (!Loaded.TryGetValue(sound, out var player))
        {
            var file = sound switch { SendSound.Button => "button", SendSound.Tap3 => "tap_03", SendSound.Tap4 => "tap_04", _ => "tap_05" };
            player = new SoundPlayer(typeof(Sounds).Assembly.GetManifestResourceStream($"{file}.wav"));
            player.Load();
            Loaded[sound] = player;
        }
        player.Play();
    }
}

/// Opening at login, through the current user's Run key.
static class LoginItem
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";

    public static bool IsOn
    {
        get
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKey);
            return key?.GetValue("Show & Tell") is string path && path.Contains(Environment.ProcessPath!);
        }
        set
        {
            using var key = Registry.CurrentUser.CreateSubKey(RunKey);
            if (value) key.SetValue("Show & Tell", $"\"{Environment.ProcessPath}\"");
            else key.DeleteValue("Show & Tell", throwOnMissingValue: false);
        }
    }
}
