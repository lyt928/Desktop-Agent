'use strict';
// All stored strings (titles, names, addresses) go through textContent only.
const $=id=>document.getElementById(id);
const send=(type,extra={})=>window.chrome.webview.postMessage({type,...extra});
const TILE_NAMES={'todos':'지금 가장 중요한 것','weather':'날씨','pc':'PC 상태','pending':'확인 대기','next-event':'다음 일정','timer':'타이머','holiday':'다음 공휴일','news':'뉴스','shortcuts':'바로가기'};
const WEEK=['일','월','화','수','목','금','토'];
let timer=null,pc=null,pcHistory=[],pcOpen=false,editOpen=false,renderedOrder='',model=null,menuTile=null,undoAction=null,undoTimer=0,renderedDay='';

function el(tag,value,className){const e=document.createElement(tag);if(value!=null)e.textContent=value;if(className)e.className=className;return e;}
function dateOnly(text){const [y,m,d]=text.split('-').map(Number);return new Date(y,m-1,d);}
function startOfDay(d){return new Date(d.getFullYear(),d.getMonth(),d.getDate());}
function dayDiff(a,b){return Math.round((startOfDay(a)-startOfDay(b))/86400000);}
function hm(d){return `${String(d.getHours()).padStart(2,'0')}:${String(d.getMinutes()).padStart(2,'0')}`;}
function dayLabel(d,now){const n=dayDiff(d,now);if(n===0)return '오늘';if(n===1)return '내일';if(n===2)return '모레';return `${d.getMonth()+1}월 ${d.getDate()}일 (${WEEK[d.getDay()]})`;}
function inText(ms){
  const min=Math.max(1,Math.round(ms/60000));
  if(min<60)return `${min}분 후`;
  if(min<24*60){const h=Math.floor(min/60),m=min%60;return m?`${h}시간 ${m}분 후`:`${h}시간 후`;}
  return `${Math.round(min/1440)}일 후`;
}

function eventWhen(e,now){
  if(e.date){const d=dateOnly(e.date);return {left:dayDiff(d,now)<=0?'오늘':inText(startOfDay(d)-now),at:`${dayLabel(d,now)} · 종일`,urgent:dayDiff(d,now)<=0};}
  const start=new Date(e.start),end=e.end?new Date(e.end):null;
  if(start<=now&&end&&end>now)return {left:'진행 중',at:`${hm(end)}까지`,urgent:true};
  return {left:inText(start-now),at:`${dayLabel(start,now)} ${hm(start)}`,urgent:start-now<=60*60000};
}
function todoWhen(t,now){
  if(t.dueAt){const d=new Date(t.dueAt);if(d<now)return {text:'기한 지남',urgent:true};
    return {text:dayDiff(d,now)===0?`오늘 ${hm(d)}까지`:`${dayLabel(d,now)} ${hm(d)}까지`,urgent:d-now<=3*3600000};}
  if(t.dueDate){const d=dateOnly(t.dueDate),n=dayDiff(d,now);if(n<0)return {text:'기한 지남',urgent:true};
    return {text:`${dayLabel(d,now)}까지`,urgent:n===0};}
  return {text:'',urgent:false};
}

// Reason text always accompanies the item, so meaning never rests on colour alone.
function focusReason(f,now){
  const at=f.at?new Date(f.at):null;
  switch(f.reason){
    case 'overdue':return '기한 지남';
    case 'due-today':return at?`오늘 ${hm(at)}까지`:'오늘 마감';
    case 'due-tomorrow':return at?`내일 ${hm(at)}까지`:'내일 마감';
    case 'event-soon':return at<=now?'곧 시작':`${inText(at-now)} 시작`;
    case 'rain':return `${hm(at)}부터${f.pop==null?'':` · 강수확률 ${f.pop}%`}`;
    case 'event-next':return f.date?`${dayLabel(dateOnly(f.date),now)} · 종일`:`${dayLabel(at,now)} ${hm(at)}`;
    default:return todoWhen({dueAt:f.at,dueDate:f.date},now).text||'할 일';
  }
}
function focusTitle(f){return f.reason==='rain'?`오늘 ${f.title} 소식`:f.title;}
function renderFocus(s,now){
  const main=$('focus-main'),next=$('focus-next');main.replaceChildren();next.replaceChildren();
  const [first,...rest]=s.focus||[];
  if(!first){main.append(el('p',s.error?'':'지금 챙길 일이 없습니다.','muted'));return;}
  const urgent=['overdue','due-today','event-soon','rain'].includes(first.reason);
  main.append(el('p',focusReason(first,now),'reason'+(urgent?' urgent':'')),el('p',focusTitle(first),'focus-title'));
  main.querySelector('.focus-title').title=focusTitle(first);
  for(const f of rest.slice(0,2)){const li=el('li');li.append(el('span',focusTitle(f),'title'),el('span',focusReason(f,now),'when'));li.title=focusTitle(f);next.append(li);}
}
function renderTodos(s,now){
  renderFocus(s,now);
  const list=$('todo-list');list.replaceChildren();
  for(const t of s.todos){
    const li=el('li','', 'todo'),label=el('label'),box=document.createElement('input'),w=todoWhen(t,now);
    box.type='checkbox';box.setAttribute('aria-label',`${t.title} 완료`);
    box.onchange=()=>{box.disabled=true;send('complete-todo',{id:t.id});};
    label.append(box,el('span',t.title,'title'));li.append(label);
    if(w.text)li.append(el('span',w.text,'when'+(w.urgent?' urgent':'')));
    li.title=t.title;list.append(li);
  }
  $('todo-empty').hidden=s.todos.length>0||!!s.error;
  const rest=s.todoCount-s.todos.length;$('todo-more').hidden=rest<=0;$('todo-more').textContent=`외 ${rest}개`;
}
function renderEvents(s,now){
  const main=$('event-main'),rest=$('event-rest');main.replaceChildren();rest.replaceChildren();
  const [first,...others]=s.events;
  if(!first){main.append(el('p',s.error?'':'2주 안에 일정이 없습니다.','muted'));return;}
  const w=eventWhen(first,now);
  main.append(el('p',w.left,'big'),el('p',first.title,'lead'),el('p',[w.at,first.location,first.pending?'확인 전':null].filter(Boolean).join(' · '),'muted'));
  main.querySelector('.lead').title=first.title;
  for(const e of others){const li=el('li'),ow=eventWhen(e,now);li.append(el('span',e.title,'title'),el('span',ow.at,'when'));li.title=e.title;rest.append(li);}
}
function renderHoliday(s,now){
  const body=$('holiday-body');body.replaceChildren();
  if(s.holiday){const d=dateOnly(s.holiday.date);
    body.append(el('p',s.holiday.days===0?'오늘':`D-${s.holiday.days}`,'big'),el('p',s.holiday.name,'lead'),el('p',`${d.getMonth()+1}월 ${d.getDate()}일 (${WEEK[d.getDay()]})`,'muted'));}
  else body.append(el('p',s.holidayDataMissing?'이후 공휴일 자료가 아직 없습니다.':'1년 안에 공휴일이 없습니다.','muted'));
}
function deg(n){return n==null?'–':`${Math.round(n)}℃`;}
function issued(w){const d=new Date(w.issuedAt);return `기상청 ${d.getMonth()+1}월 ${d.getDate()}일 ${hm(d)} 발표`;}
function renderWeather(now){
  const w=model.weather,body=$('weather-body');body.replaceChildren();
  const source=[w.region,w.busy?'불러오는 중…':null].filter(Boolean);
  // The whole body is the tile's button (opens the weather window), so it holds spans only.
  if(w.state==='setup'){
    body.append(el('span','날씨 설정 필요','lead setup'),el('span','눌러서 지역과 API 키를 확인하면 이곳에 오늘 날씨가 보입니다.','muted'));
  }else if(w.state==='unavailable'){
    body.append(el('span','날씨 자료 없음','lead'),el('span',w.message||'','muted'));
  }else if(w.state==='stale'){
    // An old forecast is not shown as today's weather; only when it was issued.
    body.append(el('span','예보가 오래되었습니다','lead'),el('span','새로고침하면 최신 예보를 가져옵니다.','muted'));
    source.push(issued(w));
  }else{
    const row=el('span',null,'weather-row');
    row.append(el('span',deg(w.now),'big'));
    const side=el('span',null,'weather-side');side.append(el('span',w.sky||'','lead'),el('span',`최저 ${deg(w.minimum)} · 최고 ${deg(w.maximum)}`,'muted'));
    row.append(side);body.append(row);
    let rain;
    if(!w.rainData)rain=el('span','오늘 남은 시간 강수 자료 없음','muted');
    else if(!w.rainAt)rain=el('span','오늘 비 소식 없음','rain');
    else{const at=new Date(w.rainAt),pop=w.rainPop==null?'':` · 강수확률 ${w.rainPop}%`;
      rain=el('span',(w.rainNow?`지금 ${w.rainKind}`:`${hm(at)}부터 ${w.rainKind}`)+pop,'rain alert');}
    body.append(rain);source.push(issued(w));
  }
  $('weather-source').textContent=source.join(' · ');
}
function pct(n){return n==null?'–':`${Math.round(n)}%`;}
function systemDisk(p){return p.disks.find(d=>d.name.toUpperCase()==='C:')||p.disks[0];}
function bar(id,value){const b=$(id);b.style.width=`${Math.max(0,Math.min(100,value??0))}%`;}
// Windows services are listed but never named as the likely cause.
function suspects(p){return p.apps.filter(a=>!a.system).slice(0,2);}
function culprits(p){return suspects(p).map(a=>a.name).join(', ');}
function highText(p){return p.highReason==='cpu'?'CPU 사용률이 10초 넘게 80% 이상입니다':'메모리를 90% 넘게 쓰고 있습니다';}
function renderPcTile(){
  if(!pc)return;const disk=systemDisk(pc);
  $('pc-cpu').textContent=pct(pc.cpu);$('pc-mem').textContent=pct(pc.memory);
  $('pc-disk-k').textContent=disk?`디스크 ${disk.name}`:'디스크';$('pc-disk').textContent=disk?`${disk.freeGb}GB 남음`:'–';
  $('pc-bat-wrap').hidden=!pc.batteryPresent;$('pc-bat').textContent=pct(pc.battery)+(pc.charging?' 충전 중':'');
  const alert=$('pc-alert');alert.hidden=!pc.high;
  if(pc.high)alert.textContent=`부하 높음 · ${highText(pc)}${suspects(pc).length?` · ${culprits(pc)}`:''}`;
}
function renderPcView(){
  if(!pc||!pcOpen)return;
  $('pcv-cpu').textContent=pct(pc.cpu);bar('pcv-cpu-bar',pc.cpu);
  $('pcv-mem').textContent=pct(pc.memory);bar('pcv-mem-bar',pc.memory);
  $('pcv-mem-gb').textContent=pc.memoryTotalGb?`${pc.memoryUsedGb}GB / ${pc.memoryTotalGb}GB 사용`:'';
  $('pcv-bat-wrap').hidden=!pc.batteryPresent;$('pcv-bat').textContent=pct(pc.battery)+(pc.charging?' · 충전 중':pc.onAc?' · 전원 연결':'');bar('pcv-bat-bar',pc.battery);
  $('pcv-line').setAttribute('points',pcHistory.map((v,i)=>`${i+60-pcHistory.length},${20-v/5}`).join(' '));
  const disks=$('pcv-disks');disks.replaceChildren();
  for(const d of pc.disks){const li=el('li');li.append(el('span',`${d.name} · ${d.usedPercent}% 사용`,'title'),el('span',`${d.freeGb}GB 남음 / ${d.totalGb}GB`,'when'));disks.append(li);}
  if(!pc.disks.length)disks.append(el('li','디스크 정보를 읽는 중…','muted'));
  const byCpu=pc.appsSort==='cpu';$('pcv-apps-title').textContent=byCpu?'CPU를 많이 쓰는 앱':'메모리를 많이 쓰는 앱';
  const apps=$('pcv-apps');apps.replaceChildren();
  const named=new Set(pc.high?suspects(pc):[]);
  pc.apps.forEach(a=>{const suspect=named.has(a);const li=el('li',null,suspect?'culprit':'');
    const value=[`${a.memoryMb>=1024?(a.memoryMb/1024).toFixed(1)+'GB':a.memoryMb+'MB'}`,a.cpuPercent==null?null:`CPU ${a.cpuPercent}%`].filter(Boolean).join(' · ');
    li.append(el('span',(suspect?'원인 후보 · ':'')+a.name,'title'),el('span',value,'when'));apps.append(li);});
  if(!pc.apps.length)apps.append(el('li','앱 목록을 읽는 중…','muted'));
  // The duck reacts only here, in the detail view; the words carry the meaning, the motion is extra.
  $('pc-duck').classList.toggle('busy',pc.high);
  $('pc-mood').textContent=pc.high?`${highText(pc)}.${suspects(pc).length?` 원인으로 보이는 앱: ${culprits(pc)}.`:''} 자세한 내용은 작업 관리자에서 확인하세요.`:'PC가 여유로워요.';
}
function showBoard(visible){$('board').hidden=!visible;document.querySelector('.board-head').hidden=!visible;if(model)render();}
function setPcOpen(open){
  pcOpen=open;$('pc-view').hidden=!open;showBoard(!open);send('pc-detail',{open});
  if(open){renderPcView();$('pc-back').focus();}else $('pc-open').focus();
}
const KIND={todo:'할 일',deadline:'마감',event:'일정'};
function candidateWhen(c,now){
  if(!c.date)return '날짜 없음';
  const d=dateOnly(c.date);return `${dayLabel(d,now)}${c.time?` ${c.time}`:''}`;
}
function renderPending(now){
  const list=$('pending-list');list.replaceChildren();
  const groups=new Map();for(const c of model.pending||[]){if(!groups.has(c.batch))groups.set(c.batch,[]);groups.get(c.batch).push(c);}
  for(const [batch,items] of groups){
    const li=el('li',null,'pending'),head=el('div',null,'pending-head');
    head.append(el('span',`${items[0].source}${items[0].page?` · ${items[0].page}쪽`:''}`,'title'),el('span',`${items.length}개`,'when'));
    const rows=el('ul',null,'rows compact');
    for(const c of items.slice(0,3)){const r=el('li');r.append(el('span',`${KIND[c.kind]||'항목'} · ${c.title}`,'title'),el('span',candidateWhen(c,now),'when'));r.title=c.title;rows.append(r);}
    if(items.length>3)rows.append(el('li',`외 ${items.length-3}개`,'muted'));
    const actions=el('div',null,'form-actions'),ignore=el('button','무시','quiet'),confirm=el('button','확인하고 등록','quiet');
    ignore.type=confirm.type='button';
    ignore.setAttribute('aria-label',`${items[0].source}에서 찾은 항목 무시`);confirm.setAttribute('aria-label',`${items[0].source}에서 찾은 항목 확인하고 등록`);
    ignore.onclick=()=>{ignore.disabled=confirm.disabled=true;send('pending-ignore',{batch});};
    confirm.onclick=()=>{ignore.disabled=confirm.disabled=true;send('pending-confirm',{batch});};
    actions.append(ignore,confirm);li.append(head,rows,actions);list.append(li);
  }
}
function ago(d,now){
  const min=Math.max(0,Math.round((now-d)/60000));
  if(min<1)return '방금';if(min<60)return `${min}분 전`;if(min<1440)return `${Math.floor(min/60)}시간 전`;return `${Math.floor(min/1440)}일 전`;
}
// Only what NewsService already saved; opening the newspaper window is what fetches.
function renderNews(now){
  const n=model.news,body=$('news-body'),note=$('news-note');body.replaceChildren();note.textContent='';
  if(!n)return;
  if(n.state==='articles'){
    for(const a of n.articles){const row=el('span',null,'news-row');
      row.append(el('span',a.title,'title'),el('span',[a.source,ago(new Date(a.publishedAt),now)].filter(Boolean).join(' · '),'when'));
      row.title=a.title;body.append(row);}
    const at=n.collectedAt?new Date(n.collectedAt):null;
    note.textContent=[at?`${ago(at,now)} 수집`:null,n.stale?'신문을 열면 새 기사를 불러와요':null].filter(Boolean).join(' · ');
  }else if(n.state==='no-key'){
    body.append(el('span','뉴스 키 필요','lead'),el('span','데일리 신문 창의 설정에서 GNews 키 등록 방법을 확인하세요.','muted'));
  }else if(n.state==='empty'){
    body.append(el('span','저장된 기사가 없습니다','lead'),el('span',n.message||'신문을 열면 기사를 불러와요.','muted'));
  }else body.append(el('span','뉴스를 불러올 수 없습니다','lead'));
}
function clock(sec){const h=Math.floor(sec/3600),m=Math.floor(sec/60)%60,x=sec%60,p=n=>String(n).padStart(2,'0');return h?`${h}:${p(m)}:${p(x)}`:`${p(m)}:${p(x)}`;}
const PHASE={focus:'집중',break:'휴식',longbreak:'긴 휴식'};
// The app sends the remaining seconds whenever they change; the tile exists only while a timer runs.
function renderTimer(){
  const tile=document.querySelector('.tile[data-tile="timer"]');
  tile.hidden=!timer||!model||model.hidden.includes('timer');updateAllHidden();if(!timer)return;
  $('timer-left').textContent=clock(timer.seconds);
  const parts=timer.kind==='pomodoro'?[`포모도로 ${timer.round}/${timer.rounds}회차`,PHASE[timer.phase]||'']:['타이머'];
  if(timer.paused)parts.push('일시정지');
  $('timer-detail').textContent=parts.filter(Boolean).join(' · ');
}
// Counts what is actually on screen, so tiles that wait for content (timer, waiting list) are included correctly.
function updateAllHidden(){$('all-hidden').hidden=pcOpen||editOpen||[...document.querySelectorAll('.tile')].some(t=>!t.hidden);}
function renderShortcuts(){
  const list=$('shortcut-list');list.replaceChildren();
  for(const sc of model.shortcuts){
    const li=el('li'),open=el('button',sc.name,'open'),remove=el('button','×','remove');
    open.type='button';open.title=sc.url;open.setAttribute('aria-label',`${sc.name} 열기`);open.onclick=()=>send('open-shortcut',{id:sc.id});
    remove.type='button';remove.title='삭제';remove.setAttribute('aria-label',`${sc.name} 바로가기 삭제`);remove.onclick=()=>send('remove-shortcut',{id:sc.id});
    li.append(open,remove);list.append(li);
  }
  $('shortcut-empty').hidden=model.shortcuts.length>0;
  $('shortcut-add').hidden=!$('shortcut-form').hidden||model.shortcuts.length>=model.maxShortcuts;
}

function render(){
  if(!model)return;
  const now=new Date(),s=model.snapshot;renderedDay=now.toDateString();
  $('today').textContent=`${now.getMonth()+1}월 ${now.getDate()}일 ${WEEK[now.getDay()]}요일`;
  $('updated').textContent=`${hm(new Date(model.updated))} 갱신`;
  const notes=[model.settingsError,s.error].filter(Boolean);$('notice').hidden=!notes.length;$('notice').textContent=notes.join(' ');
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
const EDIT_NOTE={'timer':'포모도로·타이머가 돌고 있을 때만 보여요','pending':'확인할 항목이 있을 때만 보여요','news':'저장된 기사만 보여요'};
function saveLayout(order,hidden){model.order=order;model.hidden=hidden;render();send('layout',{order,hidden});}
function renderEdit(){
  const list=$('edit-list'),active=list.contains(document.activeElement)?document.activeElement:null;
  const focusId=active?.dataset.id,focusKind=active?.dataset.dir??'box';list.replaceChildren();
  const hidden=new Set(model.hidden),order=model.order;
  order.forEach((id,i)=>{
    const li=el('li'),label=el('label'),box=document.createElement('input'),text=el('span',null,'edit-text');
    box.type='checkbox';box.checked=!hidden.has(id);box.dataset.id=id;
    box.onchange=()=>{const next=new Set(model.hidden);box.checked?next.delete(id):next.add(id);saveLayout(model.order,[...next]);};
    text.append(el('span',TILE_NAMES[id]||id,'title'));if(EDIT_NOTE[id])text.append(el('span',EDIT_NOTE[id],'muted'));
    label.append(box,text);
    const moves=el('div',null,'edit-moves');
    for(const [dir,mark,word] of [[-1,'↑','위로'],[1,'↓','아래로']]){
      const b=el('button',mark,'move');b.type='button';b.dataset.id=id;b.dataset.dir=dir;
      b.setAttribute('aria-label',`${TILE_NAMES[id]||id} ${word}`);b.disabled=i+dir<0||i+dir>=order.length;
      b.onclick=()=>{const next=[...model.order],j=i+dir;[next[i],next[j]]=[next[j],next[i]];saveLayout(next,model.hidden);};
      moves.append(b);
    }
    // Settings stay reachable while the tile is off.
    if(TILE_SETTINGS[id]){const b=el('button','설정','quiet');b.type='button';b.dataset.id=id;b.dataset.dir='settings';
      b.setAttribute('aria-label',TILE_SETTINGS[id][0]);b.onclick=()=>send(TILE_SETTINGS[id][1]);moves.prepend(b);}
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
    const b=el('button','⋯','more');b.type='button';b.setAttribute('aria-haspopup','menu');b.setAttribute('aria-expanded','false');
    b.setAttribute('aria-label',`${TILE_NAMES[tile.dataset.tile]} 타일 메뉴`);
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
  send('hide',{tile});offerUndo(`'${TILE_NAMES[tile]}' 타일을 숨겼습니다.`,()=>send('show',{tile}),true);
}
function closeForm(){$('shortcut-form').hidden=true;$('shortcut-error').textContent='';$('shortcut-form').reset();if(model)renderShortcuts();}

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
$('shortcut-add').onclick=()=>{$('shortcut-form').hidden=false;$('shortcut-add').hidden=true;$('shortcut-url').focus();};
$('shortcut-cancel').onclick=closeForm;
$('shortcut-form').onsubmit=e=>{e.preventDefault();$('shortcut-save').disabled=true;$('shortcut-error').textContent='';
  send('add-shortcut',{name:$('shortcut-name').value,url:$('shortcut-url').value});};
document.addEventListener('click',e=>{if(menuTile&&!$('tile-menu').contains(e.target))closeMenu();});
document.addEventListener('keydown',e=>{
  if(e.key!=='Escape')return;e.preventDefault();
  if(menuTile)closeMenu(true);else if(editOpen)setEditOpen(false);else if(pcOpen)setPcOpen(false);else if(!$('shortcut-form').hidden)closeForm();else send('close');
});
let prepared=false;
window.addEventListener('error',e=>send('page-error',{message:`${e.message} @${e.lineno}`}));
window.chrome.webview.addEventListener('message',e=>{
  const data=e.data;
  // 'prepared' after the first full render lets the host snapshot and reveal the page (same handshake as storage.js).
  if(data.type==='model'){model=data;render();if(!prepared){prepared=true;send('prepared');}}
  if(data.type==='shortcut-result'){$('shortcut-save').disabled=false;if(data.ok)closeForm();else $('shortcut-error').textContent=data.message||'저장하지 못했습니다.';}
  if(data.type==='timer'){timer=data.timer;renderTimer();}
  if(data.type==='pc'){pc=data.sample;if(pc.cpu!=null){pcHistory.push(pc.cpu);if(pcHistory.length>60)pcHistory.shift();}renderPcTile();renderPcView();}
  if(data.type==='todo-done'){const t=model?.snapshot.todos.find(x=>x.id===data.id);
    offerUndo(`'${t?t.title:'할 일'}' 완료했습니다.`,()=>send('reopen-todo',{id:data.id}),false);}
  if(data.type==='notice'){$('notice').hidden=false;$('notice').textContent=data.message;}
});
// Relative times ("10분 후") are recomputed locally; a new day asks the app for fresh data.
setInterval(()=>{if(!model)return;if(new Date().toDateString()!==renderedDay)send('refresh');else render();},30000);
addMenuButtons();
// appearance.js is deferred: announce readiness only after it listens, or the theme reply is lost
// and appearance.css keeps the body hidden for good.
if(document.readyState==='loading')document.addEventListener('DOMContentLoaded',()=>send('ready'),{once:true});
else send('ready');
