using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Puck.Shaders;
using Xunit;
using static Puck.SdfVm.Tests.SdfWorldTablesUploadLawTests;

namespace Puck.SdfVm.Tests;

[Collection(ProcessWorkCollection.Name)]
public sealed class SdfSelectionFeedbackLawTests {
    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "ObserveSelectionMarks")]
    private static extern void Observe(SdfWorldTables tables, object source, string part, SdfSelectionBatch batch,
        ReadOnlySpan<uint> marks, ReadOnlySpan<uint> levels);
    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "DropSelectionMarks")]
    private static extern void Drop(SdfWorldTables tables, SdfSelectionBatch batch);
    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "get_SelectionSerial")]
    private static extern long Serial(SdfWorldTables tables);
    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "SelectionUseOf")]
    private static extern SdfSelectionUse Use(SdfWorldTables tables, SdfMesh mesh, out long serial);
    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "Advance")]
    private static extern void Withdraw(RenderGraphGeneration generation);

    // Read the same generation pair as the kernel, from the model device's uploaded words.
    internal static void ObserveUnused(Rig rig) => BlankWindow(rig.Engine, Marks(rig), SdfSelectionConsumer.Opaque);

    private static uint[] Marks(Rig rig) {
        var records = MemoryMarshal.Cast<byte, uint>(rig.Gpu.DeviceLocalOf("mesh-draws").AsSpan());
        var entries = MemoryMarshal.Cast<byte, uint>(rig.Gpu.DeviceLocalOf("mesh-entries").AsSpan());
        var marks = new uint[3 * rig.Engine.MeshDrawCount];
        for (var row = 0; row < rig.Engine.MeshDrawCount; row++) {
            var record = records[(row * SdfMeshRecord.DrawWords)..];
            var entry = SdfMeshRegion.EntryOf(record);
            if (entry < 0) { continue; }
            marks[3 * row] = record[SdfMeshRecord.GenerationWord];
            marks[3 * row + 1] = entries[entry * SdfMeshRecord.EntryWords + SdfMeshRecord.EntryGenerationWord];
        }
        return marks;
    }
    private static void Advance(SdfWorldTables tables, int uploads = SdfWorldTables.SelectionMarkFrames) {
        for (var i = 0; i < uploads; i++) { tables.SubmitUpload(); }
    }
    private static void BlankWindow(SdfWorldTables tables, uint[] marks, SdfSelectionConsumer consumer, bool farOverlay = false) {
        for (var elapsed = 0; elapsed <= SdfWorldTables.SelectionWindowUploads; elapsed += SdfWorldTables.SelectionMarkFrames) {
            if (elapsed != 0) { Advance(tables); }
            Observe(tables, tables, "view", new(tables, consumer, tables.MeshDrawCount, farOverlay), marks, []);
        }
    }

    [Fact]
    public void AFixedDrawAloneMaySkipThePoseCarryAndClipReads() {
        using var rig = new Rig(1);
        var fixedDraw = HostDraw("fixed", 1);
        var carried = HostDraw("carried", 2) with { CarryTranslation = Vector3.UnitX };
        var clipped = HostDraw("clipped", 3) with { ClipPlane = Vector4.UnitY };
        var slotted = HostDraw("slotted", 4) with { FrameSlot = 0 };
        var scaled = HostDraw("scaled", 5) with { CarryScale = 2f };
        var rotated = HostDraw("rotated", 6) with { CarryRotation = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, 0.5f) };

        LandRootCut(rig, Frame(rig.LiveProgram, 0, Transforms(1)) with { MeshDraws = [fixedDraw, carried, clipped, slotted, scaled, rotated] });
        var records = MemoryMarshal.Cast<byte, uint>(rig.Gpu.DeviceLocalOf("mesh-draws").AsSpan());

        for (var row = 0; row < 6; row++) {
            var flags = records[(row * SdfMeshRecord.DrawWords) + SdfMeshRecord.SelectionFlagsWord];

            Assert.Equal(row == 0, (flags & SdfMeshRecord.AffineOnlyFlag) != 0);
        }
    }

    [Fact]
    public void AShadowAudienceSwitchChangesOnlyTheOwnCasters() {
        using var rig = new Rig(1);
        var neutral = HostDraw("neutral", 1);
        var own = HostDraw("local", 2) with { Audience = SdfMeshAudience.Own };
        var other = HostDraw("visitor", 3) with { Audience = SdfMeshAudience.DrawTagOf(1) };
        var noncaster = HostDraw("display", 4) with { Audience = SdfMeshAudience.Own, CastsNoShadow = true };

        LandRootCut(rig, Frame(rig.LiveProgram, 0, Transforms(1)) with { MeshDraws = [neutral, own, other, noncaster] });
        var records = MemoryMarshal.Cast<byte, uint>(rig.Gpu.DeviceLocalOf("mesh-draws").AsSpan());

        for (var row = 0; row < 4; row++) {
            Assert.Equal(row == 1, SdfMeshRegion.CastsForOwnOnly(records.Slice(row * SdfMeshRecord.DrawWords, SdfMeshRecord.DrawWords)));
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AProductAndItsWorldSelectDisjointRowsAndOnlyProveDisuseOfTheirOwn(bool overlay) {
        using var rig = new Rig(1);
        var live = HostDraw("world", 1);
        var product = HostDraw("settled", 2) with { FarOverlay = true };
        Assert.False(product.IsStatic);
        Assert.Equal(SdfMeshDrawDifference.Content, product.StagedDifference(product with { FarOverlay = false }));
        LandRootCut(rig, Frame(rig.LiveProgram, 0, Transforms(1)) with { MeshDraws = [live, product] });
        var records = MemoryMarshal.Cast<byte, uint>(rig.Gpu.DeviceLocalOf("mesh-draws").AsSpan());
        var flags = records[SdfMeshRecord.DrawWords + SdfMeshRecord.SelectionFlagsWord];
        var isolation = SdfMeshRecord.DynamicFlag | SdfMeshRecord.FarOverlayFlag | SdfMeshRecord.NoShadowFlag;
        Assert.Equal(isolation, flags & isolation);
        Assert.Equal(0u, records[SdfMeshRecord.SelectionFlagsWord] & SdfMeshRecord.FarOverlayFlag);
        BlankWindow(rig.Engine, Marks(rig), SdfSelectionConsumer.Opaque, overlay);
        Assert.Equal(SdfSelectionUse.Unused, Use(rig.Engine, overlay ? product.Mesh : live.Mesh, out _));
        Assert.Equal(SdfSelectionUse.Unknown, Use(rig.Engine, overlay ? live.Mesh : product.Mesh, out _));
    }

    [Fact]
    public void UnusedNeedsAWitnessFromTheRightViewForAFullWindowAndAnyPhaseProtectsAllCopies() {
        using var rig = new Rig(1);
        var tables = rig.Engine;
        var opaque = HostDraw("opaque", 1);
        var other = opaque with { Identity = "other" };
        var glass = HostDraw("glass", 2) with { Glass = true };
        LandRootCut(rig, Frame(rig.LiveProgram, 0, Transforms(1)) with { MeshDraws = [opaque, other, glass] });
        var marks = Marks(rig);
        BlankWindow(tables, marks, SdfSelectionConsumer.Shadow);
        Assert.Equal(SdfSelectionUse.Unknown, Use(tables, opaque.Mesh, out _));
        Observe(tables, tables, "view", new(tables, SdfSelectionConsumer.Opaque, 3), marks, []);
        Assert.Equal(SdfSelectionUse.Unknown, Use(tables, opaque.Mesh, out _));
        BlankWindow(tables, marks, SdfSelectionConsumer.Opaque);
        Assert.Equal(SdfSelectionUse.Unused, Use(tables, opaque.Mesh, out var serial));
        Assert.Equal(SdfSelectionUse.Unknown, Use(tables, glass.Mesh, out _));
        Assert.Equal(SdfSelectionUse.Unused, Use(tables, opaque.Mesh, out var same));
        Assert.Equal(serial, same);
        var pieces = opaque.Mesh with { Chunks = [opaque.Mesh, glass.Mesh] };
        Assert.Equal(SdfSelectionUse.Unknown, Use(tables, pieces, out _));
        marks[5] = 1u << SdfKernelInterfaces.MeshShadowCulledEntryPhase;
        Observe(tables, tables, "shadow", new(tables, SdfSelectionConsumer.Shadow, 3), marks, []);
        Assert.Equal(SdfSelectionUse.Used, Use(tables, opaque.Mesh, out var newer));
        Assert.True(newer > serial);
        Assert.Equal(SdfSelectionUse.Used, Use(tables, pieces, out _));
        marks[5] = 0;
        marks[8] = 1;
        Observe(tables, tables, "glass", new(tables, SdfSelectionConsumer.Glass, 3), marks, []);
        Assert.Equal(SdfSelectionUse.Used, Use(tables, glass.Mesh, out _));
        Assert.DoesNotContain("drawn.", tables.DescribeSelection());
    }

    [Theory]
    [InlineData("discard")]
    [InlineData("abandon")]
    [InlineData("generation")]
    [InlineData("release")]
    public void AGapInSlotProofBreaksTheWindowAndOldInflightMarksCannotRestoreIt(string how) {
        using var rig = new Rig(1);
        var tables = rig.Engine;
        var draw = HostDraw("surface", 0);
        LandRootCut(rig, Frame(rig.LiveProgram, 0, Transforms(1)) with { MeshDraws = [draw] });
        var marks = Marks(rig);
        BlankWindow(tables, marks, SdfSelectionConsumer.Opaque);
        Assert.Equal(SdfSelectionUse.Unused, Use(tables, draw.Mesh, out _));
        var before = Serial(tables);
        var generation = new RenderGraphGeneration();
        void Discard(SdfSelectionBatch batch) => Drop(tables, batch);
        var slots = new RenderGraphSlotResults<SdfSelectionBatch>(2, generation,
            complete: batch => Observe(tables, tables, "view", batch, marks, []), discard: Discard);
        slots.Record(0, new(tables, SdfSelectionConsumer.Opaque, 1));
        if (how != "discard") { slots.Submitted(0); }
        if (how == "generation") { Withdraw(generation); }
        var other = new SdfSelectionBatch(tables, SdfSelectionConsumer.Opaque, 1);
        if (how == "abandon") { slots.Abandoned(0); }
        else if (how == "release") { slots.Release(Discard); }
        else { slots.Completed(0); }
        Assert.True(Serial(tables) > before);
        Assert.Equal(SdfSelectionUse.Unknown, Use(tables, draw.Mesh, out _));
        marks[2] = 1;
        Observe(tables, tables, "view", other, marks, []);
        Assert.Equal(SdfSelectionUse.Unknown, Use(tables, draw.Mesh, out _));
        marks[2] = 0;
        Observe(tables, tables, "view", new(tables, SdfSelectionConsumer.Opaque, 1), marks, []);
        Assert.Equal(SdfSelectionUse.Unknown, Use(tables, draw.Mesh, out _));
        Assert.Contains("marks-dropped=1", tables.DescribeSelection());
    }

    [Fact]
    public void EntryRecordAndTableChangesEachInvalidateTheOldSurface() {
        using var rig = new Rig(1);
        var tables = rig.Engine;
        var (rows, writer) = SdfMeshRows.Create();
        try {
            var look = writer.AllocateEntries(1);
            var placement = writer.Allocate(1);
            var first = HostDraw("copy", 0) with { Entry = 0 };
            writer.SetEntry(look, 0, first.OwnLook);
            writer.Set(placement, 0, first, new(Host: 0));
            writer.Publish();
            var frame = Frame(rig.LiveProgram, 0, Transforms(1)) with { MeshRows = rows };
            LandRootCut(rig, frame);
            var marks = Marks(rig);
            var batch = new SdfSelectionBatch(tables, SdfSelectionConsumer.Opaque, 1);
            var epoch = tables.MeshRowEpoch;
            marks[2] = 2;
            Observe(tables, tables, "view", batch, marks, []);
            Assert.Equal(SdfSelectionUse.Used, Use(tables, first.Mesh, out _));
            var serial = Serial(tables);
            var next = HostDraw("next", 0);
            writer.SetEntry(look, 0, next.OwnLook);
            writer.Publish();
            LandRootCut(rig, frame);
            Assert.Equal(epoch, tables.MeshRowEpoch);
            Assert.True(Serial(tables) > serial);
            var afterLook = Marks(rig);
            Assert.Equal(marks[0], afterLook[0]);
            Assert.NotEqual(marks[1], afterLook[1]);
            Observe(tables, tables, "view", batch, marks, []);
            Assert.Equal(SdfSelectionUse.Unknown, Use(tables, next.Mesh, out _));
            afterLook[2] = 1;
            batch = new(tables, SdfSelectionConsumer.Opaque, 1);
            Observe(tables, tables, "view", batch, afterLook, []);
            Assert.Equal(SdfSelectionUse.Used, Use(tables, next.Mesh, out _));
            serial = Serial(tables);
            writer.Set(placement, 0, first with { ClipPlane = Vector4.UnitX }, new(Host: 0));
            writer.Publish();
            RenderRootCut(rig, frame);
            Assert.True(Serial(tables) > serial);
            var afterClip = Marks(rig);
            Assert.NotEqual(afterLook[0], afterClip[0]);
            Assert.Equal(afterLook[1], afterClip[1]);
            Observe(tables, tables, "view", batch, afterLook, []);
            Assert.Equal(SdfSelectionUse.Unknown, Use(tables, next.Mesh, out _));
            batch = new(tables, SdfSelectionConsumer.Opaque, 1);
            var extra = writer.Allocate(1);
            writer.Set(extra, 0, first, new(Host: 1));
            writer.Publish();
            RenderRootCut(rig, frame);
            Assert.NotEqual(epoch, tables.MeshRowEpoch);
            afterClip[2] = 1;
            Observe(tables, tables, "view", batch, afterClip, []);
            Assert.Equal(SdfSelectionUse.Unknown, Use(tables, next.Mesh, out _));
            Assert.Contains("marks-stale=3", tables.DescribeSelection());
        } finally {
            writer.StartOver();
        }
    }

    [Fact]
    public void SilenceCannotMakeASelectionUnusedAndADiagnosticSurveyKeepsBothPhases() {
        using var rig = new Rig(1);
        var tables = rig.Engine;
        var draw = HostDraw("surface", 0);
        LandRootCut(rig, Frame(rig.LiveProgram, 0, Transforms(1)) with { MeshDraws = [draw] });
        var marks = Marks(rig);
        BlankWindow(tables, marks, SdfSelectionConsumer.Opaque);
        Assert.Equal(SdfSelectionUse.Unused, Use(tables, draw.Mesh, out _));
        var serial = Serial(tables);
        Advance(tables, 3 * SdfWorldTables.SelectionMarkFrames);
        Assert.True(Serial(tables) > serial);
        Assert.Equal(SdfSelectionUse.Unknown, Use(tables, draw.Mesh, out _));
        _ = tables.DescribeSelection();
        marks[2] = 3;
        Observe(tables, tables, "view", new(tables, SdfSelectionConsumer.Opaque, 1), [.. marks, 2u, 7u, 4u], [2u]);
        var line = tables.DescribeSelection();
        Assert.Contains("drawn.view.phase0=1", line);
        Assert.Contains("drawn.view.phase1=1", line);
        Assert.Contains("drawn.view.triangles=2tri", line);
        Assert.Contains("drawn.view.pixels=7", line);
        Assert.Contains("drawn.view.subpixel-hits=4", line);
        Assert.Equal(SdfSelectionUse.Used, Use(tables, draw.Mesh, out _));
        Advance(tables, SdfWorldTables.SelectionWindowUploads + 1);
        Assert.Equal(SdfSelectionUse.Unknown, Use(tables, draw.Mesh, out _));
    }
}
