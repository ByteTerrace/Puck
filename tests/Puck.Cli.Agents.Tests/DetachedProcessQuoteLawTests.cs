using System.Runtime.InteropServices;

using Xunit;

namespace Puck.Cli.Agents.Tests;

/// <summary>CONTRACT UNDER TEST: <c>DetachedProcess.Quote</c> spells each argument of a detached start so the Windows
/// command-line rules (<c>CommandLineToArgvW</c>, which the C runtime and .NET follow) read back exactly that argument:
/// spaces, tabs and quotes inside it, backslashes before a quote and trailing backslashes before the closing quote.</summary>
public sealed partial class DetachedProcessQuoteLawTests {
    public static TheoryData<string, string> Spellings => new() {
        { "plain", "plain" },
        { "", "\"\"" },
        { "two words", "\"two words\"" },
        { "tab\there", "\"tab\there\"" },
        { "say \"hi\"", "\"say \\\"hi\\\"\"" },
        { "C:\\dir\\file", "C:\\dir\\file" },
        { "C:\\dir\\", "C:\\dir\\" },
        { "C:\\Program Files\\", "\"C:\\Program Files\\\\\"" },
        { "C:\\Program Files\\\\", "\"C:\\Program Files\\\\\\\\\"" },
        { "a\\\"b", "\"a\\\\\\\"b\"" },
        { "\\\"", "\"\\\\\\\"\"" },
        { "\"", "\"\\\"\"" },
        { "a\\\\\"b", "\"a\\\\\\\\\\\"b\"" },
        { "\\\\\\\"x y", "\"\\\\\\\\\\\\\\\"x y\"" },
        { "x y\\\\\\", "\"x y\\\\\\\\\\\\\"" },
    };
    public static TheoryData<string[]> Vectors => new() {
        { ["agents", "supervise", "lane", "--turn", "1", "--store", "D:\\Source\\Puck\\.claude\\agents"] },
        { ["--store", "C:\\Users\\Some One\\repo\\.claude\\agents\\", "--session", "88e2d5fe-439f-4a33-aae8-1ac4158baaa1"] },
        { ["", "", "x", ""] },
        { ["\\", "\\\\", "\\\\\\", "a\\", "a b\\", "a b\\\\"] },
        { ["\"", "\"\"", "\\\"", "a\"b\"c", "\" \"", "end with quote\""] },
        { ["model_reasoning_effort=\"high\"", "--config", "a=\"b c\"\\"] },
        { ["new\nline", "carriage\rreturn", "ünïcödé ✓", "  leading and trailing  "] },
    };

    [Theory]
    [MemberData(memberName: nameof(Spellings))]
    public void An_argument_is_spelled_by_the_command_line_rules(string argument, string spelled) => Assert.Equal(expected: spelled, actual: DetachedProcess.Quote(argument: argument));
    // The arguments as Windows itself reads back the command line DetachedProcess.Start builds from them.
    [Theory]
    [MemberData(memberName: nameof(Vectors))]
    public void CommandLineToArgvW_reads_back_every_argument(string[] arguments) {
        if (!OperatingSystem.IsWindows()) { Assert.Skip(reason: "CommandLineToArgvW is the Windows command-line reader."); }
        const string Program = "C:\\Program Files\\dotnet\\dotnet.exe";
        var commandLine = string.Join(separator: ' ', values: [DetachedProcess.Quote(argument: Program), .. arguments.Select(selector: DetachedProcess.Quote)]);

        Assert.Equal(expected: [Program, .. arguments], actual: Parse(commandLine: commandLine));
    }
    [Theory]
    [MemberData(memberName: nameof(Spellings))]
    public void CommandLineToArgvW_reads_back_each_argument_alone(string argument, string spelled) {
        _ = spelled;
        if (!OperatingSystem.IsWindows()) { Assert.Skip(reason: "CommandLineToArgvW is the Windows command-line reader."); }

        Assert.Equal(expected: ["program", argument, "next"], actual: Parse(commandLine: $"program {DetachedProcess.Quote(argument: argument)} next"));
    }

    private static string[] Parse(string commandLine) {
        var argv = CommandLineToArgvW(commandLine: commandLine, count: out var count);

        Assert.NotEqual(expected: 0, actual: argv);
        try {
            return [.. Enumerable.Range(start: 0, count: count).Select(selector: index => Marshal.PtrToStringUni(ptr: Marshal.ReadIntPtr(ptr: argv, ofs: (index * IntPtr.Size)))!)];
        } finally {
            _ = LocalFree(memory: argv);
        }
    }

    [LibraryImport(libraryName: "shell32.dll", EntryPoint = "CommandLineToArgvW", StringMarshalling = StringMarshalling.Utf16)]
    private static partial nint CommandLineToArgvW(string commandLine, out int count);
    [LibraryImport(libraryName: "kernel32.dll")]
    private static partial nint LocalFree(nint memory);
}
