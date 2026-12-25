// The machine code that Program.cs lists, read into steps: what each writes and reads of registers and flags.
// parse(code) gives { at, op, a, txt, def, use } for each. Whoever adds an instruction that writes flags or a register in
// a way of its own puts it into FW, RW or the lines behind them.
const R64={};for(const [a,b,c,d] of [['rax','eax','ax','al'],['rbx','ebx','bx','bl'],['rcx','ecx','cx','cl'],['rdx','edx','dx','dl'],['rsi','esi','si','sil'],['rdi','edi','di','dil'],['rbp','ebp','bp','bpl'],['rsp','esp','sp','spl']]){R64[a]=[a,64];R64[b]=[a,32];R64[c]=[a,16];R64[d]=[a,8]}
for(let i=8;i<16;i++){R64['r'+i]=['r'+i,64];R64['r'+i+'d']=['r'+i,32];R64['r'+i+'w']=['r'+i,16];R64['r'+i+'b']=['r'+i,8]}
const GP=[...new Set(Object.values(R64).map(x=>x[0]))],ALL=new Set([...GP,'F']);
const regsIn=s=>(s.match(/\b[a-z][a-z0-9]*\b/g)||[]).filter(x=>R64[x]).map(x=>R64[x][0]);
const isMem=o=>/\[/.test(o),reg=o=>R64[o],num=o=>/^-?(0x[0-9a-f]+|\d+)$/.test(o||'')?(o[0]=='-'?-BigInt(o.slice(1)):BigInt(o)):null;
const RW=new Set('add sub and or xor adc sbb shl shr sar neg not dec inc imul bswap rol ror shld shrd pinsrd xadd'.split(' '));
const FW=new Set('add sub and or xor adc sbb shl shr sar neg dec imul cmp test bt lzcnt tzcnt popcnt andn mul div idiv ucomiss ucomisd vptest xadd cmpxchg comiss stc shld shrd'.split(' '));
const cc=m=>{const x=/^(j|set|cmov)(?!mp)(.+)$/.exec(m);return x&&m!='jmp'?x[2]:null};
function parse(t){const out=[];let src='';for(const l of t.split('\n').slice(1)){const m=/^  ([0-9a-f]{4,})  (.{2,}?)\s+(\d+) cycles\s+\d+ uop/.exec(l);if(!m){if(/^\S+\.puck:\d+|^entry|^\S/.test(l)&&l.trim())src=l.replace(/ +\([\d.]+ usual.*$/,'').trim();continue}
 const [,ad,txt]=m;const k=txt.indexOf(' ');const op=(k<0?txt:txt.slice(0,k));const lock=op=='lock'||op=='rep';const mn=lock?txt.split(' ')[1]:op;const rest=lock?txt.split(' ').slice(2).join(' '):(k<0?'':txt.slice(k+1));
 const a=[];let dep=0,cur='';for(const c of rest){if(c=='[')dep++;if(c==']')dep--;if(c==','&&!dep){a.push(cur.trim());cur=''}else cur+=c}if(cur.trim())a.push(cur.trim());
 const i={at:parseInt(ad,16),op:mn,a,txt,src,def:new Set(),use:new Set()};
 const c=cc(mn);
 for(const o of a.slice(1))regsIn(o).forEach(x=>i.use.add(x));
 if(a[0]){if(isMem(a[0]))regsIn(a[0]).forEach(x=>i.use.add(x));else if(reg(a[0])){const w=reg(a[0])[1];const readonly=/^(cmp|test|bt|push|j|call|mul|div|idiv)$/.test(mn)||(c&&mn[0]=='j');
   if(readonly)i.use.add(reg(a[0])[0]);else{i.def.add(reg(a[0])[0]);if((RW.has(mn)&&!(mn=='imul'&&a.length==3))||(c&&mn.startsWith('cmov'))||w<32)i.use.add(reg(a[0])[0]);
     if((mn=='xor'||mn=='sub')&&a[0]==a[1])i.use.delete(reg(a[0])[0])}}}
 if(mn=='mulx'){i.def.add(reg(a[1])[0]);i.use.delete(reg(a[1])[0]);if(reg(a[2]))i.use.add(reg(a[2])[0]);else regsIn(a[2]).forEach(x=>i.use.add(x));i.use.add('rdx')}
 if(/^(mul|div|idiv)$/.test(mn)||(mn=='imul'&&a.length==1)){i.use.add('rax');i.use.add('rdx');i.def.add('rax');i.def.add('rdx')}
 if(mn=='cdq'||mn=='cqo'){i.use.add('rax');i.def.add('rdx')}
 if(c||mn=='adc'||mn=='sbb')i.use.add('F');if(FW.has(mn))i.def.add('F');
 if(/^(xchg|xadd|cmpxchg|cpuid|xgetbv)$/.test(mn))GP.forEach(x=>i.use.add(x));
 if(mn=='call'||mn=='ret'||mn=='ud1'||mn=='int3'||mn=='pop'&&0)GP.forEach(x=>i.use.add(x));if(mn=='call'){i.def.add('F');i.def.add('rax')}if(mn=='cmpxchg'){i.def.add('rax');i.def.add('F')}if(mn=='xadd'||mn=='xchg'){regsIn(a[1]).forEach(x=>i.def.add(x))}if(mn=='cpuid'||mn=='xgetbv')['rax','rbx','rcx','rdx'].forEach(x=>i.def.add(x))
 out.push(i)}
 return out}
function flow(I){const by=new Map(I.map((x,k)=>[x.at,k]));I.forEach((x,k)=>{x.k=k;x.next=[];x.pre=0});
 I.forEach((x,k)=>{const j=x.op[0]=='j';const t=j?by.get(Number(x.a[0])):undefined;if(j&&t===undefined)x.out=true;if(t!==undefined)x.next.push(t);if(!(x.op=='jmp'||x.op=='ret'||x.op=='ud1'||x.op=='int3')&&k+1<I.length)x.next.push(k+1)});
 I.forEach(x=>x.next.forEach(n=>{if(I[n])I[n].pre++;if(I[n]&&x.op[0]=='j'&&Number(x.a[0])===I[n].at)I[n].label=true}));
 I.forEach(x=>{x.in=new Set();x.live=new Set()});let ch=true;while(ch){ch=false;for(let k=I.length-1;k>=0;k--){const x=I[k];const o=new Set(x.out?ALL:[]);for(const n of x.next)for(const r of I[n].in)o.add(r);const i=new Set(x.use);for(const r of o)if(!x.def.has(r)||(x.use.has(r)))i.add(r);if(o.size!=x.live.size||i.size!=x.in.size){ch=true;x.live=o;x.in=i}}}}
// the definition of r that reaches k from within its block
const def=(I,k,r)=>{for(let j=k-1;j>=0;j--){if(I[j+1].label||I[j].op=='jmp'||I[j].op=='ret')return null;if(I[j].def.has(r))return I[j]}return null};
const same=(I,r,a,b)=>{for(let j=a+1;j<b;j++)if(I[j].def.has(r)||I[j].label)return false;return true}; // r not written between
module.exports={R64,GP,regsIn,isMem,reg,num,cc,parse,def}
