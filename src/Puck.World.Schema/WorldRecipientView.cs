using Puck.Commands;
using Puck.World.Protocol;

namespace Puck.World;

/// <summary>A stateless capability for a recipient's live document. Its ceiling and live Observe admission apply
/// to every read. Delivery history belongs exclusively to a <see cref="WorldDeliveryCursor"/>.</summary>
public sealed partial class WorldRecipientView(Func<WorldDefinition> definition, Func<StateArena> arena, Principal? recipient,
    WorldDisclosureTier ceiling, Func<bool> observes, WorldDisclosureImages images, string authority,
    Func<ArenaTime> time, Func<bool>? operates = null, Func<bool>? readsDocument = null,
    Func<Puck.Abstractions.Machines.IMachineValidationCatalog?>? machines = null) : IWorldFieldDisclosure {
    internal WorldDefinition Source => definition();
    /// <summary>Gets the host's machine vocabulary, whose provider descriptors say which machine configuration fields
    /// name a state row, or <see langword="null"/> when the host carries none.</summary>
    public Puck.Abstractions.Machines.IMachineValidationCatalog? MachineCatalog => machines?.Invoke();
    // Whether the recipient's read door hands it a replica document now: a guard over the document is a read of it,
    // so a write capability answers one only for a recipient that is delivered what the guard hashes.
    internal bool ReadsDocument => readsDocument?.Invoke() != false;
    internal StateArena Arena => arena();
    internal Principal? Recipient => recipient;
    internal string Authority => authority;
    internal WorldDisclosureImages Images => images;
    internal ArenaTime Time => time();
    internal bool Unrestricted => (m_holds > 0) ? m_heldUnrestricted : (operates?.Invoke() == true);
    // Inside an admission hold (Admit) the live admission and authority answers are read once and pinned, so a
    // delivery that asks about every row of a document asks the recipient's admission once instead of once a row.
    private int m_holds;
    private bool m_heldObserves;
    private bool m_heldUnrestricted;
    /// <summary>Pins the view's live admission (<see cref="Observes"/>) and authority answers for one delivery: until
    /// the returned hold is disposed, every read answers what they answered when the outermost hold opened. Holds
    /// nest. A delivery opens one around everything it reads on the thread that steps the world, where nothing that
    /// decides admission can change mid-delivery.</summary>
    /// <returns>The hold, which releases the pin when disposed.</returns>
    public AdmissionHold Admit() {
        if (m_holds == 0) {
            m_heldObserves = observes() && (ceiling != WorldDisclosureTier.Frames);
            m_heldUnrestricted = (operates?.Invoke() == true);
        }
        m_holds++;
        return new AdmissionHold(view: this);
    }
    /// <summary>One delivery's pin of a view's admission (<see cref="Admit"/>).</summary>
    public readonly struct AdmissionHold(WorldRecipientView view) : IDisposable {
        /// <summary>Releases the pin.</summary>
        public void Dispose() => view.m_holds--;
    }
    internal WorldStateDisclosure.Observer Observer => ObserverAs(unrestricted: Unrestricted);
    // The observer for an answer of Unrestricted the caller already read: one that asks about many rows at one instant
    // asks the grant table once instead of once a row.
    internal WorldStateDisclosure.Observer ObserverAs(bool unrestricted) => new(Arena, recipient, unrestricted, m_recipientName ??= recipient?.Describe());
    private static readonly WorldWithheldRow WithheldWhole = new(0, HiddenCells.Omit, WholeRow: true);
    // The recipient's canonical token, formatted once for every policy check this view makes.
    private string? m_recipientName;
    // The last audience key Images composed for this view, reused while the policies it reads answer the same.
    internal string? AudienceKey { get; set; }
    internal StateArena? AudienceArena { get; set; }
    internal long AudiencePolicyGeneration { get; set; } = -1L;
    internal ulong AudienceReaderVersions { get; set; }
    internal char AudienceCeilingKey { get; set; }
    internal bool AudienceUnrestricted { get; set; }

    /// <summary>The admission tier; no operation can raise it.</summary>
    public WorldDisclosureTier Ceiling => ceiling;
    /// <summary>Whether the capability currently discloses a document.</summary>
    public bool Observes => (m_holds > 0) ? m_heldObserves : (observes() && (ceiling != WorldDisclosureTier.Frames));
    /// <summary>The live body policy and the recipient's authority-assigned body, when embodied.</summary>
    public WorldSinkDisclosure Bodies => Observes
        ? new(Source.Population.ObserverDisclosure, recipient is { Kind: PrincipalKind.Seat or PrincipalKind.Peer } body ? body.Index : -1)
        : new(WithheldBodies, -1);
    private static readonly WorldObserverDisclosure WithheldBodies = new(Mode: WorldObserverDisclosureMode.SelfOnly);
    /// <summary>Gets the recipient's disclosure class now (<see cref="WorldDisclosureClass"/>): what decides its
    /// replica stream's composition, read from this view's own answers, or <see langword="null"/> for a view that
    /// observes nothing or below <see cref="WorldDisclosureTier.Replica"/>, whose stream is its own.</summary>
    public WorldDisclosureClass? DisclosureClass {
        get {
            if (!Observes || (ceiling != WorldDisclosureTier.Replica)) { return null; }

            // The audience is taken first: it brings the store's policies current, whose generation the key is spelled in.
            var audience = images.Audience(this).Text;
            var policies = images.PolicyGeneration;
            var bodies = Bodies;

            // The class answered last, while every answer it was made from stands, so a steady stream allocates none.
            return ((m_class is { } held) && held.Holds(store: images, policies: policies, audience: audience, bodies: bodies))
                ? held
                : (m_class = new WorldDisclosureClass(store: images, policies: policies, audience: audience, bodies: bodies));
        }
    }
    private WorldDisclosureClass? m_class;

    /// <summary>The document the recipient may hold at its ceiling.</summary>
    public WorldDefinition Definition {
        get {
            if (!Observes) { return WorldProjection.Undisclosed; }
            if (ceiling == WorldDisclosureTier.Replica) { return images.Definition(this); }
            var projection = Project();
            return WorldProjection.TryToDefinition(projection!, out var hydrated, out var reason)
                ? hydrated : throw new InvalidOperationException(reason);
        }
    }
    /// <summary>Gets the render section of the document the recipient may hold (<see cref="Definition"/>), read without
    /// composing that document: a replica's disclosure recomposes only its state rows and placements, so its render
    /// section is the source's.</summary>
    public WorldRenderDefaults Render => (Observes && (ceiling == WorldDisclosureTier.Replica)) ? Source.Render : Definition.Render;
    /// <summary>Whether the declaration can withhold any member of this row.</summary>
    public bool ReadsWhole(int row) => Includes(row) && Observer.ReadsWhole(row);
    /// <summary>Whether a named row is carried whole at this ceiling.</summary>
    public bool ReadsWhole(string row) => Arena.Catalog.TryResolve(StateLane.Document, row, out var handle) && ReadsWhole(handle.Ordinal);
    /// <summary>Resolves a document row's name to its catalog ordinal, so a caller asking about many of its cells
    /// resolves it once.</summary>
    /// <param name="row">The row's name.</param>
    /// <param name="ordinal">The row's catalog ordinal, or -1 when the store declares no such row.</param>
    /// <returns><see langword="true"/> when the row resolves.</returns>
    public bool TryResolveRow(string row, out int ordinal) {
        var resolved = Arena.Catalog.TryResolve(StateLane.Document, row, out var handle);

        ordinal = (resolved ? handle.Ordinal : -1);
        return resolved;
    }
    /// <summary>Gets the content identity of the scene inputs a replica stream through this view is handed now: the
    /// disclosed document less its state rows, and for each row a scene reads (<see cref="WorldSceneInputs"/> and the
    /// rows the placements read) whether this view reads it whole and otherwise its image. Two views with equal
    /// identities are handed the same scene inputs, body redaction aside, which the snapshot's body table carries
    /// under the world's observer disclosure. A row no scene reads never moves it. Read on the thread that steps the
    /// world; <see langword="null"/> for a view that does not observe at <see cref="WorldDisclosureTier.Replica"/>.</summary>
    public Puck.Assets.ContentPin? SceneIdentity => (Observes && (ceiling == WorldDisclosureTier.Replica)) ? images.SceneIdentity(this) : null;
    /// <summary>Returns whether another view of the same world is disclosed exactly what this one is, whatever either's
    /// ceiling above <see cref="WorldDisclosureTier.Frames"/>: both observe, and every disclosure policy the world holds,
    /// and whether the recipient reads unrestricted, answer both alike (the audience key less its ceiling). A projection
    /// composed for one is then the projection of the other's disclosed document. Body redaction is not part of the
    /// answer: <see cref="Bodies"/> carries it. Read on the thread that steps the world.</summary>
    /// <param name="other">The other view.</param>
    /// <returns><see langword="true"/> when both views observe one world and its policies answer them alike.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="other"/> is <see langword="null"/>.</exception>
    public bool DisclosesAlike(WorldRecipientView other) {
        ArgumentNullException.ThrowIfNull(argument: other);
        if (!ReferenceEquals(images, other.Images) || !Observes || !other.Observes) { return false; }
        var mine = images.Audience(this).Text;
        var theirs = images.Audience(other).Text;
        return mine.AsSpan(start: 1).SequenceEqual(other: theirs.AsSpan(start: 1));
    }
    /// <summary>Gets the first row a scene reads that this view does not read whole, by name, or <see langword="null"/>
    /// when it reads every one whole: an operator's account of why a stream's scene differs from a whole reader's.</summary>
    public string? FirstSceneRowWithheld => Observes ? images.FirstSceneRowWithheld(this) : null;
    /// <summary>Gets whether this view reads whole every row a scene reads by name (<see cref="WorldSceneInputs"/>), so
    /// its scene differs from a whole reader's at most in the placements its disclosure varies
    /// (<see cref="WorldPlacementAudiences.Varies"/>): the rows its placements alone read are the only ones it may be
    /// withheld. <see langword="false"/> for a view that does not observe at <see cref="WorldDisclosureTier.Replica"/>.</summary>
    public bool ReadsSceneInputsWhole => (Observes && (ceiling == WorldDisclosureTier.Replica)) && images.ReadsSceneInputsWhole(this);
    /// <summary>Admits a transient derived from a whole row under a stable audience.</summary>
    /// <param name="row">The row's catalog ordinal.</param>
    /// <returns><see langword="true"/> when the row is carried whole at this ceiling and no audience on its path
    /// follows another row's members.</returns>
    public bool ReadsCueDependency(int row) => ReadsWhole(row) && (Unrestricted || ReadsUnderStableAudience(row));
    /// <summary>Admits a transient derived from the physical field regions: every field row of every region, and every
    /// row a region's travel resistance reads, is read whole under a stable audience, as the field projection carries
    /// a field only when its row reads whole.</summary>
    /// <returns><see langword="true"/> when the recipient reads every field region whole.</returns>
    public bool ReadsEveryFieldRegion() {
        if (!Observes) { return false; }
        if (Unrestricted) { return true; }
        var arena = Arena;
        var observer = Observer;
        bool Reads(string name) => arena.Catalog.TryResolve(StateLane.Document, name, out var handle) &&
            observer.ReadsWhole(handle.Ordinal) && ReadsUnderStableAudience(handle.Ordinal);
        foreach (var region in Source.FieldRegions) {
            foreach (var field in region.Fields) {
                if (!Reads(field.Name)) { return false; }
            }
            if (region.TravelResistance?.Row is { } resistance && !Reads(resistance)) { return false; }
        }
        return true;
    }
    /// <summary>Admits a transient derived from a screen's machine memory: the recipient holds the machine (the replica
    /// document carries machines; a presentation projection does not) and reads whole every row the machine's memory
    /// bindings exchange with its hardware.</summary>
    /// <param name="screen">The screen index.</param>
    /// <returns><see langword="true"/> when the recipient holds the screen's machine and every bound row.</returns>
    public bool HoldsMachine(int screen) {
        if (!Observes) { return false; }
        if (Unrestricted) { return true; }
        if (ceiling != WorldDisclosureTier.Replica) { return false; }
        var source = Source;
        var row = WorldScreen.Find(index: screen, screens: source.Screens);
        if ((row?.Source is not WorldScreenSource.Machine machineSource) ||
            (WorldDefinitionRows.FindMachine(source.Machines, machineSource.Instance) is not { } machine)) { return false; }
        foreach (var binding in machine.Memory ?? []) {
            if ((binding?.Row is { } bound) &&
                !(Arena.Catalog.TryResolve(StateLane.Document, bound, out var handle) && ReadsCueDependency(handle.Ordinal))) { return false; }
        }
        return true;
    }
    // Whether no audience on the row's path follows another row's members, which a transient cannot track as they move.
    private bool ReadsUnderStableAudience(int row) {
        var arena = Arena;
        if (arena.Rows[row].Visibility?.ReadersFrom is not null) { return false; }
        foreach (var zone in arena.Catalog.ContainingZones(row)) {
            if (arena.Rows[zone].Visibility?.ReadersFrom is not null) { return false; }
        }
        return true;
    }
    /// <summary>The policy's withheld metadata, never an undisclosed member count. A view that does not observe
    /// withholds every name whole, declared or not, so its answer never tells which rows exist.</summary>
    public WorldWithheldRow? Withheld(string row) {
        if (!Observes) { return WithheldWhole; }
        if (!Arena.Catalog.TryResolve(StateLane.Document, row, out var handle) || ReadsWhole(handle.Ordinal)) { return null; }
        var observation = Image(handle.Ordinal).Observation;
        return new WorldWithheldRow(observation?.HiddenCount ?? 0,
            observation is null ? HiddenCells.Omit : Arena.Rows[handle.Ordinal].Visibility?.Hidden ?? HiddenCells.Omit,
            observation is null);
    }
    /// <summary>Whether this cell is disclosed; absent and withheld cells answer alike.</summary>
    public bool Discloses(int row, string? key) => Includes(row) && Observer.Discloses(row, key);
    /// <summary>Resolves a named row inside the capability, exposing no arena.</summary>
    public bool Discloses(string row, string? key) => Arena.Catalog.TryResolve(StateLane.Document, row, out var handle) && Discloses(handle.Ordinal, key);
    // Whether the row's content reaches the recipient at its ceiling as rows do: every row at a replica, and below it a
    // presented row and every row that can withhold, whether by its own policy, a cell policy or a containing zone's. A
    // row restricted only by its zone is a restricted row like any other: what is dealt, varied or sized from it reaches
    // a presentation recipient, so its image, the recipient's document identity and its stream's cuts follow it.
    internal bool Includes(int row) => Observes && (ceiling == WorldDisclosureTier.Replica ||
        (Arena.Rows[row].HostOwned || Arena.Rows[row].Visibility is not null || Arena.DeclaresCellVisibility(row) || ZoneRestricted(row) ||
        images.Presented(Source).Contains(Arena.Rows[row].Name.Value)));
    // Whether nothing on the row's path can withhold a member from the recipient, whatever its ceiling carries of the row:
    // a delivery cursor holds such a row whole, so a row that stops crossing (a zone removed from a row nobody presents)
    // is no loss. At a replica it answers as ReadsWhole does.
    internal bool HoldsWhole(int row) => Observes && Observer.ReadsWhole(row);
    // Whether a zone containing the row declares a policy of its own or per cell, so that membership can withhold the
    // row's members.
    private bool ZoneRestricted(int row) {
        var arena = Arena;
        foreach (var zone in arena.Catalog.ContainingZones(row)) {
            if ((arena.Rows[zone].Visibility is not null) || arena.DeclaresCellVisibility(zone)) { return true; }
        }
        return false;
    }
    /// <summary>One immutable observable row, shared by content and audience.</summary>
    public WorldRecipientImage Image(int row) => images.Image(this, row);
    /// <summary>The live observations, including rows a presentation explicitly reads.</summary>
    public IReadOnlyList<WorldObservedRow>? Observations(IReadOnlySet<string>? presented = null) {
        if (!Observes) { return null; }
        using var hold = Admit();
        var result = new List<WorldObservedRow>();
        var audience = images.Audience(this);
        for (var row = 0; row < Source.AuthoredState.Count; row++) {
            if (ObservesRow(row, presented) && (images.Image(audience, row).Observation is { } observation)) { result.Add(observation); }
        }
        return result.Count == 0 ? null : result;
    }
    // Whether a row can cross as an observation: a row a policy restricts by its own declaration or per cell, or one a
    // presentation reads, and never a host-owned row. Whether it does is its image's (an observation the recipient's
    // mask reads); every composition of a projection's observations asks this one question.
    internal bool ObservesRow(int row, IReadOnlySet<string>? presented) {
        var declaration = Arena.Rows[row];
        return !declaration.HostOwned && ((declaration.Visibility is not null) || Arena.DeclaresCellVisibility(row) ||
            (presented?.Contains(declaration.Name.Value) == true));
    }
    /// <summary>The recipient's placement projection, composed again only when something it reads moved
    /// (<see cref="WorldDisclosureImages"/>); read on the thread that steps the world.</summary>
    public IReadOnlyList<WorldPlacement> Placements => Observes ? images.Placements(this) : [];
    /// <summary>Returns whether the recipient's placement projection shows a placement.</summary>
    /// <param name="id">The placement id, or <see langword="null"/> for none.</param>
    /// <returns><see langword="true"/> when the view observes and its projection holds a placement with that id.</returns>
    public bool ShowsPlacement(string? id) => Observes && images.ShowsPlacement(this, id);
    /// <summary>Gets the authored spawn points the recipient's document carries at every observing ceiling: disclosure
    /// withholds state, never a spawn point, so the read composes no disclosed document.</summary>
    public IReadOnlyList<WorldSpawnPoint> SpawnPoints => Observes ? Source.SpawnPoints : [];
    /// <summary>The recipient's physical field regions.</summary>
    public IReadOnlyList<WorldFieldsSection> FieldRegions => Observes
        ? WorldStateDisclosure.FieldProjection(Source, Arena, recipient, Unrestricted) : [];
    /// <summary>Returns the document this recipient is disclosed at the replica tier, as its delivery cursor delivers
    /// it: the document a fetch by a member's digest, or by a pin the document names, is answered against. It changes
    /// no delivery cursor.</summary>
    /// <returns>The disclosed document, or <see langword="null"/> for a recipient that observes nothing or is
    /// delivered below the replica tier.</returns>
    public WorldDefinition? Replica() => ((Observes && (Ceiling == WorldDisclosureTier.Replica)) ? images.Definition(this) : null);
    /// <summary>A one-off presentation projection. It changes no delivery cursor.</summary>
    public WorldProjectionDocument? Project(WorldClockAnchorLedger? anchors = null, int sequence = 0, Puck.Assets.ContentAddressedStore? content = null) => !Observes ? null :
        WorldProjection.Compose(Source, WorldDisclosureTier.Presentation, authority, sequence, Arena, time(),
            recipient, Unrestricted, anchors, content: content, view: this);
    /// <summary>Returns the disclosed prototype bytes for <paramref name="pin"/> when this view observes and its
    /// presentation carries that prototype reference, without composing the whole projection.</summary>
    /// <param name="pin">The requested content pin.</param>
    /// <param name="store">The authority's content store.</param>
    /// <param name="bytes">The prototype bytes when disclosed and held.</param>
    /// <returns><see langword="true"/> when a creation of this view's presentation discloses <paramref name="pin"/>.</returns>
    public bool TryPrototype(Puck.Assets.ContentPin pin, Puck.Assets.ContentAddressedStore store, out byte[]? bytes) {
        if (!Observes) {
            bytes = null;
            return false;
        }

        return WorldProjection.TryPrototypeContent(
            arena: Arena,
            bytes: out bytes,
            definition: Source,
            pin: pin,
            recipient: recipient,
            store: store,
            unrestricted: Unrestricted
        );
    }
    /// <summary>Advances a delivery's row images, never a read's history.</summary>
    public IReadOnlyList<WorldRowReplacement> Advance(WorldDeliveryCursor cursor, ReadOnlySpan<int> rows) => cursor.Advance(this, rows);
}
