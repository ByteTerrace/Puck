# blo_ref.sh: builds the original's flat screens (J2D) with src/reference/screens.cpp, as out/blo/reference
P=$(dirname $(dirname $(readlink -f $0))); R=/home/claude/projectpiki/pikmin2; to=$HOME/w/ref; here=$P/src/reference; O=$P/out/blo; mkdir -p $O/objects
[ $O/include/types.h -nt $here/blo_headers.py ] || python3 -I $here/blo_headers.py $to/include $O $R/src || exit 1; touch $O/include/types.h
flags="--target=i386-unknown-openbsd -march=haswell -mfpmath=sse -O1 -g -w -Wno-c++11-narrowing -fno-strict-return -fno-rtti -fno-exceptions -fno-builtin -fno-stack-protector -fno-pie -fno-strict-aliasing -fno-delete-null-pointer-checks -fno-threadsafe-statics -fwrapv -ffp-contract=on -ffunction-sections -fdata-sections -fms-compatibility -nostdinc -nostdinc++ -I$O/include -I$O/include/stl -DVERSION_GPVE01 -std=gnu++17 -Wno-register -fdelayed-template-parsing"
cd $R
for f in $here/screens.cpp $here/runtime.cpp $here/pairs.cpp $O/sources/J2DScreen.cpp $O/sources/J2DManage.cpp $O/sources/J2DPrint.cpp $(ls src/JSystem/J2D/*.cpp | grep -v "BloSaver\|J2DScreen\|J2DManage\|J2DPrint") \
  src/JSystem/JUtility/{JUTFont,JUTResFont,JUTTexture,JUTPalette,JUTNameTab,JUTResource}.cpp $(ls src/JSystem/JSupport/*.cpp); do
  o=$O/objects/$(basename $f).o; [ $o -nt $f ] && [ $o -nt $here/blo_headers.py ] && [ $o -nt $here/draws.h ] && continue
  p="-include $here/before.h"; case $f in *runtime.cpp|*pairs.cpp) p=;; esac
  echo "clang++ $flags $p -I$here -c $f -o $o"
done | xargs -P 3 -d '\n' -I{} sh -c '{} || exit 255' || exit 1
M=src/Dolphin/MSL_C/MSL_Common
for f in strtoul ctype; do [ -f $O/objects/$f.c.o ] || clang --target=i386-unknown-openbsd -O1 -w -fno-builtin -fno-stack-protector -fno-pie -fwrapv -nostdinc -I$to/include -I$to/include/stl -DVERSION_GPVE01 -c $M/$f.c -o $O/objects/$f.c.o || exit 1; done
L="$(ls $O/objects/*.o) $(ls $to/objects/*.c.o)"
ld.lld -m elf_i386 -static -z muldefs --gc-sections -e _start --noinhibit-exec --error-limit=0 --no-demangle --warn-unresolved-symbols -o $O/first $L 2>&1 | grep -o "undefined symbol: .*" | sed 's/undefined symbol: //' | sort -u > $O/undefined.txt
(echo .text; while read n; do echo ".globl $n"; echo "$n:"; done < $O/undefined.txt; echo " xor %eax, %eax"; echo " ret") > $O/stubs.s; clang --target=i386-unknown-openbsd -c $O/stubs.s -o $O/stubs.obj
ld.lld -m elf_i386 -static -z muldefs --gc-sections -e _start --error-limit=20 -o $O/reference $L $O/stubs.obj; c++filt < $O/undefined.txt | grep -v "^GX\|^DC\|^OS" | tr '\n' ';'; echo
