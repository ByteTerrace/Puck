.intel_syntax noprefix
.text
.globl f
.type f,@function
.p2align 6
f:
  mov    r8,QWORD PTR [rdi+0x10]
  mov    edi,DWORD PTR [rdi+0x20]
  test   edi,edi
  je L13d97
  xor    edx,edx
  cmp    rdx,rdi
  mov    r9d,0x1
  cmovb  r9,rdi
  vxorps xmm0,xmm0,xmm0
  mov    rsi,r9
  and    rsi,0xfffffffffffffff8
  vxorps xmm2,xmm2,xmm2
  cmp    r9,0x8
  jb L13cd8
  xor    ecx,ecx
.p2align 6
L13cc0:
  vmovdqu64 zmm1,ZMMWORD PTR [r8+rcx*8]
  vpaddq zmm0,zmm0,zmm1
  add    rcx,0x8
  cmp    rcx,rsi
  jb L13cc0
  jmp L13cda
L13cd8:
  xor    ecx,ecx
L13cda:
  mov    rsi,r9
  sub    rsi,rcx
  mov    esi,esi
  mov    rdx,0xffffffffffffffff
  bzhi   rdi,rdx,rsi
  cmp    rsi,0x40
  mov    rsi,rdi
  cmovae rsi,rdx
  lea    rcx,[r8+rcx*8]
  kmovq  k1,rsi
  vmovdqu64 zmm1{k1}{z},ZMMWORD PTR [rcx]
  kmovq  k1,rsi
  vpblendmq zmm1{k1},zmm2,zmm1
  vpaddq zmm0,zmm0,zmm1
  vmovq  rcx,xmm0
  vpextrq rsi,xmm0,0x1
  add    rcx,rsi
  vextracti32x4 xmm14,zmm0,0x1
  vmovq  rsi,xmm14
  add    rcx,rsi
  vextracti32x4 xmm14,zmm0,0x1
  vpextrq rsi,xmm14,0x1
  add    rcx,rsi
  vextracti32x4 xmm14,zmm0,0x2
  vmovq  rsi,xmm14
  add    rcx,rsi
  vextracti32x4 xmm14,zmm0,0x2
  vpextrq rsi,xmm14,0x1
  add    rcx,rsi
  vextracti32x4 xmm14,zmm0,0x3
  vmovq  rsi,xmm14
  add    rcx,rsi
  vextracti32x4 xmm14,zmm0,0x3
  vpextrq rsi,xmm14,0x1
  lea    rax,[rcx+rsi*1]
  ret
L13d86:
  lea    rcx,[rsi+0x1]
  add    rax,QWORD PTR [r8+rsi*8]
  cmp    rcx,rdi
  mov    rsi,rcx
  jb L13d86
  ret
L13d97:
  xor    eax,eax
  ret
.section .note.GNU-stack,"",@progbits
