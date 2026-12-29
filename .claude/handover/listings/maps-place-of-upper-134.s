0000000000019280 <Maps.place_of'6d4712a81858ede1>:
   19280:	push   rbp
   19281:	mov    rbp,rsp
   19284:	push   rbx
   19285:	push   r12
   19287:	push   r13
   19289:	sub    rsp,0x38
   1928d:	mov    rax,rsi
   19290:	mov    rbx,QWORD PTR [rdi]
   19293:	mov    r12d,DWORD PTR [rdi+0x10]
   19297:	cmp    DWORD PTR [rdi+0x28],0x0
   1929b:	je     193b6 <Maps.place_of'6d4712a81858ede1+0x136>
   192a1:	mov    r13,QWORD PTR [rdi+0x18]
   192a5:	mov    rcx,QWORD PTR [rdi+0x20]
   192a9:	mov    rsi,QWORD PTR [rdi+0x30]
   192ad:	lea    r11,[rcx-0x1]
   192b1:	test   r11,r11
   192b4:	jl     193b6 <Maps.place_of'6d4712a81858ede1+0x136>
   192ba:	xor    rsi,rax
   192bd:	movabs r9,0x9e3779b97f4a7c15
   192c7:	mov    rdx,rsi
   192ca:	mulx   rdi,rsi,r9
   192cf:	mov    edi,edi
   192d1:	crc32  rdi,rsi
   192d7:	shl    rdi,0x20
   192db:	xor    rdi,rsi
   192de:	lzcnt  rsi,rcx
   192e3:	and    rsi,0x1f
   192e7:	mov    r8,rdi
   192ea:	shr    r8,0x21
   192ee:	shrx   rsi,r8,rsi
   192f3:	lea    rdx,[rcx+rsi*1]
   192f7:	cmp    rsi,rdx
   192fa:	jae    193b6 <Maps.place_of'6d4712a81858ede1+0x136>
   19300:	mov    r10,rdi
   19303:	shr    r10,0x20
   19307:	mov    rcx,r11
   1930a:	and    rcx,rsi
   1930d:	mov    rdi,QWORD PTR [r13+rcx*8+0x0]
   19312:	test   rdi,rdi
   19315:	jne    19322 <Maps.place_of'6d4712a81858ede1+0xa2>
   19317:	xor    esi,esi
   19319:	xor    edi,edi
   1931b:	mov    ecx,0x1
   19320:	jmp    1939d <Maps.place_of'6d4712a81858ede1+0x11d>
   19322:	add    rsi,0x1
   19326:	mov    rcx,rdi
   19329:	shr    rcx,0x20
   1932d:	cmp    rsi,rdx
   19330:	setb   r8b
   19334:	movzx  r8d,r8b
   19338:	cmp    r10,rcx
   1933b:	jne    1938c <Maps.place_of'6d4712a81858ede1+0x10c>
   1933d:	mov    ecx,edi
   1933f:	add    ecx,0xffffffff
   19342:	cmp    ecx,r12d
   19345:	jae    193c5 <Maps.place_of'6d4712a81858ede1+0x145>
   19347:	shl    rcx,0x1
   1934b:	mov    r9,QWORD PTR [rbx+rcx*8]
   1934f:	cmp    rax,r9
   19352:	sete   cl
   19355:	movzx  ecx,cl
   19358:	test   ecx,ecx
   1935a:	mov    QWORD PTR [rbp-0x28],rax
   1935e:	mov    eax,0x0
   19363:	cmovne rsi,rax
   19367:	mov    rax,QWORD PTR [rbp-0x28]
   1936b:	mov    QWORD PTR [rbp-0x28],rax
   1936f:	mov    eax,0x0
   19374:	cmove  rdi,rax
   19378:	mov    rax,QWORD PTR [rbp-0x28]
   1937c:	cmp    rax,r9
   1937f:	setne  r9b
   19383:	movzx  r9d,r9b
   19387:	and    r8d,r9d
   1938a:	jmp    19390 <Maps.place_of'6d4712a81858ede1+0x110>
   1938c:	xor    edi,edi
   1938e:	xor    ecx,ecx
   19390:	test   r8d,r8d
   19393:	jne    19307 <Maps.place_of'6d4712a81858ede1+0x87>
   19399:	test   ecx,ecx
   1939b:	je     193b6 <Maps.place_of'6d4712a81858ede1+0x136>
   1939d:	mov    ecx,edi
   1939f:	add    ecx,0xffffffff
   193a2:	xor    ebx,ebx
   193a4:	test   rdi,rdi
   193a7:	mov    rax,rcx
   193aa:	cmove  rax,rbx
   193ae:	setne  dl
   193b1:	movzx  edx,dl
   193b4:	jmp    193ba <Maps.place_of'6d4712a81858ede1+0x13a>
   193b6:	xor    eax,eax
   193b8:	xor    edx,edx
   193ba:	add    rsp,0x38
   193be:	pop    r13
   193c0:	pop    r12
   193c2:	pop    rbx
   193c3:	pop    rbp
   193c4:	ret
   193c5:	xor    ecx,ecx
   193c7:	xor    edi,edi
   193c9:	jmp    19390 <Maps.place_of'6d4712a81858ede1+0x110>
