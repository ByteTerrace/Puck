0000000000019340 <Maps.place_of'6d4712a81858ede1>:
   19340:	push   rbp
   19341:	mov    rbp,rsp
   19344:	push   rbx
   19345:	push   r12
   19347:	push   r13
   19349:	sub    rsp,0x38
   1934d:	mov    rax,rsi
   19350:	mov    rbx,QWORD PTR [rdi]
   19353:	mov    r12d,DWORD PTR [rdi+0x10]
   19357:	mov    r13,QWORD PTR [rdi+0x18]
   1935b:	mov    rcx,QWORD PTR [rdi+0x20]
   1935f:	mov    rsi,QWORD PTR [rdi+0x30]
   19363:	lea    r11,[rcx-0x1]
   19367:	test   r11,r11
   1936a:	jl     1946c <Maps.place_of'6d4712a81858ede1+0x12c>
   19370:	xor    rsi,rax
   19373:	movabs r9,0x9e3779b97f4a7c15
   1937d:	mov    rdx,rsi
   19380:	mulx   rdi,rsi,r9
   19385:	mov    edi,edi
   19387:	crc32  rdi,rsi
   1938d:	shl    rdi,0x20
   19391:	xor    rdi,rsi
   19394:	mov    r8,rdi
   19397:	shr    r8,0x21
   1939b:	lzcnt  rsi,rcx
   193a0:	and    rsi,0x1f
   193a4:	shrx   rsi,r8,rsi
   193a9:	lea    rdx,[rcx+rsi*1]
   193ad:	cmp    rsi,rdx
   193b0:	jae    1946c <Maps.place_of'6d4712a81858ede1+0x12c>
   193b6:	mov    r10,rdi
   193b9:	shr    r10,0x20
   193bd:	mov    rcx,r11
   193c0:	and    rcx,rsi
   193c3:	mov    rdi,QWORD PTR [r13+rcx*8+0x0]
   193c8:	test   rdi,rdi
   193cb:	jne    193d8 <Maps.place_of'6d4712a81858ede1+0x98>
   193cd:	xor    esi,esi
   193cf:	xor    edi,edi
   193d1:	mov    ecx,0x1
   193d6:	jmp    19453 <Maps.place_of'6d4712a81858ede1+0x113>
   193d8:	add    rsi,0x1
   193dc:	mov    rcx,rdi
   193df:	shr    rcx,0x20
   193e3:	cmp    rsi,rdx
   193e6:	setb   r8b
   193ea:	movzx  r8d,r8b
   193ee:	cmp    r10,rcx
   193f1:	jne    19442 <Maps.place_of'6d4712a81858ede1+0x102>
   193f3:	mov    ecx,edi
   193f5:	add    ecx,0xffffffff
   193f8:	cmp    ecx,r12d
   193fb:	jae    1947b <Maps.place_of'6d4712a81858ede1+0x13b>
   193fd:	shl    rcx,0x1
   19401:	mov    r9,QWORD PTR [rbx+rcx*8]
   19405:	cmp    rax,r9
   19408:	sete   cl
   1940b:	movzx  ecx,cl
   1940e:	test   ecx,ecx
   19410:	mov    QWORD PTR [rbp-0x28],rax
   19414:	mov    eax,0x0
   19419:	cmovne rsi,rax
   1941d:	mov    rax,QWORD PTR [rbp-0x28]
   19421:	mov    QWORD PTR [rbp-0x28],rax
   19425:	mov    eax,0x0
   1942a:	cmove  rdi,rax
   1942e:	mov    rax,QWORD PTR [rbp-0x28]
   19432:	cmp    rax,r9
   19435:	setne  r9b
   19439:	movzx  r9d,r9b
   1943d:	and    r8d,r9d
   19440:	jmp    19446 <Maps.place_of'6d4712a81858ede1+0x106>
   19442:	xor    edi,edi
   19444:	xor    ecx,ecx
   19446:	test   r8d,r8d
   19449:	jne    193bd <Maps.place_of'6d4712a81858ede1+0x7d>
   1944f:	test   ecx,ecx
   19451:	je     1946c <Maps.place_of'6d4712a81858ede1+0x12c>
   19453:	mov    ecx,edi
   19455:	add    ecx,0xffffffff
   19458:	xor    ebx,ebx
   1945a:	test   rdi,rdi
   1945d:	mov    rax,rcx
   19460:	cmove  rax,rbx
   19464:	setne  dl
   19467:	movzx  edx,dl
   1946a:	jmp    19470 <Maps.place_of'6d4712a81858ede1+0x130>
   1946c:	xor    eax,eax
   1946e:	xor    edx,edx
   19470:	add    rsp,0x38
   19474:	pop    r13
   19476:	pop    r12
   19478:	pop    rbx
   19479:	pop    rbp
   1947a:	ret
   1947b:	xor    ecx,ecx
   1947d:	xor    edi,edi
   1947f:	jmp    19446 <Maps.place_of'6d4712a81858ede1+0x106>
