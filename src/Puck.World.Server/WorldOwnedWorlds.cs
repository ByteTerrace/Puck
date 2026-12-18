using System.Collections.Frozen;
using System.Collections.Immutable;
using Puck.Abstractions.Machines;
using Puck.Assets.Documents;
using Puck.Commands;
using Puck.World.Protocol;
using Puck.Physics.Motion;

namespace Puck.World.Server;

/// <summary>The owned world documents available as player identities.</summary>
/// <remarks>Every id in this catalog addresses exactly one storage location, and that rests on TWO rules, not one.
/// The character rule is carried by the type: every id here is a <see cref="SafeName"/>, so
/// <see cref="WorldDocumentName"/> escapes nothing and distinct ids map to distinct file-name strings. The
/// second rule is this catalog's own, because a file-name string is not a storage location: the directory is stored
/// on a case-insensitive filesystem, so an id is a document name held to the one rule for when two are one
/// (<see cref="DocumentName"/>): every comparison here that addresses the directory — the file-name match,
/// <see cref="FindById"/>, <see cref="Create"/>'s collision guard, <see cref="ReplaceFromSync"/>'s match — is
/// <see cref="DocumentName.Comparer"/>, and a refused case-only collision says so in
/// <see cref="DocumentName.Collision"/>'s words. A file whose
/// name differs from its declared id only in case is therefore ADMITTED (it is the one file that id addresses) and
/// keeps the name it already carries: a save writes through the id's spelling, which the filesystem resolves onto
/// the existing entry without renaming it. The same case-insensitive rule is held one door earlier over an authored
/// seed list by <c>WorldDefinitionValidator.ValidateIdentitySeeds</c>.</remarks>
public sealed class WorldOwnedWorlds : IDisposable {
    /// <summary>The subdirectory an unadmittable document is moved into — a name outside this catalog's own
    /// <c>*.world.json</c> top-directory glob, exactly like the hand-placed <c>basis/</c> directory, so a disposed
    /// document is never enumerated again.</summary>
    public const string QuarantineDirectoryName = "unloadable";

    // The tapes reading this catalog that are recording now.
    private int m_recordingTapes;

    private readonly string m_catalogFingerprint;
    private readonly string m_directory;
    private readonly List<WorldOwnedWorldDisposal> m_discarded = [];
    private readonly List<WorldIdentity> m_identities;
    private readonly IMachineValidationCatalog? m_machineCatalog;
    private readonly WorldOutputHub? m_narrationHub;
    private readonly List<WorldOwnedWorldRefusal> m_refused = [];
    // The document every character this account mints is seeded from: the hosting world's authored identity template,
    // or a document holding nothing (WorldPlayerDefaults.IdentityTemplate). The hosting world itself is never in scope
    // here, so no world's own sections can enter a character.
    private readonly WorldDefinition? m_template;
    private readonly string m_templateRefusal = string.Empty;
    // The hosting world's vector spaces, which an identity sharing a space name must agree with.
    private readonly IReadOnlyList<StateSpace>? m_hostSpaces;
    // The OS lock that makes this the account's one writer across processes, or null for a catalog that took none. It
    // lives exactly as long as the catalog: whoever owns the catalog (a host's service container, which disposes it when
    // the host ends) releases it, so an ended host leaves no handle open on its state root.
    private FileStream? m_accountLock;
    private readonly bool m_persist = true;
    // The hosting world's document directory: the root a seeded owned document's assets resolve under.
    private readonly string? m_worldDirectory;

    private WorldDocumentSubmissionReceipt? m_lastReceipt;
    private long m_revision = 1;
    private WorldDefinition?[] m_rosterProfileDocuments = [];
    private WorldRosterProfiles? m_rosterProfiles;

    private static readonly CellName MoveSpeedState = WorldIdentityRows.MoveSpeed;
    private static readonly CellName TurnSpeedState = WorldIdentityRows.TurnSpeed;

    private WorldOwnedWorlds(WorldOwnedWorlds source) {
        m_catalogFingerprint = source.m_catalogFingerprint;
        m_directory = source.m_directory;
        m_machineCatalog = source.m_machineCatalog;
        m_narrationHub = source.m_narrationHub;
        m_template = source.m_template;
        m_templateRefusal = source.m_templateRefusal;
        m_hostSpaces = source.m_hostSpaces;
        m_identities = [];
        m_persist = false;
        IsReplayCopy = true;
        m_worldDirectory = source.m_worldDirectory;
        MachineId = source.MachineId;
        Defaults = source.Defaults;

        if (!source.TryCapture(checkpoint: out var checkpoint, reason: out var reason)) {
            throw new InvalidOperationException(message: $"a replay cannot copy the owned-world catalog: {reason}");
        }

        Restore(checkpoint: checkpoint!);
    }

    /// <summary>Creates a detached catalog for offline replay. Identities are rebuilt through the checkpoint
    /// leaves, so replay writes cannot mutate the live objects, and saving an owned replay identity performs no
    /// file I/O. The copy narrates through this catalog's hub, so what a replay reports reaches the live session.</summary>
    /// <returns>The replay's own catalog.</returns>
    public WorldOwnedWorlds CreateReplayCopy() => new(source: this);
    /// <summary>Gets a value indicating whether this catalog is a replay's copy (<see cref="CreateReplayCopy"/>): the
    /// account as it stood when the copy was taken, which is the recording's start for a probe and the verification's
    /// moment for a saved tape. A re-drive binds a copy's identity only through the escrow's replay binding, which makes
    /// it project exactly what the tape recorded, so what the account gained after the recording never reaches it.</summary>
    public bool IsReplayCopy { get; }

    /// <summary>Gets a value indicating whether a tape reading this catalog is recording.</summary>
    public bool Recording => (m_recordingTapes > 0);

    // A tape reading this catalog entered or left recording.
    internal void NoteRecording(bool recording) => m_recordingTapes += (recording ? 1 : -1);

    /// <summary>Loads owned worlds from a directory, seeding authored identities when it is empty and minting the
    /// identity template's own first character when no seed is authored either.</summary>
    /// <param name="template">The hosting world: the player defaults, the identity template it names
    /// (<see cref="WorldPlayerDefaults.IdentityTemplate"/>) and the vector spaces an identity must agree with. None of
    /// its other sections enter a character.</param>
    /// <param name="directory">The catalog's own directory.</param>
    /// <param name="machineId">The persisted id of the machine or process running this catalog.</param>
    /// <param name="neighbours">Resolves a document reference relative to this catalog's own directory.</param>
    /// <param name="narrationHub">The hub this catalog's narration is delivered through, or <see langword="null"/>
    /// to leave it undelivered — this catalog carries no single owning server of its own.</param>
    /// <param name="machineCatalog">The host-selected provider metadata for owned-world loads and saves.</param>
    /// <param name="catalogFingerprint">The selected catalog's composition identity.</param>
    /// <param name="exclusive">Whether this catalog is the account's one writer: it takes an OS lock on the directory,
    /// and when another process already holds it, opens the account read-only, writes nothing and says so.</param>
    /// <exception cref="ArgumentNullException"><paramref name="template"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="directory"/> is <see langword="null"/> or whitespace.</exception>
    public WorldOwnedWorlds(WorldDefinition template, string directory, Guid machineId, IWorldNeighbourResolver? neighbours = null, WorldOutputHub? narrationHub = null, IMachineValidationCatalog? machineCatalog = null, string catalogFingerprint = "", bool exclusive = false) {
        ArgumentNullException.ThrowIfNull(argument: template);
        ArgumentException.ThrowIfNullOrWhiteSpace(argument: directory);
        m_narrationHub = narrationHub;
        m_machineCatalog = machineCatalog;
        m_catalogFingerprint = catalogFingerprint;
        m_directory = directory;
        m_worldDirectory = template.DocumentDirectory;
        m_hostSpaces = template.Spaces;
        MachineId = machineId;
        Defaults = template.PlayerDefaults;
        Directory.CreateDirectory(path: directory);
        m_identities = [];
        m_template = LoadTemplate(host: template, reason: out m_templateRefusal);
        if (m_templateRefusal.Length > 0) {
            Narrate(text: $"[identity] no character can be minted: {m_templateRefusal}");
        }
        if (exclusive) {
            m_accountLock = TryLockAccount(detail: out var lockDetail, directory: directory, reason: out var lockReason);
            if (m_accountLock is null) {
                m_persist = false;
                ReadOnlyReason = lockReason;
                Narrate(text: $"[identity] the account is open read-only ({lockDetail}), so this process saves no character");
            }
        }

        // Ordinal file order, so which member of a colliding set is admitted is a property of the names rather than of
        // the directory enumeration's whim.
        var paths = Directory.GetFiles(
            path: directory,
            searchOption: SearchOption.TopDirectoryOnly,
            searchPattern: $"*{WorldDocumentName.DocumentSuffix}"
        ).Order(comparer: StringComparer.Ordinal).ToArray();
        var present = new HashSet<string>(
            collection: paths.Select(selector: Path.GetFileName)!,
            comparer: DocumentName.Comparer
        );

        var unloadable = new List<(string Path, string Reason)>();

        foreach (var path in paths) {
            if (
                !TryLoadOwned(
                catalog: m_machineCatalog,
                catalogFingerprint: m_catalogFingerprint,
                document: out var document,
                id: WorldDocumentName.OfDocumentFile(path: Path.GetFileName(path: path)),
                neighbours: neighbours,
                path: path,
                reason: out var reason
            ) ||
                (document?.Identity is null)
            ) {
                unloadable.Add(item: (path, ((document is null)
                    ? reason
                    : $"{Path.GetFileName(path: path)} is not a valid {WorldDefinition.SchemaVersion} document: it declares no identity section, so it is not an owned world")
                ));

                continue;
            }

            // An owned world's file name IS its id through the one mapping every save and every cloud key derives from,
            // so a file whose name is not the one its declared id maps to is a document this catalog cannot address:
            // its next save would land on the OTHER name and silently replace whatever lives there. The comparison is
            // case-insensitive because the filesystem's own resolution is: a name differing from the addressed one
            // only in case IS the file that id addresses, and refusing it would wedge a catalog no save could repair.
            var fileName = Path.GetFileName(path: path);
            var addressed = WorldDocumentName.For(id: document.Identity.Id);

            if (!DocumentName.Comparer.Equals(
                x: fileName,
                y: addressed
            )) {
                RefuseInPlace(
                    fileName: fileName,
                    reason: $"declares id '{document.Identity.Id}', which this catalog stores as '{addressed}'{(present.Contains(item: addressed)
                    ? " — the name another file in this directory carries"
                    : " — a name no file in this directory carries")}; an owned world's file name is its id, so rename this file to '{addressed}' (or edit its own identity id, which no console verb reaches)"
                );

                continue;
            }

            if (!WorldIdentity.TryValidateSpacesAgainstHost(identitySpaces: document.Spaces, hostSpaces: m_hostSpaces, out var spaceMismatchReason)) {
                RefuseInPlace(
                    fileName: fileName,
                    reason: spaceMismatchReason
                );

                continue;
            }

            m_identities.Add(item: new WorldIdentity(
                document: document,
                defaults: Defaults
            ));
        }

        // Disposal precedes seeding: the seed writes to the very file names being moved aside.
        DisposeUnloadable(candidates: unloadable);

        if (m_identities.Count == 0) {
            foreach (var seed in FirstCharacters()) {
                // A seed never writes over an entry that is still there — whatever put it there. Trying to save over
                // one would either destroy bytes a refusal promised to keep or turn a recoverable obstruction (a
                // directory at the deterministic catalog path) into a startup exception. The probe is the
                // filesystem's own, so it answers for the name in whatever case the entry actually carries.
                var occupied = Path.Combine(
                    path1: directory,
                    path2: WorldDocumentName.For(id: seed.Id)
                );

                if (
                    File.Exists(path: occupied) ||
                    Directory.Exists(path: occupied)
                ) {
                    if (m_narrationHub is { HasNarrationSink: true }) {
                        m_narrationHub?.Narrate(
                            channel: "identity",
                            text: $"[identity] seed '{seed.Id}' skipped: the catalog path '{Path.GetFileName(path: occupied)}' is already occupied, and a seed never writes over an entry that is already there"
                        );
                    }

                    continue;
                }

                if (m_template is not { } seedTemplate) {
                    continue;
                }

                var identity = new WorldIdentity(
                    document: Seed(
                        seed: seed,
                        template: seedTemplate
                    ),
                    defaults: Defaults
                );

                m_identities.Add(item: identity);
                Persist(identity: identity);
            }
        }
    }

    /// <summary>Gets a value indicating whether this account could not be opened for writing, so this catalog saves
    /// nothing.</summary>
    public bool ReadOnly => (ReadOnlyReason is not null);
    /// <summary>Gets why this account is read-only and what the person can do about it, or <see langword="null"/> when this
    /// catalog saves.</summary>
    public string? ReadOnlyReason { get; }

    /// <summary>Releases the account's cross-process lock, when this catalog took one, so another catalog over the same
    /// directory (the next host in this process, or another process) can become its writer. Every save this catalog
    /// already made is on disk; a catalog used after disposal still saves, but no longer excludes another writer.</summary>
    public void Dispose() => Interlocked.Exchange(location1: ref m_accountLock, value: null)?.Dispose();

    // The characters an empty account starts with: the world's authored seeds, or else the template's own identity
    // section, the release's default first character.
    private IReadOnlyList<WorldIdentitySeed> FirstCharacters() => ((Defaults.Identities.Count > 0)
        ? Defaults.Identities
        : ((m_template?.Identity is { } first)
            ? [new WorldIdentitySeed(Id: first.Id, Name: first.Name, Color: first.Color)]
            : []));
    // The identity template a hosting world names, loaded through the admission door every owned document crosses, or
    // a document holding nothing when the world names none. A template that does not load mints nothing, and says why.
    private WorldDefinition? LoadTemplate(WorldDefinition host, out string reason) {
        if (host.PlayerDefaults.IdentityTemplate is not { } authored) {
            reason = string.Empty;
            return new WorldDefinition();
        }
        if (!WorldDocumentPaths.TryResolve(documentDirectory: host.DocumentDirectory, path: authored, resolved: out var path, reason: out reason)) {
            reason = $"seatDefaults.identityTemplate {reason}";
            return null;
        }
        if (!TryLoadOwned(
            catalog: m_machineCatalog,
            catalogFingerprint: m_catalogFingerprint,
            document: out var document,
            id: "identity-template",
            neighbours: null,
            path: path,
            reason: out reason
        )) {
            reason = $"seatDefaults.identityTemplate '{authored}' does not load: {reason}";
            return null;
        }
        reason = string.Empty;
        return document;
    }
    // Takes the account's cross-process lock: a file in the account directory opened for exclusive use and held for this
    // catalog's lifetime, which the OS releases when the process ends however it ends. `reason` is for the person, with what
    // they can do; `detail` is the failure itself, for the log.
    private static FileStream? TryLockAccount(string directory, out string reason, out string detail) {
        try {
            detail = string.Empty;
            reason = string.Empty;
            return new FileStream(
                access: FileAccess.ReadWrite,
                mode: FileMode.OpenOrCreate,
                path: Path.Combine(path1: directory, path2: AccountLockName),
                share: FileShare.None
            );
        } catch (IOException exception) {
            detail = WorldDocumentLabel.Failure(exception: exception);
            reason = "another running Puck has this account open; close it and start this one again";
            return null;
        } catch (UnauthorizedAccessException exception) {
            detail = WorldDocumentLabel.Failure(exception: exception);
            reason = "this account's folder cannot be written";
            return null;
        }
    }
    /// <summary>The file in the account directory whose exclusive hold makes a process the account's one writer — a name
    /// outside the catalog's <c>*.world.json</c> glob, and a runtime guard (<see cref="WorldStateRoot.GuardSuffix"/>)
    /// that nothing archiving a state directory reads.</summary>
    public const string AccountLockName = "account" + WorldStateRoot.GuardSuffix;

    private void Narrate(string text) {
        if (m_narrationHub is { HasNarrationSink: true } hub) {
            hub.Narrate(channel: "identity", text: text);
        }
    }

    /// <summary>Gets the hub this catalog's narration is delivered through, or <see langword="null"/> when none was
    /// attached — the seam a sibling component (a sync engine spun up over this same catalog) narrates through too,
    /// rather than each carrying its own.</summary>
    internal WorldOutputHub? NarrationHub => m_narrationHub;

    /// <summary>Gets the identities, one per owned world.</summary>
    public IReadOnlyList<WorldIdentity> All => m_identities;
    /// <summary>Gets the first owned identity used before a controller preference applies.</summary>
    /// <exception cref="InvalidOperationException">The catalog holds no identities — nothing in the directory was
    /// admitted and no seed was written.</exception>
    public WorldIdentity BootProfile => ((m_identities.Count > 0)
        ? m_identities[0]
        : throw new InvalidOperationException(message: "the owned-world catalog holds no identities — nothing in the catalog directory was admitted this boot and no seed was written; whatever was refused, discarded, or skipped is named on stderr and read back by identity.list")
    );
    /// <summary>Gets the visited world's player presentation defaults.</summary>
    public WorldPlayerDefaults Defaults { get; }
    /// <summary>Gets the documents this catalog DISPOSED OF at construction, in file-name order — the ones whose
    /// bytes are not a <c>puck.world.definition.v1</c> document at all. Empty on every ordinary boot, and a one-time event
    /// otherwise, since each entry names a file moved out of the catalog directory. A document refused for a reason
    /// that can answer differently later (an unreadable file, an unresolved basis link, a validation claim resting
    /// on a neighbour) is NOT here: it is named on stderr and left where it is for the next boot.</summary>
    public IReadOnlyList<WorldOwnedWorldDisposal> Discarded => m_discarded;
    /// <summary>Gets the owned-world directory.</summary>
    public string FilePath => m_directory;
    /// <summary>Gets the latest cross-document durable-state verdict, visible to both authorities.</summary>
    public WorldDocumentSubmissionReceipt? LastReceipt => m_lastReceipt;
    /// <summary>Gets the installation id used by controller state slots.</summary>
    public Guid MachineId { get; }
    /// <summary>Observes every owner-side cross-document durable-state verdict for a tape.</summary>
    public Action<WorldDocumentSubmissionReceipt>? ReceiptTap { get; set; }
    /// <summary>Gets the documents this catalog REFUSED IN PLACE at construction, in the order they were refused —
    /// the ones still sitting in the catalog directory with their original bytes, either because the refusal can
    /// answer differently on the next boot (an unreadable file, an unresolved basis link, a validation claim resting
    /// on a neighbour) or because the file cannot be addressed as written (its name is not the one its declared id
    /// maps to). The counterpart of <see cref="Discarded"/>:
    /// nothing here was moved, and every entry is refused again on the next construction until it is repaired.</summary>
    public IReadOnlyList<WorldOwnedWorldRefusal> Refused => m_refused;
    /// <summary>Gets the local owned-world mutation counter.</summary>
    public long Revision => m_revision;

    /// <summary>One document this catalog could not admit, and where it was put.</summary>
    /// <param name="FileName">The file name it carried in the catalog directory.</param>
    /// <param name="Reason">Why it could not be admitted.</param>
    /// <param name="QuarantinePath">Where it now lives — never a path that already held a file or directory, so an
    /// earlier disposal of the same catalog name keeps its own copy and a stale directory cannot block quarantine.</param>
    /// <param name="Moved">Whether the move succeeded. A false here means the file is still in the catalog
    /// directory with its original bytes: the seeding pass skips any id whose catalog path is occupied, so nothing
    /// writes over it, and it is refused again on the next construction.</param>
    public sealed record WorldOwnedWorldDisposal(string FileName, string Reason, string QuarantinePath, bool Moved);
    /// <summary>One document this catalog refused and left exactly where it was.</summary>
    /// <param name="FileName">The file name it carries in the catalog directory.</param>
    /// <param name="Reason">Why it could not be admitted.</param>
    public sealed record WorldOwnedWorldRefusal(string FileName, string Reason);

    // THE CONTRACT SPLIT this door's text extension reveals: the DOOR — a grant naming
    // Principal==Document(source) && Capability==Mutate && Subject==State(slot), plus a WriteMask admitting the
    // requested WorldDocumentWriteKind — is SUBMITTER-AGNOSTIC. It answers "may THIS document write THAT slot", never
    // "who is asking on the sim's behalf". Only the SUBMITTER varies: today Server.WorldServer.Step, once per tick,
    // for numeric Counter/Timer DurableStateOutputs; the text arm below adds a second submitter (a player-initiated
    // delivery, dev-harnessed today by identity.deliver, chat-integrated in a later lane) that calls this SAME
    // Submit/Decide pair with a Text operand instead of a numeric one. Because the predicate above never branches on
    // WHO is submitting, widening the operand vocabulary here cannot muddy the numeric contract — a second door would
    // have needed its own grant/mask re-derivation and could drift from this one; extending the one shape instead
    // means there is exactly one place this predicate is ever stated.
    private WorldDocumentSubmissionReceipt Decide(WorldDocumentSubmission submission) {
        if (string.IsNullOrWhiteSpace(value: submission.SourceDocumentId)) {
            return Refuse(
                reason: "source document id is missing",
                submission: submission
            );
        }
        if (
            (FindById(id: submission.OwnerDocumentId) is not { } owner) ||
            (owner.Document is not { } document)
        ) {
            return Refuse(
                reason: $"owner world '{submission.OwnerDocumentId}' is unavailable",
                submission: submission
            );
        }
        if (string.IsNullOrWhiteSpace(value: submission.Slot)) {
            return Refuse(
                reason: "slot name is missing",
                submission: submission
            );
        }

        var principal = Grantee.Document(id: submission.SourceDocumentId);
        var subject = GrantSubject.State(name: submission.Slot);
        var grant = document.Grants.FirstOrDefault(predicate: candidate =>
            ((candidate.Grantee == principal) &&
            (candidate.Capability == WorldCapability.Mutate) &&
            (candidate.Subject == subject)));
        // The WRITE mask, never the kind mask: this door's vocabulary is WorldDocumentWriteKind (replace vs.
        // accumulate), and the two are distinct types precisely so this call site cannot read a mutation-kind lane
        // as an operation lane. A row with no write mask reaches nothing here — this channel's mask is REQUIRED
        // (unlike an Edit row's optional narrowing), because a foreign document's write is deny-by-default and the
        // mask is the whole of what admits it.
        if (
            (grant.Grantee != principal) ||
            (grant.WriteMask is not { } writes) ||
            !writes.Contains(kind: submission.Kind)
        ) {
            return Refuse(
                submission: submission,
                reason: $"{principal.Describe()} has no {submission.Kind.ToString().ToLowerInvariant()} grant for {subject.Describe()}"
            );
        }
        if (
            !owner.TryReadState(
            name: submission.Slot,
            row: out var row
        ) ||
            (row is null)
        ) {
            // Delivery into an UNDECLARED row refuses BY NAME with the remedy, never a silent drop and never a
            // spooled mailbox — the recipient's OWN document must already declare the row before an external
            // document can land anything in it. That refusal IS the honest offline-delivery boundary: no row, no
            // booted doc, no delivery; mail stays deferred rather than queued anywhere. NOTE: as of this door, an
            // owned identity's state rows are authored where its document is composed (game content) or edited
            // directly — there is no console verb yet that authors an ARBITRARY new row inside an owned identity's
            // document the way world.row.set state does for the RUNNING world's own document (identity.motion/
            // identity.hud only reach their own narrow slots). The remedy below says WHAT must be true, not HOW to
            // make it true over a console today — a gap worth closing when the whisper verb needs recipients to
            // declare their own inbox row live.
            return Refuse(
                submission: submission,
                reason: $"unknown slot '{submission.Slot}' — {subject.Describe()} must be declared in the recipient's OWN document before an external document can write into it; there is no spooled delivery for an undeclared row"
            );
        }
        if (AlreadyCredited(owner: owner, receipt: out var credited, submission: submission)) {
            return credited;
        }

        // TEXT branch — a SEPARATE arm off the SAME door, never a sibling door: the submitter varies (sim-driven
        // numeric outputs below vs. a player-initiated text delivery here), but the admission predicate above
        // (grant + write mask) already ran identically for both. Checked ahead of the numeric switch because
        // row.Kind == CellKind.Text can never match either numeric arm, so routing it here first is strictly a
        // clearer refusal, not a different gate.
        if (submission.Text is { } text) {
            if (row.Kind != CellKind.Text) {
                return Refuse(
                    submission: submission,
                    reason: $"{subject.Describe()} has the wrong storage kind"
                );
            }
            // TEXT IS SET-ONLY: Add would mean "concatenate", which this door never does — silently accumulating
            // strings is concatenation-by-stealth. Checked here (not folded into the write-mask gate above) because
            // a grant CAN legitimately admit writes:Set,Add (e.g. shared with a numeric row) — the row's own shape
            // is what refuses Add for text, not the grant.
            if (submission.Kind == WorldDocumentWriteKind.Add) {
                return Refuse(
                    submission: submission,
                    reason: $"{subject.Describe()} is text — Add refuses by name (text is Set-only; no concatenation-by-stealth)"
                );
            }
            if (text.Length > StateCapacity.MaxTextValueLength) {
                return Refuse(
                    submission: submission,
                    reason: $"text is {text.Length} UTF-16 code units, past {subject.Describe()}'s {StateCapacity.MaxTextValueLength}-unit cap"
                );
            }

            // TWO admitted row shapes: a SLOT overwrites (the original, single-value durable-slot delivery); a
            // BOUNDED, EVICTING keyed row (WorldStateRow.Evicts + Capacity — e.g. a chat inbox) APPENDS instead,
            // through the SAME primitive a self-authored chat log uses (WorldIdentity.TryAppendEvictingText), so a
            // whisper landing in a bounded inbox and a player appending their own log can never disagree about
            // eviction order or key uniqueness. The appended cell's key is minted from the RECIPIENT's own document
            // (never wire-supplied), so a foreign document can never choose or collide a key.
            if (row.IsSlot) {
                owner.WriteState(row: row with {
                    Cells = [new StateCell(
                        Key: WorldStateRow.SlotKey,
                        Value: CellValue.Text(value: text)
                    )],
                });
            } else if (
                row.Evicts &&
                (row.Capacity is not null)
            ) {
                if (!owner.TryAppendEvictingText(
                    rowName: row.Name,
                    text: text,
                    evictedKey: out _,
                    reason: out var appendReason
                )) {
                    return Refuse(
                        submission: submission,
                        reason: $"{subject.Describe()} {appendReason}"
                    );
                }
            } else {
                return Refuse(
                    submission: submission,
                    reason: $"{subject.Describe()} has the wrong storage kind — a text delivery lands only on a slot or a bounded, evicting row"
                );
            }

            return Credit(owner: owner, submission: submission);
        }

        // THE ROW'S OWN DECLARED ENVELOPE, decided through TryAdmitWrite — never this door's guess at one.
        // WorldIdentity.WriteState below swaps the row in with no revalidation, so whatever this admits is what the
        // persisted document carries, and the document's own validator (WorldDefinitionValidator's state walk)
        // re-checks the SAME Min/Max/Overflow at the owned world's next boot. A value this door admits that the
        // validator would refuse is a document that stops loading, so the two must read the SAME traits off the SAME
        // row. (An Int row with Min 0 is what "timer" meant before the kind vocabularies reconciled — see
        // WorldStateRow's own remarks.) The two admitted numeric pairings are decided HERE and the envelope is
        // applied ONCE below, so a Fixed counter and an Int timer cannot grow different floors, envelopes, or
        // overflow behavior by drifting apart.
        var storageMatches = (row, submission.StorageKind) switch {
            ( { Kind: CellKind.Fixed, IsSlot: true }, ActionStateKind.Counter) => true,
            ( { Kind: CellKind.Int, IsSlot: true }, ActionStateKind.Timer) => true,
            _ => false,
        };

        if (!storageMatches) {
            return Refuse(
                submission: submission,
                reason: $"{subject.Describe()} has the wrong storage kind"
            );
        }

        var slotCell = row.Cells![0];

        // This door runs outside the simulation tick, so it has no clock to settle a value-over-time cell against:
        // storing a fresh cell would silently discard the cell's epoch and accumulate from a stale one.
        if (!EffectiveBehavior.Resolve(
            cell: slotCell,
            row: row
        ).IsNone) {
            return Refuse(
                submission: submission,
                reason: $"{subject.Describe()} changes over time (advance, dynamics, or cycle), and a cross-document write has no simulation clock to settle it against"
            );
        }

        var current = slotCell.Value.Raw;

        if (!row.TryAdmitWrite(
            current: current,
            operand: submission.Value,
            write: ((submission.Kind == WorldDocumentWriteKind.Add)
            ? StateWriteKind.Add
            : StateWriteKind.Set),
            stored: out var value,
            reason: out var admitReason
        )) {
            return Refuse(
                submission: submission,
                reason: $"{subject.Describe()} {admitReason}"
            );
        }

        owner.WriteState(row: row with {
            Cells = [new StateCell(
                Key: WorldStateRow.SlotKey,
                Value: ((row.Kind == CellKind.Fixed)
                    ? CellValue.Fixed(rawBits: value)
                    : CellValue.Int(value: value)
                )
            )],
        });

        return Credit(owner: owner, submission: submission);
    }
    // The award id of one submission: a function of what it asks and when, so a world that re-runs the tick that sent it
    // (an image restored behind the account) sends the same id again.
    private static CellName AwardOf(WorldDocumentSubmission submission) {
        var hash = Puck.Maths.ProbeHash.Create();

        hash.Add(value: submission.SourceDocumentId);
        hash.Add(value: submission.OwnerDocumentId);
        hash.Add(value: submission.Tick);
        hash.Add(value: submission.Slot);
        hash.Add(value: ((byte)submission.Kind));
        hash.Add(value: submission.Value);
        hash.Add(value: submission.Text);
        return WorldIdentityRows.Award(digest: hash.Value);
    }
    // A submission already credited is answered from the owner's award ledger without applying again.
    private bool AlreadyCredited(WorldIdentity owner, WorldDocumentSubmission submission, out WorldDocumentSubmissionReceipt receipt) {
        if (!owner.HoldsAward(award: AwardOf(submission: submission))) {
            receipt = default;
            return false;
        }
        receipt = new WorldDocumentSubmissionReceipt(
            Accepted: true,
            Durability: (m_persist ? WorldWriteDurability.Durable : WorldWriteDurability.Applied),
            Reason: "owner had already credited this award",
            Submission: submission
        );
        return true;
    }
    // Records the submission's award id beside the write it credits, then saves both in one durable write; the receipt
    // says how far that save reached rather than answering accepted whatever happened to it.
    private WorldDocumentSubmissionReceipt Credit(WorldIdentity owner, WorldDocumentSubmission submission) {
        if (!owner.TryRecordAward(award: AwardOf(submission: submission), reason: out var awardReason)) {
            Narrate(text: $"[identity] {awardReason}");
        }
        var durability = Persist(identity: owner);

        return new WorldDocumentSubmissionReceipt(
            Accepted: true,
            Durability: durability,
            Reason: ((durability == WorldWriteDurability.Uncertain)
                ? "owner applied the granted operation, but its save failed: a crash before the next save loses it"
                : "owner accepted the granted operation"),
            Submission: submission
        );
    }
    // Disposal is decided by the CLASS of the loader's refusal, never by the mere fact of one. A document-shape
    // refusal is a verdict on the bytes, so the file leaves the *.world.json glob once, is named once rather than on
    // every construction, and the catalog it empties is what the seeding block fills; nothing here can tell a
    // deliberately retired shape from a corrupt file, so neither is silently eaten and neither is migrated. Every
    // other refusal (see IsTerminalDocumentShape) can answer differently on the next boot, so its file STAYS and is
    // only named. Both narrations group by reason, so one fault across a whole directory reads as one group while a
    // lone file stands in a group of its own.
    private void DisposeUnloadable(IReadOnlyList<(string Path, string Reason)> candidates) {
        if (candidates.Count == 0) {
            return;
        }
        var quarantine = Path.Combine(
            path1: m_directory,
            path2: QuarantineDirectoryName
        );
        var retained = new List<(string FileName, string Reason)>();

        foreach (var (path, reason) in candidates) {
            var detail = Strip(
                path: path,
                reason: reason
            );

            if (!IsTerminalDocumentShape(
                path: path,
                reason: reason
            )) {
                var fileName = Path.GetFileName(path: path);

                retained.Add(item: (fileName, detail));
                m_refused.Add(item: new WorldOwnedWorldRefusal(
                    FileName: fileName,
                    Reason: detail
                ));

                continue;
            }

            var destination = QuarantineDestination(
                fileName: Path.GetFileName(path: path),
                quarantine: quarantine
            );
            var moved = false;

            try {
                _ = Directory.CreateDirectory(path: quarantine);
                File.Move(
                    destFileName: destination,
                    overwrite: false,
                    sourceFileName: path
                );

                moved = true;
            } catch (Exception exception) when ((exception is IOException or UnauthorizedAccessException)) {
                detail = $"{detail} — and it could not be moved aside into {QuarantineDirectoryName}/ ({WorldDocumentLabel.Failure(exception: exception)}), so its bytes stay where they are and it will be named again on the next boot";
            }

            m_discarded.Add(item: new WorldOwnedWorldDisposal(
                FileName: Path.GetFileName(path: path),
                Moved: moved,
                QuarantinePath: destination,
                Reason: detail
            ));
        }

        if (retained.Count > 0) {
            if (m_narrationHub is { HasNarrationSink: true }) {
                m_narrationHub?.Narrate(
                    channel: "identity",
                    text: $"[identity] refused {retained.Count} owned world(s) this boot could not read, left where they are for the next one: {Narrate(entries: retained)}"
                );
            }
        }
        if (m_discarded.Count > 0) {
            if (m_narrationHub is { HasNarrationSink: true }) {
                m_narrationHub?.Narrate(
                    channel: "identity",
                    text: $"[identity] discarded {m_discarded.Count} unloadable owned world(s) into '{QuarantineDirectoryName}' (beside the catalog's documents) — a document shape this catalog no longer reads is disposed of, never migrated: {Narrate(entries: [.. m_discarded.Select(selector: entry => (entry.FileName, entry.Reason))])}"
                );
            }
        }
    }

    /// <summary>Reads one owned-world file through the admission door every document file crosses
    /// (<see cref="WorldDefinitionLoader.TryLoadFileForAdmission"/>), drawn for the owned world's own id: the
    /// catalog scan and the cloud-sync gate both admit through here.
    /// <para>An owned world is persisted instance state, not a definition a boot instantiates: a seeded identity
    /// already holds the cells its template's boot drew, and a state draw site fills only while its row holds no
    /// cell, so such a file reads back unchanged. A draw site the file leaves empty (a hand-placed or cloud-authored
    /// document) fills here once, reproducibly for its id, and the next save keeps the value, as
    /// <c>world.save</c> keeps a live world's drawn cells.</para></summary>
    /// <param name="path">The owned-world file.</param>
    /// <param name="id">The owned world's id, the draw seed ladder's instance rung.</param>
    /// <param name="neighbours">The resolver proving the document's cross-document claims, or
    /// <see langword="null"/> when none is reachable.</param>
    /// <param name="catalog">The host-selected provider metadata, or <see langword="null"/> to defer provider
    /// checks.</param>
    /// <param name="catalogFingerprint">The selected catalog's composition identity.</param>
    /// <param name="document">The drawn, admitted document, or <see langword="null"/> on refusal.</param>
    /// <param name="reason">The loader's classed refusal, or empty on success.</param>
    /// <param name="displayName">What the refusal calls the document, or <see langword="null"/> for the file's own name. A
    /// refusal never names the directory the file is in.</param>
    /// <returns><see langword="true"/> when the file loaded, drew, and was admitted.</returns>
    internal static bool TryLoadOwned(string path, string id, IWorldNeighbourResolver? neighbours, IMachineValidationCatalog? catalog, string catalogFingerprint, out WorldDefinition? document, out string reason, string? displayName = null) {
        var loaded = WorldDefinitionLoader.TryLoadFileForAdmission(
            admission: out var admission,
            catalog: catalog,
            catalogFingerprint: catalogFingerprint,
            contentHash: out _,
            displayName: (displayName ?? Path.GetFileName(path: path)),
            instanceIdentity: id,
            neighbours: neighbours,
            path: path,
            reason: out reason
        );

        document = admission?.Definition;

        return loaded;
    }

    // The one predicate that decides whether a refusal is a verdict on the file's BYTES or on the moment it was read
    // in — the loader's own reason classes, matched on the wording WorldDefinitionLoader.TryLoadFileForAdmission documents.
    // Quarantine is irreversible from the catalog's side (the name it frees is re-seeded), so only the byte verdict
    // earns it: a document that does not parse as puck.world.definition.v1 parses no better on the next boot.
    //
    // The rest each answer differently on a later call and would CASCADE if quarantined. "cannot read" is a lock or
    // a half-written file; "no file at" is a file that vanished between the enumeration and the load; "basis
    // composition refused" is a link not placed yet; "document validation refused" may rest on an adjacency
    // neighbour resolved against this very directory — the one the sweep is emptying — so one refusal would take its
    // neighbours down with it on the following boot, and the seeding pass would write defaults over every freed name.
    private static bool IsTerminalDocumentShape(string path, string reason) => (
        reason.StartsWith(
        comparisonType: StringComparison.Ordinal,
        value: $"{Path.GetFileName(path: path)} is not a valid {WorldDefinition.SchemaVersion} document:"
    ) ||
        reason.StartsWith(
        comparisonType: StringComparison.Ordinal,
        value: $"cannot decode {Path.GetFileName(path: path)}:"
    )
    );
    private static string Narrate(IReadOnlyList<(string FileName, string Reason)> entries) => string.Join(
        separator: "; ",
        values: entries
            .GroupBy(
            comparer: StringComparer.Ordinal,
            keySelector: entry => entry.Reason
        )
            .Select(selector: group => $"{string.Join(
            separator: ", ",
            values: group.Select(selector: entry => entry.FileName)
        )} — {group.Key}")
    );
    // A quarantine name is DERIVED from the catalog name, and the catalog re-seeds the name a disposal frees, so the
    // same name reaches this directory again carrying different bytes. Quarantine exists to keep those bytes
    // readable, so any occupied entry (file or directory) takes the next free ordinal suffix rather than blocking or
    // overwriting the earlier copy. The suffixed name still sits outside the catalog's own top-directory glob, like
    // every other file here.
    private static string QuarantineDestination(string quarantine, string fileName) {
        var candidate = Path.Combine(
            path1: quarantine,
            path2: fileName
        );

        for (var ordinal = 2; (File.Exists(path: candidate) || Directory.Exists(path: candidate)); ordinal++) {
            candidate = Path.Combine(
                path1: quarantine,
                path2: $"{fileName}.{ordinal}"
            );
        }

        return candidate;
    }
    private static WorldDocumentSubmissionReceipt Refuse(WorldDocumentSubmission submission, string reason) => new(
        Accepted: false,
        Reason: reason,
        Submission: submission
    );
    // The one door for "this document parses, and stays exactly where it is": names it on stderr AND records it in
    // Refused, so a session that starts after the boot line scrolls away can still learn the file exists.
    private void RefuseInPlace(string fileName, string reason) {
        m_refused.Add(item: new WorldOwnedWorldRefusal(
            FileName: fileName,
            Reason: reason
        ));
        if (m_narrationHub is { HasNarrationSink: true }) {
            m_narrationHub?.Narrate(
                channel: "identity",
                text: $"[identity] owned world refused: '{fileName}' {reason}"
            );
        }
    }
    // A character is the identity template under the seed's id, name and color, stored in this catalog's directory. The
    // template's identity section carries its facts row, travel classes, home-scoped names and voice; a fresh identity
    // claims NO locomotion rates: the two rate slots are named but their rows are absent, so the kit's own authored
    // rate drives the seat until identity.motion mints an override row deliberately.
    private WorldDefinition Seed(WorldDefinition template, WorldIdentitySeed seed) => template with {
        DocumentId = seed.Id,
        DocumentDirectory = m_directory,
        Identity = ((template.Identity is { } authored)
            ? (authored with {
                Id = seed.Id,
                Name = seed.Name,
                Color = seed.Color,
                MoveSpeedState = MoveSpeedState,
                TurnSpeedState = TurnSpeedState,
                Controllers = null,
            })
            : new WorldIdentityDefinition(
                Id: seed.Id,
                Name: seed.Name,
                Color: seed.Color,
                MoveSpeedState: MoveSpeedState,
                TurnSpeedState: TurnSpeedState
            )),
        StateRaw = ((template.StateRaw ?? new WorldStateSection()) with {
            World = SeedWorldState(templateRows: template.StateRaw?.World),
        }),
        Adjacencies = null,
    };
    // The seeded world-state rows: the template's authored rows MINUS any same-named rate rows, so a template can
    // never smuggle a rate claim into a fresh identity.
    private static IReadOnlyList<WorldStateRow> SeedWorldState(IReadOnlyList<WorldStateRow>? templateRows) {
        var rows = new List<WorldStateRow>(capacity: (templateRows?.Count ?? 0));

        if (templateRows is not null) {
            foreach (var row in templateRows) {
                if (
                    (row.Name != MoveSpeedState) &&
                    (row.Name != TurnSpeedState)
                ) {
                    rows.Add(item: row);
                }
            }
        }

        return rows;
    }
    // The result is a GROUPING KEY as well as a narration, so it must carry nothing that varies per file: the loader
    // spells the path at the head of some reasons ("{path} is not a valid …") and mid-sentence in others ("no file
    // at {path}", "cannot read {path}: …"), and the operating system's own message quotes it again. Every occurrence
    // becomes one file-independent placeholder so two files failing the same way share a key, a leading placeholder
    // then drops because the file name is already carried beside the reason, and no absolute path — the player's
    // state directory — reaches the console.

    private static string Strip(string path, string reason) {
        const string Placeholder = "the file";

        var text = (reason ?? string.Empty).Replace(
            comparisonType: StringComparison.Ordinal,
            newValue: Placeholder,
            oldValue: Path.GetFileName(path: path)
        ).Trim();

        return (text.StartsWith(
            comparisonType: StringComparison.Ordinal,
            value: Placeholder
        )
            ? text[Placeholder.Length..].TrimStart()
            : text
        );
    }

    /// <summary>Captures every identity's owned document and the mutation counter. Each document's asset directory is
    /// named relative to this catalog's directory or the hosting world's, whichever holds it most closely, so the
    /// checkpoint names no machine-local path.</summary>
    /// <param name="checkpoint">The captured section, on success.</param>
    /// <param name="reason">Why the capture was refused, on failure: a document whose assets lie under neither root.</param>
    /// <returns><see langword="true"/> when every document's directory could be named.</returns>
    public bool TryCapture(out WorldOwnedWorldsCheckpoint? checkpoint, out string reason) {
        var documents = new WorldOwnedDocumentCheckpoint[m_identities.Count];

        for (var index = 0; (index < documents.Length); index++) {
            var document = m_identities[index].Document!;
            var anchor = WorldOwnedDocumentAnchor.None;
            string? relative = null;

            if (document.DocumentDirectory is { } directory) {
                var underCatalog = WorldCheckpointPaths.RelativeUnder(path: directory, root: m_directory);
                var underWorld = ((m_worldDirectory is { } world)
                    ? WorldCheckpointPaths.RelativeUnder(path: directory, root: world)
                    : null);

                // The closer root wins: a catalog kept inside the world's directory names its own documents itself.
                (anchor, relative) = ((underCatalog, underWorld) switch {
                    ( { } c, { } w) => ((c.Length <= w.Length) ? (WorldOwnedDocumentAnchor.Catalog, c) : (WorldOwnedDocumentAnchor.World, w)),
                    ( { } c, null) => (WorldOwnedDocumentAnchor.Catalog, c),
                    (null, { } w) => (WorldOwnedDocumentAnchor.World, w),
                    _ => (WorldOwnedDocumentAnchor.None, null),
                });

                if (anchor == WorldOwnedDocumentAnchor.None) {
                    checkpoint = null;
                    reason = $"owned world '{m_identities[index].Id}' resolves its assets in a directory under neither the owned-world catalog nor the hosting world's directory, so a durable checkpoint cannot name it";

                    return false;
                }
            }

            documents[index] = new WorldOwnedDocumentCheckpoint(
                Anchor: anchor,
                DefinitionJson: WorldDefinitionSerialization.SerializeCompact(definition: document),
                RelativeDirectory: relative
            );
        }

        checkpoint = new WorldOwnedWorldsCheckpoint(
            Documents: documents,
            Revision: m_revision
        );
        reason = string.Empty;

        return true;
    }

    // The asset directory a checkpointed document resolves to under this catalog's roots, or the reason it cannot.
    private bool TryResolve(WorldOwnedDocumentCheckpoint document, out string? directory, out string reason) {
        directory = null;
        reason = string.Empty;

        if (document.Anchor == WorldOwnedDocumentAnchor.None) {
            return true;
        }

        var root = ((document.Anchor == WorldOwnedDocumentAnchor.Catalog)
            ? m_directory
            : m_worldDirectory);

        if (root is null) {
            reason = "it resolves its assets under the hosting world's directory, and the restoring world has none";

            return false;
        }

        var resolved = WorldCheckpointPaths.Resolve(
            relative: (document.RelativeDirectory ?? string.Empty),
            root: root
        );

        if (!Directory.Exists(path: resolved)) {
            reason = $"its assets resolve to '{resolved}', which does not exist here";

            return false;
        }

        directory = resolved;

        return true;
    }

    /// <summary>Creates and persists one owned world. <paramref name="name"/> is a <see cref="SafeName"/>, so
    /// what is left to refuse here is a name carrying either <see cref="GeneratedName"/> joiner, which the id's
    /// directory spellings could not keep apart from a generated name, and a collision, in either of the two places
    /// one can live: an id or display name
    /// this catalog already holds (<c>FindById</c>/<c>Find</c>, both ignoring case), or an entry occupying the id's
    /// catalog path that this boot did not admit — a refused document, a failed disposal, or a directory. The second
    /// check reads the directory rather than the identity list, because a boot that admitted nothing leaves the list
    /// empty while the bytes are still on disk, and <see cref="TrySave"/> would write straight over
    /// them.</summary>
    /// <param name="name">The new world's id and display name.</param>
    /// <param name="colorHex">The avatar color.</param>
    /// <param name="reason">Why creation was refused, or empty on success.</param>
    /// <returns>The created identity, or <see langword="null"/> with <paramref name="reason"/> set.</returns>
    public WorldIdentity? Create(SafeName name, string colorHex, out string reason) {
        // An owned identity's id is spelled into directory names — its catalog file and every user-scoped instance
        // (WorldSessionResolver.MintInstanceName) — so it may carry neither joiner: '$' is expanded by a shell and
        // spells a generated document name, '~' spells a generated file name.
        if (name.Value.AsSpan().IndexOfAny(value0: GeneratedName.Joiner, value1: GeneratedName.FileJoiner) >= 0) {
            reason = $"'{name}' carries '{GeneratedName.Joiner}' or '{GeneratedName.FileJoiner}', the characters Puck reserves for the names it generates; an owned identity's id is spelled into directory names, so write one without either";
            return null;
        }
        if (
            (FindById(id: name) is { } held) &&
            !string.Equals(
                a: held.Id,
                b: name.Value,
                comparisonType: StringComparison.Ordinal
            )
        ) {
            reason = DocumentName.Collision(
                heldFile: WorldDocumentName.DocumentFile(name: held.Id),
                heldName: held.Id,
                otherFile: WorldDocumentName.For(id: name),
                otherName: name
            );
            return null;
        }
        if (
            (Find(name: name) is not null) ||
            (FindById(id: name) is not null)
        ) {
            reason = $"'{name}' already exists";
            return null;
        }

        var occupied = Path.Combine(
            path1: m_directory,
            path2: WorldDocumentName.For(id: name)
        );

        if (
            File.Exists(path: occupied) ||
            Directory.Exists(path: occupied)
        ) {
            reason = $"the catalog path '{Path.GetFileName(path: occupied)}' is already occupied by an entry this boot did not admit — saving there would write over it; repair or remove it (identity.list's refused=/discarded= columns and the boot's stderr lines name it)";
            return null;
        }
        if (m_template is not { } template) {
            reason = $"no character can be minted: {m_templateRefusal}";
            return null;
        }
        var identity = new WorldIdentity(
            document: Seed(
                template: template,
                seed: new WorldIdentitySeed(
                    Color: colorHex,
                    Id: name,
                    Name: name
                )
            ),
            defaults: Defaults
        );

        m_identities.Add(item: identity);
        Persist(identity: identity);
        reason = string.Empty;
        return identity;
    }
    /// <summary>Finds an identity by display name.</summary>
    public WorldIdentity? Find(string name) => m_identities.FirstOrDefault(predicate: identity => string.Equals(
        a: identity.Name,
        b: name,
        comparisonType: StringComparison.OrdinalIgnoreCase
    ));
    /// <summary>Finds an identity by owned-world id, ignoring case — two spellings differing only in case name one
    /// storage location, so they name one identity.</summary>
    public WorldIdentity? FindById(string id) => m_identities.FirstOrDefault(predicate: identity => DocumentName.Comparer.Equals(
        x: identity.Id,
        y: id
    ));
    /// <summary>Resolves a reconnect-stable controller from state-slot references in the owned worlds.</summary>
    public WorldIdentity? PreferredProfile(InputDeviceId device) {
        return device.Persistence == InputDeviceIdentityPersistence.Reconnect &&
            CaptureRosterProfiles().PreferredIds.TryGetValue(device.Value, out var id)
            ? FindById(id)
            : null;
    }

    /// <summary>Captures the local roster's view at a settled authority boundary.</summary>
    public WorldRosterProfiles CaptureRosterProfiles() {
        if (m_rosterProfiles is { } cached && RosterProfilesCurrent(cached)) { return cached; }

        var profiles = ImmutableArray.CreateBuilder<WorldIdentityProjection>(m_identities.Count);
        var documents = new WorldDefinition?[m_identities.Count];
        var preferred = new Dictionary<Guid, string?>();
        var machineId = MachineId.ToString(format: "D");

        for (var index = 0; index < m_identities.Count; index++) {
            var identity = m_identities[index];
            documents[index] = identity.Document;
            profiles.Add(identity.Project());

            if (MachineId == Guid.Empty || identity.Document?.Identity?.Controllers is not { } controllers) { continue; }
            foreach (var slots in controllers) {
                if (identity.TryReadState(slots.MachineState, out var machine) &&
                    machine is { Kind: CellKind.Text, IsSlot: true } &&
                    string.Equals(machine.Cells![0].Value.AsText, machineId, StringComparison.OrdinalIgnoreCase) &&
                    identity.TryReadState(slots.DeviceState, out var device) &&
                    device is { Kind: CellKind.Text, IsSlot: true } &&
                    device.Cells![0].Value.AsText is { Length: 36 } stored &&
                    Guid.TryParseExact(stored, "D", out var deviceId) &&
                    !preferred.TryAdd(deviceId, identity.Id)) {
                    preferred[deviceId] = null;
                }
            }
        }

        m_rosterProfileDocuments = documents;
        return m_rosterProfiles = new WorldRosterProfiles(
            profiles.MoveToImmutable(),
            preferred.Where(entry => entry.Value is not null).ToFrozenDictionary(entry => entry.Key, entry => entry.Value!)
        );
    }

    private bool RosterProfilesCurrent(WorldRosterProfiles cached) {
        if (cached.Catalog.Length != m_identities.Count) { return false; }
        for (var index = 0; index < m_identities.Count; index++) {
            var identity = m_identities[index];
            if (!ReferenceEquals(m_rosterProfileDocuments[index], identity.Document) || cached.Catalog[index] != identity.Project()) {
                return false;
            }
        }
        return true;
    }
    /// <summary>Stores a controller preference as two text slots in the selected owned world.</summary>
    public void RememberPreferredController(WorldIdentity profile, InputDeviceId device) {
        if (
            (device.Persistence != InputDeviceIdentityPersistence.Reconnect) ||
            (MachineId == Guid.Empty) ||
            (profile.Document?.Identity is not { } definition)
        ) {
            return;
        }
        var slots = new WorldControllerStateSlots(
            MachineState: WorldIdentityRows.ControllerMachine(device: device.Value),
            DeviceState: WorldIdentityRows.ControllerDevice(device: device.Value)
        );

        profile.WriteState(row: new WorldStateRow(
            Name: slots.MachineState,
            Kind: CellKind.Text,
            Cells: [new StateCell(
                    Key: WorldStateRow.SlotKey,
                    Value: CellValue.Text(value: MachineId.ToString(format: "D"))
                )]
        ));
        profile.WriteState(row: new WorldStateRow(
            Name: slots.DeviceState,
            Kind: CellKind.Text,
            Cells: [new StateCell(
                    Key: WorldStateRow.SlotKey,
                    Value: CellValue.Text(value: device.Value.ToString(format: "D"))
                )]
        ));
        profile.ReplaceDocument(document: profile.Document with { Identity = definition with { Controllers = [.. (definition.Controllers ?? []), slots] } });
        Persist(identity: profile);
    }
    /// <summary>Adopts a pulled cloud copy of an owned world: replaces the in-memory identity that shares its id (or
    /// adds a new one), then persists it locally through the ordinary save path. The caller has already validated the
    /// document through the boot loader's gate — which means its id already survived <see cref="SafeName"/>'s
    /// JSON parse — so what is left to refuse here is a document without an identity section at all, and a document
    /// whose id collides with a local id in case only. The cloud namespace is case-SENSITIVE and this catalog's
    /// directory is not, so <c>Amber</c> and <c>amber</c> are two blobs that would adopt onto one local file:
    /// refusing by name is what keeps a pull from replacing a world it never named.</summary>
    /// <param name="document">The validated world document to adopt.</param>
    /// <param name="reason">What happened — replaced, added, or why it was refused.</param>
    /// <returns>Whether the document was adopted.</returns>
    public bool ReplaceFromSync(WorldDefinition document, out string reason) {
        ArgumentNullException.ThrowIfNull(argument: document);
        if (m_recordingTapes > 0) {
            reason = $"{nameof(WorldOwnedWorldSyncRefusal.PullWhileRecording)}: a tape is recording, and a pull would change an owned identity the tape cannot carry (an owned document never enters a tape); stop the recording first";
            return false;
        }
        if (document.Identity is null) {
            reason = "document has no identity section";
            return false;
        }
        if (!WorldIdentity.TryValidateSpacesAgainstHost(identitySpaces: document.Spaces, hostSpaces: m_hostSpaces, out reason)) {
            return false;
        }
        string id = document.Identity.Id;
        var index = m_identities.FindIndex(match: candidate => DocumentName.Comparer.Equals(
            x: candidate.Id,
            y: id
        ));
        WorldIdentity adopted;

        if (index >= 0) {
            if (!string.Equals(
                a: m_identities[index].Id,
                b: id,
                comparisonType: StringComparison.Ordinal
            )) {
                reason = DocumentName.Collision(
                    heldFile: WorldDocumentName.DocumentFile(name: m_identities[index].Id),
                    heldName: m_identities[index].Id,
                    otherFile: WorldDocumentName.DocumentFile(name: id),
                    otherName: id
                );
                return false;
            }
            // In place: an id names one live object, so a seat bound to this identity follows the pull.
            adopted = m_identities[index];
            adopted.ReplaceOwnedDocument(document: document);
            reason = "replaced the local copy";
        } else {
            adopted = new WorldIdentity(
                document: document,
                defaults: Defaults
            );
            m_identities.Add(item: adopted);
            reason = "added a new owned world";
        }
        Persist(identity: adopted);
        return true;
    }
    /// <summary>Refuses, before anything is restored, a checkpoint whose owned documents' asset directories do not
    /// resolve under this catalog's roots.</summary>
    /// <param name="checkpoint">The captured section.</param>
    /// <exception cref="ArgumentNullException"><paramref name="checkpoint"/> is <see langword="null"/>.</exception>
    /// <exception cref="InvalidOperationException">A document's asset directory does not resolve here; the message
    /// names the document.</exception>
    public void ValidateCheckpoint(WorldOwnedWorldsCheckpoint checkpoint) {
        ArgumentNullException.ThrowIfNull(argument: checkpoint);

        for (var index = 0; (index < checkpoint.Documents.Count); index++) {
            if (!TryResolve(
                directory: out _,
                document: checkpoint.Documents[index],
                reason: out var reason
            )) {
                throw new InvalidOperationException(message: $"the checkpoint's owned world #{index} cannot be restored: {reason}");
            }
        }
    }
    /// <summary>Restores every identity from a previously captured checkpoint, each document resolving its assets
    /// under this catalog's roots. The identity list is replaced wholesale — this never merges onto whatever the
    /// directory load already seeded.</summary>
    /// <param name="checkpoint">The captured section.</param>
    /// <exception cref="ArgumentNullException"><paramref name="checkpoint"/> is <see langword="null"/>.</exception>
    /// <exception cref="InvalidOperationException">A document's asset directory does not resolve here.</exception>
    public void Restore(WorldOwnedWorldsCheckpoint checkpoint) {
        ValidateCheckpoint(checkpoint: checkpoint);
        m_identities.Clear();

        foreach (var document in checkpoint.Documents) {
            _ = TryResolve(
                directory: out var directory,
                document: document,
                reason: out _
            );
            m_identities.Add(item: new WorldIdentity(
                defaults: Defaults,
                document: WorldDefinitionSerialization.Deserialize(
                    documentDirectory: directory,
                    utf8Json: document.DefinitionJson
                )
            ));
        }

        m_revision = checkpoint.Revision;
    }
    /// <summary>Persists one identity, preserving the derivation of the file it overwrites — the same
    /// <see cref="WorldDefinitionSerialization.SavePreservingImports"/> contract <c>world.save</c> runs for the live
    /// world's own document, applied to an owned world's own catalog file. An identity whose file imports documents
    /// (hand-placed in <see cref="FilePath"/>'s <c>basis/</c> subdirectory, outside this catalog's own
    /// <c>*.world.json</c> glob) keeps that derivation across every save; a flat identity keeps
    /// writing flat. <see cref="Revision"/> advances only when the write actually changed the file's bytes, so a
    /// caller that re-saves an identity already matching disk (e.g. a push publishing live state before resolving
    /// its chain) never dirties the catalog by itself.
    /// <para>Only an identity this catalog owns is saved. A visitor — an identity another authority's traveler
    /// arrived as — is refused by name, so a destination never writes a traveler into its own catalog.</para></summary>
    /// <param name="identity">The identity to persist.</param>
    /// <param name="reason">Why the identity was refused or its file could not be saved, or empty on success.</param>
    /// <returns><see langword="true"/> when the identity was saved.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="identity"/> is <see langword="null"/>.</exception>
    public bool TrySave(WorldIdentity identity, out string reason) {
        ArgumentNullException.ThrowIfNull(argument: identity);
        if (
            !Owns(identity: identity) ||
            (identity.Document is not { } document) ||
            (document.Identity is not { } identitySection)
        ) {
            reason = NotOwned(identity: identity);
            return false;
        }
        if (!m_persist) {
            reason = string.Empty;
            return true;
        }
        var path = Path.Combine(
            path1: m_directory,
            path2: WorldDocumentName.For(id: identitySection.Id)
        );
        // A change detector, never a correctness input: the write below happens either way, and a file this process
        // cannot read right now is indistinguishable from one whose bytes are about to differ, so an unreadable
        // "before" takes the same arm an absent one takes and Revision advances. Throwing here would throw out of
        // the constructor, since seeding saves.
        byte[]? before;

        try {
            before = (File.Exists(path: path)
                ? File.ReadAllBytes(path: path)
                : null
            );
        } catch (Exception exception) when ((exception is IOException or UnauthorizedAccessException)) {
            before = null;
        }

        string note;

        try {
            _ = WorldDefinitionSerialization.SavePreservingImports(
                catalog: m_machineCatalog,
                catalogFingerprint: m_catalogFingerprint,
                definition: document,
                imports: out _,
                note: out note,
                path: path
            );
            if (
                (before is null) ||
                !before.AsSpan().SequenceEqual(other: File.ReadAllBytes(path: path))
            ) {
                m_revision++;
            }
        } catch (Exception exception) when ((exception is IOException or UnauthorizedAccessException)) {
            // An arrival may already be durable. Report the file refusal so its caller can finish binding the owned
            // identity and recording the arrival, rather than stranding a committed seat on its travelling copy.
            reason = $"could not save identity '{identity.Id}' ('{Path.GetFileName(path: path)}'): {WorldDocumentLabel.Failure(exception: exception)}";
            return false;
        }

        if (note.Length > 0) {
            if (m_narrationHub is { HasNarrationSink: true }) {
                m_narrationHub?.Narrate(
                    channel: "identity",
                    text: $"[identity] {note}"
                );
            }
        }
        reason = string.Empty;
        return true;
    }

    // Saves an identity for a caller that has no refusal to return, and answers how far the save reached. Any refusal, a
    // file this process cannot write included, is narrated rather than dropped, so a write that never reached disk is
    // never silent, and the answer is Uncertain rather than a success.
    private WorldWriteDurability Persist(WorldIdentity identity) {
        if (!TrySave(
            identity: identity,
            reason: out var reason
        )) {
            Narrate(text: $"[identity] {reason}");
            return WorldWriteDurability.Uncertain;
        }

        return (m_persist ? WorldWriteDurability.Durable : WorldWriteDurability.Applied);
    }

    /// <summary>Persists every owned world.</summary>
    public void Save() {
        foreach (var identity in m_identities) {
            Persist(identity: identity);
        }
    }
    /// <summary>Returns whether this catalog owns <paramref name="identity"/>: it is one of the identities the catalog
    /// holds, not an identity that merely shares an id with one.</summary>
    /// <param name="identity">The identity.</param>
    /// <returns><see langword="true"/> when the catalog owns it.</returns>
    public bool Owns(WorldIdentity identity) => m_identities.Contains(item: identity);

    private string NotOwned(WorldIdentity identity) => $"identity '{identity.Id}' is not owned by this catalog, so it is never saved there";

    /// <summary>Asks an owned world to apply one tick-stamped durable-state operation.</summary>
    public WorldDocumentSubmissionReceipt Submit(WorldDocumentSubmission submission) {
        var receipt = Decide(submission: submission);

        m_lastReceipt = receipt;
        ReceiptTap?.Invoke(obj: receipt);
        return receipt;
    }
    /// <summary>Reads one owner-granted durable slot for a visited world's tick boundary.</summary>
    public bool TryReadDurableState(string ownerId, string sourceDocumentId, string slot, ActionStateKind kind, out DurableStateValue value, out string reason) {
        value = default;
        if (
            (FindById(id: ownerId) is not { } owner) ||
            (owner.Document is not { } document)
        ) {
            reason = $"owner world '{ownerId}' is unavailable";
            return false;
        }
        var principal = Grantee.Document(id: sourceDocumentId);
        var subject = GrantSubject.State(name: slot);

        if (!document.Grants.Any(predicate: grant => ((grant.Grantee == principal) && (grant.Capability == WorldCapability.Observe) && (grant.Subject == subject)))) {
            reason = $"{principal.Describe()} has no read grant for {subject.Describe()}";
            return false;
        }
        if (!owner.TryReadState(
            name: slot,
            row: out var row
        )) {
            reason = $"unknown slot '{slot}'";
            return false;
        }
        switch (row, kind) {
            case ( { Kind: CellKind.Fixed, IsSlot: true } fixedRow, ActionStateKind.Counter):
                value = new DurableStateValue(
                    Name: slot,
                    Value: Puck.Maths.FixedQ4816.FromRawBits(value: fixedRow.Cells![0].Value.AsFixed),
                    TimerTicks: 0
                );
                reason = string.Empty;
                return true;
            // A tick count crosses as an unsigned quantity, so a negative cell cannot be read as one. That is a
            // DIFFERENT refusal from a kind mismatch and says so: the row a caller named is the right kind and holds a
            // value this lane cannot represent. It is reachable only on a row that does NOT declare Min 0 — declaring
            // it is what makes an Int row a timer, and the write door and the document validator both hold that floor.
            case ( { Kind: CellKind.Int, IsSlot: true } intRow, ActionStateKind.Timer):
                if (intRow.Cells![0].Value.AsInt < 0) {
                    reason = $"{subject.Describe()} holds {intRow.Cells![0].Value.AsInt}, which no tick count can carry — an int row read as a timer must declare a minimum of 0";
                    return false;
                }
                value = new DurableStateValue(
                    Name: slot,
                    Value: Puck.Maths.FixedQ4816.Zero,
                    TimerTicks: checked((ulong)intRow.Cells![0].Value.AsInt)
                );
                reason = string.Empty;
                return true;
            default:
                reason = $"{subject.Describe()} has the wrong storage kind";
                return false;
        }
    }
    /// <summary>Writes one fact on an identity's facts row, the one door a rule effect and the console share. An
    /// identity this catalog owns is persisted when the row changed, through the same save every other identity edit
    /// takes. A visitor — an identity another authority's traveler arrived as — keeps the fact on its travelling row,
    /// which its next crossing carries on and its own authority adopts when it comes home; nothing is saved here. An
    /// identity carrying an owned document this catalog does not own is refused by name and left unchanged.</summary>
    /// <param name="identity">The identity to write.</param>
    /// <param name="key">The fact's full stored key.</param>
    /// <param name="value">The fact's integer value.</param>
    /// <param name="writer">Who writes it: <see cref="WorldIdentityWriter.Home"/> for the identity's own console doors,
    /// or the executing world's package for a rule, which writes only its own namespace and never a home-scoped
    /// fact.</param>
    /// <param name="changed">Whether the identity's row changed.</param>
    /// <param name="durability">How far the write reached: <see cref="WorldWriteDurability.Durable"/> once an owned
    /// identity's save landed, <see cref="WorldWriteDurability.Applied"/> for a visitor's travelling row or a catalog
    /// that saves nothing, <see cref="WorldWriteDurability.Uncertain"/> when the save failed.</param>
    /// <param name="reason">Why the write was refused or its save failed, or empty.</param>
    /// <returns><see langword="true"/> when the fact is in place in memory.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="identity"/> is <see langword="null"/>.</exception>
    public bool TrySetFact(WorldIdentity identity, CellName key, long value, WorldIdentityWriter writer, out bool changed, out WorldWriteDurability durability, out string reason) {
        ArgumentNullException.ThrowIfNull(argument: identity);

        var owned = Owns(identity: identity);

        durability = WorldWriteDurability.Refused;
        if (
            !owned &&
            (identity.Document is not null)
        ) {
            changed = false;
            reason = NotOwned(identity: identity);

            return false;
        }
        if (!identity.TrySetFact(
            changed: out changed,
            key: key,
            reason: out reason,
            value: value,
            writer: writer
        )) {
            return false;
        }

        durability = ((owned && changed) ? Persist(identity: identity) : (owned ? (m_persist ? WorldWriteDurability.Durable : WorldWriteDurability.Applied) : WorldWriteDurability.Applied));
        reason = ((durability == WorldWriteDurability.Uncertain) ? $"fact '{key}' on identity '{identity.Id}' is applied but its save failed" : string.Empty);
        return true;
    }
    /// <summary>Installs a record-store stage into its identity, the one door a rule's claim, release and field write
    /// reach an identity through: an owned identity saves the store and the award id that credits it in one durable
    /// write; a visitor keeps the store on its travelling records, which its owner adopts when it comes home. An award
    /// this identity has already credited is answered from its ledger and installs nothing, so a resubmission (a world
    /// re-running ticks from an image) never credits twice.</summary>
    /// <param name="stage">The stage, every write of which its writer was admitted for.</param>
    /// <param name="award">The award id the stage credits, or <see langword="null"/> for a write no resubmission can
    /// repeat.</param>
    /// <param name="durability">How far the stage reached.</param>
    /// <param name="reason">Why it was refused or its save failed, or empty.</param>
    /// <returns><see langword="true"/> when the store holds the stage's writes in memory, or already credited the
    /// award.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="stage"/> is <see langword="null"/>.</exception>
    public bool TryCommit(WorldIdentityStage stage, CellName? award, out WorldWriteDurability durability, out string reason) {
        ArgumentNullException.ThrowIfNull(argument: stage);

        var identity = stage.Identity;
        var owned = Owns(identity: identity);

        durability = WorldWriteDurability.Refused;
        if (!owned && (identity.Document is not null)) {
            reason = NotOwned(identity: identity);
            return false;
        }
        if (owned && (award is { } credited) && identity.HoldsAward(award: credited)) {
            durability = (m_persist ? WorldWriteDurability.Durable : WorldWriteDurability.Applied);
            reason = $"award '{credited}' is already credited";
            return true;
        }
        if (!identity.Apply(stage: stage, reason: out reason)) {
            return false;
        }
        if (!owned) {
            durability = WorldWriteDurability.Applied;
            return true;
        }
        if ((award is { } id) && !identity.TryRecordAward(award: id, reason: out reason)) {
            Narrate(text: $"[identity] {reason}");
        }
        durability = Persist(identity: identity);
        reason = ((durability == WorldWriteDurability.Uncertain) ? $"identity '{identity.Id}' record store is applied but its save failed" : string.Empty);
        return true;
    }
    /// <summary>Adopts into an identity this catalog owns what its own traveler carried home — the facts and records
    /// (<see cref="WorldIdentity.TryAdopt"/>) and nothing else — and saves it.</summary>
    /// <param name="owned">The identity the traveler left with.</param>
    /// <param name="carried">The identity the traveler arrived as, rebuilt from its projection.</param>
    /// <param name="reason">The first carried value refused, or why <paramref name="owned"/> was not saved; empty when
    /// everything was adopted and saved.</param>
    /// <returns><see langword="true"/> when everything was adopted and saved.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="owned"/> or <paramref name="carried"/> is
    /// <see langword="null"/>.</exception>
    public bool TryAdopt(WorldIdentity owned, WorldIdentity carried, out string reason) {
        ArgumentNullException.ThrowIfNull(argument: owned);
        ArgumentNullException.ThrowIfNull(argument: carried);
        if (!Owns(identity: owned)) {
            reason = NotOwned(identity: owned);

            return false;
        }

        var adopted = owned.TryAdopt(
            carried: carried,
            reason: out var adoptReason
        );
        var saved = TrySave(
            identity: owned,
            reason: out var saveReason
        );

        reason = (adopted
            ? saveReason
            : adoptReason);

        return (adopted && saved);
    }
}
