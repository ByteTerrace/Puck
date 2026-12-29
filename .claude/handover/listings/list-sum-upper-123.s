0000000000014c40 <run_sum>:
   14c40:	mov    r8,QWORD PTR [rdi+0x10]
   14c44:	mov    edi,DWORD PTR [rdi+0x20]
   14c47:	test   edi,edi
   14c49:	je     14d72 <run_sum+0x132>
   14c4f:	xor    edx,edx
   14c51:	cmp    rdx,rdi
   14c54:	mov    r9d,0x1
   14c5a:	cmovb  r9,rdi
   14c5e:	vxorps xmm0,xmm0,xmm0
   14c62:	mov    rdi,r9
   14c65:	and    rdi,0xfffffffffffffff8
   14c69:	vxorps xmm2,xmm2,xmm2
   14c6d:	cmp    r9,0x8
   14c71:	jb     14c9d <run_sum+0x5d>
   14c73:	xor    ecx,ecx
   14c75:	nop    DWORD PTR [rax+rax*1+0x0]
   14c7d:	nop    DWORD PTR [rax]
   14c80:	xor    esi,esi
   14c82:	add    rsi,rcx
   14c85:	vmovdqu64 zmm1,ZMMWORD PTR [r8+rsi*8]
   14c8c:	vpaddq zmm0,zmm0,zmm1
   14c92:	add    rcx,0x8
   14c96:	cmp    rcx,rdi
   14c99:	jb     14c80 <run_sum+0x40>
   14c9b:	jmp    14c9f <run_sum+0x5f>
   14c9d:	xor    ecx,ecx
   14c9f:	mov    rsi,r9
   14ca2:	sub    rsi,rcx
   14ca5:	mov    esi,esi
   14ca7:	mov    edx,0x1
   14cac:	shlx   rdi,rdx,rsi
   14cb1:	sub    rdi,0x1
   14cb5:	cmp    rsi,0x40
   14cb9:	mov    rsi,rdi
   14cbc:	mov    rdx,0xffffffffffffffff
   14cc3:	cmovae rsi,rdx
   14cc7:	xor    edi,edi
   14cc9:	add    rcx,0x0
   14ccd:	lea    rcx,[r8+rcx*8]
   14cd1:	kmovq  k1,rsi
   14cd6:	vmovdqu64 zmm1{k1}{z},ZMMWORD PTR [rcx]
   14cdc:	kmovq  k1,rsi
   14ce1:	vpblendmq zmm1{k1},zmm2,zmm1
   14ce7:	vpaddq zmm0,zmm0,zmm1
   14ced:	add    rdi,r9
   14cf0:	vmovq  rcx,xmm0
   14cf5:	add    rcx,0x0
   14cf9:	vpextrq rsi,xmm0,0x1
   14cff:	add    rcx,rsi
   14d02:	vextracti32x4 xmm14,zmm0,0x1
   14d09:	vmovq  rsi,xmm14
   14d0e:	add    rcx,rsi
   14d11:	vextracti32x4 xmm14,zmm0,0x1
   14d18:	vpextrq rsi,xmm14,0x1
   14d1e:	add    rcx,rsi
   14d21:	vextracti32x4 xmm14,zmm0,0x2
   14d28:	vmovq  rsi,xmm14
   14d2d:	add    rcx,rsi
   14d30:	vextracti32x4 xmm14,zmm0,0x2
   14d37:	vpextrq rsi,xmm14,0x1
   14d3d:	add    rcx,rsi
   14d40:	vextracti32x4 xmm14,zmm0,0x3
   14d47:	vmovq  rsi,xmm14
   14d4c:	add    rcx,rsi
   14d4f:	vextracti32x4 xmm14,zmm0,0x3
   14d56:	vpextrq rsi,xmm14,0x1
   14d5c:	lea    rax,[rcx+rsi*1]
   14d60:	ret
   14d61:	lea    rcx,[rsi+0x1]
   14d65:	add    rax,QWORD PTR [r8+rsi*8]
   14d69:	cmp    rcx,rdi
   14d6c:	mov    rsi,rcx
   14d6f:	jb     14d61 <run_sum+0x121>
   14d71:	ret
   14d72:	xor    eax,eax
   14d74:	ret
