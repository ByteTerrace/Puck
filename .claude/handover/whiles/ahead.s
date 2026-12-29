.intel_syntax noprefix
.globl _start
.text
_start:
  lea rdi, [rip + of]
  xor ecx, ecx
  mov rax, 0x5851F42D4C957F2D
1: imul rax, rax, 0x5851F42D
  add rax, 0x14057B7
  mov rbx, rax
  or rbx, 1
  mov [rdi + 8*rcx], rbx
  inc ecx
  cmp ecx, 4096
  jne 1b
  mov ebx, 40000
1: lea r9, [rip + of]
  xor r10d, r10d
  mov edx, 4096
  xor eax, eax
  xor ecx, ecx
  xor r8d, r8d
  call f
  dec ebx
  jne 1b
  mov edi, eax
  and edi, 63
  mov eax, 60
  syscall
  .p2align 6

f:
2:
  cmp rcx, rdx
  jae 5f
  mov rdi, qword ptr [r9 + 8*rcx]
  cmp r10, rdi
  setne sil
  movzx esi, sil
  test esi, esi
  je 4f
  cmp r8d, -1
  jne 3f
  .byte 0x67, 0x0f, 0xb9, 0x40, 0, 0x66, 0x90
3:
  xor rax, rdi
  add rcx, 1
  jmp 6f
4:
  xor ecx, ecx
6:
  test esi, esi
  lea r8, [r8 + 1]
  jne 2b
  jmp 9f
5:
  xor ecx, ecx
  xor esi, esi
  jmp 6b
9:
  ret

  .bss
  .p2align 12
of: .skip 32768
