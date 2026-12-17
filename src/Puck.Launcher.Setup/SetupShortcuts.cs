using System.Globalization;
using System.Reflection;
using System.Runtime.Versioning;
using Microsoft.Win32;

namespace Puck.Launcher.Setup;

/// <summary>The icons a player starts Puck from: on Windows the desktop, the Start menu and the list of installed programs;
/// on Linux the application menu and the desktop. Every one of them starts the stub with no arguments, so it always opens
/// the version the install selects.</summary>
public static class SetupShortcuts {
    private const string UninstallKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall";
    private const UnixFileMode Runnable = (UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute | UnixFileMode.GroupRead | UnixFileMode.OtherRead);

    /// <summary>Makes an install's icons, replacing the ones an earlier run made.</summary>
    /// <param name="installRoot">The install root.</param>
    /// <param name="name">What the icons say: <c>Puck</c>, or the test channel's name with it.</param>
    /// <param name="version">The installed version, as the list of installed programs shows it.</param>
    /// <returns>The files made.</returns>
    /// <exception cref="IOException">An icon cannot be written.</exception>
    /// <exception cref="UnauthorizedAccessException">An icon cannot be written.</exception>
    public static IReadOnlyList<string> Make(string installRoot, string name, string version) {
        if (OperatingSystem.IsWindows()) {
            var made = WindowsFiles(name: name);

            foreach (var path in made) { Link(installRoot: installRoot, name: name, path: path); }
            Register(installRoot: installRoot, name: name, version: version);
            return made;
        }
        var files = LinuxFiles(installRoot: installRoot);

        foreach (var path in files) {
            Directory.CreateDirectory(path: Path.GetDirectoryName(path: path)!);
            Puck.Confinement.AtomicFile.WriteAllBytes(bytes: System.Text.Encoding.UTF8.GetBytes(s: DesktopEntry(installRoot: installRoot, name: name)), path: path, unixCreateMode: Runnable);
        }
        return files;
    }
    /// <summary>Removes an install's icons.</summary>
    /// <param name="installRoot">The install root.</param>
    /// <param name="name">What the icons say.</param>
    public static void Remove(string installRoot, string name) {
        if (OperatingSystem.IsWindows()) {
            foreach (var path in WindowsFiles(name: name)) { File.Delete(path: path); }
            Unregister(installRoot: installRoot);
            return;
        }
        foreach (var path in LinuxFiles(installRoot: installRoot)) { File.Delete(path: path); }
    }
    /// <summary>Returns the text of the desktop entry an install is started from on Linux. SteamOS adds exactly such an entry
    /// to the Steam library.</summary>
    /// <param name="installRoot">The install root.</param>
    /// <param name="name">What the entry says.</param>
    /// <returns>The entry.</returns>
    public static string DesktopEntry(string installRoot, string name) => string.Join(separator: '\n', values: (string[])[
        "[Desktop Entry]",
        "Type=Application",
        $"Name={name}",
        "Comment=A world to walk around in",
        // Inside quotes the entry's own rules escape a quote, a backquote, a dollar and a backslash, and % starts a field.
        $"Exec=\"{string.Concat(values: SetupInstall.StubOf(installRoot: installRoot).Select(selector: static character => character switch { '"' or '`' or '$' => $"\\\\{character}", '\\' => "\\\\\\\\", '%' => "%%", _ => character.ToString() }))}\"",
        $"Path={installRoot}",
        $"Icon={Path.Combine(path1: installRoot, path2: "puck.png")}",
        "Terminal=false",
        "Categories=Game;",
        string.Empty,
    ]);
    /// <summary>The desktop entry in the application menu, which is the one Steam takes.</summary>
    /// <param name="installRoot">The install root.</param>
    /// <returns>The entry's path.</returns>
    public static string MenuEntry(string installRoot) => Path.Combine(path1: Environment.GetFolderPath(folder: Environment.SpecialFolder.LocalApplicationData, option: Environment.SpecialFolderOption.DoNotVerify), path2: "applications", path3: $"{KeyOf(installRoot: installRoot)}.desktop");

    // An install root's folder names its icons apart from another install's: player, player-test.
    private static string KeyOf(string installRoot) => $"puck-{Path.GetFileName(path: Path.TrimEndingDirectorySeparator(path: installRoot)).ToLowerInvariant()}";
    private static string[] LinuxFiles(string installRoot) {
        var menu = MenuEntry(installRoot: installRoot);
        var desktop = Environment.GetFolderPath(folder: Environment.SpecialFolder.DesktopDirectory);

        // A machine with no desktop folder (a server, a container) gets the menu entry alone.
        return (Directory.Exists(path: desktop) ? [menu, Path.Combine(path1: desktop, path2: Path.GetFileName(path: menu))] : [menu]);
    }
    private static string[] WindowsFiles(string name) => [
        Path.Combine(path1: Environment.GetFolderPath(folder: Environment.SpecialFolder.Programs), path2: $"{name}.lnk"),
        Path.Combine(path1: Environment.GetFolderPath(folder: Environment.SpecialFolder.DesktopDirectory), path2: $"{name}.lnk"),
    ];
    [SupportedOSPlatform(platformName: "windows")]
    private static void Link(string path, string installRoot, string name) {
        var type = (Type.GetTypeFromProgID(progID: "WScript.Shell") ?? throw new IOException(message: "Windows offers no way to make a shortcut (WScript.Shell is missing)"));
        var stub = SetupInstall.StubOf(installRoot: installRoot);

        try {
            var shell = Activator.CreateInstance(type: type)!;
            var link = type.InvokeMember(args: [path], binder: null, culture: CultureInfo.InvariantCulture, invokeAttr: BindingFlags.InvokeMethod, name: "CreateShortcut", target: shell)!;

            void Set(string property, object value) => link.GetType().InvokeMember(args: [value], binder: null, culture: CultureInfo.InvariantCulture, invokeAttr: BindingFlags.SetProperty, name: property, target: link);

            Set(property: "TargetPath", value: stub);
            Set(property: "WorkingDirectory", value: installRoot);
            Set(property: "IconLocation", value: $"{stub},0");
            Set(property: "Description", value: name);
            // The stub and the engine are console programs; their window starts minimized behind the game's.
            Set(property: "WindowStyle", value: 7);
            _ = link.GetType().InvokeMember(args: [], binder: null, culture: CultureInfo.InvariantCulture, invokeAttr: BindingFlags.InvokeMethod, name: "Save", target: link);
        } catch (Exception exception) when (exception is TargetInvocationException or System.Runtime.InteropServices.COMException) {
            throw new IOException(innerException: exception, message: $"{path} could not be made: {(exception.InnerException ?? exception).Message}");
        }
    }
    // A method that names the registry needs Windows' own assembly to be compiled at all, so only such methods do.
    [SupportedOSPlatform(platformName: "windows")]
    private static void Unregister(string installRoot) {
        using var installed = Registry.CurrentUser.OpenSubKey(name: UninstallKey, writable: true);

        installed?.DeleteSubKeyTree(subkey: KeyOf(installRoot: installRoot), throwOnMissingSubKey: false);
    }
    [SupportedOSPlatform(platformName: "windows")]
    private static void Register(string installRoot, string name, string version) {
        using var key = Registry.CurrentUser.CreateSubKey(subkey: $@"{UninstallKey}\{KeyOf(installRoot: installRoot)}");
        var setup = SetupInstall.InstallerOf(installRoot: installRoot);

        key.SetValue(name: "DisplayName", value: name);
        key.SetValue(name: "DisplayVersion", value: version);
        key.SetValue(name: "DisplayIcon", value: SetupInstall.StubOf(installRoot: installRoot));
        key.SetValue(name: "Publisher", value: "ByteTerrace");
        key.SetValue(name: "InstallLocation", value: installRoot);
        key.SetValue(name: "UninstallString", value: $"\"{setup}\" --uninstall");
        key.SetValue(name: "NoModify", value: 1);
        key.SetValue(name: "NoRepair", value: 1);
    }
}
