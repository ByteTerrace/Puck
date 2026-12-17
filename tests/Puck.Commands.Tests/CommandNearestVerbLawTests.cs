using Xunit;

namespace Puck.Commands.Tests;

/// <summary>Pins the refusals that teach: an unknown verb and a <c>help</c> prefix that matches nothing name the
/// registered verbs that do what was asked, with the forms they take and what each says it does, or say that there is
/// none and where to look (<c>CommandNearestVerbs</c>); a bare verb names every form; and a clause written as
/// <c>key=value</c> is answered with its spelling. Each guess here is one an agent typed against a live World, or
/// another of its kind, and each verb is shaped and described as the World registers it, beside the verbs that share a
/// word with it and do something else.</summary>
public sealed class CommandNearestVerbLawTests {
    private static readonly CommandForms WaitForms = CommandForms.Of("world.wait", "<ticks>", "until <tick>", "ready [<seconds>]", "bakes [<seconds>]", "residency [<seconds>]", "captures [<seconds>]", "iteration [<seconds>]");
    private static readonly CommandForms LogForms = CommandForms.Of("host.log", "[last <n>] [since <seq>] [ticks <from>..<to>] [category <prefix>] [stream out|err] [match <term>[|<term>…]|\"<words>\"]");

    private static CommandRegistry World() => new(modules: [new WorldShapedModule()]);
    // The verbs a refusal names, in order, and the whole of what it says.
    private static (string[] Verbs, string Output) Ask(string typed) {
        var result = World().Submit(line: typed);

        Assert.True(condition: result.IsError);
        var at = result.Output.IndexOf(value: "nearest: ", comparisonType: StringComparison.Ordinal);

        return ((at < 0) ? [] : [.. result.Output[(at + "nearest: ".Length)..].Split(separator: "; ").SkipLast(count: 1).Select(selector: static text => text.Split(separator: ' ')[0])], result.Output);
    }

    [Theory]
    // The verb another namespace gives that name, and not the game of Go.
    [InlineData("world.go", "gallery.go")]
    [InlineData("debug.go", "gallery.go")]
    [InlineData("host.window", "world.window")]
    // Reading the tick, pinning a line to one, and running to one; never a verb that seeks or prices by it.
    [InlineData("world.tick", "world.rate world.at world.wait")]
    [InlineData("world.ticks", "world.rate world.at world.wait")]
    // The purpose that says the world steps comes before stepping a field or moving through history.
    [InlineData("world.step", "world.wait world.row.step world.history")]
    // A namespace guessed as a plural word, then what reads the bodies a world holds.
    [InlineData("world.bodies", "body.* world.parked world.population")]
    // The verbs of that name, the one that lists them first; never the many that take the word in a clause.
    [InlineData("world.instances", "world.instance.status world.instance.seats world.instance.stop world.instance.start")]
    [InlineData("world.seats", "world.instance.seats world.view.motion")]
    [InlineData("seat", "world.instance.seats world.view.motion")]
    // A keyword that leads another verb's form is answered as that form.
    [InlineData("world.residency", "world.wait")]
    [InlineData("world.bake", "world.wait")]
    [InlineData("world.pause", "world.rate")]
    // A name that goes on past a registered verb: that verb takes the rest as arguments, and get is not a slip for set.
    [InlineData("world.row.get", "world.row")]
    [InlineData("world.state.cell.get", "world.state")]
    [InlineData("world.state.cell", "world.state world.state.cell.remove world.state.cell.set")]
    [InlineData("world.state.body", "body.state world.state")]
    // Only its purpose names the word, or a hyphenated verb/family holds it.
    [InlineData("world.journal", "world.status")]
    [InlineData("day", "gallery.time")]
    [InlineData("body.teleport", "body.pose")]
    [InlineData("world.gpu", "world.gpu-timing world.view.pick")]
    [InlineData("world.pipeline", "pipeline.*")]
    [InlineData("world.federation", "world.links")]
    [InlineData("world.clocks", "world.timeline")]
    // A spelling correction must not hide actual words in the registry, even across namespaces.
    [InlineData("world.clock", "world.timeline")]
    [InlineData("world.next", "gallery.next")]
    [InlineData("world.block", "chat.block")]
    [InlineData("world.state.cell.toggle", "world.state player.state.cell.toggle")]
    [InlineData("world.state.hahs", "world.state.hash")]
    // Nothing in the guessed namespace does it, and a verb of another says it does.
    [InlineData("world.teleport", "body.pose")]
    [InlineData("world.day", "gallery.time")]
    // Of two purposes that speak the word as soon, the same order stays stable.
    [InlineData("input", "body.rig player.calibrate player.signal")]
    // A first segment that is no namespace was a word too.
    [InlineData("channel.logical", "body.channels")]
    // The same name in another number or with a slip of the finger.
    [InlineData("world.rows", "world.row")]
    [InlineData("world.wiat", "world.wait")]
    [InlineData("world.stat", "world.state")]
    [InlineData("world.popluation", "world.population")]
    // A clause only one verb takes.
    [InlineData("host.match", "host.log")]
    [InlineData("help host.category", "host.log")]
    [InlineData("help seats", "world.instance.seats world.view.motion")]
    public void AnUnknownVerbNamesTheVerbsThatDoWhatWasAsked(string typed, string verbs) {
        Assert.Equal(actual: string.Join(separator: ' ', value: Ask(typed: typed).Verbs), expected: verbs);
    }

    [Theory]
    // Nothing here does it, however close a short word lies (rays, rate; bake, save; mesh, match).
    [InlineData("world.rays")]
    [InlineData("world.mesh")]
    [InlineData("world.nebula")]
    [InlineData("world.seq")]
    [InlineData("body.move")]
    // A name with no word in it.
    [InlineData("world.-")]
    [InlineData("-.-")]
    [InlineData("help sky")]
    public void AGuessNothingAnswersIsToldSoAndWhereToLook(string typed) {
        var (verbs, output) = Ask(typed: typed);

        Assert.Empty(collection: verbs);
        Assert.Contains(actualString: output, expectedSubstring: "no verb here is named for it or says it does it; `help --names` lists every verb");
        Assert.Equal(actual: output.Contains(value: "under world]", comparisonType: StringComparison.Ordinal), expected: typed.StartsWith(value: "world.", comparisonType: StringComparison.Ordinal));
    }

    [Fact]
    public void AnAnswerSpellsTheFormThatMatchedAndWhatTheVerbSaysItDoes() {
        Assert.Equal(
            actual: Ask(typed: "world.pause").Output,
            expected: "[wire.reject: unknown command 'world.pause' — nearest: world.rate pause [instance:<name>] (reads an instance's completed ticks, rate and state, or pauses and resumes it); `help <verb>` describes one]"
        );
        Assert.Contains(actualString: Ask(typed: "world.tick").Output, expectedSubstring: "world.wait <ticks> | until <tick> (waits while the world steps through a number of fixed ticks, or until a condition holds)");
        Assert.Contains(actualString: Ask(typed: "world.bodies").Output, expectedSubstring: "body.* (6 verbs, `help body.`)");
    }

    // A guess many verbs could answer stays short: the few nearest, each cut to a short run.
    [Fact]
    public void NoAnswerOutgrowsAShortParagraph() {
        foreach (var typed in (string[])["world.step", "world.instances", "world.tick", "world.state.cell", "world.bodies", "seat", "world.wiat"]) {
            var (verbs, output) = Ask(typed: typed);

            Assert.InRange(actual: verbs.Length, high: 4, low: 1);
            Assert.InRange(actual: output.Length, high: 800, low: 1);
        }
    }

    // A verb only another boot shape registers is real: the catalog says so and how it is written, instead of neighbours.
    [Fact]
    public void AVerbAnotherBootShapeRegistersIsNamedAsThat() {
        var registry = World();

        Assert.Contains(actualString: registry.Submit(line: "world.detail 2").Output, expectedSubstring: "no verb here is named for it");
        registry.UseVerbCatalog(catalog: static name => ((name == "world.detail")
            ? new CommandMetadata(Bindability: CommandBindability.Bindable, Forms: ["[auto|<level>|status]"], Name: "world.detail", Routing: CommandRouting.Immediate, ValueKind: CommandValueKind.Digital)
            : null));
        Assert.Equal(
            actual: registry.Submit(line: "world.detail 2").Output,
            expected: "[wire.reject: unknown command 'world.detail' — this host does not register it; another boot shape (a rendered World, started windowed) does, as world.detail [auto|<level>|status]]"
        );
        Assert.Contains(actualString: registry.Submit(line: "help world.detail").Output, expectedSubstring: "another boot shape (a rendered World, started windowed) does");
        Assert.Contains(actualString: registry.Submit(line: "world.pause").Output, expectedSubstring: "nearest: world.rate pause");
    }

    // The document's own commands answer by their usage and the author's help.
    [Fact]
    public void AnAuthoredCommandIsSuggestedWithItsUsageAndHelp() {
        List<string> errors = [];
        var registry = World();
        var command = AuthoredCommand.TryCreate(
            errors: errors,
            help: "Rows the boat to a pier, the near one by default. The oars stay out.",
            lines: ["world.row.step boat {pier}"],
            name: "lake.row",
            parameters: [new AuthoredCommandParameter(Check: null, Default: "near", Kind: "choice", Name: "pier")]
        );

        Assert.Empty(collection: errors);
        registry.UseAuthoredCommands(source: _ => new AuthoredCommandSet(commands: [command!]));
        Assert.Contains(actualString: registry.Submit(line: "boat").Output, expectedSubstring: "nearest: lake.row [pier:choice=near] (rows the boat to a pier, the near one by default); ");
    }

    // A purpose is the opening clause of the description, past a leading spelling of the verb's own usage.
    [Theory]
    [InlineData("Finds one zebra: a.b <x>. Then more.", "(finds one zebra)")]
    [InlineData("a.b <x> — reports the zebra (Immediate).", "(reports the zebra)")]
    [InlineData("a.b <x> reads an authored zebra. More.", "(reads an authored zebra)")]
    public void APurposeIsTheOpeningClauseOfTheDescription(string description, string purpose) {
        var forms = CommandForms.Of("a.b", "<x>");
        var registry = new CommandRegistry(modules: [new OneVerb(CommandDefinition.WithWireArgs(
            audience: CommandAudience.Anyone, bindability: CommandBindability.Unbindable, description: description, forms: forms, handler: static (_, _) => CommandResult.None, name: "a.b"))]);

        Assert.Contains(actualString: registry.Submit(line: "zebra").Output, expectedSubstring: $"nearest: a.b <x> {purpose}; ");
    }
    private sealed class OneVerb(CommandDefinition verb) : ICommandModule {
        public IEnumerable<CommandDefinition> GetCommands() => [verb];
    }

    [Fact]
    public void ARestrictedSessionLearnsNoVerbNameFromARefusal() {
        // A session the host restricts answers an unknown verb as it answers one it may not run, so a refusal is never an
        // oracle of what the registry holds beyond the session's grant.
        var source = new TextCommandSource(registry: World());
        var answers = new List<string>();
        using var session = source.CreateSession(
            authorize: static command => (command.Name == "world.rate"),
            onResult: (_, result) => answers.Add(item: result.Output),
            principal: Principal.Console
        );

        session.Enqueue(line: "world.stat");
        source.Collect();
        Assert.Equal(actual: Assert.Single(collection: answers), expected: "This session is not authorized for that command.");
    }

    [Fact]
    public void ABareVerbNamesEveryFormItTakes() {
        // Nothing typed makes the tick count likelier than a keyword wait, so no single form is named.
        Assert.Equal(actual: World().Submit(line: "world.wait").Output, expected: $"[world.wait: expected {WaitForms.Form}]");
        // A typed word still picks the form it leads.
        Assert.Equal(actual: World().Submit(line: "world.wait until").Output, expected: "[world.wait: expected until <tick>]");
    }

    [Theory]
    [InlineData("match=wall", "match wall")]
    [InlineData("LAST=5", "LAST 5")]
    public void AClauseWrittenAsKeyEqualsValueIsAnsweredWithItsSpelling(string typed, string spelled) {
        Assert.Equal(actual: World().Submit(line: $"host.log {typed}").Output, expected: $"[host.log: unrecognized '{typed}' — write '{spelled}'; expected {LogForms.Form}]");
    }

    [Theory]
    // A key that is a placeholder's name or no word of the form at all is an ordinary unreadable word.
    [InlineData("n=5")]
    [InlineData("colour=red")]
    [InlineData("match=")]
    public void OnlyAKeyTheFormSpellsIsAnsweredAsAClause(string typed) {
        Assert.Equal(actual: World().Submit(line: $"host.log {typed}").Output, expected: $"[host.log: unrecognized '{typed}' — expected {LogForms.Form}]");
    }

    private static CommandDefinition Verb(string name, string purpose, params string[] forms) {
        var declared = ((forms.Length == 0) ? null : CommandForms.Of(name, forms));

        return CommandDefinition.WithWireArgs(
            audience: CommandAudience.Anyone,
            bindability: CommandBindability.Unbindable,
            description: ((declared is null) ? $"{purpose}." : $"{purpose}: {declared.Spelling}. Then the detail."),
            forms: declared,
            handler: (_, args) => ((declared is null) ? CommandResult.None : ((args.Count == 0) ? declared.Refuse(args: in args) : declared.Refuse(args: in args, got: args[0].ToString()))),
            name: name
        );
    }

    // The verbs the live misses were near, named, shaped and described as the World registers them.
    private sealed class WorldShapedModule : ICommandModule {
        public IEnumerable<CommandDefinition> GetCommands() {
            yield return Verb("body.channels", "Echoes the channel decision read-back for a body", "[body]");
            yield return Verb("body.pose", "Teleports a body to a full 6DOF pose", "<x> <y> <z> <yawDeg> <pitchDeg> <rollDeg> [body]");
            yield return Verb("body.rig", "Echoes a body's current input mode", "[body] [shape]");
            yield return Verb("body.state", "Echoes every named action-state slot", "[body]");
            yield return Verb("body.trace", "Records a body's motion over a window", "[body]");
            yield return Verb("body.where", "Echoes a body's FULL 6DOF pose and its authoritative fact mask", "[body]");
            yield return Verb("chat.block", "Revokes a sender's chat-inbox grant");
            yield return Verb("gallery.go", "Walks a body to an exhibit's display and shows that exhibit on its turntable");
            yield return Verb("gallery.next", "Stands body 0 at the next exhibit of the tour");
            yield return Verb("gallery.step", "Shows the next exhibit of the catalog on a display's turntable");
            yield return Verb("gallery.time", "Moves the day to a fraction, noon by default");
            yield return Verb("go.move", "Plays a stone on a game station's Go for a side on its turn");
            yield return Verb("go.new", "Starts a new game of Go on a game station, Black to move");
            yield return Verb("go.pass", "Passes for a side on its turn at a game station's Go");
            yield return Verb("go.resign", "Resigns a game station's Go for a side, whoever's turn it is");
            yield return Verb("host.log", "Reads the recent lines this World wrote to stdout and stderr", [.. LogForms.Forms]);
            yield return Verb("player.calibrate", "Sets a seat's input latency calibration", "<seconds> [seat]");
            yield return Verb("player.signal", "Synthesizes one raw input signal", "<source> <press|release|value>");
            yield return Verb("player.state.cell.toggle", "Cycles one state cell through authored values", "<row> <key> <a> <b> [<c>...]");
            foreach (var game in (string[])["chess", "checkers", "backgammon", "freecell", "spider"]) { yield return Verb($"{game}.move", $"Moves a piece in {game}"); }
            foreach (var game in (string[])["domino", "hearts", "klondike", "poker"]) { yield return Verb($"{game}.match", $"Starts a new match of {game} at a game station"); }
            yield return Verb("pipeline.step", "Pauses and advances exactly one pipeline frame by 1/60 second", "<name>");
            yield return Verb("pipeline.time", "Reads the pipeline clock", "<name>");
            foreach (var accepting in (string[])["world.adjacencies", "world.attachments", "world.destinations", "world.grants", "world.placements", "world.portals"]) {
                yield return Verb(accepting, $"Reports the {accepting["world.".Length..]} census", "[instance:<name>]");
            }
            yield return Verb("world.at", "Pins console lines to exact ticks of the boot world, so a script gives the same ticks on every run", "<tick>|+<ticks> [seat <1..4>] <console line>", "clear", "--json");
            yield return Verb("world.benchmark", "Plays a route through the running world in real time", "run <route> [at <tick>] [seats <n>]", "stop");
            yield return Verb("world.debug-view", "Shows one of the engine's debug views", "report [colliders|contacts]", "proximity [<tolerance-mm>] [band <m>]");
            yield return Verb("world.flock", "Echoes each kit's authored local flock steering");
            yield return Verb("world.gpu-timing", "Enables observational per-pass timestamps", "on|off|timeline|summary", "[on|off|summary] all");
            yield return Verb("world.history", "Deterministic time travel over a running world", "on [<seconds>] [instance:<name>]", "row [instance:<name>]", "seek <tick> [instance:<name>]", "step <±n> [instance:<name>]");
            yield return Verb("world.instance.seats", "Reports every local seat's occupancy for one named instance or, with no name, every one", "[<name>]");
            yield return Verb("world.instance.start", "Starts another world beside this one", "<name> <path>");
            yield return Verb("world.instance.status", "Reports every running world instance, or one by name", "[<name>]");
            yield return Verb("world.instance.stop", "Retires a running world instance and disposes what it owned", "<name>");
            yield return Verb("world.iteration", "Reads how long each edit loop took to show in the presented frames", "[begin <name> [live]]");
            yield return Verb("world.links", "Lists every authored adjacency row's federation link");
            yield return Verb("world.looks", "Reports the LOOK census");
            yield return Verb("world.match", "Finds the rows a pattern matches", "<pattern> <row> [<attribute>]");
            yield return Verb("world.parked", "Reports every PARKED body");
            yield return Verb("world.patrol", "Walks a grid of its current level and reports, per point, what a view draws", "<x0> <z0> <x1> <z1> <step> [yawDegrees|-]");
            yield return Verb("world.population", "Reads how many bodies the world holds and what drives them, or sets the simulated peer count", "[count] [idle|producer:<name>]");
            yield return Verb("world.rate", "Reads an instance's completed ticks, rate and state, or pauses and resumes it", "[instance:<name>]", "shed", "pause [instance:<name>]", "resume [instance:<name>]");
            yield return Verb("world.row", "Reads back a row, or one field inside it, as canonical JSON", "<path> <key> [<fieldPath>]", "<path> [<fieldPath>]");
            yield return Verb("world.row.set", "Upserts any document row or section by its dotted member path", "<path> <json>");
            yield return Verb("world.row.step", "Steps one field inside a document row or section by a delta", "<path> <delta>");
            yield return Verb("world.save", "Writes the live world back to its source", "[path]");
            yield return Verb("world.state", "Reads back the live state section at all three grains", "[<row> [<key>]] [instance:<name>]");
            yield return Verb("world.state.cell.remove", "Removes one cell from an already-declared row", "<row> <key>");
            yield return Verb("world.state.cell.set", "Writes one cell of an already-declared row", "<row> <key> <value> [add]");
            yield return Verb("world.state.hash", "Reports the state hash");
            yield return Verb("world.status", "Reports the live world definition and journal state");
            yield return Verb("world.text", "Reads the world text catalog", "[font]");
            yield return Verb("world.timeline", "Reports authored clocks and their presentation readings", "hold|run <clock>", "at <clock> <engine-tick>", "rate <clock> <rate>");
            yield return Verb("world.view.motion", "Echoes how evenly a seat's view moves", "seat <n>");
            yield return Verb("world.view.pick", "Requests or reads a presentation-only GPU pixel pick", "[<view-or-instance>] [<x> <y>]", "[<view-or-instance>] finding <id>");
            // A word this many purposes hold says nothing of which verb was meant.
            foreach (var lever in (string[])["bar", "boom", "dock", "focus", "frame", "hud", "lens", "orbit", "pane", "pointer", "theme"]) { yield return Verb($"world.{lever}-lever", $"Sets a seat's {lever}", "<value>"); }
            yield return Verb("world.window", "Reads or changes the host window's placement while the World runs", "size <width> <height>", "center");
            yield return CommandDefinition.WithWireArgs(
                audience: CommandAudience.Anyone,
                bindability: CommandBindability.Unbindable,
                description: $"Waits while the world steps through a number of fixed ticks, or until a condition holds: {WaitForms.Spelling}.",
                forms: WaitForms,
                handler: static (_, args) => ((args.Count == 0) ? WaitForms.Refuse(args: in args) : ((args.Count == 1) && !args.Is(index: 0, value: "until")) ? CommandResult.None : WaitForms.Refuse(args: in args)),
                name: "world.wait"
            );
        }
    }
}
