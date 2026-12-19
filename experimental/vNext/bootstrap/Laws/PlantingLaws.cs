using System.Diagnostics;

namespace Puck.Laws;

public static class PlantingLaws {
    [Law("runner/planted-stand")]
    public static void Stand() {
        var bugs = Planting.Read(Paths.Root);
        var names = Runner.Discover().Select(l => l.Name).ToArray();
        foreach (var b in bugs) {
            var (file, why) = Planting.Place(Paths.Root, b);
            Assert.True(file is not null, $"{b.List}: {b.Name}: {why}");
            Planting.Select(b, names);
        }
        var outside = bugs[0] with { File = "../vNext/bootstrap/Laws/Runner.cs", Before = "public static class Runner {" };
        Assert.True(Planting.Place(Paths.Root, outside).File is null, "a list cannot select a path outside the private copy");
    }

    [Law("runner/planting-confined", Slow = true)]
    public static void Confinement() {
        if (!OperatingSystem.IsWindows()) {
            throw new LawFailure("not run: the bounds on a whole tree of processes are a Windows job object's");
        }
        var root = Scratch.Fresh("mini-wild");
        foreach (var f in new[] { "Directory.Build.props", "Directory.Build.targets", "Directory.Build.rsp", "nuget.config", "global.json", ".editorconfig" }) {
            File.Copy(Path.Combine(Paths.Root, f), Path.Combine(root, f));
        }
        var laws = Directory.CreateDirectory(Path.Combine(root, "bootstrap", "Laws")).FullName;
        File.WriteAllText(Path.Combine(laws, "Laws.csproj"), "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><OutputType>Exe</OutputType><AssemblyName>Puck.Wild</AssemblyName><AllowUnsafeBlocks>true</AllowUnsafeBlocks></PropertyGroup></Project>\n");
        File.WriteAllText(Path.Combine(laws, "Program.cs"), """
            using System.Runtime.InteropServices;
            switch (args[0]) {
                case "eat": {
                    var taken = 0;
                    unsafe {
                        while (VirtualAlloc(0, 16 << 20, 0x3000, 4) != 0) { taken += 16; }
                    }
                    Console.WriteLine($"refused after {taken}");
                    Thread.Sleep(60_000);
                    break;
                }
                case "write": {
                    using var f = File.Create(args[1]);
                    var some = new byte[1 << 20];
                    while (true) { f.Write(some); }
                }
                case "leave":
                    Console.WriteLine(System.Diagnostics.Process.Start(Environment.ProcessPath!, [System.Reflection.Assembly.GetExecutingAssembly().Location, "spin"]).Id);
                    break;
                case "spin":
                    while (true) { }
            }
            [DllImport("kernel32")] static extern nint VirtualAlloc(nint at, nuint size, uint type, uint protect);

            """);
        var build = Confined.Run(new(60), root, null, "dotnet", "build", "bootstrap/Laws", "-c", "Release", "--disable-build-servers");
        Assert.Equal(0, build.Exit, build.Output);
        var program = Path.Combine(laws, "bin", "Release", "net11.0", "Puck.Wild.dll");
        Confined.Ran Run(int seconds, params string[] args) => Confined.Run(new(seconds, Memory: 512, Written: 64), root, null, "dotnet", [program, .. args]);

        var ate = Run(30, "eat");
        Assert.True(ate.Stopped?.Contains("MiB of the 512 they may hold together", StringComparison.Ordinal) == true && ate.Peak is >= 480 and < 600 && ate.Output.StartsWith("refused after ", StringComparison.Ordinal), $"memory without end stops at the bound: {ate}");
        var file = Path.Combine(root, "wild.bin");
        var wrote = Run(30, "write", file);
        Assert.True(wrote.Stopped == "it wrote over 64 MiB", $"writing without end is stopped: {wrote}");
        var spun = Run(2, "spin");
        Assert.True(spun.Stopped == "it did not end in 2 s", $"a run without end is stopped: {spun}");
        var clock = Stopwatch.StartNew();
        var left = Run(30, "leave");
        Assert.True(left is { Stopped: null, Exit: 0, Left: 1 } && clock.Elapsed.TotalSeconds < 20, $"a program left behind is counted, and does not hold the run's output open: {left}, after {clock.Elapsed.TotalSeconds:0} s");
        var id = int.Parse(left.Output.Trim());
        Assert.True(!Process.GetProcesses().Any(p => p.Id == id && p.ProcessName == "dotnet" && p.Threads.Count > 0 && !p.HasExited), "and it ends with the run");
        Console.WriteLine($"runner/planting-confined: stopped at {ate.Peak} MiB committed and at {wrote.Written} MiB written");
    }
}
