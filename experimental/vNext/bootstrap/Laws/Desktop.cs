namespace Puck.Laws;

/// <summary>
/// This session's desktop, for a law whose program opens a window: laws of several checkouts run at once on one machine, and each would cover
/// another's window or take the foreground from it.
/// </summary>
public static class Desktop {
    const string Name = "puck-vnext-laws-desktop";

    /// <summary>Waits for the desktop and holds it until disposed, on one thread. A law may take it again inside.</summary>
    public static IDisposable Turn(TimeSpan? wait = null) {
        if (!OperatingSystem.IsWindows()) {
            return new Held(null);
        }
        var desktop = new Mutex(false, Name);
        try {
            if (!desktop.WaitOne(wait ?? TimeSpan.FromMinutes(5))) {
                desktop.Dispose();
                throw new LawFailure("not run: the laws of another checkout kept the desktop for five minutes");
            }
        } catch (AbandonedMutexException) {
            // its holder was killed; the desktop is free
        }
        return new Held(desktop);
    }

    sealed class Held(Mutex? desktop) : IDisposable {
        public void Dispose() {
            desktop?.ReleaseMutex();
            desktop?.Dispose();
        }
    }
}
