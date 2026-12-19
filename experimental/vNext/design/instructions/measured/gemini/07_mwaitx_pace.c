#include "common.h"

#if !defined(_WIN32)
#include <errno.h>
#endif

#define N_WAITS 64

static alignas(64) uint64_t g_monitor_line[8];

static void os_sleep_1ms(void) {
#if defined(_WIN32)
    static uint32_t dummy = 0;
    uint32_t cmp = 0;
    WaitOnAddress(&dummy, &cmp, sizeof(dummy), 1);
#else
    struct timespec ts = {0, 1000000L};
    clock_nanosleep(CLOCK_MONOTONIC, 0, &ts, NULL);
#endif
}

static void pause_wait_cycles(uint64_t deadline) {
    while (rdtsc_u64() < deadline) {
        _mm_pause();
    }
}

#if defined(__GNUC__) || defined(__clang__)
__attribute__((target("mwaitx")))
#endif
static uint32_t mwaitx_wait_cycles(uint64_t deadline, uint32_t hint) {
    uint32_t wakeups = 0;
    for (;;) {
        uint64_t now = rdtsc_u64();
        if (now >= deadline) break;
        uint64_t rem = deadline - now;
        uint32_t max_cyc = (rem > 0xFFFFFFFFULL) ? 0xFFFFFFFFu : (uint32_t)rem;
        // ECX bit 1 enables EBX timeout in TSC cycles.
        __asm__ volatile(
            "monitorx\n\t"
            :
            : "a"(&g_monitor_line[0]), "c"(0u), "d"(0u)
            : "memory");
        __asm__ volatile(
            "mwaitx\n\t"
            :
            : "a"(hint), "b"(max_cyc), "c"(2u)
            : "memory");
        wakeups++;
    }
    return wakeups;
}

#if defined(__GNUC__) || defined(__clang__)
__attribute__((target("waitpkg")))
#endif
static uint32_t tpause_wait_cycles(uint64_t deadline, uint32_t ctrl) {
    uint32_t wakeups = 0;
    while (rdtsc_u64() < deadline) {
        __asm__ volatile("tpause %0"
                         :
                         : "r"(ctrl), "a"((uint32_t)deadline), "d"((uint32_t)(deadline >> 32))
                         : "cc");
        wakeups++;
    }
    return wakeups;
}

int main(void) {
    pin_core(0);
    print_cpu_brand();

    double tsc_ghz = calibrate_tsc_ghz();
    printf("Calibrated TSC frequency: %.3f GHz\n", tsc_ghz);

    const uint64_t targets_us[] = {50, 200, 500, 1000};
    double ov_os[N_WAITS], ov_pause[N_WAITS], ov_mw0[N_WAITS], ov_mwf[N_WAITS], ov_tp[N_WAITS];

    // Warm up OS timer slightly
    os_sleep_1ms();

    for (int ti = 0; ti < 4; ti++) {
        uint64_t target_ns = targets_us[ti] * 1000ULL;
        uint64_t target_cyc = (uint64_t)((double)target_ns * tsc_ghz);
        printf("--- Target wait: %llu us ---\n", (unsigned long long)targets_us[ti]);

        if (targets_us[ti] == 1000) {
            for (int i = 0; i < N_WAITS; i++) {
                uint64_t t0 = now_ns();
                os_sleep_1ms();
                uint64_t t1 = now_ns();
                ov_os[i] = ((double)(t1 - t0) - (double)target_ns) / 1000.0;
            }
            stats_report("OS wait (WaitOnAddress/nanosleep 1ms)", ov_os, N_WAITS, "us over");
        }

        for (int i = 0; i < N_WAITS; i++) {
            uint64_t t0 = now_ns();
            uint64_t d = rdtsc_u64() + target_cyc;
            pause_wait_cycles(d);
            uint64_t t1 = now_ns();
            ov_pause[i] = ((double)(t1 - t0) - (double)target_ns) / 1000.0;
        }
        stats_report("pause spin loop", ov_pause, N_WAITS, "us over");

        if (has_mwaitx()) {
            uint64_t wakes0 = 0, wakesf = 0;
            for (int i = 0; i < N_WAITS; i++) {
                uint64_t t0 = now_ns();
                uint64_t d = rdtsc_u64() + target_cyc;
                wakes0 += mwaitx_wait_cycles(d, 0x0u);
                uint64_t t1 = now_ns();
                ov_mw0[i] = ((double)(t1 - t0) - (double)target_ns) / 1000.0;
            }
            stats_report("monitorx+mwaitx (hint=0x0 C1)", ov_mw0, N_WAITS, "us over");
            printf("    avg wakeups/wait: %.2f\n", (double)wakes0 / N_WAITS);

            for (int i = 0; i < N_WAITS; i++) {
                uint64_t t0 = now_ns();
                uint64_t d = rdtsc_u64() + target_cyc;
                wakesf += mwaitx_wait_cycles(d, 0xF0u);
                uint64_t t1 = now_ns();
                ov_mwf[i] = ((double)(t1 - t0) - (double)target_ns) / 1000.0;
            }
            stats_report("monitorx+mwaitx (hint=0xF0 C0.1)", ov_mwf, N_WAITS, "us over");
            printf("    avg wakeups/wait: %.2f\n", (double)wakesf / N_WAITS);
        }

        if (has_waitpkg()) {
            uint64_t wakes = 0;
            for (int i = 0; i < N_WAITS; i++) {
                uint64_t t0 = now_ns();
                uint64_t d = rdtsc_u64() + target_cyc;
                wakes += tpause_wait_cycles(d, 0u);
                uint64_t t1 = now_ns();
                ov_tp[i] = ((double)(t1 - t0) - (double)target_ns) / 1000.0;
            }
            stats_report("tpause (ctrl=0 C0.2)", ov_tp, N_WAITS, "us over");
            printf("    avg wakeups/wait: %.2f\n", (double)wakes / N_WAITS);
        }
    }
    return 0;
}
