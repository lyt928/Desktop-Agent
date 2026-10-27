'use strict';
(()=>{
const root=document.getElementById('storage-directions'),grid=root.querySelector('.pg-grid'),popup=root.querySelector('.pg-popup'),context=root.querySelector('.pg-context'),sortMenu=root.querySelector('.pg-sort-menu');
const esc=value=>String(value??'').replace(/[&<>"']/g,c=>({'&':'&amp;','<':'&lt;','>':'&gt;','"':'&quot;',"'":'&#39;'}[c]));
const shapes={archive:'M3 3h18v4H3z M5 7v14h14V7 M10 11h4', 'refresh-cw':'M20 7v5h-5 M4 17v-5h5 M6 7a7 7 0 0 1 12-2l2 2 M4 17l2 2a7 7 0 0 0 12-2',plus:'M12 5v14 M5 12h14',x:'m6 6 12 12 M18 6 6 18','layout-grid':'M3 3h7v7H3z M14 3h7v7h-7z M3 14h7v7H3z M14 14h7v7h-7z',folder:'M3 7V4h6l3 3h9v13H3z','file-text':'M14 2H6v20h12V6z M14 2v5h5 M9 12h6 M9 16h6',image:'M3 3h18v18H3z m1 14 5-5 4 4 3-3 5 5 M8 7h.01','file-warning':'M14 2H6v20h12V6z M14 2v5h5 M12 10v4 M12 17h.01','triangle-alert':'M12 3 2 21h20z M12 9v5 M12 17h.01','arrow-down-up':'M7 3v18 m-4-4 4 4 4-4 M17 21V3 m-4 4 4-4 4 4','chevron-down':'m6 9 6 6 6-6','chevron-left':'m15 6-6 6 6 6','chevron-right':'m9 6 6 6-6 6',download:'M12 3v12 m-5-5 5 5 5-5 M4 17v4h16v-4',check:'m4 12 5 5L20 6','external-link':'M14 3h7v7 M21 3 10 14 M10 3H3v18h18v-7','folder-open':'M3 7V4h6l3 3h9v5 M3 7v13h16l3-8H8l-3 8'};
const icon=name=>`<svg viewBox="0 0 24 24" aria-hidden="true"><path d="${shapes[name]||shapes['file-text']}"/></svg>`;
root.querySelectorAll('[data-lucide]').forEach(node=>node.outerHTML=icon(node.dataset.lucide));
const send=(type,data={})=>window.chrome.webview.postMessage({type,...data});
const typeIcon=kind=>kind==='폴더'?'folder':kind==='이미지'?'image':'file-text';
let model=null,popupKey='',popupOpener=null,tooltipTimer=0,gridKey='',tooltipOwner=null;
let contextOpener=null,selected=new Set(),marqueeState=null,suppressSelectionClick=false;
const inventory=root.querySelector('.pg-inventory');
const marquee=document.createElement('div');marquee.className='pg-marquee';marquee.hidden=true;inventory.append(marquee);
function paintSelection(){
 for(const slot of grid.querySelectorAll('[data-id]'))slot.setAttribute('aria-pressed',String(selected.has(slot.dataset.id)));
 const count=selected.size,x=model.selected;
 root.querySelector('[data-selected-name]').textContent=count>1?`${count}개 선택됨`:count===1?model.items.find(i=>selected.has(i.id))?.name||x?.name||'선택한 자료 없음':'선택한 자료 없음';
 root.querySelector('[data-selected-path]').textContent=count>1?'현재 페이지 선택 · 등록 해제해도 원본은 그대로입니다.':x&&count?`${x.classes} · ${x.path}`:'빈 공간을 드래그해 여러 항목을 선택할 수 있습니다.';
 root.querySelector('[data-action=unregister-selected]').disabled=!model.canMutate||count===0;
}
function commitSelection(){send('select-many',{ids:[...selected],value:model.selectionScope});}
function endMarquee(commit=false){
 if(!marqueeState)return;
 const drag=marqueeState;marqueeState=null;cancelAnimationFrame(drag.frame);marquee.hidden=true;
 if(inventory.hasPointerCapture(drag.pointer))inventory.releasePointerCapture(drag.pointer);
 if(commit){suppressSelectionClick=true;setTimeout(()=>suppressSelectionClick=false,0);commitSelection();}else{selected=new Set(model.selectedIds||[]);paintSelection();}
}
function rememberFocus(element=document.activeElement){
 if(!element||!root.contains(element))return null;
 if(context.contains(element))return contextOpener;
 if(element.matches('.pg-tab'))return {selector:'.pg-tab',key:'category',id:element.dataset.category,index:[...root.querySelectorAll('.pg-tab')].indexOf(element)};
 if(element.matches('.pg-slot[data-id]'))return {selector:'.pg-slot[data-id]',key:'id',id:element.dataset.id,index:[...grid.querySelectorAll('[data-id]')].indexOf(element)};
 if(element.matches('[data-action]'))return {selector:popup.contains(element)?'.pg-popup [data-action]':'.pg-window > :not(.pg-context):not(.pg-popup) [data-action]',key:'action',id:element.dataset.action,index:0};
 return null;
}
function restoreFocus(mark){
 if(!mark)return;
 const usable=e=>e&&!e.disabled&&!e.closest('[hidden]')&&e.getClientRects().length>0;
 const candidates=[...root.querySelectorAll(mark.selector)].filter(usable);
 const target=candidates.find(e=>e.dataset[mark.key]===mark.id)||candidates[Math.min(mark.index,candidates.length-1)]||
   [root.querySelector('[data-action=operation]'),root.querySelector('.pg-tab'),root.querySelector('[data-action=add]')].find(usable);
 target?.focus({preventScroll:true});
}
const tooltip=document.createElement('div');tooltip.className='pg-tooltip';tooltip.hidden=true;tooltip.setAttribute('role','tooltip');tooltip.id='storage-tooltip';root.append(tooltip);
function hideTooltip(){clearTimeout(tooltipTimer);tooltip.hidden=true;tooltipOwner=null;}
function showTooltip(element){const focused=document.activeElement?.closest('[data-tooltip]');if(focused&&focused!==element)return;hideTooltip();tooltipOwner=element;tooltipTimer=setTimeout(()=>{if(!element.isConnected)return;tooltip.textContent=element.dataset.tooltip;tooltip.hidden=false;const b=element.getBoundingClientRect();tooltip.style.left=Math.max(14,Math.min(b.left,innerWidth-tooltip.offsetWidth-14))+'px';tooltip.style.top=Math.max(14,Math.min(b.bottom+8,innerHeight-tooltip.offsetHeight-14))+'px';},250);}
function render(){
 if(!model)return;
 if(marqueeState&&(marqueeState.scope!==model.selectionScope||model.busy||model.popup))endMarquee();
 if(!marqueeState)selected=new Set(model.selectedIds||[]);
 const focused=rememberFocus();
 if(!popup.open&&model.popup)popupOpener=focused;
 root.dataset.motion=model.motion?'on':'off';
 const tabs=[{id:null,name:'전체'},...model.categories];
 root.querySelector('.pg-tabs').innerHTML=tabs.map(c=>`<button class="pg-tab cursor-interaction" data-category="${esc(c.id??'')}" aria-pressed="${c.id===model.category}" ${model.canMutate?'':'disabled'}>${icon(c.id===null?'layout-grid':'folder')}<span>${esc(c.name)}</span></button>`).join('')+`<button class="pg-new-tab cursor-interaction" data-action="new-category" aria-label="분류 추가" data-tooltip="분류 추가" ${model.canMutate?'':'disabled'}>${icon('plus')}</button>`;
 const current=root.querySelector('[data-current]');
 current.innerHTML=model.folder?`<button data-action="home" aria-label="전체 목록으로 돌아가기">전체</button><button data-action="back" title="상위 폴더로 돌아가기">${icon('chevron-left')}${esc(model.folder.split(/[\\/]/).pop())}</button>`:esc(model.categories.find(c=>c.id===model.category)?.name||'전체 자료');
 root.querySelector('[data-count]').textContent=`${model.total}개`;
 root.querySelector('[data-format]').value=model.format==='구조'?'all':model.format;
 root.querySelector('[data-format]').disabled=!model.canMutate;
 root.querySelector('[data-sort-label]').textContent=model.sort;
 for(const action of ['add','refresh','sort'])root.querySelector(`[data-action=${action}]`).disabled=!model.canMutate;
 const nextGridKey=JSON.stringify([model.items,model.selectionScope,model.busy]);
 if(gridKey!==nextGridKey){gridKey=nextGridKey;grid.innerHTML=Array.from({length:48},(_,i)=>{
  const x=model.items[i];return x?`<button class="pg-slot cursor-interaction ${x.accessible?'':'pg-missing'}" draggable="false" data-id="${esc(x.id)}" data-type="${esc(x.kind)}" aria-pressed="${selected.has(x.id)}" aria-label="${esc(x.name+(x.accessible?'':' · 원본 확인 필요'))}" data-tooltip="${esc(x.name+(x.accessible?'':' · '+x.reason))}" ${model.busy?'disabled':''}><div class="pg-file-icon">${icon(x.accessible?typeIcon(x.kind):'file-warning')}</div><span class="pg-name">${esc(x.name)}</span>${x.accessible?'':`<span class="pg-warning-icon">${icon('triangle-alert')}</span>`}</button>`:'<div class="pg-slot pg-blank" aria-label="빈 슬롯"></div>';
 }).join('');}
 root.querySelector('.pg-empty').hidden=model.total>0;
 root.querySelector('[data-page]').textContent=`${model.page+1} / ${model.pages}`;
 root.querySelector('[data-action=previous]').disabled=model.busy||model.page===0;
 root.querySelector('[data-action=next]').disabled=model.busy||model.page+1>=model.pages;
 const x=model.selected;
 root.querySelector('[data-selected-name]').textContent=x?x.name+(x.accessible?'':' · 원본 확인 필요'):'선택한 자료 없음';
 root.querySelector('[data-selected-path]').textContent=x?`${x.classes} · ${x.path}`:'파일을 선택하면 전체 이름과 원본 경로를 확인할 수 있습니다.';
 root.querySelector('.pg-selected-icon').innerHTML=icon(x?typeIcon(x.kind):'archive');
 paintSelection();
 root.querySelector('[data-status]').textContent=model.status;
 root.querySelector('.pg-footer').title=model.status;
 root.querySelector('[data-action=operation]').disabled=!(model.busy||model.hasPending);
 renderPopup();
 if(focused&&!popup.open&&context.hidden)restoreFocus(focused);
}
function renderPopup(){
 if(!model.popup){if(popup.open)popup.close();popupKey='';return;}
 const key=model.popup+':'+(model.managed?.id||model.managedCategory||'')+':'+model.confirmation+':'+(model.removalPreview||[]).map(x=>x.id).join('|');
 const changed=popupKey!==key,oldInput=popup.querySelector('input')?.value,oldSelect=popup.querySelector('[data-assignment]')?.value;
 const focusedInput=popup.contains(document.activeElement)&&document.activeElement.matches('input,select')?document.activeElement.tagName.toLowerCase():null;
 const focusedAction=popup.contains(document.activeElement)?rememberFocus():null;
 popupKey=key;
 const content=popup.querySelector('[data-popup-content]'),x=model.managed,disabled=model.canMutate?'':'disabled';let body='';
 if(model.popup==='new-category')body='<h3>분류 추가</h3><form data-category-form><input aria-label="새 분류 이름" placeholder="예: 디자인 자료" maxlength="40" required><button class="pg-add" data-action="create-category">추가</button></form>';
 if(model.popup==='edit-category'){
  const c=model.categories.find(c=>c.id===model.managedCategory);body=`<h3>분류 관리</h3><form data-category-form><input aria-label="분류 이름" value="${esc(c?.name)}" maxlength="40"><button data-action="rename-category" ${disabled}>이름 변경</button></form><div class="pg-panel-actions"><button data-action="delete-category" ${disabled}>분류 제거</button></div>`;
 }
 if(model.popup==='manage'){
  body=x?`<h3>분류</h3><p><strong>${esc(x.name)}</strong><br>${esc(x.path)}</p><p>${esc(x.classes)} · ${esc(x.kind)}${x.accessible?'':' · 원본 확인 필요'}${x.reason?'\n'+esc(x.reason):''}${x.modified?'\n수정 '+esc(x.modified):''}${x.size!=null?' · '+x.size.toLocaleString()+'바이트':''}</p><label>연결할 분류 <select data-assignment ${disabled}>${model.categories.map(c=>`<option value="${esc(c.id)}">${esc(c.name)}</option>`).join('')}</select></label><div class="pg-panel-actions"><button data-action="assign" ${model.categories.length&&model.canMutate?'':'disabled'}>분류에 추가</button><button data-action="remove-category" ${model.categories.length&&model.canMutate?'':'disabled'}>이 분류에서 빼기</button><button data-action="unregister" ${disabled}>창고 등록 해제</button></div><div class="pg-panel-actions"><button data-action="open" data-id="${esc(x.id)}" ${x.canOpen&&!model.busy?'':'disabled'}>원본 열기</button><button data-action="locate" data-id="${esc(x.id)}" ${x.accessible&&!model.busy?'':'disabled'}>원본 폴더 위치 열기</button>${!x.accessible?`<button data-action="relink" ${disabled}>새 위치 연결</button>`:''}</div>`:'<h3>분류</h3><p>현재 등록된 자료를 찾을 수 없습니다.</p>';
  if(model.relink)body+=`<p>${esc(model.relink.summary)}</p><div class="pg-panel-actions"><button data-action="apply-relink" ${model.busy?'disabled':''}>이 연결 적용</button><button data-action="cancel-relink" ${model.busy?'disabled':''}>연결 취소</button></div>`;
 }
 if(model.popup==='confirm'){
  const message=model.confirmation==='delete-category'?'이 분류의 연결만 제거합니다. 다른 분류·창고 등록·원본은 유지됩니다.':model.confirmation==='remove-category'?'선택한 분류에서 이 자료와 해당 하위 범위를 뺍니다. 다른 분류·창고 등록·원본은 유지됩니다.':model.managed?.kind==='폴더'?'이 폴더를 통한 하위 자료 등록을 해제합니다. 별도로 등록한 하위 자료는 유지합니다. 명시적으로 재등록하기 전 갱신으로 복원하지 않습니다. 원본은 삭제하지 않습니다.':'모든 분류와 폴더에서 이 자료의 창고 등록을 해제합니다. 명시적으로 재등록하기 전 갱신으로 복원하지 않습니다. 원본은 삭제하지 않습니다.';
  body=`<h3>연결 제거 확인</h3><p>${esc(message)}</p><div class="pg-panel-actions"><button data-action="confirm" ${disabled}>이 연결 제거</button></div>`;
  if(model.confirmation==='unregister-many')body=`<h3>${model.removalPreview.length}개 항목 등록 해제</h3><p>창고 목록에서만 제거하며 원본 파일·폴더는 삭제하지 않습니다.\n폴더를 선택하면 그 폴더를 통한 하위 등록도 해제합니다. 별도로 등록한 하위 자료는 유지합니다.</p><ul class="pg-removal-list">${model.removalPreview.map(i=>`<li>${esc(i.name)}${i.kind==='폴더'?' · 폴더':''}</li>`).join('')}</ul><div class="pg-panel-actions"><button data-action="confirm" ${disabled}>선택 ${model.removalPreview.length}개 등록 해제</button></div>`;
 }
 if(model.popup==='operation')body=`<h3>등록 결과</h3><p>${esc(model.scope)}</p><div class="pg-panel-actions"><button data-action="cancel" ${model.canCancel?'':'disabled'}>조회 취소</button><button data-action="retry" ${model.canAccept?'':'disabled'}>등록 재시도</button><button data-action="discard" ${model.hasPending&&!model.busy?'':'disabled'}>결과 닫기</button></div>`;
 content.innerHTML=body+`<p data-popup-status aria-live="polite">${esc(model.status)}</p>`;
 popup.querySelector('[data-action=close-popup]').disabled=model.busy&&model.confirmation==='unregister-many';
 if(!changed&&oldInput!=null&&content.querySelector('input'))content.querySelector('input').value=oldInput;
 if(!changed&&oldSelect&&content.querySelector('[data-assignment]'))content.querySelector('[data-assignment]').value=oldSelect;
 if(!popup.open)popup.showModal();
 if(changed)(content.querySelector('input:not(:disabled),select:not(:disabled),button:not(:disabled)')||popup.querySelector('[data-action=close-popup]')).focus();
 else if(focusedInput)content.querySelector(focusedInput)?.focus();
 else if(focusedAction)restoreFocus(focusedAction);
}
root.addEventListener('click',e=>{
 if(suppressSelectionClick){suppressSelectionClick=false;e.preventDefault();return;}
 const tab=e.target.closest('[data-category]'),slot=e.target.closest('[data-id].pg-slot'),sort=e.target.closest('[data-sort]'),button=e.target.closest('[data-action]');
 if(!e.target.closest('.pg-context'))context.hidden=true;
 if(!e.target.closest('.pg-sort')){sortMenu.hidden=true;root.querySelector('[data-action=sort]').setAttribute('aria-expanded','false');}
 if(tab){send('category',{value:tab.dataset.category||null});return;}
 if(slot){if(e.ctrlKey||e.metaKey){if(selected.has(slot.dataset.id))selected.delete(slot.dataset.id);else selected.add(slot.dataset.id);paintSelection();commitSelection();}else send('select',{id:slot.dataset.id});return;}
 if(sort){send('sort',{value:sort.textContent});sortMenu.hidden=true;root.querySelector('[data-action=sort]').setAttribute('aria-expanded','false');root.querySelector('[data-action=sort]').focus();return;}
 if(!button||button.disabled)return;
 const action=button.dataset.action;
 if(action==='sort'){sortMenu.hidden=!sortMenu.hidden;button.setAttribute('aria-expanded',String(!sortMenu.hidden));return;}
 if(action==='create-category'||action==='rename-category'){e.preventDefault();send(action,{value:popup.querySelector('input').value});return;}
 if(action==='assign'||action==='remove-category'){send(action,{value:popup.querySelector('[data-assignment]').value});return;}
 send(action,{id:button.dataset.id||null});context.hidden=true;
});
root.addEventListener('submit',e=>{e.preventDefault();const action=model.popup==='edit-category'?'rename-category':'create-category';send(action,{value:popup.querySelector('input').value});});
root.querySelector('[data-format]').addEventListener('change',e=>send('format',{value:e.target.value==='all'?'구조':e.target.value}));
grid.addEventListener('dblclick',e=>{const slot=e.target.closest('[data-id]');if(slot)send('open',{id:slot.dataset.id});});
grid.addEventListener('contextmenu',e=>{
 const slot=e.target.closest('[data-id]');if(!slot)return;e.preventDefault();const x=model.items.find(x=>x.id===slot.dataset.id);send('select',{id:x.id});
 contextOpener=rememberFocus(slot);
 context.innerHTML=`<button role="menuitem" data-action="open" data-id="${esc(x.id)}" ${x.canOpen?'':'disabled'}>${icon('external-link')}${x.kind==='폴더'?'폴더 내부 탐색':'원본 열기'}</button><button role="menuitem" data-action="locate" data-id="${esc(x.id)}" ${x.accessible?'':'disabled'}>${icon('folder-open')}원본 폴더 위치 열기</button><button role="menuitem" data-action="manage" data-id="${esc(x.id)}" ${model.canMutate?'':'disabled'}>${icon('folder')}분류</button>`;
 context.hidden=false;const b=root.querySelector('.pg-window').getBoundingClientRect();context.style.left=Math.max(12,Math.min(e.clientX-b.left,b.width-context.offsetWidth-12))+'px';context.style.top=Math.max(12,Math.min(e.clientY-b.top,b.height-context.offsetHeight-12))+'px';context.querySelector('button:not(:disabled)')?.focus();
});
root.querySelector('.pg-tabs').addEventListener('contextmenu',e=>{const tab=e.target.closest('[data-category]');if(tab?.dataset.category){e.preventDefault();send('edit-category',{value:tab.dataset.category});}});
root.addEventListener('keydown',e=>{
 const editing=e.target.matches('input,textarea,select')||e.target.isContentEditable;
 if(!editing&&!popup.open&&model.canMutate&&inventory.contains(document.activeElement)&&(e.ctrlKey||e.metaKey)&&e.key.toLowerCase()==='a'){e.preventDefault();selected=new Set(model.items.map(i=>i.id));paintSelection();commitSelection();return;}
 if(!editing&&!popup.open&&model.canMutate&&selected.size&&e.key==='Delete'){e.preventDefault();send('unregister-selected');return;}
 if(e.key==='Escape'&&marqueeState){e.preventDefault();endMarquee();return;}
 if(e.key==='Escape'){e.preventDefault();if(popup.open)send('close-popup');else if(!context.hidden){context.hidden=true;restoreFocus(contextOpener);}else if(!sortMenu.hidden){sortMenu.hidden=true;const button=root.querySelector('[data-action=sort]');button.setAttribute('aria-expanded','false');button.focus();}else send('close');}
 if(e.key==='Enter'&&e.target.matches('[data-id].pg-slot')){e.preventDefault();send('open',{id:e.target.dataset.id});}
 if((e.key==='ArrowDown'||e.key==='ArrowUp')&&!context.hidden){e.preventDefault();const buttons=[...context.querySelectorAll('button:not(:disabled)')],i=buttons.indexOf(document.activeElement);buttons[(i+(e.key==='ArrowDown'?1:-1)+buttons.length)%buttons.length]?.focus();}
});
popup.addEventListener('cancel',e=>{e.preventDefault();send('close-popup');});popup.addEventListener('close',()=>{if(!popup.open)restoreFocus(popupOpener||contextOpener);});
root.addEventListener('pointerover',e=>{const item=e.target.closest('[data-tooltip]');if(item)showTooltip(item);});
root.addEventListener('pointerout',e=>{const item=e.target.closest('[data-tooltip]');if(item&&tooltipOwner===item&&!item.contains(e.relatedTarget)&&document.activeElement!==item)hideTooltip();});
root.addEventListener('focusin',e=>{if(e.target.dataset.tooltip)showTooltip(e.target);});root.addEventListener('focusout',e=>{if(tooltipOwner===e.target)hideTooltip();});
const drop=root.querySelector('.pg-drop');let depth=0;
inventory.tabIndex=0;
inventory.setAttribute('aria-label','자료 영역 · 빈 공간을 드래그해 선택 · Ctrl+A로 현재 페이지 선택');
function updateMarquee(){
 const drag=marqueeState;if(!drag)return;
 const bounds=inventory.getBoundingClientRect();
 if(drag.y>bounds.bottom-24)inventory.scrollTop+=12;
 else if(drag.y<bounds.top+24)inventory.scrollTop-=12;
 const x=Math.max(0,Math.min(bounds.width,drag.x-bounds.left))+inventory.scrollLeft;
 const y=Math.max(0,Math.min(bounds.height,drag.y-bounds.top))+inventory.scrollTop;
 const left=Math.min(drag.startX,x),top=Math.min(drag.startY,y),right=Math.max(drag.startX,x),bottom=Math.max(drag.startY,y);
 const moved=Math.abs(drag.x-drag.originX)>4||Math.abs(drag.y-drag.originY)>4;
 marquee.hidden=!moved;
 Object.assign(marquee.style,{left:`${left}px`,top:`${top}px`,width:`${right-left}px`,height:`${bottom-top}px`});
 selected=new Set(drag.base);
 if(moved)for(const slot of grid.querySelectorAll('[data-id]')){
  const r=slot.getBoundingClientRect(),sx=r.left-bounds.left+inventory.scrollLeft,sy=r.top-bounds.top+inventory.scrollTop;
  if(sx<right&&sx+r.width>left&&sy<bottom&&sy+r.height>top)selected.add(slot.dataset.id);
 }
 paintSelection();drag.frame=requestAnimationFrame(updateMarquee);
}
inventory.addEventListener('pointerdown',e=>{
 if(e.button!==0||!model?.canMutate||popup.open||e.target.closest('[data-id]'))return;
 e.preventDefault();hideTooltip();context.hidden=true;inventory.focus({preventScroll:true});
 const b=inventory.getBoundingClientRect();
 marqueeState={pointer:e.pointerId,scope:model.selectionScope,startX:e.clientX-b.left+inventory.scrollLeft,startY:e.clientY-b.top+inventory.scrollTop,
  originX:e.clientX,originY:e.clientY,x:e.clientX,y:e.clientY,base:e.ctrlKey||e.metaKey?[...selected]:[],frame:0};
 inventory.setPointerCapture(e.pointerId);updateMarquee();
});
inventory.addEventListener('pointermove',e=>{if(marqueeState?.pointer===e.pointerId){marqueeState.x=e.clientX;marqueeState.y=e.clientY;}});
inventory.addEventListener('pointerup',e=>{if(marqueeState?.pointer===e.pointerId)endMarquee(true);});
inventory.addEventListener('pointercancel',()=>endMarquee());
inventory.addEventListener('lostpointercapture',()=>endMarquee());
window.addEventListener('blur',()=>endMarquee());
document.addEventListener('visibilitychange',()=>{if(document.hidden)endMarquee();});
inventory.addEventListener('dragenter',e=>{e.preventDefault();if(!model?.canMutate)return;depth++;drop.hidden=false;const category=model.categories.find(c=>c.id===model.category)?.name;root.querySelector('[data-drop-category]').textContent=category?category+' 분류에 등록 · 원본은 그대로':'원본은 그대로 유지됩니다';});
inventory.addEventListener('dragover',e=>{e.preventDefault();if(e.dataTransfer)e.dataTransfer.dropEffect=model?.canMutate?'link':'none';});
inventory.addEventListener('dragleave',()=>{depth=Math.max(0,depth-1);if(!depth)drop.hidden=true;});
inventory.addEventListener('drop',e=>{e.preventDefault();depth=0;drop.hidden=true;if(model?.canMutate&&e.dataTransfer?.files.length)window.chrome.webview.postMessageWithAdditionalObjects({type:'drop'},[...e.dataTransfer.files]);});
window.chrome.webview.addEventListener('message',e=>{if(e.data.type!=='model')return;model=e.data;render();});
send('ready');window.chrome.webview.addEventListener('message',function prepared(e){if(e.data.type==='model'){window.chrome.webview.removeEventListener('message',prepared);send('prepared');}});
})();
