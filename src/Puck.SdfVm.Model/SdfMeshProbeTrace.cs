namespace Puck.SdfVm;

/// <summary>The CPU and compute trace's shared hit words and uploaded scene layout.</summary>
public static class SdfMeshProbeTrace {
    /// <summary>One closest-hit ray per angular texel.</summary>
    public const int HitCount = SdfMeshIrradianceProbe.DepthSize * SdfMeshIrradianceProbe.DepthSize;
    /// <summary>FP32 signed distance, then material and packed normal, per ray.</summary>
    public const int HitWords = 2 * HitCount;
    /// <summary>The trace answer carries the hit row, classified octahedral depth, and a float4 clearance trial.</summary>
    public const int PlacementWords = HitWords + SdfMeshIrradianceProbe.DepthWords + 4;
    /// <summary>The reserved material for a hit outside the packed material range.</summary>
    public const int UnknownMaterial = ushort.MaxValue;
    /// <summary>Low bits of a node link holding its leaf count; zero names two children.</summary>
    public const int NodeCountBits = 3;
    /// <summary>A top-level node's low and high bounds as floats, then its packed link.</summary>
    public const int NodeWords = 7;
    /// <summary>A geometry node's low and high bounds as six 16-bit steps of its braid's frame, two to a word (low x and
    /// y, low z and high x, high y and z, each first value in the low half), then its packed link.</summary>
    public const int PackedNodeWords = 4;
    /// <summary>The steps a packed bound counts across its braid's frame: a bound decodes to the frame's low corner plus
    /// its step count times the frame's step, per axis.</summary>
    public const int PackedSteps = ushort.MaxValue;
    /// <summary>A braid's frame: its low corner, then its step per axis, as floats.</summary>
    public const int FrameWords = 6;
    /// <summary>One instance address, one geometry subtree address and the subtree's frame address per top-level
    /// leaf.</summary>
    public const int EntryWords = 3;
    /// <summary>Inverse matrix, normal matrix, then geometry and material addresses.</summary>
    public const int InstanceWords = 32;
    /// <summary>First word of the instance's winding-aware normal matrix.</summary>
    public const int NormalWord = 16;
    /// <summary>First word of the instance's mesh index, vertex section (<see cref="SdfMeshVertexGrid"/>), material and
    /// base fields.</summary>
    public const int GeometryWord = 25;
    /// <summary>Whether the instance's transform is exactly identity.</summary>
    public const int IdentityWord = 29;
    /// <summary>The scene instance ordinal, for hit identity diagnostics.</summary>
    public const int InstanceIndexWord = 30;
    /// <summary>Whether the instance's mesh encloses a solid with its outward faces wound as the bake winds them
    /// (<c>SdfMeshDraw.EnclosesSolid</c>): a ray toward a point light is blocked only where it leaves such a solid, so the
    /// solid that holds a light (its fixture) never hides it; any other instance blocks wherever a ray meets it.</summary>
    public const int SolidWord = 31;
    /// <summary>The words an uploaded scene's prefix starts with, its root words, written last as one: the top root's
    /// address, then <see cref="InstanceBaseWord"/>. A probe kernel reads them at the address its pipeline pushes
    /// (the scene's root word base), since every residency's scene shares one buffer.</summary>
    public const int RootWords = 2;
    /// <summary>The root word, past the root word base, holding the first instance record's address, from which a ray
    /// query reaches a hit instance's record by its index.</summary>
    public const int InstanceBaseWord = 1;
    /// <summary>Traversal stack capacity shared with the CPU walk.</summary>
    public const int StackDepth = 64;
    /// <summary>The most node visits in one ray, across both hierarchy levels; corrupt links cannot cycle forever.</summary>
    public const int MaxWalkSteps = 65536;
    /// <summary>Threads per trace group; the two per-thread stacks occupy 16 KiB.</summary>
    public const int GroupSize = 32;
}
