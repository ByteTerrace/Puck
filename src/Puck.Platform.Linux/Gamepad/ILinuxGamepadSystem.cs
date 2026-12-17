using Puck.Input.Devices;
using Puck.Input.Hid;

namespace Puck.Platform.Linux.Gamepad;

/// <summary>What the Linux gamepad sources ask of the operating system, so their rules run without it.</summary>
internal interface ILinuxGamepadSystem {
    /// <summary>Whether a controller node may have come, gone or changed its permissions since the last call. The first
    /// call answers <see langword="true"/>.</summary>
    bool TakeChange();
    /// <summary>Lists every node a gamepad can appear as, opening none.</summary>
    LinuxGamepadScan Scan();
    /// <summary>Reads a text file.</summary>
    /// <param name="path">The file.</param>
    /// <returns>Its text, or <see langword="null"/> when it cannot be read.</returns>
    string? ReadText(string path);
    /// <summary>Finds the settings file of the player who uses Steam here: the newest
    /// <c>userdata/&lt;account&gt;/config/localconfig.vdf</c>.</summary>
    /// <param name="steamDirectory">Steam's directory.</param>
    /// <returns>The file, or <see langword="null"/> when there is none.</returns>
    string? FindSteamSettings(string steamDirectory);
    /// <summary>A value that changes when a file does, without reading it.</summary>
    /// <param name="path">The file.</param>
    /// <returns>The value; zero when there is no file.</returns>
    long StampOf(string path);
    /// <summary>Opens a <c>hidraw</c> node's collection.</summary>
    /// <param name="pad">The controller.</param>
    /// <param name="lease">What the engine may do with it, for as long as it may.</param>
    /// <param name="error">The system error on failure, zero on success.</param>
    /// <returns>The device, or <see langword="null"/> if it cannot be opened now.</returns>
    IHidDevice? OpenHid(NativeGamepad pad, GamepadNodeLease lease, out int error);
    /// <summary>Opens an evdev node.</summary>
    /// <param name="pad">The controller.</param>
    /// <param name="error">The system error on failure, zero on success.</param>
    /// <returns>The device, or <see langword="null"/> if it cannot be opened now.</returns>
    IEvdevDevice? OpenEvent(EventGamepad pad, out int error);
    /// <summary>Lists the battery nodes, which can appear after the input nodes without a change in /dev.</summary>
    IReadOnlyList<LinuxPowerNode> Batteries();
    /// <summary>Reads a kernel battery.</summary>
    /// <param name="path">Its <c>/sys/class/power_supply</c> directory.</param>
    /// <returns>The battery's report.</returns>
    GamepadPower ReadBattery(string path);
}
/// <summary>The engine's hold on one <c>hidraw</c> node. The directory ends it when the rule gives the controller to
/// someone else. The old handle then takes no writes, even from a parser restoring the controller as it closes.</summary>
/// <param name="scope">What may be written now.</param>
internal sealed class GamepadNodeLease(HidWriteScope scope) {
    private volatile string? m_ended;

    /// <summary>What may be written now.</summary>
    public HidWriteScope Scope => ((m_ended is null) ? scope : HidWriteScope.None);
    /// <summary>Why the hold ended, or <see langword="null"/> while it lasts.</summary>
    public string? Ended => m_ended;

    /// <summary>Ends the hold.</summary>
    /// <param name="reason">Why.</param>
    public void End(string reason) => m_ended = reason;
}
