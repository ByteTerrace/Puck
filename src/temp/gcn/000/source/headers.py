# headers.py <checkout of pikmin2> <folder>: its headers, with the few changes that clang needs, and with a link for each
# name whose capitals only the original's system took for the same.
import os,re,shutil,sys
O,D=sys.argv[1:3]
shutil.rmtree(D,ignore_errors=True); shutil.copytree(O+'/include',D)
def sub(f,*rs):
    p=f'{D}/{f}'; s=open(p,encoding='utf-8',errors='surrogateescape').read()
    for a,b in rs:
        n=len(re.findall(a,s,re.M)); 
        if n==0: print('nothing to change',f,a)
        s=re.sub(a,b,s,flags=re.M)
    open(p,'w',encoding='utf-8',errors='surrogateescape').write(s)
sub('JSystem/JMath.h',(r'^f32 TSinCosTable<',r'template <> inline f32 TSinCosTable<'))
sub('Matrixf.h',(r'^inline void Vector3f::operator\*=',r'template <> inline void Vector3f::operator*='))
sub('Game/StateMachine.h',(r'T::StateType\* state = static_cast<T::StateType\*>',r'typename T::StateType* state = static_cast<typename T::StateType*>'))
sub('PowerPC_EABI_Support/MSL_C++/MSL_Common/Include/msl_memory.h',(r'^class (__uninitialized_copy_helper)',r'struct \1'),)
sub('PSSystem/PSSystemIF.h',(r'return new \((\w+), 0\) SeqSound;',r'return (JAISequence*)new (\1, 0) SeqSound;'))
sub('JSystem/JAudio/JAI/JAISe.h',(r'seq->mState >=',r'((JAISound*)seq)->mState >='))
sub('Vector3.h',(r'^typedef Vector3<int> Vector3i;',r'''typedef Vector3<int> Vector3i;
template <> void Vector3f::read(Stream&);
template <> void Vector3f::write(Stream&);
template <> Vector3f Vector3f::zero;'''))
sub('Game/itemMgr.h',(r'\(this, createModelCallback\)',r'(this, &FixedSizeItemMgr<T>::createModelCallback)'))
sub('Dolphin/__start.h',(r'^u16 Pad3Button : PAD3_BUTTON_ADDR;',r'static u16 Pad3Button;'))
# numbers in the game's files begin with the highest byte, and here memory doesn't
sub('stream.h',(r'return mEndian != STREAM_BIG_ENDIAN;',r'return mEndian == STREAM_BIG_ENDIAN;'))
# two sources need the same
S=D+'/../sources'; os.makedirs(S,exist_ok=True)
def source(f,a,b):
    s=open(f'{O}/src/{f}',encoding='utf-8').read(); assert re.search(a,s,re.M|re.S)
    open(f'{S}/{os.path.basename(f)}','w',encoding='utf-8').write(re.sub(a,b,s,flags=re.M|re.S))
source('JSystem/JMath/JMATrigonometric.cpp',r'^f32 TAtanTable<',r'template <> f32 TAtanTable<')
source('sysCommonU/sysMath.cpp',r'^(Vector3f Vector3f::zero|void Vector3f::)',r'template <> \1')
t=open(f'{S}/sysMath.cpp').read(); assert 'return reg_f0 * x;' in t; open(f'{S}/sysMath.cpp','w').write(t.replace('return reg_f0 * x;','return guessed_root(x);'))
# the console leaves the angle in its register, and the source doesn't say it
for name in ('asin','log10'):
    f=f'{O}/src/Dolphin/MSL_C/MSL_Common_Embedded/Math/Double_precision/w_{name}.c'; t=open(f).read()
    a=re.search(r'f64 '+name+r'\(f64 (\w+)\)',t).group(1)
    t=t.replace(f'extern f64 __ieee754_{name}()',f'extern f64 __ieee754_{name}(f64)').replace(f'__ieee754_{name}();',f'__ieee754_{name}({a});')
    open(f'{S}/w_{name}.c','w').write(t)
# a member's address with the name of its struct, and a case with a variable of its own in brackets
source('plugProjectKandoU/creature.cpp',r'\(this, &resolveOneColl\)',r'(this, &Creature::resolveOneColl)')
source('plugProjectKandoU/pelletMgr.cpp',r'\(this, &createModelCallback\)',r'(this, &BasePelletMgr::createModelCallback)')
source('plugProjectKandoU/pikiMgr.cpp',r'\(this, createModelCallback\)',r'(this, &PikiMgr::createModelCallback)')
source('plugProjectYamashitaU/enemyBase.cpp',r'(case ENEMYSTONE_FX_SIZE_(?:LARGE|SMALL):)(.*?break;)',r'\1 {\2 }')
# the original's compiler puts the table of functions behind the first members of a struct, and this line counts on that
t=open(f'{S}/enemyBase.cpp').read(); b='static_cast<CreatureProperty*>(mParms)->'; assert b in t
open(f'{S}/enemyBase.cpp','w').write(t.replace(b,'static_cast<EnemyParmsBase*>(mParms)->mCreatureProps.'))
source('plugProjectYamashitaU/kochappyState.cpp',r'case 2:(.*?break;)',r'case 2: {\1 }')
source('plugProjectKandoU/navi.cpp',r'\(this, applyDopeSmoke\)',r'(this, &Navi::applyDopeSmoke)')
source('plugProjectKandoU/cellPyramid.cpp',r'case 3:\n(\s*SweepCallback callback;.*?break;)',r'case 3: {\n\1 }')
source('plugProjectKandoU/aiPrimitives.cpp',r'case Game::PATHFIND_MakePath:(.*?)case Game::PATHFIND_Start:(.*?)case Game::PATHFIND_Busy:',
       r'case Game::PATHFIND_MakePath: {\1} case Game::PATHFIND_Start: {\2} case Game::PATHFIND_Busy:')
# cases with variables of their own in brackets
def cased(m): return re.sub(r'(?ms)^\tcase (COLLTYPE_SPHERE|COLLTYPE_TUBE|COLLTYPE_TUBETREE):\n(?!\tcase)(.*?^\t\tbreak;)',lambda c:f'\tcase {c[1]}: {{\n'+('\t\tVector3f crossProd;\n' if 'crossProd = axisCross' in c[2] else '')+c[2]+' }',m[0])
source('plugProjectKandoU/collinfo.cpp',r'^void CollPart::(calcStickLocal|calcPoseMatrix)\(.*?^\}\n',cased)
# names of other case, which the original's system took for the same
low={}
for r,ds,fs in os.walk(D):
    for f in fs:
        p=os.path.relpath(os.path.join(r,f),D); low[p.lower()]=p
inc=re.compile(rb'^\s*#\s*include\s*["<]([^">]+)[">]',re.M); need=set()
for top in (D,O+'/src'):
    for r,ds,fs in os.walk(top):
        for f in fs:
            if f.endswith(('.h','.cpp','.c')):
                for m in inc.findall(open(os.path.join(r,f),'rb').read()): need.add(m.decode())
for n in sorted(need):
    n=os.path.normpath(n)
    for base in ('','stl/'):
        if os.path.exists(f'{D}/{base}{n}'): break
    else:
        for base in ('','stl/'):
            if (base+n).lower() in low:
                t=f'{D}/{base}{n}'; os.makedirs(os.path.dirname(t),exist_ok=True); os.symlink(f'{D}/{low[(base+n).lower()]}',t); break
