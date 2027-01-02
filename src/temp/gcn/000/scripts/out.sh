# out.sh: links the whole original with reference/outing
P=$(dirname $(dirname $(readlink -f $0))); cd /home/claude/projectpiki/pikmin2; to=$HOME/w/ref; here=$P/src/reference; O=$P/out/outing; mkdir -p $O
flags="--target=i386-unknown-openbsd -march=haswell -mfpmath=sse -O1 -g -w -fno-strict-return -fno-rtti -fno-exceptions -fno-builtin -fno-stack-protector -fno-pie -fno-strict-aliasing -fno-delete-null-pointer-checks -fno-threadsafe-statics -fwrapv -ffp-contract=on -ffunction-sections -fdata-sections -fms-compatibility -nostdinc -nostdinc++ -I$to/include -I$to/include/stl -DVERSION_GPVE01 -std=gnu++17 -Wno-register -fdelayed-template-parsing"
for f in outing disc system ways; do
  [ $O/$f.o -nt $here/outing/pilot.h ] && [ $O/$f.o -nt $here/outing/lines.h ] && [ $O/$f.o -nt $here/outing/$f.cpp ] && [ $O/$f.o -nt $here/runtime.cpp ] && continue
  p="-include $here/before.h"; [ $f = system ] && p=
  echo "clang++ $flags $p -I$here -c $here/outing/$f.cpp -o $O/$f.o"
done | xargs -P 3 -d '\n' -I{} sh -c '{} || exit 255' || exit 1
# The template by which drops and sprouts get their models forgets to give back what it made, and only its own compiler left that where the caller looks.
mkdir -p $O/include/Game; sed 's/^\tmModelMgr->createModel(item/\treturn mModelMgr->createModel(item/' $to/include/Game/itemMgr.h > $O/include/Game/itemMgr.h
for f in itemHoney itemPikihead; do [ -f $O/$f.o ] || echo "clang++ $flags -ferror-limit=0 -Wno-c++11-narrowing -include $here/before.h -I$O/include -I$here -Isrc/plugProjectKandoU -c $HOME/w/all/sources/$f.cpp -o $O/$f.o"; done | sed "s#-I$to/include -I#-I$O/include -I$to/include -I#" | xargs -P 3 -d '\n' -I{} sh -c '{} || exit 255' || exit 1
A=$HOME/w/all/objects
L=$(ls $A/*.o | grep "JSystem__J3D\|JSystem__JUtility__JUTNameTab\|JSystem__JUtility__JUTGamePad\|JSystem__JMath\|JSystem__JSupport\|KandoU\|NishimuraU\|YamashitaU\|MorimuraU__\(blackMan\|bomb\|egg\|enemyNest\|jigumo\|kingChappy\|miulin\|panModoki\|plants\|shijimiChou\|tamagoMushi\|testBase\|tyre\|umiMushi\|mrUtil\)\|sysCommonU\|sysGCU__camera\|sysGCU__graphics\|sysGCU__matMath\|sysGCU__modelMgr\|sysGCU__sysShape\|sysGCU__sysDraw\|sysGCU__sysMat\|sysGCU__light\|sysGCU__fog\|sysGCU__controller\|sysGCU__gameConfig\|sysGCU__modelEffect\|sysGCU__P2D" | grep -v "MapUnitGenerator_\|JSTObject")
M="$(ls $to/objects/*.c.o) $O/ways.o"
L="$O/itemHoney.o $O/itemPikihead.o $L"
S=$O/stubs.o; [ -f $S ] || { echo 'all_things: .long 0' > $O/stubs.s; clang --target=i386-unknown-openbsd -c $O/stubs.s -o $S; }
ld.lld -m elf_i386 -static -z muldefs --gc-sections -e _start --noinhibit-exec --error-limit=0 --warn-unresolved-symbols -o $O/first $O/outing.o $O/disc.o $O/system.o $L $M 2>&1 | grep -o "undefined symbol: .*" | sed 's/undefined symbol: //' | sort -u > $O/plain.txt
ld.lld -m elf_i386 -static -z muldefs --gc-sections -e _start --noinhibit-exec --error-limit=0 --no-demangle --warn-unresolved-symbols -o $O/first $O/outing.o $O/disc.o $O/system.o $L $M 2>&1 | grep -o "undefined symbol: .*" | sed 's/undefined symbol: //' | sort -u > $O/undefined.txt
python3 -I $here/outing/stubs.py $O/undefined.txt $here/outing/quiet.txt $O/stubs.s && clang --target=i386-unknown-openbsd -c $O/stubs.s -o $S || exit 1
ld.lld -m elf_i386 -static -z muldefs --gc-sections -e _start --error-limit=20 -o $O/outing $O/stubs.o $O/outing.o $O/disc.o $O/system.o $L $M 2>&1 | head -40
grep -v "^_Z\|^GX\|^GD\|^DC\|^OS" $O/undefined.txt | tr "\n" " "; echo
if [ "$COVER" ]; then
  clang++ $flags -I$here -c $here/outing/marks.cpp -o $O/marks.o
  C=$(for f in $L; do b=$(basename $f); [ -f ~/w/cover/objects/$b ] && echo ~/w/cover/objects/$b || echo $f; done)
  ld.lld -m elf_i386 -static -z muldefs --gc-sections -e _start --unresolved-symbols=ignore-all -o $O/covered $O/marks.o $O/stubs.o $O/outing.o $O/disc.o $O/system.o $C $M 2>&1 | head
fi
