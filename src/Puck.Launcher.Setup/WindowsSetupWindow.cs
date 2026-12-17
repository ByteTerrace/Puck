using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Puck.Launcher.Release;

namespace Puck.Launcher.Setup;

/// <summary>The installer's window on Windows: the system's own task dialog with a progress bar, on a thread of its own. The
/// dialog calls back every fifth of a second, which is when it takes what the install last said.</summary>
[SupportedOSPlatform(platformName: "windows")]
internal sealed partial class WindowsSetupWindow : SetupWindow {
    private const int CloseButton = 8;
    private const uint ElementContent = 0;
    private const uint ElementInstruction = 1;
    private const uint MessageClick = (0x400 + 102);
    private const uint MessageElement = (0x400 + 108);
    private const uint MessageProgress = (0x400 + 106);
    private const uint NotifyCreated = 0;
    private const uint NotifyButton = 2;
    private const uint NotifyTimer = 4;
    // Cancellable, with a progress bar, a callback timer and a place in the task bar.
    private const uint Flags = (0x8 | 0x200 | 0x800 | 0x8000);

    private readonly CancellationTokenSource m_cancel;
    private readonly Lock m_gate = new();
    private readonly Thread m_thread;
    private string m_content = "Starting";
    private bool m_done;
    private string m_instruction = "Installing Puck";
    private int m_percent;
    private (string Instruction, string Content, int Percent) m_shown;

    /// <summary>Opens the window.</summary>
    /// <param name="cancel">Cancels the install when the person closes it.</param>
    public WindowsSetupWindow(CancellationTokenSource cancel) {
        m_cancel = cancel;
        // Leaving the console closes the window Explorer opened for it on a Windows that does not read the program's own
        // wish to have none (app.manifest).
        _ = FreeConsole();
        m_thread = new Thread(start: Run) { IsBackground = true, Name = "Puck setup window" };
        m_thread.SetApartmentState(state: ApartmentState.STA);
        m_thread.Start();
    }

    /// <inheritdoc/>
    public override bool IsWindow => true;

    /// <summary>Returns whether this program was opened from the desktop: it has no console, or one nobody else is
    /// in.</summary>
    /// <returns><see langword="true"/> when no terminal started it.</returns>
    public static bool StartedByClicking() => ((GetConsoleWindow() == 0) ? !Console.IsOutputRedirected : (GetConsoleProcessList(capacity: 2, processes: new uint[2]) == 1));
    /// <inheritdoc/>
    public override void Say(string text) {
        lock (m_gate) { m_content = text; }
    }
    /// <inheritdoc/>
    public override void Report(UpdateProgress value) {
        lock (m_gate) { (m_content, m_percent) = (Words(value: value), Percent(value: value)); }
    }
    /// <inheritdoc/>
    public override void Fail(string text) => End(content: text, instruction: "Puck could not be installed", wait: true);
    /// <inheritdoc/>
    public override void Finish(string? text) => End(content: (text ?? "Opening Puck"), instruction: "Puck is installed", wait: (text is not null));
    /// <inheritdoc/>
    public override void Dispose() { }

    [LibraryImport(libraryName: "kernel32.dll")]
    [return: MarshalAs(unmanagedType: UnmanagedType.Bool)]
    private static partial bool FreeConsole();
    [LibraryImport(libraryName: "kernel32.dll")]
    private static partial uint GetConsoleProcessList([Out] uint[] processes, uint capacity);
    [LibraryImport(libraryName: "kernel32.dll")]
    private static partial nint GetConsoleWindow();
    [LibraryImport(libraryName: "user32.dll", EntryPoint = "SendMessageW", StringMarshalling = StringMarshalling.Utf16)]
    private static partial nint SendText(nint window, uint message, nint element, string text);
    [LibraryImport(libraryName: "user32.dll", EntryPoint = "SendMessageW")]
    private static partial nint Send(nint window, uint message, nint first, nint second);
    [DllImport(dllName: "comctl32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
#pragma warning disable SYSLIB1054 // The configuration holds strings and a callback, which only the runtime's marshaller lays out.
    private static extern int TaskDialogIndirect(in Configuration configuration, out int button, out int radio, out int verification);
#pragma warning restore SYSLIB1054

    private delegate int Callback(nint window, uint notification, nint first, nint second, nint data);

    [StructLayout(layoutKind: LayoutKind.Sequential, CharSet = CharSet.Unicode, Pack = 1)]
    private struct Configuration {
        public uint Size;
        public nint Parent;
        public nint Instance;
        public uint Flags;
        public uint CommonButtons;
        public string Title;
        public nint MainIcon;
        public string Instruction;
        public string Content;
        public uint ButtonCount;
        public nint Buttons;
        public int DefaultButton;
        public uint RadioCount;
        public nint Radios;
        public int DefaultRadio;
        public string? Verification;
        public string? Expanded;
        public string? ExpandedControl;
        public string? CollapsedControl;
        public nint FooterIcon;
        public string? Footer;
        public Callback Callback;
        public nint Data;
        public uint Width;
    }

    private void Run() {
        var configuration = new Configuration {
            Callback = OnNotified,
            CommonButtons = CloseButton,
            Content = m_content,
            Flags = Flags,
            Instruction = m_instruction,
            Size = (uint)Marshal.SizeOf<Configuration>(),
            Title = "Puck",
        };

        _ = TaskDialogIndirect(button: out _, configuration: in configuration, radio: out _, verification: out _);
        // Keeps the callback alive for as long as the dialog may call it.
        GC.KeepAlive(obj: configuration.Callback);
    }
    private int OnNotified(nint window, uint notification, nint first, nint second, nint data) {
        switch (notification) {
            case NotifyCreated or NotifyTimer:
                (string Instruction, string Content, int Percent) now;
                bool close;

                lock (m_gate) { (now, close) = ((m_instruction, m_content, m_percent), m_done); }
                if (now.Instruction != m_shown.Instruction) { _ = SendText(element: (nint)ElementInstruction, message: MessageElement, text: now.Instruction, window: window); }
                if (now.Content != m_shown.Content) { _ = SendText(element: (nint)ElementContent, message: MessageElement, text: now.Content, window: window); }
                if (now.Percent != m_shown.Percent) { _ = Send(first: now.Percent, message: MessageProgress, second: 0, window: window); }
                m_shown = now;
                if (close) { _ = Send(first: CloseButton, message: MessageClick, second: 0, window: window); }
                return 0;
            case NotifyButton:
                // The person closed the window: before the end, that ends the install, which the next run goes on with.
                m_cancel.Cancel();
                return 0;
            default:
                return 0;
        }
    }
    private void End(string instruction, string content, bool wait) {
        lock (m_gate) { (m_instruction, m_content, m_percent, m_done) = (instruction, content, 100, !wait); }
        m_thread.Join();
    }
}
