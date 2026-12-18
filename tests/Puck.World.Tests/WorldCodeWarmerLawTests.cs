using System.Reflection;
using System.Runtime.InteropServices;
using Puck.Abstractions.Jobs;
using Xunit;

namespace Puck.World.Tests;

/// <summary>Laws for <see cref="WorldCodeWarmer"/>: it prepares the methods with IL of their own that the engine's
/// assemblies declare, follows the engine's own references only, passes over another operating system's, reports what it
/// did, and stops rather than throws.</summary>
public sealed class WorldCodeWarmerLawTests {
    // The assemblies only Windows runs, which the World ships on every system; the Linux platform's two are their twins.
    private static readonly string[] WindowsAssemblies = ["Puck.DirectX", "Puck.DirectX.Presentation", "Puck.Launcher.Windows", "Puck.Platform.Windows"];
    private static readonly string[] LinuxAssemblies = ["Puck.Launcher.Linux", "Puck.Platform.Linux"];
    // The Windows SDK's projection, which a Linux install does not carry.
    private static readonly string[] WindowsProjection = ["Microsoft.Windows.SDK.NET", "WinRT.Runtime"];

    [Fact]
    public void TheClosureHoldsTheEntryAndEachPuckReferenceOnce() {
        var closure = WorldCodeWarmer.PuckClosure(entry: typeof(WorldCodeWarmer).Assembly, runsOn: OperatingSystem.IsOSPlatform);
        var names = closure.Select(selector: static assembly => assembly.GetName().Name).ToArray();

        Assert.Equal(expected: typeof(WorldCodeWarmer).Assembly, actual: closure[0]);
        Assert.Contains(collection: names, expected: "Puck.World.Server");
        Assert.All(collection: names, action: static name => Assert.StartsWith(actualString: name, expectedStartString: "Puck"));
        Assert.Equal(expected: names.Length, actual: names.Distinct().Count());
    }
    // The Deck's first run: the warmer walked into Puck.Platform.Windows on Linux and stopped at the Windows SDK projection
    // it names, preparing nothing of the assemblies after it.
    [Fact]
    public void OnLinuxTheClosureReachesNoWindowsCode() {
        var closure = WorldCodeWarmer.PuckClosure(entry: typeof(WorldCodeWarmer).Assembly, runsOn: static system => string.Equals(a: system, b: "linux", comparisonType: StringComparison.OrdinalIgnoreCase));
        var names = closure.Select(selector: static assembly => assembly.GetName().Name!).ToArray();

        Assert.All(collection: WindowsAssemblies, action: name => Assert.DoesNotContain(collection: names, expected: name));
        Assert.All(collection: LinuxAssemblies, action: name => Assert.Contains(collection: names, expected: name));
        Assert.All(collection: closure, action: static assembly => Assert.DoesNotContain(collection: assembly.GetReferencedAssemblies().Select(selector: static reference => reference.Name), filter: static name => WindowsProjection.Contains(value: name)));
        Assert.Contains(collection: names, expected: "Puck.SdfVm");
        Assert.Contains(collection: names, expected: "Puck.Vulkan");
    }
    [Fact]
    public void OnWindowsTheClosureReachesNoLinuxCode() {
        var names = WorldCodeWarmer.PuckClosure(entry: typeof(WorldCodeWarmer).Assembly, runsOn: static system => string.Equals(a: system, b: "windows", comparisonType: StringComparison.OrdinalIgnoreCase)).Select(selector: static assembly => assembly.GetName().Name!).ToArray();

        Assert.All(collection: LinuxAssemblies, action: name => Assert.DoesNotContain(collection: names, expected: name));
        Assert.All(collection: WindowsAssemblies, action: name => Assert.Contains(collection: names, expected: name));
    }
    // A new assembly that names the Windows projection, or the Windows platform's code, is Windows code too: stamped, the
    // warmer passes over it on Linux.
    [Fact]
    public void EveryAssemblyThatNamesWindowsCodeIsStampedForWindows() {
        var reached = Puck.Assets.AssemblyReach.Of(root: typeof(WorldCodeWarmer).Assembly);
        var windows = reached.Values.Where(predicate: static assembly => !WorldCodeWarmer.ServesThisSystem(assembly: assembly, runsOn: static system => (system != "windows"))).Select(selector: static assembly => assembly.GetName().Name!).ToHashSet();

        Assert.Equal(expected: WindowsAssemblies, actual: windows.Order(comparer: StringComparer.Ordinal));
        foreach (var assembly in reached.Values) {
            var references = assembly.GetReferencedAssemblies().Select(selector: static reference => reference.Name!).ToArray();
            var namesWindows = (references.Any(predicate: static name => WindowsProjection.Contains(value: name)) || ((assembly.GetName().Name is not ("Puck.World")) && references.Any(predicate: windows.Contains)));

            Assert.True(condition: (!namesWindows || windows.Contains(item: assembly.GetName().Name!)), userMessage: $"{assembly.GetName().Name} names Windows code but is not stamped PuckOperatingSystem=windows.");
        }
    }
    [Fact]
    public void PreparingCountsOnlyTheMethodsWithIlOfTheirOwn() {
        const BindingFlags Declared = BindingFlags.DeclaredOnly | BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
        var prepared = WorldCodeWarmer.Prepare(assemblies: [typeof(Specimens.Plain).Assembly]);
        var declared = typeof(Specimens).Assembly.GetTypes().Sum(selector: static type => (type.GetMethods(bindingAttr: Declared).Length + type.GetConstructors(bindingAttr: Declared).Length));
        var withoutIl = new[] {
            typeof(Specimens.Shape).GetMethod(name: nameof(Specimens.Shape.Sides))!,
            typeof(Specimens).GetMethod(name: nameof(Specimens.Echo))!,
            typeof(Specimens).GetMethod(name: nameof(Specimens.GetTickCount))!,
            typeof(Specimens.Measure).GetMethod(name: nameof(Specimens.Measure.Invoke))!,
        };

        Assert.True(condition: (prepared > 0));
        Assert.True(condition: (prepared <= (declared - withoutIl.Length)));
        // A plain type's method and constructor; of the rest only the abstract type's constructor has IL of its own.
        Assert.Equal(expected: 2, actual: WorldCodeWarmer.Prepare(assemblies: [new SpecimenAssembly(types: [typeof(Specimens.Plain)])]));
        Assert.Equal(expected: 1, actual: WorldCodeWarmer.Prepare(assemblies: [new SpecimenAssembly(types: [typeof(Specimens), typeof(Specimens.Shape), typeof(Specimens.Holder<>), typeof(Specimens.Measure)])]));
    }
    [Fact]
    public void ARunReportsWhatItPreparedAndAStopRatherThanThrowing() {
        using var prepared = new StringWriter();
        using var stopped = new StringWriter();

        Assert.True(condition: (WorldCodeWarmer.Run(assemblies: static () => [typeof(Specimens.Plain).Assembly], error: prepared) > 0));
        Assert.StartsWith(expectedStartString: "[world.warm] prepared ", actualString: prepared.ToString());
        Assert.Equal(expected: -1, actual: WorldCodeWarmer.Run(assemblies: static () => throw new FileNotFoundException(message: "absent"), error: stopped));
        Assert.Contains(expectedSubstring: "[world.warm] stopped after", actualString: stopped.ToString());
        Assert.Contains(expectedSubstring: "FileNotFoundException: absent", actualString: stopped.ToString());
    }
    [Fact]
    public void AStartedWarmerFinishesOnABackgroundThread() {
        using var error = new StringWriter();
        bool? background = null;
        ThreadPriority? priority = null;
        // This threading law prepares two real methods; the separate closure law covers the engine references.
        var thread = WorldCodeWarmer.Start(entry: new SpecimenAssembly(types: [typeof(Specimens.Plain)], beforeTypes: () => {
            // A finished thread no longer exposes these properties; observe them while the worker is alive.
            background = Thread.CurrentThread.IsBackground;
            priority = Thread.CurrentThread.Priority;
        }), error: TextWriter.Synchronized(writer: error));

        Assert.True(condition: thread.Join(timeout: TimeSpan.FromMinutes(minutes: 5)));
        Assert.True(condition: background);
        // The warmer runs in the background scheduling class; Linux carries the class as the thread's nice value and
        // batch policy, which Thread.Priority does not read.
        Assert.Equal(actual: priority, expected: (OperatingSystem.IsLinux() ? ThreadPriority.Normal : HostThreads.PriorityOf(threadClass: HostThreadClass.Background)));
        Assert.StartsWith(expectedStartString: "[world.warm] prepared 2 method(s)", actualString: error.ToString());
        Assert.Throws<ArgumentNullException>(testCode: () => WorldCodeWarmer.Start(entry: null!, error: error));
        Assert.Throws<ArgumentNullException>(testCode: () => WorldCodeWarmer.Start(entry: typeof(Specimens).Assembly, error: null!));
        Assert.Throws<ArgumentNullException>(testCode: () => WorldCodeWarmer.Run(assemblies: null!, error: error));
        Assert.Throws<ArgumentNullException>(testCode: () => WorldCodeWarmer.Run(assemblies: static () => [], error: null!));
        Assert.Throws<ArgumentNullException>(testCode: () => WorldCodeWarmer.PuckClosure(entry: null!, runsOn: OperatingSystem.IsOSPlatform));
        Assert.Throws<ArgumentNullException>(testCode: () => WorldCodeWarmer.PuckClosure(entry: typeof(Specimens).Assembly, runsOn: null!));
        Assert.Throws<ArgumentNullException>(testCode: () => WorldCodeWarmer.Prepare(assemblies: null!));
    }

    // An assembly that declares exactly the types it is handed.
    private sealed class SpecimenAssembly(Type[] types, Action? beforeTypes = null) : Assembly {
        public override AssemblyName GetName(bool copiedName) => typeof(Specimens).Assembly.GetName(copiedName: copiedName);
        public override AssemblyName[] GetReferencedAssemblies() => [];
        public override Type[] GetTypes() {
            beforeTypes?.Invoke();
            return types;
        }
    }
}
/// <summary>Methods of every kind the warmer meets: plain, abstract, generic, in a generic type, platform-invoked and
/// runtime-implemented (a delegate's).</summary>
public static class Specimens {
    public sealed class Plain {
        public int Twice(int value) => (2 * value);
    }
    public abstract class Shape {
        public abstract int Sides();
    }
    public sealed class Holder<T> {
        public T? Value { get; set; }
    }

    public delegate int Measure(int value);

    public static T Echo<T>(T value) => value;
    [DllImport("kernel32.dll")]
    public static extern uint GetTickCount();
}
