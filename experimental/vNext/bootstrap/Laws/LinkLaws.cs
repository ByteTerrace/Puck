using System.Diagnostics;
using System.Reflection.PortableExecutable;

namespace Puck.Laws;

/// <summary><c>puckc link</c>'s own options, through its command line.</summary>
public static class LinkLaws {
    internal static (int Exit, string Output, string Error) Puckc(params string[] args) {
        using var p = Process.Start(new ProcessStartInfo("dotnet", [typeof(Compiler.Program).Assembly.Location, .. args]) {
            RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false,
        })!;
        var output = p.StandardOutput.ReadToEndAsync();
        var error = p.StandardError.ReadToEndAsync();
        p.WaitForExit();
        return (p.ExitCode, output.Result, error.Result.ReplaceLineEndings("\n"));
    }

    static (int Exit, string Error) Run(params string[] args) {
        var (exit, _, error) = Puckc(args);
        return (exit, error);
    }

    /// <summary>
    /// A Windows program is a console one unless <c>--subsystem gui</c> says otherwise (the stub, spec/release.md §5), read back
    /// by the SDK's own reader; the choice changes that field alone, and elsewhere there is none to make.
    /// </summary>
    [Law("products/link-subsystem")]
    public static void SubsystemOption() {
        var folder = Directory.CreateTempSubdirectory("link-");
        try {
            var source = Path.Combine(folder.FullName, "quit.puck");
            File.WriteAllText(source, "module Quit\nentry(start: ptr) -> u32 { return 7 }\n");
            byte[] Linked(string name, Subsystem expected, params string[] option) {
                var path = Path.Combine(folder.FullName, name);
                Assert.Equal((0, ""), Run(["link", source, "--platform", "windows", "--out", path, .. option]), $"puckc link {string.Join(' ', option)}");
                using (var reader = new PEReader(File.OpenRead(path))) {
                    Assert.Equal(expected, reader.PEHeaders.PEHeader!.Subsystem, $"the subsystem of puckc link {string.Join(' ', option)}");
                }
                if (OperatingSystem.IsWindows()) {
                    using var p = Process.Start(new ProcessStartInfo(path) { UseShellExecute = false, CreateNoWindow = true })!;
                    if (!p.WaitForExit(10_000)) {
                        p.Kill();
                        throw new LawFailure($"{name} did not exit");
                    }
                    Assert.Equal(7, p.ExitCode, $"{name} runs");
                }
                return File.ReadAllBytes(path);
            }
            var plain = Linked("plain.exe", Subsystem.WindowsCui);
            Assert.Bytes(plain, Linked("console.exe", Subsystem.WindowsCui, "--subsystem", "console"), "console is what it is without the option");
            var gui = Linked("gui.exe", Subsystem.WindowsGui, "--subsystem", "gui");
            Assert.Equal((plain.Length, 1), (gui.Length, plain.Zip(gui).Count(b => b.First != b.Second)), "only the subsystem differs");

            string[] named = ["--product", "Puck", "--company", "ByteTerrace", "--version", "1.2.3.4"];
            var whole = Linked("named.exe", Subsystem.WindowsGui, ["--subsystem", "gui", .. named, "--description", "Ends at once"]);
            using (var reader = new PEReader(new MemoryStream(whole))) {
                Assert.True(reader.PEHeaders.PEHeader!.ResourceTableDirectory.Size > 0, "a named program has resources");
            }
            if (OperatingSystem.IsWindows()) {
                var v = FileVersionInfo.GetVersionInfo(Path.Combine(folder.FullName, "named.exe"));
                Assert.Equal(("Puck", "ByteTerrace", "1.2.3.4", "Ends at once", "named.exe"), (v.ProductName, v.CompanyName, v.FileVersion, v.FileDescription, v.OriginalFilename), "what it says it is");
            }

            var elf = Path.Combine(folder.FullName, "quit");
            foreach (var (args, says) in new (string[], string)[] {
                (["--platform", "linux", "--subsystem", "gui"], "--subsystem is for --platform windows"),
                (["--platform", "linux", "--subsystem", "console"], "--subsystem is for --platform windows"),
                (["--platform", "windows", "--subsystem", "efi"], "--subsystem is gui or console, not 'efi'"),
                (["--platform", "linux", .. named], "--product is for --platform windows"),
                (["--platform", "windows", "--product", "Puck"], "a program's identity is --product, --company and --version together"),
            }) {
                var (exit, error) = Run(["link", source, "--out", elf, .. args]);
                Assert.True(exit == 2 && error.StartsWith($"puckc: {says}", StringComparison.Ordinal), $"puckc link {string.Join(' ', args)} exits {exit} and says: {error}");
                Assert.True(!File.Exists(elf), "and writes nothing");
            }
            Assert.Equal(2, Run("check", source, "--subsystem", "gui").Exit, "only link takes it");
        } finally {
            folder.Delete(true);
        }
    }
}
