"""Two original cues for Deal or Force. Python 3 + NumPy. No samples or soundfonts.
Run python score.py menu or python score.py peace in an empty working directory.
Writes a stereo WAV and a list of scored notes in beats. The rest of the mix is
done by master.py. Rebuild after changing the MIDI note numbers or the rubato map.
"""
import sys, math, wave, csv
from pathlib import Path
import numpy as np
menu = sys.argv[1] == 'menu'
name = 'before_the_vote' if menu else 'ferry_at_seven'
rng = np.random.default_rng(1619 if menu else 1854)
rate=44100
beat=60/(76 if menu else 102)
bar=4 if menu else 3
count=40 if menu else 80
def time_at(q):
    # Slightly broaden the last two bars, shape intermediate phrases.
    return .27+beat*q+.028*math.sin(q*math.pi/4.0)+.052*math.sin(q*.254)+.024*max(0,q-(count-2)*bar)**2
length=int((time_at(count*bar)+4)*rate)
master=np.zeros((2,length),np.float32)
aux=np.zeros_like(master)
pi=math.pi
events=[]
def noise(t,hz):
    n=max(4,int((len(t)/rate)*hz)+3)
    return np.interp(t*hz,np.arange(n),rng.standard_normal(n)).astype(np.float32)
def env(t,d,a,r):
    return np.minimum(1,t/a)**.9*np.cos(np.minimum(1,np.maximum(0,t-d)/r)*1.5707963)**2
def place(x,sec,pan,wet):
    start=round(rate*sec)
    size=min(length-start,len(x))
    if size<=0:return
    x=x[:size]
    theta=(pan+1)*pi/4
    for ch,gain in enumerate((math.cos(theta),math.sin(theta))):
        offset=round((1 if ch==0 else -1)*pan*12)
        k=start+offset
        m=min(size,length-k)
        master[ch,k:k+m]+=gain*x[:m]
        aux[ch,start:start+size]+=wet*(.4+.6*gain)*x
def play(q,key,beats,vel,voice='felt',pan=0.,shift=0):
    a=time_at(q)+shift+rng.uniform(-.012,.012)
    freq=440*2**((key-69)/12)*2**(rng.normal(0,.75)/1200)
    vel*=.96+.045*math.sin(q*.873+key*.335)+.041*math.sin(key*.6-q*.58)
    d=max(.04,time_at(q+beats)-time_at(q))
    r={'felt':1.14,'upright':.35,'alto':.46,'reed':.26,'pad':1.26,'viola':.83,'tine':.83,'horn':.74}[voice]
    t=np.arange(int(rate*(d+r)),dtype=np.float32)/rate
    v=t*(2*pi*freq)
    if voice in ('felt','tine','upright'):
        acoustic=voice=='felt'
        low=voice=='upright'
        if low:
            x=.93*np.sin(v-.20*np.exp(-t*12))+.29*np.sin(v*2.0003)+.15*np.sin(v*3.002)+.05*np.sin(v*5.003)
            x=x*np.exp(-t*1.52)+.04*noise(t,900)*np.exp(-48*t)
            x*=env(t,d,.024,r)
        elif acoustic:
            x=np.zeros_like(t)
            for k,g in enumerate((1,.54,.318,.102,.16,.10,.061,.036,.015,.019,.013),1):
                h=k*(1+.000092*k*k)
                ph=rng.uniform(-.29,.29)
                lifetime=(1.32+.36*(60-key)/18)*(1+.035*(vel-3))
                decay=np.exp(-t*(.56+.22*k)/lifetime)
                x+=g*(.64*np.sin(v*h+ph)+.36*np.sin(v*h*1.00134+ph))*decay
            x+=.063*np.exp(-45*t)*noise(t,1660)+.012*np.exp(-16*t)*noise(t,680)
            x*=env(t,d,.012,r)
        else:
            x=np.sin(v+.28*np.sin(v*2.003)*np.exp(-2.7*t))+.11*np.sin(v*2.001+.29)
            x+=.016*noise(t,600)*np.exp(-32*t)
            x*=np.exp(-t*.76)*(1+.036*np.sin(2*pi*3.2*t))*env(t,d,.026,r)
        wet=.13 if low else .27
    else:
        a0,gains,det,wet={
          'alto':(.088,[1,.50,.32,.21,.11,.09,.072,.047,.034,.012,.009],.0016,.30),
          'reed':(.064,[1,.085,.16,.046,.023,.019],.0017,.30),
          'horn':(.21,[.78,.52,.36,.18,.102,.06,.045,.024],.0013,.42),
          'viola':(.31,[1,.39,.30,.18,.09,.105,.055,.021,.03,.018],.0023,.32),
          'pad':(.62,[1,.22,.092,.049],.003,.39)}[voice]
        wob=rng.uniform(.76,1.05)
        phase=rng.uniform(0,2*pi)
        rise=1-np.exp(-3.7*t)
        vib=(.00055 if voice=='pad' else .0027)*np.sin(2*pi*wob*(5*t+.06*t*t)+phase)*rise
        bend=1+vib+.00072*noise(t,3)-.006*np.exp(-20*t)
        u=np.cumsum(bend,dtype=np.float64)*(2*pi*freq/rate)
        x=np.zeros_like(t)
        for k,g in enumerate(gains,1):
            ph=rng.uniform(0,6)
            extra=.41 if voice in ('pad','viola') else .21
            x+=g*((1-extra)*np.sin(k*u+ph)+extra*np.sin(k*u*(1+det)+ph*.71))
        if voice in ('alto','viola','horn'):
            # Each desk breathes separately. A second pair enters behind the first.
            z=.29*np.sin(u*1.0035+phase)+.24*np.sin(u*.9961-phase)+.114*np.sin(u*2.0051)
            x=.83*x+z*np.minimum(1,t*4.3)
            x+=noise(t,3500)*(.021+.036*np.exp(-t*12))*np.minimum(1,t*32)
        x+=noise(t,2200)*(.036 if voice=='reed' else .005)
        x*=env(t,d,min(a0,d*.38),r)*(1+.083*np.sin(t*4+phase)-.17*np.cos(2*pi*t/(d+r)))
    place(x*vel*.022,a,pan,wet)
    events.append((round(q,4),round(a,4),voice,key,round(beats,4),round(vel,3),round(pan,3)))
def beat_hit(q,kind,amp):
    t=np.arange(int(.72*rate),dtype=np.float32)/rate
    if kind==0:
        x=np.sin(2*pi*(48*t+1.5*(1-np.exp(-32*t))))*np.exp(-10*t)
        x+=.06*noise(t,600)*np.exp(-74*t)
        pan=0.
    elif kind==1:
        x=.22*np.sin(t*2*pi*175)*np.exp(-34*t)+.42*noise(t,2100)*np.exp(-20*t)
        x+=.14*noise(t,6100)*np.exp(-38*t)
        pan=.18
    else:
        x=.33*(noise(t,4800)-noise(t,1200)*.23)*np.exp(-33*t)
        pan=-.25 if q%1 else .17
    x*=np.minimum(1,t/.007)*amp*.023
    place(x,time_at(q)+rng.uniform(-.008,.011),pan,.19)
def line(base,seq,inst,amp,pan,stretch=1):
    for q,n,d,g in seq:
        play(base+q*stretch,n,d*stretch,amp*g,inst,pan)
# The same falling second and offbeat leap recur throughout both pieces.
motif=[(0,62,1.36,1),(1.5,65,.44,.82),(2,64,1.16,.94),(3.5,57,.44,.63),
       (4,60,1.42,.91),(5.5,62,2.14,.78),(8,69,.75,.88),(9,67,1.42,.84),
       (10.5,65,.41,.69),(11,64,.79,.70),(12,60,2.8,.85)]
response=[(0,65,1.34,.96),(1.5,67,.4,.6),(2,69,1.7,1),(4.5,72,1.19,.86),
          (6,69,.59,.58),(7,67,.74,.71),(8,65,1.93,.87),(10.5,64,1.14,.70),(12,62,3.48,.92)]
if menu:
    # The opening statement in D minor, then a horn reply over the relative major.
    harmonies=[
      (38,[50,57,60,65,69]),(34,[50,53,57,60,65]),(29,[48,53,57,60,67]),(36,[48,55,62,64,67]),
      (38,[50,57,60,64,65]),(34,[50,53,57,60,65]),(31,[50,53,58,62,65]),(33,[52,55,57,61,64]),
      (38,[50,53,57,60,64]),(34,[50,53,57,62,65]),(41,[48,53,57,60,67]),(36,[48,52,55,62,67]),
      (34,[50,53,57,60,65]),(31,[50,53,58,62,65]),(33,[52,55,57,61,64]),(38,[50,53,57,62,64]),
      (41,[48,53,57,60,65]),(40,[48,55,60,64,67]),(38,[50,53,57,60,65]),(33,[48,52,57,60,64]),
      (34,[50,53,57,60,65]),(36,[48,52,55,62,67]),(31,[50,53,58,62,65]),(33,[49,52,55,57,64]),
      (38,[50,57,60,65,69]),(34,[50,53,57,60,65]),(29,[48,53,57,60,67]),(36,[48,55,62,64,67]),
      (34,[50,53,57,60,65]),(31,[50,53,58,62,65]),(33,[52,55,57,61,64]),(38,[50,53,57,62,64]),
      (43,[50,53,58,62,69]),(36,[48,52,55,62,67]),(41,[48,53,57,60,65]),(40,[49,55,57,61,64]),
      (34,[50,53,57,60,65]),(31,[50,53,58,62,65]),(33,[52,55,57,61,64]),(38,[50,53,57,62,64])]
    for i,(root,ns) in enumerate(harmonies):
        q=i*4
        level=[.5,.76,.95,.86,.7,.92,1.13,1.19,.78,.54][i//4]
        play(q,root,3.69,1.85*level,'viola',-.07)
        for j in (0,2,3):
            play(q+j*.025,ns[j],3.96,level*(.71 if j else .91),'pad',[-.37,0,.35,.53][j])
        pattern=[(0,0),(.75,1),(1.5,2),(2.5,1),(3,3)] if i%2==0 else [(0,1),(1,0),(1.5,2),(2.75,3),(3.5,2)]
        if i<4 or i>=36:pattern=pattern[:3]
        for a,j in pattern:
            play(q+a,ns[j],1.62,level*(1.69-.24*j),'felt',-.31+j*.12)
        if 8<=i<32 and i not in (15,23,31):
            beat_hit(q,0,2.35*level)
            beat_hit(q+2.76,0,.93*level)
            beat_hit(q+2,1,.63*level)
        if i in (7,15,23,27,31,35):
            play(q+2,ns[1],1.68,1.3,'horn',.42)
    # A high, soft answer at the end of four phrases.
    for at,notes in [(23,[(0,69),(1.5,65),(3,62)]),(59,[(0,69),(1,67),(2.5,64)]),
                     (87,[(0,67),(1.5,65),(3,62)]),(118,[(0,72),(2,69),(3.5,67),(5,64)])]:
        for off,n in notes:
            play(at+off,n,1.29,1.33,'felt',.36)
    line(.02,motif,'felt',3.0,.12)
    line(16,response,'alto',1.86,-.19)
    line(32,motif,'horn',2.45,.19)
    line(48,response,'felt',3.17,.04)
    bridge=[(0,69,2.37,.9),(3,67,.9,.69),(4,64,2,.78),(6.5,67,1,.6),(8,65,3,.85),
            (12,60,1.15,.81),(13.5,64,.95,.7),(15,69,.72,.68),(16,72,2.36,.93),
            (18.5,69,.89,.76),(20,67,3.1,.85),(24,62,1.2,.83),(26,65,1.21,.89),(28,64,3.31,.82)]
    line(64,bridge,'reed',1.74,.18)
    line(96,motif,'alto',2.15,-.13)
    line(96,[(a,n-12,d,g)for a,n,d,g in motif],'horn',1.68,.22)
    line(112,response,'horn',2.3,.26)
    line(128,[(0,58,2.39,.73),(3,60,.63,.66),(4,64,2.9,.88),(8,65,3.5,.9),(12,61,2.8,.86)],'alto',1.72,-.21)
    line(144,[(0,62,1.3,.95),(1.5,65,.44,.86),(2,64,1.19,.89),(3.5,57,.4,.62),(4,60,2,.8),(8,61,2.8,.76),(12,62,3.1,.92)],'felt',2.67,.09)
else:
    # Sculling pulse in 6/8. Dorian verse, then a Bb colour before the last crossing.
    changes=[
        (38,[48,53,57,62,64]),(43,[50,53,57,59,62]),(36,[52,55,59,62,67]),(41,[48,53,57,60,64]),
        (34,[50,53,57,60,65]),(40,[50,55,59,62,65]),(33,[49,52,55,57,64]),(38,[48,53,57,62,64])]
    drift=[
        (41,[48,53,57,60,67]),(40,[48,52,55,60,64]),(38,[48,53,57,62,65]),(36,[48,52,55,59,64]),
        (34,[50,53,57,60,65]),(43,[50,55,58,62,65]),(36,[48,52,55,62,67]),(41,[48,53,57,60,64])]
    for i in range(count):
        q=i*3
        group=i//8
        root,ns=(drift if group in (3,4,7) else changes)[i%8]
        gain=[.61,.82,.93,.81,1,.59,.85,1.02,.86,.51][group]
        play(q,root,2.42,2.84*gain,'upright',-.05)
        if 0<group<9 and i%4!=3:play(q+1.99,root+12,.56,1.3*gain,'upright',-.06)
        if group in (0,3,4,5,7,8,9):
            for j in [0,2]:
                play(q,ns[j],2.95,.78*gain,'pad',.35 if j else -.48)
        for j in (0,1,3):
            play(q+(0.46 if i%2 else .02)+.036*j,ns[j],1.93,(1.48-j*.09)*gain,'tine',-.35+j*.13)
        if i%8!=7:
            play(q+1.5,ns[2],1.12,1.26*gain,'felt',.23)
            play(q+2.5,ns[4 if i%3 else 3],.42,.8*gain,'felt',.32)
        if group in (1,2,4,6,7,8):
            beat_hit(q,0,1.47*gain);beat_hit(q+1.526,1,.83*gain)
            for k in [1,2,4,5]:beat_hit(q+.501*k,2,gain*(.59 if k==2 else .37))
            if i%2:beat_hit(q+2.49,0,.73*gain)
    verse=[(0,62,1.15,.9),(1.48,65,.47,.65),(2,64,.92,.89),(3.47,57,.47,.72),(4,59,1.47,.86),
        (6,60,1.28,.91),(7.5,64,.96,.7),(9,65,2.51,.84),(12,69,1.43,.88),(13.5,65,1.09,.74),
        (15,62,1.31,.82),(17,65,.77,.61),(18,64,1.39,.83),(20,61,.77,.72),(21,62,1.84,.78)]
    d2=[(0,60,2.1,.82),(3,64,1.38,.9),(4.5,67,1.38,.7),(6,69,2.38,.85),(9.5,67,.81,.72),(10.5,64,1.32,.88),
        (12,62,1.44,.92),(14,60,.66,.61),(15,58,1.6,.85),(17,62,.72,.61),(18,67,2,.85),(21,65,1.76,.81)]
    for b,n in [(18,64),(45,69),(68,64),(94,65),(124,59),(139,61),(177,64),(206,69)]:
        play(b,n,2.22,.85,'viola',.40)
    line(3,[(0,59,1,.6),(1.5,62,1.3,.72),(3,64,1.45,.92),(6,60,1.98,.78)],'felt',2.12,.13)
    line(24,verse,'reed',1.58,.22)
    line(48,verse[:8]+[(12,65,1.47,.84),(14,69,.97,.75),(15,67,2.16,.72),(18,64,1.2,.63),(20,61,.81,.74),(21,62,2.7,.85)],'felt',2.53,.18)
    line(72,d2,'alto',1.62,-.26)
    line(96,d2,'reed',1.51,.15)
    line(120,[(0,57,2.45,.73),(3,59,2.55,.79),(6,60,4.3,.84),(12,62,1.43,.6),(15,59,2.37,.83),(19,61,1.3,.65),(21,62,2,.71)],'tine',1.94,.09)
    line(144,verse,'alto',1.63,-.17)
    line(168,d2,'felt',2.34,.07)
    line(192,verse,'reed',1.39,.15)
    line(216,verse[:8]+[(12,62,2.7,.74),(15,59,1.66,.75),(18,61,1.87,.64),(21,62,2.65,.85)],'felt',1.94,.1)
# A short stereo hall, with diffuse early reflections and a damped late field.
for ch in (0,1):
    t=np.arange(78000)/rate
    h=rng.standard_normal(len(t))
    h=np.convolve(h,np.hanning(14),'same')
    h*=np.exp(-4*t)*np.minimum(1,np.maximum(0,t-.026)*22)
    h*=.79/np.linalg.norm(h)
    for ms,g in ((38,.31),(55,-.22),(69,.19),(109,-.11),(142,.07)):
        h[round(rate*.001*(ms+ch*6))]+=g
    H=np.fft.rfft(h,n=262144)
    for j in range(0,length,131072):
        m=min(length-j,262144)
        master[ch,j:j+m]+=np.fft.irfft(np.fft.rfft(aux[ch,j:j+131072],n=262144)*H)[:m]
    master[ch,-rate*3:]*=np.linspace(1,0,rate*3)**1.35
master*=.86/np.max(abs(master))
with wave.open(name+'.wav','wb') as f:
    f.setparams((2,2,rate,0,'NONE','not compressed'))
    f.writeframes((master.T*32767).astype('<i2').tobytes())
with open(name+'.csv','w',newline='')as f:
    wr=csv.writer(f);wr.writerow(['beat','onset_s','instrument','midi','duration_beats','velocity','pan']);wr.writerows(sorted(events))
print(name,len(events),round(length/rate,2))
