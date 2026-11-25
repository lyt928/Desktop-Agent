'use strict';
const $=id=>document.getElementById(id);
const send=(type,extra={})=>window.chrome.webview.postMessage({type,...extra});
let model,selected='all',limit=6,scrollBeforeSettings=0,editing=false;
function text(tag,value,className){const e=document.createElement(tag);e.textContent=value;if(className)e.className=className;return e;}
function category(code){return model.categories.find(c=>c.code===code)?.label||code;}
function date(value){return new Intl.DateTimeFormat('ko-KR',{month:'short',day:'numeric',hour:'2-digit',minute:'2-digit'}).format(new Date(value));}
function rememberReadingFocus(){
 const active=document.activeElement;
 for(const [container,key] of [['tabs','category'],['cards','id']]){
  if($(container).contains(active))return {container,key,id:active.dataset[key],index:[...$(container).children].indexOf(active)};
 }
 return null;
}
function restoreReadingFocus(mark){
 if(!mark||editing)return;
 const items=[...$(mark.container).children].filter(e=>!e.disabled&&!e.hidden);
 const target=items.find(e=>e.dataset[mark.key]===mark.id)||items[Math.min(mark.index,items.length-1)]||$('tabs').querySelector('[aria-pressed=true]')||$('settings');
 target?.focus({preventScroll:true});
}
function renderCards(){
  const available=model.articles.filter(a=>selected==='all'||a.categories.includes(selected));
  $('cards').replaceChildren();
  for(const article of available.slice(0,limit)){
    const card=document.createElement('button');card.type='button';card.className='article';card.dataset.id=article.id;
    card.title=article.title;card.setAttribute('aria-label',`${article.title} · ${article.source} · 원문 열기`);
    card.onclick=()=>send('open',{id:article.id});
    if(model.preferences.thumbnails){
      const thumb=text('div','','thumbnail'),placeholder=text('span','이미지 없음');thumb.append(placeholder);
      if(article.image){const img=document.createElement('img');img.alt='';img.referrerPolicy='no-referrer';img.hidden=true;
        img.onload=()=>{img.hidden=false;placeholder.hidden=true;};img.onerror=()=>{img.hidden=true;placeholder.hidden=false;};img.src=article.image;thumb.append(img);}
      card.append(thumb);
    }
    const copy=text('div','','article-copy');copy.append(text('h2',article.title,'article-title'));
    const meta=text('div','','article-meta');meta.append(text('span',article.source),text('span',date(article.publishedAt)),text('span',article.categories.map(category).join(' · '),'category'));
    copy.append(meta);card.append(copy);$('cards').append(card);
  }
  $('empty').hidden=available.length>0;
  $('more').hidden=available.length<=limit||limit>=10;
}
function render(){
  const focused=rememberReadingFocus();
  $('refresh').disabled=model.busy;$('refresh').textContent=model.busy?'불러오는 중…':'새로고침';
  $('updated').textContent=model.updated?`마지막 수집 ${date(model.updated)}${model.stale?' · 이전 수집 결과':''}`:'아직 수집된 뉴스가 없습니다.';
  $('status').textContent=model.message==='재시도 대기 중입니다. 이전 수집 결과를 표시합니다.'?'':model.message;$('status').dataset.stale=String(model.stale);
  if(selected!=='all'&&!model.preferences.categories.includes(selected)){selected='all';limit=6;}
  $('tabs').replaceChildren();
  for(const item of [{code:'all',label:'전체'},...model.categories.filter(c=>model.preferences.categories.includes(c.code))]){
    const b=text('button',item.label);b.type='button';b.dataset.category=item.code;b.setAttribute('aria-pressed',String(selected===item.code));
    b.onclick=()=>{selected=item.code;limit=6;render();$('tabs').querySelectorAll('button').forEach(x=>{if(x.textContent===item.label)x.focus();});};$('tabs').append(b);
  }
  renderCards();document.body.dataset.ready='true';restoreReadingFocus(focused);
}
function showSettings(){
  if(!model)return;editing=true;scrollBeforeSettings=window.scrollY;
  $('choices').replaceChildren();
  for(const item of model.categories){const label=text('label',''),input=document.createElement('input');input.type='checkbox';input.value=item.code;input.checked=model.preferences.categories.includes(item.code);label.append(input,document.createTextNode(' '+item.label));$('choices').append(label);}
  for(const [id,items,value] of [['country',model.countries,model.preferences.country],['language',model.languages,model.preferences.language]]){
    $(id).replaceChildren();for(const item of items){const option=text('option',item.label);option.value=item.code;$(id).append(option);}$(id).value=value;
  }
  $('mode').value=model.preferences.refreshMode;$('notifications').checked=model.preferences.notifications;$('thumbnails').checked=model.preferences.thumbnails;
  $('form-error').textContent='';$('reading').hidden=true;$('preferences').hidden=false;window.scrollTo(0,0);$('back').focus();
}
function back(){editing=false;$('preferences').hidden=true;$('reading').hidden=false;window.scrollTo(0,scrollBeforeSettings);$('settings').focus();}
$('settings').onclick=showSettings;$('back').onclick=back;$('refresh').onclick=()=>send('refresh');
$('more').onclick=()=>{const count=$('cards').children.length;limit=10;renderCards();$('cards').children[count]?.focus();};
$('form').onsubmit=e=>{e.preventDefault();const categories=[...$('choices').querySelectorAll('input:checked')].map(x=>x.value);
  if(!categories.length){$('form-error').textContent='관심 분야를 1개 이상 선택하세요.';return;}
  $('save').disabled=true;send('save',{preferences:{categories,country:$('country').value,language:$('language').value,refreshMode:$('mode').value,notifications:$('notifications').checked,thumbnails:$('thumbnails').checked}});
};
document.addEventListener('keydown',e=>{if(e.key==='Escape'&&editing){e.preventDefault();back();}});
window.chrome.webview.addEventListener('message',e=>{
  const data=e.data;
  if(data.type==='model'){model=data;render();}
  if(data.type==='show-settings'&&!editing)showSettings();
  if(data.type==='saved'){$('save').disabled=false;if(data.ok)back();else $('form-error').textContent=model?.message||'설정을 저장하지 못했습니다.';}
  if(data.type==='error'){$('save').disabled=false;(editing?$('form-error'):$('status')).textContent=data.message;}
});
send('ready');
