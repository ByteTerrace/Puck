# Hot paths on the M9 inputs, in AT&T syntax from llvm-objdump 19.1.6.
# Left in execution order, with original addresses on the right (function-relative
# for puckc, .text-relative for clang). Branch, call and data targets are symbolic.
# llvm-mca repeats each region linearly. It does not enter callees.
# See bootstrap/Compiler/README.md for units, selected paths and limitations.

# LLVM-MCA-BEGIN clamp.puck
    movq %rcx, %rax                               # 000e
    movl $0x18, %r11d                             # 0011
    imulq %r11, %rax                              # 0017
    addq %rdi, %rax                               # 001b
    movq %rax, %r8                                # 001e
    movq (%r8), %r9                               # 0021
    movq 0x8(%r8), %rbx                           # 0024
    movq 0x10(%r8), %r8                           # 0028
    cmpq %rbx, %r9                                # 002c
    cmovlq %rbx, %r9                              # 002f
    cmpq %r8, %r9                                 # 0033
    cmovgq %r8, %r9                               # 0036
    leaq (%rsi,%rcx,8), %r8                       # 003a
    movq %r9, (%r8)                               # 003e
    leaq 0x1(%rcx), %r8                           # 0041
    cmpq $0x800, %r8                              # 0045
    jae .Ltarget                                  # 004c
    movq %r8, %rcx                                # 004e
    jmp .Ltarget                                  # 0051
# LLVM-MCA-END

# LLVM-MCA-BEGIN clamp.clang
    vmovdqu 0x20(%rdi), %ymm3                     # 06a0
    vmovdqu (%rdi), %ymm4                         # 06a5
    vmovdqu 0x80(%rdi), %ymm7                     # 06a9
    vmovdqu 0x60(%rdi), %ymm8                     # 06b1
    vmovdqu 0xe0(%rdi), %ymm5                     # 06b6
    vmovdqu 0xc0(%rdi), %ymm6                     # 06be
    vinserti128 $0x1, 0x40(%rdi), %ymm0, %ymm0    # 06c6
    vpermq $0xec, %ymm4, %ymm1                    # 06cd
    vpblendd $0xf0, %ymm3, %ymm1, %ymm1           # 06d3
    vinserti128 $0x1, 0xa0(%rdi), %ymm0, %ymm9    # 06d9
    vpblendd $0xc0, %ymm0, %ymm1, %ymm2           # 06e3
    vpermq $0xec, %ymm8, %ymm0                    # 06e9
    vpblendd $0xf0, %ymm7, %ymm0, %ymm0           # 06ef
    vpblendd $0xc0, %ymm9, %ymm0, %ymm1           # 06f5
    vinserti128 $0x1, 0x100(%rdi), %ymm0, %ymm0   # 06fb
    vpermq $0xec, %ymm6, %ymm9                    # 0705
    vpblendd $0xf0, %ymm5, %ymm9, %ymm9           # 070b
    vpblendd $0xc0, %ymm0, %ymm9, %ymm0           # 0711
    vpblendd $0xc, %ymm4, %ymm3, %ymm3            # 0717
    vpshufd $0x4e, %ymm3, %ymm3                   # 071d
    vpbroadcastq 0x50(%rdi), %ymm4                # 0722
    vpblendd $0xc0, %ymm4, %ymm3, %ymm4           # 0728
    vpblendd $0xc, %ymm8, %ymm7, %ymm3            # 072e
    vpshufd $0x4e, %ymm3, %ymm3                   # 0734
    vpbroadcastq 0xb0(%rdi), %ymm7                # 0739
    vpblendd $0xc0, %ymm7, %ymm3, %ymm3           # 0742
    vmovdqu 0x10(%rdi), %xmm7                     # 0748
    vpblendd $0xc, 0x20(%rdi), %xmm7, %xmm7       # 074d
    vpblendd $0xc, %ymm6, %ymm5, %ymm5            # 0754
    vpermq $0xc4, 0x40(%rdi), %ymm6               # 075a
    vpblendd $0xf0, %ymm6, %ymm7, %ymm6           # 0761
    vpcmpgtq %ymm2, %ymm6, %ymm7                  # 0767
    vblendvpd %ymm7, %ymm2, %ymm6, %ymm6          # 076c
    vpshufd $0x4e, %ymm5, %ymm5                   # 0772
    vpcmpgtq %ymm2, %ymm4, %ymm2                  # 0777
    vblendvpd %ymm2, %ymm4, %ymm6, %ymm2          # 077c
    vpbroadcastq 0x110(%rdi), %ymm4               # 0782
    vpblendd $0xc0, %ymm4, %ymm5, %ymm4           # 078b
    vmovdqu 0x70(%rdi), %xmm5                     # 0791
    vpblendd $0xc, 0x80(%rdi), %xmm5, %xmm5       # 0796
    vpermq $0xc4, 0xa0(%rdi), %ymm6               # 07a0
    vpblendd $0xf0, %ymm6, %ymm5, %ymm5           # 07aa
    vpcmpgtq %ymm1, %ymm5, %ymm6                  # 07b0
    vblendvpd %ymm6, %ymm1, %ymm5, %ymm5          # 07b5
    vinserti128 $0x1, 0x160(%rdi), %ymm0, %ymm6   # 07bb
    vpcmpgtq %ymm1, %ymm3, %ymm1                  # 07c5
    vblendvpd %ymm1, %ymm3, %ymm5, %ymm1          # 07ca
    vmovdqu 0xd0(%rdi), %xmm3                     # 07d0
    vpblendd $0xc, 0xe0(%rdi), %xmm3, %xmm3       # 07d8
    vpermq $0xc4, 0x100(%rdi), %ymm5              # 07e2
    vpblendd $0xf0, %ymm5, %ymm3, %ymm3           # 07ec
    vpcmpgtq %ymm0, %ymm3, %ymm5                  # 07f2
    vblendvpd %ymm5, %ymm0, %ymm3, %ymm3          # 07f7
    vmovdqu 0x140(%rdi), %ymm5                    # 07fd
    vpcmpgtq %ymm0, %ymm4, %ymm0                  # 0805
    vblendvpd %ymm0, %ymm4, %ymm3, %ymm0          # 080a
    vmovdqu 0x120(%rdi), %ymm3                    # 0810
    vpermq $0xec, %ymm3, %ymm4                    # 0818
    vpblendd $0xf0, %ymm5, %ymm4, %ymm4           # 081e
    vpblendd $0xc0, %ymm6, %ymm4, %ymm4           # 0824
    vpblendd $0xc, %ymm3, %ymm5, %ymm3            # 082a
    vmovdqu 0x130(%rdi), %xmm5                    # 0830
    vpblendd $0xc, 0x140(%rdi), %xmm5, %xmm5      # 0838
    vpshufd $0x4e, %ymm3, %ymm3                   # 0842
    vpermq $0xc4, 0x160(%rdi), %ymm6              # 0847
    vpblendd $0xf0, %ymm6, %ymm5, %ymm5           # 0851
    vpcmpgtq %ymm4, %ymm5, %ymm6                  # 0857
    vblendvpd %ymm6, %ymm4, %ymm5, %ymm5          # 085c
    vpbroadcastq 0x170(%rdi), %ymm6               # 0862
    vpblendd $0xc0, %ymm6, %ymm3, %ymm3           # 086b
    vpcmpgtq %ymm4, %ymm3, %ymm4                  # 0871
    vblendvpd %ymm4, %ymm3, %ymm5, %ymm3          # 0876
    vmovupd %ymm2, (%rsi,%rax,8)                  # 087c
    vmovupd %ymm1, 0x20(%rsi,%rax,8)              # 0881
    vmovupd %ymm0, 0x40(%rsi,%rax,8)              # 0887
    vmovupd %ymm3, 0x60(%rsi,%rax,8)              # 088d
    addq $0x10, %rax                              # 0893
    addq $0x180, %rdi                             # 0897
    cmpq $0x800, %rax                             # 089e
    jne .Ltarget                                  # 08a4
# LLVM-MCA-END

# LLVM-MCA-BEGIN snorm.puck
    leaq (%rdi,%rcx,2), %r8                       # 0005
    movswq (%r8), %r8                             # 0009
    movq %r8, %rax                                # 000d
    movq %rax, %rdx                               # 0010
    sarq $0x3f, %rdx                              # 0013
    xorq %rdx, %rax                               # 0017
    subq %rdx, %rax                               # 001a
    movl $0x7fff, %r10d                           # 001d
    cmpq %r10, %rax                               # 0023
    cmovaq %r10, %rax                             # 0026
    leaq 0x2000(%rax), %r10                       # 002a
    shrq $0xe, %r10                               # 0031
    leaq (%r10,%rax,2), %rax                      # 0035
    xorq %rdx, %rax                               # 0039
    subq %rdx, %rax                               # 003c
    movq %rax, %r8                                # 003f
    leaq (%rsi,%rcx,8), %r9                       # 0042
    movq %r8, (%r9)                               # 0046
    leaq 0x1(%rcx), %r8                           # 0049
    cmpq $0x800, %r8                              # 004d
    jae .Ltarget                                  # 0054
    movq %r8, %rcx                                # 0056
    jmp .Ltarget                                  # 0059
# LLVM-MCA-END

# LLVM-MCA-BEGIN snorm.clang
    vmovq (%rdi,%rax,2), %xmm4                    # 0980
    vpmaxsw %xmm0, %xmm4, %xmm5                   # 0985
    vpunpcklwd %xmm5, %xmm1, %xmm5                # 0989
    vpor %xmm2, %xmm5, %xmm6                      # 098d
    vpshufd $0xf5, %xmm6, %xmm7                   # 0991
    vpmuludq %xmm3, %xmm7, %xmm7                  # 0996
    vpmuludq %xmm3, %xmm6, %xmm8                  # 099a
    vpshufd $0xf5, %xmm8, %xmm8                   # 099e
    vpblendd $0xa, %xmm7, %xmm8, %xmm7            # 09a4
    vpsubd %xmm7, %xmm6, %xmm6                    # 09aa
    vpsrld $0x1, %xmm6, %xmm6                     # 09ae
    vpaddd %xmm7, %xmm6, %xmm6                    # 09b3
    vpsrld $0xe, %xmm6, %xmm6                     # 09b7
    vpsubd %xmm5, %xmm2, %xmm5                    # 09bc
    vpshufd $0xf5, %xmm5, %xmm7                   # 09c0
    vpmuludq %xmm3, %xmm7, %xmm7                  # 09c5
    vpmuludq %xmm3, %xmm5, %xmm8                  # 09c9
    vpshufd $0xf5, %xmm8, %xmm8                   # 09cd
    vpblendd $0xa, %xmm7, %xmm8, %xmm7            # 09d3
    vpsubd %xmm7, %xmm5, %xmm5                    # 09d9
    vpsrld $0x1, %xmm5, %xmm5                     # 09dd
    vpaddd %xmm7, %xmm5, %xmm5                    # 09e2
    vpsrld $0xe, %xmm5, %xmm5                     # 09e6
    vpsubd %xmm5, %xmm1, %xmm5                    # 09eb
    vpmovsxwd %xmm4, %xmm4                        # 09ef
    vblendvps %xmm4, %xmm5, %xmm6, %xmm4          # 09f4
    vpmovsxdq %xmm4, %ymm4                        # 09fa
    vmovdqu %ymm4, (%rsi,%rax,8)                  # 09ff
    vmovq 0x8(%rdi,%rax,2), %xmm4                 # 0a04
    vpmaxsw %xmm0, %xmm4, %xmm5                   # 0a0a
    vpunpcklwd %xmm5, %xmm1, %xmm5                # 0a0e
    vpor %xmm2, %xmm5, %xmm6                      # 0a12
    vpshufd $0xf5, %xmm6, %xmm7                   # 0a16
    vpmuludq %xmm3, %xmm7, %xmm7                  # 0a1b
    vpmuludq %xmm3, %xmm6, %xmm8                  # 0a1f
    vpshufd $0xf5, %xmm8, %xmm8                   # 0a23
    vpblendd $0xa, %xmm7, %xmm8, %xmm7            # 0a29
    vpsubd %xmm7, %xmm6, %xmm6                    # 0a2f
    vpsrld $0x1, %xmm6, %xmm6                     # 0a33
    vpaddd %xmm7, %xmm6, %xmm6                    # 0a38
    vpsrld $0xe, %xmm6, %xmm6                     # 0a3c
    vpsubd %xmm5, %xmm2, %xmm5                    # 0a41
    vpshufd $0xf5, %xmm5, %xmm7                   # 0a45
    vpmuludq %xmm3, %xmm7, %xmm7                  # 0a4a
    vpmuludq %xmm3, %xmm5, %xmm8                  # 0a4e
    vpshufd $0xf5, %xmm8, %xmm8                   # 0a52
    vpblendd $0xa, %xmm7, %xmm8, %xmm7            # 0a58
    vpsubd %xmm7, %xmm5, %xmm5                    # 0a5e
    vpsrld $0x1, %xmm5, %xmm5                     # 0a62
    vpaddd %xmm7, %xmm5, %xmm5                    # 0a67
    vpsrld $0xe, %xmm5, %xmm5                     # 0a6b
    vpsubd %xmm5, %xmm1, %xmm5                    # 0a70
    vpmovsxwd %xmm4, %xmm4                        # 0a74
    vblendvps %xmm4, %xmm5, %xmm6, %xmm4          # 0a79
    vpmovsxdq %xmm4, %ymm4                        # 0a7f
    vmovdqu %ymm4, 0x20(%rsi,%rax,8)              # 0a84
    addq $0x8, %rax                               # 0a8a
    cmpq $0x800, %rax                             # 0a8e
    jne .Ltarget                                  # 0a94
# LLVM-MCA-END

# LLVM-MCA-BEGIN update.puck
    movq %rcx, %rax                               # 0005
    movl $0xc, %r11d                              # 0008
    imulq %r11, %rax                              # 000e
    addq %rdi, %rax                               # 0012
    movq %rax, %rsi                               # 0015
    movl (%rsi), %esi                             # 0018
    andq $0x1, %rsi                               # 001a
    testq %rsi, %rsi                              # 001e
    je .Ltarget                                   # 0021
    movq %rcx, %rax                               # 0023
    movl $0xc, %r11d                              # 0026
    imulq %r11, %rax                              # 002c
    addq %rdi, %rax                               # 0030
    movq %rax, %rsi                               # 0033
    movq %rcx, %rax                               # 0036
    movl $0xc, %r11d                              # 0039
    imulq %r11, %rax                              # 003f
    addq %rdi, %rax                               # 0043
    movq %rax, %r8                                # 0046
    movl 0x4(%r8), %r8d                           # 0049
    movq %rcx, %rax                               # 004d
    movl $0xc, %r11d                              # 0050
    imulq %r11, %rax                              # 0056
    addq %rdi, %rax                               # 005a
    movq %rax, %r9                                # 005d
    movl 0x8(%r9), %r9d                           # 0060
    addl %r9d, %r8d                               # 0064
    movl %r8d, 0x4(%rsi)                          # 0067
    leaq 0x1(%rcx), %rsi                          # 006b
    cmpq $0x800, %rsi                             # 006f
    jae .Ltarget                                  # 0076
    movq %rsi, %rcx                               # 0078
    jmp .Ltarget                                  # 007b
    movq %rcx, %rax                               # 0005
    movl $0xc, %r11d                              # 0008
    imulq %r11, %rax                              # 000e
    addq %rdi, %rax                               # 0012
    movq %rax, %rsi                               # 0015
    movl (%rsi), %esi                             # 0018
    andq $0x1, %rsi                               # 001a
    testq %rsi, %rsi                              # 001e
    je .Ltarget                                   # 0021
    leaq 0x1(%rcx), %rsi                          # 006b
    cmpq $0x800, %rsi                             # 006f
    jae .Ltarget                                  # 0076
    movq %rsi, %rcx                               # 0078
    jmp .Ltarget                                  # 007b
# LLVM-MCA-END

# LLVM-MCA-BEGIN update.clang
    testb $0x1, -0x2c(%rdi,%rax)                  # 0d6c
    jne .Ltarget                                  # 0d71
    movl -0x24(%rdi,%rax), %ecx                   # 0d90
    addl %ecx, -0x28(%rdi,%rax)                   # 0d94
    testb $0x1, -0x20(%rdi,%rax)                  # 0d98
    je .Ltarget                                   # 0d9d
    testb $0x1, -0x14(%rdi,%rax)                  # 0d7a
    jne .Ltarget                                  # 0d7f
    movl -0xc(%rdi,%rax), %ecx                    # 0dae
    addl %ecx, -0x10(%rdi,%rax)                   # 0db2
    testb $0x1, -0x8(%rdi,%rax)                   # 0db6
    je .Ltarget                                   # 0dbb
    addq $0x30, %rax                              # 0d60
    cmpq $0x602c, %rax                            # 0d64
    je .Ltarget                                   # 0d6a
# LLVM-MCA-END

# LLVM-MCA-BEGIN parse.puck
    cmpq -0x38(%rbp), %rbx                        # 003c
    jb .Ltarget                                   # 0040
    movl $0x0, %r13d                              # 004d
    movq -0x48(%rbp), %r14                        # 0053
    testq %r13, %r13                              # 0057
    jne .Ltarget                                  # 005a
    movq -0x50(%rbp), %r10                        # 0060
    leaq (%r10,%rbx), %r15                        # 0064
    movzbl (%r15), %r15d                          # 0068
    leaq 0x1(%rbx), %r8                           # 006c
    cmpq $0x2, %r15                               # 0070
    setb %al                                      # 0074
    movzbl %al, %esi                              # 0077
    movq -0x38(%rbp), %rcx                        # 007a
    subq %r8, %rcx                                # 007e
    cmpq %rcx, %r15                               # 0081
    seta %al                                      # 0084
    movzbl %al, %ecx                              # 0087
    orq %rcx, %rsi                                # 008a
    testq %rsi, %rsi                              # 008d
    je .Ltarget                                   # 0090
    movq %r13, %rcx                               # 00a0
    movq %r14, %rsi                               # 00a3
    testq %rcx, %rcx                              # 00a6
    jne .Ltarget                                  # 00a9
    movq -0x50(%rbp), %r10                        # 00ab
    leaq (%r10,%r8), %r9                          # 00af
    movzbl (%r9), %r9d                            # 00b3
    leaq 0x1(%r8), %rdi                           # 00b7
    movq -0x50(%rbp), %r10                        # 00bb
    leaq (%r10,%rdi), %rdi                        # 00bf
    movzbl (%rdi), %edi                           # 00c3
    movl $0x100, %r10d                            # 00c6
    imulq %r10, %rdi                              # 00cc
    addq %rdi, %r9                                # 00d0
    leaq (%r12,%r9), %rdi                         # 00d3
    leaq (%r8,%r15), %r9                          # 00d7
    jmp .Ltarget                                  # 00db
    jmp .Ltarget                                  # 00e3
    cmpq $0x2, %rcx                               # 00f1
    jae .Ltarget                                  # 00f5
    movq -0x40(%rbp), %r8                         # 00f7
    addq $0x1, %r8                                # 00fb
    cmpq $0x400, %r8                              # 00ff
    jae .Ltarget                                  # 0106
    movq %r8, -0x40(%rbp)                         # 0108
    movq %rcx, -0x30(%rbp)                        # 010c
    movq %rsi, -0x48(%rbp)                        # 0110
    movq %r9, %rbx                                # 0114
    movq %rdi, %r12                               # 0117
    jmp .Ltarget                                  # 011a
# LLVM-MCA-END

# LLVM-MCA-BEGIN parse.clang
    movzbl (%rdi,%r8), %r10d                      # 0de0
    movq $-0x1, %rax                              # 0de5
    cmpq $0x2, %r10                               # 0dec
    jb .Ltarget                                   # 0df0
    leaq 0x1(%r8), %r9                            # 0df2
    movq %rsi, %r11                               # 0df6
    subq %r9, %r11                                # 0df9
    cmpq %r10, %r11                               # 0dfc
    jb .Ltarget                                   # 0dff
    movzwl 0x1(%rdi,%r8), %eax                    # 0e01
    addq %rax, %rdx                               # 0e07
    cmpl $0x3fe, %ecx                             # 0e0a
    ja .Ltarget                                   # 0e10
    addq %r10, %r9                                # 0e12
    incl %ecx                                     # 0e15
    movq %r9, %r8                                 # 0e17
    movq %rdx, %rax                               # 0e1a
    cmpq %rsi, %r9                                # 0e1d
    jb .Ltarget                                   # 0e20
# LLVM-MCA-END

# LLVM-MCA-BEGIN schedule256.puck
    movl $0x10, %r13d                             # 012a
    addq %r12, %r13                               # 0130
    movq %r13, %r14                               # 0133
    subq $0xf, %r14                               # 0136
    movl $0x4, %r10d                              # 013a
    imulq %r10, %r14                              # 0140
    movq -0x58(%rbp), %r10                        # 0144
    leaq (%r10,%r14), %r14                        # 0148
    movl (%r14), %r14d                            # 014c
    movq %r13, %r15                               # 014f
    subq $0x2, %r15                               # 0152
    movl $0x4, %r10d                              # 0156
    imulq %r10, %r15                              # 015c
    movq -0x58(%rbp), %r10                        # 0160
    leaq (%r10,%r15), %r15                        # 0164
    movl (%r15), %r15d                            # 0168
    rorxl $0x7, %r14d, %esi                       # 016b
    rorxl $0x12, %r14d, %ecx                      # 0171
    xorq %rcx, %rsi                               # 0177
    shrq $0x3, %r14                               # 017a
    xorq %r14, %rsi                               # 017e
    rorxl $0x11, %r15d, %ecx                      # 0181
    rorxl $0x13, %r15d, %r14d                     # 0187
    xorq %r14, %rcx                               # 018d
    shrq $0xa, %r15                               # 0190
    xorq %r15, %rcx                               # 0194
    movq %r13, %r14                               # 0197
    movl $0x4, %r10d                              # 019a
    imulq %r10, %r14                              # 01a0
    movq -0x58(%rbp), %r10                        # 01a4
    leaq (%r10,%r14), %r14                        # 01a8
    movq %r13, %r15                               # 01ac
    subq $0x10, %r15                              # 01af
    movl $0x4, %r10d                              # 01b3
    imulq %r10, %r15                              # 01b9
    movq -0x58(%rbp), %r10                        # 01bd
    leaq (%r10,%r15), %r15                        # 01c1
    movl (%r15), %r15d                            # 01c5
    addl %esi, %r15d                              # 01c8
    subq $0x7, %r13                               # 01cb
    movl $0x4, %r10d                              # 01cf
    imulq %r10, %r13                              # 01d5
    movq -0x58(%rbp), %r10                        # 01d9
    leaq (%r10,%r13), %rsi                        # 01dd
    movl (%rsi), %esi                             # 01e1
    addl %esi, %r15d                              # 01e3
    addl %ecx, %r15d                              # 01e6
    movl %r15d, (%r14)                            # 01e9
    leaq 0x1(%r12), %rcx                          # 01ec
    cmpq $0x30, %rcx                              # 01f1
    jae .Ltarget                                  # 01f5
    movq %rcx, %r12                               # 01f7
    jmp .Ltarget                                  # 01fa
# LLVM-MCA-END

# LLVM-MCA-BEGIN schedule256.clang
    movl -0x190(%rbp,%r13,4), %ebx                # 12c0
    movl -0x18c(%rbp,%r13,4), %esi                # 12c8
    rorxl $0x7, %ebx, %r15d                       # 12d0
    rorxl $0x12, %ebx, %r14d                      # 12d6
    xorl %r15d, %r14d                             # 12dc
    rorxl $0x7, %esi, %r15d                       # 12df
    rorxl $0x12, %esi, %r12d                      # 12e5
    xorl %r15d, %r12d                             # 12eb
    movl %esi, %r15d                              # 12ee
    shrl $0x3, %r15d                              # 12f1
    xorl %r12d, %r15d                             # 12f5
    addl %ebx, %r15d                              # 12f8
    shrl $0x3, %ebx                               # 12fb
    xorl %r14d, %ebx                              # 12fe
    addl %r11d, %ebx                              # 1301
    addl -0x170(%rbp,%r13,4), %ebx                # 1304
    movl -0x15c(%rbp,%r13,4), %r11d               # 130c
    rorxl $0x11, %r11d, %r14d                     # 1314
    rorxl $0x13, %r11d, %r12d                     # 131a
    xorl %r14d, %r12d                             # 1320
    shrl $0xa, %r11d                              # 1323
    xorl %r12d, %r11d                             # 1327
    addl %ebx, %r11d                              # 132a
    movl %r11d, -0x154(%rbp,%r13,4)               # 132d
    movl -0x158(%rbp,%r13,4), %r11d               # 1335
    addl -0x16c(%rbp,%r13,4), %r15d               # 133d
    rorxl $0x11, %r11d, %ebx                      # 1345
    rorxl $0x13, %r11d, %r14d                     # 134b
    xorl %ebx, %r14d                              # 1351
    shrl $0xa, %r11d                              # 1354
    xorl %r14d, %r11d                             # 1358
    addl %r15d, %r11d                             # 135b
    movl %r11d, -0x150(%rbp,%r13,4)               # 135e
    addq $0x2, %r13                               # 1366
    movl %esi, %r11d                              # 136a
    cmpq $0x41, %r13                              # 136d
    jne .Ltarget                                  # 1371
# LLVM-MCA-END

# LLVM-MCA-BEGIN round256.puck
    rorxl $0x6, %r14d, %r8d                       # 0258
    rorxl $0xb, %r14d, %r13d                      # 025e
    xorq %r13, %r8                                # 0264
    rorxl $0x19, %r14d, %r13d                     # 0267
    xorq %r13, %r8                                # 026d
    addl -0x68(%rbp), %r8d                        # 0270
    movq %r14, %r13                               # 0274
    andq -0x70(%rbp), %r13                        # 0277
    movq %r14, %rdi                               # 027b
    notl %edi                                     # 027e
    andq %rbx, %rdi                               # 0280
    xorq %rdi, %r13                               # 0283
    addl %r13d, %r8d                              # 0286
    leaq .Ldata(%rip), %r11                       # 0289
    movl (%r11,%rcx,4), %edi                      # 0290
    addl %edi, %r8d                               # 0294
    movq %rcx, %rdi                               # 0297
    movl $0x4, %r10d                              # 029a
    imulq %r10, %rdi                              # 02a0
    movq -0x58(%rbp), %r10                        # 02a4
    leaq (%r10,%rdi), %rdi                        # 02a8
    movl (%rdi), %edi                             # 02ac
    addl %edi, %r8d                               # 02ae
    rorxl $0x2, %esi, %edi                        # 02b1
    rorxl $0xd, %esi, %r13d                       # 02b7
    xorq %r13, %rdi                               # 02bd
    rorxl $0x16, %esi, %r13d                      # 02c0
    xorq %r13, %rdi                               # 02c6
    movq %rsi, %r13                               # 02c9
    andq %r9, %r13                                # 02cc
    movq %rsi, %r15                               # 02cf
    andq %r12, %r15                               # 02d2
    xorq %r15, %r13                               # 02d5
    movq %r9, %r15                                # 02d8
    andq %r12, %r15                               # 02db
    xorq %r15, %r13                               # 02de
    addl %r13d, %edi                              # 02e1
    movq -0x60(%rbp), %r13                        # 02e4
    addl %r8d, %r13d                              # 02e8
    addl %edi, %r8d                               # 02eb
    leaq 0x1(%rcx), %rdi                          # 02ee
    cmpq $0x40, %rdi                              # 02f2
    jae .Ltarget                                  # 02f6
    movq %rdi, %rcx                               # 02f8
    movq %r12, -0x60(%rbp)                        # 02fb
    movq %r9, %r12                                # 02ff
    movq %rsi, %r9                                # 0302
    movq %r8, %rsi                                # 0305
    movq %rbx, -0x68(%rbp)                        # 0308
    movq -0x70(%rbp), %rbx                        # 030c
    movq %r14, -0x70(%rbp)                        # 0310
    movq %r13, %r14                               # 0314
    jmp .Ltarget                                  # 0317
# LLVM-MCA-END

# LLVM-MCA-BEGIN round256.clang
    movl %r9d, %esi                               # 1380
    movl %eax, %r12d                              # 1383
    movl %edx, %r15d                              # 1386
    movl %r8d, %r11d                              # 1389
    movl %ecx, %r10d                              # 138c
    movl %r14d, %edi                              # 138f
    rorxl $0x6, %r8d, %eax                        # 1392
    rorxl $0xb, %r8d, %ecx                        # 1398
    xorl %eax, %ecx                               # 139e
    rorxl $0x19, %r8d, %edx                       # 13a0
    xorl %ecx, %edx                               # 13a6
    movl %r10d, %ecx                              # 13a8
    andl %r8d, %ecx                               # 13ab
    andnl %r14d, %r8d, %eax                       # 13ae
    orl %ecx, %eax                                # 13b3
    addl %ebx, %eax                               # 13b5
    addl %edx, %eax                               # 13b7
    leaq .Ldata(%rip), %rcx                       # 13b9
    addl (%r13,%rcx), %eax                        # 13c0
    addl -0x150(%rbp,%r13), %eax                  # 13c5
    rorxl $0x2, %r9d, %ecx                        # 13cd
    rorxl $0xd, %r9d, %edx                        # 13d3
    xorl %ecx, %edx                               # 13d9
    rorxl $0x16, %r9d, %ecx                       # 13db
    xorl %edx, %ecx                               # 13e1
    movl %r15d, %edx                              # 13e3
    xorl %r12d, %edx                              # 13e6
    andl %r9d, %edx                               # 13e9
    movl %r15d, %r9d                              # 13ec
    andl %r12d, %r9d                              # 13ef
    xorl %edx, %r9d                               # 13f2
    addl %ecx, %r9d                               # 13f5
    movl -0x2c(%rbp), %r8d                        # 13f8
    addl %eax, %r8d                               # 13fc
    addl %eax, %r9d                               # 13ff
    addq $0x4, %r13                               # 1402
    movl %r14d, %ebx                              # 1406
    movl %r10d, %r14d                             # 1409
    movl %r11d, %ecx                              # 140c
    movl %r15d, -0x2c(%rbp)                       # 140f
    movl %r12d, %edx                              # 1413
    movl %esi, %eax                               # 1416
    cmpq $0x100, %r13                             # 1418
    jne .Ltarget                                  # 141f
# LLVM-MCA-END

# LLVM-MCA-BEGIN schedule384.puck
    movl $0x10, %r8d                              # 0087
    addq %rsi, %r8                                # 008d
    movq %r8, %r9                                 # 0090
    subq $0xf, %r9                                # 0093
    movl $0x8, %r10d                              # 0097
    imulq %r10, %r9                               # 009d
    movq -0x48(%rbp), %r10                        # 00a1
    leaq (%r10,%r9), %r9                          # 00a5
    movq (%r9), %r9                               # 00a9
    movq %r8, %rbx                                # 00ac
    subq $0x2, %rbx                               # 00af
    movl $0x8, %r10d                              # 00b3
    imulq %r10, %rbx                              # 00b9
    movq -0x48(%rbp), %r10                        # 00bd
    leaq (%r10,%rbx), %rbx                        # 00c1
    movq (%rbx), %rbx                             # 00c5
    rorxq $0x1, %r9, %r12                         # 00c8
    rorxq $0x8, %r9, %r13                         # 00ce
    xorq %r13, %r12                               # 00d4
    shrq $0x7, %r9                                # 00d7
    xorq %r9, %r12                                # 00db
    rorxq $0x13, %rbx, %r9                        # 00de
    rorxq $0x3d, %rbx, %r13                       # 00e4
    xorq %r13, %r9                                # 00ea
    shrq $0x6, %rbx                               # 00ed
    xorq %rbx, %r9                                # 00f1
    movq %r8, %rbx                                # 00f4
    movl $0x8, %r10d                              # 00f7
    imulq %r10, %rbx                              # 00fd
    movq -0x48(%rbp), %r10                        # 0101
    leaq (%r10,%rbx), %rbx                        # 0105
    movq %r8, %r13                                # 0109
    subq $0x10, %r13                              # 010c
    movl $0x8, %r10d                              # 0110
    imulq %r10, %r13                              # 0116
    movq -0x48(%rbp), %r10                        # 011a
    leaq (%r10,%r13), %r13                        # 011e
    movq (%r13), %r13                             # 0122
    addq %r12, %r13                               # 0126
    subq $0x7, %r8                                # 0129
    movl $0x8, %r10d                              # 012d
    imulq %r10, %r8                               # 0133
    movq -0x48(%rbp), %r10                        # 0137
    leaq (%r10,%r8), %r8                          # 013b
    movq (%r8), %r8                               # 013f
    addq %r8, %r13                                # 0142
    addq %r9, %r13                                # 0145
    movq %r13, (%rbx)                             # 0148
    leaq 0x1(%rsi), %r8                           # 014b
    cmpq $0x40, %r8                               # 014f
    jae .Ltarget                                  # 0153
    movq %r8, %rsi                                # 0155
    jmp .Ltarget                                  # 0158
# LLVM-MCA-END

# LLVM-MCA-BEGIN schedule384.clang
    movq -0x380(%rbp,%rax,8), %rsi                # 1910
    movq -0x378(%rbp,%rax,8), %rcx                # 1918
    rorxq $0x1, %rsi, %r9                         # 1920
    rorxq $0x8, %rsi, %r8                         # 1926
    xorq %r9, %r8                                 # 192c
    rorxq $0x1, %rcx, %r9                         # 192f
    rorxq $0x8, %rcx, %r10                        # 1935
    xorq %r9, %r10                                # 193b
    movq %rcx, %r9                                # 193e
    shrq $0x7, %r9                                # 1941
    xorq %r10, %r9                                # 1945
    addq %rsi, %r9                                # 1948
    shrq $0x7, %rsi                               # 194b
    xorq %r8, %rsi                                # 194f
    addq %rdx, %rsi                               # 1952
    addq -0x340(%rbp,%rax,8), %rsi                # 1955
    movq -0x318(%rbp,%rax,8), %rdx                # 195d
    rorxq $0x13, %rdx, %r10                       # 1965
    rorxq $0x3d, %rdx, %r8                        # 196b
    xorq %r10, %r8                                # 1971
    shrq $0x6, %rdx                               # 1974
    xorq %r8, %rdx                                # 1978
    addq %rsi, %rdx                               # 197b
    movq %rdx, -0x308(%rbp,%rax,8)                # 197e
    movq -0x310(%rbp,%rax,8), %rdx                # 1986
    addq -0x338(%rbp,%rax,8), %r9                 # 198e
    rorxq $0x13, %rdx, %rsi                       # 1996
    rorxq $0x3d, %rdx, %r8                        # 199c
    xorq %rsi, %r8                                # 19a2
    shrq $0x6, %rdx                               # 19a5
    xorq %r8, %rdx                                # 19a9
    addq %r9, %rdx                                # 19ac
    movq %rdx, -0x300(%rbp,%rax,8)                # 19af
    addq $0x2, %rax                               # 19b7
    movq %rcx, %rdx                               # 19bb
    cmpq $0x51, %rax                              # 19be
    jne .Ltarget                                  # 19c2
# LLVM-MCA-END

# LLVM-MCA-BEGIN round384.puck
    rorxq $0xe, %r13, %r12                        # 01bc
    rorxq $0x12, %r13, %rdi                       # 01c2
    xorq %rdi, %r12                               # 01c8
    rorxq $0x29, %r13, %rdi                       # 01cb
    xorq %rdi, %r12                               # 01d1
    movq -0x40(%rbp), %rdi                        # 01d4
    addq %r12, %rdi                               # 01d8
    movq %r13, %r12                               # 01db
    andq -0x50(%rbp), %r12                        # 01de
    movq %r13, %rcx                               # 01e2
    notq %rcx                                     # 01e5
    andq %r15, %rcx                               # 01e8
    xorq %rcx, %r12                               # 01eb
    addq %r12, %rdi                               # 01ee
    leaq .Ldata(%rip), %r11                       # 01f1
    movq (%r11,%rsi,8), %rcx                      # 01f8
    addq %rcx, %rdi                               # 01fc
    movq %rsi, %rcx                               # 01ff
    movl $0x8, %r10d                              # 0202
    imulq %r10, %rcx                              # 0208
    movq -0x48(%rbp), %r10                        # 020c
    leaq (%r10,%rcx), %rcx                        # 0210
    movq (%rcx), %rcx                             # 0214
    addq %rcx, %rdi                               # 0217
    rorxq $0x1c, %r8, %rcx                        # 021a
    rorxq $0x22, %r8, %r12                        # 0220
    xorq %r12, %rcx                               # 0226
    rorxq $0x27, %r8, %r12                        # 0229
    xorq %r12, %rcx                               # 022f
    movq %r8, %r12                                # 0232
    andq %r9, %r12                                # 0235
    movq %r8, %r14                                # 0238
    andq %rbx, %r14                               # 023b
    xorq %r14, %r12                               # 023e
    movq %r9, %r14                                # 0241
    andq %rbx, %r14                               # 0244
    xorq %r14, %r12                               # 0247
    addq %r12, %rcx                               # 024a
    movq -0x38(%rbp), %r12                        # 024d
    addq %rdi, %r12                               # 0251
    addq %rcx, %rdi                               # 0254
    leaq 0x1(%rsi), %rcx                          # 0257
    cmpq $0x50, %rcx                              # 025b
    jae .Ltarget                                  # 025f
    movq %rcx, %rsi                               # 0261
    movq %rbx, -0x38(%rbp)                        # 0264
    movq %r9, %rbx                                # 0268
    movq %r8, %r9                                 # 026b
    movq %rdi, %r8                                # 026e
    movq %r15, -0x40(%rbp)                        # 0271
    movq -0x50(%rbp), %r15                        # 0275
    movq %r13, -0x50(%rbp)                        # 0279
    movq %r12, %r13                               # 027d
    jmp .Ltarget                                  # 0280
# LLVM-MCA-END

# LLVM-MCA-BEGIN round384.clang
    movq %rax, %r9                                # 1a20
    movq %rdx, %rdi                               # 1a23
    movq %rcx, %rsi                               # 1a26
    movq %r8, %r15                                # 1a29
    movq %r13, %r8                                # 1a2c
    movq %r14, %r13                               # 1a2f
    movq %r10, %r14                               # 1a32
    rorxq $0xe, %r15, %rax                        # 1a35
    rorxq $0x12, %r15, %rcx                       # 1a3b
    xorq %rax, %rcx                               # 1a41
    rorxq $0x29, %r15, %rax                       # 1a44
    xorq %rcx, %rax                               # 1a4a
    movq %r13, %rcx                               # 1a4d
    andq %r15, %rcx                               # 1a50
    andnq %r10, %r15, %r10                        # 1a53
    orq %rcx, %r10                                # 1a58
    addq %rbx, %r10                               # 1a5b
    addq %rax, %r10                               # 1a5e
    leaq .Ldata(%rip), %rax                       # 1a61
    addq (%r12,%rax), %r10                        # 1a68
    addq -0x300(%rbp,%r12), %r10                  # 1a6c
    rorxq $0x1c, %r9, %rax                        # 1a74
    rorxq $0x22, %r9, %rcx                        # 1a7a
    xorq %rax, %rcx                               # 1a80
    rorxq $0x27, %r9, %rdx                        # 1a83
    xorq %rcx, %rdx                               # 1a89
    movq %rsi, %rcx                               # 1a8c
    xorq %rdi, %rcx                               # 1a8f
    andq %r9, %rcx                                # 1a92
    movq %rsi, %rax                               # 1a95
    andq %rdi, %rax                               # 1a98
    xorq %rcx, %rax                               # 1a9b
    addq %rdx, %rax                               # 1a9e
    addq %r10, %r8                                # 1aa1
    addq %r10, %rax                               # 1aa4
    addq $0x8, %r12                               # 1aa7
    movq %r14, -0x78(%rbp)                        # 1aab
    movq %r14, %rbx                               # 1aaf
    movq %r13, %r11                               # 1ab2
    movq %r13, %r10                               # 1ab5
    movq %r15, %r14                               # 1ab8
    movq %rsi, %r13                               # 1abb
    movq %rdi, %rcx                               # 1abe
    movq %r9, %rdx                                # 1ac1
    cmpq $0x280, %r12                             # 1ac4
    jne .Ltarget                                  # 1acb
# LLVM-MCA-END

# LLVM-MCA-BEGIN mont.puck
    movq -0x48(%rbp), %r13                        # 004a
    movl $0x8, %r10d                              # 004e
    imulq %r10, %r13                              # 0054
    movq -0x38(%rbp), %r10                        # 0058
    leaq (%r10,%r13), %r13                        # 005c
    movq (%r13), %r13                             # 0060
    movl $0x0, %r14d                              # 0064
    movl $0x0, %r15d                              # 006a
.rept 5
    movq %r14, %rcx                               # 0070
    movl $0x8, %r10d                              # 0073
    imulq %r10, %rcx                              # 0079
    leaq (%rbx,%rcx), %rcx                        # 007d
    movq %r14, %rsi                               # 0081
    movl $0x8, %r10d                              # 0084
    imulq %r10, %rsi                              # 008a
    leaq (%rdi,%rsi), %rsi                        # 008e
    movq (%rsi), %rsi                             # 0092
    movq %rsi, %rdx                               # 0095
    mulxq %r13, %rsi, %r9                         # 0098
    movq (%rcx), %r12                             # 009d
    addq %r12, %rsi                               # 00a0
    adcq $0x0, %r9                                # 00a3
    addq %r15, %rsi                               # 00a7
    adcq $0x0, %r9                                # 00aa
    movq %rsi, (%rcx)                             # 00ae
    leaq 0x1(%r14), %rcx                          # 00b1
    cmpq $0x6, %rcx                               # 00b5
    jae .Ltarget                                  # 00b9
    movq %rcx, %r14                               # 00bb
    movq %r9, %r15                                # 00be
    jmp .Ltarget                                  # 00c1
.endr
    movq %r14, %rcx                               # 0070
    movl $0x8, %r10d                              # 0073
    imulq %r10, %rcx                              # 0079
    leaq (%rbx,%rcx), %rcx                        # 007d
    movq %r14, %rsi                               # 0081
    movl $0x8, %r10d                              # 0084
    imulq %r10, %rsi                              # 008a
    leaq (%rdi,%rsi), %rsi                        # 008e
    movq (%rsi), %rsi                             # 0092
    movq %rsi, %rdx                               # 0095
    mulxq %r13, %rsi, %r9                         # 0098
    movq (%rcx), %r12                             # 009d
    addq %r12, %rsi                               # 00a0
    adcq $0x0, %r9                                # 00a3
    addq %r15, %rsi                               # 00a7
    adcq $0x0, %r9                                # 00aa
    movq %rsi, (%rcx)                             # 00ae
    leaq 0x1(%r14), %rcx                          # 00b1
    cmpq $0x6, %rcx                               # 00b5
    jae .Ltarget                                  # 00b9
    movq 0x30(%rbx), %rcx                         # 00c3
    addq %r9, %rcx                                # 00c7
    setb %r10b                                    # 00ca
    movzbl %r10b, %r10d                           # 00ce
    movq %r10, %rsi                               # 00d2
    movq %rcx, 0x30(%rbx)                         # 00d5
    movl $0x0, %eax                               # 00d9
    movl $0x1, %r10d                              # 00de
    testq %rsi, %rsi                              # 00e4
    cmovneq %r10, %rax                            # 00e7
    movq %rax, %rcx                               # 00eb
    movq %rcx, 0x38(%rbx)                         # 00ee
    movq (%rbx), %rcx                             # 00f2
    imulq -0x40(%rbp), %rcx                       # 00f5
    leaq (%r8), %rsi                              # 00fa
    movq (%rsi), %rsi                             # 00fd
    movq %rcx, %rdx                               # 0100
    mulxq %rsi, %rsi, %r9                         # 0103
    movq (%rbx), %r12                             # 0108
    addq %r12, %rsi                               # 010b
    adcq $0x0, %r9                                # 010e
    movl $0x0, %esi                               # 0112
.rept 4
    movl $0x1, %r12d                              # 0117
    addq %rsi, %r12                               # 011d
    movq %r12, %r13                               # 0120
    movl $0x8, %r10d                              # 0123
    imulq %r10, %r13                              # 0129
    leaq (%r8,%r13), %r13                         # 012d
    movq (%r13), %r13                             # 0131
    movq %rcx, %rdx                               # 0135
    mulxq %r13, %r13, %r14                        # 0138
    movq %r12, %r15                               # 013d
    movl $0x8, %r10d                              # 0140
    imulq %r10, %r15                              # 0146
    leaq (%rbx,%r15), %r15                        # 014a
    movq (%r15), %r15                             # 014e
    addq %r15, %r13                               # 0151
    adcq $0x0, %r14                               # 0154
    addq %r9, %r13                                # 0158
    adcq $0x0, %r14                               # 015b
    subq $0x1, %r12                               # 015f
    movl $0x8, %r10d                              # 0163
    imulq %r10, %r12                              # 0169
    leaq (%rbx,%r12), %r12                        # 016d
    movq %r13, (%r12)                             # 0171
    leaq 0x1(%rsi), %r12                          # 0175
    cmpq $0x5, %r12                               # 0179
    jae .Ltarget                                  # 017d
    movq %r12, %rsi                               # 017f
    movq %r14, %r9                                # 0182
    jmp .Ltarget                                  # 0185
.endr
    movl $0x1, %r12d                              # 0117
    addq %rsi, %r12                               # 011d
    movq %r12, %r13                               # 0120
    movl $0x8, %r10d                              # 0123
    imulq %r10, %r13                              # 0129
    leaq (%r8,%r13), %r13                         # 012d
    movq (%r13), %r13                             # 0131
    movq %rcx, %rdx                               # 0135
    mulxq %r13, %r13, %r14                        # 0138
    movq %r12, %r15                               # 013d
    movl $0x8, %r10d                              # 0140
    imulq %r10, %r15                              # 0146
    leaq (%rbx,%r15), %r15                        # 014a
    movq (%r15), %r15                             # 014e
    addq %r15, %r13                               # 0151
    adcq $0x0, %r14                               # 0154
    addq %r9, %r13                                # 0158
    adcq $0x0, %r14                               # 015b
    subq $0x1, %r12                               # 015f
    movl $0x8, %r10d                              # 0163
    imulq %r10, %r12                              # 0169
    leaq (%rbx,%r12), %r12                        # 016d
    movq %r13, (%r12)                             # 0171
    leaq 0x1(%rsi), %r12                          # 0175
    cmpq $0x5, %r12                               # 0179
    jae .Ltarget                                  # 017d
    movq 0x30(%rbx), %rcx                         # 0187
    addq %r14, %rcx                               # 018b
    setb %r10b                                    # 018e
    movzbl %r10b, %r10d                           # 0192
    movq %r10, %rsi                               # 0196
    movq %rcx, 0x28(%rbx)                         # 0199
    movq 0x38(%rbx), %rcx                         # 019d
    movl $0x0, %eax                               # 01a1
    movl $0x1, %r10d                              # 01a6
    testq %rsi, %rsi                              # 01ac
    cmovneq %r10, %rax                            # 01af
    movq %rax, %rsi                               # 01b3
    addq %rsi, %rcx                               # 01b6
    movq %rcx, 0x30(%rbx)                         # 01b9
    movq -0x48(%rbp), %rcx                        # 01bd
    addq $0x1, %rcx                               # 01c1
    cmpq $0x6, %rcx                               # 01c5
    jae .Ltarget                                  # 01c9
    movq %rcx, -0x48(%rbp)                        # 01cb
    jmp .Ltarget                                  # 01cf
# LLVM-MCA-END

# LLVM-MCA-BEGIN mont.clang
    movq %r9, -0xb8(%rbp)                         # 1c00
    movq %r8, -0x30(%rbp)                         # 1c07
    movq -0xa8(%rbp), %rdx                        # 1c0b
    movq (%rdx,%r8,8), %rdx                       # 1c12
    mulxq -0x78(%rbp), %r10, %r9                  # 1c16
    mulxq -0x70(%rbp), %r11, %r8                  # 1c1c
    addq %rdi, %r10                               # 1c22
    adcq %r13, %r9                                # 1c25
    setb %dil                                     # 1c28
    movzbl %dil, %ebx                             # 1c2c
    addq %r11, %r9                                # 1c30
    adcq %r8, %rbx                                # 1c33
    mulxq -0x68(%rbp), %r11, %rdi                 # 1c36
    xorl %r8d, %r8d                               # 1c3c
    addq %rsi, %rbx                               # 1c3f
    setb %r8b                                     # 1c42
    addq %r11, %rbx                               # 1c46
    mulxq -0x60(%rbp), %r11, %rsi                 # 1c49
    adcq %rdi, %r8                                # 1c4f
    xorl %r12d, %r12d                             # 1c52
    addq %rcx, %r8                                # 1c55
    setb %r12b                                    # 1c58
    addq %r11, %r8                                # 1c5c
    adcq %rsi, %r12                               # 1c5f
    mulxq -0x90(%rbp), %rsi, %rcx                 # 1c62
    xorl %r15d, %r15d                             # 1c6b
    addq %rax, %r12                               # 1c6e
    setb %r15b                                    # 1c71
    addq %rsi, %r12                               # 1c75
    mulxq -0x88(%rbp), %rdx, %rax                 # 1c78
    adcq %rcx, %r15                               # 1c81
    xorl %r11d, %r11d                             # 1c84
    addq %r14, %r15                               # 1c87
    setb %r11b                                    # 1c8a
    addq %rdx, %r15                               # 1c8e
    adcq %rax, %r11                               # 1c91
    movq %r10, %r14                               # 1c94
    imulq -0xb0(%rbp), %r14                       # 1c97
    movq %r14, %rdx                               # 1c9f
    mulxq -0xa0(%rbp), %rax, %rdi                 # 1ca2
    addq %r10, %rax                               # 1cab
    movq -0x98(%rbp), %rdx                        # 1cae
    mulxq %r14, %rcx, %rax                        # 1cb5
    adcq %r9, %rdi                                # 1cba
    setb %dl                                      # 1cbd
    movzbl %dl, %r13d                             # 1cc0
    addq %rcx, %rdi                               # 1cc4
    movq -0x80(%rbp), %rdx                        # 1cc7
    mulxq %r14, %rdx, %rcx                        # 1ccb
    adcq %rax, %r13                               # 1cd0
    xorl %esi, %esi                               # 1cd3
    addq %rbx, %r13                               # 1cd5
    setb %sil                                     # 1cd8
    addq %rdx, %r13                               # 1cdc
    adcq %rcx, %rsi                               # 1cdf
    movq -0x58(%rbp), %rdx                        # 1ce2
    mulxq %r14, %rdx, %rax                        # 1ce6
    xorl %ecx, %ecx                               # 1ceb
    addq %r8, %rsi                                # 1ced
    setb %cl                                      # 1cf0
    addq %rdx, %rsi                               # 1cf3
    adcq %rax, %rcx                               # 1cf6
    xorl %eax, %eax                               # 1cf9
    addq %r12, %rcx                               # 1cfb
    movq -0x38(%rbp), %rdx                        # 1cfe
    mulxq %r14, %r8, %rdx                         # 1d02
    setb %al                                      # 1d07
    addq %r8, %rcx                                # 1d0a
    adcq %rdx, %rax                               # 1d0d
    xorl %r8d, %r8d                               # 1d10
    addq %r15, %rax                               # 1d13
    movq -0x40(%rbp), %rdx                        # 1d16
    mulxq %r14, %r9, %rdx                         # 1d1a
    setb %r8b                                     # 1d1f
    addq %r9, %rax                                # 1d23
    adcq %rdx, %r8                                # 1d26
    xorl %edx, %edx                               # 1d29
    addq -0xb8(%rbp), %r11                        # 1d2b
    setb %dl                                      # 1d32
    movq %r11, %r14                               # 1d35
    addq %r8, %r14                                # 1d38
    movq -0x30(%rbp), %r8                         # 1d3b
    adcq $0x0, %rdx                               # 1d3f
    incq %r8                                      # 1d43
    movq %rdx, %r9                                # 1d46
    cmpq $0x6, %r8                                # 1d49
    jne .Ltarget                                  # 1d4d
# LLVM-MCA-END

# LLVM-MCA-BEGIN verify.puck
    movl $0x17f, %r13d                            # 0882
    subq %r14, %r13                               # 0888
    movq %rbx, %rdi                               # 088b
    movq %rbx, %rsi                               # 088e
    callq .Ltarget                                # 0891
    movl $0x40, %r10d                             # 0896
    movq %r13, %rax                               # 089c
    xorl %edx, %edx                               # 089f
    divl %r10d                                    # 08a1
    movq %rax, %rcx                               # 08a4
    movl $0x8, %r10d                              # 08a7
    imulq %r10, %rcx                              # 08ad
    movq -0x60(%rbp), %r10                        # 08b1
    leaq (%r10,%rcx), %rcx                        # 08b5
    movq (%rcx), %rcx                             # 08b9
    movl $0x40, %r10d                             # 08bc
    movq %r13, %rax                               # 08c2
    xorl %edx, %edx                               # 08c5
    divl %r10d                                    # 08c7
    movq %rdx, %rsi                               # 08ca
    shrxq %rsi, %rcx, %rcx                        # 08cd
    andq $0x1, %rcx                               # 08d2
    testq %rcx, %rcx                              # 08d6
    setne %al                                     # 08d9
    movzbl %al, %r12d                             # 08dc
    movl $0x40, %r10d                             # 08e0
    movq %r13, %rax                               # 08e6
    xorl %edx, %edx                               # 08e9
    divl %r10d                                    # 08eb
    movq %rax, %rcx                               # 08ee
    movl $0x8, %r10d                              # 08f1
    imulq %r10, %rcx                              # 08f7
    movq -0x68(%rbp), %r10                        # 08fb
    leaq (%r10,%rcx), %rcx                        # 08ff
    movq (%rcx), %rcx                             # 0903
    movl $0x40, %r10d                             # 0906
    movq %r13, %rax                               # 090c
    xorl %edx, %edx                               # 090f
    divl %r10d                                    # 0911
    movq %rdx, %r13                               # 0914
    shrxq %r13, %rcx, %rcx                        # 0917
    andq $0x1, %rcx                               # 091c
    testq %rcx, %rcx                              # 0920
    setne %al                                     # 0923
    movzbl %al, %r13d                             # 0926
    movq %r12, %rcx                               # 092a
    andq %r13, %rcx                               # 092d
    testq %rcx, %rcx                              # 0930
    je .Ltarget                                   # 0933
    movq %rbx, %rdi                               # 0935
    movq -0x78(%rbp), %rsi                        # 0938
    movq %rbx, %rdx                               # 093c
    callq .Ltarget                                # 093f
    movq %r13, %rcx                               # 0944
    xorq $0x1, %rcx                               # 0947
    andq %r12, %rcx                               # 094b
    testq %rcx, %rcx                              # 094e
    je .Ltarget                                   # 0951
    xorq $0x1, %r12                               # 0962
    andq %r12, %r13                               # 0966
    testq %r13, %r13                              # 0969
    je .Ltarget                                   # 096c
    leaq 0x1(%r14), %rcx                          # 097c
    cmpq $0x180, %rcx                             # 0980
    jae .Ltarget                                  # 0987
    movq %rcx, %r14                               # 0989
    jmp .Ltarget                                  # 098c
# LLVM-MCA-END

# LLVM-MCA-BEGIN verify.clang
    addl $-0x1, %ebx                              # 2352
    jae .Ltarget                                  # 2355
    movq %r13, %rdi                               # 2357
    movq %r13, %rsi                               # 235a
    vzeroupper                                    # 235d
    callq .Ltarget                                # 2360
    movl %ebx, %ecx                               # 2365
    shrl $0x6, %ecx                               # 2367
    movq -0x390(%rbp,%rcx,8), %rax                # 236a
    movq -0x360(%rbp,%rcx,8), %rcx                # 2372
    movq %rax, %rdx                               # 237a
    orq %rcx, %rdx                                # 237d
    btq %rbx, %rdx                                # 2380
    jae .Ltarget                                  # 2384
    shlxq %rbx, %r15, %rdx                        # 2386
    movq %r12, %rsi                               # 238b
    testq %rdx, %rcx                              # 238e
    jne .Ltarget                                  # 2391
    testq %rdx, %rax                              # 2340
    cmoveq %r14, %rsi                             # 2343
    movq %r13, %rdi                               # 2347
    movq %r13, %rdx                               # 234a
    callq .Ltarget                                # 234d
# LLVM-MCA-END

# LLVM-MCA-BEGIN div.puck
    movq %rcx, %rax                               # 0005
    movl $0x10, %r11d                             # 0008
    imulq %r11, %rax                              # 000e
    addq %rdi, %rax                               # 0012
    movq %rax, %r8                                # 0015
    movq (%r8), %r9                               # 0018
    movq 0x8(%r8), %r8                            # 001b
    movq %r8, %r11                                # 001f
    movq %r9, %rax                                # 0022
    movq %rax, %r10                               # 0025
    xorq %r11, %r10                               # 0028
    sarq $0x3f, %r10                              # 002b
    movq %rax, %rdx                               # 002f
    sarq $0x3f, %rdx                              # 0032
    xorq %rdx, %rax                               # 0036
    subq %rdx, %rax                               # 0039
    movq %r11, %rdx                               # 003c
    sarq $0x3f, %rdx                              # 003f
    xorq %rdx, %r11                               # 0043
    subq %rdx, %r11                               # 0046
    movq %rax, %rdx                               # 0049
    shrq $0x30, %rdx                              # 004c
    shlq $0x10, %rax                              # 0050
    cmpq %r11, %rdx                               # 0054
    jae .Ltarget                                  # 0057
    divq %r11                                     # 0059
    testq %rax, %rax                              # 005c
    js .Ltarget                                   # 005f
    addq %rdx, %rdx                               # 0061
    cmpq %r11, %rdx                               # 0064
    jb .Ltarget                                   # 0067
    xorq %r10, %rax                               # 007a
    subq %r10, %rax                               # 007d
    movq %rax, %r9                                # 0080
    leaq (%rsi,%rcx,8), %r8                       # 0083
    movq %r9, (%r8)                               # 0087
    leaq 0x1(%rcx), %r8                           # 008a
    cmpq $0x800, %r8                              # 008e
    jae .Ltarget                                  # 0095
    movq %r8, %rcx                                # 0097
    jmp .Ltarget                                  # 009a
# LLVM-MCA-END

# LLVM-MCA-BEGIN div.clang
    movq (%rdi,%r8,2), %r10                       # 0571
    movq 0x8(%rdi,%r8,2), %r11                    # 0575
    movq %r10, %rax                               # 057a
    negq %rax                                     # 057d
    cmovsq %r10, %rax                             # 0580
    movq %r11, %rbx                               # 0584
    negq %rbx                                     # 0587
    cmovsq %r11, %rbx                             # 058a
    movq %rax, %rdx                               # 058e
    shrq $0x30, %rdx                              # 0591
    movq %rcx, %r14                               # 0595
    cmpq %rbx, %rdx                               # 0598
    jae .Ltarget                                  # 059b
    shlq $0x10, %rax                              # 059d
    divq %rbx                                     # 05a1
    movq %rcx, %r14                               # 05a4
    cmpq %r9, %rax                                # 05a7
    ja .Ltarget                                   # 05aa
    addq %rdx, %rdx                               # 05ac
    movl $0x1, %r14d                              # 05af
    cmpq %rbx, %rdx                               # 05b5
    ja .Ltarget                                   # 05b8
    sete %dl                                      # 05ba
    movl %eax, %ebx                               # 05bd
    andb %dl, %bl                                 # 05bf
    movzbl %bl, %r14d                             # 05c1
    jmp .Ltarget                                  # 05c5
    addq %rax, %r14                               # 0550
    movq %r14, %rax                               # 0553
    negq %rax                                     # 0556
    xorq %r10, %r11                               # 0559
    cmovnsq %r14, %rax                            # 055c
    movq %rax, (%rsi,%r8)                         # 0560
    addq $0x8, %r8                                # 0564
    cmpq $0x4000, %r8                             # 0568
    je .Ltarget                                   # 056f
# LLVM-MCA-END
