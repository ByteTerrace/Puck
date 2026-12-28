import json,sys
a,b=[json.load(open(p+'/images.json')) for p in sys.argv[1:3]]
for w in a:
    x,y=a[w],b.get(w,{}); d=set(x)^set(y)
    print(w,len(x),'images','SAME' if x and not d else 'DIFFER %s'%[(k,(x.get(k) or y.get(k))) for k in d])
