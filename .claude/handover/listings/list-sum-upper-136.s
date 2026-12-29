0000000000013c80 <run_sum>:
   13c80:	mov    r8,QWORD PTR [rdi+0x10]
   13c84:	mov    edi,DWORD PTR [rdi+0x20]
   13c87:	test   edi,edi
   13c89:	je     13d97 <run_sum+0x117>
   13c8f:	xor    edx,edx
   13c91:	cmp    rdx,rdi
   13c94:	mov    r9d,0x1
   13c9a:	cmovb  r9,rdi
   13c9e:	vxorps xmm0,xmm0,xmm0
   13ca2:	mov    rsi,r9
   13ca5:	and    rsi,0xfffffffffffffff8
   13ca9:	vxorps xmm2,xmm2,xmm2
   13cad:	cmp    r9,0x8
   13cb1:	jb     13cd8 <run_sum+0x58>
   13cb3:	xor    ecx,ecx
   13cb5:	nop    DWORD PTR [rax+rax*1+0x0]
   13cbd:	nop    DWORD PTR [rax]
   13cc0:	vmovdqu64 zmm1,ZMMWORD PTR [r8+rcx*8]
   13cc7:	vpaddq zmm0,zmm0,zmm1
   13ccd:	add    rcx,0x8
   13cd1:	cmp    rcx,rsi
   13cd4:	jb     13cc0 <run_sum+0x40>
   13cd6:	jmp    13cda <run_sum+0x5a>
   13cd8:	xor    ecx,ecx
   13cda:	mov    rsi,r9
   13cdd:	sub    rsi,rcx
   13ce0:	mov    esi,esi
   13ce2:	mov    rdx,0xffffffffffffffff
   13ce9:	bzhi   rdi,rdx,rsi
   13cee:	cmp    rsi,0x40
   13cf2:	mov    rsi,rdi
   13cf5:	cmovae rsi,rdx
   13cf9:	lea    rcx,[r8+rcx*8]
   13cfd:	kmovq  k1,rsi
   13d02:	vmovdqu64 zmm1{k1}{z},ZMMWORD PTR [rcx]
   13d08:	kmovq  k1,rsi
   13d0d:	vpblendmq zmm1{k1},zmm2,zmm1
   13d13:	vpaddq zmm0,zmm0,zmm1
   13d19:	vmovq  rcx,xmm0
   13d1e:	vpextrq rsi,xmm0,0x1
   13d24:	add    rcx,rsi
   13d27:	vextracti32x4 xmm14,zmm0,0x1
   13d2e:	vmovq  rsi,xmm14
   13d33:	add    rcx,rsi
   13d36:	vextracti32x4 xmm14,zmm0,0x1
   13d3d:	vpextrq rsi,xmm14,0x1
   13d43:	add    rcx,rsi
   13d46:	vextracti32x4 xmm14,zmm0,0x2
   13d4d:	vmovq  rsi,xmm14
   13d52:	add    rcx,rsi
   13d55:	vextracti32x4 xmm14,zmm0,0x2
   13d5c:	vpextrq rsi,xmm14,0x1
   13d62:	add    rcx,rsi
   13d65:	vextracti32x4 xmm14,zmm0,0x3
   13d6c:	vmovq  rsi,xmm14
   13d71:	add    rcx,rsi
   13d74:	vextracti32x4 xmm14,zmm0,0x3
   13d7b:	vpextrq rsi,xmm14,0x1
   13d81:	lea    rax,[rcx+rsi*1]
   13d85:	ret
   13d86:	lea    rcx,[rsi+0x1]
   13d8a:	add    rax,QWORD PTR [r8+rsi*8]
   13d8e:	cmp    rcx,rdi
   13d91:	mov    rsi,rcx
   13d94:	jb     13d86 <run_sum+0x106>
   13d96:	ret
   13d97:	xor    eax,eax
   13d99:	ret
