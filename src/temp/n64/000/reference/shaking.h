/* Shakes of the pad, asked for at random, and whether the motor runs at each look. */
void Shaking_Begin(u16 lasts, u16 steps, const u16 *firsts); void Shaking_Play(s32 effect); u32 Shaking_Tick(void); f32 Shaking_Left(void);
static void shakes(void) {
    u16 firsts[26]; u32 kind = draw(); int i;
    for (i = 0; i < 26; i++) firsts[i] = draw() % (kind & 1 ? 80 : 400);
    Shaking_Begin(kind & 2 ? 250 : kind >> 8 & 0xFFF, 1 + (kind >> 20) % 40, firsts);
    for (i = 0; i < 96; i++) {
        u32 how = draw(), now;
        if ((how & 15) == 0) Shaking_Play((how >> 4) % 13);
        now = Shaking_Tick(); fold(now); if (now & 2) fold_float(Shaking_Left());
    }
}
