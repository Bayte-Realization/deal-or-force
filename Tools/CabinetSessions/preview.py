"""Illustrative 48 second sequence. This is an offline mix, not a game recording."""
from pathlib import Path
import numpy as np,os,shutil,json,subprocess as sp,wave
R=44100
power=lambda db:10**(db/20)
ff=shutil.which('ffmpeg') or str(Path.home()/'AppData/Local/Microsoft/WinGet/Links/ffmpeg.exe')
def read(file,start=0,seconds=48):
 raw=sp.check_output([ff,'-nostdin','-v','error','-ss',str(start),'-threads','1','-i',str(file),'-t',str(seconds),'-ar',str(R),'-ac','2','-f','f32le','-'])
 return np.frombuffer(raw,'<f4').reshape(-1,2)
t=np.arange(48*R)/R
master=np.zeros((len(t),2))
cue_list=[
 (2.8,'ui_select',-20,'Выбор в меню'),(4.15,'country_selected',-15,'Выбор страны'),(6.6,'campaign_start',-10,'Начало кампании'),
 (11.1,'map_select',-21,'Карта'),(11.63,'map_select',-21,'Соседняя область'),(12.37,'map_focus',-15,'Фокус камеры'),
 (13.8,'game_pause',-15,'Пауза'),(14.9,'game_resume',-15,'Продолжить'),(16.4,'diplomacy_page',-15,'Дипломатия'),
 (18.8,'deal_sent',-15,'Предложение отправлено'),(20.9,'deal_received',-11,'Получен ответ'),(22.7,'deal_concluded',-15,'Договор заключён'),
 (24.6,'construction_queued',-15,'В очередь строительства'),(26.2,'action_denied',-15,'Отказ'),(27.4,'construction_complete',-10,'Объект готов'),
 (29.7,'army_move',-17,'Приказ о движении'),(31.8,'event_alert',-10,'Предупреждение'),(34.5,'war_declared',-7,'Объявление войны'),
 (37.7,'battle_lost',-10,'Поражение'),(40.6,'peace_signed',-7,'Мирный договор'),(44.5,'save_complete',-15,'Сохранение')]
fade=np.clip((t-6)/4.8,0,1)*np.pi/2
master+=read('before_the_vote.ogg',21)*np.cos(fade)[:,None]*.55
master+=read('ferry_at_seven.ogg',11)*np.sin(fade)[:,None]*.55
sounds=np.zeros_like(master)
for at,id,gain,words in cue_list:
 i=int(at*R)
 x=read('sound/audio/'+id+'.wav')
 if gain>=-10 and id in ('war_declared','peace_signed','battle_lost','event_alert'):
  duck=np.interp(t,[at,at+.095,at+len(x)/R,at+len(x)/R+.92],[1,.60,.60,1])
  master*=duck[:,None]
 sounds[i:i+len(x)]+=x*power(gain)*.8
field=read('sound/audio/sea_coast.ogg',0,32)
master[8*R:40*R]+=field*np.interp(t[8*R:40*R],[8,11,36,40],[0,.7,.7,0])[:,None]
master+=sounds
master*=np.interp(t,[0,.8,45,47.95],[0,1,1,0])[:,None]
master*=min(.81/np.max(abs(master)),.069/np.std(master))
with wave.open('Scene.wav','wb')as f:
 f.setparams((2,2,R,0,'NONE','PCM'));f.writeframes((32767*master).astype('<i2').tobytes())
for file,fn in [('Scene.wav','Scene'),('before_the_vote.ogg','Before-the-Vote'),('ferry_at_seven.ogg','Ferry-at-Seven')]:
 sp.run([ff,'-loglevel','error','-threads','1','-y','-i',file,'-c:a','libmp3lame','-b:a','224k',fn+'.mp3'],check=True)
Path('scene.json').write_text(json.dumps(cue_list,ensure_ascii=False),encoding='utf8')
print('mix',len(master)/R,'s',np.max(abs(master)),np.std(master))
