# marks who rolls while the dice stand at a word
import re,sys,os,shutil,glob
os.makedirs('/tmp/hz_src',exist_ok=True)
for p in glob.glob(os.path.dirname(os.path.abspath(__file__))+'/../src/*.puck'): shutil.copy(p,'/tmp/hz_src/')
D='/tmp/hz_src/'; pre=sys.argv[1]
def sub(f,a,b,n=1):
    s=open(D+f).read(); assert a in s,(f,a); open(D+f,'w').write(s.replace(a,b,n))
sub('casts.puck','  dice: Floorplans.Dice = Floorplans.Dice()','  who: u32 = 0\n  caught: u32 = 0\n  dice: Floorplans.Dice = Floorplans.Dice()')
sub('casts.puck','export positional fn chance(c: &Cast) -> Gekkos.Single { return Floorplans.part(&c.dice) }','export positional fn chance(c: &Cast) -> Gekkos.Single {\n  if c.dice.seed == 0x%s { c.caught = c.who }\n  return Floorplans.part(&c.dice)\n}'%pre)
sub('pikis.puck','positional fn act(c: &Casts.Cast, i: u32 in 0..Casts.pikis_most) {\n','positional fn act(c: &Casts.Cast, i: u32 in 0..Casts.pikis_most) {\n  c.who = 0x1000 + i\n')
sub('captains.puck','positional fn update(c: &Casts.Cast, n: u32 in 0..2) {\n','positional fn update(c: &Casts.Cast, n: u32 in 0..2) {\n  c.who = 0x2000 + n\n')
sub('hunts.puck','positional fn update(c: &Casts.Cast, f: u32 in 0..Casts.foes_most) {\n','positional fn update(c: &Casts.Cast, f: u32 in 0..Casts.foes_most) {\n  c.who = 0x3000 + f\n')
sub('hauls.puck','positional fn update(c: &Casts.Cast, k: u32 in 0..Casts.loads_most) -> bool {\n','positional fn update(c: &Casts.Cast, k: u32 in 0..Casts.loads_most) -> bool {\n  c.who = 0x4000 + k\n')
sub('outings.puck','    touch(&c, m)\n','    c.who = 0x5000 + u32(m.a)\n    touch(&c, m)\n')
sub('outings.puck','  c.is_first = false\n','  c.is_first = false\n  c.who = 0x6000\n')
sub('outings.puck','  Tellers.word(&w, o.cast.dice.seed)','  Tellers.word(&w, if o.cast.caught != 0 then o.cast.caught else o.cast.dice.seed)')

# and the other rolls
for f,a in (('casts.puck','  if c.bodies[n].water == none { let _ = Walkers.puffs_up(c.bodies[n].w, c.world, &c.dice) }\n'),('pikis.puck','    c.pikis[i].watches_ball = Parts.any('),('outings.puck','  if is_any { let _ = Floorplans.roll(&c.dice) }\n')):
    code={'casts.puck':'0x7000 + u32(n)','pikis.puck':'0x8000 + i','outings.puck':'0x9000'}[f]
    sub(f,a,'  if c.dice.seed == 0x%s { c.caught = %s }\n'%(pre,code)+a)
