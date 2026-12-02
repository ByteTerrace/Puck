@ SPDX-License-Identifier: Apache-2.0 OR MIT
@ Copyright (c) 2026 ByteTerrace
@
@ The firmware's ARM-state code: the exception vectors, cold and fast boot,
@ SoftReset and the MultiBoot hand-off, and the SWI and IRQ dispatchers.
@ ByteTerrace wrote it from GBATEK's description of the BIOS (its RAM usage
@ table, SoftReset, and the SWI and IRQ conventions) and the ARM7TDMI
@ exception model. Every service behind the SWI dispatcher is Thumb C.
@
@ Interworking is explicit. ARM code calls Thumb C through `call_thumb`, and
@ every routine C calls has a Thumb entry that switches itself to ARM state,
@ so no call relies on a linker-generated veneer.
.syntax unified
.cpu arm7tdmi

@ Program status words: mode in bits 0-4, T = bit 5, F = bit 6, I = bit 7.
.equ PSR_I,           0x80
.equ PSR_SYS,         0x1F          @ System mode, IRQ and FIQ enabled
.equ PSR_SYS_NO_IRQ,  0x9F          @ System mode, IRQ masked
.equ PSR_SYS_MASKED,  0xDF          @ System mode, IRQ and FIQ masked
.equ PSR_IRQ_MASKED,  0xD2          @ IRQ mode, IRQ and FIQ masked
.equ PSR_SVC_MASKED,  0xD3          @ Supervisor mode, IRQ and FIQ masked

@ The top of on-chip work RAM that GBATEK assigns to the BIOS.
.equ STACK_SYS,       0x03007F00    @ System and User stack
.equ STACK_IRQ,       0x03007FA0    @ six words per interrupt
.equ STACK_SVC,       0x03007FE0    @ four words per SWI at most
.equ RESERVED_BASE,   0x03007E00    @ SoftReset clears the 0x200 bytes from here
.equ RESERVED_BYTES,  0x200
.equ RESET_FLAG,      0x03007FFA    @ SoftReset target: zero is ROM, else EWRAM

@ I/O. The program's IRQ handler pointer at 0x03007FFC is read through its
@ mirror at 0x03FFFFFC, the word just below the I/O base.
.equ IO_BASE,         0x04000000
.equ IO_SOUNDBIAS,    0x088
.equ IO_POSTFLG,      0x300

@ Program entry points.
.equ ENTRY_ROM,       0x08000000
.equ ENTRY_EWRAM,     0x02000000
.equ ENTRY_DOWNLOAD,  0x020000C0    @ a MultiBoot program starts past its header

@ Calls a Thumb C function from ARM state. ARMv4T has no BLX: LR takes the
@ address after the BX, since PC reads eight bytes ahead, and the BX enters
@ Thumb state through bit 0 of the function's address.
.macro call_thumb function
    ldr     r12, =\function
    mov     lr, pc
    bx      r12
.endm

@ Starts a routine that Thumb C calls directly. The Thumb entry switches to
@ ARM state and runs on into the ARM code that follows the macro. BX PC reads
@ four bytes ahead of a word-aligned BX, so it lands on that ARM code.
.macro thumb_entry name
    .thumb
    .balign 4
    .global \name
    .type   \name, %function
    .thumb_func
\name:
    bx      pc
    nop
    .arm
.endm

@ Sets one exception mode's banked stack pointer and clears its LR and SPSR.
.macro bank psr, stack
    msr     cpsr_c, #\psr
    ldr     sp, =\stack
    mov     lr, #0
    msr     spsr_fsxc, lr
.endm

.section .vectors,"ax",%progbits
.arm
.global puck_vectors
.type   puck_vectors, %function
puck_vectors:
    @ The ARM7TDMI vector table. The console raises only reset, SWI and IRQ.
    @ Every other vector holds the CPU on its own address, in the mode the
    @ exception entered, and the emulator reports that as an execution fault.
    b       cold_boot               @ 0x00 reset
    b       .                       @ 0x04 undefined instruction
    b       swi_entry               @ 0x08 software interrupt
    b       .                       @ 0x0C prefetch abort
    b       .                       @ 0x10 data abort
    b       .                       @ 0x14 reserved
    b       irq_entry               @ 0x18 IRQ
    b       .                       @ 0x1C FIQ

@ 0x20, the fast-boot entry: a cold boot without the wordmark, the chime or
@ the MultiBoot receiver.
.global puck_fast_boot
.type   puck_fast_boot, %function
puck_fast_boot:
    mov     r4, #0
    b       boot

@ HardReset (SWI 26h) restarts through the same path as the reset vector.
thumb_entry puck_reset
cold_boot:
    mov     r4, #1                  @ present, and receive a download if asked
boot:
    msr     cpsr_c, #PSR_SYS_MASKED
    ldr     sp, =STACK_SYS
    mov     r0, #0xFF
    call_thumb puck_register_reset
    cmp     r4, #0
    beq     1f
    call_thumb puck_boot            @ does not return after a download
    mov     r0, #0xFF
    call_thumb puck_register_reset
1:  mov     r0, #IO_BASE
    mov     r1, #0x200
    strh    r1, [r0, #IO_SOUNDBIAS] @ the bias level the boot leaves
    mov     r1, #1
    strb    r1, [r0, #IO_POSTFLG]   @ marks the first boot as done
    mov     r4, #ENTRY_ROM
    b       launch

@ SoftReset (SWI 00h) restarts the program in ROM or EWRAM, as the flag at
@ 0x03007FFA selects. The flag is read before launch clears it.
thumb_entry puck_soft_reset
    ldr     r0, =RESET_FLAG
    ldrb    r0, [r0]
    cmp     r0, #0
    moveq   r4, #ENTRY_ROM
    movne   r4, #ENTRY_EWRAM
    b       launch

@ The MultiBoot receiver hands the CPU to the program it downloaded.
thumb_entry puck_download_enter
    ldr     r4, =ENTRY_DOWNLOAD

@ Starts the program at r4 in the state SoftReset leaves: the Supervisor and
@ IRQ banks hold their stacks with LR and SPSR clear, the reserved top of
@ work RAM is zero, r0-r12 are zero, and the CPU is in System mode with
@ interrupts enabled and LR naming the entry it jumps to.
launch:
    bank    PSR_SVC_MASKED, STACK_SVC
    bank    PSR_IRQ_MASKED, STACK_IRQ
    msr     cpsr_c, #PSR_SYS_MASKED
    ldr     sp, =STACK_SYS
    mov     r0, #0
    mov     r1, #0
    mov     r2, #0
    mov     r3, #0
    ldr     r5, =RESERVED_BASE
    add     r6, r5, #RESERVED_BYTES
2:  stmia   r5!, {r0-r3}
    cmp     r5, r6
    blo     2b
    sub     r5, r5, #RESERVED_BYTES
    mov     lr, r4
    ldmia   r5, {r0-r12}            @ thirteen words from the window just cleared
    msr     cpsr_fsxc, #PSR_SYS
    bx      lr

@ SWI. The service runs in System mode on the caller's stack and keeps the
@ caller's IRQ mask, so a service can wait for an interrupt and an IRQ
@ handler can call a service itself. The Supervisor stack holds three words
@ a call: the caller's r12, the return address and the caller's CPSR, which
@ a nested SWI would otherwise overwrite in the banked LR and SPSR. Results
@ return in r0-r3 and every other register of the caller is preserved.
swi_entry:
    stmfd   sp!, {r12, lr}
    mrs     r12, spsr
    str     r12, [sp, #-4]!
    tst     r12, #PSR_I
    ldrb    r12, [lr, #-2]          @ a Thumb SWI's imm8, an ARM SWI's bits 16-23
    msreq   cpsr_c, #PSR_SYS
    msrne   cpsr_c, #PSR_SYS_NO_IRQ
    stmfd   sp!, {r0-r3, lr}        @ the PuckSwiFrame and the caller's LR
    mov     r0, sp
    mov     r1, r12
    call_thumb puck_dispatch
    ldmfd   sp!, {r0-r3, lr}
    msr     cpsr_c, #PSR_SVC_MASKED
    ldr     r12, [sp], #4
    msr     spsr_fsxc, r12
    ldmfd   sp!, {r12, pc}^         @ return, restoring the caller's CPSR

@ IRQ, in GBATEK's convention: six words on the IRQ stack (r0-r3, r12 and the
@ return address), then the handler whose address the program stored at
@ 0x03007FFC, entered in ARM state with r0 = 0x04000000 and LR pointing back
@ here. The handler returns with BX LR.
irq_entry:
    stmfd   sp!, {r0-r3, r12, lr}
    mov     r0, #IO_BASE
    mov     lr, pc                  @ the LDMFD below
    ldr     pc, [r0, #-4]
    ldmfd   sp!, {r0-r3, r12, lr}
    subs    pc, lr, #4              @ resume the interrupted instruction

@ u32 puck_mul_hi(u32 left, u32 right): the high word of the unsigned 64-bit
@ product. Thumb has no long multiply, so the routine runs UMULL in ARM state
@ and BX LR returns to the Thumb caller.
thumb_entry puck_mul_hi
    umull   r2, r3, r0, r1
    mov     r0, r3
    bx      lr

@ void puck_delay(u32 iterations): a countdown of four cycles an iteration
@ from the zero-wait BIOS ROM (SUBS and a taken branch), for MultiBoot's
@ settling times. Zero iterations returns at once.
.thumb
.balign 2
.global puck_delay
.type   puck_delay, %function
.thumb_func
puck_delay:
    subs    r0, r0, #1
    bgt     puck_delay
    bx      lr

.ltorg
