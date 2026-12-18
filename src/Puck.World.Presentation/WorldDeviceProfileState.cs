using System.Globalization;
using Puck.Abstractions.Presentation;
using Puck.Commands;
using Puck.Hosting.Jobs;
using Puck.Launcher;

namespace Puck.World;

/// <summary>Applies a world's quality preset through the render levers; implemented by the module that owns them, so the
/// presets <c>world.quality</c> writes and the table a device profile names are one path.</summary>
public interface IWorldQualityPresets {
    /// <summary>Writes a preset's levers into the live render settings.</summary>
    /// <param name="principal">The principal the lever submissions act as.</param>
    /// <param name="tier">The tier the preset is authored under.</param>
    /// <param name="preset">The preset.</param>
    /// <param name="table">The name the preset is found by again: a tier's name for a tier's preset, a device profile's
    /// for its own table (<see cref="WorldDeviceProfile.TableName"/>), which the presentation reads the preset's nested-view
    /// table by (<see cref="WorldRenderSettings.NestedTable"/>).</param>
    /// <returns>The <c>world.quality</c> echo of the settings the preset left.</returns>
    CommandResult Apply(Principal principal, QualityTier tier, WorldQualityPreset preset, string table);
}
/// <summary>What the process runs as: the device profile selected for it, how it was selected, the adapter it ran on and
/// the memory bars it applied. One per process, read by <c>world.device-profile</c> and by a benchmark's report. The
/// profile's frame bar is the rate automatic pacing holds (<see cref="PresentPacingControl.DeviceBar"/>), so the pacer, the
/// render scale's budget and every reader of the display's rate follow the device the process runs as.</summary>
/// <param name="pacing">The window's pacing, which holds the selected profile's frame bar, or <see langword="null"/>
/// where nothing paces presents.</param>
/// <param name="account">The account the profile's memory bars cap, or <see langword="null"/> for the process's own
/// (<see cref="MemoryAccount.Shared"/>).</param>
public sealed class WorldDeviceProfileState(PresentPacingControl? pacing = null, MemoryAccount? account = null) {
    private readonly MemoryAccount m_account = (account ?? MemoryAccount.Shared);
    private readonly Lock m_gate = new();

    private Selection m_current = Selection.None;
    private int m_settled;

    /// <summary>Raised once, where the authority may be written (the <c>authority</c> door <see cref="ApplyAtBoot"/>
    /// takes), when the boot's selection has settled: with what the process runs as then, the profile its device
    /// selected, the one a command named before it, or none. A window that takes the frame bar of the profile its device
    /// selects (<c>--frame-bar auto</c>) is sized here.</summary>
    public event Action<Selection>? BootSettled;

    /// <summary>One selection: a profile or none, how it came about, and what it applied.</summary>
    /// <param name="Profile">The profile's name, or <see langword="null"/> for none.</param>
    /// <param name="Source">How it was selected: <c>auto</c> (by the adapter), <c>named</c> (by <c>world.device-profile</c>
    /// or a benchmark run) or <c>none</c>.</param>
    /// <param name="Adapter">The adapter's name, or <see langword="null"/> where no device is open.</param>
    /// <param name="Table">The name of the table the profile applied (<see cref="WorldDeviceProfile.TableName"/>: its own
    /// name for a table it authors, its tier's for the world's preset), or <see langword="null"/> where it applied none.</param>
    /// <param name="DeviceMemoryBytes">The device pool's cap, or <see langword="null"/> for none.</param>
    /// <param name="HostMemoryBytes">The host pool's cap, or <see langword="null"/> for none.</param>
    public readonly record struct Selection(string? Profile, string Source, string? Adapter, string? Table, long? DeviceMemoryBytes, long? HostMemoryBytes) {
        /// <summary>Gets the selection of a process that selected nothing.</summary>
        public static Selection None { get; } = new(Profile: null, Source: "none", Adapter: null, Table: null, DeviceMemoryBytes: null, HostMemoryBytes: null);

        /// <summary>Gets the selection as one echo line body: <c>profile=… source=… adapter=… table=… device-memory-cap=…
        /// host-memory-cap=…</c>, a missing value spelled <c>none</c>.</summary>
        public string Describe() => string.Create(CultureInfo.InvariantCulture, $"profile={Profile ?? "none"} source={Source} adapter={Adapter ?? "none"} table={Table ?? "none"} device-memory-cap={Mebibytes(bytes: DeviceMemoryBytes)} host-memory-cap={Mebibytes(bytes: HostMemoryBytes)}");

        private static string Mebibytes(long? bytes) => (bytes is { } value) ? $"{(value >> 20)}MiB" : "none";
    }

    /// <summary>Gets the current selection.</summary>
    public Selection Current {
        get {
            lock (m_gate) { return m_current; }
        }
    }

    /// <summary>Applies a profile's memory bars to the process account and records the selection: each pool's budget is
    /// capped at the profile's figure, or restored to the one it derives where the profile states none.</summary>
    /// <param name="profile">The profile, or <see langword="null"/> to restore both pools.</param>
    /// <param name="source">How the profile was selected.</param>
    /// <param name="adapter">The adapter's name, or <see langword="null"/> where no device is open.</param>
    /// <param name="table">The name of the table the caller applied for the profile, or <see langword="null"/>.</param>
    /// <returns>The recorded selection.</returns>
    public Selection Apply(WorldDeviceProfile? profile, string source, string? adapter, string? table) {
        lock (m_gate) { return ApplyLocked(adapter: adapter, profile: profile, source: source, table: table); }
    }
    /// <summary>The table a selection names while its levers are being written (<see cref="Select"/>).</summary>
    public const string PendingTable = "pending";

    /// <summary>Applies the profile a boot selects by its adapter once the device has named it, unless a selection was
    /// already made, which a boot never overrides. Its memory bars apply in the call, on the frame thread before its
    /// first frame stages anything. Its table's levers are writes to the authority, which the frame may not make: they
    /// go through <see cref="Select"/>, the one door <c>world.device-profile</c> takes too, where
    /// <paramref name="authority"/> runs them, which for a looping host is the next boundary window, ahead of that
    /// window's console lines. They are never a queued console line, so no hold on a console session can delay or drop
    /// them.</summary>
    /// <param name="profile">The profile the world authors for the adapter, or <see langword="null"/> for none.</param>
    /// <param name="adapter">The adapter's name.</param>
    /// <param name="render">The world's render defaults, which hold the profile's table.</param>
    /// <param name="presets">The door the table's levers are written through, or <see langword="null"/> where no renderer
    /// is composed.</param>
    /// <param name="authority">Runs the table's lever writes where the authority may be written
    /// (<c>WorldLinkBoundary.Post</c>).</param>
    /// <param name="report">Receives the <c>world.device-profile</c> echo of what applied, or the presets' refusal, once
    /// it has; never called when a selection was already made.</param>
    /// <exception cref="ArgumentNullException"><paramref name="authority"/> or <paramref name="report"/> is
    /// <see langword="null"/>.</exception>
    public void ApplyAtBoot(WorldDeviceProfile? profile, string? adapter, WorldRenderDefaults render, IWorldQualityPresets? presets, Action<Action> authority, Action<CommandResult> report) {
        ArgumentNullException.ThrowIfNull(argument: authority);
        ArgumentNullException.ThrowIfNull(argument: report);

        bool chosen;

        lock (m_gate) {
            chosen = (m_current == Selection.None);
            if (chosen) {
                _ = ApplyLocked(adapter: adapter, profile: profile, source: "auto", table: (((profile is not null) && (presets is not null)) ? PendingTable : null));
            }
        }

        if (!chosen || (profile is null)) {
            if (chosen) {
                report(obj: new CommandResult(Output: Echo()));
            }
            authority(obj: Settle);

            return;
        }

        authority(obj: () => {
            // A selection made meanwhile (a command's, in an earlier window) stands: the boot never overrides one.
            bool superseded;

            lock (m_gate) {
                superseded = ((m_current.Source != "auto") || (m_current.Profile != profile.Name));
            }
            if (!superseded) {
                report(obj: Select(adapter: adapter, presets: presets, principal: Principal.Console, profile: profile, render: render, source: "auto"));
            }
            Settle();
        });
    }
    // Raises BootSettled once, with the selection the process runs under now.
    private void Settle() {
        if (Interlocked.Exchange(location1: ref m_settled, value: 1) == 0) {
            BootSettled?.Invoke(obj: Current);
        }
    }
    /// <summary>Applies a profile: its memory bars, then its quality table (its own, or the world's preset of its tier)
    /// through the presets where a renderer is composed. The selection reads <see cref="PendingTable"/> until the
    /// table's levers have been written, then the table's name.</summary>
    /// <param name="profile">The profile.</param>
    /// <param name="source">How it was selected.</param>
    /// <param name="adapter">The adapter's name, or <see langword="null"/> where no device is open.</param>
    /// <param name="render">The world's render defaults, which hold the profile's table.</param>
    /// <param name="principal">The principal the table's levers act as.</param>
    /// <param name="presets">The door the table's levers are written through, or <see langword="null"/>.</param>
    /// <returns>The <c>world.device-profile</c> echo, or the presets' refusal, after which the selection names no
    /// table.</returns>
    public CommandResult Select(WorldDeviceProfile profile, string source, string? adapter, WorldRenderDefaults render, Principal principal, IWorldQualityPresets? presets) {
        var preset = ((presets is null) ? null : profile.TableIn(render: render));

        _ = Apply(adapter: adapter, profile: profile, source: source, table: ((preset is null) ? null : PendingTable));
        if (preset is not { } table) {
            return new CommandResult(Output: Echo());
        }

        var result = presets!.Apply(principal: principal, preset: table, table: profile.TableName, tier: profile.Quality);

        _ = Apply(adapter: adapter, profile: profile, source: source, table: (result.IsError ? null : profile.TableName));

        return (result.IsError ? result : new CommandResult(Output: Echo()));
    }
    /// <summary>Gets the <c>world.device-profile</c> echo of the current selection.</summary>
    /// <returns>The echo line.</returns>
    public string Echo() => $"[world.device-profile: {Current.Describe()}]";

    // Under m_gate, so a boot's selection and a command's are applied one at a time and the recorded selection is the
    // one whose bars the account holds.
    private Selection ApplyLocked(WorldDeviceProfile? profile, string source, string? adapter, string? table) {
        m_account.SetDeviceBar(bytes: profile?.DeviceMemoryBytes);
        m_account.SetHostBar(bytes: profile?.HostMemoryBytes, includeAuthoring: true);

        var selection = new Selection(Profile: profile?.Name, Source: source, Adapter: adapter, Table: table, DeviceMemoryBytes: profile?.DeviceMemoryBytes, HostMemoryBytes: profile?.HostMemoryBytes);

        m_current = selection;
        // Every reading the process stamps names the profile it ran under, and automatic pacing holds its bar.
        Puck.Hosting.ReadingProvenance.HostDevice = profile?.Name;
        pacing?.SetDeviceBar(bar: ((profile is { FrameBar: { } bar }) ? new DevicePacingBar(Profile: profile.Name, Hertz: bar.Hertz) : null));

        return selection;
    }
}
