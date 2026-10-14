(() => {
  const root=document.getElementById('t21-motion-preview');
  const {parts,packs,props}=globalThis.T21Assets, {sample,durations}=globalThis.T21Motion;
  const ns='http://www.w3.org/2000/svg', query=s=>root.querySelector(s);
  const status=query('[data-status]'), slider=query('[data-time-range]'), clock=query('[data-time]');
  const propPicker=query('[data-prop]'), minimal=query('[data-minimal]');
  const preference=window.matchMedia('(prefers-reduced-motion: reduce)');
  minimal.checked=preference.matches;
  let clip='sequence', position=0, prop='none', playing=false, raf=0, started=0, drawn=-1;
  const origin='t21-'+Math.random().toString(36).slice(2);
  const views=[];
  function el(tag,attrs={}){const e=document.createElementNS(ns,tag);for(const [k,v]of Object.entries(attrs))e.setAttribute(k,v);return e;}
  for(const container of root.querySelectorAll('[data-pack]')) {
    for(const scale of [1,2]) {
      const wrap=document.createElement('div');wrap.className='t21-view';
      const svg=el('svg',{viewBox:'0 0 96 132',width:96*scale,height:132*scale,role:'img','aria-label':packs[container.dataset.pack].label+' '+scale+'배','shape-rendering':'crispEdges'});
      const art=el('g',{'data-art':''});svg.append(art);
      const label=document.createElement('span');label.className='text-small text-muted';label.textContent=scale===1?'기준 크기':'2배';
      wrap.append(svg,label);container.append(wrap);views.push({art,pack:packs[container.dataset.pack]});
    }
  }
  function pointFor(point,kind,pack,pose){
    let [x,y]=point;
    const [bx,by]=pack.bodyScale,[hx,hy]=pack.headScale;
    if(['head','eye'].includes(kind)) {
      x=52+(x-52)*hx+pose.headX;y=82+(59-82)*by+(y-59)*hy+pose.headY;
    } else if(kind==='frontFoot'||kind==='backFoot') {
      const front=kind==='frontFoot';x+=(front?-1:1)*pack.feetSpread+(front?pose.frontX:pose.backX);y+=front?pose.frontY:pose.backY;
    } else {
      x=53+(x-53)*bx;y=82+(y-82)*by;
      if(kind==='wing'||kind==='holdingWing'){x+=pose.wingX;y+=pose.wingY;}
    }
    if(!kind.includes('Foot')){y=82+(y-82)*pose.squash+pose.bob;x+=pose.lean*(82-y)/62;}
    return [Math.round(x+pose.x),Math.round(y+30+pose.y)];
  }
  function draw(view,pose){
    const {art,pack}=view;const nodes=[];
    function addShape(shape,map){
      const points=shape.points.map(map);
      const d=points.map(([x,y],i)=>(i?'L':'M')+x+' '+y).join(' ')+'Z';
      nodes.push(el('path',{d,fill:shape.fill,stroke:shape.stroke||'none','stroke-width':shape.stroke?2:0,'stroke-linejoin':'miter'}));
    }
    function part(name){for(const shape of parts[name])addShape(shape,p=>pointFor(p,name,pack,pose));}
    part('backFoot');part('frontFoot');part('body');
    // The neck overlap is behind the head; it prevents a seam on extension.
    part('neck');part('head');
    if(pose.blink){
      const [x,y]=pointFor([55,39],'head',pack,pose);
      nodes.push(el('rect',{x,y,width:Math.round(4*pack.headScale[0]),height:1,fill:'#272D34'}));
    }else part('eye');
    if(props[prop]){
      const item=props[prop];
      const [gx,gy]=pointFor(pack.grip,'body',pack,pose);
      for(const shape of item.shapes)addShape(shape,([x,y])=>[Math.round(x+gx-item.anchor[0]),Math.round(y+gy-item.anchor[1])]);
      part('holdingWing');
    }else part('wing');
    art.replaceChildren(...nodes);
  }
  function render(){
    const pose=sample(clip,position);
    views.forEach(v=>draw(v,pose));
    slider.max=durations[clip]||6600;slider.value=position;
    clock.textContent=(position/1000).toFixed(1)+' / '+((durations[clip]||6600)/1000).toFixed(1)+'초';
    root.dataset.clip=clip;root.dataset.position=String(position);root.dataset.prop=prop;root.dataset.playing=String(playing);
    if(!playing)status.textContent=pose.phase+(minimal.checked?' · 동작 줄이기':'')+' · '+(props[prop]?.label||'소품 없음');
  }
  function remember(){
    if(window.openai?.setWidgetState)window.openai.setWidgetState({modelContent:{motion:clip,prop,positionMs:Math.round(position)},privateContent:{clip,prop,position,minimal:minimal.checked,origin}}).catch(()=>{});
  }
  function halt(){playing=false;cancelAnimationFrame(raf);raf=0;}
  function tick(now){
    if(!playing)return;
    position=Math.min(durations[clip],now-started);
    if(position-drawn>=83||position===durations[clip]){render();drawn=position;}
    if(position>=durations[clip]){halt();render();remember();return;}
    raf=requestAnimationFrame(tick);
  }
  function play(name){
    halt();clip=name;position=0;drawn=-100;
    if(name==='idle'||minimal.checked){position=minimal.checked?(durations[name]||0):0;render();remember();return;}
    playing=true;started=performance.now();render();status.textContent=({sequence:'전체 흐름',walk:'걷기',lift:'들기',land:'착지'})[name]+' 재생 중';
    raf=requestAnimationFrame(tick);remember();
  }
  root.querySelectorAll('[data-play]').forEach(b=>b.addEventListener('click',()=>play(b.dataset.play)));
  propPicker.addEventListener('change',()=>{prop=propPicker.value;render();remember();});
  slider.addEventListener('input',()=>{halt();if(clip==='idle')clip='sequence';position=Number(slider.value);render();});
  slider.addEventListener('change',remember);
  minimal.addEventListener('change',()=>{halt();render();remember();});
  preference.addEventListener('change',()=>{minimal.checked=preference.matches;halt();render();});
  document.addEventListener('visibilitychange',()=>{if(document.hidden){halt();render();}});
  function restore(saved){
    const s=saved?.privateContent;if(!s||s.origin===origin)return;
    halt();clip=Object.hasOwn(durations,s.clip)?s.clip:'sequence';prop=Object.hasOwn(props,s.prop)?s.prop:'none';
    position=Math.max(0,Math.min(Number(s.position)||0,durations[clip]||0));
    minimal.checked=preference.matches||s.minimal===true;propPicker.value=prop;render();
  }
  render();restore(window.openai?.widgetState);
  window.addEventListener('openai:set_globals',e=>{if(e.detail?.globals?.widgetState)restore(e.detail.globals.widgetState);});
})();
