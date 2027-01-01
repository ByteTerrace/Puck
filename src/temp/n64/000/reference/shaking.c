/* The thread that runs the motor of a pad, as it is, with stand-ins for the motor itself and for what the console counts time with. */
#include "types.h"
#include "f5_main_types.h"
#define osRecvMesg Shaking_Take
#define osSendMesg Shaking_Give
#define osMotorInit Shaking_Look
#define osMotorStop Shaking_Stop
#define motor_rumble_start Shaking_Start
#define vi_time_ratio_sample Shaking_Time
#define pad_record_entries Shaking_Entries
#define pad_type_entries Shaking_Types
#define pad_gate_open_flag Shaking_Gate
#define g_pad_motor_seq_id_counter Shaking_Count
#define pad_press_record_author_msgq Shaking_Queue
#define pad_motor_ramp_tick_all_channels_msgq Shaking_Queue2
#define ftoi_trunc Shaking_Cut
#define get_pad_record_active_flag Shaking_IsActive
#define pad_controllers_reset_all Shaking_Rest
#define pad_press_record_author Shaking_Press
#define pad_record_flags_clear_by_channel Shaking_Clear
#define sync_acquire_release_cycle Shaking_CallOff
#include "io/pad_event_daemon.c"
#undef osRecvMesg
PadMotorRecord Shaking_Entries[4];
PadStatusEntry Shaking_Types[4];
volatile u8 Shaking_Gate;
volatile s32 Shaking_Count, Shaking_Queue;
u8 Shaking_Queue2[0x18];
static int runs;
s32 Shaking_Cut(f32 x) { return (s32)x; }
s32 Shaking_Take(void *a, void *b, s32 c) { return 0; }
s32 Shaking_Give(void *a, void *b, s32 c) { return 0; }
s32 Shaking_Look(void *a, void *b, s32 c) { return 0; }
s32 Shaking_Stop(void *a) { runs = 0; return 0; }
s32 Shaking_Start(void *a) { runs = 1; return 0; }
f32 Shaking_Time(void) { return 16.666666f; }
static PadRampSpec ramps[13]; static u16 on[13][64], off[13][64]; static s32 prio, handle;
/* As craft_rumble_effects_init has it. */
void Shaking_Begin(u16 lasts, u16 steps, const u16 *firsts) {
    s32 i, j;
    for (i = 0; i < 4; i++) { Shaking_Entries[i].motor_active = 0; Shaking_Entries[i].motor_on = 0; Shaking_Entries[i].pad_ready = 1; Shaking_Types[i].type_byte = i ? 8 : 0; }
    prio = 0; handle = -1; runs = 0;
    for (i = 0; i < 13; i++) {
        f32 a = firsts[i], b = firsts[13 + i];
        ramps[i].duration = lasts; ramps[i].count = steps;
        F5_PTR_SET(ramps[i].motor_on_table, u16, on[i]); F5_PTR_SET(ramps[i].motor_off_table, u16, off[i]);
        for (j = 0; j < steps; j++) { on[i][j] = (u16)(u32)a; off[i][j] = (u16)(u32)b; a *= 1.1f; b *= 0.9f; }
    }
}
/* As craft_play_force_effect has it. */
void Shaking_Play(s32 effect) {
    if (effect < prio && get_pad_record_active_flag(0)) return;
    if (handle != -1) sync_acquire_release_cycle(handle);
    handle = pad_press_record_author(0, &ramps[effect]);
    if (handle != -1) prio = effect;
}
u32 Shaking_Tick(void) { pad_motor_ramp_tick_all_channels(); return runs | Shaking_Entries[0].motor_active << 1 | prio << 8; }
f32 Shaking_Left(void) { return Shaking_Entries[0].phase_timer; }
