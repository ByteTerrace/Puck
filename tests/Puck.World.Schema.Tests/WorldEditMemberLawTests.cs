using System.Text;
using Puck.Abstractions.Counting;
using Puck.Commands;
using Puck.Testing;
using Puck.World.Protocol;
using Xunit;

namespace Puck.World.Schema.Tests;

public sealed class WorldEditMemberLawTests(ITestOutputHelper output) {
    private static WorldDefinition Source(int channels) => new(
        Simulation: new WorldSimulationDefaults(RateHz: 240),
        HostRaw: WorldHostDefaults.Absent with { Authority = "127.0.0.1:7777", Height = 1, Listen = "127.0.0.1:7777", Width = 1 },
        ChannelsRaw: Enumerable.Range(0, channels).Select(i => new WorldChannel($"action{i:D6}", ChannelShape.Binary, Composition: true)).ToArray());

    private static WorldDefinition Read(byte[] bytes, WorldDefinition? previous = null) {
        Assert.True(WorldDefinitionLoader.TryLoadForEdit(bytes, "edit", out var edited, out var reason, previous: previous), reason);
        return Assert.IsType<WorldDefinition>(edited);
    }

    [Fact]
    public void TheFirstEditAfterACompiledHitReusesTheAuthoredSectionButNotTheHostOverride() {
        using var files = new TemporaryDirectory();
        var source = Source(48);
        var cache = new CompiledWorldCache(files.PathOf("compiled"));
        var bytes = WorldDefinitionSerialization.Serialize(source);
        var path = files.PathOf("edit.world.json");
        WorldDefinition Boot(bool hit) {
            var compiled = cache.For(path, string.Empty);
            Assert.True(WorldDefinitionLoader.TryLoadForAdmission(bytes, path, out var admission, out var reason,
                compiled: compiled, overrides: document => document with { HostRaw = document.Host with { Width = 256 } }), reason);
            Assert.Equal(hit, compiled.Resolution!.LoadedFrom is not null);
            return admission!.Definition;
        }

        _ = Boot(false);
        var boot = Boot(true);
        var changed = Read(WorldDefinitionSerialization.Serialize(source with { DocumentId = "edited" }), boot);
        Assert.Equal(256, boot.Host.Width);
        Assert.Equal(1, changed.Host.Width);
        Assert.Equal("edited", changed.DocumentId);
        Assert.Same(boot.ChannelsRaw, changed.ChannelsRaw);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public void AnEditOutsideBootInputsKeepsPreparedValuesAndAPreparationEditRecomputesThem(int compiledBoots) {
        using var files = new TemporaryDirectory();
        var source = Source(48) with { Metadata = new WorldMetadataSection(Title: "Before") };
        var bytes = WorldDefinitionSerialization.Serialize(source);
        var path = files.PathOf("edit.world.json");
        var cache = new CompiledWorldCache(files.PathOf("compiled"));
        WorldDefinition Boot(bool hit) {
            var compiled = cache.For(path, string.Empty);
            Assert.True(WorldDefinitionLoader.TryLoadForAdmission(bytes, path, out var admission, out var reason, compiled: compiled), reason);
            Assert.Equal(hit, compiled.Resolution!.LoadedFrom is not null);
            return admission!.Definition;
        }
        if (compiledBoots == 2) { _ = Boot(false); }
        var before = compiledBoots == 0 ? Read(bytes) : Boot(compiledBoots == 2);
        var edit = source with { Metadata = new WorldMetadataSection(Title: "After") };
        var next = WorldDefinitionSerialization.Serialize(edit);
        var after = Read(next, before);
        Assert.Equal("After", after.Metadata!.Title);
        Assert.Same(before.HostRaw, after.HostRaw);
        Assert.Equal(WorldDefinitionSerialization.Serialize(Read(next)), WorldDefinitionSerialization.Serialize(after));

        var moved = WorldDefinitionSerialization.Serialize(edit with { HostRaw = edit.Host with { Width = 512 } });
        var prepared = Read(moved, after);
        Assert.Equal(512, prepared.Host.Width);
        Assert.Equal(1, after.Host.Width);
        Assert.Equal(WorldDefinitionSerialization.Serialize(Read(moved)), WorldDefinitionSerialization.Serialize(prepared));
    }

    [Fact]
    public void PresentationAndTimeoutEditsRetainSetupButCannotChangeADrawInput() {
        var source = Source(128) with {
            Metadata = new WorldMetadataSection(Title: "Still here"),
            PopulationRaw = new WorldBodiesDefaults(LocalSeatsRaw: 1, CapacityRaw: 8,
                SeatSpawnsRaw: ["main"], SleepAfterSeconds: 120m, ReconnectGraceSeconds: 10),
        };
        var before = Read(WorldDefinitionSerialization.Serialize(source));
        var next = source with {
            HostRaw = source.Host with { Width = 1280, Height = 720, Fullscreen = true },
            PopulationRaw = source.Population with { ReconnectGraceSeconds = 20, SleepAfterSeconds = 180m },
        };
        var bytes = WorldDefinitionSerialization.Serialize(next);
        var edited = Read(bytes, before);
        Assert.Same(before.Metadata, edited.Metadata);
        Assert.Equal(WorldDefinitionSerialization.Serialize(Read(bytes)), WorldDefinitionSerialization.Serialize(edited));
        var invalid = WorldDefinitionSerialization.Serialize(next with { HostRaw = next.Host with { BackendRow = "missing" } });
        Assert.False(WorldDefinitionLoader.TryLoadForEdit(invalid, "edit", out _, out var refusal, previous: edited));
        Assert.False(WorldDefinitionLoader.TryLoadForEdit(invalid, "edit", out _, out var fresh));
        Assert.Equal(fresh, refusal);
    }

    [Fact]
    public void FileEditsReusePreparedSectionsWithoutLeakingFileProvenanceIntoWireEdits() {
        using var files = new TemporaryDirectory();
        var path = files.PathOf("edit.world.json");
        var source = Source(128) with { Metadata = new WorldMetadataSection(Title: "Before") };
        File.WriteAllBytes(path, WorldDefinitionSerialization.Serialize(source));
        Assert.True(WorldDefinitionLoader.TryLoadFileForEdit(path, out var before, out var oldPin, out var reason), reason);

        var bytes = WorldDefinitionSerialization.Serialize(source with { Metadata = new WorldMetadataSection(Title: "After") });
        File.WriteAllBytes(path, bytes);
        Assert.True(WorldDefinitionLoader.TryLoadFileForEdit(path, out var file, out var pin, out reason, unchangedFrom: oldPin, previous: before), reason);
        Assert.NotEqual(oldPin, pin);
        Assert.True(WorldDefinitionLoader.IsFileAdmission(file!));
        Assert.Equal("After", file!.Metadata!.Title);
        Assert.Same(before!.HostRaw, file.HostRaw);
        Assert.True(WorldDefinitionLoader.TryLoadForEdit(bytes, path, out var wire, out reason,
            documentDirectory: file.DocumentDirectory, previous: file), reason);
        Assert.False(WorldDefinitionLoader.IsFileAdmission(wire!));
        Assert.Same(file.HostRaw, wire!.HostRaw);
    }

    [Fact]
    public void BindingWalksRemainVisibleToObserversAndAnIndependentLabelRetainsTheBoot() {
        static byte[] Label(string text) => WorldDefinitionSerialization.Serialize(Source(128) with {
            BindingOverlaysRaw = [new WorldBindingOverlay(Id: "panel", Document: new BindingProfileDocument(
                Version: BindingProfileDocument.CurrentVersion, Modifiers: [], Chords: [
                    new BindingChordDefinition(Group: "panel", Page: new BindingPageDefinition(Id: "base", Entries: [], Label: text))
                ]))]
        });
        var initial = Label("Talk");
        var before = WorldDocumentReads.Record(() => Read(initial), out var reads);
        Assert.True(reads.Contains(WorldDocumentInput.BindingOverlays));
        var bytes = Label("Speak");
        var edit = Read(bytes, before);
        Assert.Same(before.HostRaw, edit.HostRaw);
        Assert.Same(before.ChannelsRaw, edit.ChannelsRaw);
        Assert.NotSame(before.BindingOverlaysRaw, edit.BindingOverlaysRaw);
        Assert.Equal(WorldDefinitionSerialization.Serialize(Read(bytes)), WorldDefinitionSerialization.Serialize(edit));
    }

    [Fact]
    public void AChangedRemovedOrMalformedMemberCannotBorrowThePreviousReading() {
        var original = Source(128);
        var basis = Read(WorldDefinitionSerialization.Serialize(original));
        var changed = Read(WorldDefinitionSerialization.Serialize(Source(129)), basis);
        Assert.Equal(129, changed.ChannelsRaw!.Count);
        Assert.Equal(128, basis.ChannelsRaw!.Count);
        var removed = Read(WorldDefinitionSerialization.Serialize(original with { ChannelsRaw = null }), basis);
        Assert.Null(removed.ChannelsRaw);

        var text = Encoding.UTF8.GetString(WorldDefinitionSerialization.Serialize(original));
        foreach (var invalid in new[] { text + "{}", text.Replace("action000000", "bad", StringComparison.Ordinal).Replace("\"name\"", "\"misspelled\"", StringComparison.Ordinal) }) {
            Assert.False(WorldDefinitionLoader.TryLoadForEdit(Encoding.UTF8.GetBytes(invalid), "edit", out _, out var why, previous: basis));
            Assert.NotEmpty(why);
        }
    }

    [Fact]
    public void AnEditParsesOnlyTheChangedMembers() {
        var source = Source(8_192);
        var previous = Read(WorldDefinitionSerialization.Serialize(source));
        var bytes = WorldDefinitionSerialization.Serialize(source with { DocumentId = "edited" });
        var fresh = Read(bytes);
        var edited = Read(bytes, previous);
        Assert.Same(previous.ChannelsRaw, edited.ChannelsRaw);
        Assert.Same(previous.HostRaw, edited.HostRaw);
        var removed = Read(WorldDefinitionSerialization.Serialize(source), edited);
        Assert.Null(removed.DocumentId);
        Assert.Same(previous.HostRaw, removed.HostRaw);
        Assert.NotSame(fresh.ChannelsRaw, edited.ChannelsRaw);
        Assert.Equal(WorldDefinitionSerialization.Serialize(fresh), WorldDefinitionSerialization.Serialize(edited));
        var allocated = AllocationWindow.Measure(() => _ = Read(bytes, previous));
        output.WriteLine($"Reading a {bytes.Length} byte edited source allocated {allocated} bytes.");
        Assert.InRange(allocated, 0, Math.Min(50L << 20, bytes.Length / 2));
    }
}
