# Those on four long legs: one with a cannon, one that only walks and one that runs wild.
most=1
def leg(n,hip,knee,foot): return [(n+'1jnt','kosi',hip,5),(n+'2jnt',n+'1jnt',[knee[k]-hip[k] for k in range(3)],5),(n+'3jnt',n+'2jnt',[foot[k]-knee[k] for k in range(3)],8)]
def joints(gun):
    l=[('root',None,(0,0,0),6),('kosi','root',(0,60,0),16)]
    if gun: l+=[('tamajnt','kosi',(0,-12,0),9),('gun','tamajnt',(6,0,0),6),*[(f'ef_0{i}_loc','kosi',(0,12,-8+4*i),3) for i in (1,2,3)]]
    else: l+=[('tama1','kosi',(0,10,6),8),('tama2','kosi',(0,10,-6),8)]
    for n,x,z in (('lhand',1,1),('rfoot',-1,-1),('lfoot',1,-1),('rhand',-1,1)): l+=leg(n,(10*x,0,10*z),(36*x,34,36*z),(58*x,-58,58*z))
    at={n:i for i,(n,*_) in enumerate(l)}
    return [(n,None if u is None else at[u],tuple(t),r) for n,u,t,r in l],at
SPEC=[('dead',False,[(2,.5),(3,.7)]),('landing',False,[(2,.2),(3,.3),(4,.45),(5,.6),(6,.8)]),('wait',True,[]),('flick',False,[(2,.3),(3,.5),(4,.7)])]
GUN=[('attack',True,[(2,.04),(3,.3),(4,.5),(5,.94)],50)]
def make(w,name='Houdai',files=('enemy/data/Houdai/houdai_model',),own=None):
    R=w.R; gun=name=='Houdai'; J,at=joints(gun)
    for p in files:
        w.files[p+'.btk']=w.still('btk',80); w.files[p+'.brk']=w.still('brk',80)
    b=w.body(J); w.model(b); w.moves(b,SPEC+(GUN if gun else []))
    def limb(n,c,more=()): return (5,c[:3]+'1','st__',(0,0,0),at[n+'1jnt'],0,[(5,c[:3]+'2','st__',(0,0,0),at[n+'2jnt'],0,[(14,c[0]+('f' if 'foot' in n else 'h')+'sp','____',(0,0,0),at[n+'3jnt'],0,[])]),*more])
    limbs=(('rhand','rht'),('lhand','lht'),('rfoot','rft'),('lfoot','lft'))
    if gun and R.random()<.5: legs=[limb(*limbs[0],[limb(*l) for l in limbs[1:]])]
    else: legs=[limb(*l) for l in limbs]
    w.coll((130,'cent','____',(0,40,0),0,0,[(20,'body','st__',(0,0,0),at['kosi'],0,[]),*legs]))
    w.parm([('fp00',float(R.choice([20,60,600]))),('fp31',0.0),('fp01',40.0),('fp33',60.0),('fp34',40.0),('fp06',float(R.choice([50,80]))),('fp08',.1),('fp28',float(R.choice([20,45]))),('fp09',float(R.choice([200,350]))),('fp10',float(R.choice([40,80]))),('fp11',float(R.choice([100,160]))),('fp12',float(R.choice([150,300]))),('fp25',100.0),('fp13',float(R.choice([90,180]))),('fp14',float(R.choice([150,300]))),('fp26',float(R.choice([1,3]))),('fp15',float(R.choice([3,6]))),('fp22',float(R.choice([15,30]))),('fp23',R.choice([.02,.1])),('fp24',float(R.choice([5,10]))),('fp16',R.choice([.5,1.0])),('fp17',float(R.choice([60,100]))),('fp18',R.choice([.5,1.0])),('fp19',50.0),('ip01',R.choice([2,8])),('ip02',3),('ip03',R.choice([2,8])),('fp37',R.choice([.05,.5]))],own or [('fp01',float(R.choice([3,5]))),('fp06',float(R.choice([40,90]))),('fp10',R.choice([.5,2.0])),('fp11',.3),('fp12',R.choice([.5,1.0])),('fp13',.2)])
