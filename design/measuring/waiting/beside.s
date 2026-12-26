.intel_syntax noprefix
.text
# waits: rdi = address of the flag. leaves when it is not 0, gives turns
.globl wait_old
wait_old:
  xor r8d,r8d
  mov r9d,1000003
1: cmp qword ptr [rdi],0
  jne 2f
  inc r8
  mov eax,4000000000
  .rept 8
  xor edx,edx
  div r9d
  or eax,0x40000000
  .endr
  jmp 1b
2: mov rax,r8
  ret
.globl wait_wide
wait_wide:
  xor r8d,r8d
  mov r9d,3
1: cmp qword ptr [rdi],0
  jne 2f
  inc r8
  mov rax,-1
  mov r10,0x8000000000000000
  .rept 8
  xor edx,edx
  div r9
  or rax,r10
  .endr
  jmp 1b
2: mov rax,r8
  ret
.globl wait_pause
wait_pause:
  xor r8d,r8d
1: cmp qword ptr [rdi],0
  jne 2f
  inc r8
  pause
  jmp 1b
2: mov rax,r8
  ret
.globl wait_none
wait_none:
  xor r8d,r8d
1: cmp qword ptr [rdi],0
  jne 2f
  inc r8
  jmp 1b
2: mov rax,r8
  ret
# work: rdi turns -> tsc. mixed load of alu, multiply, vector
.globl work_alu
work_alu:
  lfence
  rdtsc
  shl rdx,32
  or rax,rdx
  mov rsi,rax
1: add r8,1
  add r9,r8
  xor r10,r9
  lea r11,[r10+r8]
  add r8,3
  imul rcx,r11
  add r9,5
  xor r10,7
  dec rdi
  jnz 1b
  lfence
  rdtsc
  shl rdx,32
  or rax,rdx
  sub rax,rsi
  ret
.globl work_vec
work_vec:
  lfence
  rdtsc
  shl rdx,32
  or rax,rdx
  mov rsi,rax
1: vpaddd ymm0,ymm0,ymm1
  vpxor ymm2,ymm2,ymm0
  vpaddd ymm3,ymm3,ymm2
  vmulps ymm4,ymm5,ymm5
  vaddps ymm6,ymm5,ymm5
  dec rdi
  jnz 1b
  vzeroupper
  lfence
  rdtsc
  shl rdx,32
  or rax,rdx
  sub rax,rsi
  ret
.globl work_div
work_div:
  lfence
  rdtsc
  shl rdx,32
  or rax,rdx
  mov rsi,rax
  mov r9d,1000003
1: mov eax,4000000000
  xor edx,edx
  div r9d
  dec rdi
  jnz 1b
  lfence
  rdtsc
  shl rdx,32
  or rax,rdx
  sub rax,rsi
  ret
# costs: rdi turns of 16 pauses or of 16 old rests -> tsc
.globl cost_pause
cost_pause:
  lfence
  rdtsc
  shl rdx,32
  or rax,rdx
  mov rsi,rax
1: .rept 16
  pause
  .endr
  dec rdi
  jnz 1b
  lfence
  rdtsc
  shl rdx,32
  or rax,rdx
  sub rax,rsi
  ret
