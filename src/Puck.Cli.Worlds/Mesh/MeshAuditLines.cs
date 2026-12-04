using System.Globalization;
using System.Text.RegularExpressions;

using Puck.Maths;
using Puck.SdfVm;

namespace Puck.Cli.Mesh;

/// <summary>The lines of <c>puck mesh audit</c>'s report that a tool reads back (the sweep's per-exhibit audit): a
/// group's heading and its topology line. Each is written and read here, so the text a reader matches is the text the
/// audit prints; a change to either line changes both sides at once.</summary>
public static partial class MeshAuditLines {
    /// <summary>A group's topology and coverage counts, as its topology line carries them.</summary>
    /// <param name="Folds">The folded edges.</param>
    /// <param name="Flipped">The flipped triangles.</param>
    /// <param name="Slivers">The sliver triangles.</param>
    /// <param name="OpenEdges">The open edges.</param>
    /// <param name="NonManifoldEdges">The non-manifold edges.</param>
    /// <param name="Crossings">The field's surface crossings sampled.</param>
    /// <param name="Uncovered">The crossings no triangle covers.</param>
    /// <param name="Closed">The crossings covered only by the bake's discarded air surfaces.</param>
    public readonly record struct Topology(int Folds, int Flipped, int Slivers, int OpenEdges, int NonManifoldEdges, int Crossings, int Uncovered, int Closed);

    /// <summary>Returns a group's label: the scene's label, the prototype it is an instance of where the scene names
    /// one, its keys as the bake's log lines and <c>world.residency groups</c> print them
    /// (<see cref="SdfMeshBakeGroup.Keys"/>), its tier, and whether it was audited posed.</summary>
    /// <param name="scene">The scene's label for the group.</param>
    /// <param name="prototype">The prototype, or <see langword="null"/>.</param>
    /// <param name="group">The sealed group.</param>
    /// <param name="posed">Whether the audit posed the group.</param>
    /// <returns>The label.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="group"/> is <see langword="null"/>.</exception>
    public static string Label(string scene, string? prototype, SdfMeshBakeGroup group, bool posed) {
        ArgumentNullException.ThrowIfNull(argument: group);

        return string.Create(provider: CultureInfo.InvariantCulture, handler: $"{scene}{((prototype is null) ? string.Empty : $" prototype={prototype}")} {group.Keys} tier={group.Tier}{(posed ? " posed" : string.Empty)}");
    }

    /// <summary>Returns a measured group's heading line, without its line end.</summary>
    /// <param name="ordinal">The group's ordinal in the audit.</param>
    /// <param name="label">The group's label (<see cref="Label"/>).</param>
    /// <param name="report">The group's report.</param>
    /// <param name="cell">The mesh's cell, in millimetres, as text.</param>
    /// <param name="boxCentre">The mesh's box centre in world space, as text, or <see langword="null"/>.</param>
    /// <returns>The line.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="report"/> is <see langword="null"/>.</exception>
    public static string Heading(int ordinal, string label, SdfMeshAuditReport report, string cell, string? boxCentre) {
        ArgumentNullException.ThrowIfNull(argument: report);

        return string.Create(provider: CultureInfo.InvariantCulture, handler: $"group {ordinal} {label}: {report.Triangles} triangles, {report.Vertices} vertices, cell {cell} mm, score {report.Score:0.0}{((boxCentre is null) ? string.Empty : $", box centre {boxCentre}")}");
    }

    /// <summary>Reads a measured group's heading line.</summary>
    /// <param name="line">The line.</param>
    /// <param name="prototype">The prototype the group is an instance of.</param>
    /// <param name="score">The group's score.</param>
    /// <returns>Whether the line is the heading of a measured group that names a prototype.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="line"/> is <see langword="null"/>.</exception>
    public static bool TryReadHeading(string line, out string prototype, out double score) {
        ArgumentNullException.ThrowIfNull(argument: line);

        if (HeadingPattern().Match(input: line) is { Success: true } match) {
            prototype = match.Groups["prototype"].Value;
            score = double.Parse(provider: CultureInfo.InvariantCulture, s: match.Groups["score"].Value);
            return true;
        }

        prototype = string.Empty;
        score = 0d;
        return false;
    }

    /// <summary>Returns a measured group's topology line, without its line end.</summary>
    /// <param name="report">The group's report.</param>
    /// <returns>The line.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="report"/> is <see langword="null"/>.</exception>
    public static string TopologyLine(SdfMeshAuditReport report) {
        ArgumentNullException.ThrowIfNull(argument: report);

        return string.Create(provider: CultureInfo.InvariantCulture, handler: $"  topology: {report.Folds} folds ({report.CreaseFolds} on the field's creases), {report.Flipped} flipped, {report.Slivers} slivers, {report.OpenEdges} open edges, {report.NonManifoldEdges} non-manifold edges; surface: {report.Crossings} crossings, {report.MissingCrossings} uncovered, {report.ClosedCrossings} closed");
    }

    /// <summary>Returns a mesh's levels line, without its line end: the triangles each level draws, its pieces' summed, and
    /// each coarser level's recorded error (<see cref="SdfMeshLevel.Error"/>, the largest any piece records), level zero
    /// first, then the extent of the mesh's box, which a raster pass's level choice measures depth to, the bytes the mesh
    /// takes in the mesh region (<see cref="SdfMeshRegion.PlacedBytesOf"/>) and, for a mesh drawn in clusters
    /// (<see cref="SdfMesh.Clusters"/>), how many and through which level. A piece with fewer levels draws its coarsest at
    /// every level past it, as a raster pass's selection clamps.</summary>
    /// <param name="mesh">The mesh, whole or chunked.</param>
    /// <returns>The line.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="mesh"/> is <see langword="null"/>.</exception>
    public static string LevelsLine(SdfMesh mesh) {
        ArgumentNullException.ThrowIfNull(argument: mesh);

        var deepest = 0;

        for (var piece = 0; (piece < mesh.PieceCount); piece++) { deepest = Math.Max(val1: deepest, val2: mesh.Piece(index: piece).Levels.Count); }

        var line = new System.Text.StringBuilder(value: "  levels:");

        for (var level = 0; (level <= deepest); level++) {
            var triangles = 0L;
            var error = 0f;

            for (var piece = 0; (piece < mesh.PieceCount); piece++) {
                var drawn = mesh.Piece(index: piece);
                var at = Math.Min(val1: level, val2: drawn.Levels.Count);

                triangles += drawn.LevelOf(level: level).TriangleCount;
                if (at > 0) { error = MathF.Max(x: error, y: drawn.Levels[(at - 1)].Error); }
            }
            line.Append(provider: CultureInfo.InvariantCulture, handler: $" L{level} {triangles}{((level == 0) ? string.Empty : $" ({(error * 1000f):0.0} mm)")}");
        }
        var extent = (mesh.PositionHigh - mesh.PositionLow);

        line.Append(provider: CultureInfo.InvariantCulture, handler: $"; extent {new VectorText(decimals: 3, parenthesised: false, separator: "x", value: extent)} m; region {SdfMeshRegion.PlacedBytesOf(mesh: mesh)} B");

        var clusters = 0;
        var clustered = 0;

        for (var piece = 0; (piece < mesh.PieceCount); piece++) {
            if (mesh.Piece(index: piece).Clusters is not { } own) { continue; }
            clusters += own.Count;
            clustered = Math.Max(val1: clustered, val2: own.Levels);
        }
        if (clusters > 0) { line.Append(provider: CultureInfo.InvariantCulture, handler: $"; {clusters} clusters drawn apart through L{(clustered - 1)}"); }
        return line.ToString();
    }

    /// <summary>Returns the classes of a measured group's defects, each with the cells' refinement flags its items lie in.</summary>
    /// <param name="tallies">The report's defect tallies (<see cref="SdfMeshAuditReport.Defects"/>).</param>
    /// <returns>The classes with items, as text; <see langword="null"/> when no class has an item.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="tallies"/> is <see langword="null"/>.</exception>
    public static string? DefectText(IReadOnlyList<SdfMeshDefectTally> tallies) {
        ArgumentNullException.ThrowIfNull(argument: tallies);

        var parts = tallies
            .Where(predicate: static tally => (tally.Count > 0))
            .Select(selector: static tally => {
                var flags = new[] { ("not-scanned", tally.NotScanned), ("scanned-nothing-flagged", tally.LatticeUnrefined), ("unflagged", tally.Unflagged), ("ring", tally.Ring), ("measured", tally.Measured), ("no-map", tally.Unknown), ("thin", tally.Thin) }
                    .Where(predicate: static flag => (flag.Item2 > 0))
                    .Select(selector: static flag => $"{flag.Item1} {flag.Item2}");

                return string.Create(provider: CultureInfo.InvariantCulture, handler: $"{ClassName(defect: tally.Class)} {tally.Count} [{string.Join(separator: ", ", values: flags)}]");
            })
            .ToArray();

        return ((parts.Length == 0) ? null : string.Join(separator: "; ", values: parts));
    }

    /// <summary>Returns a class's name as the report prints it.</summary>
    /// <param name="defect">The class.</param>
    /// <returns>The name.</returns>
    public static string ClassName(SdfMeshDefectClass defect) => defect switch {
        SdfMeshDefectClass.OffSurfaceVertex => "off-surface-vertex",
        SdfMeshDefectClass.CreaseSliver => "crease-sliver",
        SdfMeshDefectClass.NarrowFace => "narrow-face",
        SdfMeshDefectClass.ShortTip => "short-tip",
        _ => "other",
    };

    /// <summary>Reads a measured group's topology line.</summary>
    /// <param name="line">The line.</param>
    /// <param name="topology">The counts it carries.</param>
    /// <returns>Whether the line is a topology line.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="line"/> is <see langword="null"/>.</exception>
    public static bool TryReadTopology(string line, out Topology topology) {
        ArgumentNullException.ThrowIfNull(argument: line);

        if (TopologyPattern().Match(input: line) is { Success: true } match) {
            topology = new Topology(
                Crossings: Count(match: match, name: "crossings"),
                Closed: Count(match: match, name: "closed"),
                Flipped: Count(match: match, name: "flipped"),
                Folds: Count(match: match, name: "folds"),
                NonManifoldEdges: Count(match: match, name: "nonmanifold"),
                OpenEdges: Count(match: match, name: "open"),
                Slivers: Count(match: match, name: "slivers"),
                Uncovered: Count(match: match, name: "uncovered")
            );
            return true;
        }

        topology = default;
        return false;
    }

    private static int Count(Match match, string name) => int.Parse(provider: CultureInfo.InvariantCulture, s: match.Groups[name].Value);

    [GeneratedRegex(pattern: @"^group \d+ .*\bprototype=(?<prototype>\S+) .*: \d+ triangles, .*\bscore (?<score>\d+(?:\.\d+)?)", options: RegexOptions.CultureInvariant)]
    private static partial Regex HeadingPattern();
    [GeneratedRegex(pattern: @"^  topology: (?<folds>\d+) folds(?: \(\d+ on the field's creases\))?, (?<flipped>\d+) flipped, (?<slivers>\d+) slivers, (?<open>\d+) open edges, (?<nonmanifold>\d+) non-manifold edges; surface: (?<crossings>\d+) crossings, (?<uncovered>\d+) uncovered, (?<closed>\d+) closed", options: RegexOptions.CultureInvariant)]
    private static partial Regex TopologyPattern();
}
