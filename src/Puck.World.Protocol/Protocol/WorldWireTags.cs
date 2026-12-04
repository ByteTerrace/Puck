namespace Puck.World.Protocol;

/// <summary>The byte&lt;-&gt;enum mapping for the enums only the submission wire's hand codecs carry:
/// <see cref="WorldRebuildKind"/> and <see cref="SnapPoseMode"/>. The grant vocabulary's tables (capability, principal,
/// grantee, subject and section) live beside their types in <see cref="WorldGrantWire"/>. No codec derives a byte from an
/// enum's declaration ordinal by a cast that would reorder on a member insertion, and a byte this type does not name is
/// refused like any other undeclared value.</summary>
public static class WorldWireTags {
    /// <summary>Maps a wire byte back to its <see cref="WorldRebuildKind"/>.</summary>
    /// <param name="wire">The wire byte.</param>
    /// <param name="value">The rebuild kind, on success.</param>
    /// <returns><see langword="true"/> when <paramref name="wire"/> names a rebuild kind.</returns>
    public static bool TryFromWire(byte wire, out WorldRebuildKind value) {
        switch (wire) {
            case 0: value = WorldRebuildKind.Reset; return true;
            case 1: value = WorldRebuildKind.Load; return true;
            case 2: value = WorldRebuildKind.Reload; return true;
            default: value = default; return false;
        }
    }
    /// <summary>Maps a wire byte back to its <see cref="SnapPoseMode"/>.</summary>
    /// <param name="wire">The wire byte.</param>
    /// <param name="value">The snap mode, on success.</param>
    /// <returns><see langword="true"/> when <paramref name="wire"/> names a snap mode.</returns>
    public static bool TryFromWire(byte wire, out SnapPoseMode value) {
        switch (wire) {
            case 0: value = SnapPoseMode.Pose; return true;
            case 1: value = SnapPoseMode.AuthoredSize; return true;
            default: value = default; return false;
        }
    }
    /// <summary>Maps a <see cref="WorldRebuildKind"/> to its wire byte.</summary>
    /// <param name="value">The rebuild kind.</param>
    /// <param name="wire">The wire byte, on success.</param>
    /// <returns><see langword="true"/> when <paramref name="value"/> has a wire value.</returns>
    public static bool TryToWire(WorldRebuildKind value, out byte wire) {
        switch (value) {
            case WorldRebuildKind.Reset: wire = 0; return true;
            case WorldRebuildKind.Load: wire = 1; return true;
            case WorldRebuildKind.Reload: wire = 2; return true;
            default: wire = default; return false;
        }
    }
    /// <summary>Maps a <see cref="SnapPoseMode"/> to its wire byte.</summary>
    /// <param name="value">The snap mode.</param>
    /// <param name="wire">The wire byte, on success.</param>
    /// <returns><see langword="true"/> when <paramref name="value"/> has a wire value.</returns>
    public static bool TryToWire(SnapPoseMode value, out byte wire) {
        switch (value) {
            case SnapPoseMode.Pose: wire = 0; return true;
            case SnapPoseMode.AuthoredSize: wire = 1; return true;
            default: wire = default; return false;
        }
    }
}
