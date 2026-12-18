namespace Puck.Launcher.Release;

/// <summary>How far an update has come, for whoever shows it to a person.</summary>
/// <param name="Stage">What is under way, such as <c>downloading</c>.</param>
/// <param name="Done">The bytes done.</param>
/// <param name="Total">The bytes there are to do.</param>
public readonly record struct UpdateProgress(string Stage, long Done, long Total);
