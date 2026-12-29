<run_append>:
   13b60:	push   rbp
   13b61:	mov    rbp,rsp
   13b64:	push   rbx
   13b65:	push   r12
   13b67:	push   r13
   13b69:	push   r14
   13b6b:	push   r15
   13b6d:	sub    rsp,0x18
   13b71:	mov    r13,rdi
   13b74:	mov    rsi,QWORD PTR [r13+0x10]
   13b78:	mov    rcx,QWORD PTR [r13+0x18]
   13b7c:	test   rcx,rcx
   13b7f:	jne    13c28 <run_append+0xc8>
   13b85:	vxorps xmm0,xmm0,xmm0
   13b89:	vmovups XMMWORD PTR [r13+0x10],xmm0
   13b8f:	mov    DWORD PTR [r13+0x20],0x0
   13b97:	mov    r14,QWORD PTR [r13+0x8]
   13b9b:	mov    rax,QWORD PTR [r13+0x0]
   13b9f:	mov    QWORD PTR [rbp-0x38],rax
   13ba3:	test   r14,r14
   13ba6:	je     13c13 <run_append+0xb3>
   13ba8:	lea    r15,[r13+0x10]
   13bac:	lea    rdx,[r13+0x28]
   13bb0:	mov    QWORD PTR [rbp-0x40],rdx
   13bb4:	xor    r12d,r12d
   13bb7:	mov    rax,QWORD PTR [rbp-0x38]
   13bbb:	mov    rsi,QWORD PTR [rax+r12*8]
   13bbf:	mov    ecx,DWORD PTR [r13+0x20]
   13bc3:	mov    r8,QWORD PTR [r13+0x10]
   13bc7:	add    r12,0x1
   13bcb:	cmp    r12,r14
   13bce:	setb   bl
   13bd1:	movzx  ebx,bl
   13bd4:	cmp    ecx,DWORD PTR [r13+0x18]
   13bd8:	jae    13be9 <run_append+0x89>
   13bda:	lea    edi,[rcx+0x1]
   13bdd:	mov    DWORD PTR [r13+0x20],edi
   13be1:	mov    QWORD PTR [r8+rcx*8],rsi
   13be5:	xor    ecx,ecx
   13be7:	jmp    13c05 <run_append+0xa5>
   13be9:	mov    rdi,r15
   13bec:	mov    rdx,QWORD PTR [rbp-0x40]
   13bf0:	call   18b70 <Growable.push_grown'4cd5cb0b96535641>
   13bf5:	mov    rcx,rax
   13bf8:	xor    ecx,0x1
   13bfb:	xor    edx,edx
   13bfd:	test   eax,eax
   13bff:	cmove  r12,rdx
   13c03:	and    ebx,eax
   13c05:	test   ebx,ebx
   13c07:	jne    13bb7 <run_append+0x57>
   13c09:	test   ecx,ecx
   13c0b:	jne    13c16 <run_append+0xb6>
   13c0d:	mov    r12d,DWORD PTR [r13+0x20]
   13c11:	jmp    13c16 <run_append+0xb6>
   13c13:	xor    r12d,r12d
   13c16:	mov    rax,r12
   13c19:	add    rsp,0x18
   13c1d:	pop    r15
   13c1f:	pop    r14
   13c21:	pop    r13
   13c23:	pop    r12
   13c25:	pop    rbx
   13c26:	pop    rbp
   13c27:	ret
   13c28:	mov    rdi,QWORD PTR [r13+0x30]
   13c2c:	mov    r8,QWORD PTR [r13+0x38]
   13c30:	mov    rdx,rcx
   13c33:	xor    ecx,ecx
   13c35:	shl    rdx,0x3
   13c39:	mov    r11,rdi
   13c3c:	mov    rdi,r8
   13c3f:	call   r11
   13c42:	jmp    13b85 <run_append+0x25>
