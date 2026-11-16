'use strict';
// 한눈에 보기 (menu-redesign.md 7-6b). Same messages to the app as before; only the drawing changed.
// All stored strings (titles, names, addresses) go through textContent only.
const $=id=>document.getElementById(id);
const send=(type,extra={})=>window.chrome.webview.postMessage({type,...extra});
const TILE_NAMES={'todos':'지금 가장 중요한 것','weather':'날씨','pc':'PC 상태','pending':'확인 대기','next-event':'다음 일정','timer':'타이머','holiday':'다음 공휴일','news':'뉴스','shortcuts':'바로가기'};
const WEEK=['일','월','화','수','목','금','토'];
let timer=null,pc=null,pcOpen=false,editOpen=false,renderedOrder='',model=null,menuTile=null,undoAction=null,undoTimer=0,renderedDay='',formOpen=false;

function el(tag,value,className){const e=document.createElement(tag);if(value!=null)e.textContent=value;if(className)e.className=className;return e;}
function icon(name,size=16){return UiIcons.svg(name,size);}
function setIcon(host,name,size=16){host.replaceChildren(icon(name,size));}
function dateOnly(text){const [y,m,d]=text.split('-').map(Number);return new Date(y,m-1,d);}
function startOfDay(d){return new Date(d.getFullYear(),d.getMonth(),d.getDate());}
function dayDiff(a,b){return Math.round((startOfDay(a)-startOfDay(b))/86400000);}
const p2=n=>String(n).padStart(2,'0');
function hm(d){return `${p2(d.getHours())}:${p2(d.getMinutes())}`;}
function md(d){return `${p2(d.getMonth()+1)}.${p2(d.getDate())}`;}
function dayLabel(d,now){const n=dayDiff(d,now);if(n===0)return '오늘';if(n===1)return '내일';if(n===2)return '모레';return md(d);}
function inText(ms){
  const min=Math.max(1,Math.round(ms/60000));
  if(min<60)return `${min}분 후`;
  if(min<24*60){const h=Math.floor(min/60),m=min%60;return m?`${h}시간 ${m}분 후`:`${h}시간 후`;}
  return `${Math.round(min/1440)}일 후`;
}
function tagLine(word,kind,text){const line=el('div',null,'tag-line');line.append(el('span',word,'tag'+(kind?' '+kind:'')));if(text)line.append(el('span',text,'mono muted'));return line;}

function eventWhen(e,now){
  if(e.date){const d=dateOnly(e.date);return {left:dayDiff(d,now)<=0?'오늘':inText(startOfDay(d)-now),at:`${dayLabel(d,now)} · 종일`,now:false};}
  const start=new Date(e.start),end=e.end?new Date(e.end):null;
  if(start<=now&&end&&end>now)return {left:'진행 중',at:`${hm(end)}까지`,now:true};
  return {left:inText(start-now),at:dayDiff(start,now)===0?hm(start):`${dayLabel(start,now)} ${hm(start)}`,now:false};
}
function todoWhen(t,now){
  if(t.dueAt){const d=new Date(t.dueAt);if(d<now)return '기한 지남';return dayDiff(d,now)===0?`오늘 ${hm(d)}`:`${dayLabel(d,now)} ${hm(d)}`;}
  if(t.dueDate){const d=dateOnly(t.dueDate);if(dayDiff(d,now)<0)return '기한 지남';return dayLabel(d,now);}
  return '';
}

// The priority rules are the app's (DashboardPriority); the page only words them as tag + time.
function focusTag(f,now){
  const at=f.at?new Date(f.at):null;
  switch(f.reason){
    case 'overdue':return ['마감','due','기한 지남'];
    case 'due-today':return ['마감','due',at?`오늘 ${hm(at)}`:'오늘'];
    case 'due-tomorrow':return ['마감','due',at?`내일 ${hm(at)}`:'내일'];
    case 'event-soon':return at<=now?['진행 중','now',hm(at)]:['일정','event',`${inText(at-now)} · ${hm(at)}`];
    case 'rain':return ['날씨','event',`${hm(at)}부터${f.pop==null?'':` · 강수 ${f.pop}%`}`];
    case 'event-next':return ['일정','event',f.date?`${dayLabel(dateOnly(f.date),now)} · 종일`:`${dayLabel(at,now)} ${hm(at)}`];
    default:return ['할 일','',todoWhen({dueAt:f.at,dueDate:f.date},now)];
  }
}
function focusTitle(f){return f.reason==='rain'?`오늘 ${f.title} 소식`:f.title;}
function renderTodos(s,now){
  const main=$('focus-main');main.replaceChildren();
  const [first]=s.focus||[];
  if(first){const [word,kind,text]=focusTag(first,now);const title=el('p',focusTitle(first),'focus-title');title.title=focusTitle(first);main.append(tagLine(word,kind,text),title);}
  else main.append(el('p',s.error?'':'지금 챙길 일 없음','muted'));
  // 그다음: the open to-dos as check rows (the one shown above is not repeated).
  const list=$('todo-list');list.replaceChildren();
  const rows=s.todos.filter(t=>t.id!==first?.todoId).slice(0,4);
  for(const t of rows){
    const li=el('li'),label=el('label'),box=document.createElement('input'),when=todoWhen(t,now);
    box.type='checkbox';box.className='ui-check';box.setAttribute('aria-label',`${t.title} 완료`);
    box.onchange=()=>{box.disabled=true;send('complete-todo',{id:t.id});};
    label.append(box,el('span',t.title,'title'));li.append(label);
    if(when)li.append(el('span',when,'mono muted'));
    li.title=t.title;list.append(li);
  }
  $('todo-empty').hidden=rows.length>0||!!first||!!s.error;
  const rest=s.todoCount-rows.length-(first?.todoId?1:0);$('todo-more').hidden=rest<=0;$('todo-more').textContent=`외 ${rest}개`;
}
function renderEvents(s,now){
  const main=$('event-main'),rest=$('event-rest');main.replaceChildren();rest.replaceChildren();
  const [first,...others]=s.events;
  if(!first){main.append(el('p',s.error?'':'2주 안 일정 없음','muted'));return;}
  const w=eventWhen(first,now),title=el('div',first.title,'title');title.style.fontWeight='500';title.title=first.title;
  main.append(w.now?tagLine('진행 중','now',null):el('span',w.left,'mono accent'),title,el('span',[w.at,first.location,first.pending?'확인 전':null].filter(Boolean).join(' · '),'mono muted'));
  for(const e of others){const li=el('li'),ow=eventWhen(e,now);li.append(el('span',e.title,'title'),el('span',ow.at,'mono muted'));li.title=e.title;rest.append(li);}
}
function renderHoliday(s,now){
  const body=$('holiday-body');body.replaceChildren();
  if(s.holiday){const d=dateOnly(s.holiday.date),name=el('div',s.holiday.name,'title');name.style.fontWeight='500';
    body.append(name,el('span',`${md(d)} (${WEEK[d.getDay()]})`,'mono muted'),el('span',s.holiday.days===0?'오늘':`${s.holiday.days}일 후`,'mono accent'));}
  else body.append(el('p',s.holidayDataMissing?'이후 공휴일 자료 없음':'1년 안 공휴일 없음','muted'));
}

function deg(n){return n==null?'–':`${Math.round(n)}°`;}
const SKY_ICON={'맑음':'sun','구름 많음':'cloud-sun','흐림':'cloud'};
function rainIcon(kind){return kind&&kind.includes('눈')&&!kind.includes('소나기')&&kind!=='비'?'cloud-snow':'cloud-rain';}
function renderWeather(now){
  const w=model.weather,body=$('weather-body');body.replaceChildren();
  let sky='cloud-sun';
  // The whole body is the tile's button (opens the 날씨 window), so it holds spans only.
  if(w.state==='setup'){
    const side=el('span',null,'stack');side.append(el('span','날씨 설정 필요','setup'),el('span','눌러서 지역·API 키 확인','muted'));body.append(side);
  }else if(w.state==='unavailable'){
    const side=el('span',null,'stack');side.append(el('span','날씨 자료 없음','title'),el('span','눌러서 날씨 창','muted'));body.append(side);body.title=w.message||'';
  }else if(w.state==='stale'){
    const side=el('span',null,'stack');side.append(el('span','예보가 오래됨','title'),el('span','새로고침으로 최신 예보','muted'));body.append(side);
  }else{
    sky=w.rainNow?rainIcon(w.rainKind):SKY_ICON[w.sky]||'cloud';
    const glyph=el('span',null,'sky');glyph.append(icon(sky,32));glyph.title=w.sky||'';
    const temps=el('span',null,'stack');temps.append(el('span',deg(w.now),'mono big'),el('span',`${deg(w.minimum)} / ${deg(w.maximum)}`,'mono muted'));
    const side=el('span',null,'weather-side');
    if(!w.rainData)side.append(el('span','강수 자료 없음','mono muted'));
    else if(!w.rainAt)side.append(el('span','오늘 비 소식 없음','mono muted'));
    else{const at=new Date(w.rainAt),line=el('span',null,'rain');line.append(icon(rainIcon(w.rainKind),14),el('span',w.rainNow?`지금 ${w.rainKind}`:`${hm(at)}부터 ${w.rainKind}`,'mono'));
      side.append(line);if(w.rainPop!=null)side.append(el('span',`강수 ${w.rainPop}%`,'mono muted'));}
    body.append(glyph,temps,side);body.title='';
  }
  setIcon($('weather-icon'),sky,14);
  const source=[];
  if(w.issuedAt&&w.state!=='setup')source.push(`기상청 · ${hm(new Date(w.issuedAt))} 발표`);
  if(w.busy)source.push('조회 중');
  $('weather-source').textContent=source.join(' · ');$('weather-source').title=w.region?`${w.region} 대표 지점`:'';
}

function pct(n){return n==null?'–':`${Math.round(n)}%`;}
function systemDisk(p){return p.disks.find(d=>d.name.toUpperCase()==='C:')||p.disks[0];}
function bar(id,value,high){const b=$(id);b.style.width=`${Math.max(0,Math.min(100,value??0))}%`;b.parentElement.classList.toggle('high',!!high);}
function gb(mb){return mb>=1024?`${(mb/1024).toFixed(1)}GB`:`${mb}MB`;}
// Windows services are listed but never named as the likely cause.
function suspects(p){return p.apps.filter(a=>!a.system).slice(0,2);}
function highText(p){
  const why=p.highReason==='cpu'?'CPU 10초 넘게 80% 이상':'메모리 90% 넘게 사용',who=suspects(p).map(a=>a.name).join(', ');
  return who?`${why} · 원인 후보 ${who}`:why;
}
function setState(host,tag,text,kind){host.dataset.kind=kind;host.querySelector('.ui-status-tag').textContent=tag;host.querySelector('.ui-status-text').textContent=text;}
function renderPcTile(){
  if(!pc)return;const disk=systemDisk(pc);
  $('pc-cpu').textContent=pct(pc.cpu);bar('pc-cpu-bar',pc.cpu,pc.high&&pc.highReason==='cpu');
  $('pc-mem').textContent=pct(pc.memory);bar('pc-mem-bar',pc.memory,(pc.memory??0)>=90);
  $('pc-disk-k').textContent=disk?disk.name:'디스크';$('pc-disk').textContent=disk?`${disk.freeGb}GB 남음`:'–';bar('pc-disk-bar',disk?.usedPercent,false);
  $('pc-bat-wrap').hidden=!pc.batteryPresent;$('pc-bat').textContent=pct(pc.battery);bar('pc-bat-bar',pc.battery,false);
  setIcon($('pc-bat-icon'),pc.charging?'battery-charging':'battery',14);
  if(pc.high)setState($('pc-state'),'주의',highText(pc),'warning');else setState($('pc-state'),'알림','여유 · 누르면 자세히','info');
}
function appRows(host,apps,value){
  host.replaceChildren();
  for(const a of apps.slice(0,3)){const li=el('li');li.append(el('span',a.name,'title'),el('span',value(a),'mono muted'));li.title=a.name;host.append(li);}
  if(!apps.length)host.append(el('li','앱 목록 확인 중','muted'));
}
function renderPcView(){
  if(!pc||!pcOpen)return;
  // The duck reacts only here, in the detail view; the words carry the meaning, the motion is extra (7-7b).
  $('pc-duck').classList.toggle('busy',pc.high);
  if(pc.high)setState($('pc-warning'),'주의',highText(pc),'warning');else setState($('pc-warning'),'알림','여유','info');
  $('pcv-cpu').textContent=pct(pc.cpu);bar('pcv-cpu-bar',pc.cpu,(pc.cpu??0)>=80);
  $('pcv-mem').textContent=pc.memoryTotalGb?`${pc.memoryUsedGb} / ${pc.memoryTotalGb}GB`:pct(pc.memory);bar('pcv-mem-bar',pc.memory,(pc.memory??0)>=90);
  $('pcv-bat-wrap').hidden=!pc.batteryPresent;$('pcv-bat-k').textContent=pc.charging?'배터리 · 충전 중':pc.onAc?'배터리 · 전원 연결':'배터리';
  $('pcv-bat').textContent=pct(pc.battery);bar('pcv-bat-bar',pc.battery,false);
  const disks=$('pcv-disks');disks.replaceChildren();disks.className='meters';
  for(const d of pc.disks){const m=el('div',null,'meter'),head=el('div',null,'meter-head'),track=el('span',null,'meter-bar thick'),fill=el('span');
    head.append(el('span',`${d.name} 디스크`),el('span',null,'spacer'),el('span',`${d.freeGb}GB 남음 / ${d.totalGb}GB`,'mono'));
    fill.style.width=`${d.usedPercent}%`;track.append(fill);m.append(head,track);disks.append(m);}
  if(!pc.disks.length)disks.append(el('p','디스크 정보 확인 중','muted'));
  appRows($('pcv-mem-apps'),[...pc.apps].sort((a,b)=>b.memoryMb-a.memoryMb),a=>gb(a.memoryMb));
  appRows($('pcv-cpu-apps'),pc.apps.filter(a=>a.cpuPercent!=null).sort((a,b)=>b.cpuPercent-a.cpuPercent),a=>`${Math.round(a.cpuPercent)}%`);
}
function showBoard(visible){$('board').hidden=!visible;document.querySelector('.board-head').hidden=!visible;if(model)render();}
function setPcOpen(open){
  pcOpen=open;$('pc-view').hidden=!open;showBoard(!open);send('pc-detail',{open});
  if(open){renderPcView();$('pc-back').focus();}else $('pc-open').focus();
}

const KIND={todo:['할 일',''],deadline:['마감','due'],event:['일정','event']};
function candidateWhen(c,now){if(!c.date)return '날짜 없음';const d=dateOnly(c.date);return `${dayLabel(d,now)}${c.time?` ${c.time}`:''}`;}
function ago(d,now){
  const min=Math.max(0,Math.round((now-d)/60000));
  if(min<1)return '방금';if(min<60)return `${min}분 전`;if(min<1440)return `${Math.floor(min/60)}시간 전`;return `${Math.floor(min/1440)}일 전`;
}
function renderPending(now){
  const list=$('pending-list');list.replaceChildren();
  const groups=new Map();for(const c of model.pending||[]){if(!groups.has(c.batch))groups.set(c.batch,[]);groups.get(c.batch).push(c);}
  for(const [batch,items] of groups){
    const group=el('div',null,'pending-group'),head=el('div',null,'tag-line');
    head.append(el('span',`${items.length}개`,'mono accent'),el('span',`${items[0].source}${items[0].page?` · ${items[0].page}쪽`:''}`,'muted title'));
    const rows=el('ul',null,'rows pending-rows');
    for(const c of items.slice(0,3)){const [word,kind]=KIND[c.kind]||['항목',''];const r=el('li');
      r.append(el('span',word,'tag'+(kind?' '+kind:'')),el('span',c.title,'title'),el('span',candidateWhen(c,now),'mono muted'));r.title=c.title;rows.append(r);}
    if(items.length>3)rows.append(el('li',`외 ${items.length-3}개`,'mono muted'));
    const actions=el('div',null,'pending-actions'),confirm=el('button',null,'ui-btn ui-btn--primary small'),ignore=el('button','무시','ui-btn ui-btn--quiet small');
    confirm.append(icon('check'),document.createTextNode('확인하고 등록'));
    ignore.type=confirm.type='button';
    ignore.setAttribute('aria-label',`${items[0].source}에서 찾은 항목 무시`);confirm.setAttribute('aria-label',`${items[0].source}에서 찾은 항목 확인하고 등록`);
    ignore.onclick=()=>{ignore.disabled=confirm.disabled=true;send('pending-ignore',{batch});};
    confirm.onclick=()=>{ignore.disabled=confirm.disabled=true;send('pending-confirm',{batch});};
    const newest=items.map(c=>new Date(c.addedAt)).filter(d=>!isNaN(d)).sort((a,b)=>b-a)[0];
    actions.append(confirm,ignore,el('span',null,'spacer'));if(newest)actions.append(el('span',`${ago(newest,now)} 수집`,'mono muted'));
    group.append(head,rows,actions);list.append(group);
  }
}
// Only what NewsService already saved; opening the newspaper window is what fetches.
function renderNews(now){
  const n=model.news,body=$('news-body'),note=$('news-note');body.replaceChildren();note.textContent='';body.title='';
  if(!n)return;
  if(n.state==='articles'){
    const rows=el('span',null,'stack');
    for(const a of n.articles){const row=el('span',null,'tag-line');
      row.append(el('span',a.title,'title'),el('span',null,'spacer'),el('span',[a.source,ago(new Date(a.publishedAt),now)].filter(Boolean).join(' · '),'mono muted'));
      row.title=a.title;rows.append(row);}
    body.append(rows);
    const at=n.collectedAt?new Date(n.collectedAt):null;
    note.textContent=[at?`${ago(at,now)} 수집`:null,n.stale?'신문을 열면 새 기사 불러옴':null].filter(Boolean).join(' · ');
  }else if(n.state==='no-key'){
    body.append(el('span','뉴스 키 필요','setup'),el('span','데일리 신문 설정에서 GNews 키 등록 방법 확인','muted'));
  }else if(n.state==='empty'){
    body.append(el('span','저장된 기사 없음','title'),el('span','신문을 열면 기사 불러옴','muted'));body.title=n.message||'';
  }else body.append(el('span','뉴스 불러오기 불가','title'));
}
function clock(sec){const h=Math.floor(sec/3600),m=Math.floor(sec/60)%60,x=sec%60;return h?`${h}:${p2(m)}:${p2(x)}`:`${p2(m)}:${p2(x)}`;}
const PHASE={focus:'집중',break:'휴식',longbreak:'긴 휴식'};
// The app sends the remaining seconds whenever they change; the tile exists only while a timer runs.
function renderTimer(){
  const tile=document.querySelector('.tile[data-tile="timer"]');
  tile.hidden=!timer||!model||model.hidden.includes('timer');updateAllHidden();if(!timer)return;
  $('timer-left').textContent=clock(timer.seconds);
  const parts=timer.kind==='pomodoro'?[`${PHASE[timer.phase]||'집중'} ${timer.round}/${timer.rounds}`]:['타이머'];
  if(timer.paused)parts.push('일시정지');
  $('timer-detail').textContent=parts.join(' · ');
  $('timer-bar').style.width=timer.total>0?`${Math.max(0,Math.min(100,100*(1-timer.seconds/timer.total)))}%`:'0%';
}
// Counts what is actually on screen, so tiles that wait for content (timer, waiting list) are included correctly.
function updateAllHidden(){$('all-hidden').hidden=pcOpen||editOpen||[...document.querySelectorAll('.tile')].some(t=>!t.hidden);}
function renderShortcuts(){
  const list=$('shortcut-list');list.replaceChildren();
  for(const sc of model.shortcuts){
    const li=el('li'),open=el('button',null,'open'),remove=el('button',null,'remove');
    open.append(icon('link-2',14),el('span',sc.name,'title'));
    open.type='button';open.title=sc.url;open.setAttribute('aria-label',`${sc.name} 열기`);open.onclick=()=>send('open-shortcut',{id:sc.id});
    remove.append(icon('x',12));remove.type='button';remove.title='삭제';remove.setAttribute('aria-label',`${sc.name} 바로가기 삭제`);remove.onclick=()=>send('remove-shortcut',{id:sc.id});
    li.append(open,remove);list.append(li);
  }
  if(!formOpen&&model.shortcuts.length<model.maxShortcuts){
    const li=el('li',null,'add'),add=el('button');add.type='button';add.append(icon('plus',14));add.title='바로가기 추가';add.setAttribute('aria-label','바로가기 추가');
    add.onclick=()=>{formOpen=true;$('shortcut-form').hidden=false;renderShortcuts();$('shortcut-url').focus();};
    li.append(add);list.append(li);
  }
  $('shortcut-empty').hidden=model.shortcuts.length>0||formOpen;
}

function render(){
  if(!model)return;
  const now=new Date(),s=model.snapshot;renderedDay=now.toDateString();
  $('today').textContent=`${now.getMonth()+1}월 ${now.getDate()}일 ${WEEK[now.getDay()]}`;
  $('updated').textContent=`${hm(new Date(model.updated))} 갱신`;
  const notes=[model.settingsError,s.error].filter(Boolean);$('notice').hidden=!notes.length;$('notice-text').textContent=notes.join(' · ');
  const hidden=new Set(model.hidden);
  applyOrder();
  // The waiting list only appears while something is waiting.
  for(const tile of document.querySelectorAll('.tile'))tile.hidden=hidden.has(tile.dataset.tile)||(tile.dataset.tile==='pending'&&!(model.pending||[]).length);
  if(editOpen)renderEdit();
  renderTodos(s,now);renderWeather(now);renderEvents(s,now);renderHoliday(s,now);renderPending(now);renderNews(now);renderShortcuts();renderTimer();
}

// DOM order is the visual and keyboard order; nodes move only when the saved order changes.
function applyOrder(){
  const key=model.order.join(',');if(key===renderedOrder)return;renderedOrder=key;
  const board=$('board');
  for(const id of model.order){const tile=board.querySelector(`.tile[data-tile="${id}"]`);if(tile)board.append(tile);}
}
const EDIT_NOTE={'timer':'포모도로·타이머가 돌 때만','pending':'확인할 항목이 있을 때만','news':'저장된 기사만'};
function saveLayout(order,hidden){model.order=order;model.hidden=hidden;render();send('layout',{order,hidden});}
function renderEdit(){
  const list=$('edit-list'),active=list.contains(document.activeElement)?document.activeElement:null;
  const focusId=active?.dataset.id,focusKind=active?.dataset.dir??'box';list.replaceChildren();
  const hidden=new Set(model.hidden),order=model.order;
  order.forEach((id,i)=>{
    const li=el('li'),label=el('label'),box=document.createElement('input'),text=el('span',null,'edit-text');
    box.type='checkbox';box.className='ui-toggle';box.checked=!hidden.has(id);box.dataset.id=id;
    box.onchange=()=>{const next=new Set(model.hidden);box.checked?next.delete(id):next.add(id);saveLayout(model.order,[...next]);};
    text.append(el('span',TILE_NAMES[id]||id,'title'));if(EDIT_NOTE[id])text.append(el('span',EDIT_NOTE[id],'muted'));
    label.append(box,text);
    const moves=el('div',null,'edit-moves');
    // Settings stay reachable while the tile is off.
    if(TILE_SETTINGS[id]){const b=el('button','설정','ui-btn ui-btn--quiet small');b.type='button';b.dataset.id=id;b.dataset.dir='settings';
      b.setAttribute('aria-label',TILE_SETTINGS[id][0]);b.onclick=()=>send(TILE_SETTINGS[id][1]);moves.append(b);}
    for(const [dir,name,word] of [[-1,'chevron-up','위로'],[1,'chevron-down','아래로']]){
      const b=el('button',null,'ui-btn ui-btn--icon');b.type='button';b.dataset.id=id;b.dataset.dir=dir;b.append(icon(name));
      b.setAttribute('aria-label',`${TILE_NAMES[id]||id} ${word}`);b.title=word;b.disabled=i+dir<0||i+dir>=order.length;
      b.onclick=()=>{const next=[...model.order],j=i+dir;[next[i],next[j]]=[next[j],next[i]];saveLayout(next,model.hidden);};
      moves.append(b);
    }
    li.append(label,moves);list.append(li);
  });
  // Rebuilding must not drop the keyboard: refocus the same control of the same tile; an arrow that just
  // became disabled (top or bottom reached) hands focus to the other arrow.
  if(focusId){const same=[...list.querySelectorAll(`[data-id="${focusId}"]`)];
    (same.find(c=>(c.dataset.dir??'box')===focusKind&&!c.disabled)||same.find(c=>c.dataset.dir&&c.dataset.dir!=='settings'&&!c.disabled))?.focus();}
}
function setEditOpen(open){
  editOpen=open;closeMenu();$('edit-view').hidden=!open;showBoard(!open);
  if(open){renderEdit();$('edit-back').focus();}else $('edit').focus();
}
function addMenuButtons(){
  for(const tile of document.querySelectorAll('.tile')){
    const b=el('button',null,'more');b.type='button';b.append(icon('ellipsis'));b.setAttribute('aria-haspopup','menu');b.setAttribute('aria-expanded','false');
    b.setAttribute('aria-label',`${TILE_NAMES[tile.dataset.tile]} 타일 메뉴`);b.title='타일 메뉴';
    b.onclick=e=>{e.stopPropagation();menuTile===tile.dataset.tile?closeMenu():openMenu(tile,b);};
    tile.querySelector('.tile-head').append(b);
  }
}
// Weather and news keep their settings in their own windows; the board only opens them.
const TILE_SETTINGS={'weather':['날씨 설정','open-weather'],'news':['뉴스 설정','open-news-settings']};
function openMenu(tile,button){
  closeMenu();menuTile=tile.dataset.tile;button.setAttribute('aria-expanded','true');
  const extra=TILE_SETTINGS[menuTile],settings=$('tile-settings');settings.hidden=!extra;if(extra)settings.textContent=extra[0];
  const menu=$('tile-menu'),shell=document.querySelector('.board-shell').getBoundingClientRect(),r=button.getBoundingClientRect();
  menu.hidden=false;menu.style.top=`${r.bottom-shell.top+4}px`;menu.style.left=`${Math.max(8,r.right-shell.left-menu.offsetWidth)}px`;
  (extra?settings:$('hide-tile')).focus();
}
function closeMenu(focusButton){
  if(!menuTile)return;const tile=document.querySelector(`.tile[data-tile="${menuTile}"] .more`);
  tile?.setAttribute('aria-expanded','false');$('tile-menu').hidden=true;menuTile=null;if(focusButton)tile?.focus();
}
function offerUndo(text,action,focus){
  undoAction=action;$('undo-text').textContent=text;$('undo').hidden=false;
  clearTimeout(undoTimer);undoTimer=setTimeout(()=>{$('undo').hidden=true;undoAction=null;},8000);
  if(focus)$('undo-button').focus();
}
function hideTile(){
  const tile=menuTile;closeMenu();if(!tile)return;
  send('hide',{tile});offerUndo(`'${TILE_NAMES[tile]}' 타일 숨김`,()=>send('show',{tile}),true);
}
function closeForm(){formOpen=false;$('shortcut-form').hidden=true;$('shortcut-error').textContent='';$('shortcut-form').reset();if(model)renderShortcuts();}

$('refresh').onclick=()=>send('refresh');
$('pc-open').onclick=()=>setPcOpen(true);
$('pc-back').onclick=()=>setPcOpen(false);
$('taskmgr').onclick=()=>send('open-taskmgr');
$('news-open').onclick=()=>send('open-news');
$('timer-open').onclick=()=>send('open-timer');
$('hide-tile').onclick=hideTile;
$('tile-settings').onclick=()=>{const extra=TILE_SETTINGS[menuTile];closeMenu();if(extra)send(extra[1]);};
$('weather-open').onclick=()=>send('open-weather');
$('undo-button').onclick=()=>{undoAction?.();clearTimeout(undoTimer);$('undo').hidden=true;undoAction=null;};
$('edit').onclick=()=>{if(model)setEditOpen(true);};
$('edit-back').onclick=()=>setEditOpen(false);
$('edit-reset').onclick=()=>{send('reset-layout');$('edit-reset').focus();};
$('shortcut-cancel').onclick=closeForm;
$('shortcut-form').onsubmit=e=>{e.preventDefault();$('shortcut-save').disabled=true;$('shortcut-error').textContent='';
  send('add-shortcut',{name:$('shortcut-name').value,url:$('shortcut-url').value});};
document.addEventListener('click',e=>{if(menuTile&&!$('tile-menu').contains(e.target))closeMenu();});
document.addEventListener('keydown',e=>{
  if(e.key!=='Escape')return;e.preventDefault();
  if(menuTile)closeMenu(true);else if(editOpen)setEditOpen(false);else if(pcOpen)setPcOpen(false);else if(formOpen)closeForm();else send('close');
});
let prepared=false;
window.addEventListener('error',e=>send('page-error',{message:`${e.message} @${e.lineno}`}));
window.chrome.webview.addEventListener('message',e=>{
  const data=e.data;
  // 'prepared' after the first full render lets the host snapshot and reveal the page.
  if(data.type==='model'){model=data;render();if(!prepared){prepared=true;send('prepared');}}
  if(data.type==='shortcut-result'){$('shortcut-save').disabled=false;if(data.ok)closeForm();else $('shortcut-error').textContent=data.message||'저장 실패';}
  if(data.type==='timer'){timer=data.timer;renderTimer();}
  if(data.type==='pc'){pc=data.sample;renderPcTile();renderPcView();}
  if(data.type==='todo-done'){const t=model?.snapshot.todos.find(x=>x.id===data.id);
    offerUndo(`'${t?t.title:'할 일'}' 완료`,()=>send('reopen-todo',{id:data.id}),false);}
  if(data.type==='notice'){$('notice').hidden=false;$('notice-text').textContent=data.message;}
});
// Relative times ("10분 후") are recomputed locally; a new day asks the app for fresh data.
setInterval(()=>{if(!model)return;if(new Date().toDateString()!==renderedDay)send('refresh');else render();},30000);
addMenuButtons();
// appearance.js is deferred: announce readiness only after it listens, or the theme reply is lost
// and appearance.css keeps the body hidden for good.
if(document.readyState==='loading')document.addEventListener('DOMContentLoaded',()=>send('ready'),{once:true});
else send('ready');
