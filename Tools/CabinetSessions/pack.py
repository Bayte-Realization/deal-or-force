"""Package the optional soundtrack, foley and ambience. Run from the mix directory."""
from pathlib import Path
import json,subprocess as sp,shutil,os,zipfile,numpy as np,wave,hashlib
base=Path.cwd()
ff=shutil.which('ffmpeg') or str(Path.home()/'AppData/Local/Microsoft/WinGet/Links/ffmpeg.exe')
out=base/'CabinetSessions'
out.mkdir(exist_ok=True)
def data(p,obj):
 f=out/p;f.parent.mkdir(exist_ok=True,parents=True)
 f.write_bytes((json.dumps(obj,ensure_ascii=False,indent=2)+'\n').encode())
def source(key,src):
 f=out/key;f.parent.mkdir(exist_ok=True,parents=True)
 shutil.copyfile(base/src,f)
def decode(key,rate=44100):
 audio=sp.check_output([ff,'-nostdin','-v','error','-threads','1','-i',str(out/key),'-ar',str(rate),'-ac','2','-f','f32le','-'])
 x=np.frombuffer(audio,dtype='<f4').reshape(-1,2)
 assert np.isfinite(x).all() and abs(x).max()<.995 and abs(x).max()>.0005
 return x
data('manifest.json',dict(id='cabinet_sessions',name='Cabinet Sessions',version='0.1.0',enabled=True,load_order=105))
tracks={};library={};messages={'english':{},'russian':{}}
for id,context,title,ru,info,ri in [
 ('before_the_vote','menu','Before the Vote','До голосования','Main menu · Piano, bowed tones and a low pulse in four.','Главное меню · Фортепиано, смычковые тембры и низкий пульс в четыре доли.'),
 ('ferry_at_seven','campaign','The Seven O’Clock Ferry','Паром в семь','Peace and recovery · A six-eight variation on the opening theme.','Мир и восстановление · Вариация на тему главного меню в размере 6/8.')]:
 label='cabinet.music.'+id; f='audio/'+id+'.ogg'
 source('music/'+f,id+'.ogg')
 for lng,t,d in [('english',title,info),('russian',ru,ri)]:
  messages[lng][label]=t;messages[lng][label+'.purpose']=d
 tracks[id]=dict(file=f,label=label,when=context,weight=4 if context=='menu' else 3,volume_db=0,loop=False)
 if context!='menu':tracks[id]['moods']=['calm','recovery']
 x=decode('music/'+f)
 peaks=[round(float(np.max(abs(s))),5) for s in np.array_split(x,96)]
 library[id]=dict(name=label,purpose=label+'.purpose',file='music/'+f,kind='music',source='Deal or Force · Cabinet Sessions · Original synthesis',duration_seconds=round(len(x)/44100,3),peaks=peaks)
cues={};beds={}
for f in sorted((base/'sound/audio').iterdir()):
 id=f.stem;file='audio/'+f.name
 source('sound/'+file,f)
 if f.suffix=='.wav':
  with wave.open(str(f),'rb') as a:assert a.getnchannels()==2 and a.getframerate()==44100 and a.getsampwidth()==2
  cues[id]={'file':file}
  if id in ('ui_error','army_move'):cues[id].update(channel='interface',cooldown_ms=500 if id=='ui_error' else 300,volume_db=-2)
  if id=='news_nuclear_detonation':cues[id].update(channel='civil_emergency',yielding=False)
  y=np.frombuffer(f.read_bytes()[44:],dtype='<i2')
  assert abs(y).max()<29600 and abs(y).max()>5000 and abs(y[:2]).max()<200 and abs(y[-2:]).max()<20
 elif f.suffix=='.ogg':
  beds[id]=file
  x=decode('sound/'+file)
  print(id,len(x)/44100,round(float(np.max(abs(x[0]-x[-1]))),5))
assert len(cues)==34 and len(beds)==3
data('music/91_cabinet.json',dict(tracks=tracks))
data('sound/91_cabinet.json',dict(channels={'civil_emergency':dict(priority=3,volume_db=-7,independent=False,music_duck_db=-6,ambience_duck_db=-9)},cues=cues,map_ambience=dict(beds=beds)))
data('presentation/91_cabinet.json',dict(assets=library))
for l in messages:data('localization/'+l+'/91_cabinet.json',messages[l])
with zipfile.ZipFile('CabinetSessions.zip','w',compression=zipfile.ZIP_DEFLATED,compresslevel=5)as z:
 for f in sorted(out.rglob('*')):
  if f.is_file():z.write(f,'cabinet_sessions/'+f.relative_to(out).as_posix())
with zipfile.ZipFile('CabinetSessions.zip')as z:
 assert z.testzip() is None and len(z.namelist())==45
print('archive OK',len(cues),len(beds),len(tracks))
