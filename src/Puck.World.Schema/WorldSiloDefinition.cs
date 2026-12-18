using System.Text.Json;

namespace Puck.World;

/// <summary>One world row's federation signing material — a P-256 PKCS#8 private-key file, host state, never
/// published inside a document. One key file per world row: a silo is a placement for many independently signed
/// world authorities, never a shared signing namespace, so two rows naming the same file recreate the single-key
/// shape this design refuses — the validator names that collision.</summary>
/// <param name="KeyFile">The path to the PKCS#8 private-key file this row signs its outbound federation claims and
/// its own door's admission challenges with.</param>
public sealed record WorldSiloFederation(string KeyFile);
/// <summary>The attestation issuer a host runs: the root key that vouches for the host's issuing keys, the sign-in
/// provider a player proves who they are to, and how long a player's issued key stays vouched for. Host state, never
/// published inside a world document. Every world the host runs trusts this root for the namespaces it vouches for,
/// and a world's own <c>admission</c> rows still decide what such an arrival is admitted as. A silo document names it
/// as <c>issuer</c>; a local World reads the same shape through <c>--issuer-config-file</c>.</summary>
/// <param name="KeyFile">The path to the root's PKCS#8 P-256 private-key file. Its public key's SHA-256 fingerprint
/// is the domain every vouched player namespace names.</param>
/// <param name="SignIn">The installed sign-in provider a player presents a credential from, and its settings.</param>
/// <param name="SubjectValiditySeconds">How long a player's issued key binding stays valid before the client asks for
/// another; at most <see cref="MaximumSubjectValiditySeconds"/>, the verifier's own ceiling.</param>
public sealed record WorldIssuerConfiguration(string KeyFile, WorldSiloExtension SignIn, int SubjectValiditySeconds = WorldIssuerConfiguration.DefaultSubjectValiditySeconds) {
    /// <summary>The issued key binding's lifetime when the configuration names none: one hour, so a sign-in the
    /// provider stops vouching for stops admitting within the hour.</summary>
    public const int DefaultSubjectValiditySeconds = 3600;
    /// <summary>The longest issued key binding a verifier accepts (<c>WorldAttestedAuthenticator</c>'s subject-binding
    /// ceiling): one day.</summary>
    public const int MaximumSubjectValiditySeconds = 86400;
}
/// <summary>One world this silo activates. Its own <c>host.authority</c> (read from its definition after load) is
/// the subject its federation key signs as — never this silo's own identity.</summary>
/// <param name="Owner">The owning identity's stable UUID.</param>
/// <param name="World">The world id under that owner's container — the grain key's own extension.</param>
/// <param name="Federation">This row's own signing key.</param>
/// <param name="Pinned">Whether this row activates at silo start and never idle-deactivates.</param>
/// <param name="Extensions">The path of this row's host-approved extension configuration
/// (<c>puck.world.extensions.v1</c>) — the same document a local World reads through <c>--extensions-config-file</c> —
/// or <see langword="null"/> when the row runs no configured operations, connections, observations, embeddings, or
/// participants. Host state, never published inside a document; no two rows share one file.</param>
/// <param name="Listen">The <c>ip:port</c> this row's door may listen on, or <see langword="null"/> for a row that
/// listens nowhere. The world document's own <c>host.listen</c> is a request: a silo reports one this row does not allow,
/// and activates the world without it.</param>
public sealed record WorldSiloWorldRow(
    Guid Owner,
    SafeName World,
    WorldSiloFederation Federation,
    bool Pinned = false,
    string? Extensions = null,
    string? Listen = null
) {
    /// <summary>Gets the key this world's checkpoint and recovery root is held under: the owner's UUID and the world id.</summary>
    public string RootKey => RootKeyOf(owner: Owner, world: World);

    /// <summary>Returns the key a world's checkpoint and recovery root is held under.</summary>
    /// <param name="owner">The owning identity's stable UUID.</param>
    /// <param name="world">The world id under that owner's container.</param>
    /// <returns>The owner's UUID in its hyphenated form, a slash and the world id.</returns>
    public static string RootKeyOf(Guid owner, SafeName world) => $"{owner:D}/{world}";
}
/// <summary>The declared door budget — a silo-document field, never a hard-coded platform constant: the document
/// declares its own limit, and a deployment lane writes a platform-derived value into it when one exists.</summary>
/// <param name="Budget">The maximum number of <see cref="WorldSiloWorldRow.Pinned"/> rows this silo may activate at
/// start.</param>
public sealed record WorldSiloDoors(int Budget);
/// <summary>Selects an installed host extension. Only that extension interprets its settings.</summary>
/// <param name="Type">The case-sensitive key in the composition root's extension registry.</param>
/// <param name="Settings">An object validated by the selected extension before host startup.</param>
public sealed record WorldSiloExtension(string Type, JsonElement Settings);
/// <summary>Orleans cluster membership for this silo.</summary>
/// <param name="Kind">The membership implementation selected at composition; this distribution supports Localhost.</param>
public sealed record WorldSiloClustering(string Kind);
/// <summary>Optional durable release gate for an officially managed silo. The owner is also the private-store object id.</summary>
/// <param name="Group">The deployment-group key in the private release store.</param>
/// <param name="Owner">The deployment-group owner's stable container UUID.</param>
/// <param name="ExpectedRelease">The exact immutable release identity this process may publish.</param>
public sealed record WorldSiloReleaseManagement(string Group, Guid Owner, string ExpectedRelease) {
    /// <summary>Enforces a closed authoritative inventory for intentional rewind. Remote federation and
    /// outbound authority claims are refused; ordinary authenticated player connections remain available.</summary>
    public bool ClosedGroupRewind { get; init; }
}
/// <summary>Deployment-owned lifecycle observation and local health configuration.</summary>
/// <param name="ShutdownSeconds">Maximum time, on the silo's clock, allowed for operator or deployment retirement, a pinned reload, or a release control request.</param>
/// <param name="HealthPort">HTTP health port; retirement requests are accepted only from loopback.</param>
/// <param name="HealthAddress">The IP address literal the health listener binds. Loopback by default, so a local silo
/// listens on no network interface; a deployment whose load balancer probes the port names its interface, or
/// <c>0.0.0.0</c> for every one, here.</param>
/// <param name="Observer">Optional installed extension supplying host retirement deadlines; absent means no external observation.</param>
/// <param name="ProgressTimeoutSeconds">Maximum age, on the silo's clock, of a completed simulation step before liveness fails; also bounds each health request.</param>
/// <param name="CheckpointTimeoutSeconds">Longest time, on the silo's clock, a row may hold state its landed checkpoint does not cover before readiness fails.</param>
/// <param name="JournalTimeoutSeconds">Maximum interval, on the silo's clock, without journal progress while appends are pending.</param>
/// <param name="JournalBacklogLimit">Maximum external mutations waiting for durable journal publication, per row.</param>
/// <param name="Telemetry">Optional installed extension the silo's logs and narration are also written to, so a host
/// that is deleted after it fails leaves its evidence behind; absent means only the process's own output.</param>
public sealed record WorldSiloLifecycle(
    int ShutdownSeconds,
    int HealthPort,
    string HealthAddress = WorldSiloLifecycle.LoopbackHealthAddress,
    WorldSiloExtension? Observer = null,
    int ProgressTimeoutSeconds = 30,
    int CheckpointTimeoutSeconds = 180,
    int JournalTimeoutSeconds = 30,
    int JournalBacklogLimit = WorldSiloLifecycle.DefaultJournalBacklogLimit,
    WorldSiloExtension? Telemetry = null
) {
    /// <summary>The outstanding external mutation limit when the deployment omits it.</summary>
    public const int DefaultJournalBacklogLimit = 1024;
    /// <summary>The health listener's default address: IPv4 loopback.</summary>
    public const string LoopbackHealthAddress = "127.0.0.1";
}
/// <summary>
/// The silo document (<c>puck.silo.configuration.v1</c>) — durable configuration for one <c>Puck.World.Silo</c> process: which
/// worlds it may activate, its declared door budget, where its checkpoints/journals/definitions live, its own
/// state directory, and its clustering membership. Loaded once at silo start (<c>--silo &lt;path&gt;</c>); nothing in
/// it is simulation state. See <see cref="WorldSiloDefinitionValidator"/> for the checks a document must pass before
/// the silo composes against it.
/// </summary>
/// <param name="Worlds">Every world this silo may activate, keyed by <see cref="WorldSiloWorldRow.World"/>.</param>
/// <param name="Doors">The declared door budget.</param>
/// <param name="Store">The checkpoint/journal/definition backend.</param>
/// <param name="StateDir">The root every activated row's container-ephemeral owned-world store resolves its own
/// directory under — the <c>--state-dir</c> counterpart.</param>
/// <param name="Clustering">Orleans cluster membership.</param>
/// <param name="Lifecycle">Optional deployment-owned host lifecycle adapter.</param>
/// <param name="Release">Optional managed release identity and private deployment-group admission binding.</param>
/// <param name="DocumentDirectory">The directory every hosted world document's relative paths (machine content, assets)
/// resolve beside, as a local World resolves them beside its document's file: the directory
/// <c>puck assemble worlds --hosted</c> wrote the composed documents into, inside the authored asset layout the image ships. A
/// relative value resolves against the silo's working directory. <see langword="null"/> gives hosted documents no
/// directory, and a relative path one authors is refused by name.</param>
/// <param name="Issuer">The attestation issuer this silo runs for players, or <see langword="null"/> when it vouches for
/// no one and admits only the keys its worlds' documents pin.</param>
public sealed record WorldSiloDefinition(
    IReadOnlyList<WorldSiloWorldRow> Worlds,
    WorldSiloDoors Doors,
    WorldSiloExtension Store,
    string StateDir,
    WorldSiloClustering Clustering,
    WorldSiloLifecycle? Lifecycle = null,
    WorldSiloReleaseManagement? Release = null,
    string? DocumentDirectory = null,
    WorldIssuerConfiguration? Issuer = null
) {
    /// <summary>The document schema tag every well-formed <c>puck.silo.configuration.v1</c> document carries.</summary>
    public const string SchemaVersion = "puck.silo.configuration.v1";

    /// <summary>Gets the document schema tag — <see cref="SchemaVersion"/> for a well-formed document.</summary>
    public string Schema { get; init; } = SchemaVersion;

    /// <summary>Returns <see cref="DocumentDirectory"/> as the silo resolves it: full, against the current working
    /// directory, and forward-slashed; <see langword="null"/> when the silo names none.</summary>
    /// <returns>The resolved directory, or <see langword="null"/>.</returns>
    public string? ResolveDocumentDirectory() => ((DocumentDirectory is { } named)
        ? Puck.Abstractions.PuckPaths.Normalize(path: Path.GetFullPath(path: named))
        : null
    );
}
