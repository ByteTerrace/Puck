using Puck.Abstractions;
using Puck.Confinement;
using Puck.Testing;
using Puck.World.Protocol;
using Puck.World.Server;
using Puck.World.Transpiler;
using Xunit;
using static Puck.World.Testing.CompiledWorldFixtures;

namespace Puck.World.Games.Tests;

[Collection(DocumentCompositionCollection.Name)]
public sealed class ReleaseAdmissionLawTests {
    private sealed class Installation : IDisposable {
        private readonly TemporaryDirectory m_files = new();
        public string Path { get; }
        public string Basis { get; }
        public CompiledWorldCache Cache { get; }

        public Installation(string? replace = null) {
            const string Version = "1.0.0";
            const string Root = "versions/1.0.0/worlds/example/";
            var engine = m_files.PathOf("versions/1.0.0");
            var patch = m_files.WriteBytes(Root + PatchBeside, File.ReadAllBytes(ShippedPatch()));
            Basis = m_files.WriteText(Root + "basis.world.json", CompiledWorldFixtures.World.Replace("PATCH", PatchBeside, StringComparison.Ordinal));
            Path = m_files.WriteText(Root + "test.world.json", """{"imports":[{"document":"basis","defaults":true}]}""");
            var file = CompiledWorld.Beside(Path);
            Assert.True(WorldCompileSession.Shared.TryCompileWorld(Path, File.ReadAllBytes(Path), out var bytes, out var reason,
                Catalog.CompositionFingerprint, Catalog), reason);
            File.WriteAllBytes(file, bytes);
            Assert.True(WorldDefinitionFileSource.TryBindRelease(Path, Catalog, out _, out reason), reason);
            if (replace is "build" or "catalog" or "source") {
                Assert.True(CompiledWorld.TryDecode(File.ReadAllBytes(file), out var header, out var container, out reason), reason);
                var other = replace switch {
                    "build" => header with { EngineBuild = "another" },
                    "source" => header with { SourceHash = Puck.Assets.AssetContentHash.OfText("other") },
                    _ => header with { CatalogFingerprint = "another" },
                };
                File.WriteAllBytes(file, CompiledWorld.Encode(other, container.Chunks));
            }
            string[] pins = [.. new[] { Path, Basis, file, patch }.Select(static name => "sha256/" + ContentDigest.HexOf(File.ReadAllBytes(name)))];
            using var install = InstallTransaction.TryBegin(m_files.RootPath);
            Assert.NotNull(install);
            Assert.Null(install.CommitApply(Version, "test", 1, pins[0], pins, static (_, _) => 1, false, out _));
            if (replace is "root" or "import") { File.AppendAllText(replace == "root" ? Path : Basis, " "); }
            if (replace == "product") { File.AppendAllText(file, " "); }
            if (replace == "downloaded") {
                // A byte-identical copy matches every installer pin. Only where it lies keeps it from the evidence.
                var copy = m_files.PathOf("downloads/example");
                CopyTree(System.IO.Path.GetDirectoryName(Path)!, copy);
                Path = System.IO.Path.Combine(copy, System.IO.Path.GetFileName(Path));
            }
            var trust = new WorldFolderTrust(engine, m_files.PathOf("checkouts"), m_files.PathOf("own"));
            Cache = new CompiledWorldCache(m_files.PathOf("cache"), trust: replace == "unverified" ? WorldFolderTrust.Process : trust);
        }

        public void Dispose() => m_files.Dispose();

        private static void CopyTree(string from, string to) {
            foreach (var source in Directory.EnumerateFiles(from, "*", SearchOption.AllDirectories)) {
                var target = System.IO.Path.Combine(to, System.IO.Path.GetRelativePath(from, source));
                Directory.CreateDirectory(System.IO.Path.GetDirectoryName(target)!);
                File.Copy(source, target);
            }
        }
    }

    [Fact]
    public void InstalledReleaseSkipsSourceWorkAndReplaysTheSameAdmittedMembers() {
        using var install = new Installation();
        Assert.True(WorldDefinitionLoader.TryLoadFileForAdmission(install.Path, out var full, out var pin, out var reason,
            catalog: Catalog, catalogFingerprint: Catalog.CompositionFingerprint), reason);
        var boot = Boot(install.Path, install.Cache);
        Assert.Contains(boot.Resolution.Kept, static code => code.ToString() == "ADMT");
        Assert.Equal(0L, boot.Work.Read(WorldBootWork.Parses));
        Assert.Equal(0L, boot.Work.Read(WorldBootWork.Compositions));
        Assert.Equal(0L, boot.Work.Read(WorldBootWork.CompositionsShared));
        Assert.InRange(boot.Work.Read(WorldBootWork.Validations), 1L, WorldDefinitionValidator.UnitsIn(full!.Definition) - 1L);
        Assert.Equal(pin, boot.Admission.SourceContentHash);
        Assert.True(WorldDefinitionLoader.IsFileAdmission(boot.Admission.Definition));
        Assert.True(boot.Admission.AppliesTo(boot.Admission.Definition, Catalog));
        Assert.Equal(WorldDefinitionSerialization.Serialize(full.Definition), WorldDefinitionSerialization.Serialize(boot.Admission.Definition));
        Assert.Equal(Digests(full.Definition), Digests(boot.Admission.Definition));
        Assert.Equal(Replay(full.Definition), Replay(boot.Admission.Definition));
    }

    private static (string, string)[] Digests(WorldDefinition definition) =>
        [.. WorldDefinitionMembers.Of(definition).Members.OrderBy(static m => m.Name, StringComparer.Ordinal).Select(static m => (m.Name, m.Digest))];

    private static ulong Replay(WorldDefinition definition) {
        using var state = new TemporaryDirectory();
        using var fixture = Fixtures.FreshServer(definition);
        var tape = new WorldReplayTape(stateRoot: new WorldStateRoot(state.RootPath), liveServer: fixture.Server,
            profiles: fixture.Server.Profiles, transport: new LoopbackTransport(fixture.Server), engines: [],
            machineHostFactory: Fixtures.MachineHostFactory, addonHostFactory: static (_, _) => new NullAddonHost());
        Assert.True(tape.TryBeginRecording("release", out var refusal), refusal);
        for (var tick = 0; tick < 30; tick++) {
            fixture.Step();
            tape.NoteTick();
        }
        var result = tape.StopRecording();
        Assert.Null(result.VerifyFault);
        var verdict = result.Verdict ?? tape.Verify("release");
        Assert.True(verdict.Passing, verdict.Describe());
        return verdict.Primary.Replayed;
    }

    [Theory]
    [InlineData("root")]
    [InlineData("import")]
    [InlineData("product")]
    [InlineData("build")]
    [InlineData("catalog")]
    [InlineData("source")]
    [InlineData("unverified")]
    [InlineData("downloaded")]
    public void OnlyTheInstalledInputsCanReuseEvidence(string changed) {
        using var install = new Installation(changed);
        var boot = Boot(install.Path, install.Cache);
        Assert.DoesNotContain(boot.Resolution.Kept, static code => code.ToString() == "ADMT");
        Assert.Equal(1L, boot.Work.Read(WorldBootWork.Parses));
        Assert.True(WorldDefinitionLoader.IsFileAdmission(boot.Admission.Definition));
        Assert.Equal(WorldDefinitionValidator.UnitsIn(boot.Admission.Definition), boot.Work.Read(WorldBootWork.Validations));
    }

    [Fact]
    public void AChangedSectionStillHasToPass() {
        using var install = new Installation();
        var request = install.Cache.For(install.Path, Catalog.CompositionFingerprint);
        Assert.False(WorldDefinitionLoader.TryLoadFileForAdmission(install.Path, out _, out _, out var reason,
            catalog: Catalog, catalogFingerprint: Catalog.CompositionFingerprint, compiled: request,
            overrides: static d => d with { Metadata = new WorldMetadataSection(Title: "Bad]") }));
        Assert.Contains(request.Resolution!.Kept, static code => code.ToString() == "ADMT");
        Assert.Contains("metadata.title", reason);
    }
}
