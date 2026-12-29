<run_append>:
   140c0:	push   rbp
   140c1:	mov    rbp,rsp
   140c4:	push   rbx
   140c5:	push   r12
   140c7:	push   r13
   140c9:	sub    rsp,0x38
   140cd:	mov    rbx,rdi
   140d0:	mov    r8,QWORD PTR [rbx+0x10]
   140d4:	mov    rcx,QWORD PTR [rbx+0x18]
   140d8:	test   rcx,rcx
   140db:	je     140f7 <run_append+0x37>
   140dd:	mov    rsi,QWORD PTR [rbx+0x30]
   140e1:	mov    rdi,QWORD PTR [rbx+0x38]
   140e5:	mov    rdx,rcx
   140e8:	xor    ecx,ecx
   140ea:	shl    rdx,0x3
   140ee:	mov    r11,rsi
   140f1:	mov    rsi,r8
   140f4:	call   r11
   140f7:	vmovups xmm0,XMMWORD PTR [rip+0xffffffffffffc4b1]        # 105b0 <write_time-0xa50>
   140ff:	vmovups XMMWORD PTR [rbx+0x10],xmm0
   14104:	mov    DWORD PTR [rbx+0x20],0x0
   1410b:	mov    rdx,QWORD PTR [rbx+0x8]
   1410f:	mov    r10,QWORD PTR [rbx]
   14112:	test   rdx,rdx
   14115:	je     14179 <run_append+0xb9>
   14117:	lea    r11,[rbx+0x10]
   1411b:	lea    r12,[rbx+0x28]
   1411f:	xor    eax,eax
   14121:	nop    DWORD PTR [rax+rax*1+0x0]
   14129:	nop    DWORD PTR [rax+rax*1+0x0]
   14131:	nop    DWORD PTR [rax+rax*1+0x0]
   14139:	nop    DWORD PTR [rax+0x0]
   14140:	mov    r9,QWORD PTR [r10+rax*8]
   14144:	mov    ecx,DWORD PTR [rbx+0x20]
   14147:	mov    rdi,QWORD PTR [rbx+0x10]
   1414b:	add    rax,0x1
   1414f:	lea    esi,[rcx+0x1]
   14152:	cmp    rax,rdx
   14155:	setb   r8b
   14159:	movzx  r8d,r8b
   1415d:	cmp    ecx,DWORD PTR [rbx+0x18]
   14160:	jae    14186 <run_append+0xc6>
   14162:	mov    DWORD PTR [rbx+0x20],esi
   14165:	mov    QWORD PTR [rdi+rcx*8],r9
   14169:	xor    ecx,ecx
   1416b:	test   r8d,r8d
   1416e:	jne    14140 <run_append+0x80>
   14170:	test   ecx,ecx
   14172:	jne    1417b <run_append+0xbb>
   14174:	mov    eax,DWORD PTR [rbx+0x20]
   14177:	jmp    1417b <run_append+0xbb>
   14179:	xor    eax,eax
   1417b:	add    rsp,0x38
   1417f:	pop    r13
   14181:	pop    r12
   14183:	pop    rbx
   14184:	pop    rbp
   14185:	ret
   14186:	mov    QWORD PTR [rbp-0x50],r8
   1418a:	mov    QWORD PTR [rbp-0x48],r9
   1418e:	mov    QWORD PTR [rbp-0x40],r11
   14192:	mov    QWORD PTR [rbp-0x38],rax
   14196:	mov    QWORD PTR [rbp-0x30],r10
   1419a:	mov    QWORD PTR [rbp-0x28],rdx
   1419e:	mov    rdi,r11
   141a1:	mov    rdx,r12
   141a4:	call   18ad0 <Growable.reserve'4cd5cb0b96535641>
   141a9:	mov    rcx,rax
   141ac:	mov    r8,QWORD PTR [rbp-0x50]
   141b0:	mov    r9,QWORD PTR [rbp-0x48]
   141b4:	mov    r11,QWORD PTR [rbp-0x40]
   141b8:	mov    rax,QWORD PTR [rbp-0x38]
   141bc:	mov    r10,QWORD PTR [rbp-0x30]
   141c0:	mov    rdx,QWORD PTR [rbp-0x28]
   141c4:	test   ecx,ecx
   141c6:	je     141f6 <run_append+0x136>
   141c8:	mov    ecx,DWORD PTR [rbx+0x20]
   141cb:	mov    rdi,QWORD PTR [rbx+0x10]
   141cf:	mov    esi,DWORD PTR [rbx+0x18]
   141d2:	cmp    ecx,esi
   141d4:	setb   sil
   141d8:	movzx  esi,sil
   141dc:	test   esi,esi
   141de:	je     141ec <run_append+0x12c>
   141e0:	lea    r13d,[rcx+0x1]
   141e4:	mov    DWORD PTR [rbx+0x20],r13d
   141e8:	mov    QWORD PTR [rdi+rcx*8],r9
   141ec:	xor    edi,edi
   141ee:	test   esi,esi
   141f0:	cmove  rax,rdi
   141f4:	jmp    141fa <run_append+0x13a>
   141f6:	xor    esi,esi
   141f8:	xor    eax,eax
   141fa:	mov    rcx,rsi
   141fd:	xor    ecx,0x1
   14200:	and    r8d,esi
   14203:	jmp    1416b <run_append+0xab>
