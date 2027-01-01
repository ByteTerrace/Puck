/* What each file of the original sees first: the console processor's own instructions, in C++. */
#ifndef BEFORE_H
#define BEFORE_H
#include "math.h"
#include "string.h"
/* sqrt.h of the original has these as machine code for one compiler. The estimate stays as the processor gives it, with
   up to 26 digits, and is rounded once, with the product. */
#define _SQRT_H
inline f32 guessed_root(f32 x) { return (f32)(__frsqrte(x) * (f64)x); }
inline f32 sqrtf(const f32& input) { return input > 0.0f ? guessed_root(input) : input; }
inline f32 sqrtfInPlace(f32& value) { if (value > 0.0f) value = guessed_root(value); return value; }
inline f32 sqrtfClamped(f32 value) { return value > 0.0f ? sqrtf(value) : 0.0f; }
#undef __cntlzw
inline int __cntlzw(u32 x) { return x ? __builtin_clz(x) : 32; }
#endif
