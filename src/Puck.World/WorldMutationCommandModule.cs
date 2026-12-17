using System.Globalization;
using System.Text.Json;
using Puck.Commands;
using Puck.Launcher;
using Puck.Audio.Mixing;
using Puck.World.Protocol;
using Puck.World.Machines;
using Puck.World.Server;
using static Puck.World.WorldCommandDefinition;

namespace Puck.World;

/// <summary>
/// The dev reflection of the world-mutation protocol — the console surface an agent (or a deterministic test) molds a
/// running world through over stdin, reusing the SAME <see cref="WorldMutation"/> messages the editor drives. Every
/// row-valued verb takes ONE inline-JSON argument in the exact wire shape of the document section (no
/// second grammar, parsed through <see cref="WorldJsonContext"/>); a parse error echoes inline and submits
/// nothing. Every mutation verb routes <see cref="CommandRouting.Simulation"/>, so it buffers on the server and the
/// stdin barrier serializes a following <c>world.status</c> read-after-write for free; the server's own loud accept/
/// reject line is printed when the buffered edit applies at the tick boundary. <c>world.status</c> and <c>world.save</c>
/// are Immediate reads of the server's live definition and journal. This is a SEPARATE module from
/// <see cref="WorldCommandModule"/> to keep that class under its analyzer ceilings.
/// </summary>
/// <remarks>JSON arguments must be a single whitespace-free token (compact JSON): the console tokenizer that identifies
/// the verb would otherwise split the object, and the raw line the handler parses is reconstructed from the submitted
/// text. The verbs read that raw line, so quotes survive.
/// <para>Every mutation here carries the identity its ingress door stamped
/// (see <see cref="CommandContext.Principal"/>) — Console for a typed line, the pressing seat's own claim for a bound
/// one — and that identity is not a formality: <see cref="WorldServer"/>'s per-section <see cref="WorldCapability.Mutate"/>
/// grant check applies to EVERY submitted mutation regardless of which module produced it, so revoking a
/// principal's grant over a section refuses that principal's writes here exactly like any other's.</para></remarks>
internal sealed class WorldMutationCommandModule(WorldServer server, IServerLink link, WorldDeferredVerbEchoes echoes, WorldDefinitionSource definitionSource, WorldRenderSettings renderSettings, Client.WorldAudioDirector audioDirector, PresentPacingControl pacing, Client.WorldBindingBarVisibility bindingBarVisibility, Client.WorldTextCatalog textCatalog, WorldMachineCatalog machineCatalog, WorldScheduleRoot scheduleRoot, WorldReload reload, Client.WorldSeatAuthorityRouter seatRouter, WorldHostNotices notices) : ICommandModule {
    private static readonly CommandForms WorldKitDefaultForms = CommandForms.Of(verb: "world.kit.default", "<name>");
    private static readonly CommandForms WorldGrantSetForms = CommandForms.Of(verb: "world.grant.set", WorldGrantCommandModule.GrantForm);
    private static readonly CommandForms WorldGrantRemoveForms = CommandForms.Of(verb: "world.grant.remove", WorldGrantCommandModule.RevokeForm);
    private static readonly CommandForms WorldPopulationDefaultsForms = CommandForms.Of(verb: "world.population.defaults", "<local> <network>");
    private static readonly CommandForms WorldPlacementGetForms = CommandForms.Of(verb: "world.placement.get", "<id>");
    private static readonly CommandForms WorldUndoForms = CommandForms.Of(verb: "world.undo", "[n]");
    private static readonly CommandForms WorldRedoForms = CommandForms.Of(verb: "world.redo", "[n]");
    private static readonly CommandForms WorldSaveForms = CommandForms.Of(verb: "world.save", "[path]");
    private static readonly CommandForms WorldSaveStateForms = CommandForms.Of(verb: "world.save.state", "<table> [table...]");
    private static readonly CommandForms WorldLoadForms = CommandForms.Of(verb: "world.load", "<path> [force]");
    private static readonly CommandForms WorldTextForms = CommandForms.Of(verb: "world.text", "[font]");
    private static readonly CommandForms WorldAdmissionForms = CommandForms.Of(verb: "world.admission", "add <row-json>", "remove <domain> [subject]", "pin <subject> <spki-base64>");
    private static readonly CommandForms WorldFormulaForms = CommandForms.Of(verb: "world.formula", "[shape:<type>|blend:<blend>]");

    // Buffer a mutation over the link and return a quiet ack — the server prints the loud accept/reject line when the
    // buffered edit applies at the tick boundary, and the barrier guarantees a following world.status sees the result.
    // world.load's own trailing-token grammar: <path> [force], where `force` is recognized only as the LAST token.
    // Delegated to WorldCommandArguments so BOTH ends of the reconstruction split the line the way the registry's own
    // tokenizer split it: the hand-rolled `anyOf: [' ', '\t']` scan that used to sit here found no separator in
    // `world.load <path>\vforce`, so the flag the tokenizer had already separated was absorbed into the path and the
    // load refused a file name nobody wrote. Empty/whitespace-only input (after stripping a trailing "force") fails.
    private static bool TryParseLoadArgs(CommandContext context, in WireArgs args, out string path, out bool force) {
        path = WorldCommandArguments.RawBeforeKeyword(
            args: in args,
            context: context,
            keyword: "force",
            leadingTokens: 1,
            present: out force
        );

        return !string.IsNullOrWhiteSpace(value: path);
    }

    // world.undo and world.redo: one optional positive count, submitted as the acting principal's own journal step. Any
    // principal may submit one and a binding may name it, since the step reaches only the principal's own edits and the
    // authority admits it as it would admit those edits (WorldPersistence.ApplyUndo). A seat playing in another world's
    // authority steps there, through its route's submission door, where its edits were journaled under the principal that
    // connection stamps; that verdict arrives through observation, so the request is echoed rather than awaited.
    private CommandDefinition JournalStep(CommandForms forms, bool redo, string description) {
        var verb = (redo ? "world.redo" : "world.undo");

        return CommandDefinition.WithWireArgs(
            audience: CommandAudience.Anyone,
            bindability: CommandBindability.Bindable,
            name: verb,
            description: description,
            forms: forms,
            routing: CommandRouting.Simulation,
            handler: (context, args) => {
                if (scheduleRoot.RefuseInsideArmedRun(
                    definition: server.ReadView(context: context).Definition,
                    verb: verb
                ) is { } armed) {
                    return CommandResult.Error(output: armed);
                }

                var count = 1;

                if (
                    (args.Count >= 1) &&
                    (!args.TryInt(
                    index: 0,
                    value: out count
                ) || (count < 1))
                ) {
                    return CommandResult.Error(output: $"[{verb}: bad count '{args[0].ToString()}' — a positive integer]");
                }
                if (
                    (context.Principal.Kind == PrincipalKind.Seat) &&
                    (seatRouter.TryRoute(slot: context.Principal.Index) is { } route) &&
                    !WorldDefinitionLoader.IsBootInstance(name: route.Endpoint.Identity)
                ) {
                    route.Endpoint.Submissions.SubmitUndo(count: count, principal: context.Principal, redo: redo);

                    return new CommandResult(Output: string.Create(provider: CultureInfo.InvariantCulture, handler: $"[{verb}: {count} submitted instance:{route.Endpoint.Identity}]"));
                }

                return link.SubmitUndo(
                    echoes: echoes,
                    verb: verb,
                    count: count,
                    principal: context.Principal,
                    redo: redo
                );
            }
        );
    }

    /// <inheritdoc/>
    public IEnumerable<CommandDefinition> GetCommands() {
        yield return Simulation(
            audience: CommandAudience.Anyone,
            name: "world.kit.default",
            description: $"Sets the default seat kit (by name): {WorldKitDefaultForms.Spelling}. Rejected if the name matches no kit row.",
            forms: WorldKitDefaultForms,
            handler: (context, args) => {
                if (args.Count != 1) {
                    return WorldKitDefaultForms.Refuse();
                }

                return link.Submit(
                    echoes: echoes,
                    mutation: new WorldMutation.SetDefaultSeatKit(
                        Principal: context.Principal,
                        Name: args[0].ToString()
                    ),
                    verb: "world.kit.default"
                );
            }
        );
        yield return Simulation(
            audience: CommandAudience.Anyone,
            name: "world.population.defaults",
            description: $"Sets the census defaults (document-only; the live census stays the world.population verb): {WorldPopulationDefaultsForms.Spelling}, where <local> (0..4) is how many LEADING seats author 'eager', and every seat from <local> on authors 'onDemand'.",
            forms: WorldPopulationDefaultsForms,
            handler: (context, args) => {
                if (
                    (args.Count != 2) ||
                    !args.TryInt(
                    index: 0,
                    value: out var local
                ) ||
                    !args.TryInt(
                    index: 1,
                    value: out var network
                )
                ) {
                    return WorldPopulationDefaultsForms.Refuse();
                }

                if (
                    (local < 0) ||
                    (local > WorldBodiesLimits.LocalSeatCount)
                ) {
                    return CommandResult.Error(output: $"[world.population.defaults: local must be 0..{WorldBodiesLimits.LocalSeatCount}]");
                }

                var seatActivation = new SeatActivationPolicy[WorldBodiesLimits.LocalSeatCount];

                for (var slot = 0; (slot < seatActivation.Length); slot++) {
                    seatActivation[slot] = ((slot < local)
                        ? SeatActivationPolicy.Eager
                        : SeatActivationPolicy.OnDemand
                    );
                }

                // This verb owns the census figures alone; the spawn policy is world.population.spawn's, and each composes
                // against the population row at application time, so the two never revert each other.
                return link.Submit(
                    echoes: echoes,
                    mutation: new WorldMutation.SetPopulationCensus(
                        Principal: context.Principal,
                        SeatActivation: seatActivation,
                        NetworkPlayers: network
                    ),
                    verb: "world.population.defaults"
                );
            }
        );
        yield return CommandDefinition.WithWireArgs(
            audience: CommandAudience.Anyone,
            bindability: CommandBindability.Unbindable,
            name: "world.placement.get",
            description: $"Reads one live placement row as its exact WorldPlacement JSON shape: {WorldPlacementGetForms.Spelling}.",
            forms: WorldPlacementGetForms,
            handler: (context, args) => {
                if (args.Count != 1) {
                    return WorldPlacementGetForms.Refuse();
                }

                var id = args[0].ToString();

                if (WorldDefinitionRows.FindPlacement(
                    placements: server.ReadView(context: context).Definition.Placements,
                    id: id
                ) is not { } placement) {
                    return CommandResult.Error(output: $"[world.placement.get: no placement row named '{id}']");
                }

                return new CommandResult(Output: JsonSerializer.Serialize(
                    value: placement,
                    jsonTypeInfo: WorldJsonContext.Default.WorldPlacement
                ));
            }
        );
        yield return Simulation(
            audience: CommandAudience.Anyone,
            name: "world.grant.set",
            description: $"Upserts a document-authored grant row (see WorldDefinition.Grants) — the FULL world.grant token grammar, masks included: {WorldGrantSetForms.Spelling}. Each mask still obeys its own carriage rule (verbs: only on mutate section:<name> or edit state:<name>; writes: only on mutate state:<name>), refused by name at the same door a live grant hits. Additionally accepts a document:<id> grantee, which world.grant refuses: a document grantee is meaningless in the LIVE table (the cross-document durable-state write-back channel reads its grants off the owner's document), so this verb is the ONLY place that capability is authorable — in session, through the ordered domain and the journal, like every other document mutation. DOCUMENT-ONLY, like world.row.set addons: applies at the NEXT BOOT through the identical WorldServer.Grant path world.grant itself submits through, so an illegitimate or conflicting row (including a missing/refused budget or a missing verb mask on an untrusted mutate row) prints the same loud accept/reject line an operator would see typing it live — this verb never touches the LIVE grant table world.grant/world.revoke administer. Replaces the row matching the SAME (grantee, capability, subject); a bare re-set changes only the trailing tokens actually supplied.",
            forms: WorldGrantSetForms,
            handler: (context, args) => {
                // verbsAllowed: the write-back channel's mask had no in-session author before this — the ONLY way to
                // set one was hand-editing an owned world's JSON outside the process, which the unification contract
                // refuses on its face. Both masks ride here (the row's own carriage rules, enforced identically at
                // the grant door, decide which one a given row may actually carry).
                if (!WorldGrantCommandModule.TryParseGrant(
                    args: args,
                    exclusiveAllowed: true,
                    forms: WorldGrantSetForms,
                    grant: out var grant,
                    error: out var error,
                    channels: server.Population.Channels,
                    targets: server.Population.TargetRegisters,
                    verbsAllowed: true
                )) {
                    return error;
                }

                return link.Submit(
                    echoes: echoes,
                    mutation: new WorldMutation.UpsertGrant(
                        Principal: context.Principal,
                        Row: grant
                    ),
                    verb: "world.grant.set"
                );
            }
        );
        yield return Simulation(
            audience: CommandAudience.Anyone,
            name: "world.grant.remove",
            description: $"Removes a document-authored grant row by (grantee, capability, subject) — exclusive is ignored, matching world.revoke's own shape: {WorldGrantRemoveForms.Spelling}. DOCUMENT-ONLY; the live grant table world.grant/world.revoke administer is untouched.",
            forms: WorldGrantRemoveForms,
            handler: (context, args) => {
                if (!WorldGrantCommandModule.TryParseGrant(
                    args: args,
                    exclusiveAllowed: false,
                    forms: WorldGrantRemoveForms,
                    grant: out var grant,
                    error: out var error
                )) {
                    return error;
                }

                return link.Submit(
                    echoes: echoes,
                    mutation: new WorldMutation.RemoveGrant(
                        Principal: context.Principal,
                        Target: grant
                    ),
                    verb: "world.grant.remove"
                );
            }
        );
        yield return Simulation(
            audience: CommandAudience.Operator,
            name: "world.reset",
            description: "Resets the running world to its BASE — the last world.save, or the boot document if never saved (the same base world.undo replays from; world.save compacts the base): world.reset. An ordered-domain submission like any other write: buffers, applies at the tick boundary, journal clears, admitted peer CONNECTIONS survive with their admission grant re-minted, screens/bodies/population re-derive from the base document. Profiles/player documents are UNTOUCHED — player data is not world state. The accept echo names what the base actually is. Fully replay-compatible: captured on the tape, CAS-pinned by a sha256-64 hash of the base's own canonical bytes at apply time — a re-drive refuses BY NAME rather than silently reproducing a base that has moved since the recording was made.",
            handler: (context, _) => {
                return link.SubmitRebuild(
                    echoes: echoes,
                    request: new WorldRebuildRequest(
                        Kind: WorldRebuildKind.Reset,
                        Definition: null,
                        Origin: null,
                        Force: false
                    ),
                    principal: context.Principal,
                    verb: "world.reset"
                );
            }
        );
        yield return Simulation(
            audience: CommandAudience.Host,
            name: "world.load",
            description: $"Loads a DIFFERENT world file and rebuilds from it — the loaded document becomes the new base (fully validated off disk, then re-validated at the apply boundary → swap → derived rebuild → journal RESET): {WorldLoadForms.Spelling}. Refused (naming world.save/world.reset/force as the outs) while the journal is DIRTY unless force is passed — a load discards unsaved work, and doing that silently is dishonest. A missing/invalid file, or the every-section Mutate hold world.load/world.undo have always needed, leaves the running world untouched and echoes a loud line naming why. Fully replay-compatible: captured on the tape, CAS-pinned by a sha256-64 hash of the exact bytes read off disk — a re-drive re-reads the same path and refuses BY NAME if the file has moved since the recording was made. The accept echo names the new origin.",
            forms: WorldLoadForms,
            handler: (context, args) => {
                if (scheduleRoot.RefuseInsideArmedRun(
                    definition: server.ReadView(context: context).Definition,
                    verb: "world.load"
                ) is { } loadArmed) {
                    return CommandResult.Error(output: loadArmed);
                }

                if (!TryParseLoadArgs(
                    args: in args,
                    context: context,
                    force: out var force,
                    path: out var path
                )) {
                    return WorldLoadForms.Refuse();
                }

                var fullPath = Path.GetFullPath(path: path);

                // The console-side validate (ApplyRebuild revalidates the SAME candidate again at the tick boundary
                // below) — both reuse server.Neighbours, the ONE live-session resolver this repository wires (a
                // document SWAP, not a per-mutation check; see WorldServer.Neighbours' own remarks).
                if (!WorldDefinitionLoader.TryLoadFileForAdmission(
                    keys: WorldPrivateDrawKeys.Preview,
                    admission: out var admission,
                    catalog: machineCatalog,
                    contentHash: out var contentHash,
                    documents: server.RebuildDocuments,
                    instanceIdentity: server.InstanceIdentity,
                    neighbours: server.ResolveRebuildNeighbours(path: fullPath),
                    path: fullPath,
                    reason: out var reason
                )) {
                    return CommandResult.Error(output: $"[world.load: {reason}]");
                }

                var loaded = admission!.Definition;

                if (!textCatalog.TryValidate(
                    definition: loaded,
                    origin: fullPath,
                    reason: out reason
                )) {
                    return CommandResult.Error(output: $"[world.load: text assets refused: {reason}]");
                }

                return link.SubmitRebuild(
                    echoes: echoes,
                    request: new WorldRebuildRequest(
                        ContentHash: contentHash,
                        Definition: loaded,
                        Force: force,
                        Kind: WorldRebuildKind.Load,
                        Origin: new WorldRebuildOrigin.File(Path: fullPath)
                    ),
                    principal: context.Principal,
                    verb: "world.load"
                );
            }
        );
        // Re-reading the authority document is operator work, just as loading or undoing it is. It runs between ticks:
        // the source compiles and diffs on the thread pool (WorldReload) and the authority installs it at a tick
        // boundary, while the issuing session holds its later lines for the verdict.
        yield return CommandDefinition.WithWireArgs(
            bindability: CommandBindability.Unbindable,
            routing: CommandRouting.Immediate,
            audience: CommandAudience.Host,
            name: "world.reload",
            description: $"Re-reads each running world's CURRENT document origin from disk and rebuilds from it — the artist external-edit loop: edit the JSON or .puck source externally, world.reload, no restart: {WorldReload.Forms.Spelling}. Every world running in this process reloads, the boot world and each instance a portal, painting or console started beside it, each from its own source, so an edit shows in whichever world it belongs to wherever the seats stand; a trailing instance:<name> reloads that one instance. A world whose source still composes to the revision its authority holds answers that it is unchanged. Each source compiles, validates and diffs against the installed document off the simulation thread, and the authority installs the result at a tick boundary; the issuing session's later lines wait for the verdict. The journal always clears on success (reload IS a fresh read of what is on disk right now, so there is nothing to discard-guard the way world.load does). A missing/invalid file, or a re-read that no longer validates or compiles, leaves the running world untouched and echoes a loud line naming why. Fully replay-compatible: captured on the tape, CAS-pinned by a sha256-64 hash of the bytes read off disk (for .puck, of the document it lowers to, so an edit that lowers identically keeps the pin) — a re-drive re-reads the same path and refuses BY NAME if the document has moved since the recording was made. The accept echo names the re-read origin.",
            forms: WorldReload.Forms,
            handler: (context, args) => {
                if (scheduleRoot.RefuseInsideArmedRun(
                    definition: server.ReadView(context: context).Definition,
                    verb: "world.reload"
                ) is { } reloadArmed) {
                    return CommandResult.Error(output: reloadArmed);
                }

                return reload.Run(args: in args, context: context);
            }
        );
        yield return JournalStep(
            forms: WorldUndoForms,
            redo: false,
            description: $"Undoes the acting principal's own last n edits (default 1: source edits whose reload it submitted, and mutations it submitted), never another principal's, by replaying the journal without them through the same apply path: {WorldUndoForms.Spelling}. An undone edit keeps its place, and world.redo takes it back there until the principal's next edit. Bindable, and any principal may run it: the step is admitted as submitting each undone edit again would be (the same grants), and undoing a source edit also needs the operator. The World's own entries (sweeps, searches, field writes, rule effects, scoped replays) are replayed and never undone, and the verdict names what it undid and the principal's undo and redo depths. Refused by name, naming the row and the other principal, when a later edit by another principal changed a row the undo would change; refused by name, naming host.journalDepth, when n reaches past what a bounded journal has kept — entries beyond that horizon already compacted into the base and cannot be replayed."
        );
        yield return JournalStep(
            forms: WorldRedoForms,
            redo: true,
            description: $"Takes back the first n edits the acting principal's undos removed (default 1), each at the place it held, by replaying the journal with them through the same apply path world.undo takes: {WorldRedoForms.Spelling}. The principal's next edit, a load or a save clears what it can redo. Bindable and admitted as world.undo is. Refused by name, naming the row and the other principal, when a later edit by another principal changed a row the redo would change, and when the principal has nothing to redo."
        );
        yield return CommandDefinition.WithWireArgs(
            audience: CommandAudience.Host,
            bindability: CommandBindability.Unbindable,
            name: "world.save",
            description: $"Writes a SESSION SNAPSHOT of the live world to a file in canonical form (stable member order, invariant numbers, LF newlines, one trailing newline) and compacts the journal (the saved definition becomes the new base, dirty → 0): {WorldSaveForms.Spelling}. The snapshot is the AUTHORED document: the live definition (mutations included), with a moved session lever folded into the section it belongs to when the document authors that section (render levers into render, the master volume into audio, the present target into host, the peer-source default into bodies, magazine selectors into screens) and the host's named machine declarations into machines; a section the document omits stays omitted, and an untouched section is written as authored. No argument writes back to the loaded world file. A .puck target is saved into its source tree: each changed authored node is rewritten in the source that authors it (an import's in the import, a value read from a let in the let), unrelated text is retained, the simulation's state stays as authored, and the recomposed snapshot is proved before writing. A template, compile-time for or module-generated row refuses by name; a generated duplicate requires an authored id. A private-draw source saves its complete live snapshot atomically beside the source, including generated rows. A refused edit can be saved to a JSON target declaring the source as its basis. A target file naming a basis stays a delta: the write is the proved minimal difference over its composed basis chain, and the echo names the preserved basis (or why the save degraded to flat).",
            forms: WorldSaveForms,
            handler: (context, args) => {
                var target = ((args.Count >= 1) ? args.Tail(start: 0) : definitionSource.SourcePath);

                return Save(context: context, verb: "world.save", target: target, write: (snapshot, fingerprint) =>
                    (WorldSaveSnapshot.TryWrite(snapshot, target, definitionSource, server.Compact, machineCatalog, fingerprint, out var result), result));
            }
        );
        yield return CommandDefinition.WithWireArgs(
            audience: CommandAudience.Host,
            bindability: CommandBindability.Unbindable,
            name: "world.save.state",
            description: $"Writes the live cells of the named state tables into the loaded .puck source as their seeds, and nothing else: no other state, section or session lever is saved, and the journal is not compacted, so the edits stay undoable: {WorldSaveStateForms.Spelling}. Each table must be a plain data table (kind, bounds, capacity, overflow and cells only) authored in the loaded root, whose shape is unchanged since the source loaded; a table an import, a template, a compile-time for, an initializer or a family declares, a rule-owned or host-owned row, and a computed row refuse by name. A source with private draws refuses. Run world.reload after editing the table's declaration on disk.",
            forms: WorldSaveStateForms,
            handler: (context, args) => {
                var target = definitionSource.SourcePath;

                if ((args.Count == 0) || !target.EndsWith(value: ".puck", comparisonType: StringComparison.OrdinalIgnoreCase)) {
                    return CommandResult.Error(output: $"[world.save.state: name one or more tables of a world loaded from a .puck source — {WorldSaveStateForms.Spelling}]");
                }
                var tables = new HashSet<string>(comparer: StringComparer.Ordinal);

                for (var index = 0; (index < args.Count); index++) { _ = tables.Add(item: args[index].ToString()); }

                return Save(context: context, verb: "world.save.state", target: target, write: (snapshot, fingerprint) =>
                    (WorldSaveSnapshot.TryWriteStateRows(snapshot, target, tables, definitionSource, machineCatalog, fingerprint, out var result), result));
            }
        );
        yield return CommandDefinition.WithWireArgs(
            audience: CommandAudience.Anyone,
            bindability: CommandBindability.Unbindable,
            name: "world.formula",
            description: $"Reads the engine's own field formulas in their typeset form (SdfFormulaTypesetting), the math a text paint's @formula line shows: with no argument every reference (shape:<type>, blend:<blend>); with one, that formula's equation, its terms (name, symbol, kind) and its step by step, as math markup; {WorldFormulaForms.Spelling}.",
            forms: WorldFormulaForms,
            handler: (context, args) => {
                if (args.Count > 1) {
                    return WorldFormulaForms.Refuse();
                }
                if (args.Count == 0) {
                    return new CommandResult(Output: $"[world.formula: {string.Join(separator: " ", values: Puck.SignedDistance.SdfFormulaTypesetting.All.Select(selector: static formula => formula.Reference))}]");
                }
                if (!Puck.SignedDistance.SdfFormulaTypesetting.TryFind(formula: out var formula, reference: args[0].ToString())) {
                    return CommandResult.Error(output: $"[world.formula: '{args[0]}' names no shape or blend formula; world.formula lists them]");
                }

                var lines = new List<string> { $"[world.formula: {formula.Reference} name={formula.Name}]" };

                lines.AddRange(collection: formula.Equation.Select(selector: static line => $"  equation: {line}"));
                lines.AddRange(collection: formula.Terms.Select(selector: static term => $"  term: {term.Name} symbol={term.Symbol} kind={term.Kind}"));
                lines.AddRange(collection: formula.Steps.Select(selector: static step => $"  step{step.Depth}: {step.Markup}"));

                return new CommandResult(Output: string.Join(separator: Environment.NewLine, values: lines));
            }
        );
        yield return CommandDefinition.WithWireArgs(
            audience: CommandAudience.Anyone,
            bindability: CommandBindability.Unbindable,
            name: "world.text",
            description: $"Reads the world text catalog: its default font and every named font's relative source, content pin, Unicode ranges, pixel size, distance range, padding, and preferred columns; {WorldTextForms.Spelling}.",
            forms: WorldTextForms,
            handler: (context, args) => {
                if (args.Count > 1) {
                    return WorldTextForms.Refuse();
                }

                var text = server.ReadView(context: context).Definition.Text;

                if (text is null) {
                    return new CommandResult(Output: "[world.text: none]");
                }

                var selected = ((args.Count == 1)
                    ? args[0].ToString()
                    : null
                );
                var rows = text.Fonts.Where(predicate: row => ((selected is null) || string.Equals(
                    a: row.Name,
                    b: selected,
                    comparisonType: StringComparison.Ordinal
                ))).ToArray();

                if (rows.Length == 0) {
                    return CommandResult.Error(output: $"[world.text: no font named '{selected}']");
                }

                var formatted = string.Join(
                    separator: " | ",
                    values: rows.Select(selector: row => {
                        var options = row.ToGenerationOptions();

                        return $"{row.Name}{(string.Equals(
                            a: row.Name,
                            b: text.DefaultFont,
                            comparisonType: StringComparison.Ordinal
                        )
                            ? " (default)"
                            : string.Empty)} source:{row.Source} hash:{row.Hash} ranges:{string.Join(
                            separator: ",",
                            values: row.CodePointRanges
                        )} px:{options.FontPixelSize} distance:{options.DistanceRange.ToString(
                            format: "0.###",
                            provider: CultureInfo.InvariantCulture
                        )} padding:{options.Padding} columns:{options.Columns}";
                    })
                );

                return new CommandResult(Output: $"[world.text: {formatted}]");
            }
        );
        yield return CommandDefinition.WithWireArgs(
            audience: CommandAudience.Anyone,
            bindability: CommandBindability.Unbindable,
            name: "world.status",
            description: "Reports the live world definition and journal state (Immediate; the stdin barrier makes it read the settled state after any pending mutation): source path, for the host's own console whether the account is saved or read-only (and why, and what to do), the source file's basis (its composition template, or none — peeked from the file, the one truth for derivation), schema, row counts, the simulation rate, correction/producer/audio policy (including the mixer's half-radius curve sample), the declared medium field names (or none), for the operator a cheap session-drift hint and dirty = journal length (the authority's edit history, which a recipient's status omits), undo and redo = how many of the acting principal's own edits world.undo and world.redo can reach, and journal-depth = host.journalDepth (0 opts into unbounded history). Session drift is separate from dirty: a saved-bytes-only world.save leaves the in-memory definition unchanged, so session drift honestly persists past a save.",
            handler: (context, args) => {
                if (CommandResult.RequireNoArguments(
                    args: args,
                    verb: "world.status"
                ) is { } refusal) {
                    return refusal;
                }

                var view = server.ReadView(context: context);

                if (!view.Observes) { return new CommandResult(Output: "[world.status: not disclosed]"); }
                var definition = view.Definition;
                var isOperator = server.Grants.IsOperator(principal: context.Principal);
                var isHost = (context.Principal.Kind == PrincipalKind.Console);
                var source = (isHost ? Puck.Abstractions.PuckPaths.Normalize(path: definitionSource.SourcePath) : string.Empty);
                // The journal and the save snapshot are the authority's edit history: the journal's length moves with
                // an operator's hidden-only edit, so a recipient's status carries neither.
                var journal = (server.Grants.IsOperator(principal: context.Principal)
                    ? $" session-drift {WorldSessionCapture.DescribeDrift(
                        definition: definition,
                        snapshot: WorldSaveSnapshot.Compose(
                            audio: audioDirector,
                            bindingBar: bindingBarVisibility,
                            pacing: pacing,
                            render: renderSettings,
                            server: server,
                            tick: (server.NextInputTick - 1UL)
                        )
                    )} dirty {server.JournalLength}"
                    : string.Empty
                );
                var audioCurve = (string.Equals(
                    a: definition.Audio.DefaultCurve,
                    b: WorldAudioDefaults.CurveLinear,
                    comparisonType: StringComparison.Ordinal
                )
                    ? AudioAttenuationCurve.Linear
                    : AudioAttenuationCurve.Smoothstep
                );
                var halfRadiusGain = (((double)AudioMixer.HalfRadiusAttenuationQ16(curve: audioCurve)) / 65536.0);

                var mediumFieldNames = definition.FieldRegions.SelectMany(selector: static region => region.Fields)
                    .Where(predicate: static field => field.Medium)
                    .Select(selector: static field => field.Name)
                    .ToArray();
                var medium = ((mediumFieldNames.Length > 0)
                    ? string.Join(
                        separator: ",",
                        values: mediumFieldNames
                    )
                    : "none"
                );
                var imports = ((isHost && WorldDefinitionFileSource.TryPeekComposition(
                    imports: out var peekedImports,
                    path: source,
                    reason: out _
                ) && (peekedImports.Count > 0))
                    ? string.Join(separator: ",", values: peekedImports.Select(selector: static import => Puck.Abstractions.PuckPaths.Normalize(path: import.Document)))
                    : "none"
                );
                // The process's document accounting sits beside `source` and `imports` because it is a fact about the
                // documents this process merged, not about the world one of them describes: `shared` counts the
                // reaches answered from a document already composed here, which is what a shard's four neighbours
                // and its own defaults all naming one island turns into.
                var documents = (isHost ? string.Create(
                    provider: CultureInfo.InvariantCulture,
                    handler: $"composed {WorldBootWork.Current.Read(kind: WorldBootWork.Compositions)} shared {WorldBootWork.Current.Read(kind: WorldBootWork.CompositionsShared)} held {WorldDefinitionFileSource.ComposedDocumentsHeld} ({WorldDefinitionFileSource.ComposedDocumentBytes} bytes)"
                ) : string.Empty);
                var journalDepth = definition.Host.JournalDepth;
                var (undoable, redoable) = server.JournalDepths(principal: context.Principal);
                var journalDepthText = ((journalDepth > 0)
                    ? journalDepth.ToString(provider: CultureInfo.InvariantCulture)
                    : "unbounded"
                );

                var machineFaults = (isOperator ? string.Concat(values: server.Machines.InstanceNames.Select(selector: name => server.Machines.InstanceState(name: name))
                    .Where(predicate: state => (state?.Fault is not null)).Select(selector: state => $" machine {state!.Value.Name} {state.Value.Status}: {state.Value.Fault}")) : string.Empty);
                var provenance = (isHost ? $" source {source} account {((notices.Account is null) ? "saved" : "read-only")} imports {imports} documents {documents}" : string.Empty);
                // What this run withholds is the person's to act on, so each notice is a line of its own.
                var withheld = (isHost ? string.Concat(values: notices.Lines.Select(selector: static line => (Environment.NewLine + line))) : string.Empty);
                var sleeping = (isOperator ? $" sleeping {server.Population.SleepingCount}" : string.Empty);

                return new CommandResult(Output: string.Create(
                    provider: CultureInfo.InvariantCulture,
                    handler: $"[world.status:{provenance} schema {definition.Schema} rate {definition.SimulationRateHz}Hz kits {definition.Kits.Count} body-programs {definition.BodyMotionPrograms.Count} screens {definition.Screens.Count} cameras {definition.Cameras.Count} creations {definition.Creations.Count} placements {definition.Placements.Count} maxSmoothError {definition.Motion.MaxSmoothError:0.###} medium {medium} audio-curve {definition.Audio.DefaultCurve} half-radius-gain {halfRadiusGain:0.#####}{sleeping}{journal} undo {undoable} redo {redoable} journal-depth {journalDepthText}{machineFaults}]{withheld}"
                ));
            }
        );
        yield return CommandDefinition.WithWireArgs(
            audience: CommandAudience.Anyone,
            bindability: CommandBindability.Unbindable,
            name: "world.imports",
            description: "Reads the loaded world's whole basis-and-imports composition graph back: every file that contributed to it, in MERGE order (the deepest basis ancestor through every import to the file's own body last — a later entry's same key overrides an earlier one's), each paired with the top-level keys ITS OWN JSON declares and, for a module that authors one, its exports record as written. A flat file (no basis, no imports) reports just itself.",
            handler: (context, args) => {
                if (CommandResult.RequireNoArguments(
                    args: args,
                    verb: "world.imports"
                ) is { } refusal) {
                    return refusal;
                }

                if (!WorldDefinitionFileSource.TryDescribeComposition(
                    layers: out var layers,
                    path: definitionSource.SourcePath,
                    reason: out var describeReason
                )) {
                    return CommandResult.Error(output: $"[world.imports: {describeReason}]");
                }

                var formatted = string.Join(
                    separator: " | ",
                    values: layers.Select(selector: layer => $"{layer.Path}{((layer.Alias is null)
                    ? ""
                    : $" as {layer.Alias}")} [{string.Join(
                        separator: ",",
                        values: layer.Keys
                    )}]{((layer.Exports is null)
                    ? ""
                    : $" exports[{layer.Exports.Describe()}]")}")
                );

                return new CommandResult(Output: $"[world.imports: {formatted}]");
            }
        );
        yield return CommandDefinition.WithWireArgs(
            audience: CommandAudience.Anyone,
            bindability: CommandBindability.Unbindable,
            name: "world.references",
            description: "Reads the references section back: each row's name -> document, or 'none' when the section is absent or declares zero rows. Authored data only — a row asserts nothing about the named document's existence or shape; resolving it is a future consumer's job, not this verb's.",
            handler: (context, args) => {
                if (CommandResult.RequireNoArguments(
                    args: args,
                    verb: "world.references"
                ) is { } refusal) {
                    return refusal;
                }

                var rows = server.ReadView(context: context).Definition.References;

                if (rows is not { Count: > 0 }) {
                    return new CommandResult(Output: "[world.references: none]");
                }

                var formatted = string.Join(
                    separator: " ",
                    values: rows.Select(selector: row => $"{row.Name} -> {row.Document}")
                );

                return new CommandResult(Output: $"[world.references: {formatted}]");
            }
        );
        yield return CommandDefinition.WithWireArgs(
            audience: CommandAudience.Anyone,
            bindability: CommandBindability.Unbindable,
            name: "world.metadata",
            description: "Reads the metadata section back: title, description, authors, tags, and the custom bag's key/byte counts, or 'none' when the section is absent. Authored data only, boot-authored, nothing here is read by the engine.",
            handler: (context, args) => {
                if (CommandResult.RequireNoArguments(
                    args: args,
                    verb: "world.metadata"
                ) is { } refusal) {
                    return refusal;
                }

                var metadata = server.ReadView(context: context).Definition.Metadata;

                if (metadata is null) {
                    return new CommandResult(Output: "[world.metadata: none]");
                }

                var title = (metadata.Title ?? "none");
                var description = (metadata.Description ?? "none");
                var authors = ((metadata.Authors is { Count: > 0 } authorRows)
                    ? string.Join(
                        separator: ",",
                        values: authorRows.Select(selector: author => ((author.Oid is { } oid)
                        ? $"{author.Name}(oid:{oid})"
                        : author.Name))
                    )
                    : "none"
                );
                var tags = ((metadata.Tags is { Count: > 0 } tagRows)
                    ? string.Join(
                        separator: ",",
                        values: tagRows
                    )
                    : "none"
                );
                var custom = ((metadata.Custom is { Count: > 0 } customBag)
                    ? string.Create(
                        provider: CultureInfo.InvariantCulture,
                        handler: $"{customBag.Count} keys/{WorldMetadataSection.CustomUtf8ByteCount(custom: customBag)} bytes"
                    )
                    : "none"
                );

                return new CommandResult(Output: $"[world.metadata: title {title} description {description} authors {authors} tags {tags} custom {custom}]");
            }
        );
        yield return Simulation(
            audience: CommandAudience.Anyone,
            name: "world.admission",
            description: $"Bare, reads the admission section back: each row's domain/subject/mode/algorithm and its grant template count, or 'none' when the section is absent or declares zero rows (deny by default — no remote peer can verify and no traveller can arrive). The document half of the admission decision — world.peers echoes the runtime half (which bodies were admitted under which identity). {WorldAdmissionForms.Spelling}: edits the running authority's admission live, operator only, journalled like any mutation so world.undo, world.save and checkpoints carry it. add upserts one row in its document JSON shape, replacing the row admitting the same domain, subject and arrival kind; remove drops every row admitting the domain and subject (omit the subject for a row that pins none); pin upserts the row that trusts a P-256 key (base64 DER SubjectPublicKeyInfo) signing directly as the subject, under the key's own fingerprint, granting nothing. A peer verified under a removed or narrowed row loses its grants when the edit applies and its connection closes at its next credential check.",
            forms: WorldAdmissionForms,
            handler: (context, args) => {
                if (args.Count > 0) { return SubmitAdmission(context: context, args: in args); }

                var rows = server.ReadView(context: context).Definition.Admission;

                if (rows is not { Count: > 0 }) {
                    return new CommandResult(Output: "[world.admission: none — no remote peer can verify and no traveller can arrive]");
                }

                var formatted = string.Join(
                    separator: " | ",
                    values: rows.Select(selector: row => $"{row.Mode.ToString().ToLowerInvariant()} domain:{row.Domain} subject:{(row.Subject ?? "(none)")} alg:{row.Algorithm} grants:{row.Grants.Count} disclosure:{row.Tier.ToString().ToLowerInvariant()}{((row.Disclosure is null)
                    ? " (default)"
                    : string.Empty)}")
                );

                return new CommandResult(Output: $"[world.admission: {formatted}]");
            }
        );
    }

    // world.admission's edit forms, each composed into its one mutation; the mutation door decides who may apply it.
    // The two save verbs' shared door. Writing a loadable world file confers what loading one does, so both take the
    // EVERY-section hold world.load and world.undo pass: without it, revoking a section refuses that section's mutations
    // while a save still writes its live values to disk, and the revoke holds live but leaks durably. world.save also
    // compacts the journal world.undo is gated on.
    private CommandResult Save(CommandContext context, string verb, string target, Func<WorldDefinition, string, (bool Saved, string Output)> write) {
        if (scheduleRoot.RefuseInsideArmedRun(definition: server.ReadView(context: context).Definition, verb: verb) is { } armed) {
            return CommandResult.Error(output: armed);
        }
        if (!server.Grants.AllowsAllSections(
            principal: context.Principal,
            capability: WorldCapability.Mutate,
            deniedSection: out var section,
            denial: out var verdict
        )) {
            return CommandResult.Error(output: $"[{verb}: console cannot mutate every section (section:{section.ToString().ToLowerInvariant()} — {verdict.DescribeDenial()}) — nothing written]");
        }

        try {
            // The same completed-tick derivation WorldStateCommandModule's own read-backs use (NextInputTick is
            // m_lastCompletedTick + 1, and Step is its one writer): the instant every cycling or dynamics state cell
            // settles at in the snapshot.
            var snapshot = WorldSaveSnapshot.Compose(
                audio: audioDirector,
                bindingBar: bindingBarVisibility,
                pacing: pacing,
                render: renderSettings,
                server: server,
                tick: (server.NextInputTick - 1UL)
            );
            var (saved, output) = write(snapshot, WorldBootComposition.MachineCatalogFingerprint(machineCatalog));

            return (saved ? new CommandResult(Output: $"[{verb}: {output}]") : CommandResult.Error(output: $"[{verb}: {output}]"));
        } catch (Exception exception) when ((exception is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or InvalidDataException or System.Text.Json.JsonException)) {
            return CommandResult.Error(output: $"[{verb}: could not write {target} ({exception.Message})]");
        }
    }
    private CommandResult SubmitAdmission(CommandContext context, in WireArgs args) {
        WorldMutation mutation;

        if (args.Is(index: 0, value: "add") && (args.Count >= 2)) {
            if (!WorldJsonPayload.TryParse(error: out var error, info: WorldJsonContext.Default.For<WorldAdmissionEntry>(),
                json: WorldCommandArguments.RawAfter(args: in args, context: context, preserveQuotes: true, tokens: 2), value: out var entry)) {
                return CommandResult.Error(output: $"[world.admission: {error}]");
            }
            mutation = new WorldMutation.UpsertAdmission(Entry: entry, Principal: context.Principal);
        } else if (args.Is(index: 0, value: "remove") && (args.Count is 2 or 3)) {
            mutation = new WorldMutation.RemoveAdmission(Domain: args[1].ToString(), Principal: context.Principal, Subject: ((args.Count == 3) ? args[2].ToString() : null));
        } else if (args.Is(index: 0, value: "pin") && (args.Count == 3)) {
            byte[] spki;

            try {
                spki = Convert.FromBase64String(s: args[2].ToString());
            } catch (FormatException) {
                return CommandResult.Error(output: "[world.admission: pin's key is not valid base64]");
            }
            mutation = new WorldMutation.UpsertAdmission(Entry: WorldAdmissionEntry.Pin(subject: args[1].ToString(), subjectPublicKeyInfo: spki), Principal: context.Principal);
        } else {
            return WorldAdmissionForms.Refuse(args: in args);
        }
        return link.Submit(
            echoes: echoes,
            mutation: mutation,
            verb: "world.admission"
        );
    }

}
