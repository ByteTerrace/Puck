# carries.py: runs in the Deck's clock folder (deck-clock, design/clock) beside probe.py.
# Which pipes do adc, adcx and adox take on Zen 4? Beside cmovs (ALU0, ALU3) and beside shl (ALU1, ALU2); and beside mulx.
from clock import *
c=Clock(); base='mov rax,[rdi]\n'
def row(name,pre,body,n=16):
    o,f=[Subject.text(name,base+pre+f'.rept {k}\n{body}.endr\nret') for k in (n,3*n)]
    r=compare(c,o,f,mode='flood',rounds=20)
    print(f'{name:48} {r["middle"]/n/2:7.3f} a group',flush=True)
pre='mov r8d,12345\nmov edx,777\nmov r9d,1\ncmp r9d,0\n'
row('adcx rsi,r8 ; adox rdi,r8 (two chains)',pre,'adcx rsi,r8\nadox rdi,r8\n')
row('adcx ; adox + 2 cmovbe',pre,'adcx rsi,r8\nadox rdi,r8\ncmovbe rcx,r8\ncmovbe r11,r8\n')
row('adcx ; adox + 2 shl',pre,'adcx rsi,r8\nadox rdi,r8\nshl rcx,3\nshl r11,3\n')
row('adc rsi,r8 + 2 cmovbe (cmov reads the flags adc writes)',pre,'adc rsi,r8\ncmovbe rcx,r8\ncmovbe r11,r8\n')
row('adcx ; adox + mulx',pre,'adcx rsi,r8\nadox rdi,r8\nmulx r10,r9,r8\n')
row('adcx ; adox ; adcx ; adox + mulx',pre,'adcx rsi,r8\nadox rdi,r8\nadcx rsi,r8\nadox rdi,r8\nmulx r10,r9,r8\n')
row('mulx + 2 add (plant: as before, 1.96)',pre,'mulx r10,r9,r8\nadd rcx,r8\nadd r11,r8\n')
