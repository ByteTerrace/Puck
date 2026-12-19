CC ?= clang
CFLAGS = -std=c17 -O2 -march=x86-64-v3 -fno-builtin-memcpy -fno-builtin-memcmp -fno-builtin-memset -fno-builtin-strlen -Wall -Wextra
LDFLAGS = -lpthread

BINS = 01_fixed_rne 02_range_fixed_simd 03_pool_run 04_delta_compact 05_fastmod_div \
       06_swar_bytes 07_mwaitx_pace 08_atomic16 09_spsc_ring 10_prefetch \
       11_morton3d 12_copy_nt_traps 13_spirv_hints

all: $(BINS)

%: %.c common.h
	$(CC) $(CFLAGS) $< -o $@ $(LDFLAGS)

run: all
	@for b in $(BINS); do echo "=== $$b ==="; ./$$b || exit 1; done

clean:
	rm -f $(BINS) plain.spv hints.spv
