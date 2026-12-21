"""Render the two mixes after score.py, using FFmpeg and libvorbis."""
import subprocess as sp, sys, json, re, os, shutil
from pathlib import Path
os.chdir(Path(__file__).resolve().parent)
ff=shutil.which('ffmpeg') or str(Path.home()/'AppData/Local/Microsoft/WinGet/Links/ffmpeg.exe')
def run(src,fx,args):
 p=sp.run([ff,'-nostdin','-n','-nostats','-hide_banner','-threads','1','-filter_threads','1','-i',str(src),'-af',fx,*args],stdout=sp.PIPE,stderr=sp.PIPE)
 if p.returncode:raise RuntimeError(p.stderr[-625:])
 return p.stderr.decode('utf-8',errors='replace')
target='loudnorm=I=-20:TP=-2:LRA=9:print_format=json'
def measure(path,fx):
 lines=run(path,fx,['-f','null','-'])
 return json.loads(lines[lines.rfind('{'):lines.rfind('}')+1])
for song,title in [('before_the_vote','Before the Vote'),('ferry_at_seven','The Seven O’Clock Ferry')]:
 path=Path(song+'.wav')
 eq='highpass=f=38,equalizer=f=270:width_type=q:w=1.1:g=-1.2,equalizer=f=1200:width_type=q:w=0.65:g=1.0,lowpass=f=8000,'
 m=measure(path,eq+target)
 print(song,m,flush=True)
 lf=target+':measured_I='+m['input_i']+':measured_LRA='+m['input_lra']+':measured_TP='+m['input_tp']+':measured_thresh='+m['input_thresh']+':offset='+m['target_offset']+':linear=true'
 run(path,eq+lf,['-ar','44100','-ac','2','-map_metadata','-1','-metadata','title='+title,'-metadata','album=Deal or Force','-c:a','libvorbis','-q:a','5',song+'.ogg'])
 final=measure(song+'.ogg',target)
 print('master',song,final,flush=True)
 assert -21<float(final['input_i'])<-19 and float(final['input_tp'])<-1
 Path(song+'.json').write_text(json.dumps(final,indent=2)+'\n')
