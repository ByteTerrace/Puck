#!/usr/bin/env bash
# Run beside the downloaded release/ and trial/ artifacts, outside any checkout.
set -euo pipefail
landing=${1:?expected the version of a landing}
case $2 in
  linux) platform=linux-x64; suffix=; tar=tar ;;
  windows) platform=win-x64; suffix=.exe; tar=/c/Windows/System32/tar.exe ;;
  *) exit 2 ;;
esac
checker="trial/puckc-release$suffix"
chmod +x "$checker"
mv release/puckc-release.txt list.txt
[[ $("$checker" name list.txt) == "$landing" ]]
grep -Fx 'channel preview' list.txt
"$checker" check list.txt download release
mkdir installed work
"$tar" -xf "release/puckc-$landing-$platform.tar" -C installed
"$checker" check list.txt "$platform" "installed/puckc-$landing"

puckc="$PWD/installed/puckc-$landing/puckc$suffix"
cp -R trial/cells trial/outside work
cd work
"$puckc" link outside/turned.puck --platform "$2" --out-file "turned$suffix"
printf 'one\ntwo\n' > lines.txt
"./turned$suffix" lines.txt turned.txt
printf 'two\none\n' | cmp - turned.txt
"$puckc" check cells
"$puckc" run cells --headless --ticks 60
"$puckc" ask Lists.push_all
"$puckc" explain T011
"$puckc" help language
if [[ -e "../installed/puckc-$landing/out" ]]; then
  echo '::warning::puckc writes into the folder that it is installed in'
fi
