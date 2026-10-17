'use strict';
(() => {
  const $ = selector => document.querySelector(selector);
  const $$ = selector => [...document.querySelectorAll(selector)];
  const icon = name => `<svg aria-hidden="true"><use href="#i-${name}"/></svg>`;
  const escape = text => String(text).replace(/[&<>"']/g, c => ({'&':'&amp;','<':'&lt;','>':'&gt;','"':'&quot;',"'":'&#39;'}[c]));
  const today = new Intl.DateTimeFormat('en-CA',{timeZone:'Asia/Seoul',year:'numeric',month:'2-digit',day:'2-digit'}).format(new Date());
  const seed = () => [
    {id:'a',name:'발표 자료 마지막으로 확인하기',done:false,date:today,time:'16:00',notify:true,lead:10,place:'목록'},
    {id:'b',name:'읽어둔 문서 정리하기',done:false,date:'',time:'09:00',notify:false,lead:0,place:'목록'},
    {id:'c',name:'금요일 회의 메모 남기기',done:false,date:'',time:'09:00',notify:false,lead:0,place:'목록'},
    {id:'d',name:'프로젝트 참고 파일 살펴보기',done:true,date:'',time:'09:00',notify:false,lead:0,place:'목록'}
  ];
  let tasks=seed(),view='목록',screen='todo',busy=false,retry=null,menuOpener=null,dueItem=null,dueOpener=null,exitOpener=null;
  const panelEpoch=new Map();
  const genieMotions=new Map();
  let currentThemeId=UI06Themes.defaultId;
  const media=matchMedia('(prefers-reduced-motion: reduce)');
  const reduced=()=>media.matches||$('#reduce').checked;
  const animate=(element,frames,options={})=>{
    if(reduced()||!element||!element.getClientRects().length)return Promise.resolve();
    return element.animate(frames,{duration:470,easing:'cubic-bezier(.16,1,.3,1)',...options}).finished.catch(()=>{});
  };
  function finishGenies(){[...genieMotions.values()].forEach(motion=>motion.finish());}
  function applyTheme(id){
    const theme=UI06Themes.palettes.find(palette=>palette.id===id);if(!theme)return;
    finishGenies();currentThemeId=id;
    Object.entries(UI06Themes.tokens(theme)).forEach(([name,value])=>document.documentElement.style.setProperty(name,value));
    document.documentElement.dataset.theme=id;
    $$('#theme-options input').forEach(input=>input.checked=input.value===id);
    $('#theme-status').textContent=`${theme.name} · 시안에만 적용`;
  }
  function renderThemePicker(){
    $('#theme-options').innerHTML=UI06Themes.palettes.map(theme=>`<label class="theme-choice"><input class="visually-hidden" type="radio" name="theme" value="${theme.id}"><span class="theme-option"><span class="theme-name">${theme.name}</span><span class="theme-mark" aria-hidden="true">${icon('check')}</span><span class="theme-swatches" aria-hidden="true">${theme.colors.map(([name,color])=>`<span style="background:${color}" title="${name} ${color}"></span>`).join('')}</span></span></label>`).join('');
    $('#theme-options').addEventListener('change',event=>{if(event.target.matches('input[name=theme]'))applyTheme(event.target.value);});
    applyTheme(currentThemeId);
  }
  function stopMotion(){if(!reduced())return;finishGenies();document.getAnimations().forEach(animation=>{try{animation.finish();}catch{animation.cancel();}});}
  $('#reduce').addEventListener('change',()=>{document.documentElement.dataset.reduce=String($('#reduce').checked);stopMotion();});media.addEventListener('change',stopMotion);
  window.addEventListener('resize',finishGenies);window.addEventListener('scroll',finishGenies,{passive:true});
  document.addEventListener('visibilitychange',()=>{if(document.hidden)finishGenies();});

  function status(text,error=false){const target=$('#todo-status');target.classList.toggle('is-error',error);target.classList.toggle('is-busy',busy);target.replaceChildren();const dot=document.createElement('span');dot.className='status-dot';target.append(dot,document.createTextNode(text));if(error&&retry){const button=document.createElement('button');button.className='inline-retry';button.textContent='다시 시도';button.addEventListener('click',()=>{if(!busy)retry();});target.append(button);}}
  function lock(value){busy=value;$$('#task-list button,#add-form button,#add-form input,[data-view],#apply-due,#clear-due,#due-date,#due-time,#notify,#lead,#reset').forEach(el=>el.disabled=value);if(!value){$$('.task-check').forEach(button=>button.disabled=view!=='목록');$('#lead').disabled=!$('#notify').checked;}$('#todo-status').classList.toggle('is-busy',value);}
  async function commit(change,after,success='시안에 반영했어요.'){
    if(busy)return false;const focus=document.activeElement,focusTask=focus?.closest('[data-task]')?.dataset.task,focusAction=focus?.dataset.action;const shouldFail=$('#fail-next').checked;$('#fail-next').checked=false;lock(true);status('변경을 반영하고 있어요…');
    await new Promise(resolve=>setTimeout(resolve,440));
    if(shouldFail){lock(false);retry=()=>commit(change,after,success);status('반영하지 못했어요. 기존 내용은 유지했어요.',true);if($('#due-dialog').open)$('#due-status').textContent='반영하지 못했어요. 다시 적용하거나 취소해주세요.';if(focus?.isConnected)focus.focus({preventScroll:true});return false;}
    change();retry=null;lock(false);renderTasks();status(success);after?.();if(focusTask&&focusAction&&!$('#due-dialog').open)$(`[data-task="${focusTask}"] [data-action="${focusAction}"]`)?.focus({preventScroll:true});return true;
  }
  function metadata(task){if(!task.date)return '기한 없음';const date=task.date===today?'오늘':`${Number(task.date.slice(5,7))}월 ${Number(task.date.slice(8,10))}일`;return `${date} · ${task.time}${task.notify?' · 알림':''}`;}
  function renderTasks(){
    const list=$('#task-list');const focusId=document.activeElement?.closest('[data-task]')?.dataset.task;const focusAction=document.activeElement?.dataset.action;
    const visible=tasks.filter(task=>task.place===view);const active=visible.filter(task=>!task.done).length;
    $('#list-summary').innerHTML=view==='목록'?`남은 할 일 <strong>${active}개</strong><span> · 완료 ${visible.length-active}개</span>`:`${view}에 <strong>${visible.length}개</strong>`;
    list.innerHTML=visible.map(task=>`<li class="task-row ${task.done?'is-done':''}" data-task="${task.id}"><button class="task-check" role="checkbox" aria-checked="${task.done}" aria-label="${escape(task.name)} ${task.done?'완료 해제':'완료로 표시'}" data-action="complete" ${view!=='목록'?'disabled':''}>${icon('check')}</button><div class="task-copy"><p class="task-name">${escape(task.name)}</p><p class="task-meta ${task.date===today&&!task.done?'is-today':''}">${task.date?icon('calendar'):''}<span>${escape(metadata(task))}</span></p></div><button class="icon-button task-more" aria-label="${escape(task.name)} 작업 메뉴" data-action="menu" aria-expanded="false">${icon('more')}</button></li>`).join('');
    $('#empty').hidden=visible.length>0;$('#empty h3').textContent=view==='목록'?'아직 할 일이 없어요':`${view}이 비어 있어요`;$('#empty p').textContent=view==='목록'?'아래에서 작은 할 일 하나를 적어보세요.':'목록에서 옮긴 항목이 여기에 나타나요.';
    $('#add-form').hidden=view!=='목록';$$('[data-view]').forEach(button=>button.setAttribute('aria-pressed',String(button.dataset.view===view)));
    if(focusId&&focusAction)list.querySelector(`[data-task="${focusId}"] [data-action="${focusAction}"]`)?.focus({preventScroll:true});
  }
  function closeMenu(restore=true){const old=$('.task-menu');if(!old)return;old.remove();if(menuOpener?.isConnected){menuOpener.setAttribute('aria-expanded','false');if(restore)menuOpener.focus({preventScroll:true});}menuOpener=null;}
  function openMenu(button,task){const wasOpen=button===menuOpener;closeMenu(false);if(wasOpen)return;menuOpener=button;button.setAttribute('aria-expanded','true');const menu=document.createElement('div');menu.className='task-menu';menu.setAttribute('role','menu');menu.setAttribute('aria-label',`${task.name} 작업`);
    menu.innerHTML=(view==='목록'?`<button role="menuitem" data-item-action="due">${icon('calendar')}기한과 알림</button><button role="menuitem" data-item-action="archive">${icon('box')}보관함으로</button>`:`<button role="menuitem" data-item-action="restore">${icon('undo')}목록으로 복원</button>`)+(view!=='휴지통'?`<button role="menuitem" class="danger-action" data-item-action="trash">${icon('trash')}휴지통으로</button>`:'');button.closest('.task-row').append(menu);
    menu.addEventListener('click',event=>{const action=event.target.closest('[data-item-action]')?.dataset.itemAction;if(!action)return;const opener=menuOpener;closeMenu(false);if(action==='due'){openDue(task,opener);return;}const destination=action==='archive'?'보관함':action==='trash'?'휴지통':'목록';commit(()=>task.place=destination,()=>{$(`[data-view="${view}"]`).focus();},`${destination}${destination==='목록'?'으로 복원했':'으로 옮겼'}어요.`);});
    menu.addEventListener('keydown',event=>{const buttons=[...menu.querySelectorAll('button')];const index=buttons.indexOf(document.activeElement);if(['ArrowDown','ArrowUp','Home','End'].includes(event.key)){event.preventDefault();buttons[event.key==='Home'?0:event.key==='End'?buttons.length-1:(index+(event.key==='ArrowUp'?-1:1)+buttons.length)%buttons.length].focus();}if(event.key==='Tab')closeMenu(false);});
    const row=button.closest('.task-row'),scroll=$('.task-scroll');if(row.getBoundingClientRect().bottom+menu.offsetHeight>scroll.getBoundingClientRect().bottom)menu.style.top=`${-menu.offsetHeight+15}px`;menu.querySelector('button').focus();
  }
  $('#task-list').addEventListener('click',event=>{const button=event.target.closest('[data-action]'),row=button?.closest('[data-task]');if(!button||!row||busy)return;const task=tasks.find(task=>task.id===row.dataset.task);if(button.dataset.action==='menu')openMenu(button,task);else if(button.dataset.action==='complete'){const next=!task.done;commit(()=>task.done=next,()=>{const checkbox=$(`[data-task="${task.id}"] .task-check`);animate(checkbox,[{transform:'scale(.77)'},{transform:'scale(1.17)',offset:.55},{transform:'scale(1)'}],{duration:430});},next?'완료했어요. 시안에 반영했어요.':'완료 표시를 해제했어요.');}});
  document.addEventListener('click',event=>{if(!event.target.closest('.task-menu,[data-action=menu]'))closeMenu(false);if(!event.target.closest('.preview-tools'))$('.preview-tools').open=false;});
  document.addEventListener('keydown',event=>{if(event.key==='Escape'&&$('.task-menu')){event.preventDefault();closeMenu();}});
  $$('[data-view]').forEach(button=>button.addEventListener('click',()=>{if(busy)return;closeMenu(false);view=button.dataset.view;renderTasks();revealRows();}));
  $('#add-form').addEventListener('submit',async event=>{event.preventDefault();const name=$('#new-task').value.trim();if(!name||busy)return;const task={id:crypto.randomUUID(),name,done:false,date:'',time:'09:00',notify:false,lead:0,place:'목록'};await commit(()=>tasks.push(task),()=>{$('#new-task').value='';$('#new-task').focus();const row=$(`[data-task="${task.id}"]`);row.scrollIntoView({block:'nearest',behavior:reduced()?'instant':'smooth'});animate(row,[{opacity:.25,transform:'translateY(14px) scale(.96)'},{opacity:1,transform:'none'}]);},'할 일을 추가했어요. 시안에 반영했어요.');});

  function openDue(task,opener){dueItem=task;dueOpener=opener;$('#due-task-title').textContent=task.name;$('#due-date').value=task.date||today;$('#due-time').value=task.time||'09:00';$('#notify').checked=task.notify;$('#lead').value=String(task.lead);$('#lead').disabled=!task.notify;$('#due-status').textContent='';$('#due-dialog').showModal();$('#due-date').focus();animate($('#due-dialog'),[{opacity:.4,transform:'translateY(13px) scale(.92)'},{opacity:1,transform:'scale(1.02)',offset:.7},{opacity:1,transform:'none'}],{duration:430});}
  function closeDue(){if(busy)return;$('#due-dialog').close();dueItem=null;}
  $('#due-dialog').addEventListener('close',()=>{const replacement=dueOpener?.closest('[data-task]')?.dataset.task;const target=dueOpener?.isConnected?dueOpener:replacement?$(`[data-task="${replacement}"] [data-action=menu]`):null;if(target)target.focus({preventScroll:true});else $('#new-task').focus();dueOpener=null;});
  $('#due-dialog').addEventListener('cancel',event=>{event.preventDefault();closeDue();});$('#cancel-due').onclick=closeDue;$('#cancel-due-x').onclick=closeDue;$('#notify').onchange=()=>$('#lead').disabled=!$('#notify').checked;
  $('#due-form').addEventListener('submit',event=>{event.preventDefault();if(!dueItem||busy)return;const item=dueItem,values={date:$('#due-date').value,time:$('#due-time').value,notify:$('#notify').checked,lead:Number($('#lead').value)};if(!values.date||!values.time)return;commit(()=>Object.assign(item,values),()=>{$('#due-status').textContent='';closeDue();},'기한을 시안에 반영했어요. 실제 알림은 등록하지 않았어요.');});
  $('#clear-due').onclick=()=>{if(dueItem&&!busy){const item=dueItem;commit(()=>Object.assign(item,{date:'',notify:false}),closeDue,'기한을 해제했어요.');}};

  ['quiet','effects'].forEach(id=>$('#'+id).addEventListener('click',()=>{const button=$('#'+id),checked=button.getAttribute('aria-checked')!=='true';button.setAttribute('aria-checked',String(checked));const name=id==='quiet'?'방해 금지':'펫 창고 반응';$('#settings-status').textContent=`${name} ${checked?'켰어요':'껐어요'} · 시안에만 적용`;}));
  $('#pin').onclick=()=>{const pin=$('#pin');pin.setAttribute('aria-pressed',String(pin.getAttribute('aria-pressed')!=='true'));status('고정 표시를 바꿨어요. 시안에만 적용돼요.');};

  function revealRows(delay=0){const rows=$$('#task-list .task-row');rows.forEach((row,index)=>animate(row,[{opacity:0,transform:'translateY(10px)'},{opacity:1,transform:'none'}],{duration:320,delay:delay+Math.min(index,5)*28,fill:'backwards'}));}
  function updateWindows(){const windows=$$('.workspace > .tool-window').filter(window=>!window.hidden);$('.workspace').classList.toggle('single-window',windows.length===1);$('#closed-message').hidden=windows.length!==0;$$('[data-open]').forEach(button=>button.classList.toggle('is-closed',$(`#${button.dataset.open}-window`).hidden));$$('.workspace > .tool-window').forEach(panel=>panel.classList.toggle('inactive-screen',panel.id!==`${screen}-window`));$$('[data-screen]').forEach(button=>button.setAttribute('aria-pressed',String(button.dataset.screen===screen)));}
  const clamp=value=>Math.max(0,Math.min(1,value));
  const mix=(a,b,t)=>a+(b-a)*t;
  const smooth=value=>{const t=clamp(value);return t*t*(3-2*t);};

  function genie(panel,opening,opener){
    const previous=genieMotions.get(panel),from=previous?previous.progress:opening?0:1;
    previous?.cancel();
    if(reduced()||!panel.getClientRects().length)return Promise.resolve();
    const target=panel.getBoundingClientRect(),source=(opener.querySelector('svg')||opener).getBoundingClientRect();
    const iconX=source.x+source.width/2,iconY=source.y+source.height/2;
    const layer=document.createElement('div');layer.className='genie-layer';layer.setAttribute('aria-hidden','true');layer.inert=true;
    const count=28,step=target.height/count,strips=[];
    const scrolls=[...panel.querySelectorAll('.task-scroll,.settings-scroll')];
    for(let index=0;index<count;index++){
      const strip=document.createElement('div'),copy=panel.cloneNode(true);
      strip.className='genie-strip';strip.style.width=`${target.width}px`;strip.style.height=`${step}px`;
      copy.classList.add('genie-copy');copy.classList.remove('inactive-screen');
      [copy,...copy.querySelectorAll('[id]')].forEach(node=>{if(node.id){node.dataset.proxyId=node.id;node.removeAttribute('id');}});
      copy.querySelectorAll('label[for]').forEach(label=>label.removeAttribute('for'));
      copy.querySelectorAll('[name]').forEach(control=>control.removeAttribute('name'));
      Object.assign(copy.style,{width:`${target.width}px`,height:`${target.height}px`,top:`${-index*step}px`});
      strip.append(copy);layer.append(strip);strips.push(strip);
    }
    document.body.append(layer);
    strips.forEach(strip=>strip.querySelectorAll('.task-scroll,.settings-scroll').forEach((copy,index)=>{copy.scrollTop=scrolls[index].scrollTop;}));
    panel.style.opacity='0';panel.style.pointerEvents='none';

    return new Promise(resolve=>{
      let frame=0,settled=false;
      const speed=$('#slow-genie').checked?3.5:1;
      const destination=opening?1:0,duration=Math.max(100,(opening?700:520)*Math.abs(destination-from))*speed;
      const started=performance.now();
      const cleanup=()=>{
        if(settled)return;settled=true;cancelAnimationFrame(frame);layer.remove();panel.style.removeProperty('opacity');panel.style.removeProperty('pointer-events');
        if(genieMotions.get(panel)===job)genieMotions.delete(panel);
        resolve();
      };
      const job={progress:from,finish:cleanup,cancel:cleanup};genieMotions.set(panel,job);
      const draw=progress=>{
        job.progress=progress;
        const top=mix(iconY-source.height*.35,target.top,1-Math.pow(1-clamp(progress/.76),3));
        const bottom=mix(iconY,target.bottom,smooth((progress-.36)/.64));
        const edge=u=>{
          const spread=smooth((progress-u*.38)/.62);
          const width=mix(source.width,target.width,spread);
          const center=mix(iconX,target.x+target.width/2,spread);
          return {left:center-width/2,width,y:mix(top,bottom,u)};
        };
        strips.forEach((strip,index)=>{
          const a=edge(index/count),b=edge((index+1)/count);
          // A projective trapezoid joins each pair of curved edges without rectangular steps.
          const ratio=a.width/b.width,g=(ratio-1)/step;
          const xSkew=(b.left*ratio-a.left)/step,yScale=(b.y*ratio-a.y)/step;
          strip.style.transform=`matrix3d(${a.width/target.width},0,0,0,${xSkew},${yScale},0,${g},0,0,1,0,${a.left},${a.y},0,1)`;
        });
        layer.style.opacity=String(smooth(progress/.12));
      };
      const tick=now=>{
        const elapsed=clamp((now-started)/duration);draw(mix(from,destination,elapsed));
        if(elapsed===1)cleanup();else frame=requestAnimationFrame(tick);
      };
      draw(from);frame=requestAnimationFrame(tick);
    });
  }

  async function showPanel(name,opener=$(`[data-open="${name}"]`)){
    const panel=$(`#${name}-window`);
    if(panel.hidden)finishGenies();
    const ticket=(panelEpoch.get(name)||0)+1;panelEpoch.set(name,ticket);
    panel.getAnimations({subtree:true}).forEach(animation=>animation.cancel());
    closeMenu(false);panel.hidden=false;panel.inert=false;screen=name;updateWindows();
    if(matchMedia('(max-width:760px)').matches)[...genieMotions].forEach(([other,motion])=>{if(other!==panel)motion.finish();});
    await genie(panel,true,opener);
    return panelEpoch.get(name)===ticket&&!panel.hidden;
  }
  async function closePanel(name){const panel=$(`#${name}-window`),ticket=(panelEpoch.get(name)||0)+1;panelEpoch.set(name,ticket);panel.getAnimations({subtree:true}).forEach(animation=>animation.cancel());closeMenu(false);panel.inert=true;await genie(panel,false,$(`[data-open="${name}"]`));if(panelEpoch.get(name)!==ticket)return;panel.hidden=true;panel.inert=false;const other=name==='todo'?'settings':'todo';if(!$(`#${other}-window`).hidden)screen=other;updateWindows();$(`[data-open="${name}"]`).focus({preventScroll:true});}
  $$('[data-close]').forEach(button=>button.onclick=()=>closePanel(button.dataset.close));$$('[data-open]').forEach(button=>button.onclick=async()=>{if(await showPanel(button.dataset.open,button))$(`#${button.dataset.open}-window [data-close]`).focus({preventScroll:true});});$$('[data-screen]').forEach(button=>button.onclick=()=>showPanel(button.dataset.screen));
  $('#replay').onclick=()=>{closeMenu(false);finishGenies();$$('.workspace > .tool-window').forEach(panel=>panel.hidden=false);updateWindows();showPanel('settings');showPanel('todo');};
  $('#background').onclick=()=>document.body.classList.toggle('light-backdrop');
  $('#reset').onclick=()=>{if(busy)return;closeMenu(false);tasks=seed();view='목록';retry=null;$('#fail-next').checked=false;renderTasks();applyTheme(UI06Themes.defaultId);status('합성 자료를 처음 상태로 되돌렸어요.');$('#new-task').value='';$('#quiet').setAttribute('aria-checked','false');$('#effects').setAttribute('aria-checked','true');$('#settings-status').textContent='설정 변경은 시안에만 반영돼요.';};
  $('#exit').onclick=()=>{exitOpener=document.activeElement;$('#exit-dialog').showModal();$('#cancel-exit').focus();};$('#cancel-exit').onclick=()=>$('#exit-dialog').close();$('#exit-dialog').addEventListener('close',()=>exitOpener?.focus({preventScroll:true}));$('#confirm-exit').onclick=()=>{$('#exit-dialog').close();closePanel('todo');closePanel('settings');};
  renderThemePicker();renderTasks();
  document.fonts.ready.then(()=>{if(!panelEpoch.size){showPanel('settings');showPanel('todo');}});
})();
