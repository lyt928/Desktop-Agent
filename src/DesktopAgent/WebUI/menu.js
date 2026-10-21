'use strict';
const $=id=>document.getElementById(id);
const paths={Recording:'M9 5a3 3 0 0 1 6 0v7a3 3 0 0 1-6 0z M5 10v2a7 7 0 0 0 14 0v-2 M12 19v3 M8 22h8',Schedule:'M5 4h14v17H5z M8 2v4 M16 2v4 M5 9h14 M8 13h2 M14 13h2 M8 17h2',Files:'M3 7h7l2-3h8v16H3z M3 7v-3h6l3 3',Chat:'M4 4h16v12H9l-5 4z M8 8h8 M8 12h5',Automation:'M13 2 5 14h6l-1 8 9-13h-6z',Tools:'M12 4v3 M9 2h6 M19 6l2 2 M20 14a8 8 0 1 1-16 0 8 8 0 0 1 16 0 M12 10v5l3 2',back:'m14 5-7 7 7 7',close:'m6 6 12 12 M18 6 6 18',palette:'M20 12a8 8 0 1 0-8 8h2a2 2 0 0 0 0-4h-1a2 2 0 0 1 0-4z M7 9h.01 M10 6h.01 M15 6h.01'};
function icon(name){const s=document.createElementNS('http://www.w3.org/2000/svg','svg');s.setAttribute('viewBox','0 0 24 24');s.setAttribute('aria-hidden','true');const p=document.createElementNS(s.namespaceURI,'path');p.setAttribute('d',paths[name]||paths.Tools);s.append(p);return s;}
function send(type,id){const active=document.activeElement;const r=(active?.querySelector('svg')||active)?.getBoundingClientRect();window.chrome.webview.postMessage({type,id,origin:r?{x:r.x+r.width/2,y:r.y+r.height/2}:null});}
let model,lastFocus,awake=false,view='closed',epoch=0;
let presentation=0;
let origin={x:240,y:235};
const running=new Map();
function reduced(){return window.matchMedia('(prefers-reduced-motion: reduce)').matches;}
function internal(type,generation){window.chrome.webview.postMessage({type,generation});}
// Retarget from the current presentation values. Interrupted transitions never reset to their first frame.
function motion(el,target,duration=260,from=null,delay=0,waypoints=null){
    const old=running.get(el),current=getComputedStyle(el);
    const start=old?{opacity:current.opacity,transform:current.transform}:from||{opacity:current.opacity,transform:current.transform};
    if(old){old.animation.cancel();running.delete(el);}
    if(reduced()){Object.assign(el.style,target);el.style.willChange='';return Promise.resolve();}
    el.style.willChange='transform,opacity';
    const frames=waypoints?[{...start,offset:0,easing:'cubic-bezier(.22,.65,.3,1)'},...waypoints,{...target,offset:1}]:[start,target];
    const animation=el.animate(frames,{duration,delay,easing:waypoints?'linear':'cubic-bezier(.16,1.04,.3,1)',fill:'both'});
    const record={animation,target};running.set(el,record);
    return animation.finished.catch(()=>{}).then(()=>{
        if(running.get(el)!==record)return;
        Object.assign(el.style,target);animation.cancel();el.style.willChange='';running.delete(el);
    });
}
function stopMotion(){for(const [el,r] of running){r.animation.cancel();Object.assign(el.style,r.target);el.style.willChange='';}running.clear();}
window.matchMedia('(prefers-reduced-motion: reduce)').addEventListener('change',()=>{if(reduced())stopMotion();});
function localCenter(el){
    // offset geometry ignores the currently animated transform.
    let x=el.offsetWidth/2,y=el.offsetHeight/2;
    for(let parent=el;parent;parent=parent.offsetParent){x+=parent.offsetLeft;y+=parent.offsetTop;}
    return {x,y};
}
function folded(el){const c=localCenter(el);return `translate(${(origin.x-c.x)*.6}px,${(origin.y-c.y)*.6}px) scale(.28)`;}
function revealRoot(fresh=false){
    const buttons=[...$('groups').children];
    if(!fresh){
        motion($('ring'),{opacity:'1',transform:'none'},340);
        buttons.forEach(b=>motion(b,{opacity:'1',transform:'none'},340));
        motion(document.querySelector('footer'),{opacity:'1',transform:'none'},180);
        return;
    }
    const linear=document.body.dataset.mode==='linear',center=localCenter($('root'));
    const side={x:Math.sign(origin.x-center.x)*8,y:Math.sign(origin.y-center.y)*8};
    const settle=transform=>[{opacity:'1',transform,offset:.72,easing:'cubic-bezier(.3,0,.2,1)'}];
    // The circular opening keeps its transparent center large enough for the real character.
    motion($('ring'),{opacity:'1',transform:'none'},620,
        {opacity:'0',transform:linear?'scaleY(.72)':'scale(.86)'},0,settle(linear?'scaleY(1.02)':'scale(1.018)'));
    buttons.forEach((b,i)=>{
        const c=localCenter(b),angle=Math.atan2(origin.y-c.y,origin.x-c.x);
        const x=linear?side.x:Math.cos(angle)*34,y=linear?side.y:Math.sin(angle)*34;
        const order=linear&&origin.y>center.y?buttons.length-1-i:i;
        motion(b,{opacity:'1',transform:'none'},560,
            {opacity:'0',transform:`translate(${x}px,${y}px) scale(${linear ? .94 : .76})`},order*28,
            settle(`translate(${-x*.14}px,${-y*.14}px) scale(1.025)`));
    });
    motion(document.querySelector('footer'),{opacity:'1',transform:'none'},350,{opacity:'0',transform:'translateY(8px)'},140);
}
function render(data){
    model=data;
    const signature=data.groups.map(g=>g.id+g.label).join('|');
    if($('groups').dataset.signature!==signature){
        $('groups').replaceChildren();
        data.groups.forEach((g,i)=>{
            const b=document.createElement('button');b.className='group';b.dataset.group=g.id;
            b.append(icon(g.id));const label=document.createElement('span');label.textContent=g.label;b.append(label);
            const angle=(-90+i*60)*Math.PI/180;
            b.style.left=`${240+164*Math.cos(angle)-50}px`;b.style.top=`${235+164*Math.sin(angle)-41}px`;
            b.addEventListener('click',()=>showGroup(g.id));$('groups').append(b);
        });
        $('groups').dataset.signature=signature;
    }
    document.body.dataset.ready='true';
}
function applyLayout(layout){
    if(!layout)return;
    for(const [id,box] of [['root',layout.root],['panel',layout.detail]]){
        Object.assign($(id).style,{left:`${box.x}px`,top:`${box.y}px`,width:`${box.width}px`,height:`${box.height}px`});
    }
    document.body.dataset.mode=layout.mode||(layout.root.width<450||layout.root.height<450?'linear':'ring');
    document.body.dataset.narrow=layout.root.width<240?'true':'false';
}
function openMenu(data){
    const interrupted=running.size>0;epoch++;render(data);origin=data.origin||origin;
    applyLayout(data.layout);
    awake=true;view='root';document.body.dataset.view=view;document.body.inert=false;
    $('root').inert=false;$('panel').inert=true;$('panel').hidden=true;$('error').hidden=true;
    $('ring').style.transformOrigin='50% 50%';
    revealRoot(!interrupted);
    if(data.initialGroup)showGroup(data.initialGroup);else $('groups').firstElementChild?.focus();
    // A hidden host may still carry its previous GPU texture. Hold this opening
    // at frame zero until the host acknowledges the newly composed document.
    presentation=data.generation;
    for(const r of running.values()){r.animation.pause();r.animation.currentTime=0;}
    // Resolve frame-zero styles now. Browser rAF can be throttled while its
    // native host is still transparent; the host supplies the paint boundary.
    getComputedStyle($('ring')).opacity;
    internal('presented',presentation);
}
function back(){
    if(!awake)return;
    if(view!=='detail'){send('close');return;}
    const ticket=++epoch;view='root';document.body.dataset.view=view;
    $('panel').inert=true;$('root').inert=false;
    motion($('panel'),{opacity:'0',transform:'scale(.94)'},120).then(()=>{
        if(ticket===epoch&&view==='root')$('panel').hidden=true;
    });
    revealRoot();(lastFocus||$('pet')).focus();
}
function panel(title,entries){
    if(!awake)return;
    epoch++;view='detail';document.body.dataset.view=view;
    lastFocus=document.activeElement;$('heading').textContent=title;$('entries').replaceChildren();
    for(const e of entries){
        const b=document.createElement('button');b.dataset.id=e.id;b.disabled=!e.enabled;
        const label=document.createElement('span');label.textContent=e.label;b.append(label);
        if(e.status){const hint=document.createElement('small');hint.textContent=e.status;b.append(hint);}
        b.addEventListener('click',()=>send(e.type||'feature',e.id));$('entries').append(b);
    }
    $('root').inert=true;$('panel').hidden=false;$('panel').inert=false;
    const r=lastFocus?.getBoundingClientRect(),p=$('panel').getBoundingClientRect();
    // Grow inside the reserved detail area so the transition never crosses the real character.
    if(!running.has($('panel'))){
        const x=r?Math.max(0,Math.min(p.width,r.left+r.width/2-p.left)):p.width/2;
        const y=r?Math.max(0,Math.min(p.height,r.top+r.height/2-p.top)):p.height/2;
        $('panel').style.transformOrigin=`${x}px ${y}px`;
    }
    motion($('panel'),{opacity:'1',transform:'none'},260,{opacity:'0',transform:'scale(.7)'});
    motion($('ring'),{opacity:'.18',transform:'scale(.94)'},180);
    for(const b of $('groups').children)motion(b,{opacity:'0',transform:'scale(.92)'},120);
    motion(document.querySelector('footer'),{opacity:'0',transform:'translateY(4px)'},120);
    $('back').focus();
}
function showGroup(id){
    if(!awake||view!=='root')return;
    const group=model?.groups.find(g=>g.id===id);if(!group)return;
    if(group.directFeatureId){send('feature',group.directFeatureId);return;}
    panel(group.label,group.entries);
}
function closeMenu(generation){
    const ticket=++epoch;awake=false;view='closed';document.body.dataset.view=view;document.body.inert=true;
    const all=[motion($('ring'),{opacity:'0',transform:folded($('ring'))},170),
        motion(document.querySelector('footer'),{opacity:'0',transform:'translateY(3px)'},100)];
    for(const b of $('groups').children)all.push(motion(b,{opacity:'0',transform:folded(b)},150));
    if(!$('panel').hidden)all.push(motion($('panel'),{opacity:'0',transform:'scale(.9)'},120));
    Promise.all(all).then(()=>{if(ticket===epoch&&!awake)internal('dismissed',generation);});
}
function sleep(){
    epoch++;awake=false;view='closed';stopMotion();document.body.inert=true;document.body.dataset.view=view;
    $('panel').hidden=true;for(const el of [$('ring'),...$('groups').children,document.querySelector('footer')])el.style.opacity='0';
}
$('back').append(icon('back'));$('close').append(icon('close'));$('palette').append(icon('palette'));
$('back').onclick=back;$('close').onclick=()=>send('close');$('settings').onclick=()=>send('settings');
$('pet').onclick=()=>panel('캐릭터',model.controls);
$('palette').onclick=()=>send('theme-next');
$('root').onpointermove=e=>{
    if(!awake||view!=='root')return;
    const r=$('ring').getBoundingClientRect();$('ring').style.setProperty('--mx',`${e.clientX-r.left}px`);$('ring').style.setProperty('--my',`${e.clientY-r.top}px`);
};
document.addEventListener('keydown',e=>{
    if(!awake)return;
    if(e.key==='Escape'){e.preventDefault();back();}
    if(['ArrowRight','ArrowLeft','ArrowUp','ArrowDown','Home','End'].includes(e.key)&&view==='root'){
        const buttons=[...$('groups').children],i=buttons.indexOf(document.activeElement);if(i<0)return;e.preventDefault();
        const next=e.key==='Home'?0:e.key==='End'?buttons.length-1:(i+(['ArrowLeft','ArrowUp'].includes(e.key)?-1:1)+buttons.length)%buttons.length;buttons[next].focus();
    }
});
window.chrome.webview.addEventListener('message',async e=>{
    const data=e.data;
    if(data.type==='model'){render(data);await document.fonts.ready;internal('prepared');}
    if(data.type==='open')openMenu(data);
    if(data.type==='reveal'&&awake&&data.generation===presentation){for(const r of running.values())r.animation.play();}
    if(data.type==='dismiss')closeMenu(data.generation);
    if(data.type==='sleep')sleep();
    if(data.type==='error'){$('error').textContent=data.message;$('error').hidden=false;}
});
internal('ready');

