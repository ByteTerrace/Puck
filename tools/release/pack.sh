#!/usr/bin/env bash
# Run in a fresh checkout after building editors/vscode/puck.vsix and out/tools/puckc-release.
set -euo pipefail
landing=${1:?expected the version of a landing}
number="(0|[1-9][0-9]{0,8})"
[[ $landing =~ ^$number\.$number\.$number$ ]]
mkdir out/tree out/release
mkdir out/tree/{all,download,linux-x64,win-x64}
# ask and page follow src/node to the whole engine, and the program of the compiler names trials: all of tests goes along.
# Experiments (src/temp) stay out.
git archive HEAD -- LICENSE.md ACKNOWLEDGMENTS.md src ":(exclude)src/temp" explain spec/lang.md spec/arithmetic.md tests |
  tar -xf - -C out/tree/all
git archive HEAD:bootstrap/seed -- puckc | tar -xf - -C out/tree/linux-x64
git archive HEAD:bootstrap/seed -- puckc.exe | tar -xf - -C out/tree/win-x64
cp editors/vscode/puck.vsix out/tree/download/

# No runner clock, user, umask or directory order in either archive.
time=$(git show -s --format=%ct HEAD)
for platform in linux-x64 win-x64; do
  folder="out/stage/$platform/puckc-$landing"
  mkdir -p "$folder"
  cp -R out/tree/all/. "out/tree/$platform/." "$folder"
  tar --create --file "out/tree/download/puckc-$landing-$platform.tar" --format=ustar --sort=name \
    --mtime="@$time" --owner=0 --group=0 --numeric-owner --mode=u=rwX,go=rX \
    --directory "out/stage/$platform" "puckc-$landing"
done
out/tools/puckc-release write preview "$landing" out/tree out/release/puckc-release.txt
mv out/tree/download/* out/release/
echo
(cd out/release && sha256sum -- * | sed 's/^/    /')
