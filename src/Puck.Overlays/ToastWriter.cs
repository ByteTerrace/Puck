using Puck.Maths;

namespace Puck.Overlays;

/// <summary>
/// The toast writer: renders the latest <see cref="IOverlaySource{OverlayToastFrame}"/> echo as a transient Tier-1 chip
/// (mid-right) — scrim-chip fill, the glow's ring + halo and a state rail in the result's color, an inset icon
/// square, and the message WORD-WRAPPED across up to <see cref="MaxMessageLines"/> lines, the chip growing
/// vertically to hold them. Expires on the CONTENT tick after the authored hold with a trailing
/// <c>dur.med</c> opacity-only fade (text never translates — motion stays calm per the token spec). Pure record
/// emission; no GPU types.
/// </summary>
/// <remarks>A rejection's REASON is the actionable half of the message, so the chip wraps rather than clipping at
/// one line. Past <see cref="MaxMessageChars"/> × <see cref="MaxMessageLines"/> the tail drops — the whole text
/// always survives on stderr and in the console panel.</remarks>
public sealed class ToastWriter {
    /// <summary>The maximum toast badge length, also used to reserve the overlay's text words.</summary>
    public const int LabelChars = Puck.Abstractions.Text.ToastBadgeCapacity.Characters;
    /// <summary>The characters one wrapped line holds.</summary>
    public const int MaxMessageChars = 44;
    /// <summary>The wrapped lines the chip grows to.</summary>
    public const int MaxMessageLines = 4;

    private readonly IOverlaySource<OverlayToastFrame> m_source;
    private readonly OverlayThemeStore m_theme;

    private ulong m_firstTicks;
    private int m_sequenceSeen;

    /// <summary>Initializes a new instance of the <see cref="ToastWriter"/> class.</summary>
    /// <param name="source">The toast snapshot source.</param>
    /// <param name="theme">The live resolved theme.</param>
    /// <exception cref="ArgumentNullException"><paramref name="source"/> or <paramref name="theme"/> is
    /// <see langword="null"/>.</exception>
    public ToastWriter(IOverlaySource<OverlayToastFrame> source, OverlayThemeStore theme) {
        ArgumentNullException.ThrowIfNull(argument: source);
        ArgumentNullException.ThrowIfNull(argument: theme);

        m_source = source;
        m_theme = theme;
    }

    // The message's first-line length (a multi-line echo shows its head; no substring allocation).
    private static int FirstLineLength(string text) {
        var newline = text.AsSpan().IndexOfAny(
            value0: '\r',
            value1: '\n'
        );

        return ((newline >= 0)
            ? newline
            : text.Length
        );
    }
    // Greedy word wrap into at most `lines.Length` ranges of MaxMessageChars: break at the last space that fits,
    // hard-break a token longer than a line. Returns the line count; the tail past the last line is dropped.
    private static int Wrap(ReadOnlySpan<char> text, Span<Range> lines) {
        var count = 0;
        var start = 0;

        while (
            (start < text.Length) &&
            (count < lines.Length)
        ) {
            var remaining = (text.Length - start);

            if (remaining <= MaxMessageChars) {
                lines[count++] = new Range(
                    start: start,
                    end: text.Length
                );

                return count;
            }

            var window = text.Slice(
                length: (MaxMessageChars + 1),
                start: start
            );
            var space = window.LastIndexOf(value: ' ');
            var take = ((space > 0)
                ? space
                : MaxMessageChars
            );

            lines[count++] = new Range(
                end: (start + take),
                start: start
            );
            start += take;

            while (
                (start < text.Length) &&
                (text[start] == ' ')
            ) {
                start++;
            }
        }

        return count;
    }

    /// <summary>Emits this frame's toast, when one is live and the toast style has a height: a style whose least
    /// height is zero (or the unpublished <see cref="OverlayThemeValues.Zero"/>) shows no toast; every echo still
    /// reaches stderr and the console panel.</summary>
    /// <param name="builder">The frame builder.</param>
    /// <param name="renderTicks">The frame's presented time (<c>FrameContext.PresentedTicks</c>), which never moves back and
    /// keeps moving while the simulation is paused.</param>
    public void Emit(OverlayFrameBuilder builder, ulong renderTicks) {
        ArgumentNullException.ThrowIfNull(argument: builder);

        var theme = m_theme.Current;
        var toastStyle = theme.Styles.Toast;
        if (
            (toastStyle.MinHeight <= 0f) ||
            (toastStyle.HoldTicks == 0) ||
            !m_source.TrySnapshot(frame: out var toast) ||
            (toast.Message.Length == 0)
        ) {
            return;
        }

        if (toast.Sequence != m_sequenceSeen) {
            m_sequenceSeen = toast.Sequence;
            m_firstTicks = renderTicks;
        }

        var age = (renderTicks - m_firstTicks);

        if (age >= toastStyle.HoldTicks) {
            return;
        }

        var fadeTicks = ((ulong)((theme.Motion.DurMed / 1000f) * FixedTickConversion.TicksPerSecond));

        // Opacity-only exit: full until the trailing dur.med window, then a linear fade.
        var remaining = (toastStyle.HoldTicks - age);
        var alpha = ((remaining >= fadeTicks)
            ? 1f
            : ((fadeTicks == 0UL)
                ? 0f
                : (((float)remaining) / fadeTicks)
        ));
        var stateRole = (toast.IsError
            ? OverlayColorRole.Danger
            : OverlayColorRole.Positive
        );
        var monoCell = OverlayFrameBuilder.CellHeight(sizePx: theme.Type.MonoSize);
        var microCell = OverlayFrameBuilder.CellHeight(sizePx: theme.Type.MicroSize);
        var message = toast.Message.AsSpan(
            start: 0,
            length: FirstLineLength(text: toast.Message)
        );
        Span<Range> wrapped = stackalloc Range[MaxMessageLines];
        var lineCount = Wrap(
            lines: wrapped,
            text: message
        );
        var messageChars = 0;

        for (var index = 0; (index < lineCount); index++) {
            var (_, length) = wrapped[index].GetOffsetAndLength(length: message.Length);

            messageChars = Math.Max(
                val1: messageChars,
                val2: length
            );
        }

        var label = (toast.IsError ? toastStyle.ErrorLabel : toastStyle.OkLabel) ?? string.Empty;
        var labelWidth = builder.TextWidth(cellHeight: microCell, chars: Math.Min(LabelChars, label.Length));
        var iconHeight = label.Length == 0 ? 0f : MathF.Max(toastStyle.IconSize, microCell);
        var iconWidth = iconHeight > 0f ? MathF.Max(toastStyle.IconSize, labelWidth) : 0f;
        var badgeSpace = iconWidth > 0f ? iconWidth + theme.Space.Space2 : 0f;
        var textHeight = (lineCount * monoCell);
        var panelHeight = MathF.Max(
            x: toastStyle.MinHeight,
            y: (MathF.Max(textHeight, iconHeight) + (2f * theme.Space.Space2))
        );
        var panelWidth = (((theme.Space.Space3 + badgeSpace) + builder.TextWidth(
            cellHeight: monoCell,
            chars: messageChars
        )) + theme.Space.Space3);
        var x = ((builder.Width - panelWidth) - theme.Space.Space8);
        var y = ((builder.Height * 0.5f) - (panelHeight * 0.5f));

        builder.WritePanel(
            alpha: alpha,
            bandHeight: 0f,
            h: panelHeight,
            ringRole: stateRole,
            style: OverlayPanelStyle.Chip,
            titleBand: false,
            w: panelWidth,
            x: x,
            y: y
        );
        // The state rail hugging the left edge, inset past the corner radius.
        builder.WriteRect(
            alpha: alpha,
            h: (panelHeight - (2f * theme.Radius.Radius2)),
            radius: 0f,
            role: stateRole,
            w: toastStyle.RailWidth,
            x: x,
            y: (y + theme.Radius.Radius2)
        );

        var iconX = (x + theme.Space.Space3);
        var iconY = (y + ((panelHeight - iconHeight) * 0.5f));

        if (iconWidth > 0f) {
            builder.WriteRect(
                alpha: alpha,
                h: iconHeight,
                radius: theme.Radius.Radius1,
                role: OverlayColorRole.SurfaceInset,
                w: iconWidth,
                x: iconX,
                y: iconY
            );

            builder.WriteText(
                alpha: alpha,
                cellHeight: microCell,
                maxChars: LabelChars,
                role: stateRole,
                text: label,
                x: (iconX + ((iconWidth - labelWidth) * 0.5f)),
                y: (iconY + ((iconHeight - microCell) * 0.5f))
            );
        }
        var textX = (iconX + badgeSpace);
        var textY = (y + ((panelHeight - textHeight) * 0.5f));

        for (var index = 0; (index < lineCount); index++) {
            builder.WriteText(
                alpha: alpha,
                cellHeight: monoCell,
                maxChars: MaxMessageChars,
                role: OverlayColorRole.TextPrimary,
                text: message[wrapped[index]],
                x: textX,
                y: (textY + (index * monoCell))
            );
        }
    }
}
