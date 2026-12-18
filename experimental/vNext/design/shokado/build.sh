#!/bin/sh
set -eu
cd out
gcc -std=c11 -O2 -DNDEBUG -fPIC -shared -I. -Isrc/src/lib/shokado -Isrc/src/bin \
    ../library.c src/src/bin/skd_host.c ../bridge.c -o libprobe.so
