# que_ref.sh: builds the original's questions whether to leave and its pause menu with src/reference/questions.cpp, as out/blo/questions; after blo_ref.sh
P=$(dirname $(dirname $(readlink -f $0))); R=/home/claude/projectpiki/pikmin2; to=$HOME/w/ref; here=$P/src/reference; O=$P/out/blo; bash $P/sh/blo_ref.sh > /dev/null || exit 1; mkdir -p $O/question_objects $O/question_sources
flags="$(grep '^flags=' $P/sh/blo_ref.sh | sed 's/^flags="//; s/"$//' | sed "s#\$O#$O#g")"
cd $R; U=src/plugProjectOgawaU
for f in $here/questions.cpp $U/{ogObjAnaDemo,ogObjSMenuBase,ogObjSMenuPauseDoukutu,ogScreen,ogSE,DispMemberBase}.cpp \
  src/sysGCU/P2DScreen.cpp src/sysGCU/screenObj.cpp; do
  # What clang doesn't take is settled in the copies of ~/w/mend.py.
  m=$HOME/w/all/sources/$(basename $f); d=$(dirname $f); [ -f $m ] && f=$m
  # Names of up to eight letters are numbers for the original's compiler alone.
  case $f in $here/*) ;; *) c=$O/question_sources/$(basename $f); [ $c -nt $f ] || perl -pe "s/'([^'\\\\\\n]{5,8})'/'0x'.unpack('H*',\$1).'ULL'/ge" $f > $c; f=$c;; esac
  o=$O/question_objects/$(basename $f).o; [ $o -nt $f ] && [ $o -nt $here/blo_headers.py ] && [ $o -nt $here/screens.cpp ] && continue
  echo "clang++ $flags -include $here/before.h -I$here -I$d -c $f -o $o"
done | xargs -P 3 -d '\n' -I{} sh -c '{} || exit 255' || exit 1
L="$(ls $O/question_objects/*.o) $(ls $O/objects/*.o | grep -v screens.cpp.o) $(ls $HOME/w/all/objects/*.o | grep 'sysGCU__graphics\|JSystem__JMath\|__node.cpp') $(ls $to/objects/*.c.o)"
ld.lld -m elf_i386 -static -z muldefs --gc-sections -e _start --noinhibit-exec --error-limit=0 --no-demangle --warn-unresolved-symbols -o $O/first $L 2>&1 | grep -o "undefined symbol: .*" | sed 's/undefined symbol: //' | sort -u > $O/question_undefined.txt
(echo .text; while read n; do echo ".globl $n"; echo "$n:"; done < $O/question_undefined.txt; echo " xor %eax, %eax"; echo " ret") > $O/question_stubs.s; clang --target=i386-unknown-openbsd -c $O/question_stubs.s -o $O/question_stubs.obj
ld.lld -m elf_i386 -static -z muldefs --gc-sections -e _start --error-limit=20 -o $O/questions $L $O/question_stubs.obj; c++filt < $O/question_undefined.txt | grep -v "^GX\|^DC\|^OS" | tr '\n' ';'; echo
