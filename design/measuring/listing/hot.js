// node hot.js <listing.json> <hits> <function> [blocks]: the samples of sample.ps1 in one function of the listing (fxxxx),
// by instruction, the blocks with most of them first. Without a function, the functions with most samples.
const fs=require('fs');const {parse}=require('./parse.js');const [,,listing,hits,name,n]=process.argv;
const F=JSON.parse(fs.readFileSync(listing));const own=fs.readFileSync(hits,'utf8').split('\n').map(l=>l.trim().split(' ')).filter(p=>p[0]=='exe').map(p=>[parseInt(p[1],16),+p[2]]);
if(!name){const S=F.map(f=>[parseInt(f.name.slice(1),16),f,0]).sort((a,b)=>a[0]-b[0]);for(const [at,k] of own){let a=0,b=S.length-1;while(a<b){const m=(a+b+1)>>1;if(S[m][0]<=at)a=m;else b=m-1}if(at<S[a][0]+S[a][1].size)S[a][2]+=k}
 for(const [,f,k] of S.sort((a,b)=>b[2]-a[2]).slice(0,25))console.log(String(k).padStart(7),f.name,f.size,'bytes');process.exit()}
const g=F.find(f=>f.name==name);if(!g){console.log('The listing has no',name);process.exit(1)}
const base=parseInt(g.name.slice(1),16);const c={};let t=0;for(const [at,k] of own){const r=at-base;if(r>=0&&r<g.size){c[r]=(c[r]||0)+k;t+=k}}
const I=parse(g.code);const lab=new Set();for(const x of I)if(x.op[0]=='j')lab.add(Number(x.a[0]));const B=[];let b=null;I.forEach((x,k)=>{if(!b||lab.has(x.at)||/^(j|ret)/.test(I[k-1].op)){b={at:x.at,s:0,i:[]};B.push(b)}b.i.push(x);b.s+=c[x.at]||0});console.log(g.name,g.size,'bytes',I.length,'steps',B.length,'blocks',t,'samples; jmp',I.filter(x=>x.op=='jmp').length,'indirect',I.filter(x=>x.op=='jmp'&&!/^0x/.test(x.a[0])).length,'jcc',I.filter(x=>x.op[0]=='j'&&x.op!='jmp').length);
for(const b of B.sort((a,b)=>b.s-a.s).slice(0,+n||12)){console.log('--',b.at.toString(16),b.s);console.log(b.i.map(x=>'   '+String(c[x.at]||'').padStart(5)+' '+x.at.toString(16)+' '+x.txt).join('\n'))}
