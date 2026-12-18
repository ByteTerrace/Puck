using System.Buffers.Binary;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Text;

namespace Puck.Launcher.Setup;

/// <summary>Puts an install into the Steam library with its name and artwork, where the system offers a command for it:
/// SteamOS ships the one its desktop's "Add to Steam" menu runs. Steam adds the entry itself and answers nobody; the
/// installer then finds the entry in Steam's own list and lays the artwork under the id Steam gave it.</summary>
public static class SetupSteam {
    // The name SteamOS ships the command under, and the one its source has since taken.
    private static readonly string[] Commands = ["steamos-add-to-steam", "holo-add-to-steam"];
    // Steam's library art: the file each piece is laid as, after the entry's id, and the launcher file it is copied from.
    private static readonly (string Suffix, string File)[] Artwork = [("p.png", "puck-steam-portrait.png"), (".png", "puck-steam-wide.png"), ("_hero.png", "puck-steam-hero.png"), ("_logo.png", "puck-steam-logo.png")];
    // Steam writes its list within a second or two of being asked.
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(seconds: 30);

    /// <summary>Returns the system's command that adds an entry to Steam.</summary>
    /// <returns>The command, or <see langword="null"/> on a system without one.</returns>
    public static string? Offered() => (OperatingSystem.IsLinux()
        ? Commands.Select(selector: static name => Path.Combine(path1: "/usr/bin", path2: name)).FirstOrDefault(predicate: File.Exists)
        : null);
    /// <summary>Adds a desktop entry to the Steam library, once, and gives it its artwork.</summary>
    /// <param name="command">The system's command (<see cref="Offered"/>).</param>
    /// <param name="entry">The desktop entry's path.</param>
    /// <param name="name">The name the entry carries.</param>
    /// <param name="artwork">The folder that holds the artwork.</param>
    /// <param name="steam">Steam's folder, or <see langword="null"/> for the person's own.</param>
    /// <returns>What is missing, or <see langword="null"/> when Puck is in the library with its artwork.</returns>
    public static string? Add(string command, string entry, string name, string artwork, string? steam = null) {
        var users = Path.Combine(path1: (steam ?? Path.Combine(path1: Environment.GetFolderPath(folder: Environment.SpecialFolder.LocalApplicationData, option: Environment.SpecialFolderOption.DoNotVerify), path2: "Steam")), path2: "userdata");

        // An entry that stands is left as it is: a second one would show the game twice.
        if (Entries(name: name, users: users).Count == 0) {
            if (Ask(command: command, entry: entry) is { } refused) { return refused; }
            for (var asked = Stopwatch.StartNew(); ((Entries(name: name, users: users).Count == 0) && (asked.Elapsed < Patience)); Thread.Sleep(timeout: TimeSpan.FromMilliseconds(milliseconds: 500))) { }
        }

        var entries = Entries(name: name, users: users);

        if (entries.Count == 0) { return "Steam was asked to add Puck and has not listed it yet; look for it in the library, under Non-Steam"; }
        foreach (var (user, id) in entries) {
            var grid = Directory.CreateDirectory(path: Path.Combine(path1: user, path2: "config", path3: "grid")).FullName;

            foreach (var (suffix, file) in Artwork) {
                var source = Path.Combine(path1: artwork, path2: file);
                var target = Path.Combine(path1: grid, path2: string.Create(provider: CultureInfo.InvariantCulture, handler: $"{id}{suffix}"));

                // Art the person chose for themselves stays.
                if (File.Exists(path: source) && !File.Exists(path: target)) { File.Copy(destFileName: target, sourceFileName: source); }
            }
        }
        return null;
    }
    /// <summary>Reads the id Steam gave each entry of a name from a user's list of non-Steam games
    /// (<c>shortcuts.vdf</c>): a binary document in which each entry's <c>appid</c>, a little-endian number, stands before its
    /// <c>appname</c>, a string. The artwork's file names carry that number without a sign.</summary>
    /// <param name="list">The document's bytes.</param>
    /// <param name="name">The entry's name.</param>
    /// <returns>The ids.</returns>
    public static IReadOnlyList<uint> IdsOf(ReadOnlySpan<byte> list, string name) {
        var ids = new List<uint>();
        uint? id = null;

        for (var index = 0; (index < list.Length); index++) {
            if (Key(at: index, list: list, name: "appid", type: 2) is { } number && ((number + 4) <= list.Length)) {
                id = BinaryPrimitives.ReadUInt32LittleEndian(source: list[number..]);
                index = (number + 3);
            } else if (Key(at: index, list: list, name: "appname", type: 1) is { } text) {
                var end = list[text..].IndexOf(value: ((byte)0));

                if (end < 0) { break; }
                if ((id is { } found) && (Encoding.UTF8.GetString(bytes: list.Slice(length: end, start: text)) == name)) { ids.Add(item: found); }
                id = null;
                index = (text + end);
            }
        }
        return ids;
    }

    // Where a member's value starts, when a member of this type and name stands here.
    private static int? Key(ReadOnlySpan<byte> list, int at, byte type, string name) {
        var end = ((at + 1) + name.Length);

        if ((end >= list.Length) || (list[at] != type) || (list[end] != 0)) { return null; }
        return (Encoding.ASCII.GetString(bytes: list[(at + 1)..end]).Equals(comparisonType: StringComparison.OrdinalIgnoreCase, value: name) ? (end + 1) : null);
    }
    private static List<(string User, uint Id)> Entries(string users, string name) {
        var entries = new List<(string, uint)>();

        foreach (var user in (Directory.Exists(path: users) ? Directory.GetDirectories(path: users) : [])) {
            try {
                entries.AddRange(collection: IdsOf(list: File.ReadAllBytes(path: Path.Combine(path1: user, path2: "config", path3: "shortcuts.vdf")), name: name).Select(selector: id => (user, id)));
            } catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) { }
        }
        return entries;
    }
    private static string? Ask(string command, string entry) {
        try {
            using var process = Process.Start(startInfo: new ProcessStartInfo(arguments: [entry], fileName: command) { UseShellExecute = false });

            if (process is null) { return $"{command} did not start"; }
            // It hands the entry to Steam, and may stay while it starts Steam.
            return ((process.WaitForExit(timeout: Patience) && (process.ExitCode != 0)) ? $"{command} ended with exit code {process.ExitCode}" : null);
        } catch (Win32Exception exception) {
            return $"{command} could not be run: {exception.Message}";
        }
    }
}
