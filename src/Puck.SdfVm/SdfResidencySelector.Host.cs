using Puck.Abstractions.Memory;

namespace Puck.SdfVm;

public sealed partial class SdfResidencyGrant {
    // Largest waiting copy or stored read in play storage. The bake writes this under its gate.
    internal long HostCopyRequest;
}

public sealed partial class SdfResidencySelector {
    // A discrete device can have ample room for the draws while their host copies leave no room to
    // land them. Make room for one waiting operation. Once it completes the next asks against the
    // new balance, so two clients waiting for the same geometry never add their requests together.
    internal long HostShortfall {
        get {
            if (!m_account.TryReadTotals(PhysicalMemory.Host, out var limit, out var held, out var promised)) { return 0; }
            long request;
            lock (m_gate) {
                // The store enters the selector under the store gate. Read its published request only.
                request = m_store?.HostLandingRequest ?? 0;
                foreach (var peer in m_grants) { request = Math.Max(request, Volatile.Read(ref peer.HostCopyRequest)); }
            }
            return Math.Max(0L, request - (limit - held - promised));
        }
    }
}
