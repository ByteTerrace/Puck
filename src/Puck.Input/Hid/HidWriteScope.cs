using Puck.Input.Devices;

namespace Puck.Input.Hid;

/// <summary>What an opened HID device may be sent, decided by the transport that opened it. The transport enforces it on
/// every write, so a parser that asks for more changes nothing on the controller.</summary>
public enum HidWriteScope {
    /// <summary>The engine owns the controller: every output and feature report is sent.</summary>
    All = 0,
    /// <summary>Steam owns the controller: only the writes <see cref="SteamSharedWrites"/> names are sent.</summary>
    SteamShared = 1,
    /// <summary>Nothing is sent: another program owns the controller, or the node cannot be written.</summary>
    None = 2,
}
/// <summary>The one gate every transport asks before it sends a report.</summary>
public static class HidWriteScopeExtensions {
    /// <summary>Whether a feature report may be sent.</summary>
    /// <param name="scope">The device's write scope.</param>
    /// <param name="report">The report, its id byte first.</param>
    /// <returns><see langword="true"/> when <paramref name="scope"/> lets it through.</returns>
    public static bool PermitsFeatureReport(this HidWriteScope scope, ReadOnlySpan<byte> report) => scope switch {
        HidWriteScope.All => true,
        HidWriteScope.SteamShared => SteamSharedWrites.Permits(report: report),
        _ => false,
    };
    /// <summary>Whether output reports may be sent.</summary>
    /// <param name="scope">The device's write scope.</param>
    /// <returns><see langword="true"/> when the engine owns the controller.</returns>
    public static bool PermitsOutputReports(this HidWriteScope scope) => (scope == HidWriteScope.All);
}
