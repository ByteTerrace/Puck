# blo_headers.py <headers of build.sh> <folder>: the few headers that flat screens (J2D) need otherwise on a PC, and their sources
# with what clang doesn't take settled: what is written to the graphics chip goes to a function, a colour is one word with red on
# top, and the processor's own instructions for curves are written out.
import os,re,shutil,sys
a,to=sys.argv[1:3]; src=sys.argv[3]
# All headers, since a header finds the others beside those that it came through.
shutil.copytree(a,f'{to}/include',dirs_exist_ok=True)
def copy(name,f):
    t=f(open(f'{a}/{name}',encoding='utf-8').read()); p=f'{to}/include/{name}'; os.makedirs(os.path.dirname(p),exist_ok=True); open(p,'w',encoding='utf-8').write(t)
def sub(x,y,t,n=1):
    assert re.search(x,t,re.S),x; return re.sub(x,lambda m:y,t,count=n,flags=re.S)
copy('Dolphin/GX/GXTypes.h',lambda t:sub(r'typedef struct _GXColor \{\s*u8 r, g, b, a;','typedef struct _GXColor {\n\tu8 a, b, g, r;',t))
copy('JSystem/JUtility/TColor.h',lambda t:sub(r'\*\(GXColor\*\)&r = gxColor','*(GXColor*)this = gxColor',t))
copy('JSystem/J2D/J2DGXColorS10.h',lambda t:sub(r'\(GXColorS10\)\* this = \(GXColorS10\)other;','*(GXColorS10*)this = *(const GXColorS10*)&other;',t))
# What a cast gives stands for the thing itself only with the original's compiler.
copy('efx2d/Arg.h',lambda t:sub(r'\(Vector2f\)\(\*this\) = vec','(Vector2f&)(*this) = vec',t))
pipe='''void to_chip(unsigned);
template <class T, unsigned mask> struct ChipWord {
	void operator=(T v) { unsigned w = 0; __builtin_memcpy(&w, &v, sizeof(T) < 4 ? sizeof(T) : 4); to_chip((T)0.5 && w == 0x80000000u ? 0 : w & mask); }
};
struct PPCWGPipe {
	ChipWord<::u8, 255> u8; ChipWord<::s8, 255> s8; ChipWord<::u16, 65535> u16; ChipWord<::s16, 65535> s16;
	ChipWord<::u32, ~0u> u32; ChipWord<::s32, ~0u> s32; ChipWord<::f32, ~0u> f32;
};
extern PPCWGPipe chip;
'''
def fifo(t):
    t=sub(r'typedef union \{.*?\} PPCWGPipe;','} extern "C++" {\n'+pipe+'} extern "C" {',t)
    return sub(r'#define GXWGFifo \(.*?\n','#define GXWGFifo chip\n',t)
copy('Dolphin/GX/GXFifo.h',fifo)
def cut(kind,least,most):
    return f'{{\n\treturn inF != inF || inF <= {least}.0f ? {least} : inF >= {most}.0f ? {most} : ({kind})(int)inF;\n}}'
def fast(t):
    for k,l,m in (('s16',-32768,32767),('u8',0,255)):
        t=sub(r'static inline %s __OSf32to%s\(register f32 inF\)\s*\{.*?\n\}'%(k,k),f'static inline {k} __OSf32to{k}(f32 inF)\n'+cut(k,l,m),t)
    return t
copy('Dolphin/OS/OSFastCast.h',fast)
curve='''inline f32 JMAHermiteInterpolation(f32 p1, f32 p2, f32 p3, f32 p4, f32 p5, f32 p6, f32 p7)
{
	f32 a = p1 - p2, t = a / (p5 - p2), q = t * t, c = t + t, d = q - t, e = p3 - p6;
	f32 f = __builtin_fmaf(c, d, -q);
	f32 g = __builtin_fmaf(p4, d, p4);
	f = __builtin_fmaf(f, e, p3);
	g = __builtin_fmaf(p7, d, g);
	g = __builtin_fmaf(t, p4, -g);
	return -__builtin_fmaf(a, g, -f);
}
'''
copy('JSystem/JMath.h',lambda t:sub(r'inline f32 JMAHermiteInterpolation\(.*?\n\}\n',curve,t))
short='''inline f32 J2DHermiteInterpolation<s16>(f32 p1, s16* p2, s16* p3, s16* p4, s16* p5, s16* p6, s16* p7)
{
	f32 f2 = *p2, f0 = *p5, f7 = *p3, f5 = f0 - f2, f6 = *p6, f3 = p1 - f2;
	f0     = *p7;
	f32 f4 = f6 - f7, out = *p4;
	f3 = f3 / f5;
	f0 = __builtin_fmaf(f0, f5, f7);
	f2 = f3 * f3;
	f4 = -__builtin_fmaf(f5, out, -f4);
	f0 = f0 - f6;
	f0 = f0 - f4;
	f0 = f2 * f0;
	out = __builtin_fmaf(f5, out, f0);
	out = __builtin_fmaf(out, f3, f7);
	out = __builtin_fmaf(f4, f2, out);
	return out - f0;
}
'''
copy('JSystem/J2D/J2DAnm.h',lambda t:sub(r'inline f32 J2DHermiteInterpolation<s16>\(register.*?\n\}\n',short,t))
os.makedirs(f'{to}/sources',exist_ok=True)
def source(name,*l):
    t=open(f'{src}/{name}',encoding='utf-8').read()
    for x,y in l: t=sub(x,y,t,0)
    open(f'{to}/sources/'+os.path.basename(name),'w',encoding='utf-8').write(t)
source('JSystem/J2D/J2DScreen.cpp',(r'buffer\[0x14\] << 0x18 \| buffer\[0x15\] << 0x10 \| buffer\[0x16\] << 8 \| buffer\[0x17\]','*(u32*)(buffer + 0x14)'),
  (r'\tprivate_set\(stream, flags, nullptr\);','\treturn private_set(stream, flags, nullptr);'))
source('JSystem/J2D/J2DManage.cpp',(r'int refIdx = ref','int refIdx, nameIdx; refIdx = ref'),(r'int nameIdx = 0;','nameIdx = 0;'),(r'\n\tcase 4:','\n\tcase 4: {'),(r'\n\tdefault:','\n\t}\n\tdefault:'))
def printed(t):
    return t
source('JSystem/J2D/J2DPrint.cpp',(r's16 width = mActiveFontWidth;','s16 width; width = mActiveFontWidth;'),(r'\ts32 width = getNumberS32','\ts32 width; width = getNumberS32'),
  (r'f32 height = getNumberF32','f32 height; height = getNumberF32'),(r'PowerPC_EABI_Support\\MSL_C\\MSL_Common\\','PowerPC_EABI_Support/MSL_C/MSL_Common/'))
