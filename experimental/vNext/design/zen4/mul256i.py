# mul256i.py: wide.py's mul256 against the same with its four top-limb products as imul. Runs in the Deck's clock folder beside wide.py.
#   python3 mul256i.py [plant] (plant: adox where adcx belongs, which check must fail)
import importlib,sys; W_=importlib.import_module("wide")
T=W_.MUL256; A3,A2,A1='QWORD PTR [rsp+24]','QWORD PTR [rsp+16]','QWORD PTR [rsp+8]'
B=['QWORD PTR [rsp+32]','QWORD PTR [rsp+40]','QWORD PTR [rsp+48]','QWORD PTR [rsp+56]']
def rep(s,a,b):
    assert s.count(a)==1,a; return s.replace(a,b)
V=T
V=rep(V,f'xor eax,eax\n mov rdx,{B[0]}\n',f'mov rdx,{B[0]}\n mov r15,rdx\n imul r15,{A3}\n xor eax,eax\n')
V=rep(V,f' mulx rsi,rax,{A3}\n adcx rbp,rax\n',' adcx rbp,r15\n')
V=rep(V,f'mov rdx,{B[1]}\n xor eax,eax\n',f'mov rdx,{B[1]}\n mov r15,rdx\n imul r15,{A2}\n xor eax,eax\n')
V=rep(V,f' mulx rsi,rax,{A2}\n adcx rbp,rax\n mov rdx,{B[2]}\n xor eax,eax\n',f' adcx rbp,r15\n mov rdx,{B[2]}\n mov r15,rdx\n imul r15,{A1}\n xor eax,eax\n')
V=rep(V,f' mulx rsi,rax,{A1}\n adcx rbp,rax\n mov rdx,{B[3]}\n mulx rsi,rax,{{s}}\n',f' adcx rbp,r15\n mov rax,{B[3]}\n imul rax,{{s}}\n')
PLANT=rep(V,' adcx rbp,r15\n mov rax,',' adox rbp,r15\n mov rax,') if len(sys.argv)>1 else None
W_.KERNELS={'mul256':W_.KERNELS['mul256'],'mul256, imul for the top limb':(V,lambda a,b:(a*b)%W_.W**4,'mov {s},rbp')}
if PLANT: W_.KERNELS['plant: adox for adcx']=(PLANT,lambda a,b:(a*b)%W_.W**4,'mov {s},rbp')
W_.check()
if PLANT: sys.exit()
c=W_.Clock()
for name in W_.KERNELS:
    for k in (1,2,4): W_.time(c,name,k,8)
