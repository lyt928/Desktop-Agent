'use strict';
// Source primitives remain unchanged. UI roles are derived separately for the dark glass material.
const UI06Themes=(()=>{
  const palettes=[
    {id:'frost-navy',name:'프로스트 네이비',source:1,image:'825325409_18121092640929994_5518855645706002559_n.jpg',colors:[['Frost Navy','#071629'],['Deep Winter Blue','#17345C'],['Icy Steel','#9DB7D5'],['Frost Mist','#EAF4FF'],['Snow White','#FFFFFF']],base:0,secondary:1,ink:4,accent:2,tint:3},
    {id:'snow-pine',name:'스노 파인',source:2,image:'825325952_18121092664929994_1801618154558513918_n.jpg',colors:[['Pine Shadow','#12372A'],['Evergreen','#2F6B4F'],['Snow Sage','#BFD8C2'],['Pine Mist','#F3FAF4'],['Dark Wood','#3A2B22']],base:0,secondary:1,ink:3,accent:2,tint:4},
    {id:'winter-lavender',name:'윈터 라벤더',source:3,image:'825325497_18121092694929994_8319466099837639468_n.jpg',colors:[['Night Violet','#2B2540'],['Winter Lavender','#7C6BAE'],['Ice Lilac','#CFC8F8'],['Pale Violet','#F1EEFF'],['Snow White','#FFFFFF']],base:0,secondary:1,ink:4,accent:2,tint:3},
    {id:'nordic-wood',name:'노르딕 우드',source:4,image:'825325543_18121092718929994_6913911423552825103_n.jpg',colors:[['Nordic Charcoal','#1F2933'],['Fjord Gray','#6B7280'],['Cloud Gray','#D1D5DB'],['Snow Cream','#F7F7F2'],['Warm Wood','#A68A64']],base:0,secondary:1,ink:3,accent:4,tint:2},
    {id:'cranberry',name:'크랜베리',source:5,image:'825325300_18121092736929994_8277043078347015745_n.jpg',colors:[['Deep Cranberry','#7F1D1D'],['Winter Berry','#BE3A3A'],['Berry Snow','#F4D6D6'],['Warm Snow','#FFF8F2'],['Dark Cocoa','#2A1C1C']],base:4,secondary:0,ink:3,accent:2,tint:1},
    {id:'aurora-cyan',name:'오로라 시안',source:6,image:'825325330_18121092757929994_5241485244527335358_n.jpg',colors:[['Arctic Night','#020617'],['Deep Teal','#0F766E'],['Ice Cyan','#67E8F9'],['Frozen Blue','#E0F2FE'],['Frost White','#F8FAFC']],base:0,secondary:1,ink:4,accent:2,tint:3},
    {id:'cashmere',name:'캐시미어',source:7,image:'825325231_18121092793929994_3443902441193140478_n.jpg',colors:[['Cashmere Brown','#332821'],['Warm Taupe','#8C7562'],['Soft Cashmere','#D8C5AD'],['Cream Knit','#F8EFE3'],['Clean White','#FFFFFF']],base:0,secondary:1,ink:4,accent:2,tint:3},
    {id:'midnight-gold',name:'미드나이트 골드',source:8,image:'825325190_18121092811929994_6461077672266838489_n.jpg',colors:[['Midnight Black','#050816'],['Deep Navy','#111B3A'],['Antique Gold','#C9A84A'],['Pale Gold','#E7D39B'],['Soft Ivory','#F8F3E6']],base:0,secondary:1,ink:4,accent:2,tint:3}
  ];
  const rgb=hex=>hex.slice(1).match(/../g).map(n=>parseInt(n,16));
  const hex=values=>'#'+values.map(n=>Math.round(n).toString(16).padStart(2,'0')).join('');
  const mix=(a,b,t)=>hex(rgb(a).map((n,i)=>n+(rgb(b)[i]-n)*t));
  const alpha=(color,a)=>`rgba(${rgb(color).join(',')},${a})`;
  const luminance=color=>rgb(color).map(n=>{const c=n/255;return c<=.04045?c/12.92:((c+.055)/1.055)**2.4;}).reduce((sum,c,i)=>sum+c*[.2126,.7152,.0722][i],0);
  const contrast=(a,b)=>{const x=luminance(a),y=luminance(b);return (Math.max(x,y)+.05)/(Math.min(x,y)+.05);};
  const readable=(color,ink,background,minimum)=>{let result=color;for(let step=0;step<=100&&contrast(result,background)<minimum;step++)result=mix(color,ink,step/100);return result;};
  function tokens(palette){
    const c=palette.colors.map(entry=>entry[1]),ink=c[palette.ink];
    const base=palette.id==='cranberry'?mix(c[4],c[0],.28):c[palette.base];
    const solid=mix(base,c[palette.secondary],.12);
    // White behind 86% glass, the sheen and a hovered row is the brightest supported surface.
    const brightest=mix(mix(mix('#FFFFFF',base,.86),ink,.02),ink,.1);
    const accent=readable(c[palette.accent],ink,brightest,3.25);
    const accentText=readable(accent,ink,brightest,4.8);
    const muted=readable(mix(base,ink,.8),ink,brightest,4.8);
    const quiet=readable(mix(base,ink,.72),ink,brightest,4.6);
    const edge=readable(mix(base,ink,.45),ink,brightest,3.2);
    const accentInk=contrast(base,accent)>=contrast(ink,accent)?base:ink;
    return {
      '--ink':ink,'--muted':muted,'--quiet':quiet,'--accent':accent,'--accent-text':accentText,'--accent-ink':accentInk,
      '--surface':alpha(base,.86),'--solid':solid,'--field':alpha(mix(base,c[palette.tint],.035),.7),'--field-focus':alpha(base,.95),
      '--hover':alpha(ink,.07),'--hover-strong':alpha(ink,.1),'--solid-hover':mix(solid,ink,.07),
      '--edge':alpha(ink,.15),'--rule':alpha(ink,.1),'--control-edge':edge,'--focus':accentText,
      '--selection':alpha(accent,.28),'--selected':alpha(c[palette.secondary],.26),'--accent-soft':alpha(accent,.09),
      '--accent-hover':mix(accent,ink,.18),'--scrollbar':alpha(ink,.32),'--strike':alpha(quiet,.5),
      '--switch-off':mix(base,ink,.16),'--sheen':alpha(ink,.02),'--shade':alpha(base,.4),'--shade-light':alpha(base,.12),
      '--preview-field':alpha(base,.5),'--danger':'#ffb4ac','--shadow':`0 22px 60px -22px ${alpha(base,.58)}`
    };
  }
  return Object.freeze({palettes:Object.freeze(palettes),tokens,defaultId:'aurora-cyan',source:'https://www.instagram.com/p/DduJMHojbB4/'});
})();
if(typeof module!=='undefined'&&module.exports)module.exports=UI06Themes;
