'use strict';
// Menu shape D: list beside the character, side submenu, type-to-search.
const $=id=>document.getElementById(id);
const paths={Recording:'M9 5a3 3 0 0 1 6 0v7a3 3 0 0 1-6 0z M5 10v2a7 7 0 0 0 14 0v-2 M12 19v3 M8 22h8',Schedule:'M5 4h14v17H5z M8 2v4 M16 2v4 M5 9h14 M8 13h2 M14 13h2 M8 17h2',Files:'M3 7h7l2-3h8v16H3z M3 7v-3h6l3 3',Chat:'M4 4h16v12H9l-5 4z M8 8h8 M8 12h5',Tools:'M12 4v3 M9 2h6 M19 6l2 2 M20 14a8 8 0 1 1-16 0 8 8 0 0 1 16 0 M12 10v5l3 2',pet:'M12 4a6 6 0 0 1 6 6v3a6 6 0 0 1-12 0v-3a6 6 0 0 1 6-6z M10 10h.01 M14 10h.01 M10 14q2 1.5 4 0',close:'m6 6 12 12 M18 6 6 18',palette:'M20 12a8 8 0 1 0-8 8h2a2 2 0 0 0 0-4h-1a2 2 0 0 1 0-4z M7 9h.01 M10 6h.01 M15 6h.01'};
function icon(name){const s=document.createElementNS('http://www.w3.org/2000/svg','svg');s.setAttribute('viewBox','0 0 24 24');s.setAttribute('aria-hidden','true');const p=document.createElementNS(s.namespaceURI,'path');p.setAttribute('d',paths[name]||paths.Tools);s.append(p);return s;}
function send(type,id){const active=document.activeElement;const r=(active?.querySelector('svg')||active)?.getBoundingClientRect();window.chrome.webview.postMessage({type,id,origin:r?{x:r.x+r.width/2,y:r.y+r.height/2}:null});}
function internal(type,generation){window.chrome.webview.postMessage({type,generation});}

// Load the menu faces while the surface is still hidden so the first open never swaps fonts.
const fontsLoaded=Promise.all(['13px "Hada Sans"','12px Galmuri11','12px "Galmuri Mono 11"'].map(f=>document.fonts.load(f,'오리 메뉴 0'))).catch(()=>{});
// Motion M2 values are shared CSS tokens in appearance.css (--ui-ease, --ui-dur-*, --ui-stagger, --ui-slide*).
function token(name,fallback){const v=getComputedStyle(document.documentElement).getPropertyValue(name).trim();return v||fallback;}
function ms(name,fallback){const n=parseFloat(token(name,''));return Number.isFinite(n)?n:fallback;}
const EASE_OUT=token('--ui-ease','cubic-bezier(.22,1,.36,1)');
let model,awake=false,view='closed',epoch=0,presentation=0,lastBack=-1e9,hoverTimer=0;
let layout={side:'right',submenu:'right'},subOwner=null;
const running=new Map();
function reduced(){return document.documentElement.dataset.motion==='reduced'||window.matchMedia('(prefers-reduced-motion: reduce)').matches;}
// Retarget from the current presentation values. Interrupted transitions never reset to their first frame.
function motion(el,target,duration,from=null,delay=0,easing=EASE_OUT){
    const old=running.get(el),current=getComputedStyle(el);
    const start=old||!from?{opacity:current.opacity,transform:current.transform}:from;
    if(old){old.animation.cancel();running.delete(el);}
    if(reduced()){Object.assign(el.style,target);el.style.willChange='';return Promise.resolve();}
    el.style.willChange='transform,opacity';
    const animation=el.animate([start,target],{duration,delay,easing,fill:'both'});
    const record={animation,target};running.set(el,record);
    return animation.finished.catch(()=>{}).then(()=>{
        if(running.get(el)!==record)return;
        Object.assign(el.style,target);animation.cancel();el.style.willChange='';running.delete(el);
    });
}
function stopMotion(){for(const [el,r] of running){r.animation.cancel();Object.assign(el.style,r.target);el.style.willChange='';}running.clear();}
const reducedQuery=window.matchMedia('(prefers-reduced-motion: reduce)');
reducedQuery.addEventListener('change',()=>{if(reduced())stopMotion();});
// Signed pixel offset pointing back toward the character.
const towardPet=px=>`translateX(${layout.side==='left'?px:-px}px)`;
const towardMenu=px=>`translateX(${layout.submenu==='left'?px:-px}px)`;

function row({label,iconName,mark,hint,disabled}){
    const b=document.createElement('button');b.className='row';b.disabled=!!disabled;
    if(iconName)b.append(icon(iconName));
    const l=document.createElement('span');l.className='label';l.textContent=label;b.append(l);
    if(hint){const s=document.createElement('small');s.textContent=hint;b.append(s);b.title=`${label} · ${hint}`;}
    if(mark){const m=document.createElement('span');m.className='mark';m.setAttribute('aria-hidden','true');m.textContent=mark;b.append(m);}
    return b;
}
function entriesOf(id){return id==='pet'?model?.controls||[]:model?.groups.find(g=>g.id===id)?.entries||[];}
function query(){return $('search').value.trim().toLocaleLowerCase('ko');}

function renderList(){
    closeSub(false);
    const q=query(),list=$('list');list.replaceChildren();list.classList.toggle('searching',!!q);
    $('pet-area').hidden=!!q;
    if(!model){$('empty').hidden=true;return;}
    if(!q){
        for(const g of model.groups){
            const direct=!!g.directFeatureId;
            const b=row({label:g.label,iconName:g.id,mark:direct?'↗':'›'});b.dataset.group=g.id;
            if(direct)b.addEventListener('click',()=>send('feature',g.directFeatureId));
            else{
                b.setAttribute('aria-haspopup','menu');b.setAttribute('aria-expanded','false');
                b.addEventListener('click',()=>openSub(g.id,b,false));
            }
            b.addEventListener('pointerenter',()=>hover(direct?null:g.id,b));
            list.append(b);
        }
        $('empty').hidden=true;return;
    }
    const sources=[...model.groups.map(g=>({id:g.id,label:g.label,entries:g.entries})),{id:'pet',label:'오리',entries:model.controls||[]}];
    for(const g of sources){
        const groupMatch=g.label.toLocaleLowerCase('ko').includes(q);
        for(const e of g.entries){
            if(!groupMatch&&!e.label.toLocaleLowerCase('ko').includes(q))continue;
            const b=row({label:e.label,iconName:g.id==='pet'?'pet':g.id,hint:e.enabled?g.label:e.status,disabled:!e.enabled});
            b.addEventListener('click',()=>send(e.type||'feature',e.id));
            list.append(b);
        }
    }
    $('empty').hidden=list.children.length>0;
}

function hover(id,owner){
    clearTimeout(hoverTimer);
    if(id?subOwner===owner:!subOwner)return;
    hoverTimer=setTimeout(()=>{if(!awake)return;if(id)openSub(id,owner,false);else closeSub(false);},id?110:220);
}
function openSub(id,owner,focusFirst){
    if(!awake)return;
    clearTimeout(hoverTimer);
    const sub=$('sub'),same=subOwner===owner&&!sub.hidden;
    if(!same){
        if(subOwner)subOwner.setAttribute('aria-expanded','false');
        sub.replaceChildren();
        for(const e of entriesOf(id)){
            const b=row({label:e.label,hint:e.status||'',disabled:!e.enabled});b.setAttribute('role','menuitem');
            b.addEventListener('click',()=>send(e.type||'feature',e.id));sub.append(b);
        }
        subOwner=owner;owner.setAttribute('aria-expanded','true');
        sub.setAttribute('aria-label',owner.querySelector('.label')?.textContent||'');
        const wasHidden=sub.hidden;sub.hidden=false;placeSub();
        if(wasHidden)motion(sub,{opacity:'1',transform:'none'},ms('--ui-dur-sub',160),{opacity:'0',transform:towardMenu(ms('--ui-slide-sub',6))});
        else Object.assign(sub.style,{opacity:'1',transform:'none'});
    }
    view='sub';document.body.dataset.view=view;
    if(focusFirst)sub.querySelector('button:not(:disabled)')?.focus();
}
function placeSub(){
    const sub=$('sub'),menu=$('menu').getBoundingClientRect(),owner=subOwner.getBoundingClientRect();
    sub.style.maxHeight=`${innerHeight}px`;
    const height=sub.offsetHeight;
    const left=layout.submenu==='left'?menu.left-4-sub.offsetWidth:menu.right+4;
    const top=Math.max(0,Math.min(innerHeight-height,owner.top-6));
    Object.assign(sub.style,{left:`${left}px`,top:`${top}px`});
}
function closeSub(refocus){
    clearTimeout(hoverTimer);
    const owner=subOwner;subOwner=null;
    if(owner)owner.setAttribute('aria-expanded','false');
    const sub=$('sub');running.get(sub)?.animation.cancel();running.delete(sub);
    sub.hidden=true;sub.style.opacity='0';
    if(awake){view='root';document.body.dataset.view=view;}
    if(refocus&&owner)owner.focus();
}

function render(data){
    model=data;
    if(awake)renderList();
    document.body.dataset.ready='true';
}
function applyLayout(next){
    if(!next)return;
    layout=next;const m=next.main;
    Object.assign($('menu').style,{left:`${m.x}px`,top:`${m.y}px`,maxHeight:`${m.height}px`});
}
function openMenu(data){
    const interrupted=running.size>0;epoch++;awake=true;
    model=data;applyLayout(data.layout);
    view='root';document.body.dataset.view=view;document.body.inert=false;$('error').hidden=true;
    $('search').value='';renderList();
    const menu=$('menu');
    const open=ms('--ui-dur-open',200),stagger=ms('--ui-stagger',18);
    motion(menu,{opacity:'1',transform:'none'},open,interrupted?null:{opacity:'0',transform:towardPet(ms('--ui-slide',12))});
    const rows=[...$('list').children,...($('pet-area').hidden?[]:[$('pet')])];
    rows.forEach((b,i)=>motion(b,{opacity:'1',transform:'none'},open,{opacity:'0',transform:towardPet(4)},40+i*stagger));
    const group=data.initialGroup&&$('list').querySelector(`[data-group="${CSS.escape(data.initialGroup)}"][aria-haspopup]`);
    if(group)openSub(data.initialGroup,group,true);else $('search').focus();
    // A hidden host may still carry its previous GPU texture. Hold this opening
    // at frame zero until the host acknowledges the newly composed document.
    presentation=data.generation;
    for(const r of running.values()){r.animation.pause();r.animation.currentTime=0;}
    // Resolve frame-zero styles now; the host supplies the paint boundary.
    getComputedStyle(menu).opacity;
    internal('presented',presentation);
}
// Esc may arrive both from the page and from the native host; one press acts once.
function back(){
    if(!awake)return;
    const now=performance.now();if(now-lastBack<150)return;lastBack=now;
    if(view==='sub'){closeSub(true);return;}
    if($('search').value){$('search').value='';renderList();$('search').focus();return;}
    send('close');
}
function closeMenu(generation){
    const ticket=++epoch;awake=false;view='closed';document.body.dataset.view=view;document.body.inert=true;
    clearTimeout(hoverTimer);
    const close=ms('--ui-dur-close',120),ease=token('--ui-ease-close','ease-in');
    const all=[motion($('menu'),{opacity:'0',transform:towardPet(4)},close,null,0,ease)];
    if(!$('sub').hidden)all.push(motion($('sub'),{opacity:'0',transform:'none'},close,null,0,ease));
    Promise.all(all).then(()=>{if(ticket===epoch&&!awake)internal('dismissed',generation);});
}
function sleep(){
    epoch++;awake=false;view='closed';stopMotion();document.body.inert=true;document.body.dataset.view=view;
    closeSub(false);$('menu').style.opacity='0';
}

// Keyboard: ↑↓ move, → opens a submenu, ← / Esc goes back, typing goes to search.
function mainItems(){
    return [$('search'),...$('list').querySelectorAll('button:not(:disabled)'),...($('pet-area').hidden?[]:[$('pet')]),$('settings'),$('palette'),$('close')];
}
function step(items,dir,wrap=true){
    const i=items.indexOf(document.activeElement);
    let next=i<0?0:i+dir;
    if(wrap)next=(next+items.length)%items.length;else next=Math.max(0,Math.min(items.length-1,next));
    items[next]?.focus();
}
document.addEventListener('keydown',e=>{
    if(!awake)return;
    const target=e.target,inSearch=target===$('search'),inSub=$('sub').contains(target);
    if(e.key==='Escape'){e.preventDefault();back();return;}
    if(inSub){
        const items=[...$('sub').querySelectorAll('button:not(:disabled)')];
        if(e.key==='ArrowDown'||e.key==='ArrowUp'){e.preventDefault();step(items,e.key==='ArrowDown'?1:-1);}
        else if(e.key==='Home'||e.key==='End'){e.preventDefault();items[e.key==='Home'?0:items.length-1]?.focus();}
        else if(e.key==='ArrowLeft'){e.preventDefault();closeSub(true);}
        else if(e.key.length===1&&!e.ctrlKey&&!e.altKey&&!e.metaKey){closeSub(false);$('search').focus();}
        return;
    }
    if(e.key==='ArrowDown'||e.key==='ArrowUp'){e.preventDefault();step(mainItems(),e.key==='ArrowDown'?1:-1,!inSearch||e.key==='ArrowDown');return;}
    if(inSearch){
        if(e.key==='Enter'){e.preventDefault();$('list').querySelector('button:not(:disabled)')?.click();}
        return;
    }
    if(e.key==='ArrowRight'&&target.getAttribute?.('aria-haspopup')){e.preventDefault();target.click();$('sub').querySelector('button:not(:disabled)')?.focus();return;}
    if(e.key.length===1&&e.key!==' '&&!e.ctrlKey&&!e.altKey&&!e.metaKey){closeSub(false);$('search').focus();}
});

$('search').addEventListener('input',renderList);
$('sub').addEventListener('pointerenter',()=>clearTimeout(hoverTimer));
$('pet').prepend(icon('pet'));
$('pet').addEventListener('click',()=>openSub('pet',$('pet'),false));
$('pet').addEventListener('pointerenter',()=>hover('pet',$('pet')));
$('close').append(icon('close'));$('palette').append(icon('palette'));
$('close').onclick=()=>send('close');$('settings').onclick=()=>send('settings');$('palette').onclick=()=>send('theme-next');
window.chrome.webview.addEventListener('message',async e=>{
    const data=e.data;
    if(data.type==='model'){render(data);await fontsLoaded;await document.fonts.ready;internal('prepared');}
    if(data.type==='open')openMenu(data);
    if(data.type==='reveal'&&awake&&data.generation===presentation){for(const r of running.values())r.animation.play();}
    if(data.type==='dismiss')closeMenu(data.generation);
    if(data.type==='sleep')sleep();
    if(data.type==='error'){$('error').textContent=data.message;$('error').hidden=false;}
});
internal('ready');
