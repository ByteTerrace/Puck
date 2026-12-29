0000000000014240 <run_sum>:
   14240:	mov    r8,QWORD PTR [rdi+0x10]
   14244:	mov    edi,DWORD PTR [rdi+0x20]
   14247:	test   edi,edi
   14249:	je     14358 <run_sum+0x118>
   1424f:	xor    edx,edx
   14251:	cmp    rdx,rdi
   14254:	mov    r9d,0x1
   1425a:	cmovb  r9,rdi
   1425e:	vmovdqu64 zmm0,ZMMWORD PTR [rip+0xffffffffffffc3a8]        # 10610 <write_time-0x9f0>
   14268:	mov    rsi,r9
   1426b:	and    rsi,0xfffffffffffffff8
   1426f:	vmovdqu64 zmm2,ZMMWORD PTR [rip+0xffffffffffffc397]        # 10610 <write_time-0x9f0>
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
   142a3:	mov    rdx,0xffffffffffffffff
   142aa:	bzhi   rdi,rdx,rsi
   142af:	cmp    rsi,0x40
   142b3:	mov    rsi,rdi
   142b6:	cmovae rsi,rdx
   142ba:	lea    rcx,[r8+rcx*8]
   142be:	kmovq  k1,rsi
   142c3:	vmovdqu64 zmm1{k1}{z},ZMMWORD PTR [rcx]
   142c9:	kmovq  k1,rsi
   142ce:	vpblendmq zmm1{k1},zmm2,zmm1
   142d4:	vpaddq zmm0,zmm0,zmm1
   142da:	vmovq  rcx,xmm0
   142df:	vpextrq rsi,xmm0,0x1
   142e5:	add    rcx,rsi
   142e8:	vextracti32x4 xmm14,zmm0,0x1
   142ef:	vmovq  rsi,xmm14
   142f4:	add    rcx,rsi
   142f7:	vextracti32x4 xmm14,zmm0,0x1
   142fe:	vpextrq rsi,xmm14,0x1
   14304:	add    rcx,rsi
   14307:	vextracti32x4 xmm14,zmm0,0x2
   1430e:	vmovq  rsi,xmm14
   14313:	add    rcx,rsi
   14316:	vextracti32x4 xmm14,zmm0,0x2
   1431d:	vpextrq rsi,xmm14,0x1
   14323:	add    rcx,rsi
   14326:	vextracti32x4 xmm14,zmm0,0x3
   1432d:	vmovq  rsi,xmm14
   14332:	add    rcx,rsi
   14335:	vextracti32x4 xmm14,zmm0,0x3
   1433c:	vpextrq rsi,xmm14,0x1
   14342:	lea    rax,[rcx+rsi*1]
   14346:	ret
   14347:	lea    rcx,[rsi+0x1]
   1434b:	add    rax,QWORD PTR [r8+rsi*8]
   1434f:	cmp    rcx,rdi
   14352:	mov    rsi,rcx
   14355:	jb     14347 <run_sum+0x107>
   14357:	ret
   14358:	xor    eax,eax
   1435a:	ret
