using Puck.Abstractions;
using Puck.Assets;
using Puck.Cli.Assemble;
using Puck.World;
using Puck.World.Transpiler.Composition;

namespace Puck.Cli.Automation;

/// <summary>What a build of one composed world ships from its authored worlds directory: the packages the
/// composition read, and the sources among the files it read that emit a document.</summary>
/// <remarks>The invariant: a package ships if and only if the composition read a file in it, where the owner of a file
/// is the package its nearest manifest names (<see cref="WorldPackageManifest.TryFindRoot"/>). The reads are the facts
/// the compile door recorded while the composition resolved every import, basis, neighbour, library and asset
/// (<see cref="ComposedWorlds.Composition.Reads"/>), so a package no read reaches is never compiled, copied or
/// parsed beyond the name index of a directory a read resolved a name in. A package ships whole: a document names files
/// (cartridge folders a machine mounts, fonts, tunes) that nothing in the compile reads, and the package folder is the
/// unit that carries them.</remarks>
/// <param name="Packages">The full path of each package folder the composition read a file in, in ordinal order.</param>
/// <param name="Sources">The full path of each world source or document the composition read that emits a document, in
/// ordinal order; a module library, which a compiled document carries, is not among them.</param>
/// <param name="Files">The full path of each file the composition read that lies in no package and is no world source:
/// shipped one by one, since no package carries it.</param>
public sealed record WorldShipment(IReadOnlyList<string> Packages, IReadOnlyList<string> Sources, IReadOnlyList<string> Files) {
    /// <summary>Gets the paths a tree layout copies as they stand (<see cref="WorldAssembly.LayTree"/>'s copy): the
    /// package folders and the loose files.</summary>
    public IReadOnlyList<string> Copy => [.. Packages, .. Files];

    /// <summary>Lays the shipment out in the authored layout: compiles the world sources among the files the composition
    /// read into documents, and copies the packages and loose files as they stand, each at its place relative to
    /// <paramref name="tree"/> (<see cref="WorldAssembly.LayTree"/>). Every assembled World folder ships the packages its
    /// entries read this way.</summary>
    /// <param name="tree">The authored worlds directory the shipment was planned against (<see cref="Of"/>).</param>
    /// <param name="destination">The folder that receives the layout: the shipped <c>worlds/</c> directory.</param>
    /// <param name="verb">The verb narrating the build.</param>
    /// <exception cref="InvalidOperationException">The compile refused; its errors are on standard error.</exception>
    public void Lay(string tree, string destination, string verb) {
        Console.WriteLine(value: $"{verb}: the entry reads {Packages.Count} package(s) of {CliPaths.ToDisplay(fullPath: tree)} ({string.Join(separator: ", ", values: Packages.Select(selector: static root => Path.GetFileName(path: root)))}) and {Files.Count} loose file(s); compiling {Sources.Count} source(s) into {CliPaths.ToDisplay(fullPath: destination)}.");
        if (WorldAssembly.LayTree(copy: Copy, destination: destination, paths: Sources, tree: tree) != 0) {
            throw new InvalidOperationException(message: "compiling the packages the entry reads failed; its errors are above.");
        }
    }

    /// <summary>Plans the shipment of a composition.</summary>
    /// <param name="composed">The composition (<see cref="ComposedWorlds.Compose"/>).</param>
    /// <param name="tree">The authored worlds directory the build mirrors: the parent of the packages.</param>
    /// <returns>The shipment.</returns>
    /// <exception cref="InvalidDataException">The composition read a file outside <paramref name="tree"/> that a build
    /// would have to ship, which has no place in the mirrored layout.</exception>
    public static WorldShipment Of(ComposedWorlds.Composition composed, string tree) {
        ArgumentNullException.ThrowIfNull(argument: composed);
        ArgumentException.ThrowIfNullOrWhiteSpace(argument: tree);

        var read = composed.Reads
            .Where(predicate: static input => (input.Kind == CompileInputKind.Content))
            .Select(selector: static input => Path.GetFullPath(path: input.Path))
            .Distinct(comparer: PuckPaths.Comparer)
            .Order(comparer: StringComparer.Ordinal)
            .ToArray();
        var packages = new HashSet<string>(comparer: PuckPaths.Comparer);
        var loose = new List<string>();

        foreach (var file in read) {
            if (WorldPackageManifest.TryFindRoot(manifest: out _, path: file, root: out var root) && PuckPaths.IsWithin(path: root, root: tree)) {
                _ = packages.Add(item: root);
            } else {
                loose.Add(item: file);
            }
        }

        // A world source emits a document unless it is a module library, which the sources that import it carry; the
        // directory's name index says which.
        var emitting = new HashSet<string>(comparer: PuckPaths.Comparer);

        foreach (var directory in read.Where(predicate: WorldAssembly.IsTreeSource).Select(selector: static file => Path.GetDirectoryName(path: file)!).Distinct(comparer: PuckPaths.Comparer)) {
            foreach (var claim in WorldSourceIndex.Claims(directory: directory).Where(predicate: static claim => (claim.Names.Count > 0))) {
                _ = emitting.Add(item: PuckPaths.Normalize(path: claim.Path));
            }
        }

        var sources = read.Where(predicate: file => (WorldAssembly.IsTreeSource(file: file) && emitting.Contains(item: PuckPaths.Normalize(path: file)))).ToArray();
        var files = loose.Where(predicate: static file => !WorldAssembly.IsTreeSource(file: file)).ToArray();

        foreach (var shipped in sources.Concat(second: files).Where(predicate: file => !PuckPaths.IsWithin(path: file, root: tree))) {
            throw new InvalidDataException(message: $"The composition reads {Path.GetRelativePath(relativeTo: Environment.CurrentDirectory, path: shipped)}, which lies outside the worlds directory {Path.GetRelativePath(relativeTo: Environment.CurrentDirectory, path: tree)} the build mirrors.");
        }
        return new WorldShipment(Files: files, Packages: [.. packages.Order(comparer: StringComparer.Ordinal)], Sources: sources);
    }

    /// <summary>The shipment of several compositions that share one worlds directory: the union of what each reads, so
    /// a package two of them read ships once.</summary>
    /// <param name="shipments">Each composition's shipment (<see cref="Of"/>).</param>
    /// <returns>The shipment.</returns>
    public static WorldShipment Union(IReadOnlyList<WorldShipment> shipments) {
        ArgumentNullException.ThrowIfNull(argument: shipments);

        static IReadOnlyList<string> Merged(IEnumerable<IReadOnlyList<string>> lists) => [.. lists.SelectMany(selector: static list => list).Distinct(comparer: PuckPaths.Comparer).Order(comparer: StringComparer.Ordinal)];

        return new WorldShipment(
            Files: Merged(lists: shipments.Select(selector: static shipment => shipment.Files)),
            Packages: Merged(lists: shipments.Select(selector: static shipment => shipment.Packages)),
            Sources: Merged(lists: shipments.Select(selector: static shipment => shipment.Sources))
        );
    }
}
