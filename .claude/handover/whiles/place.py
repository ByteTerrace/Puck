# Light.whiles by 139 and by loops-that-leave at each byte of a line of 64: python3 place.py [step] . Whole programs by as and ld, cycles by perf, thread 2.
# ahead: the loop of the branch with its ways out behind the loop's end and in front of the ret.
# The loop is that of the listing, byte for byte. The number is where its head (cmp rcx, rdx) begins in a line; the head of the listing begins at 0.
import json,os,re,statistics as st,subprocess,sys
D='/home/deck/Source/Puck/out/bench/l136/place/'; os.makedirs(D,exist_ok=True); N=8000
HEAD='''  cmp rcx, rdx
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
'''
END='''6:
  test esi, esi
  lea r8, [r8 + 1]
  jne 2b
'''
AWAY='''5:
  xor ecx, ecx
  xor esi, esi
'''
# direct: the question asked by its compare, each way out a jump of its own, the trap still jumped over: two taken jumps a turn.
# behind: the trap behind the ret as well: the jump back is the only one taken.
# threejumps: the branch with its trap behind, so the jmp and the jump back are left: two taken jumps, one of them the jmp.
DIRECT='''  cmp rcx, rdx
  jae 5f
  mov rdi, qword ptr [r9 + 8*rcx]
  cmp r10, rdi
  je 5f
  cmp r8d, -1
%s
  xor rax, rdi
  add rcx, 1
  lea r8, [r8 + 1]
  jmp 2b
5:
  ret
%s'''
TRAP='  .byte 0x67, 0x0f, 0xb9, 0x40, 0, 0x66, 0x90\n'
def body(k,pad=0):
    if k=='direct': return DIRECT%('  jne 3f\n'+TRAP+'3:','')
    if k=='behind': return DIRECT%('  je 7f','7:\n'+TRAP)
    if k=='threejumps': return HEAD.replace('  jne 3f\n','  je 7f\n').replace(TRAP,'')+END+'  ret\n'+AWAY+'  jmp 6b\n7:\n'+TRAP
    p=('  .nops %d\n'%pad) if pad else ''
    if k=='139': return HEAD+'  jmp 6f\n'+AWAY+p+END+'  ret\n'
    if k=='ahead': return HEAD+p+END+'  jmp 9f\n'+AWAY+'  jmp 6b\n9:\n  ret\n' # the ways out behind the loop, in front of the ret
    return HEAD+p+END+'  ret\n'+AWAY+'  jmp 6b\n'
def make(k,off,pad=0):
    n=D+'%s-%d-%d'%(k,off,pad)
    open(n+'.s','w').write('''.intel_syntax noprefix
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
  mov ebx, %d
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
%s
f:
2:
%s
  .bss
  .p2align 12
of: .skip 32768
'''%(N,'  .nops %d'%off if off else '',body(k,pad)))
    subprocess.run(['as',n+'.s','-o',n+'.o'],check=True); subprocess.run(['ld',n+'.o','-o',n],check=True); return n
def cycles(n):
    q=subprocess.run(['perf','stat','-x,','-e','cycles:u,ex_ret_brn_misp:u','taskset','-c','2',n],capture_output=True,text=True); l=[x.split(',') for x in q.stderr.splitlines() if x.count(',')>3]
    return float(l[0][0])/N/4096,(float(l[1][0])/N if len(l)>1 and l[1][0][:1].isdigit() else -1),q.returncode
KINDS=('139','leave','ahead'); JUMPS={'139':[(3,5),(22,24),(28,30),(44,46),(60,62)],'leave':[(3,5),(22,24),(28,30),(44,46),(54,56)]}; JUMPS['ahead']=JUMPS['leave'] # in the loop, from its head: jae, je, jne, jmp, jne back
GROUPS=(['ex_ret_brn_misp','bp_l1_btb_correct','bp_l2_btb_correct','bp_de_redirect'],['de_dis_uops_from_decoder.decoder_dispatched','de_dis_uops_from_decoder.opcache_dispatched','ic_oc_mode_switch.oc_ic_mode_switch','ic_oc_mode_switch.ic_oc_mode_switch'],['de_dis_uop_queue_empty_di0','ic_fetch_stall.ic_stall_dq_empty','ex_ret_brn_tkn','bp_snp_re_sync'])
def counts(n):
    r={}
    for g in GROUPS:
        q=subprocess.run(['perf','stat','-x,','-e',','.join(['cycles:u']+[e+':u' for e in g]),'taskset','-c','2',n],capture_output=True,text=True)
        for l in q.stderr.splitlines():
            f=l.split(',')
            if len(f)>4 and re.match(r'[0-9.]+$',f[0]): r[f[2].split(':')[0]]=float(f[0])/N/4096
    return r
def lies(k,o):
    w=[]; names=('jae','je','jne','jmp','back')
    for (a,b),n in zip(JUMPS[k],names):
        a+=o; b+=o-1
        for s in (64,32):
            if a//s!=b//s: w.append('%s crosses %d'%(n,s)); break
            if (b+1)%s==0: w.append('%s ends at %d'%(n,s)); break
    c={}
    for a,b in JUMPS[k]: c[(b+o-1)//64]=c.get((b+o-1)//64,0)+1
    return '; '.join(w)+' | jumps a line of 64: '+' '.join(str(c[x]) for x in sorted(c))
if __name__=='__main__':
    step=int(sys.argv[1]) if len(sys.argv)>1 else 1; P=[(k,o) for o in range(0,64,step) for k in KINDS]; F={x:make(*x) for x in P}; R={}
    subprocess.run(['taskset','-c','2','timeout','5','sh','-c','while :; do :; done'])
    for t in range(5):
        for x in (P if t%2==0 else P[::-1]): R.setdefault(x,[]).append(cycles(F[x]))
    print('answers',{r[2] for v in R.values() for r in v}); M={x:st.median(r[0] for r in v) for x,v in R.items()}
    for k in KINDS: print(k,' '.join('%d:%.2f'%(o,M[k,o]) for o in range(0,64,step)),'\n   widest %.2f'%max(max(r[0] for r in v)-min(r[0] for r in v) for x,v in R.items() if x[0]==k),'wrong a call, most',max(r[1] for o in range(0,64,step) for r in R[k,o]))
    C={x:counts(F[x]) for x in P}
    json.dump({'%s %d'%x:[R[x],C[x],lies(*x)] for x in P},open(D+'place.json','w'))
    low=min(M.values()); print('places that cost a quarter more than the least, and beside them'); show=[x for x in P if M[x]>low*1.25]
    for x in show+[(k,o) for k in KINDS for o in (0,16) if (k,o) in M and (k,o) not in show]:
        print('%-6s %2d %.2f | %s | %s'%(*x,M[x],lies(*x),' '.join('%s %.2f'%(e.split('.')[-1],C[x].get(e,-1)) for g in GROUPS for e in g)))
