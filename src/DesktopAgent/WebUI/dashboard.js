'use strict';
// All stored strings (titles, names, addresses) go through textContent only.
const $=id=>document.getElementById(id);
const send=(type,extra={})=>window.chrome.webview.postMessage({type,...extra});
const TILE_NAMES={'todos':'할 일','weather':'날씨','next-event':'다음 일정','holiday':'다음 공휴일','shortcuts':'바로가기'};
const WEEK=['일','월','화','수','목','금','토'];
let model=null,menuTile=null,undoTile=null,undoTimer=0,renderedDay='';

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

function renderTodos(s,now){
  const list=$('todo-list');list.replaceChildren();
  for(const t of s.todos){
    const li=el('li'),w=todoWhen(t,now);li.append(el('span',t.title,'title'));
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
  if(w.state==='setup'){
    const b=el('button','날씨 설정 필요','quiet');b.type='button';b.onclick=()=>send('open-weather');
    body.append(b,el('p','지역과 API 키를 확인하면 이곳에 오늘 날씨가 보입니다.','muted'));
  }else if(w.state==='unavailable'){
    body.append(el('p','날씨 자료 없음','lead'),el('p',w.message||'','muted'));
  }else if(w.state==='stale'){
    // An old forecast is not shown as today's weather; only when it was issued.
    body.append(el('p','예보가 오래되었습니다','lead'),el('p','새로고침하면 최신 예보를 가져옵니다.','muted'));
    source.push(issued(w));
  }else{
    const row=el('div',null,'weather-row');
    row.append(el('p',deg(w.now),'big'));
    const side=el('div');side.append(el('p',w.sky||'','lead'),el('p',`최저 ${deg(w.minimum)} · 최고 ${deg(w.maximum)}`,'muted'));
    row.append(side);body.append(row);
    let rain;
    if(!w.rainData)rain=el('p','오늘 남은 시간 강수 자료 없음','muted');
    else if(!w.rainAt)rain=el('p','오늘 비 소식 없음','rain');
    else{const at=new Date(w.rainAt),pop=w.rainPop==null?'':` · 강수확률 ${w.rainPop}%`;
      rain=el('p',(w.rainNow?`지금 ${w.rainKind}`:`${hm(at)}부터 ${w.rainKind}`)+pop,'rain alert');}
    body.append(rain);source.push(issued(w));
  }
  $('weather-source').textContent=source.join(' · ');
}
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
  for(const tile of document.querySelectorAll('.tile'))tile.hidden=hidden.has(tile.dataset.tile);
  $('all-hidden').hidden=hidden.size<Object.keys(TILE_NAMES).length;
  // Temporary way back until the edit screen (step 8) owns tile visibility.
  $('restore').hidden=hidden.size===0;$('restore').textContent=`숨긴 타일 ${hidden.size}개 다시 보기`;
  renderTodos(s,now);renderWeather(now);renderEvents(s,now);renderHoliday(s,now);renderShortcuts();
}

function addMenuButtons(){
  for(const tile of document.querySelectorAll('.tile')){
    const b=el('button','⋯','more');b.type='button';b.setAttribute('aria-haspopup','menu');b.setAttribute('aria-expanded','false');
    b.setAttribute('aria-label',`${TILE_NAMES[tile.dataset.tile]} 타일 메뉴`);
    b.onclick=e=>{e.stopPropagation();menuTile===tile.dataset.tile?closeMenu():openMenu(tile,b);};
    tile.querySelector('.tile-head').append(b);
  }
}
function openMenu(tile,button){
  closeMenu();menuTile=tile.dataset.tile;button.setAttribute('aria-expanded','true');
  const menu=$('tile-menu'),shell=document.querySelector('.board-shell').getBoundingClientRect(),r=button.getBoundingClientRect();
  menu.hidden=false;menu.style.top=`${r.bottom-shell.top+4}px`;menu.style.left=`${Math.max(8,r.right-shell.left-menu.offsetWidth)}px`;
  $('hide-tile').focus();
}
function closeMenu(focusButton){
  if(!menuTile)return;const tile=document.querySelector(`.tile[data-tile="${menuTile}"] .more`);
  tile?.setAttribute('aria-expanded','false');$('tile-menu').hidden=true;menuTile=null;if(focusButton)tile?.focus();
}
function hideTile(){
  const tile=menuTile;closeMenu();if(!tile)return;
  send('hide',{tile});undoTile=tile;$('undo-text').textContent=`'${TILE_NAMES[tile]}' 타일을 숨겼습니다.`;$('undo').hidden=false;
  clearTimeout(undoTimer);undoTimer=setTimeout(()=>{$('undo').hidden=true;undoTile=null;},8000);
  $('undo-button').focus();
}
function closeForm(){$('shortcut-form').hidden=true;$('shortcut-error').textContent='';$('shortcut-form').reset();if(model)renderShortcuts();}

$('refresh').onclick=()=>send('refresh');
$('hide-tile').onclick=hideTile;
$('undo-button').onclick=()=>{if(undoTile)send('show',{tile:undoTile});clearTimeout(undoTimer);$('undo').hidden=true;undoTile=null;};
$('restore').onclick=()=>{for(const tile of model?.hidden||[])send('show',{tile});};
$('shortcut-add').onclick=()=>{$('shortcut-form').hidden=false;$('shortcut-add').hidden=true;$('shortcut-url').focus();};
$('shortcut-cancel').onclick=closeForm;
$('shortcut-form').onsubmit=e=>{e.preventDefault();$('shortcut-save').disabled=true;$('shortcut-error').textContent='';
  send('add-shortcut',{name:$('shortcut-name').value,url:$('shortcut-url').value});};
document.addEventListener('click',e=>{if(menuTile&&!$('tile-menu').contains(e.target))closeMenu();});
document.addEventListener('keydown',e=>{
  if(e.key!=='Escape')return;e.preventDefault();
  if(menuTile)closeMenu(true);else if(!$('shortcut-form').hidden)closeForm();else send('close');
});
let prepared=false;
window.addEventListener('error',e=>send('page-error',{message:`${e.message} @${e.lineno}`}));
window.chrome.webview.addEventListener('message',e=>{
  const data=e.data;
  // 'prepared' after the first full render lets the host snapshot and reveal the page (same handshake as storage.js).
  if(data.type==='model'){model=data;render();if(!prepared){prepared=true;send('prepared');}}
  if(data.type==='shortcut-result'){$('shortcut-save').disabled=false;if(data.ok)closeForm();else $('shortcut-error').textContent=data.message||'저장하지 못했습니다.';}
  if(data.type==='notice'){$('notice').hidden=false;$('notice').textContent=data.message;}
});
// Relative times ("10분 후") are recomputed locally; a new day asks the app for fresh data.
setInterval(()=>{if(!model)return;if(new Date().toDateString()!==renderedDay)send('refresh');else render();},30000);
addMenuButtons();
// appearance.js is deferred: announce readiness only after it listens, or the theme reply is lost
// and appearance.css keeps the body hidden for good.
if(document.readyState==='loading')document.addEventListener('DOMContentLoaded',()=>send('ready'),{once:true});
else send('ready');
