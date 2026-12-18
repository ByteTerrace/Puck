using System.Globalization;
using Puck.Launcher.Release;

namespace Puck.Launcher.Setup;

/// <summary>Shows a download's progress: one line that changes in a terminal, and a line each tenth elsewhere.</summary>
internal sealed class SetupProgress : IProgress<UpdateProgress> {
    private readonly Lock m_gate = new();
    private readonly bool m_terminal = !Console.IsOutputRedirected;
    private long m_shown = -1;

    /// <inheritdoc/>
    public void Report(UpdateProgress value) {
        if (value.Total <= 0) { return; }
        var step = (m_terminal ? ((value.Done * 1000) / value.Total) : ((value.Done * 10) / value.Total));

        lock (m_gate) {
            if (step <= m_shown) { return; }
            m_shown = step;
            var text = string.Create(provider: CultureInfo.InvariantCulture, handler: $"setup: {value.Stage} {(value.Done / 1e6):F0} of {(value.Total / 1e6):F0} MB");

            if (m_terminal) { Console.Out.Write(value: $"\r{text}{((value.Done >= value.Total) ? "\n" : string.Empty)}"); } else { Console.Out.WriteLine(value: text); }
            if (value.Done >= value.Total) { m_shown = -1; }
        }
    }
}
