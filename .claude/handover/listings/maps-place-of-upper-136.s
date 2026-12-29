00000000000195c0 <Maps.place_of'6d4712a81858ede1>:
   195c0:	push   rbp
   195c1:	mov    rbp,rsp
   195c4:	push   rbx
   195c5:	push   r12
   195c7:	push   r13
   195c9:	sub    rsp,0x38
   195cd:	mov    rax,rsi
   195d0:	mov    rbx,QWORD PTR [rdi]
   195d3:	mov    r12d,DWORD PTR [rdi+0x10]
   195d7:	cmp    DWORD PTR [rdi+0x28],0x0
   195db:	je     196f6 <Maps.place_of'6d4712a81858ede1+0x136>
   195e1:	mov    r13,QWORD PTR [rdi+0x18]
   195e5:	mov    rcx,QWORD PTR [rdi+0x20]
   195e9:	mov    rsi,QWORD PTR [rdi+0x30]
   195ed:	lea    r11,[rcx-0x1]
   195f1:	test   r11,r11
   195f4:	jl     196f6 <Maps.place_of'6d4712a81858ede1+0x136>
   195fa:	xor    rsi,rax
   195fd:	movabs r9,0x9e3779b97f4a7c15
   19607:	mov    rdx,rsi
   1960a:	mulx   rdi,rsi,r9
   1960f:	mov    edi,edi
   19611:	crc32  rdi,rsi
   19617:	shl    rdi,0x20
   1961b:	xor    rdi,rsi
   1961e:	lzcnt  rsi,rcx
   19623:	and    rsi,0x1f
   19627:	mov    r8,rdi
   1962a:	shr    r8,0x21
   1962e:	shrx   rsi,r8,rsi
   19633:	lea    rdx,[rcx+rsi*1]
   19637:	cmp    rsi,rdx
   1963a:	jae    196f6 <Maps.place_of'6d4712a81858ede1+0x136>
   19640:	mov    r10,rdi
   19643:	shr    r10,0x20
   19647:	mov    rcx,r11
   1964a:	and    rcx,rsi
   1964d:	mov    rdi,QWORD PTR [r13+rcx*8+0x0]
   19652:	test   rdi,rdi
   19655:	jne    19662 <Maps.place_of'6d4712a81858ede1+0xa2>
   19657:	xor    esi,esi
   19659:	xor    edi,edi
   1965b:	mov    ecx,0x1
   19660:	jmp    196dd <Maps.place_of'6d4712a81858ede1+0x11d>
   19662:	add    rsi,0x1
   19666:	mov    rcx,rdi
   19669:	shr    rcx,0x20
   1966d:	cmp    rsi,rdx
   19670:	setb   r8b
   19674:	movzx  r8d,r8b
   19678:	cmp    r10,rcx
   1967b:	jne    196cc <Maps.place_of'6d4712a81858ede1+0x10c>
   1967d:	mov    ecx,edi
   1967f:	add    ecx,0xffffffff
   19682:	cmp    ecx,r12d
   19685:	jae    19705 <Maps.place_of'6d4712a81858ede1+0x145>
   19687:	shl    rcx,0x1
   1968b:	mov    r9,QWORD PTR [rbx+rcx*8]
   1968f:	cmp    rax,r9
   19692:	sete   cl
   19695:	movzx  ecx,cl
   19698:	test   ecx,ecx
   1969a:	mov    QWORD PTR [rbp-0x28],rax
   1969e:	mov    eax,0x0
   196a3:	cmovne rsi,rax
   196a7:	mov    rax,QWORD PTR [rbp-0x28]
   196ab:	mov    QWORD PTR [rbp-0x28],rax
   196af:	mov    eax,0x0
   196b4:	cmove  rdi,rax
   196b8:	mov    rax,QWORD PTR [rbp-0x28]
   196bc:	cmp    rax,r9
   196bf:	setne  r9b
   196c3:	movzx  r9d,r9b
   196c7:	and    r8d,r9d
   196ca:	jmp    196d0 <Maps.place_of'6d4712a81858ede1+0x110>
   196cc:	xor    edi,edi
   196ce:	xor    ecx,ecx
   196d0:	test   r8d,r8d
   196d3:	jne    19647 <Maps.place_of'6d4712a81858ede1+0x87>
   196d9:	test   ecx,ecx
   196db:	je     196f6 <Maps.place_of'6d4712a81858ede1+0x136>
   196dd:	mov    ecx,edi
   196df:	add    ecx,0xffffffff
   196e2:	xor    ebx,ebx
   196e4:	test   rdi,rdi
   196e7:	mov    rax,rcx
   196ea:	cmove  rax,rbx
   196ee:	setne  dl
   196f1:	movzx  edx,dl
   196f4:	jmp    196fa <Maps.place_of'6d4712a81858ede1+0x13a>
   196f6:	xor    eax,eax
   196f8:	xor    edx,edx
   196fa:	add    rsp,0x38
   196fe:	pop    r13
   19700:	pop    r12
   19702:	pop    rbx
   19703:	pop    rbp
   19704:	ret
   19705:	xor    ecx,ecx
   19707:	xor    edi,edi
   19709:	jmp    196d0 <Maps.place_of'6d4712a81858ede1+0x110>
