using Puck.Input.Devices;
using Puck.Input.Hid;

namespace Puck.Platform.Linux.Gamepad;

/// <summary>
/// The controllers present now and the path the <see cref="LinuxGamepadRule"/> gave each. Both Linux sources read it, on
/// their own threads and their own schedule; it looks at the device tree again only when a node or Steam's file
/// changed, so an idle look costs a few system calls.
/// </summary>
/// <remarks>A node appears before its permissions do: the kernel creates it for root, and the login manager grants it to the
/// player a moment later. A controller whose node just appeared and cannot be read yet therefore waits for
/// <see cref="SettleMilliseconds"/> before the rule settles for a lesser path.</remarks>
internal sealed class LinuxGamepadDirectory {
    /// <summary>How long a new node may go without permissions before it is taken to have none.</summary>
    public const int SettleMilliseconds = 2000;

    private readonly Action<string>? m_diagnostics;
    private readonly Dictionary<string, (int Error, bool ReadOnly)> m_openErrors = [];
    private readonly Dictionary<string, long> m_firstSeen = [];
    private readonly Lock m_gate = new();
    private readonly Dictionary<string, (NativeGamepad Pad, GamepadNodeLease Lease)> m_leases = [];
    private readonly HashSet<string> m_said = [];
    private readonly string? m_settingsPath;
    private readonly SteamInputEnvironment m_steam;
    private readonly ILinuxGamepadSystem m_system;
    private readonly TimeProvider m_time;

    private bool m_isSettling;
    private IReadOnlyDictionary<int, SteamPad> m_listing = new Dictionary<int, SteamPad>();
    private long m_listingStamp;
    private LinuxGamepadPlan m_plan = LinuxGamepadPlan.Empty;
    private LinuxGamepadScan? m_scan;
    private long m_settingsStamp;
    private SteamInputEnvironment m_steamNow;

    /// <summary>Creates a directory.</summary>
    /// <param name="system">The operating system.</param>
    /// <param name="steam">What Steam told this process.</param>
    /// <param name="time">The clock new nodes settle on.</param>
    /// <param name="diagnostics">The sink that hears each controller's path, and why one has none, once.</param>
    public LinuxGamepadDirectory(ILinuxGamepadSystem system, SteamInputEnvironment steam, TimeProvider time, Action<string>? diagnostics) {
        m_diagnostics = diagnostics;
        m_steam = steam;
        m_steamNow = steam;
        m_system = system;
        m_time = time;

        // Steam keeps its list of pads in <Steam>/config and the players' settings beside it.
        if (
            steam.IsLaunched &&
            (Path.GetDirectoryName(path: Path.GetDirectoryName(path: steam.ListingPath)) is { Length: > 0 } steamDirectory)
        ) {
            m_settingsPath = system.FindSteamSettings(steamDirectory: steamDirectory);
        }
    }

    /// <summary>Brings the plan up to date.</summary>
    /// <returns>The plan; the same instance while nothing changed.</returns>
    public LinuxGamepadPlan Refresh() {
        List<string> said = [];
        LinuxGamepadPlan plan;

        lock (m_gate) {
            var nodesChanged = (m_system.TakeChange() || (m_scan is null));
            var stamp = ((m_steam.ListingPath is { } path) ? m_system.StampOf(path: path) : 0L);
            var settingsStamp = ((m_settingsPath is { } settings) ? m_system.StampOf(path: settings) : 0L);

            if (
                !nodesChanged &&
                !m_isSettling &&
                (stamp == m_listingStamp) &&
                (settingsStamp == m_settingsStamp)
            ) {
                return m_plan;
            }

            if (settingsStamp != m_settingsStamp) {
                m_settingsStamp = settingsStamp;
                m_steamNow = m_steam.TurnedOffBy(settings: m_system.ReadText(path: m_settingsPath!));
            }

            if (stamp != m_listingStamp) {
                m_listing = SteamPadListing.Parse(text: m_system.ReadText(path: m_steam.ListingPath!));
                m_listingStamp = stamp;
            }

            if (nodesChanged || m_isSettling) {
                var isFirst = (m_scan is null);

                m_scan = Settle(scan: m_system.Scan(), isFirst: isFirst);
            }

            plan = LinuxGamepadRule.Decide(
                listing: m_listing,
                scan: m_scan!,
                steam: m_steamNow
            );
            m_plan = plan;
            RenewLeases();
            Say(said: said);
        }

        foreach (var line in said) {
            m_diagnostics?.Invoke(obj: line);
        }

        return plan;
    }
    /// <summary>Opens an evdev controller, retaining input when a writable open fails.</summary>
    public IEvdevDevice? OpenEvent(EventGamepad pad) {
        lock (m_gate) {
            if (!m_plan.Events.Contains(value: pad)) {
                return null;
            }

            var device = m_system.OpenEvent(pad: pad, error: out var error);
            var node = pad.Node;

            if ((device is null) && pad.MayWrite && node.OffersRumble && node.Access.HasFlag(flag: NodeAccess.Write)) {
                device = m_system.OpenEvent(pad: pad with { MayWrite = false }, error: out var readError);

                if (device is null) {
                    error = readError;
                }
            }

            ReportOpen(name: pad.Name, path: node.Path, error: error, readOnly: (device is not null));

            return device;
        }
    }
    /// <summary>Opens a controller the current plan reads natively.</summary>
    /// <param name="devicePath">The controller's <see cref="DevicePath"/>.</param>
    /// <returns>The device, or <see langword="null"/> if the plan no longer has it or it cannot be opened now.</returns>
    public IHidDevice? OpenNative(string devicePath) {
        lock (m_gate) {
            foreach (var pad in m_plan.Native) {
                if (DevicePath(pad: pad) == devicePath) {
                    return Open(pad: pad);
                }
            }

            return null;
        }
    }
    /// <summary>Opens the Steam Deck node beside a virtual pad.</summary>
    /// <param name="motion">The node, from the plan.</param>
    /// <returns>The link, or <see langword="null"/> if the node cannot be opened now.</returns>
    public SteamDeckMotionLink? OpenMotion(NativeGamepad motion) {
        lock (m_gate) {
            // The independent HID scan may have transferred the controller since the evdev scan read the plan.
            if (!m_plan.Events.Any(predicate: pad => (pad.Motion == motion))) {
                return null;
            }

            return ((Open(pad: motion) is { } device) ? new SteamDeckMotionLink(device: device, diagnostics: m_diagnostics) : null);
        }
    }
    /// <summary>The path that names a controller's collection to the gamepad manager: <c>/dev/hidrawN</c>, or
    /// <c>/dev/hidrawN#k</c> for its collection <c>k</c> past the first.</summary>
    public static string DevicePath(NativeGamepad pad) => ((pad.Collection == 0)
        ? pad.Node.Path
        : $"{pad.Node.Path}#{pad.Collection}"
    );

    private IHidDevice? Open(NativeGamepad pad) {
        var lease = new GamepadNodeLease(scope: pad.Scope);
        var device = m_system.OpenHid(lease: lease, pad: pad, error: out var error);

        ReportOpen(name: pad.Node.Name, path: pad.Node.Path, error: error, readOnly: false);

        if (device is not null) {
            if (m_leases.TryGetValue(key: pad.Node.Path, value: out var previous)) {
                previous.Lease.End(reason: "the controller was reopened");
            }

            m_leases[pad.Node.Path] = (pad, lease);
        }

        return device;
    }
    private void ReportOpen(string name, string path, int error, bool readOnly) {
        if (error == 0) {
            _ = m_openErrors.Remove(key: path);
        } else if (m_openErrors.GetValueOrDefault(key: path) != (error, readOnly)) {
            m_openErrors[path] = (error, readOnly);
            var failure = (readOnly ? "has no rumble: cannot write" : "cannot open");

            m_diagnostics?.Invoke(obj: $"[gamepad] {name} {failure} {path} (errno {error})");
        }
    }
    // A node the plan now reads another way, or not at all, is let go of: its reads end, and nothing the old owner still
    // sends reaches the controller.
    private void RenewLeases() {
        foreach (var (path, (held, lease)) in m_leases.ToArray()) {
            var now = (
                m_plan.Native.FirstOrDefault(predicate: pad => (pad.Node.Path == path)) ??
                m_plan.Events.Select(selector: static pad => pad.Motion).FirstOrDefault(predicate: pad => (pad?.Node.Path == path))
            );

            if (
                (now is not null) &&
                (now.Scope == held.Scope) &&
                (now.IdentityKey == held.IdentityKey) &&
                (now.Collection == held.Collection)
            ) {
                continue;
            }

            lease.End(reason: ((now is null) ? "the controller is no longer read here" : "who may write to the controller changed"));
            _ = m_leases.Remove(key: path);
        }
    }
    private void Say(List<string> said) {
        var lines = new HashSet<string>();

        foreach (var pad in m_plan.Native) {
            _ = lines.Add(item: $"[gamepad] {pad.Node.Family} is read from {DevicePath(pad: pad)} ({pad.Node.Transport.ToString().ToLowerInvariant()}, writes: {pad.Scope})");
        }

        foreach (var pad in m_plan.Events) {
            _ = lines.Add(item: $"[gamepad] {pad.Name} is read from {pad.Node.Path} ('{pad.Node.Name}'{((pad.Motion is { } motion) ? $", motion from {motion.Node.Path}" : string.Empty)})");
        }

        foreach (var notice in m_plan.Notices.Concat(second: m_plan.Withheld)) {
            _ = lines.Add(item: $"[gamepad] {notice.Controller} {notice.Reason}");
        }

        foreach (var line in lines) {
            if (!m_said.Contains(item: line)) {
                said.Add(item: line);
            }
        }

        m_said.Clear();
        m_said.UnionWith(other: lines);
    }
    private LinuxGamepadScan Settle(LinuxGamepadScan scan, bool isFirst) {
        var present = new HashSet<string>();
        var waiting = new HashSet<LinuxDeviceKey>();
        var now = m_time.GetTimestamp();

        foreach (var (path, access, device) in Nodes(scan: scan)) {
            _ = present.Add(item: path);

            // Nodes that were here before the game have whatever permissions they will get.
            if (!m_firstSeen.TryGetValue(key: path, value: out var seen)) {
                seen = (isFirst ? long.MinValue : now);
                m_firstSeen[path] = seen;
            }

            if (
                !access.HasFlag(flag: NodeAccess.Read) &&
                (seen != long.MinValue) &&
                (m_time.GetElapsedTime(endingTimestamp: now, startingTimestamp: seen) < TimeSpan.FromMilliseconds(milliseconds: SettleMilliseconds))
            ) {
                _ = waiting.Add(item: device);
            }
        }

        foreach (var path in m_firstSeen.Keys.Where(predicate: path => !present.Contains(item: path)).ToArray()) {
            _ = m_firstSeen.Remove(key: path);
        }
        m_isSettling = (waiting.Count != 0);

        if (!m_isSettling) {
            return scan;
        }

        return (scan with {
            Events = [.. scan.Events.Where(predicate: node => !waiting.Contains(item: node.Device))],
            Hid = [.. scan.Hid.Where(predicate: node => !waiting.Contains(item: node.Device))],
        });
    }
    // Only physical controllers have a fallback to defer. Steam's virtual pad establishes ownership as soon as it
    // appears, even before this user can read it.
    private static IEnumerable<(string Path, NodeAccess Access, LinuxDeviceKey Device)> Nodes(LinuxGamepadScan scan) => scan.Hid
        .Where(predicate: static node => (GamepadFamilyCatalog.HasParser(family: node.Family) && (node.FindInputCollection() >= 0)))
        .Select(selector: static node => (node.Path, node.Access, node.Device))
        .Concat(second: scan.Events
            .Where(predicate: static node => (node.IsGamepad && !node.IsSteamVirtualPad))
            .Select(selector: static node => (node.Path, node.Access, node.Device))
        );
}
