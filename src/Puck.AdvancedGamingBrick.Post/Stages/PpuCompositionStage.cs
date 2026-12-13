namespace Puck.AdvancedGamingBrick.Post;

/// <summary>Checks layer ordering, transparency, window masks and effects against an independently sorted pixel model.</summary>
internal sealed class PpuCompositionStage : IPostStage<PostContext> {
    private static readonly ushort[] Colors = [0x801F, 0x03E0, 0x7C00, 0xFFFF, 0xC210, 0x2108];
    // The first eight lines use WIN0. The rest exercise whole-line composition, including forced
    // alpha with the selected effect off and a line with OBJ disabled after rendering sprites.
    private static readonly (ushort Display, ushort Mask, int Effect, bool SemiTransparent)[] Lines = [
        (0x3F00, 0x3F, 0, false),
        (0x3F00, 0x3E, 1, true),
        (0x3F00, 0x35, 2, false),
        (0x3F00, 0x2F, 3, true),
        (0x3F00, 0x1F, 0, false),
        (0x3F00, 0x22, 1, true),
        (0x3F00, 0x30, 2, false),
        (0x3F00, 0x20, 3, true),
        (0x1F00, 0x3F, 0, false),
        (0x1F00, 0x3F, 0, true),
        (0x0F00, 0x2F, 0, false),
    ];

    /// <inheritdoc/>
    public bool IsConcurrent => true;
    /// <inheritdoc/>
    public string Name => "ppu-composition";
    /// <inheritdoc/>
    public PostTier Tier => PostTier.A;

    private static AgbPpu BuildPpu(AgbScheduler scheduler, int priorities, int objectPriority) {
        var ppu = new AgbPpu(
            scheduler: scheduler,
            interrupts: new AgbInterruptController()
        );

        ppu.WriteRegister(
            offset: 0x40u,
            value: 240
        );
        ppu.WriteRegister(
            offset: 0x44u,
            value: 160
        );
        ppu.WriteRegister(
            offset: 0x52u,
            value: 0x0808
        );
        ppu.WriteRegister(
            offset: 0x54u,
            value: 16
        );
        ppu.WriteVideo(
            address: AgbAddresses.PaletteRam,
            value: Colors[5],
            width: 2
        );
        ppu.WriteVideo(
            address: 0x05000202u,
            value: Colors[4],
            width: 2
        );

        for (var background = 0; (background < 4); ++background) {
            ppu.WriteRegister(
                offset: ((uint)(8 + (background * 2))),
                value: ((ushort)(((28 + background) << 8) | (background << 2) | ((priorities >> (2 * background)) & 3)))
            );
            ppu.WriteVideo(
                address: (0x05000002u + (((uint)background) * 32u)),
                value: Colors[background],
                width: 2
            );

            for (var tile = 0; (tile < 2); ++tile) {
                for (var line = 0; (line < Lines.Length); line += 8) {
                    ppu.WriteVideo(
                        address: ((0x0600E000u + (((uint)background) * 0x800u)) + ((uint)(((line / 8) * 64) + (tile * 2)))),
                        value: ((uint)((background << 12) | tile)),
                        width: 2
                    );
                }

                for (var y = 0; (y < 8); ++y) {
                    for (var x = 0; (x < 8); x += 4) {
                        var pixels = 0u;

                        for (var lane = 0; (lane < 4); ++lane) {
                            pixels |= (((uint)(((((tile * 8) + x) + lane) >> background) & 1)) << (lane * 4));
                        }

                        ppu.WriteVideo(
                            address: ((AgbAddresses.VideoRam + (((uint)background) * 0x4000u))
                            + ((uint)(((tile * 32) + (y * 4)) + (x / 2)))),
                            value: pixels,
                            width: 2
                        );
                    }
                }
            }
        }

        for (var index = 1; (index < 128); ++index) {
            ppu.WriteVideo(
                address: (AgbAddresses.ObjectAttributeRam + (((uint)index) * 8u)),
                value: 0x0200,
                width: 2
            );
        }

        // A 16x8 OBJ with opaque pixels, redrawn at each tested scanline's Y coordinate.
        ppu.WriteVideo(
            address: 0x07000004u,
            value: (((uint)objectPriority) << 10),
            width: 2
        );

        for (var offset = 0u; (offset < 64u); offset += 2u) {
            ppu.WriteVideo(
                address: (AgbAddresses.ObjectTileRam + offset),
                value: 0x1111,
                width: 2
            );
        }

        return ppu;
    }
    private static uint ExpectedPixel(int priorities, int objectPriority, int visible, bool effectsAllowed, int effect, bool semiTransparent) {
        // Full sorting is intentionally independent of the renderer's scanline ordering and two-layer insertion.
        var layers = Enumerable.Range(
            count: 6,
            start: 0
        )
            .Where(predicate: id => ((id == 5) || ((visible & (1 << id)) != 0)))
            .OrderBy(keySelector: id => ((id == 5)
            ? 40
            : ((id == 4)
                ? (objectPriority * 8)
                : (((((priorities >> (id * 2)) & 3) * 8) + id) + 1))))
            .ToArray();
        var top = layers[0];
        var second = ((layers.Length > 1)
            ? layers[1]
            : 5
        );
        var alpha = (effectsAllowed && ((0x2A & (1 << second)) != 0)
            && (((top == 4) && semiTransparent) || ((effect == 1) && ((0x15 & (1 << top)) != 0))));
        var result = 0xFF000000u;

        for (var channel = 0; (channel < 3); ++channel) {
            var value = (Colors[top] >> (channel * 5)) & 31;

            if (alpha) {
                value = ((value + ((Colors[second] >> (channel * 5)) & 31)) / 2);
            } else if (
                effectsAllowed &&
                ((0x15 & (1 << top)) != 0)
            ) {
                value = effect switch { 2 => 31, 3 => 0, _ => value };
            }

            result |= (((uint)((value * 8) + (value / 4))) << ((2 - channel) * 8));
        }

        return result;
    }

    /// <inheritdoc/>
    public PostStageOutcome Run(PostContext context) {
        for (var priorities = 0; (priorities < 256); ++priorities) {
            for (var objectPriority = 0; (objectPriority < 4); ++objectPriority) {
                var scheduler = new AgbScheduler();
                var ppu = BuildPpu(
                    objectPriority: objectPriority,
                    priorities: priorities,
                    scheduler: scheduler
                );

                for (var variant = 0; (variant < Lines.Length); ++variant) {
                    var (display, mask, effect, semiTransparent) = Lines[variant];

                    ppu.WriteRegister(
                        offset: 0u,
                        value: display
                    );
                    ppu.WriteRegister(
                        offset: 0x48u,
                        value: mask
                    );
                    ppu.WriteRegister(
                        offset: 0x50u,
                        value: ((ushort)(((effect != 0) || semiTransparent) ? (0x2A15 | (effect << 6)) : 0))
                    );
                    ppu.WriteVideo(
                        address: AgbAddresses.ObjectAttributeRam,
                        value: ((uint)(0x4000 | variant | (semiTransparent
                        ? 0x400
                        : 0))),
                        width: 2
                    );
                    scheduler.Advance(cycles: 1232);

                    for (var x = 0; (x < 16); ++x) {
                        var expected = ExpectedPixel(
                            priorities: priorities,
                            objectPriority: objectPriority,
                            visible: (x | 0x10) & mask,
                            effectsAllowed: ((mask & 0x20) != 0),
                            effect: effect,
                            semiTransparent: semiTransparent
                        );
                        var actual = ppu.Framebuffer[((variant * 240) + x)];

                        if (actual != expected) {
                            return PostStageOutcome.Fail(detail:
                                $"priorities={priorities:X2}, OBJ={objectPriority}, variant={variant}, x={x}: {actual:X8} != {expected:X8}");
                        }
                    }
                }
            }
        }

        return PostStageOutcome.Pass(detail: "180224 pixels: all BG/OBJ priorities and BG transparency subsets with and without windows, alpha/brightness and semi-transparent OBJ");
    }
}
