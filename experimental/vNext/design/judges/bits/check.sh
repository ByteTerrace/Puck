#!/bin/bash
# Every check of the judge, from experimental/vNext in Git Bash: the laws, the cpu lists, the views to 70, the plants,
# the proofs for every length and their plants. Prints all bad=0 when each passes. About 40 minutes on a laptop.
cd "$(dirname "$0")/../../.." || exit 1
L=bootstrap/Laws/bin/Release/net11.0/Puck.Laws.exe; P="dotnet bootstrap/Compiler/bin/Release/net11.0/puckc.dll"
bad=0; dotnet build vNext.slnx -c Release -v q 2>&1 | tail -3
$P check src/std || bad=1; $P check worlds src/std || bad=1; $P format src/std --check || bad=1
for l in $($L --list | tr -d '\r' | grep -v -- '-new$'); do r=$($L --law $l 2>&1 | grep "^pass\|^FAIL"); echo "$r" | cut -c1-300; case "$r" in pass*) ;; *) bad=1;; esac; done
export VNEXT=$(cygpath -m "$PWD")
rm -rf out/bits-h out/cpu-h
dotnet build design/judges/bits/bits.csproj -c Release -v q -o out/bits-h 2>&1 | grep -E " error" && bad=1
dotnet build design/judges/bits/cpu/cpu.csproj -c Release -v q -o out/cpu-h 2>&1 | grep -E " error" && bad=1
for l in instructions views refused; do r=$(dotnet out/cpu-h/cpu.dll design/judges/bits/cpu/$l.txt 2>&1 | tail -1); echo "$r"; echo "$r" | grep -q " 0 differ" || bad=1; done
r=$(dotnet out/bits-h/bits.dll deposits plants caller most=40000000 2>&1 | tail -1); echo "deposits: $r"; echo "$r" | grep -q "all as expected" || bad=1
r=$(dotnet out/bits-h/bits.dll views 70 2>&1); echo "$r" | tail -3; [ $(echo "$r" | grep -c " 0 wrong") -eq 2 ] || bad=1; echo "$r" | grep -q " 0 differ" || bad=1
for a in drop front=rsp front=spill front=past dir=out/plant-len; do r=$(dotnet out/bits-h/bits.dll views 12 $a 2>&1 | grep "^Views"); echo "$a: $r" | tr "\n" " "; echo; [ $(echo "$r" | grep -c " 0 wrong") -eq 2 ] && bad=1; done
r=$(dotnet out/bits-h/bits.dll views every 2>&1); echo "$r" | grep -E "right for|: \("; [ $(echo "$r" | grep -c "right for every length") -eq 2 ] || bad=1
for a in loop-store loop-read; do r=$(dotnet out/bits-h/bits.dll views every copy front=$a 2>&1 | grep -E "Views.copy: [a-z(]" | grep -v holds | tail -1); echo "$a: $r"; echo "$r" | grep -q "touches memory outside" || bad=1; done
for p in strong weak; do r=$(dotnet out/bits-h/bits.dll views every $p 2>&1); echo "$p: $(echo "$r" | grep -E 'Views\.(equal|copy): (\(|right)' | tr '\n' ' ')"; echo "$r" | grep -q "right for every length" && bad=1; done
echo "all bad=$bad"
echo "all bad=$bad"; exit $bad
