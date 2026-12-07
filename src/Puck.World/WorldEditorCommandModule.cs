using Puck.Commands;
using Puck.World.Client;
using Puck.World.Protocol;
using Puck.World.Server;

namespace Puck.World;

/// <summary>The construction tool's verbs (<c>build.*</c>): a seat holds a module, turns it and attaches it where it
/// aims, or cuts into and fills a diggable creation there. Each edit is composed by the section upsert
/// <c>world.row.set</c> composes with (<see cref="WorldRowCommandModule.TryComposeRoutedSet"/>), under the issuing
/// principal and a row-edit window guard, so the grant check, revalidation, tick-boundary apply, journal and
/// <c>world.undo</c> govern them as they govern every row edit.
/// <para>Editing follows the seat. Every verb acts on the world the acting seat is presented in, by its authority route
/// (<see cref="WorldSeatAuthorityRouter"/>): a seat that crossed into another world reads that world's document and
/// submits through that world's own link, whose admission names its verdict, and never touches the world it left. A
/// slot with no route edits the world the console addresses, through that instance's own link.</para>
/// <para>Edits run through one <see cref="WorldEditorEditQueue"/> per world activation, keyed by the world's authority
/// and <see cref="WorldDocumentVersion.Activation"/> and retired with the world's link.</para></summary>
/// <param name="seats">Each seat's tool state.</param>
/// <param name="authority">Resolves the world a command addresses when its slot has no route.</param>
/// <param name="echoes">Publishes each submitted edit's deferred verdict.</param>
/// <param name="stepGuard">The per-tick-window row claim every row-editing door shares.</param>
/// <param name="seatRouter">Each seat's authority route, so a seat's edits follow it into the world it is presented in;
/// <see langword="null"/> on a host whose seats never leave the console's world.</param>
public sealed partial class WorldEditorCommandModule(WorldEditorSeats seats, IWorldConsoleAuthority authority, WorldDeferredVerbEchoes echoes, WorldRowStepWindowGuard stepGuard, WorldSeatAuthorityRouter? seatRouter = null) : ICommandModule {
    // The world a verb edits: its name as the seat's route names it, the authority identity it answers as, its document
    // and that document's version as this host last saw them, the read of whatever it delivers next, the link an edit is
    // submitted through, the token cancelled when that link's world goes away, the mirror its documents arrive on (none
    // for the console's own world, whose live document is read directly), and the guard its console's other row-editing
    // doors claim rows in with the read of the world's current window, which only the console's own world has.
    private const string PlacementsPath = "placements";

    private static string Format(float value) => value.ToString(format: "0.####", provider: System.Globalization.CultureInfo.InvariantCulture);

    private readonly record struct EditWorld(string Name, string Authority, WorldDefinition Definition, WorldDocumentVersion Version, Func<WorldDeliveredDocument> Delivered, IServerLink Link, CancellationToken Lifetime, WorldSessionMirror? Mirror, (WorldRowStepWindowGuard Guard, Func<WorldRowStepWindow> Window)? Guard);

    // The world a verb acts on: the one the acting seat's route presents it in, else the one the console addresses.
    private bool TryRouteWorld(CommandContext context, string verb, out EditWorld world, out CommandResult refusal) {
        world = default;
        refusal = CommandResult.None;

        if (!authority.TryResolveInstance(context: context, error: out refusal, instance: out var instance, verb: verb)) {
            return false;
        }

        if (
            (seatRouter?.TryRoute(slot: context.Slot) is { } route) &&
            !string.Equals(a: route.Endpoint.Identity, b: instance.Name, comparisonType: StringComparison.Ordinal)
        ) {
            var endpoint = route.Endpoint;
            var document = endpoint.Mirror.Document;

            world = new EditWorld(
                Authority: route.Entity.Authority,
                Definition: document.Definition,
                Delivered: () => endpoint.Mirror.Document,
                Guard: null,
                Lifetime: endpoint.Retired,
                Link: endpoint.Submissions,
                Mirror: endpoint.Mirror,
                Name: endpoint.Identity,
                Version: document.Version
            );

            return true;
        }

        var server = instance.Server;

        // A server-direct editor sees one world for the instance's whole life: a replacement retires the instance, so its
        // delivered lifetime never advances.
        world = new EditWorld(
            Authority: server.AuthorityIdentity,
            Definition: server.ReadView(context).Definition,
            Delivered: () => new WorldDeliveredDocument(Definition: server.ReadView(context).Definition, Lifetime: 0, Version: server.DocumentVersion),
            Guard: (stepGuard, () => WorldRowStepWindow.Of(server: server)),
            Lifetime: instance.Retired,
            Link: instance.SubmissionLink,
            Mirror: null,
            Name: instance.Name,
            Version: server.DocumentVersion
        );

        return true;
    }

    /// <inheritdoc/>
    public IEnumerable<CommandDefinition> GetCommands() => ConstructionVerbs();
}
