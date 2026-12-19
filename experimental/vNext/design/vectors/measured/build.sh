#!/bin/sh
# Builds the forms of pieces.c and runs them: sh build.sh [directory for what it makes]. CC is clang (19.1.6 here) or gcc (13.3).
#   plain  the loops, one at a time     auto  the same loops, the compiler free to take them many at a time
#   by16, by32  by name                 v4    by32's source for AVX-512 at 32 bytes; runs only where the processor has it
set -e
cd "$(dirname "$0")"
out=${1:-../../../out/vectors}; mkdir -p "$out"; cc=${CC:-clang}
if $cc --version | grep -q clang; then one="-fno-vectorize -fno-slp-vectorize"; say="-Rpass=loop-vectorize -Rpass-missed=loop-vectorize"; else one="-fno-tree-vectorize"; say="-fopt-info-vec"; fi
make() { form=$1; shift; $cc -std=gnu17 -D_GNU_SOURCE -Wall -Wextra -Werror -c pieces.c -DFORM="$form" -o "$out/$form.o" "$@"; }
make plain -O2 -march=x86-64-v3 $one
make auto -O3 -march=x86-64-v3 $say 2>"$out/remarks.txt"
make by16 -O2 -march=x86-64-v3 -DW=16
make by32 -O2 -march=x86-64-v3 -DW=32
make v4 -O2 -march=x86-64-v4 -mavx512vbmi -mavx512vbmi2 -mprefer-vector-width=256 -DW=32 -DV4
$cc -std=gnu17 -D_GNU_SOURCE -O2 -march=x86-64-v3 -Wall -Wextra -Werror bench.c "$out"/plain.o "$out"/auto.o "$out"/by16.o "$out"/by32.o "$out"/v4.o -o "$out/pieces.exe"
"$out/pieces.exe"
