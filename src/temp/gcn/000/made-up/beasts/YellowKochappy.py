# It goes by the files of Kochappy, with parameters of its own.
remains={'YellowKochappy':dict(size=15,min=3,max=6)}
def make(w):
    R=w.R
    w.files['enemy/data/YellowKochappy/kochappy_body_s3tc.2.bti']=w.bti(w.TX[2])
    w.parm([('fp00',float(R.choice([60,150,250]))),('fp31',0.0),('fp17',float(R.choice([40,120]))),('fp18',1.0),('fp16',.35),('fp24',6.0),('fp22',45.0),('fp20',50.0),('fp01',14.0),('fp33',20.0),('fp34',20.0),('fp19',60.0),('fp06',float(R.randrange(50,130))),('fp37',R.choice([.05,.5,.9]))],[('fp02',float(R.choice([100,300]))),('fp03',float(R.choice([40,90])))])
