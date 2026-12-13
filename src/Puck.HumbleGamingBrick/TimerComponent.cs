using Puck.HumbleGamingBrick.Interfaces;
using Puck.HumbleGamingBrick.Timing;

namespace Puck.HumbleGamingBrick;

/// <summary>
/// The divider/timer hardware, the machine's first CPU-domain clocked component. A single 16-bit counter advances one
/// step per CPU T-cycle (so it runs at twice the rate per dot under Color double-speed); DIV is its high byte. TIMA
/// counts the falling edges of one selected counter bit ANDed with the timer-enable bit — the model that makes the DIV
/// reset, the TAC enable/frequency change, and the rapid-toggle quirks fall out of one edge detector rather than being
/// special-cased. When TIMA overflows it reads back as zero for four T-cycles before reloading from TMA and raising the
/// timer interrupt; a write to TIMA inside that window cancels the reload, and a write to TMA on the reload cycle is
/// picked up by it. All state is plain fields captured in a fixed order, so the timer snapshots and forks like the rest.
/// </summary>
public sealed class TimerComponent : ITimer, IClockedComponent, ISnapshotable {
    // The counter bit whose falling edge clocks TIMA, indexed by TAC's clock-select (low two bits): 4096, 262144,
    // 65536, and 16384 Hz respectively. The whole counter ticks every T-cycle, so bit N toggles every 2^(N+1) T-cycles.
    private const byte ClockEnableBit = 0x04;
    private const int OverflowReloadDelay = 4;
    private const byte TacWritableMask = 0x07;

    private readonly IInterruptController m_interrupts;
    private readonly IKey1 m_key1;

    private ushort m_counter;
    private bool m_lastTimaInput;
    private int m_overflowCountdown;
    private bool m_reloadedThisCycle;
    private bool m_stopLatched;
    private bool m_switchBlockLatched;
    private byte m_tac;
    private byte m_tima;
    private ushort m_timaInputMask;
    private int m_periodShift;
    private byte m_tma;

    /// <summary>Creates the timer wired to the interrupt controller it raises the timer line on. Without a boot ROM the
    /// counter is seeded to the revision's post-boot value (see <see cref="BootDivPrediction"/>); with one it powers on
    /// at zero and the executing boot program produces the handoff phase itself.</summary>
    /// <param name="interrupts">The interrupt controller.</param>
    /// <param name="key1">The speed-switch/stop unit whose block windows freeze the counter.</param>
    /// <param name="configuration">The machine configuration, which selects the post-boot counter seed.</param>
    /// <param name="header">The cartridge header steering the boot ROM's timing.</param>
    /// <exception cref="ArgumentNullException">Any argument is <see langword="null"/>.</exception>
    public TimerComponent(IInterruptController interrupts, IKey1 key1, MachineConfiguration configuration, CartridgeHeader header) {
        ArgumentNullException.ThrowIfNull(argument: interrupts);
        ArgumentNullException.ThrowIfNull(argument: key1);
        ArgumentNullException.ThrowIfNull(argument: configuration);
        ArgumentNullException.ThrowIfNull(argument: header);

        m_interrupts = interrupts;
        m_key1 = key1;

        if (!configuration.ExecutesBootRom) {
            m_counter = BootDivPrediction.Compute(
                header: header,
                model: configuration.Model
            );
        }
    }

    /// <inheritdoc/>
    public ushort DivCounter =>
        m_counter;
    /// <inheritdoc/>
    public ClockDomain Domain =>
        ClockDomain.Cpu;

    private void IncrementTima() {
        if (m_tima == 0xFF) {
            // Overflow: TIMA reads zero until the reload lands a few T-cycles later (modelled by the countdown).
            m_tima = 0x00;
            m_overflowCountdown = OverflowReloadDelay;
        } else {
            ++m_tima;
        }
    }
    private void SetCounter(ushort value) {
        m_counter = value;

        UpdateTimaInput();
    }
    // The single edge detector: TIMA advances on the 1→0 transition of the selected counter bit gated by the enable,
    // both captured in the cached input mask.
    private void UpdateTimaInput() {
        var input = ((m_counter & m_timaInputMask) != 0);

        if (
            m_lastTimaInput &&
            !input
        ) {
            IncrementTima();
        }

        m_lastTimaInput = input;
    }
    // The single counter bit that feeds the falling-edge detector when the timer is enabled, as a mask over the 16-bit
    // counter; zero when the timer is disabled, so a disabled timer always reads a low input. Folding the enable bit and
    // the TAC frequency select into one mask keeps the per-dot detector to a single AND. Rebuilt only when TAC changes.
    private void UpdateTimaInputMask() {
        var selectedBit = (m_tac & 0x03) switch {
            0 => 9,
            1 => 3,
            2 => 5,
            _ => 7,
        };

        m_timaInputMask = (((m_tac & ClockEnableBit) != 0)
            ? (ushort)(1 << selectedBit)
            : (ushort)0
        );
        m_periodShift = (selectedBit + 1);
    }

    /// <inheritdoc/>
    public void LoadState(StateReader reader) {
        TransferState(transfer: new StateLoadTransfer(reader: reader));

        // The input mask is derived from TAC, not part of the snapshot; rebuild it from the restored TAC.
        UpdateTimaInputMask();
    }
    /// <summary>Returns the T-cycles before the next TIMA overflow. A pending reload and the stop or
    /// speed-switch windows still require individual ticks. A disabled timer has no deadline.</summary>
    public int QuietCycles() {
        if (
            m_stopLatched ||
            m_switchBlockLatched ||
            m_key1.AreTimersBlocked ||
            (m_overflowCountdown > 0)
        ) {
            return 0;
        }

        if (m_timaInputMask == 0) {
            return int.MaxValue;
        }

        var phase = m_counter & ((m_timaInputMask << 1) - 1);

        // The (256 - TIMA)th falling edge starts the four-cycle reload window. Leave that edge to Tick.
        return (((0x100 - m_tima) << m_periodShift) - phase - 1);
    }
    /// <inheritdoc/>
    public byte ReadRegister(ushort address) =>
        address switch {
            MemoryMap.Divider => ((byte)(m_counter >> 8)),
            MemoryMap.TimerCounter => m_tima,
            MemoryMap.TimerModulo => m_tma,
            _ => ((byte)(~TacWritableMask | m_tac)),
        };
    /// <inheritdoc/>
    public void SaveState(StateWriter writer) =>
        TransferState(transfer: new StateSaveTransfer(writer: writer));

    private void TransferState<TTransfer>(TTransfer transfer) where TTransfer : struct, IStateTransfer {
        transfer.UInt16(value: ref m_counter);
        transfer.Byte(value: ref m_tima);
        transfer.Byte(value: ref m_tma);
        transfer.Byte(value: ref m_tac);
        transfer.Boolean(value: ref m_lastTimaInput);
        transfer.Int32(value: ref m_overflowCountdown);
        transfer.Boolean(value: ref m_reloadedThisCycle);
        transfer.Boolean(value: ref m_stopLatched);
        transfer.Boolean(value: ref m_switchBlockLatched);
    }

    /// <summary>Advances the counter by <paramref name="cycles"/> T-cycles that <see cref="QuietCycles"/> allowed:
    /// counting complete periods of the selected bit, including those that cross a DIV wrap.</summary>
    /// <param name="cycles">The T-cycles to absorb.</param>
    public void Skip(int cycles) {
        m_reloadedThisCycle = false;
        if (m_timaInputMask != 0) {
            var phase = m_counter & ((m_timaInputMask << 1) - 1);

            m_tima += ((byte)((phase + cycles) >> m_periodShift));
        }
        m_counter = ((ushort)(m_counter + cycles));
        m_lastTimaInput = ((m_counter & m_timaInputMask) != 0);
    }
    /// <inheritdoc/>
    public void Tick() {
        // Stop mode freezes the whole block after resetting DIV once on the way in.
        if (m_key1.IsStopped) {
            if (!m_stopLatched) {
                m_stopLatched = true;

                SetCounter(value: 0);
            }

            return;
        }

        m_stopLatched = false;

        // The speed switch's timer-block window freezes the counter; as it closes, DIV is reseeded — the counter's low
        // bits survive, pulse once, and collapse to zero, producing exactly the TIMA edge the hardware shows.
        if (m_key1.AreTimersBlocked) {
            m_switchBlockLatched = true;

            return;
        }

        if (m_switchBlockLatched) {
            m_switchBlockLatched = false;

            SetCounter(value: ((ushort)(m_counter & 0x000F)));
            SetCounter(value: ((ushort)(m_counter + 1)));
            SetCounter(value: 0);
        }

        // Complete a pending post-overflow reload before this T-cycle's counter step, so the reload lands on its own
        // cycle (the cycle a TIMA write must lose to and a TMA write is folded into).
        m_reloadedThisCycle = false;

        if (m_overflowCountdown > 0) {
            if (--m_overflowCountdown == 0) {
                m_tima = m_tma;
                m_reloadedThisCycle = true;

                m_interrupts.Request(kind: InterruptKind.Timer);
            }
        }

        SetCounter(value: ((ushort)(m_counter + 1)));
    }
    /// <inheritdoc/>
    public void WriteRegister(ushort address, byte value) {
        switch (address) {
            case MemoryMap.Divider:
                // Any write resets the whole counter; the falling edge that may produce clocks TIMA.
                SetCounter(value: 0);

                break;
            case MemoryMap.TimerCounter:
                // A write on the reload cycle loses to the reload; one inside the window before it cancels the pending
                // reload and its interrupt.
                if (!m_reloadedThisCycle) {
                    m_overflowCountdown = 0;
                    m_tima = value;
                }

                break;
            case MemoryMap.TimerModulo:
                m_tma = value;

                // TMA written on the reload cycle is the value TIMA was just reloaded with.
                if (m_reloadedThisCycle) {
                    m_tima = value;
                }

                break;
            default:
                m_tac = ((byte)(value & TacWritableMask));

                // Changing the enable bit or the selected frequency can drop the detector's input, clocking TIMA. The
                // input bit is fixed by TAC, so cache it here and the per-dot detector only has to mask the counter.
                UpdateTimaInputMask();
                UpdateTimaInput();

                break;
        }
    }
}
