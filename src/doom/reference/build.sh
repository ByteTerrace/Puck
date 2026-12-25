#!/bin/sh
# Builds the simulation of the released Doom source for WebAssembly with Emscripten, and has it write a digest of each
# tic of eleven demos. Usage, from any folder:
#
#     sh build.sh <an empty folder>
#
# It needs emcc, node, curl, unzip, tar and sha256sum, fetches four files by their addresses, and checks each of them.
# Everything goes into that folder. What it says at the end is what is to be sent back.
set -eu
here=$(cd "$(dirname "$0")" && pwd)
mkdir -p "$1"; cd "$1"

commit=a77dfb96cb91780ca334d0d4cfd86957558007e0
get() { [ -f "$2" ] || curl -fsSL --max-time 600 -o "$2" "$1"; }
check() { echo "$1  $2" | sha256sum -c -; }

# The source. A packed file from there can differ from day to day, so its files are checked and not itself.
get "https://codeload.github.com/id-Software/DOOM/zip/$commit" source.zip
[ -d "DOOM-$commit" ] || unzip -q source.zip
source="$PWD/DOOM-$commit/linuxdoom-1.10"
(cd "$source" && sha256sum --quiet -c "$here/sources.sha256")
echo "the source is that of $commit"

# The data files, which are free to pass on: the shareware 1.9 as Debian has it, and Freedoom 0.13.0.
get "http://deb.debian.org/debian/pool/non-free/d/doom-wad-shareware/doom-wad-shareware_1.9.fixed.orig.tar.gz" shareware.tar.gz
check e02c8b5e01be7373d4c53f82556118e2aaaf8f83fa2af5eee1efadf9c55c4eb1 shareware.tar.gz
tar xzf shareware.tar.gz && cp doom-wad-shareware-1.9.fixed/doom1.wad doom1.wad
check 1d7d43be501e67d927e415e0b8f3e29c3bf33075e859721816f652a526cac771 doom1.wad
get "https://github.com/freedoom/freedoom/releases/download/v0.13.0/freedoom-0.13.0.zip" freedoom.zip
check 3f9b264f3e3ce503b4fb7f6bdcb1f419d93c7b546f4df3e874dd878db9688f59 freedoom.zip
unzip -qoj freedoom.zip freedoom-0.13.0/freedoom1.wad freedoom-0.13.0/freedoom2.wad
check 7323bcc168c5a45ff10749b339960e98314740a734c30d4b9f3337001f9e703d freedoom1.wad
check a8772e088847032510d97ba2312406a6998f21cbab44d4ff10696faa9c0ecd4b freedoom2.wad

# The language is that of the time. A sum that overflows goes around, as it did, and no compiler may guess what a
# pointer cannot be. What modern compilers refuse without need is let through.
flags="-std=gnu89 -O1 -g -fwrapv -fno-strict-aliasing -fno-delete-null-pointer-checks -DNORMALUNIX -DLINUX -w
  -Wno-implicit-int -Wno-implicit-function-declaration -Wno-int-conversion -Wno-incompatible-pointer-types
  -Wno-incompatible-function-pointer-types -Wno-return-type -Wno-return-mismatch"
mkdir -p objects
for file in $(sed -n 's/.*  \(.*\)\.c$/\1/p' "$here/sources.sha256"); do
  more=""; [ "$file" = info ] && more="-include $here/info_prototypes.h"
  [ "$file" = w_wad ] && more="-include $here/own_strupr.h"
  emcc $flags $more -c "$source/$file.c" -o "objects/$file.o"
done
emcc $flags -I "$source" -c "$here/reference.c" -o objects/reference.o
emcc -g objects/*.o -o reference.cjs -sNODERAWFS=1 -sEXIT_RUNTIME=1 -sINITIAL_MEMORY=268435456 -sSTACK_SIZE=16777216
emcc --version | head -1

mkdir -p states
for run in doom1:1 doom1:2 doom1:3 freedoom1:1 freedoom1:2 freedoom1:3 freedoom1:4 freedoom2:1 freedoom2:2 freedoom2:3 freedoom2:4; do
  data=${run%:*}; demo=DEMO${run#*:}
  node reference.cjs "$data.wad" "$demo" 2> "states/$data-$demo.errors" | grep -E '^([0-9]+ [0-9a-f]{8} |end |error )' > "states/$data-$demo.txt" || true
done
(cd states && sha256sum *.txt) > states.sha256
if cmp -s states.sha256 "$here/states.sha256"; then
  echo "all eleven are as expected"
else
  echo "send back these files, whole:"
  diff "$here/states.sha256" states.sha256 | sed -n "s|^> .*  |$PWD/states/|p"
fi
