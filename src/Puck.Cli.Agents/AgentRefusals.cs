namespace Puck.Cli.Agents;

/// <summary>The reasons <c>puck agents</c> and the Operator's <c>puck_agent_*</c> tools refuse an operation, worded once.</summary>
public static class AgentRefusals {
    /// <summary>The reason an empty prompt is refused.</summary>
    public const string EmptyPrompt = "the prompt is empty.";

    /// <summary>A name no CLI answers to.</summary>
    public static string UnknownCli(string name) => $"names no CLI: {name} (one of {AgentCli.Names}).";
    /// <summary>A CLI this machine does not have.</summary>
    public static string NotInstalled(AgentCli cli) => $"{cli.Product} ({cli.Name}) is not installed on this machine: it is not on PATH.";
    /// <summary>A name no run can take.</summary>
    public static string InvalidId(string id) => $"{id} is no run name: letters, digits, '-', '_' and '.', starting with a letter or digit, at most 80 characters.";
    /// <summary>A run the store does not hold.</summary>
    public static string NoRun(string id) => $"no run is named {id}.";
    /// <summary>A run whose first turn has not launched.</summary>
    public static string NoTurn(string id) => $"no turn of {id} has launched yet.";
    /// <summary>A directory in which no turn can start.</summary>
    public static string MissingWorktree(string path) => $"the worktree {path} does not exist.";
    /// <summary>Why a directory outside any repository has no runs: it has no run store.</summary>
    public const string NoStore = "is in no git repository, so there is no run store.";
}
