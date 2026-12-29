0000000000014240 <run_sum>:
   14240:	mov    r8,QWORD PTR [rdi+0x10]
   14244:	mov    edi,DWORD PTR [rdi+0x20]
   14247:	test   edi,edi
   14249:	je     14361 <run_sum+0x121>
   1424f:	xor    edx,edx
   14251:	cmp    rdx,rdi
   14254:	mov    r9d,0x1
   1425a:	cmovb  r9,rdi
   1425e:	vmovdqu64 zmm0,ZMMWORD PTR [rip+0xffffffffffffc3f8]        # 10660 <write_time-0x9a0>
   14268:	mov    rsi,r9
   1426b:	and    rsi,0xfffffffffffffff8
   1426f:	vmovdqu64 zmm2,ZMMWORD PTR [rip+0xffffffffffffc3e7]        # 10660 <write_time-0x9a0>
   14279:	cmp    r9,0x8
   1427d:	jb     14299 <run_sum+0x59>
   1427f:	xor    ecx,ecx
   14281:	vmovdqu64 zmm1,ZMMWORD PTR [r8+rcx*8]
   14288:	vpaddq zmm0,zmm0,zmm1
   1428e:	add    rcx,0x8
   14292:	cmp    rcx,rsi
   14295:	jb     14281 <run_sum+0x41>
   14297:	jmp    1429b <run_sum+0x5b>
   14299:	xor    ecx,ecx
   1429b:	mov    rsi,r9
   1429e:	sub    rsi,rcx
   142a1:	mov    esi,esi
   142a3:	mov    edx,0x1
   142a8:	shlx   rdi,rdx,rsi
   142ad:	sub    rdi,0x1
   142b1:	cmp    rsi,0x40
   142b5:	mov    rsi,rdi
   142b8:	mov    rdx,0xffffffffffffffff
   142bf:	cmovae rsi,rdx
   142c3:	lea    rcx,[r8+rcx*8]
   142c7:	kmovq  k1,rsi
   142cc:	vmovdqu64 zmm1{k1}{z},ZMMWORD PTR [rcx]
   142d2:	kmovq  k1,rsi
   142d7:	vpblendmq zmm1{k1},zmm2,zmm1
   142dd:	vpaddq zmm0,zmm0,zmm1
   142e3:	vmovq  rcx,xmm0
   142e8:	vpextrq rsi,xmm0,0x1
   142ee:	add    rcx,rsi
   142f1:	vextracti32x4 xmm14,zmm0,0x1
   142f8:	vmovq  rsi,xmm14
   142fd:	add    rcx,rsi
   14300:	vextracti32x4 xmm14,zmm0,0x1
   14307:	vpextrq rsi,xmm14,0x1
   1430d:	add    rcx,rsi
   14310:	vextracti32x4 xmm14,zmm0,0x2
   14317:	vmovq  rsi,xmm14
   1431c:	add    rcx,rsi
   1431f:	vextracti32x4 xmm14,zmm0,0x2
   14326:	vpextrq rsi,xmm14,0x1
   1432c:	add    rcx,rsi
   1432f:	vextracti32x4 xmm14,zmm0,0x3
   14336:	vmovq  rsi,xmm14
   1433b:	add    rcx,rsi
   1433e:	vextracti32x4 xmm14,zmm0,0x3
   14345:	vpextrq rsi,xmm14,0x1
   1434b:	lea    rax,[rcx+rsi*1]
   1434f:	ret
   14350:	lea    rcx,[rsi+0x1]
   14354:	add    rax,QWORD PTR [r8+rsi*8]
   14358:	cmp    rcx,rdi
   1435b:	mov    rsi,rcx
   1435e:	jb     14350 <run_sum+0x110>
   14360:	ret
   14361:	xor    eax,eax
   14363:	ret
