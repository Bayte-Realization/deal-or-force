"""Original dry foley and tactical atmospheres. NumPy, 44.1 kHz. No sample input."""
import os, math, wave, json, hashlib, subprocess as sp, shutil, tempfile
import numpy as np
from pathlib import Path
R=44100
ff=shutil.which('ffmpeg') or str(Path.home()/'AppData/Local/Microsoft/WinGet/Links/ffmpeg.exe')
folder=Path('sound/audio')
folder.mkdir(parents=True,exist_ok=True)
db=lambda x:10**(x/20)
def wav(path,x):
    with wave.open(str(path),'wb') as f:
        f.setparams((2,2,R,0,'NONE','PCM'));f.writeframes((32767*x.T).astype('<i2').tobytes())
def foley(name,dur,parts,peak=-6):
    # Objects are combinations of damped wooden modes, a moving sheet, ink,
    # a felt catch, a rolling spring or a bowed warning. Offsets in ms.
    rng=np.random.default_rng(int(hashlib.sha256(name.encode()).hexdigest()[:8],16))
    out=np.zeros((2,int(R*dur/1000)))
    for ms,kind,pitch,size,level in parts:
        k=round(ms*R/1000); duration=size*.001
        t=np.arange(min(out.shape[1]-k,round(duration*R)))/R
        lin=t/duration
        def noise(hz):
            n=max(3,int(hz*duration)+2)
            return np.interp(t*hz,np.arange(n),rng.normal(size=n))
        v=2*np.pi*pitch*t
        if kind in 'wdk':
            # Inharmonic membrane, mahogany block, padded latch.
            modes={'w':[1,1.72,2.59,4.28,6.5],'d':[1,1.37,1.81,2.13,3.21],'k':[1,1.24,2.11,3.98,5.11]}[kind]
            x=np.zeros_like(v)
            u=v+(1-np.exp(-44*t))*(2.6 if kind=='d' else .72)
            for i,m in enumerate(modes):
                x+=np.sin(u*m+rng.uniform(-.52,.52))*np.exp(-lin*(5+i*.55))/(1+i)
            x+=.43*np.exp(-lin*9)*noise(2600)+.16*np.exp(-lin*17)*noise(7800)
            x*=1-np.exp(-t*(460 if kind=='d' else 1300))
        elif kind in 'ps':
            x=noise(pitch)*.72+noise(1300)*.32+.17*noise(6700)
            x*=np.maximum(.08,.56+.24*noise(32)+.13*noise(144))
            x*=np.sin(np.pi*lin)**1.2
            if kind=='s':x*=.26+.74*np.cos(v*.062+np.pi*lin**2*3)**6
        else:
            x=np.sin(v)+.35*np.sin(v*2.005)+.14*np.sin(v*3.001)
            x+=.26*np.sin(v*.994+.51)+.04*noise(1080)
            x*=np.sin(np.pi*lin)**1.55
        x*=np.clip((1-lin)*16,0,1)
        pan=rng.uniform(.36,.64) if kind in 'ps' else rng.uniform(.465,.535)
        for j,g in enumerate((1-pan,pan)):
            out[j,k:k+len(t)]+=x*g*level
    # Cabinet reflections. Peak trim is before the game's per-channel gain.
    for j in range(2):
        for ms,g in [(8.1,.14),(13.2,-.083),(24.4,.051)]:
            i=int(R*(ms+j*.94)*.001)
            out[j,i:]+=out[1-j,:-i]*g
    out[:,-235:]*=np.linspace(1,0,235)
    out*=db(peak)/np.max(abs(out))
    wav(folder/(name+'.wav'),out)
def cue(k,d,*p,pk=-6):foley(k,d,p,pk)
# The two most frequent actions share material but have different contours.
cue('ui_select',76,(0,'k',482,61,1),(7,'w',764,34,.32),(18,'p',3800,31,.18),pk=-6)
cue('map_select',103,(0,'p',2090,41,.74),(8,'w',257,91,1),(17,'k',537,52,.42),pk=-5)
cue('shell_plate_tap',80,(0,'k',445,64,1),(15,'w',660,46,.49))
cue('shell_drawer_slide',205,(0,'w',198,75,.35),(7,'s',878,164,.51),(128,'k',247,73,1))
cue('shell_map_lens',142,(0,'s',1000,86,.51),(33,'k',648,56,.7),(70,'w',460,67,1))
cue('game_pause',164,(0,'w',460,81,.82),(57,'k',242,96,1))
cue('game_resume',159,(0,'k',242,98,1),(53,'w',460,77,.88))
cue('action_denied',212,(0,'s',1181,62,.34),(1,'w',254,102,.92),(88,'w',196,111,1))
cue('save_complete',285,(0,'p',3400,110,.8),(78,'w',310,120,1),(149,'k',392,95,.6))
cue('country_selected',165,(0,'p',2866,91,.66),(24,'w',216,133,.96),(51,'k',321,83,.62))
cue('map_focus',175,(0,'s',1440,135,.45),(54,'k',525,60,.59),(90,'w',313,72,.83))
cue('diplomacy_page',301,(0,'p',4530,145,.5),(64,'p',1970,194,.68),(172,'k',242,96,.41))
cue('deal_sent',275,(0,'k',527,63,1),(54,'k',730,49,.58),(97,'p',3860,146,.67),(147,'k',449,84,.61))
cue('deal_received',460,(0,'s',1586,177,.42),(37,'p',3030,246,.5),(176,'w',250,224,1),(207,'k',491,92,.67))
cue('deal_concluded',357,(0,'w',298,145,.76),(96,'d',166,218,.94),(104,'k',490,66,.59),(140,'p',2030,145,.31))
cue('promise_seal',301,(0,'p',2860,130,.48),(71,'d',139,213,.94),(78,'w',414,91,.57))
cue('shell_dispatch_seal',368,(0,'p',2400,180,.79),(63,'k',314,91,.58),(122,'d',190,222,1))
cue('support_order',257,(0,'k',390,70,.78),(41,'s',895,163,.39),(112,'w',280,124,1))
cue('army_move',229,(0,'w',289,96,.85),(40,'s',1270,99,.64),(106,'k',367,87,1))
cue('ui_error',210,(0,'k',350,82,.7),(78,'w',197,127,1))
cue('construction_queued',213,(0,'w',440,95,.82),(88,'w',318,115,.95))
cue('construction_complete',486,(0,'w',245,157,.56),(98,'w',368,156,.81),(213,'w',490,208,.73))
cue('goal_pinned',187,(0,'p',2732,94,.83),(49,'k',557,70,.85),(77,'w',260,101,.77))
cue('network_connected',239,(0,'k',321,107,.9),(79,'k',479,134,1))
cue('network_disconnected',258,(0,'k',479,92,.82),(100,'k',321,139,1))
cue('policy_changed',486,(0,'p',1815,240,.85),(159,'s',1600,138,.47),(270,'w',322,163,1))
cue('event_alert',554,(0,'w',366,171,.78),(82,'w',275,242,.83),(10,'b',183.5,504,.25),pk=-8)
cue('situation_alert',880,(0,'d',147,341,.75),(162,'w',214,258,.6),(31,'b',146.83,791,.28),(150,'b',220,620,.21),pk=-7)
cue('war_declared',1488,(0,'d',102,640,1),(25,'s',491,682,.4),(96,'b',146.83,1262,.33),(180,'b',155.56,953,.158),(412,'d',91,700,.72),pk=-9)
cue('peace_signed',1459,(0,'p',2906,302,.78),(154,'w',267,305,.9),(90,'b',146.83,1085,.29),(345,'b',220,1095,.25),(394,'k',430,95,.38),pk=-9)
cue('battle_won',810,(0,'d',130.8,461,1),(171,'d',196,379,.77),(128,'b',261.6,654,.23),pk=-8)
cue('battle_lost',907,(0,'d',155.56,420,.92),(181,'d',103.8,551,1),(157,'b',155.56,725,.21),pk=-8)
cue('news_nuclear_detonation',1795,(0,'d',95,587,1),(80,'b',174.6,756,.28),(532,'b',164.8,862,.31),(601,'d',87,731,.8),(908,'b',116.5,818,.24),pk=-9)
cue('campaign_start',1208,(0,'p',3100,287,.57),(89,'w',293,265,.77),(147,'b',146.8,1023,.27),(370,'b',220,757,.24),pk=-7)
# Periodic filtered noise, with periodic slow movement. No repeated short samples.
def bed(name,seconds,components):
    n=round(R*seconds)
    phase=np.arange(n,dtype='f')*(2*np.pi/n)
    h=np.zeros((2,n),np.float32)
    rng=np.random.default_rng(1986+seconds)
    f=np.fft.rfftfreq(n,1/R)
    for lo,hi,speed,g in components:
        filt=np.minimum(1,f/lo)**2/(1+(f/hi)**4)
        mid=rng.normal(size=n)
        for j in (0,1):
            mono=mid*.77+rng.normal(size=n)*.63
            wavelet=np.fft.irfft(np.fft.rfft(mono)*filt)
            mod=.65+.23*np.sin(speed*phase+.46*j)+.15*np.sin((2*speed+1)*phase+1.6+j*.12)
            h[j]+=g*mod*wavelet/np.std(wavelet)
    h*=.015/np.std(h)
    with tempfile.TemporaryDirectory() as tmp:
        p=Path(tmp)/'field.wav'
        wav(p,h)
        def render(opts):
            return sp.run([ff,'-hide_banner','-nostdin','-loglevel','info','-threads','1','-filter_threads','1','-i',str(p),*opts],stdout=sp.PIPE,stderr=sp.PIPE,check=True).stderr.decode('utf8',errors='ignore')
        a=render(['-af','loudnorm=I=-43:TP=-4:LRA=10:print_format=json','-f','null','-'])
        delta=-43-float(json.loads(a[a.rfind('{'):a.rfind('}')+1])['input_i'])
        render(['-af','volume='+str(round(delta,3))+'dB','-c:a','libvorbis','-q:a','4','-ar',str(R),'-y',str(folder/(name+'.ogg'))])
bed('sea_coast',34,[(60,215,5,1),(179,925,6,.48),(1040,4430,5,.25)])
bed('mountain_snow',32,[(48,222,3,.75),(287,430,2,.31),(770,1900,4,.17)])
bed('land_calm',30,[(86,338,2,.41),(450,1481,3,.19),(1820,5230,8,.046)])
print('finished',len(list(folder.glob('*.wav'))),'cues',len(list(folder.glob('*.ogg'))),'beds')
