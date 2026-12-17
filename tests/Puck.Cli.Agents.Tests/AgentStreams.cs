namespace Puck.Cli.Agents.Tests;

/// <summary>The event streams under <c>Streams/</c>: what each CLI wrote on real turns, trimmed (see README.md).</summary>
internal static class AgentStreams {
    /// <summary>The session Claude Code's first and resumed smoke turns ran in.</summary>
    public const string ClaudeSession = "22d2011c-a332-4288-a669-4f0ce0023ff6";
    /// <summary>The thread Codex's first and resumed smoke turns ran in.</summary>
    public const string CodexSession = "01a2813d-29ad-7ea3-b12f-849a9c8f4c1d";
    /// <summary>The conversation Antigravity's first and resumed smoke turns ran in.</summary>
    public const string AntigravitySession = "88e2d5fe-439f-4a33-aae8-1ac4158baaa1";

    /// <summary>A stream's lines.</summary>
    /// <param name="cli">The CLI's name: claude, codex or agy.</param>
    /// <param name="name">The stream: first, resumed, failed, (Claude Code) stopped or (Antigravity) init or retries.</param>
    public static string[] Lines(string cli, string name) => File.ReadAllLines(path: Path.Combine(path1: AppContext.BaseDirectory, path2: "Streams", path3: cli, path4: $"{name}.events.jsonl"));
    /// <summary>A stream's text as its supervisor writes it: each line ended by '\n'.</summary>
    public static string Text(string cli, string name) => string.Concat(values: Lines(cli: cli, name: name).Select(selector: static line => (line + "\n")));
    /// <summary>The CLI named <paramref name="cli"/>.</summary>
    public static AgentCli Cli(string cli) => (AgentCli.Named(name: cli) ?? throw new ArgumentException(message: $"no CLI is named {cli}.", paramName: nameof(cli)));
}
