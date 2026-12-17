using Puck.Launcher.Release;

namespace Puck.Launcher.Setup;

/// <summary>Where an install shows itself. A person who opened the installer by clicking sees a window with a progress bar and
/// never a terminal; one who typed it sees lines. Which one it is the installer finds out by itself.</summary>
public abstract class SetupWindow : IProgress<UpdateProgress>, IDisposable {
    /// <summary>Opens the view this run needs.</summary>
    /// <param name="arguments">The command line.</param>
    /// <param name="cancel">Cancels the install when the person closes the window.</param>
    /// <returns>The view.</returns>
    public static SetupWindow Open(SetupArguments arguments, CancellationTokenSource cancel) {
        ArgumentNullException.ThrowIfNull(argument: arguments);

        if (OperatingSystem.IsWindows()) {
            return ((arguments.Window || WindowsSetupWindow.StartedByClicking()) ? new WindowsSetupWindow(cancel: cancel) : new LineSetupWindow());
        }
        return (((arguments.Window || LinuxSetupWindow.StartedByClicking()) && (LinuxSetupWindow.TryOpen(cancel: cancel) is { } window)) ? window : new LineSetupWindow());
    }

    /// <summary>Gets whether the person sees a window, and so has no terminal to read a next step from.</summary>
    public abstract bool IsWindow { get; }
    /// <summary>Says what is under way.</summary>
    /// <param name="text">One sentence.</param>
    public abstract void Say(string text);
    /// <summary>Shows how far a download or an install has come.</summary>
    /// <param name="value">The progress.</param>
    public abstract void Report(UpdateProgress value);
    /// <summary>Tells the person why nothing more happens and waits until they have read it.</summary>
    /// <param name="text">What went wrong and what to do.</param>
    public abstract void Fail(string text);
    /// <summary>Tells the person it is done and waits until they have read it, where there is something left to say.</summary>
    /// <param name="text">What to do now, or <see langword="null"/> when the game opens by itself.</param>
    public abstract void Finish(string? text);
    /// <inheritdoc/>
    public abstract void Dispose();

    /// <summary>Returns how far both halves of an install have come together, from 0 to 100: the download is most of what a
    /// person waits for.</summary>
    /// <param name="value">The progress of one half.</param>
    /// <returns>The percentage.</returns>
    protected static int Percent(UpdateProgress value) {
        if (value.Total <= 0) { return 0; }
        var share = Math.Clamp(max: 1.0, min: 0.0, value: (value.Done / (double)value.Total));

        return (int)((value.Stage == "downloading") ? (share * 85.0) : (85.0 + (share * 15.0)));
    }
    /// <summary>Returns a progress in words.</summary>
    /// <param name="value">The progress.</param>
    /// <returns>The sentence.</returns>
    protected static string Words(UpdateProgress value) => ((value.Stage == "downloading")
        ? string.Create(provider: System.Globalization.CultureInfo.CurrentCulture, handler: $"Downloading: {(value.Done / 1e6):F0} of {(value.Total / 1e6):F0} MB")
        : "Installing");

    private sealed class LineSetupWindow : SetupWindow {
        private readonly SetupProgress m_progress = new();

        public override bool IsWindow => false;

        public override void Dispose() { }
        public override void Fail(string text) => Console.Error.WriteLine(value: $"setup: {text}");
        public override void Finish(string? text) { }
        public override void Report(UpdateProgress value) => m_progress.Report(value: value);
        public override void Say(string text) => Console.Out.WriteLine(value: $"setup: {text}");
    }
}
