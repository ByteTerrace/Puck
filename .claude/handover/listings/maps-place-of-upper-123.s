0000000000019d60 <Maps.place_of'6d4712a81858ede1>:
   19d60:	push   rbp
   19d61:	mov    rbp,rsp
   19d64:	push   rbx
   19d65:	push   r12
   19d67:	push   r13
   19d69:	sub    rsp,0x38
   19d6d:	mov    rax,rsi
   19d70:	mov    rbx,QWORD PTR [rdi]
   19d73:	mov    r12d,DWORD PTR [rdi+0x10]
   19d77:	mov    r13,QWORD PTR [rdi+0x18]
   19d7b:	mov    rcx,QWORD PTR [rdi+0x20]
   19d7f:	mov    rsi,QWORD PTR [rdi+0x30]
   19d83:	lea    r11,[rcx-0x1]
   19d87:	test   r11,r11
   19d8a:	jl     19e8c <Maps.place_of'6d4712a81858ede1+0x12c>
   19d90:	xor    rsi,rax
   19d93:	movabs r9,0x9e3779b97f4a7c15
   19d9d:	mov    rdx,rsi
   19da0:	mulx   rdi,rsi,r9
   19da5:	mov    edi,edi
   19da7:	crc32  rdi,rsi
   19dad:	shl    rdi,0x20
   19db1:	xor    rdi,rsi
   19db4:	mov    r8,rdi
   19db7:	shr    r8,0x21
   19dbb:	lzcnt  rsi,rcx
   19dc0:	and    rsi,0x1f
   19dc4:	shrx   rsi,r8,rsi
   19dc9:	lea    rdx,[rcx+rsi*1]
   19dcd:	cmp    rsi,rdx
   19dd0:	jae    19e8c <Maps.place_of'6d4712a81858ede1+0x12c>
   19dd6:	mov    r10,rdi
   19dd9:	shr    r10,0x20
   19ddd:	mov    rcx,r11
   19de0:	and    rcx,rsi
   19de3:	mov    rdi,QWORD PTR [r13+rcx*8+0x0]
   19de8:	test   rdi,rdi
   19deb:	jne    19df8 <Maps.place_of'6d4712a81858ede1+0x98>
   19ded:	xor    esi,esi
   19def:	xor    edi,edi
   19df1:	mov    ecx,0x1
   19df6:	jmp    19e73 <Maps.place_of'6d4712a81858ede1+0x113>
   19df8:	add    rsi,0x1
   19dfc:	mov    rcx,rdi
   19dff:	shr    rcx,0x20
   19e03:	cmp    rsi,rdx
   19e06:	setb   r8b
   19e0a:	movzx  r8d,r8b
   19e0e:	cmp    r10,rcx
   19e11:	jne    19e62 <Maps.place_of'6d4712a81858ede1+0x102>
   19e13:	mov    ecx,edi
   19e15:	add    ecx,0xffffffff
   19e18:	cmp    ecx,r12d
   19e1b:	jae    19e9b <Maps.place_of'6d4712a81858ede1+0x13b>
   19e1d:	shl    rcx,0x1
   19e21:	mov    r9,QWORD PTR [rbx+rcx*8]
   19e25:	cmp    rax,r9
   19e28:	sete   cl
   19e2b:	movzx  ecx,cl
   19e2e:	test   ecx,ecx
   19e30:	mov    QWORD PTR [rbp-0x28],rax
   19e34:	mov    eax,0x0
   19e39:	cmovne rsi,rax
   19e3d:	mov    rax,QWORD PTR [rbp-0x28]
   19e41:	mov    QWORD PTR [rbp-0x28],rax
   19e45:	mov    eax,0x0
   19e4a:	cmove  rdi,rax
   19e4e:	mov    rax,QWORD PTR [rbp-0x28]
   19e52:	cmp    rax,r9
   19e55:	setne  r9b
   19e59:	movzx  r9d,r9b
   19e5d:	and    r8d,r9d
   19e60:	jmp    19e66 <Maps.place_of'6d4712a81858ede1+0x106>
   19e62:	xor    edi,edi
   19e64:	xor    ecx,ecx
   19e66:	test   r8d,r8d
   19e69:	jne    19ddd <Maps.place_of'6d4712a81858ede1+0x7d>
   19e6f:	test   ecx,ecx
   19e71:	je     19e8c <Maps.place_of'6d4712a81858ede1+0x12c>
   19e73:	mov    ecx,edi
   19e75:	add    ecx,0xffffffff
   19e78:	xor    ebx,ebx
   19e7a:	test   rdi,rdi
   19e7d:	mov    rax,rcx
   19e80:	cmove  rax,rbx
   19e84:	setne  dl
   19e87:	movzx  edx,dl
   19e8a:	jmp    19e90 <Maps.place_of'6d4712a81858ede1+0x130>
   19e8c:	xor    eax,eax
   19e8e:	xor    edx,edx
   19e90:	add    rsp,0x38
   19e94:	pop    r13
   19e96:	pop    r12
   19e98:	pop    rbx
   19e99:	pop    rbp
   19e9a:	ret
   19e9b:	xor    ecx,ecx
   19e9d:	xor    edi,edi
   19e9f:	jmp    19e66 <Maps.place_of'6d4712a81858ede1+0x106>
