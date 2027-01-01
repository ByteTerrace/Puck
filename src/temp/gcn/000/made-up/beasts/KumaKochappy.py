# The small ones of the bear: bodies like those of Kochappy, by whose files they move.
remains={'KumaKochappy':dict(size=15,min=3,max=6)}
most=4
def make(w):
    R=w.R; w.model(w.bulborb())
    w.parm([('fp00',float(R.choice([60,150,250]))),('fp31',0.0),('fp17',float(R.choice([40,80]))),('fp18',1.0),('fp16',.35),('fp24',6.0),('fp22',45.0),('fp20',50.0),('fp01',14.0),('fp33',20.0),('fp34',20.0),('fp19',60.0),('fp06',float(R.randrange(50,130))),('fp37',R.choice([.05,.5,.9])),('fp10',float(R.choice([10,20]))),('fp12',float(R.choice([90,180]))),('fp13',float(R.choice([60,90]))),('fp14',float(R.choice([200,500]))),('fp26',float(R.choice([40,90])))],[('fp01',float(R.choice([100,300])))])
