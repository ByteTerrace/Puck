using System.Reflection;
using System.Runtime.CompilerServices;
using Puck.Abstractions.Jobs;

namespace Puck.World;

/// <summary>
/// Compiles the engine's own methods ahead of their first call, on one background thread (HostThreadClass.Background, the
/// lowest a thread that runs managed code takes, since a garbage collection waits for it), so
/// a rendering World's frame never waits for the JIT the first time a body crosses a portal or an addon writes a row.
/// A ReadyToRun-published World carries most of that code compiled already and prepares it at little cost; an
/// ordinary build carries IL, whose first call of each method otherwise compiles it on the thread that makes it. A
/// prepared method still tiers up as one compiled at its first call does. Generic methods and the methods of generic
/// types are left to their first call, which instantiates them. An assembly stamped for another operating system
/// (<see cref="OperatingSystemMetadata"/>) is passed over: the World ships both systems' platform code, and the other
/// system's never runs here, so on Linux the Windows platform, whose types name the Windows SDK projection a Linux
/// install does not carry, is never loaded type by type.
/// </summary>
public static class WorldCodeWarmer {
    private const BindingFlags Declared = (BindingFlags.DeclaredOnly | BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);

    /// <summary>The assembly metadata key naming the one operating system an assembly's code serves, as
    /// <see cref="OperatingSystem.IsOSPlatform"/> names it; the build stamps it from a project's
    /// <c>PuckOperatingSystem</c>, and an assembly without it serves every system.</summary>
    public const string OperatingSystemMetadata = "Puck.OperatingSystem";

    /// <summary>Starts preparing every method of an assembly and of the <c>Puck</c> assemblies it references, directly or
    /// through one another (<see cref="PuckClosure"/>), on a background thread (<see cref="Run"/>).</summary>
    /// <param name="entry">The assembly whose <c>Puck</c> references are prepared, with it.</param>
    /// <param name="error">Where the summary line is written.</param>
    /// <returns>The started thread.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="entry"/> or <paramref name="error"/> is
    /// <see langword="null"/>.</exception>
    [OffPool(reason: OffPoolReason.DedicatedThread)]
    public static Thread Start(Assembly entry, TextWriter error) {
        ArgumentNullException.ThrowIfNull(argument: entry);
        ArgumentNullException.ThrowIfNull(argument: error);

        return HostThreads.Start(start: () => Run(assemblies: () => PuckClosure(entry: entry, runsOn: OperatingSystem.IsOSPlatform), error: error), name: "Puck.World Code Warmer", threadClass: HostThreadClass.Background);
    }
    /// <summary>Prepares the methods of the assemblies a source names (<see cref="Prepare"/>) and writes one line on
    /// <paramref name="error"/>: how many it prepared and how long that took, or why it stopped. A warmer that stops
    /// leaves the rest to their first calls; nothing it prepared is undone.</summary>
    /// <param name="assemblies">The source of the assemblies, read on the calling thread.</param>
    /// <param name="error">Where the line is written.</param>
    /// <returns>How many methods were prepared, or -1 when the warmer stopped.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="assemblies"/> or <paramref name="error"/> is
    /// <see langword="null"/>.</exception>
    public static int Run(Func<IEnumerable<Assembly>> assemblies, TextWriter error) {
        ArgumentNullException.ThrowIfNull(argument: assemblies);
        ArgumentNullException.ThrowIfNull(argument: error);

        var clock = System.Diagnostics.Stopwatch.StartNew();

        try {
            var prepared = Prepare(assemblies: assemblies());

            error.WriteLine(value: $"[world.warm] prepared {prepared} method(s) in {clock.Elapsed.TotalSeconds:0.00} s");

            return prepared;
        } catch (Exception exception) {
            // A background warmer must never end the process: an assembly it cannot load or a type it cannot read only
            // leaves those methods to their first calls.
            error.WriteLine(value: $"[world.warm] stopped after {clock.Elapsed.TotalSeconds:0.00} s: {exception.GetType().Name}: {exception.Message}");

            return -1;
        }
    }
    /// <summary>Returns an assembly and every <c>Puck</c> assembly it references, directly or through one another, each
    /// once, loading each referenced one, less the assemblies stamped for an operating system this one is not
    /// (<see cref="ServesThisSystem"/>).</summary>
    /// <param name="entry">The first assembly.</param>
    /// <param name="runsOn">Whether this process runs on an operating system, by <see cref="OperatingSystem.IsOSPlatform"/>'s
    /// name.</param>
    /// <returns>The assemblies, the entry first.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="entry"/> or <paramref name="runsOn"/> is
    /// <see langword="null"/>.</exception>
    /// <exception cref="FileNotFoundException">A referenced <c>Puck</c> assembly is not deployed.</exception>
    public static IReadOnlyList<Assembly> PuckClosure(Assembly entry, Func<string, bool> runsOn) {
        ArgumentNullException.ThrowIfNull(argument: runsOn);

        var reached = Puck.Assets.AssemblyReach.Of(root: entry);
        return [entry, .. reached.Values.Where(assembly => ((assembly != entry) && ServesThisSystem(assembly: assembly, runsOn: runsOn)))];
    }
    /// <summary>Returns whether an assembly's code can run on this operating system: it carries no
    /// <see cref="OperatingSystemMetadata"/>, or the system it names is this one.</summary>
    /// <param name="assembly">The assembly.</param>
    /// <param name="runsOn">Whether this process runs on an operating system, by <see cref="OperatingSystem.IsOSPlatform"/>'s
    /// name.</param>
    /// <returns><see langword="true"/> when the assembly serves this system.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="assembly"/> or <paramref name="runsOn"/> is
    /// <see langword="null"/>.</exception>
    public static bool ServesThisSystem(Assembly assembly, Func<string, bool> runsOn) {
        ArgumentNullException.ThrowIfNull(argument: assembly);
        ArgumentNullException.ThrowIfNull(argument: runsOn);

        foreach (var metadata in assembly.GetCustomAttributes<AssemblyMetadataAttribute>()) {
            if (string.Equals(a: metadata.Key, b: OperatingSystemMetadata, comparisonType: StringComparison.Ordinal) && (metadata.Value is { } system)) {
                return runsOn(arg: system);
            }
        }

        return true;
    }
    /// <summary>Prepares every method and constructor with IL of its own that the non-generic types of the assemblies
    /// declare: an abstract, generic, runtime-implemented or platform-invoke one has none.</summary>
    /// <param name="assemblies">The assemblies.</param>
    /// <returns>How many methods were prepared.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="assemblies"/> is <see langword="null"/>.</exception>
    public static int Prepare(IEnumerable<Assembly> assemblies) {
        ArgumentNullException.ThrowIfNull(argument: assemblies);

        var prepared = 0;

        foreach (var assembly in assemblies) {
            foreach (var type in assembly.GetTypes()) {
                if (type.ContainsGenericParameters) {
                    continue;
                }
                foreach (var method in type.GetMethods(bindingAttr: Declared)) {
                    prepared += (TryPrepare(method: method) ? 1 : 0);
                }
                foreach (var constructor in type.GetConstructors(bindingAttr: Declared)) {
                    prepared += (TryPrepare(method: constructor) ? 1 : 0);
                }
            }
        }

        return prepared;
    }
    // Prepares one method that has IL of its own; false, preparing nothing, for one that has none.
    private static bool TryPrepare(MethodBase method) {
        if (
            method.IsAbstract ||
            method.ContainsGenericParameters ||
            ((method.MethodImplementationFlags & (MethodImplAttributes.InternalCall | MethodImplAttributes.Runtime)) != 0) ||
            ((method.Attributes & MethodAttributes.PinvokeImpl) != 0)
        ) {
            return false;
        }

        RuntimeHelpers.PrepareMethod(method: method.MethodHandle);

        return true;
    }
}
