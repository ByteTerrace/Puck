using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using Puck.Launcher.Release;

namespace Puck.Launcher.Setup;

/// <summary>The installer's window on a Linux desktop: the desktop's own dialog program, Zenity, whose progress dialog reads
/// what to show from its standard input. SteamOS and most desktops ship it; without it the installer writes lines.</summary>
internal sealed class LinuxSetupWindow : SetupWindow {
    private const string Program = "zenity";

    private readonly CancellationTokenSource m_cancel;
    private readonly Process m_dialog;
    private readonly Lock m_gate = new();
    private bool m_ended;
    private string m_shown = string.Empty;

    private LinuxSetupWindow(Process dialog, CancellationTokenSource cancel) {
        m_cancel = cancel;
        m_dialog = dialog;
        // The person closed the dialog: that ends the install, which the next run goes on with.
        dialog.EnableRaisingEvents = true;
        dialog.Exited += (_, _) => {
            lock (m_gate) {
                if (m_ended) { return; }
            }
            m_cancel.Cancel();
        };
    }

    /// <inheritdoc/>
    public override bool IsWindow => true;

    /// <summary>Returns whether a desktop started the installer, which a person opened from their files: none of its streams
    /// is a terminal, where a person who typed a line reads it.</summary>
    /// <returns>Whether it was opened by clicking.</returns>
    public static bool StartedByClicking() => (Console.IsInputRedirected && Console.IsOutputRedirected && Console.IsErrorRedirected);
    /// <summary>Opens the window.</summary>
    /// <param name="cancel">Cancels the install when the person closes it.</param>
    /// <returns>The window, or <see langword="null"/> on a machine with no desktop or no dialog program.</returns>
    public static LinuxSetupWindow? TryOpen(CancellationTokenSource cancel) {
        if (Start(arguments: ["--progress", "--title=Puck", "--text=Starting", "--percentage=0", "--width=420", "--auto-close"], input: true) is not { } dialog) { return null; }
        // Without a desktop to open on, the program says so and ends at once.
        if (!dialog.WaitForExit(timeout: TimeSpan.FromMilliseconds(milliseconds: 500))) { return new LinuxSetupWindow(cancel: cancel, dialog: dialog); }
        dialog.Dispose();
        return null;
    }
    /// <inheritdoc/>
    public override void Say(string text) => Show(line: $"# {text.ReplaceLineEndings(replacementText: " ")}");
    /// <inheritdoc/>
    public override void Report(UpdateProgress value) {
        // 100 closes the dialog, which only the end of the install may do.
        Show(line: string.Create(provider: CultureInfo.InvariantCulture, handler: $"{Math.Min(val1: 99, val2: Percent(value: value))}\n# {Words(value: value)}"));
    }
    /// <inheritdoc/>
    public override void Fail(string text) {
        Close();
        Ask(kind: "--error", text: text);
    }
    /// <inheritdoc/>
    public override void Finish(string? text) {
        Close();
        if (text is not null) { Ask(kind: "--info", text: text); }
    }
    /// <inheritdoc/>
    public override void Dispose() {
        Close();
        m_dialog.Dispose();
    }

    private static void Ask(string kind, string text) {
        using var dialog = Start(arguments: [kind, "--title=Puck", "--no-markup", "--width=420", $"--text={text}"], input: false);

        dialog?.WaitForExit();
    }
    private static Process? Start(string[] arguments, bool input) {
        try {
            return Process.Start(startInfo: new ProcessStartInfo(arguments: arguments, fileName: Program) { RedirectStandardInput = input, UseShellExecute = false });
        } catch (Win32Exception) {
            return null;
        }
    }
    private void Close() {
        lock (m_gate) {
            if (m_ended) { return; }
            m_ended = true;
        }
        try {
            m_dialog.StandardInput.WriteLine(value: "100");
            m_dialog.StandardInput.Close();
        } catch (IOException) { }
        if (!m_dialog.WaitForExit(timeout: TimeSpan.FromSeconds(seconds: 5))) { m_dialog.Kill(); }
    }
    private void Show(string line) {
        lock (m_gate) {
            if (m_ended || (line == m_shown)) { return; }
            m_shown = line;
            try {
                m_dialog.StandardInput.WriteLine(value: line);
                m_dialog.StandardInput.Flush();
            } catch (IOException) { }
        }
    }
}
