'use strict';
// The native appearance store is the only source of a persisted theme.
window.chrome?.webview?.addEventListener('message',e=>{
  const m=e.data;if(m.type!=='app-theme'||!m.tokens)return;
  const root=document.documentElement;
  for(const [key,value] of Object.entries(m.tokens))root.style.setProperty('--ui-'+key.slice(2),value);
  root.dataset.theme=m.id;root.dataset.dark=m.dark?'true':'false';root.dataset.glass=m.glass===false?'false':'true';root.dataset.motion=m.reduced?'reduced':'full';root.dataset.contrast=m.highContrast?'high':'normal';
  root.style.colorScheme=m.highContrast?'normal':m.dark?'dark':'light';
  const cycle=document.getElementById('palette');
  if(cycle){cycle.title=m.name;cycle.setAttribute('aria-label',`테마: ${m.name} · 다음 테마`);}
});
document.fonts.ready.then(()=>window.chrome?.webview?.postMessage({type:'appearance-ready'}));
