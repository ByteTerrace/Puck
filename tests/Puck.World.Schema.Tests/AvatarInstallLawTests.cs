using Xunit;

namespace Puck.World.Schema.Tests;

/// <summary>The avatar install's invariant: a claimed module's rows enter a world only through
/// <see cref="WorldAvatarInstall.Install"/>, named under the module's content hash, so the same claim installed any number
/// of times adds one set; an installed kit's speed is clamped into the world's envelope; a kit over the world's extent, or
/// a module the world's validator refuses, falls through to substitution; and the installed rows select only the bodies
/// claiming the module. Proved over the minimal lab's walker and the Moth lab's Moth.</summary>
public sealed class AvatarInstallLawTests {
    private static WorldDefinition Load(string relativePath) {
        Assert.True(
            condition: WorldDefinitionLoader.TryLoadFileForEdit(
                contentHash: out _,
                definition: out var definition,
                path: RepositoryPaths.Resolve(relativePath: relativePath),
                reason: out var reason
            ),
            userMessage: reason
        );

        return definition!;
    }
    private static WorldDefinition Export(WorldDefinition definition, string name) {
        Assert.True(condition: WorldAvatarModule.TryExport(definition: definition, module: out var module, name: name, reason: out var reason), userMessage: reason);

        return module!;
    }
    private static WorldDefinition Admitting(WorldDefinition world, WorldAvatarAdmission admission) =>
        (world with { PlayerDefaultsRaw = (world.PlayerDefaults with { Admit = admission }) });

    [Fact]
    public void TheSameClaimInstalledTwiceAddsOneSet_AndItsSpeedIsClampedIntoTheWorldsEnvelope() {
        var minimal = Load(relativePath: "worlds/debug/labs/minimal.puck");
        var walker = Export(definition: minimal, name: "walker");
        var host = Admitting(world: minimal, admission: new WorldAvatarAdmission(Policies: [WorldAvatarPolicy.Accept], Speed: new MotionScalarEnvelope(Min: 0.5f, Max: 3f)));

        var first = WorldAvatarInstall.Install(current: host, module: walker);
        var second = WorldAvatarInstall.Install(current: first.Definition, module: walker);

        Assert.Equal(expected: WorldAvatarPolicy.Accept, actual: first.Policy);
        Assert.True(condition: first.Added);
        Assert.False(condition: second.Added);
        Assert.Same(expected: first.Definition, actual: second.Definition);
        Assert.Equal(expected: WorldAvatarPolicy.Accept, actual: second.Policy);
        Assert.Equal(expected: (host.Kits.Count + walker.Kits.Count), actual: second.Definition.Kits.Count);
        Assert.Equal(expected: (host.Looks.Count + walker.Looks.Count), actual: second.Definition.Looks.Count);
        Assert.Single(collection: second.Definition.Assignment.Selectors, predicate: selector => (selector.Name == WorldAvatarInstall.Marker(key: first.Key)));
        Assert.True(condition: WorldDefinitionValidator.TryValidateLocally(definition: second.Definition, reason: out var reason), userMessage: reason);

        var installed = WorldDefinitionRows.FindKit(kits: second.Definition.Kits, name: WorldAvatarInstall.Name(key: first.Key, row: "walker"));

        Assert.NotNull(installed);
        Assert.Equal(expected: 4f, actual: WorldDefinitionRows.FindKit(kits: walker.Kits, name: "walker")!.Motion.Speed.Value);
        Assert.Equal(expected: 3f, actual: installed.Motion.Speed.Value);
        Assert.Equal(expected: new MotionScalarEnvelope(Min: 0.5f, Max: 3f), actual: installed.Motion.Speed.Envelope);
    }

    [Fact]
    public void AKitOverTheWorldsExtentFallsThroughToSubstitution_WhichIsDecidedOnce() {
        var minimal = Load(relativePath: "worlds/debug/labs/minimal.puck");
        var walker = Export(definition: minimal, name: "walker");
        var host = Admitting(world: minimal, admission: new WorldAvatarAdmission(Policies: [WorldAvatarPolicy.Accept, WorldAvatarPolicy.Substitute], Height: 1.2f));

        var first = WorldAvatarInstall.Install(current: host, module: walker);
        var second = WorldAvatarInstall.Install(current: first.Definition, module: walker);

        Assert.Equal(expected: WorldAvatarPolicy.Substitute, actual: first.Policy);
        Assert.Contains(collection: first.Refusals, filter: refusal => refusal.Contains(value: "1.2", comparisonType: StringComparison.Ordinal));
        Assert.Equal(expected: host.Kits.Count, actual: first.Definition.Kits.Count);
        Assert.False(condition: second.Added);
        Assert.Equal(expected: WorldAvatarPolicy.Substitute, actual: second.Policy);
        Assert.Equal(expected: host.DefaultSeatKit, actual: first.Definition.Assignment.Selectors[0].Otherwise);
    }

    [Fact]
    public void TheMothExports_AndAWorldLackingTheRowsHerLooksReadSeatsHerAsItsOwnAvatar() {
        var lab = Load(relativePath: "worlds/debug/labs/moth.puck");
        var moth = Export(definition: lab, name: "moth");

        Assert.Equal(expected: WorldAvatarModule.Key(module: moth), actual: WorldAvatarModule.Key(module: Export(definition: lab, name: "moth")));
        Assert.Equal(expected: 4, actual: moth.Kits.Count);
        Assert.Equal(expected: 4, actual: moth.Looks.Count);

        var minimal = Load(relativePath: "worlds/debug/labs/minimal.puck");
        var installation = WorldAvatarInstall.Install(current: minimal, module: moth);

        Assert.Equal(expected: WorldAvatarPolicy.Substitute, actual: installation.Policy);
        // Her creations' drivers read world rows her own rules write (state.dashPose.$body, the worn screen's raise) and
        // dynamics rows (gait-pace) no module carries yet, so a world that lacks them seats her as its own avatar.
        Assert.Contains(collection: installation.Refusals, filter: refusal => refusal.Contains(value: "names no declared", comparisonType: StringComparison.Ordinal));
        Assert.True(condition: WorldDefinitionValidator.TryValidateLocally(definition: installation.Definition, reason: out var reason), userMessage: reason);
    }

    [Fact]
    public void AnInstallIsTapedWholeAndNamesTheSameModuleWhenReadBack() {
        foreach (var (path, name) in new[] { ("worlds/debug/labs/minimal.puck", "walker"), ("worlds/debug/labs/moth.puck", "moth") }) {
            var module = Export(definition: Load(relativePath: path), name: name);

            Assert.True(condition: Protocol.WorldSubmissionCodec.TryEncodeMutation(bytes: out var bytes, failure: out var failure, mutation: new Protocol.WorldMutation.InstallAvatar(Module: module, Principal: Commands.Principal.Console)), userMessage: failure.Detail);
            Assert.True(condition: Protocol.WorldSubmissionCodec.TryDecodeMutation(bytes: bytes, failure: out failure, mutation: out var decoded), userMessage: failure.Detail);
            Assert.Equal(expected: WorldAvatarModule.Key(module: module), actual: WorldAvatarModule.Key(module: Assert.IsType<Protocol.WorldMutation.InstallAvatar>(@object: decoded).Module));
        }
    }

    [Fact]
    public void TheAvatarLabsVisitAcceptsTheHomesWalkerUnderItsEnvelope_AndTheHomeSubstitutesTheMoth() {
        var home = Load(relativePath: "worlds/debug/labs/avatars.puck");
        var visit = Load(relativePath: "worlds/debug/labs/avatars-visit.puck");
        var walker = Export(definition: home, name: "walker");
        var arrived = WorldAvatarInstall.Install(current: visit, module: walker);

        Assert.True(condition: (arrived.Policy == WorldAvatarPolicy.Accept), userMessage: string.Join(separator: " | ", values: arrived.Refusals));
        Assert.Equal(expected: 3f, actual: WorldDefinitionRows.FindKit(kits: arrived.Definition.Kits, name: WorldAvatarInstall.Name(key: arrived.Key, row: "walker"))!.Motion.Speed.Value);
        Assert.True(condition: WorldAvatarInstall.IsInstalled(definition: arrived.Definition, key: WorldAvatarModule.Key(module: walker)));
        Assert.Contains(collection: WorldAvatarModule.Exported(definition: home).Keys, expected: arrived.Key);

        // The home stands on the set, which seats no character, so it declares none of the rows the Moth's creations read
        // and her module carries none: the home seats a character claiming her as its own walker.
        var moth = Export(definition: visit, name: "moth");
        var visited = WorldAvatarInstall.Install(current: home, module: moth);

        Assert.Equal(expected: WorldAvatarPolicy.Substitute, actual: visited.Policy);
        Assert.Contains(collection: visited.Refusals, filter: static refusal => refusal.Contains(value: "names no declared", comparisonType: StringComparison.Ordinal));
    }

    [Fact]
    public void AClaimIsTapedAsTheExportItNames() {
        var claim = new Protocol.WorldCommand.ClaimAvatar(Avatar: "walker", EntityIndex: 0, Principal: Commands.Principal.Seat(slot: 1));
        var none = (claim with { Avatar = null });

        foreach (var command in new Protocol.WorldCommand[] { claim, none }) {
            Assert.True(condition: Protocol.WorldSubmissionCodec.TryEncodeCommand(bytes: out var bytes, command: command, failure: out var failure), userMessage: failure.Detail);
            Assert.True(condition: Protocol.WorldSubmissionCodec.TryDecodeCommand(bytes: bytes, command: out var decoded, failure: out failure), userMessage: failure.Detail);
            Assert.Equal(expected: command, actual: decoded);
        }
    }

    [Fact]
    public void InstalledRowsSelectOnlyTheBodiesClaimingTheModule() {
        var minimal = Load(relativePath: "worlds/debug/labs/minimal.puck");
        var walker = Export(definition: minimal, name: "walker");
        var installed = WorldAvatarInstall.Install(current: Admitting(world: minimal, admission: new WorldAvatarAdmission(Policies: [WorldAvatarPolicy.Accept])), module: walker);
        var selectors = installed.Definition.Assignment.Selectors;

        Assert.Equal(expected: WorldAvatarInstall.Name(key: installed.Key, row: "walker"), actual: WorldRowSelector.Match(registers: new Claimant(Claim: installed.Key), selectors: selectors));
        Assert.Null(WorldRowSelector.Match(registers: new Claimant(Claim: null), selectors: selectors));
        Assert.Null(WorldRowSelector.Match(registers: new Claimant(Claim: Assets.ContentPin.OfText(text: "another module").ToString()), selectors: selectors));
    }

    // A body reading no register, claiming one avatar or none.
    private readonly record struct Claimant(string? Claim) : WorldRowSelector.IRegisters {
        public bool TryRead(int selector, out long raw) {
            raw = 0L;

            return false;
        }
    }
}
