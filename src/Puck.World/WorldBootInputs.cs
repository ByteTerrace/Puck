using Puck.Abstractions;
using Puck.Abstractions.Gpu;
using Puck.Networking;
using Puck.World.Machines;
using Puck.World.Server;

namespace Puck.World;

/// <summary>
/// Everything a boot resolves before it composes its services: the loaded world, the host settings that select its
/// shape, the extensions and machine catalog it validated against, and the command-line reflections the registrations
/// read. <c>Program.cs</c> builds one from its parsed options and hands it to
/// <see cref="WorldBootComposition.AddWorldBoot"/>; the composition laws build one for a fixture world and read what
/// the same method registers.
/// </summary>
/// <param name="Extensions">The composed host extensions.</param>
/// <param name="MachineCatalog">The immutable machine catalog selected from <paramref name="Extensions"/>.</param>
/// <param name="Source">The loaded world and the path it loaded from, with its admission receipt when it has one.</param>
/// <param name="HostSettings">The resolved host settings; their presentation selects the boot shape.</param>
/// <param name="Authenticator">The federation identity door.</param>
/// <param name="StateRoot">The run's state root, which the peer identity and every other per-run file resolve under.</param>
/// <param name="Caches">The device caches the boot reads and fills, which the presentation's bake schedule opens.</param>
public sealed record WorldBootInputs(
    PuckExtensionSet Extensions,
    WorldMachineCatalog MachineCatalog,
    WorldDefinitionSource Source,
    WorldHostSettings HostSettings,
    IAuthenticator Authenticator,
    WorldStateRoot StateRoot,
    WorldCacheRoots Caches
) {
    /// <summary>Gets the capture output directory (<c>--capture-dir</c>) laid over the document's own, or
    /// <see langword="null"/> to let the document decide.</summary>
    public string? CaptureDirectory { get; init; }
    /// <summary>Gets the GPU capture tool the boot loaded before any device (<c>--capture-tool</c>), which
    /// <c>gpu.capture</c> drives, or <see langword="null"/> for none.</summary>
    public IGpuCaptureTool? CaptureTool { get; init; }
    /// <summary>Gets the physical camera and desktop sources the person allowed at launch.</summary>
    public WorldFolderTrust.LiveCapture LiveCapture { get; init; }
    /// <summary>Gets the authority namespace the remote at <see cref="ConnectEndpoint"/> must prove
    /// (<c>--authority-namespace</c> beside <c>--connect</c>), or <see langword="null"/> to expect the one the boot
    /// document declares.</summary>
    public string? ConnectAuthority { get; init; }
    /// <summary>Gets the remote authority endpoint (<c>--connect</c>) the boot world's seats join at boot, or
    /// <see langword="null"/> for a standalone authority.</summary>
    public string? ConnectEndpoint { get; init; }
    /// <summary>Gets the subject a <c>--authentication-config-file</c> connection signs as, which the boot server
    /// takes as its authority identity, or <see langword="null"/> to keep the document's own.</summary>
    public string? ConnectionSubject { get; init; }
    /// <summary>Gets whether the boot starts the local Operator control endpoint (<c>--control</c>) as the host starts,
    /// as a first console line <c>world.control start</c> would; <see langword="false"/> leaves it closed until a
    /// console line starts it.</summary>
    public bool Control { get; init; }
    /// <summary>Gets whether the windowed boot opens the machine's physical input devices (<c>--devices all</c>, the
    /// default): every gamepad, and the keyboard and mouse events the window receives. <see langword="false"/>
    /// (<c>--devices none</c>) opens no pad and drops every OS key, text and pointer event before a seat sees it;
    /// scripted input is unaffected. A headless or offscreen boot opens none either way.</summary>
    public bool PhysicalDevices { get; init; } = true;
    /// <summary>Gets the service-extension configuration (<c>--extensions-config-file</c>), or
    /// <see langword="null"/> for none.</summary>
    public WorldExtensionConfiguration? ExtensionsConfiguration { get; init; }
    /// <summary>Gets the peer identity key file (<c>--federation-key-file</c>), or <see langword="null"/> for the
    /// state root's own.</summary>
    public string? FederationKeyFile { get; init; }
    /// <summary>Gets the attestation issuer this listening authority runs (<c>--issuer-config-file</c>), which the
    /// peer door answers issuance requests with and the container disposes, or <see langword="null"/> for none.</summary>
    public WorldAttestationIssuer? Issuer { get; init; }
    /// <summary>Gets the deterministic peer stream delivery schedule (<c>--peer-jitter-ms</c> and
    /// <c>--peer-jitter-seed</c>).</summary>
    public Puck.Networking.Peers.PeerDeliverySchedule PeerDelivery { get; init; }
    /// <summary>Gets the schedule output directory (<c>--schedule-dir</c>), which also arms the document's
    /// <c>schedule</c> section, or <see langword="null"/> for a boot that runs no schedule.</summary>
    public string? ScheduleDirectory { get; init; }
    /// <summary>Gets the per-user cloud store an installed provider built from <c>--storage-config-file</c>, or
    /// <see langword="null"/> for a local-only catalog.</summary>
    public Puck.Storage.ObjectStorageTarget? StorageTarget { get; init; }
    /// <summary>Gets the <c>--user-id</c> override, or <see langword="null"/> to let the document decide.</summary>
    public string? StorageUserId { get; init; }
    /// <summary>Gets whether the headless tick host runs without pacing (<c>--unpaced</c>).</summary>
    public bool Unpaced { get; init; }
    /// <summary>Gets whether this boot belongs to the isolated scenario runner.</summary>
    public bool Scenario { get; init; }
    /// <summary>Gets the worker count the job system runs (<c>--workers</c>), the frame thread included; absent, the
    /// host's logical processor count.</summary>
    public Puck.Hosting.Jobs.JobWorkers Workers { get; init; } = new(requested: 0);
    /// <summary>Gets how much of its backend's validation the device is created with (<c>--debug-layers
    /// [basic|full]</c>); <see cref="GpuValidation.Off"/> when the flag is absent.</summary>
    public GpuValidation Validation { get; init; }
    /// <summary>Gets whether the Direct3D 12 device is created on WARP, the software rasterizer
    /// (<c>--software-gpu</c>).</summary>
    public bool Software { get; init; }
    /// <summary>Gets the optional capabilities the GPU device is created without (<c>--withhold-gpu</c>);
    /// <see cref="GpuOptionalCapabilities.None"/> when the flag is absent.</summary>
    public GpuOptionalCapabilities WithheldGpu { get; init; }
}
