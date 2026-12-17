using Xunit;

namespace Puck.Commands.Tests;

/// <summary>Pins the refusals that teach: an unknown verb and a <c>help</c> prefix that matches nothing name the
/// registered verbs nearest what was typed, with the forms they take (<c>CommandNearestVerbs</c>); a bare verb
/// names every form; and a clause written as <c>key=value</c> is answered with its spelling. Each line here is one an
/// agent typed against a live World, and each verb is shaped as the World registers it.</summary>
public sealed class CommandNearestVerbLawTests {
    private static readonly CommandForms WaitForms = CommandForms.Of("world.wait", "<ticks>", "until <tick>", "ready <seconds>", "bakes <seconds>", "residency <seconds>", "captures <seconds>", "iteration <seconds>");
    private static readonly CommandForms LogForms = CommandForms.Of("host.log", "[last <n>] [since <seq>] [ticks <from>..<to>] [category <prefix>] [stream out|err] [match <term>[|<term>…]|\"<words>\"]");
    private static readonly CommandForms StepForms = CommandForms.Of("world.row.step", "<section> <row> <member> <delta>");

    private static CommandRegistry World() => new(modules: [new WorldShapedModule()]);

    [Theory]
    // A word the line used after its namespace, met as another namespace's last segment, and as a namespace of its own.
    [InlineData("world.go", "debug.go; gallery.go; go.* (4 verbs; help go); world.row")]
    // A plural guess meets the singular a verb is spelled with, ahead of every verb that only accepts the word in an
    // optional clause: the World registers a dozen taking [instance:<name>], all of them earlier in ordinal order.
    [InlineData("world.instances", "world.instance.seats [<name>]; world.instance.start <name> <path>; world.instance.status [<name>]; world.instance.stop <name>; world.adjacencies [instance:<name>]")]
    // A keyword of another verb's form is answered as that one form.
    [InlineData("world.residency", "world.wait residency <seconds>")]
    // A same-namespace argument, ahead of one inside another verb's optional clause, including the singular reading of a plural argument.
    [InlineData("world.tick", "world.wait <ticks>; world.wait until <tick>; world.benchmark run <route> [at <tick>]")]
    [InlineData("world.ticks", "world.wait <ticks>; world.wait until <tick>; world.benchmark run <route> [at <tick>]")]
    // A namespace guessed as a plural word.
    [InlineData("world.bodies", "body.* (5 verbs; help body)")]
    // The own namespace ranks first, with its declared form.
    [InlineData("world.step", "world.row.step <section> <row> <member> <delta>; gallery.step; pipeline.step")]
    // A slip in one segment, with the forms it takes: as many whole forms as fit a short run, the rest left to help.
    [InlineData("world.wiat", "world.wait <ticks> | until <tick> | ready <seconds> | bakes <seconds> | residency <seconds> | …")]
    [InlineData("world.stat", "world.state")]
    public void AnUnknownVerbNamesTheNearestRegisteredVerbsWithTheirForms(string typed, string nearest) {
        var result = World().Submit(line: typed);

        Assert.True(condition: result.IsError);
        Assert.Equal(actual: result.Output, expected: $"[wire.reject: unknown command '{typed}' — nearest: {nearest}; `help <prefix>` lists the registered verbs]");
    }

    [Fact]
    public void AnOptionalClauseIsDiscoverableButAnotherNamespacesArgumentIsNotAKeyword() {
        var registry = World();
        Assert.Contains($"nearest: {LogForms.Spelling}", registry.Submit(line: "host.match").Output);
        Assert.Contains($"nearest: {LogForms.Spelling}", registry.Submit(line: "help host.category").Output);
        Assert.DoesNotContain("host.log", registry.Submit(line: "world.seq").Output);
    }
    [Fact]
    public void AVerbNothingIsNearIsRefusedWithoutAnInventedSuggestion() {
        // The shared namespace alone makes no verb near.
        Assert.Equal(actual: World().Submit(line: "world.nebula").Output, expected: "[wire.reject: unknown command 'world.nebula' — run `help` for the registered verbs]");
    }

    [Fact]
    public void AHelpPrefixThatMatchesNothingNamesTheNearestVerbs() {
        var registry = World();

        Assert.Equal(actual: registry.Submit(line: "help seats").Output, expected: "[help: no command is named 'seats' or starts with it — nearest: world.instance.seats [<name>]]");
        Assert.Equal(actual: registry.Submit(line: "help sky").Output, expected: "[help: no command is named 'sky' or starts with it]");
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
        Assert.Equal(actual: World().Submit(line: "world.wait bakes").Output, expected: "[world.wait: expected bakes <seconds>]");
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

    private static CommandDefinition Verb(string name, CommandForms? forms = null) => CommandDefinition.WithWireArgs(
        audience: CommandAudience.Anyone,
        bindability: CommandBindability.Unbindable,
        description: ((forms is null) ? $"Does {name}." : $"Does a thing: {forms.Spelling}."),
        forms: forms,
        handler: (_, args) => ((forms is null) ? CommandResult.None : ((args.Count == 0) ? forms.Refuse(args: in args) : forms.Refuse(args: in args, got: args[0].ToString()))),
        name: name
    );

    // The verbs the live misses were near, named and shaped as the World registers them.
    private sealed class WorldShapedModule : ICommandModule {
        public IEnumerable<CommandDefinition> GetCommands() {
            yield return Verb(name: "body.pose");
            yield return Verb(name: "body.rig");
            yield return Verb(name: "body.state");
            yield return Verb(name: "body.trace");
            yield return Verb(name: "body.where");
            yield return Verb(name: "debug.go");
            yield return Verb(name: "gallery.go");
            yield return Verb(name: "gallery.step");
            yield return Verb(name: "go.move");
            yield return Verb(name: "go.new");
            yield return Verb(name: "go.pass");
            yield return Verb(name: "go.resign");
            yield return Verb(forms: LogForms, name: "host.log");
            yield return Verb(name: "pipeline.step");
            foreach (var accepting in (string[])["world.adjacencies", "world.attachments", "world.destinations", "world.grants", "world.inhabitants", "world.placements", "world.portals"]) {
                yield return Verb(forms: CommandForms.Of(accepting, "[instance:<name>]"), name: accepting);
            }
            yield return Verb(forms: CommandForms.Of("world.benchmark", "run <route> [at <tick>]", "stop"), name: "world.benchmark");
            yield return Verb(forms: CommandForms.Of("world.instance.seats", "[<name>]"), name: "world.instance.seats");
            yield return Verb(forms: CommandForms.Of("world.instance.start", "<name> <path>"), name: "world.instance.start");
            yield return Verb(forms: CommandForms.Of("world.instance.status", "[<name>]"), name: "world.instance.status");
            yield return Verb(forms: CommandForms.Of("world.instance.stop", "<name>"), name: "world.instance.stop");
            yield return Verb(name: "world.rate");
            yield return Verb(name: "world.row");
            yield return Verb(forms: StepForms, name: "world.row.step");
            yield return Verb(name: "world.state");
            yield return Verb(name: "world.text");
            yield return Verb(name: "world.view.pick");
            yield return CommandDefinition.WithWireArgs(
                audience: CommandAudience.Anyone,
                bindability: CommandBindability.Unbindable,
                description: $"Holds the session: {WaitForms.Spelling}.",
                forms: WaitForms,
                handler: static (_, args) => ((args.Count == 0) ? WaitForms.Refuse(args: in args) : ((args.Count == 1) && !args.Is(index: 0, value: "bakes")) ? CommandResult.None : WaitForms.Refuse(args: in args)),
                name: "world.wait"
            );
        }
    }
}
