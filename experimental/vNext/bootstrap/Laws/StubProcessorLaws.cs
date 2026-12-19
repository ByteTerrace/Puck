namespace Puck.Laws;

public static partial class StubLaws {
    // On Windows take away stdout and let the law receive the message box's text instead of opening a window.
    const string Capture = """
        foreign win64 {
          fn capture(owner: ptr, text: ptr, caption: ptr, style: u32) -> i32 {
            var n: u32 = 0
            while n < 256 and load(u8, text + n) != 0 bound 256 { n = n + 1 }
            return WriteFile(GetStdHandle(4294967285), text, n, stack(8), null)
          }
        }
        """;

    [Law("stub/processor-refusal", Most = 112)] // linking the two programs with an older processor
    public static void ProcessorRefusal() {
        var dir = Fresh("older");
        var cpu = Path.Combine(dir, "cpu.puck");
        var os = Path.Combine(dir, "os.puck");
        File.WriteAllText(cpu, File.ReadAllText(Path.Combine(Src, "std", "cpu.puck")) + "\nfn cpuid(leaf: u32, sub: u32) -> vec4<u32> { return (0, 0, 0, 0) }\n");
        var system = File.ReadAllText(Path.Combine(Src, "stub", Windows ? "win" : "linux", "os.puck"));
        const string stdout = "let console = GetStdHandle(4294967285)", box = "symbol(\"user32.dll\", \"MessageBoxA\")";
        var errors = new List<string>();
        foreach (var gui in Windows ? new[] { false, true } : [false]) {
            if (gui) {
                Assert.True(system.Contains(stdout, StringComparison.Ordinal) && system.Contains(box, StringComparison.Ordinal), "the law can intercept both output paths");
            }
            File.WriteAllText(os, gui ? system.Replace(stdout, "let console = null", StringComparison.Ordinal)
                .Replace(box, "address(capture)", StringComparison.Ordinal) + "\n" + Capture : system);
            foreach (var (name, files) in new[] { ("selector", SelectorFiles), ("stub", Sources) }) {
                var path = Link($"{name}-{gui}", files.Where(f => Path.GetFileName(f) is not ("cpu.puck" or "os.puck")).Append(cpu).Append(os));
                var (exit, output) = RunProgram(path);
                if (exit != 1 || output != "Puck cannot start. This system lacks PCLMULQDQ.\n") {
                    errors.Add($"{name} {(gui ? "dialog" : "stdout")}: exit {exit}, text '{output}'");
                }
            }
        }
        Assert.True(errors.Count == 0, string.Join("\n", errors));
    }
}
