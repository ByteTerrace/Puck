// node ends.js <listing.json>: the ways out of functions, how many jumps lead to an end, and the equal ends of blocks that
// stay, by why they stay. A pair where both blocks jump would cost a jump more on a way.
const fs=require('fs');const {parse,reg,isMem,cc}=require('./parse.js');const F=JSON.parse(fs.readFileSync(process.argv[2]));
const isEnd=x=>/^(pop|leave|vzeroupper)$/.test(x.op)||/^(add|sub|lea|mov) rsp,/.test(x.txt);
const R={},ex=[];const add=(k,b,n=1)=>{(R[k]??=[0,0]);R[k][0]+=n;R[k][1]+=b};let fn=0,multiRet=0,multi=0,all=0;const rets={};
for(const f of F){const I=parse(f.code),n=I.length;if(!n)continue;fn++;const by=new Map(I.map((x,k)=>[x.at,k]));I.forEach((x,k)=>{x.b=(k+1<n?I[k+1].at:f.size)-x.at;x.to=x.op[0]=='j'?by.get(Number(x.a[0])):undefined;x.pre=[]});
 I.forEach((x,k)=>{if(x.to!==undefined)I[x.to].pre.push(k)});const falls=x=>!(x.op=='jmp'||x.op=='ret'||x.op=='ud1'||x.op=='ud2'||x.op=='int3');
 // 1. ways out
 const inEnd=new Map();let r=0,ways=0,endB=0,jb=0,jn=0;const E=[];
 I.forEach((x,k)=>{if(x.op!='ret')return;r++;let a=k;while(a>0&&isEnd(I[a-1]))a--;let b=0;for(let q=a;q<=k;q++){b+=I[q].b;inEnd.set(q,[a,k])}endB+=b;E.push([a,k,b]);if(a>0&&falls(I[a-1]))ways++;for(let q=a;q<=k;q++)for(const p of I[q].pre){ways++;if(I[p].op=='jmp'){jn++;jb+=I[p].b}
   const rest=I.slice(q,k+1).reduce((s,z)=>s+z.b,0);if(I[p].op=='jmp'){if(I[p].b==5&&rest<5)add('4. jmp of 5 bytes to an end of less than 5',5-rest);if(I[p].b==5&&rest==5)add('4. jmp of 5 bytes to an end of 5',0);if(I[p].b==2&&rest<=2)add('4. jmp of 2 bytes to an end of 1 or 2',2-rest);if(I[p].b==5)add('4. jmp of 5 bytes to any end',rest)}}});
 rets[Math.min(r,4)]=(rets[Math.min(r,4)]||0)+1;if(r>1)multiRet++;add('1. ends (pops and ret) of all functions',endB,E.length);if(ways>1){multi++;add('1. ends of functions with several ways out',endB,E.length);add('1. jmp to an end',jb,jn)}
 // 3a. ends with ret that stand more than once: with up to two steps in front of the pops
 for(let i=0;i<E.length;i++)for(let j=0;j<i;j++){let z=0,b=0;while(E[i][1]-z>E[j][1]&&E[j][1]-z>=0&&I[E[i][1]-z].txt==I[E[j][1]-z].txt&&I[E[i][1]-z].op[0]!='j'){b+=I[E[i][1]-z].b;z++}if(z){const far=I[E[i][1]].at-I[E[j][1]].at>120?5:2;add('3. a second end with ret of '+(z>4?'5 steps and more':z+' steps'),b);if(b>far)add('3. of these, shorter as a jump to the first',b-far);break}}
 // 2, 3. equal ends that go to one place
 const ends={};I.forEach((x,k)=>{const jm=x.op=='jmp'&&x.to!==undefined;const go=jm?x.to:(I[k+1]&&I[k+1].pre.length>0&&falls(x)&&x.op[0]!='j'?k+1:null);if(go!==null)(ends[go]??=[]).push([jm?k-1:k,jm,k])});
 for(const [to,l] of Object.entries(ends))if(l.length>1){l.sort((a,b)=>a[1]-b[1]);const cut=new Set();for(let j=1;j<l.length;j++){if(!l[j][1])continue;let best=null;for(let i=0;i<l.length;i++){if(i==j||cut.has(i))continue;const p=l[i][0],q=l[j][0];let z=0,b=0;while(p-z>=0&&q-z>=0&&p!=q&&I[p-z].txt==I[q-z].txt&&!/^j|^ret/.test(I[p-z].op)){z++;if(I[p-z+1].pre.length||I[q-z+1].pre.length)break}
   const flags=()=>{for(let g=z-1;g>=0;g--){const u=I[q-g];if(u.use.has('F'))return true;if(u.def.has('F'))return false}return false};const whole=z;while(z&&flags())z--;for(let g=0;g<z;g++)b+=I[q-g].b;if(whole&&(!best||z>best.z||z==best.z&&whole>best.whole))best={z,whole,b,i,falls:!l[i][1]}}
   if(!best)continue;const back=+to<=l[j][2];const {z,whole,falls:fl}=best;if(z)cut.add(j);let wb=0;for(let g=0;g<whole;g++)wb+=I[l[j][0]-g].b;
   const why=back?'back to the head of a loop':z<whole&&z<(fl?2:3)?'too short without the steps that need flags':fl?'the other runs into the place':'both jump';
   if(whole>=3){add('2. 3 steps and more: '+why,wb);if(why=='both jump'||fl&&why=='the other runs into the place')ex.push([f.name,I[l[j][0]-z+1].at.toString(16),I[l[best.i][0]-z+1].at.toString(16),z,best.b])}else add('3. '+whole+' step(s) to one place: '+(back?why:fl?'the other runs into it (no jump more)':'both jump (one jump more)'),wb)}}
}
console.log(fn,'functions,',multi,'with more than one way out,',multiRet,'with more than one ret; by number of ret',JSON.stringify(rets));for(const [k,v] of Object.entries(R).sort((a,b)=>a[0]<b[0]?-1:1))console.log(String(v[0]).padStart(7),String(v[1]).padStart(8),'bytes ',k);

ex.sort((a,b)=>b[4]-a[4]);console.log(ex.length,'not explained; largest',ex.slice(0,12).map(x=>x.join('/')).join(' '));
