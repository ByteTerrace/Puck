# Core cycles a turn (or a call) of the matches by compiler, over the seeds that are there: python3 matchtable.py <folder> <file> [<turns>]
import glob,json,re,statistics as st,sys
C,F=sys.argv[1:3]; N=['133','134','H','T']; D={}; B={}
for n in N:
    for p in sorted(glob.glob('%s/%s-%s-[0-9].json'%(C,F,n))):
        for l in open(p):
            try: r=json.loads(l)
            except ValueError: continue
            s=r['sides'][0]; a=s.get('alone')
            if not a or not a.get('samples'): continue
            k=r['name'].split()[-1] if ' ' in r['name'] else r['name']
            D.setdefault(k,{}).setdefault(n,[]).append((a['middle']-a['empty'],a['lowest'],a['highest'],a['ns'],a['events']['wrong'],a['events']['fills'])); B.setdefault(k,{})[n]=s['bytes']
print('%-16s'%'cycles a call',*('%-34s'%{'133':'133 written order','134':'134','H':'halving','T':'table'}[n] for n in N))
for k,d in D.items():
    m={n:st.median(x[0] for x in v) for n,v in d.items()}
    print('%-16s'%k,*('%-34s'%('%.1f [%.1f-%.1f] w%.1f b%d'%(m[n],min(x[1] for x in d[n]),max(x[2] for x in d[n]),st.median(x[4] for x in d[n]),B[k][n]) if n in d else '-') for n in N),'best',min(m,key=m.get), ' '.join('%s x%.2f'%(n,m[n]/m['134']) for n in N if n!='134' and n in m and '134' in m), 'GHz %.2f'%st.median(x[0]/x[3] for v in d.values() for x in v if x[3]>0))
