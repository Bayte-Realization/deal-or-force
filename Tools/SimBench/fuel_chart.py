"""Собрать автономный отчёт K01 по двум прогонам SimBench на 2920 дней.

Из корня проекта после --fuel-trace и verify_fuel_trace.py выполните
    python -B Tools/SimBench/fuel_chart.py runs/555 runs/20260830 report.html

В каждой папке обязательны weekly.csv (417 полных недель с положительным
спросом) и anniversaries.csv (день 0 и восемь годовщин). Скрипт проверяет
формат и согласованность этих таблиц. Проверка сделок и воспроизводимости
остаётся в verify_fuel_trace.py.

В CSV нет зерна. Для подписи используйте журнал рядом с каталогом, например
runs/555-trace.log для runs/555 или runs/t555.log для runs/t555.csv.
Допускается также trace.log внутри каталога. Если журналов нет, на графике
будут серии А и Б в порядке аргументов. Имена файлов в отчёт не попадают.
"""
import argparse
import csv
import json
import math
from pathlib import Path
import re

DAYS = 2920
HEADER = (
    "day,market_day,made,drawn,stocked,stock,demand,imports,exports,routed,"
    "seller_value,served,coverage,available_to_users,plants,fuel_deposits,completed,plants_completed"
).split(",")
KEYS = ("made", "demand", "served", "coverage")


def read_table(path, days):
    """Read only the numeric summary format emitted by FuelTraceReport."""
    result = []
    with path.open(encoding="utf-8-sig", newline="") as stream:
        reader = csv.DictReader(stream, strict=True)
        if reader.fieldnames != HEADER:
            raise ValueError(f"{path} — unexpected K01 header")
        for i, row in enumerate(reader):
            if i >= len(days) or None in row or None in row.values():
                raise ValueError(f"{path} row {i+2} — wrong field or row count")
            day = days[i]
            if row["day"] != str(day) or row["market_day"] != str(day - day % 7):
                raise ValueError(f"{path} row {i+2} — expected market snapshot for day {day}")
            values = {k: float(v) for k, v in row.items()}
            if not all(math.isfinite(v) and v >= 0 for v in values.values()):
                raise ValueError(f"{path} day {day} — invalid quantity")
            if any(not values[key].is_integer() for key in ("completed", "plants_completed", "plants")):
                raise ValueError(f"{path} day {day} — expected integer counts")
            demand, served, coverage = (values[k] for k in ("demand", "served", "coverage"))
            if (demand <= 0 or served > demand or coverage > 1 or
                    not math.isclose(coverage, served / demand, rel_tol=1e-9)):
                raise ValueError(f"{path} day {day} — inconsistent demand, served or coverage")
            result.append(values)
    if len(result) != len(days):
        raise ValueError(f"{path} — expected {len(days)} rows, found {len(result)}")
    return result


def trace_seed(root, final):
    candidates = [root / "trace.log", root.parent / (root.name + "-trace.log")]
    if root.suffix == ".csv":
        candidates.append(root.with_suffix(".log"))
    logs = [path for path in candidates if path.is_file()]
    if not logs:
        return None
    if len(logs) > 1:
        raise ValueError(f"{root} — ambiguous trace logs")
    raw = logs[0].read_bytes()
    text = raw.decode("utf-16" if raw.startswith(b"\xff\xfe") else "utf-8-sig")
    checks = re.findall(r"^FUEL_CHECK seed=(-?[0-9]+) day=([0-9]+) fp=[0-9A-F]{16} rng=[0-9]+\s*$", text, re.M)
    if not checks:
        raise ValueError(f"{logs[0]} — missing K01 checkpoints")
    seed = int(checks[0][0])
    expected = [(str(seed), str(day)) for day in range(0, DAYS + 1, 365)]
    label = re.fullmatch(r"t?(-?[0-9]+)(?:\.csv)?", root.name)
    if not -(2**31) <= seed < 2**31 or checks != expected or (label and int(label[1]) != seed):
        raise ValueError(f"{logs[0]} — wrong seed or incomplete checkpoints")
    stamps = re.findall(r"^FUEL_TRACE weeks=417 routes=[0-9]+ completed=([0-9]+) plants=([0-9]+)\s*$", text, re.M)
    if stamps != [(str(int(final["completed"])), str(int(final["plants_completed"])))]:
        raise ValueError(f"{logs[0]} — completion counts do not match the trace")
    return seed


def observations(root):
    weekly = read_table(root / "weekly.csv", range(7, DAYS + 1, 7))
    annual = read_table(root / "anniversaries.csv", range(0, DAYS + 1, 365))
    for snapshot in annual[1:]:
        day = int(snapshot["market_day"])
        week = weekly[day // 7 - 1]
        # Construction counts may advance between the last market and an anniversary.
        for key in KEYS:
            if not math.isclose(snapshot[key], week[key], rel_tol=2e-6, abs_tol=2e-6):
                raise ValueError(f"{root} day {day} — inconsistent annual {key}")
    data = [[row[key] for key in KEYS] for row in weekly]
    first_global = next((i for i, (m, d, _, _) in enumerate(data) if m < d), None)
    first_local = next((i for i, (_, d, s, _) in enumerate(data) if s < d), None)
    worst = min(range(len(data)), key=lambda i: data[i][3])
    return dict(rows=data, globalDayIndex=first_global, localDayIndex=first_local, worst=worst,
                seed=trace_seed(root, annual[-1]))


PAGE = r'''<!doctype html>
<html lang="ru">
<head>
<meta charset="utf-8">
<meta name="viewport" content="width=device-width,initial-scale=1">
<title>Ядерное топливо · K01 · Deal or Force</title>
<style>
:root{--ink:#162e38;--paper:#f7f5ed;--muted:#506461;--line:#c8cdc3;--gold:#95590c;--a:#17426a;--b:#ad531f;--c:#147566;--serif:Georgia,"Times New Roman",serif}
*{box-sizing:border-box}body{margin:0;background:var(--paper);color:var(--ink);font:15px/1.44 system-ui,"Segoe UI",sans-serif;font-variant-numeric:tabular-nums}
main{width:min(1216px,94%);margin:auto;padding:16px 0 24px}
header,.between,.controls,.legend,.timeline,.brand{display:flex;align-items:center;gap:12px;flex-wrap:wrap}
header,.between{justify-content:space-between}header{border-top:4px solid;border-bottom:1px solid;padding:11px 0}
.brand{font:bold 23px var(--serif);letter-spacing:-.04em}.brand i,.gold{color:var(--gold)}.brand i{font-weight:400}
.cap{font:bold 11px/1.5 system-ui,sans-serif;letter-spacing:.115em;text-transform:uppercase}
p,h1,h2{margin:0}h1{font:normal clamp(40px,5.2vw,69px)/1.08 var(--serif);letter-spacing:-.046em}
h2{font:normal 27px/1.2 var(--serif);letter-spacing:-.02em}.intro{padding:20px 0 18px}
.intro p{margin-top:6px;color:var(--muted)}button,select{font:600 14px system-ui,sans-serif;color:inherit;cursor:pointer;background:transparent;border:1px solid #acb7af;border-radius:3px;padding:9px 13px;min-height:42px}
button:focus-visible,input:focus-visible,select:focus-visible,summary:focus-visible{outline:3px solid #bb8329;outline-offset:3px}
button:hover:not(:disabled){background:#f0e4cb}button:disabled{cursor:default;opacity:.42}button[aria-pressed=true],button[aria-pressed=true]:hover:not(:disabled){color:white;background:var(--ink);border-color:var(--ink)}
.controls{gap:6px}.controls span{margin-right:5px}.layout{display:grid;grid-template-columns:minmax(0,1fr) minmax(245px,25%);gap:28px;border-top:3px double var(--ink)}
section,aside{min-width:0;padding-top:17px}aside{padding-left:22px;border-left:1px solid var(--line)}
.stamp{font:normal 22px var(--serif);white-space:nowrap}
.metrics{display:grid;grid-template-columns:repeat(4,1fr);gap:15px;padding:16px 0 0}
.metric{border-top:1px solid var(--line);padding-top:9px;min-width:0}
.metric span,.legend{color:var(--muted);font-size:14px}.metric strong{display:block;font:normal clamp(24px,3vw,39px)/1.18 var(--serif);letter-spacing:-.025em;font-variant-numeric:lining-nums tabular-nums}
.metric b,.legend b{display:inline-block;width:20px;border-top:3px solid var(--sw);vertical-align:middle;margin-right:7px}
svg.chart{display:block;width:100%;height:clamp(218px,29vh,336px);cursor:crosshair;touch-action:pan-y;margin:6px 0 0;user-select:none}
svg text{font:12px system-ui,sans-serif;fill:var(--muted)}.chart path,.chart line{fill:none;vector-effect:non-scaling-stroke}
.timeline{display:grid;grid-template-columns:44px minmax(0,1fr) 44px;gap:10px}
.timeline input{width:100%;height:44px;margin:0;accent-color:var(--ink);cursor:pointer}
.timeline button{font-size:19px;line-height:1;padding:7px}
.help,.note,footer{font-size:13px;color:var(--muted)}.help{text-align:center}.jump{display:block;text-align:left;border:0;border-top:1px solid var(--line);border-radius:0;width:100%;padding:12px 0;font:inherit}
.jump span{display:block}.jump .head{display:flex;justify-content:space-between;gap:5px;font:normal 23px/1.15 var(--serif);margin-bottom:5px}
.jump small{display:block;font-size:13px;color:var(--muted);margin-top:4px}aside h2{margin:4px 0 10px}
#finding{margin:4px 0 16px;font:italic 18px/1.35 var(--serif)}.delta{display:grid;grid-template-columns:1fr auto;gap:6px 9px;border-top:2px solid var(--ink);padding-top:10px;margin-top:6px;font-size:14px}
.comparison{border-top:1px solid var(--ink);margin-top:18px;padding-top:14px}#compare{height:171px}.legend{gap:17px}.legend strong{color:var(--ink)}
footer{border-top:1px solid;padding-top:11px;margin-top:10px}summary{cursor:pointer;color:var(--ink);font-weight:600}
details p{margin-top:6px;max-width:110ch}code{overflow-wrap:anywhere}
@media(max-width:880px){
.layout{display:flex;flex-direction:column;gap:14px}aside{border-top:1px solid var(--ink);border-left:0;padding-left:0}
#events{display:grid;grid-template-columns:repeat(3,minmax(0,1fr));gap:14px}.metric strong{font-size:31px}
}
@media(max-width:620px){
main{width:92%;padding-top:9px}header{gap:5px}.brand{font-size:20px}.intro{padding:13px 0}
.metrics{grid-template-columns:repeat(2,minmax(0,1fr));gap:9px 14px}.metric{padding-top:5px}.metric strong{font-size:28px}
#events{grid-template-columns:1fr;gap:0}.jump{padding:11px 0}.help{text-align:left}
h2{font-size:25px}.legend{gap:6px 14px}.comparison .between{gap:8px}svg.chart{height:222px}
}
@media print{button,select,.timeline,.help{display:none}.jump{display:block}main{width:100%}.layout{display:grid}#compare{height:155px}}
</style>
</head>
<body><main>
<header><div class="brand"><svg width="28" height="28" viewBox="0 0 40 40" aria-hidden="true"><circle cx="20" cy="20" r="15" fill="none" stroke="currentColor"/><path fill="currentColor" d="M20 0L24 16L40 20L24 24L20 40L16 24L0 20L16 16Z"/><path fill="#c78531" d="M7 7L23 17L33 33L17 23Z"/></svg><span>Deal <i>or</i> Force</span></div>
<span class="cap gold">K01 &nbsp; / &nbsp; Экономический атлас</span></header>
<div class="intro between"><div><h1>Ядерное топливо</h1>
<p>Два прогона по 2 920 дней. В каждом — 417 полных недель.</p></div>
<div class="controls" role="group" aria-label="Выбор прогона"><span class="cap" id="kind">Прогон</span><button data-seed="0"></button><button data-seed="1"></button></div></div>
<div class="layout"><section>
<div class="between"><h2>Мировой рынок</h2><output class="stamp" id="stamp" for="week" aria-live="polite"></output></div>
<div class="metrics">
<div class="metric" style="--sw:var(--a)"><span><b></b>Выпуск</span><strong id="made"></strong></div>
<div class="metric" style="--sw:var(--b)"><span><b></b>Спрос</span><strong id="demand"></strong></div>
<div class="metric" style="--sw:var(--c)"><span><b></b>Удовлетворено</span><strong id="served"></strong></div>
<div class="metric"><span>Покрытие</span><strong id="coverage"></strong></div></div>
<svg class="chart" id="market" role="img" aria-label="Выпуск, спрос и удовлетворённый спрос по дням"></svg>
<div class="timeline"><button id="previous" aria-label="На неделю назад">←</button><input aria-label="Неделя кампании" type="range" id="week" min="1" max="417" step="1" value="417"><button id="next" aria-label="На неделю вперёд">→</button></div>
<p class="help">Выберите день на графике или передвиньте ползунок. На шкале — дни кампании.</p>
</section>
<aside><p class="cap gold" id="timelineTitle"></p><h2>Первые расхождения</h2><p id="finding"></p><div id="events"></div>
<div class="delta"><span>Выпуск минус спрос</span><strong id="balance"></strong><span>Не удовлетворено</span><strong id="unmet"></strong></div>
<p class="note" id="when"></p></aside></div>
<section class="comparison"><div class="between"><h2>Сравнение двух прогонов</h2>
<div class="legend"><span><b style="--sw:var(--ink)"></b><span id="label0"></span> &nbsp;<strong id="v0"></strong></span><span><b style="--sw:var(--gold);border-top-style:dashed"></b><span id="label1"></span> &nbsp;<strong id="v1"></strong></span></div>
<select id="metric" aria-label="Показатель для сравнения"><option value="3">Покрытие</option><option value="0">Выпуск</option><option value="1">Спрос</option><option value="2">Удовлетворено</option></select></div>
<svg id="compare" class="chart" role="img" aria-label="Два прогона за один и тот же период"></svg></section>
<footer><div class="between"><p>Единицы игрового рынка. Первая неделя — день 7, последняя — день 2 919. День 2 920 не образует полной недели.</p>
<details><summary>Данные и расчёт</summary>
<p>Каждая точка отражает состояние рынка в конце недели. Выпуск <code>made</code> сопоставлен со спросом <code>demand</code>. Мировой дефицит выпуска впервые отмечен там, где выпуск меньше спроса.</p>
<p>Удовлетворённый спрос <code>served</code> учитывает исполнение на отдельных рынках. Местные недопоставки в сумме равны <code>demand − served</code>. Покрытие <code>coverage</code> равно <code>served / demand</code>. Агрегаты не указывают, в какой стране возникла нехватка и по какой причине.</p>
<p>Оба источника — таблицы <code>weekly.csv</code> из отчётов K01. Первые случаи и минимум рассчитаны до округления. Для каждой серии использованы 417 строк с совпадающими <code>day</code> и <code>market_day</code>.</p></details></div></footer>
</main><script>
const traces=__DATA__;
const $=id=>document.getElementById(id);
const labels=traces.map((t,n)=>t.seed===null?["Серия А","Серия Б"][n]:String(t.seed));
const buttons=[...document.querySelectorAll('[data-seed]')];
const values=[$('v0'),$('v1')];
if(traces.every(t=>t.seed!==null))$("kind").textContent="Зерно";
const keys=['made','demand','served','coverage'];
const N=traces[0].rows.length;
const fmt=new Intl.NumberFormat('ru-RU',{minimumFractionDigits:2,maximumFractionDigits:2});
const num=x=>fmt.format(x).replace('-','−');
const pct=x=>num(x*100)+' %';
const day=i=>(i+1)*7;
const charts=new Map();
let seed=0,index=N-1;

function timeline(){
 const t=traces[seed], g=t.globalDayIndex, l=t.localDayIndex;
 $('timelineTitle').textContent=t.seed===null?labels[seed]:'Зерно '+labels[seed];
 $('finding').textContent=l!==null&&g!==null&&l<g
  ? 'Первые недопоставки на местах отмечены на '+(g-l)+' '+({one:'неделю',few:'недели',many:'недель'}[new Intl.PluralRules('ru').select(g-l)])+' раньше мирового дефицита выпуска.'
  : 'Сопоставьте выпуск со спросом и фактическим покрытием.';
 $('events').replaceChildren();
 function jump(row,title,body){
  if(row===null)return;
  const b=document.createElement('button');b.className='jump';
  b.innerHTML='<span class="head">День '+day(row)+' <span aria-hidden="true" class="gold">↗</span></span><span>'+title+'</span><small>'+body+'</small>';
  b.onclick=()=>{select(row);if(matchMedia('(max-width:880px)').matches)$('stamp').scrollIntoView({block:'start'})};
  $('events').append(b);
 }
 if(l!==null)jump(l,'Первые местные недопоставки','Не удовлетворено '+num(t.rows[l][1]-t.rows[l][2])+' при выпуске '+num(t.rows[l][0]));
 if(g!==null)jump(g,'Первый мировой дефицит выпуска','Спрос '+num(t.rows[g][1])+' при выпуске '+num(t.rows[g][0]));
 jump(t.worst,'Минимальное покрытие',pct(t.rows[t.worst][3])+' за весь период наблюдения');
}

function graph(id,series,range,percent){
 const svg=$(id), w=svg.clientWidth, h=svg.clientHeight;
 if(!w||!h)return;
 const L=percent?44:33,R=w-22,T=14,B=h-28;
 const x=i=>L+(R-L)*i/(N-1);
 const y=v=>B-(v-range[0])/(range[1]-range[0])*(B-T);
 let html='';
 for(let n=0;n<=range[2];n++){
  const value=range[0]+(range[1]-range[0])*(n/range[2]),pos=y(value);
  html+='<line x1="'+L+'" y1="'+pos+'" x2="'+R+'" y2="'+pos+'" stroke="#c8cdc3"/>';
  html+='<text x="'+(L-8)+'" y="'+(pos+4)+'" text-anchor="end">'+(percent?Math.round(value*100)+'%':Math.round(value))+'</text>';
 }
 const ticks=w<520?[0,104,208,312,416]:[0,52,104,156,208,260,312,364,416];
 for(const n of ticks){
  html+='<text x="'+x(n)+'" y="'+(h-7)+'" text-anchor="middle">'+day(n)+'</text>';
 }
 for(const [data,column,color,dash] of series){
  const coords=data.map((r,i)=>(i?'L':'M')+x(i).toFixed(2)+' '+y(r[column]).toFixed(2)).join('');
  html+='<path d="'+coords+'" stroke="var(--'+color+')" stroke-width="2.1" stroke-linejoin="round" '+(dash?'stroke-dasharray="6 4"':'')+'/>';
 }
 html+='<g class="focus"><line y1="'+T+'" y2="'+B+'" stroke="var(--ink)" stroke-width="1.2" stroke-dasharray="3 3"/>';
 for(const [,,color] of series)html+='<circle r="4.5" fill="var(--'+color+')" stroke="var(--paper)" stroke-width="1.7"/>';
 svg.setAttribute('viewBox','0 0 '+w+' '+h);
 svg.innerHTML=html+'</g>';
 const focus=svg.querySelector('.focus'),dots=focus.querySelectorAll('circle');
 charts.set(id,i=>{
  focus.setAttribute('transform','translate('+x(i)+' 0)');
  series.forEach(([data,col],n)=>dots[n].setAttribute('cy',y(data[i][col])));
 });
 function move(e){select(Math.round((e.clientX-svg.getBoundingClientRect().left-L)*(N-1)/(R-L)))}
 svg.onpointerdown=e=>{svg.setPointerCapture(e.pointerId);move(e)};
 svg.onpointermove=e=>{if(svg.hasPointerCapture(e.pointerId))move(e)};
}

function redraw(){
 const rows=traces[seed].rows,metric=Number($('metric').value);
 const peak=Math.max(...traces.flatMap(t=>t.rows.map(r=>Math.max(r[0],r[1],r[2]))));
 const top=Math.max(10,Math.ceil(peak/10)*10),volume=[0,top,Math.min(6,top/10)];
 const floor=Math.min(...traces.flatMap(t=>t.rows.map(r=>r[3])));
 const minPct=Math.min(.5,Math.floor(floor*10)/10);
 graph('market',[[rows,0,'a'],[rows,1,'b'],[rows,2,'c']],volume,false);
 graph('compare',[[traces[0].rows,metric,'ink'],[traces[1].rows,metric,'gold',true]],
  metric===3?[minPct,1,Math.round((1-minPct)*10)]:volume,metric===3);
 select(index);
}
function select(i){
 index=Math.min(N-1,Math.max(0,i));const row=traces[seed].rows[index];
 $('week').value=index+1;
 const stamp='Неделя '+(index+1)+' · день '+day(index);
 $('stamp').textContent=stamp;$('week').setAttribute('aria-valuetext',stamp);
 $('previous').disabled=index===0;$('next').disabled=index===N-1;
 keys.forEach((key,n)=>$(key).textContent=n===3?pct(row[n]):num(row[n]));
 $('balance').textContent=(row[0]>row[1]?'+':'')+num(row[0]-row[1]);
 $('unmet').textContent=num(row[1]-row[2]);
 $('when').textContent='На выбранной неделе · день '+day(index);
 const m=Number($('metric').value);
 traces.forEach((t,i)=>values[i].textContent=(m===3?pct:num)(t.rows[index][m]));
 for(const f of charts.values())f(index);
}
function switchSeed(value){
 seed=value;
 buttons.forEach((b,i)=>b.setAttribute('aria-pressed',i===seed));
 timeline();redraw();
}
buttons.forEach((b,i)=>{
 b.textContent=$('label'+i).textContent=labels[i];
 b.dataset.seed=String(traces[i].seed??['A','B'][i]);
 values[i].id='v'+b.dataset.seed;
 b.onclick=()=>switchSeed(i);
});
$('week').oninput=e=>select(Number(e.target.value)-1);
$('previous').onclick=()=>select(index-1);
$('next').onclick=()=>select(index+1);
$('metric').onchange=redraw;
window.addEventListener('resize',redraw);
switchSeed(0);
</script></body></html>'''


def main():
    parser = argparse.ArgumentParser(description="Compare two 2920-day K01 nuclear fuel traces.")
    parser.add_argument("first", type=Path, help="first --fuel-trace directory")
    parser.add_argument("second", type=Path, help="second --fuel-trace directory")
    parser.add_argument("output", type=Path, help="destination .html file")
    args = parser.parse_args()
    try:
        if args.output.suffix.lower() != ".html" or args.output.is_symlink():
            raise ValueError("Expected a regular .html output path")
        traces = [observations(root) for root in (args.first, args.second)]
        a, b = traces
        if a["rows"] == b["rows"] or (a["seed"] is not None and a["seed"] == b["seed"]):
            raise ValueError("Expected two distinct traces and seeds")
        # Only finite numbers and nulls from the explicitly selected report fields.
        # Neither free text from the CSV/log nor path names reach the HTML.
        numbers = json.dumps(traces, separators=(",", ":"), allow_nan=False)
        args.output.write_text(PAGE.replace("__DATA__", numbers), encoding="utf-8")
    except (OSError, ValueError, csv.Error) as exc:
        parser.error(str(exc))


if __name__ == "__main__":
    main()
