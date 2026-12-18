using Xunit;

namespace Puck.SdfVm.Tests;

/// <summary>
/// Laws over <see cref="SdfMeshBakeClosure"/> beyond the bake's own roots: a walk from this assembly's fixture reaches what
/// its code runs (a callee in another assembly, an override behind an abstract call, a static constructor) and leaves out
/// what its code only carries, and names every shape of signature and operand the IL can hold.
/// </summary>
public sealed class SdfMeshBakeClosureLawTests {
    private static readonly (string Assembly, string Type, string? Method)[] FixtureRoot = [("Puck.SdfVm.Tests", "Puck.SdfVm.Tests.SdfMeshBakeClosureFixture", "Run")];

    [Fact]
    public void AWalkReachesWhatItsCodeRunsAndNoMore() {
        var closure = SdfMeshBakeClosure.Of(directory: AppContext.BaseDirectory, roots: FixtureRoot);
        var members = closure.Members.Keys;

        Assert.Contains(collection: members, filter: static member => member.StartsWith(comparisonType: StringComparison.Ordinal, value: "Puck.SdfVm.Tests!Puck.SdfVm.Tests.SdfMeshBakeClosureFixture.Run`0("));
        // The override behind the abstract call, the static constructor of the static field read, and the callee in
        // another assembly.
        Assert.Contains(collection: members, filter: static member => member.StartsWith(comparisonType: StringComparison.Ordinal, value: "Puck.SdfVm.Tests!Puck.SdfVm.Tests.SdfMeshBakeClosureFixture/Doubling.Apply"));
        Assert.Contains(collection: members, filter: static member => member.StartsWith(comparisonType: StringComparison.Ordinal, value: "Puck.SdfVm.Tests!Puck.SdfVm.Tests.SdfMeshBakeClosureFixture/Table..cctor"));
        Assert.Contains(collection: members, filter: static member => member.StartsWith(comparisonType: StringComparison.Ordinal, value: "Puck.SdfVm!Puck.SdfVm.SdfMeshGeometryBuilder..ctor"));
        // A type only a parameter carries is named, never walked.
        Assert.DoesNotContain(collection: members, filter: static member => member.StartsWith(comparisonType: StringComparison.Ordinal, value: "Puck.SdfVm.Tests!Puck.SdfVm.Tests.SdfMeshBakeClosureFixture/Carried"));
        // An implementation of the called member that no walked code makes is never reached.
        Assert.DoesNotContain(collection: members, filter: static member => member.StartsWith(comparisonType: StringComparison.Ordinal, value: "Puck.SdfVm.Tests!Puck.SdfVm.Tests.SdfMeshBakeClosureFixture/Halving"));
        Assert.Equal(expected: "root", actual: closure.Reasons[members.First(predicate: static member => member.Contains(comparisonType: StringComparison.Ordinal, value: "SdfMeshBakeClosureFixture.Run`0("))]);
        // The same build walks to the same closure.
        Assert.Equal(expected: closure.Hash, actual: SdfMeshBakeClosure.Of(directory: AppContext.BaseDirectory, roots: FixtureRoot).Hash);
        // Naming roots walks nothing (CodeIdentity is lazy), so a root that names nothing throws when the closure is first
        // asked for.
        _ = Assert.Throws<KeyNotFoundException>(testCode: static () => SdfMeshBakeClosure.Of(directory: AppContext.BaseDirectory, roots: [("Puck.SdfVm.Tests", "Puck.SdfVm.Tests.NoSuchType", null)]).Members);
        _ = Assert.Throws<KeyNotFoundException>(testCode: static () => SdfMeshBakeClosure.Of(directory: AppContext.BaseDirectory, roots: [("Puck.SdfVm.Tests", "Puck.SdfVm.Tests.SdfMeshBakeClosureFixture", "NoSuchMethod")]).Members);
        _ = Assert.Throws<ArgumentNullException>(testCode: static () => SdfMeshBakeClosure.Of(directory: AppContext.BaseDirectory, roots: null!));
    }
    // The bake identity names the stored meshes a build reads, so it follows only code that can change a mesh. What the
    // bake reports (its long-step lines, the diagnostics they are written through) and counts changes no mesh: a change
    // there that moved the identity once orphaned every stored bake. The identity's walk stops at it.
    [Fact]
    public void TheBakeIdentityFollowsNothingTheBakeOnlyReportsOrCounts() {
        var closure = SdfMeshBakeClosure.Of(directory: AppContext.BaseDirectory, reportUnlisted: false);
        string[] observation = [
            "Puck.Abstractions!Puck.Abstractions.LongSteps",
            "Puck.Abstractions!Puck.Abstractions.EngineDiagnostics",
            "Puck.Abstractions!Puck.Abstractions.Counting.ShardedWorkCounterSet",
            "Puck.Abstractions!Puck.Abstractions.Counting.ForwardingWorkCounterSource",
        ];

        Assert.DoesNotContain(collection: closure.Members.Keys, filter: member => observation.Any(predicate: prefix => (member.StartsWith(comparisonType: StringComparison.Ordinal, value: (prefix + ".")) || member.StartsWith(comparisonType: StringComparison.Ordinal, value: (prefix + "/")) || (member == prefix))));
    }
    [Fact]
    public void EveryMemberTheBakeReachesOnlyThroughABoundaryIsClassified() {
        // A member the walks reach only through a marked boundary (a job, a queue, a price) and that no neutrality reason
        // names is folded into the identity by accident and reported at boot ("[code identity] Unlisted hidden member"):
        // each must be listed with why it changes no mesh, or reached from the bake's own code so that it counts.
        var unlisted = SdfMeshBakeClosure.Of(directory: AppContext.BaseDirectory, reportUnlisted: false).Hidden
            .Where(predicate: static entry => (entry.Value.Reason is null))
            .Select(selector: static entry => $"{entry.Key} <- {entry.Value.Chain}")
            .ToArray();

        Assert.True(condition: (unlisted.Length == 0), userMessage: $"Unlisted hidden members:\n{string.Join(separator: '\n', value: unlisted)}");
    }
    [Fact]
    public void EveryMemberTheTraceJudgeReachesOnlyThroughABoundaryIsClassified() {
        // The trace judge's own identity (SdfMeshTraceJudge.CodeIdentity) walks from the judge as the bake's walks do, and a
        // cold boot reports what it folds unlisted just the same.
        var unlisted = SdfMeshBakeClosure.Of(directory: AppContext.BaseDirectory, reportUnlisted: false, roots: [("Puck.SdfVm", "Puck.SdfVm.SdfMeshTraceJudge", null)]).Hidden
            .Where(predicate: static entry => (entry.Value.Reason is null))
            .Select(selector: static entry => $"{entry.Key} <- {entry.Value.Chain}")
            .ToArray();

        Assert.True(condition: (unlisted.Length == 0), userMessage: $"Unlisted hidden members:\n{string.Join(separator: '\n', value: unlisted)}");
    }
    [Fact]
    public void AClassLayoutCountsOnlyTheFieldsTheCodeTouches() {
        var members = SdfMeshBakeClosure.Of(directory: AppContext.BaseDirectory, roots: FixtureRoot).Members;

        UInt128 Of(string type, string suffix) => members.Single(predicate: member => member.Key.Contains(comparisonType: StringComparison.Ordinal, value: (("SdfMeshBakeClosureFixture/" + type) + suffix))).Value;

        // An unread field changes nothing, a read field's type does, and a whole value type counts every field.
        Assert.Equal(expected: Of(suffix: " [layout]", type: "Lean"), actual: Of(suffix: " [layout]", type: "Held"));
        Assert.NotEqual(expected: Of(suffix: " [layout]", type: "Lean"), actual: Of(suffix: " [layout]", type: "Wide"));
        Assert.NotEqual(expected: Of(suffix: " [layout]", type: "StructLean"), actual: Of(suffix: " [layout]", type: "StructWide"));
        // A record a walk copies with `with` and reads one property of is layout-equal to a record with that property alone,
        // whose synthesized copy moves every field without reading any; one the code makes counts every field.
        Assert.Equal(expected: Of(suffix: " [layout]", type: "CopiedLean"), actual: Of(suffix: " [layout]", type: "CopiedWide"));
        Assert.NotEqual(expected: Of(suffix: " [layout]", type: "MadeLean"), actual: Of(suffix: " [layout]", type: "MadeWide"));
    }
    [Fact]
    public void BakeInputSemanticsRemainInTheClosureWhileTheirStorageDoesNot() {
        var closure = SdfMeshBakeClosure.Of(directory: AppContext.BaseDirectory);

        void Requires(Type type, string method) {
            var prefix = $"{type.Assembly.GetName().Name}!{type.FullName}.{method}`";

            Assert.Contains(collection: closure.Members.Keys, filter: member => member.StartsWith(comparisonType: StringComparison.Ordinal, value: prefix));
        }

        // Choosing a batch, addressing its points/poses and encoding the dispatch are product inputs, even when
        // storage growth changes independently. These are current semantic entries, not a saved member/hash ledger.
        Requires(type: typeof(SdfMeshPathBake), method: nameof(SdfMeshPathBake.TryTake));
        Requires(type: typeof(SdfMeshBakeBatch), method: nameof(SdfMeshBakeBatch.PointRuns));
        Requires(type: typeof(SdfMeshBakeBatch), method: ("get_" + nameof(SdfMeshBakeBatch.InputRows)));
        Requires(type: typeof(SdfMeshBakeBatch), method: nameof(SdfMeshBakeBatch.PoseBase));
        Requires(type: typeof(SdfMeshBakeBatch), method: nameof(SdfMeshBakeBatch.WriteSampledDirectory));
        Requires(type: typeof(SdfMeshBakeBlock), method: nameof(SdfMeshBakeBlock.Write));
        Assert.True(condition: closure.Reads(type: typeof(SdfMeshBakeBatch)));

        // The encoder's quantization is part of the drawn product; reading an entry back and copying a mesh into its
        // storage are not, and the entry format's version owns what an entry's bytes mean.
        var codec = typeof(SdfMeshStore).Assembly.GetType(name: "Puck.SdfVm.SdfMeshStoreCodec", throwOnError: true)!;

        Requires(method: "Encode", type: codec);
        Assert.DoesNotContain(collection: closure.Members.Keys, filter: static member => member.StartsWith(comparisonType: StringComparison.Ordinal, value: "Puck.SdfVm!Puck.SdfVm.SdfMeshStoreDecoder.TryDecode`"));
        Assert.DoesNotContain(collection: closure.Members.Keys, filter: static member => member.StartsWith(comparisonType: StringComparison.Ordinal, value: "Puck.SdfVm!Puck.SdfVm.SdfMesh.NativeCopy`"));
        Assert.DoesNotContain(collection: closure.Members.Keys, filter: static member => member.StartsWith(comparisonType: StringComparison.Ordinal, value: "Puck.SdfVm!Puck.SdfVm.SdfMesh/NativeStorage"));

        // Neither the background GPU work nor the bake's client of it, which only carry a batch's rows and samples to
        // the device and back, may enter derivation; nor may memory accounting and storage, which pace admission and hold
        // the words the bake's own code writes.
        Type[] transports = [
            typeof(SdfMeshBakeBacklog), typeof(SdfGpuWork), typeof(SdfGpuWork).Assembly.GetType(name: "Puck.SdfVm.SdfMeshBakeGpuWork", throwOnError: true)!,
            typeof(Puck.Hosting.Jobs.MemoryAccount), typeof(Puck.Hosting.Jobs.MemoryAccount.Owner), typeof(Puck.Hosting.HostMemory),
            typeof(Puck.Abstractions.Memory.OwnedBuffer<>), typeof(Puck.Abstractions.Memory.GuardedAllocator),
        ];

        foreach (var transport in transports) {
            var transportPrefix = $"{transport.Assembly.GetName().Name}!{transport.FullName}";

            Assert.DoesNotContain(collection: closure.Members.Keys, filter: member => member.StartsWith(comparisonType: StringComparison.Ordinal, value: transportPrefix));
            Assert.False(condition: closure.Reads(type: transport));
        }
    }
    [Fact]
    public void TheFieldDerivationReachesNoAppearance() {
        var closure = SdfMeshBakeClosure.Of(directory: AppContext.BaseDirectory);
        var program = typeof(Puck.SignedDistance.SdfProgram);

        // The program's constructor is the field derivation and stays in the closure; the appearance it is joined to
        // (SdfProgram.Of) and the palette values it packs never enter it, so an appearance edit keeps every stored mesh.
        Assert.Contains(collection: closure.Members.Keys, filter: member => member.StartsWith(value: $"{program.Assembly.GetName().Name}!{program.FullName}..ctor`", comparisonType: StringComparison.Ordinal));
        Type[] appearances = [
            typeof(Puck.SignedDistance.SdfAppearance), typeof(Puck.SignedDistance.SdfMaterial), typeof(Puck.SignedDistance.SdfPaint),
            typeof(Puck.SignedDistance.SdfShadeStyle), typeof(Puck.SignedDistance.SdfFlow), typeof(Puck.SignedDistance.SdfGlass),
            typeof(Puck.SignedDistance.SdfInset), typeof(Puck.SignedDistance.SdfWeathering), typeof(Puck.SignedDistance.SdfMaterialLayers),
            typeof(Puck.SignedDistance.SdfScreenSurface),
        ];

        foreach (var appearance in appearances) {
            var prefix = $"{appearance.Assembly.GetName().Name}!{appearance.FullName}";

            Assert.DoesNotContain(collection: closure.Members.Keys, filter: member => (member.StartsWith(comparisonType: StringComparison.Ordinal, value: (prefix + ".")) || member.StartsWith(comparisonType: StringComparison.Ordinal, value: (prefix + " "))));
            Assert.False(condition: closure.Reads(type: appearance));
        }
    }
    [Fact]
    public void TheOutlineCarriesOnlyFactsThatReachNoFieldWordOrAreHashed() {
        // SdfAppearanceOutline is the one appearance input of the field constructor, and its values reach neither the code
        // identity nor the kernels. Each member is safe for its own reason: the material count and declared screens only
        // validate material lanes (and fill a header lane no field kernel reads), the vectors only size the stream's tail,
        // glass enters every glass group's geometry (SdfMeshGeometryBuilder.AppendGlass), and a shadowless material only
        // partitions its shapes into groups of their own (SdfProgram.IsShadowlessRange, SdfMeshBakeGroup.CastsNoShadow),
        // whose mesh is the one a casting group of the same instances bakes and whose flag reaches the draws through the
        // group, never the stored mesh. Each material's glass and shadowless bits are one byte of classes. A member added
        // here must be one of those kinds, or hashed into the geometry, before this list grows. Matches compares the same
        // inputs for reuse.
        var outline = typeof(Puck.SignedDistance.SdfAppearanceOutline);
        const System.Reflection.BindingFlags Declared = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.DeclaredOnly;

        Assert.Equal(
            expected: ["DeclaresScreen", "IsGlass", "IsShadowless", "Matches", "Materials", "Screens", "Vectors"],
            actual: outline.GetMembers(bindingAttr: System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.DeclaredOnly)
                .Where(predicate: static member => (member.MemberType is (System.Reflection.MemberTypes.Property or System.Reflection.MemberTypes.Method)))
                .Where(predicate: static member => !member.Name.StartsWith(comparisonType: StringComparison.Ordinal, value: "get_"))
                .Select(selector: static member => member.Name).Order(comparer: StringComparer.Ordinal).ToArray()
        );
        Assert.Equal(
            expected: [typeof(byte[]), typeof(int), typeof(int[])],
            // A constant (the class bits) is no field a value carries.
            actual: outline.GetFields(bindingAttr: Declared).Where(predicate: static field => !field.IsLiteral).Select(selector: static field => field.FieldType).OrderBy(keySelector: static type => type.Name, comparer: StringComparer.Ordinal).ToArray()
        );
    }
}
/// <summary>The fixture <see cref="SdfMeshBakeClosureLawTests"/> walks from: one method holding every shape of IL the
/// walk names.</summary>
public static unsafe class SdfMeshBakeClosureFixture {
    /// <summary>Runs every shape the walk names.</summary>
    /// <param name="carried">A value the method only carries.</param>
    /// <param name="choice">The case a switch takes.</param>
    /// <param name="held">A class whose one field the method reads.</param>
    /// <param name="lean">A class holding only that field.</param>
    /// <param name="wide">A class whose read field has another type.</param>
    /// <param name="copiedLean">A record the method copies and reads one property of.</param>
    /// <param name="copiedWide">A record like it with a property nothing reads.</param>
    /// <returns>A sum of what ran.</returns>
    public static long Run(Carried carried, int choice, Held held, Lean lean, Wide wide, CopiedLean copiedLean, CopiedWide copiedWide) {
        Transform transform = new Doubling();
        var grid = new int[2, 2];
        var bytes = Bytes;
        delegate*<int, int> pointer = &Twice;
        var total = ((long)((((transform.Apply(value: choice) + pointer(choice)) + grid[1, 1]) + bytes[7]) + Table.Values[0]));

        fixed (int* first = &grid[0, 0]) { total += *first; }
        total += ((((held.Read + lean.Read) + wide.Read) + (copiedLean with { Read = 3 }).Read) + (copiedWide with { Read = 3 }).Read);
        total += (((new StructLean().Read + new StructWide().Read) + new MadeLean(Read: 1).Read) + new MadeWide(Read: 1, Unread: 2).Read);
        switch (choice) {
            case 0: total += 1; break;
            case 1: total += 2; break;
            case 2: total += 3; break;
            default: total += "fixture".Length; break;
        }
        try {
            total += new SdfMeshGeometryBuilder(dynamic: false).Materials.Count;
        } catch (InvalidOperationException) {
            total = -1;
        }

        return (total + ((carried is null) ? 0 : 1));
    }

    private static ReadOnlySpan<byte> Bytes => [1, 2, 3, 4, 5, 6, 7, 8];

    private static int Twice(int value) => (2 * value);

    /// <summary>A class with a field <see cref="Run"/> reads and one it does not.</summary>
    public sealed class Held {
        /// <summary>The field read.</summary>
        public int Read;
        /// <summary>The field no code touches.</summary>
        public long Unread;
    }
    /// <summary>A class with the read field alone.</summary>
    public sealed class Lean {
        /// <summary>The field read.</summary>
        public int Read;
    }
    /// <summary>A class whose read field has another type.</summary>
    public sealed class Wide {
        /// <summary>The field read.</summary>
        public long Read;
    }
    /// <summary>A struct with the read field alone.</summary>
    public struct StructLean {
        /// <summary>The field read.</summary>
        public int Read;
    }
    /// <summary>A struct with a field nothing reads.</summary>
    public struct StructWide {
        /// <summary>The field read.</summary>
        public int Read;
        /// <summary>The field no code touches.</summary>
        public long Unread;
    }
    /// <summary>A record <see cref="Run"/> copies.</summary>
    /// <param name="Read">The property read.</param>
    public sealed record CopiedLean(int Read);
    /// <summary>A record like <see cref="CopiedLean"/> with a property nothing reads.</summary>
    /// <param name="Read">The property read.</param>
    /// <param name="Unread">The property no code touches.</param>
    public sealed record CopiedWide(int Read, long Unread);
    /// <summary>A record <see cref="Run"/> makes.</summary>
    /// <param name="Read">The property read.</param>
    public sealed record MadeLean(int Read);
    /// <summary>A record like <see cref="MadeLean"/> with a property nothing reads.</summary>
    /// <param name="Read">The property read.</param>
    /// <param name="Unread">The property no code touches.</param>
    public sealed record MadeWide(int Read, long Unread);
    /// <summary>A value <see cref="Run"/> carries and never calls into.</summary>
    public sealed class Carried {
        /// <summary>Gets a value no walk from <see cref="Run"/> reads.</summary>
        public int Value => Environment.ProcessorCount;
    }
    /// <summary>A transform called through its abstract member.</summary>
    public abstract class Transform {
        /// <summary>Transforms a value.</summary>
        /// <param name="value">The value.</param>
        /// <returns>The transformed value.</returns>
        public abstract int Apply(int value);
    }
    /// <summary>The transform that doubles.</summary>
    public sealed class Doubling : Transform {
        /// <inheritdoc/>
        public override int Apply(int value) => (2 * value);
    }
    /// <summary>A transform no walk from <see cref="Run"/> makes, so the abstract call never runs it.</summary>
    public sealed class Halving : Transform {
        /// <inheritdoc/>
        public override int Apply(int value) => (value / 2);
    }
    /// <summary>A table its static constructor fills.</summary>
    public static class Table {
        /// <summary>The table's values.</summary>
        public static readonly int[] Values = [Environment.ProcessorCount];
    }
}
