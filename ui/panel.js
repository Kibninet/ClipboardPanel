(() => {
 const root = document.querySelector('#tidal-clip');
 const q = s => root.querySelector(s);
 const bridge = window.chrome.webview;
 const send = (type, fields = {}) => bridge.postMessage({type, ...fields});
 const dateButton = q('.date'), picker = q('.wheel'), rail = q('.rail'), marks = q('.marks');
 const main = q('main'), search = q('input'), desk = q('.desk'), draft = q('textarea'), result = q('.result');
 const details = new Map();
 const dateFormat = new Intl.DateTimeFormat('sv-SE');
 const timeFormat = new Intl.DateTimeFormat('zh-CN', {hour:'2-digit', minute:'2-digit', hourCycle:'h23'});
 let pageSize = 6;
 let state = {records:[], pinned:false}, records = [], list = [], dates = [], dateSlots = [];
 let day = dateFormat.format(new Date()), selected = '', tab = 'recent', page = 0, datePage = 0, wheelOpen = false;
 let requestedDetail = '', editPending = '', translation = 0, queryTimer, appliedQuery = '';
 let draftId = '';
 let pasteSystemClipboard = false;
 const drafts = new Map();
 const clamp = (n,a,b) => Math.max(a,Math.min(b,n));
 const icon = name => icons[name].replace('<svg','<svg aria-hidden="true"');
 const applyControls=installControls(root,send,icon);
 const localDay = r => r.day ??= dateFormat.format(new Date(r.copied));
 const current = () => list.find(r => r.id === selected);
 const optics = createOptics(root, rail, marks, () => ({list,dateSlots}));
 const aimRail = optics.movingGlass(q('.lens'),'rail');
 const dayLens = document.createElement('canvas');
 dayLens.className = 'daylens'; dayLens.setAttribute('aria-hidden','true');
 const aimDay = optics.movingGlass(dayLens,'date');
 const accessibleKind = {TXT:'文本',IMG:'图片',URL:'链接'};
 applyGlass(root);
 function sizePreview(frame,w,h) {
  frame.style.aspectRatio=w+'/'+h;
  frame.style.width='min(100%, '+(148*w/h)+'px)';
 }

 // Only trim narrow, solid black capture margins in the thumbnail. The stored PNG stays intact.
 function fitPreview(image,frame) {
  const w=image.naturalWidth,h=image.naturalHeight;
  if(w<64||h<64)return;
  const canvas=document.createElement('canvas');
  const ctx=canvas.getContext('2d',{willReadFrequently:true});
  function edge(vertical,reverse){
   const length=vertical?w:h;
   const depth=Math.min(48,Math.floor(length*.045));
   canvas.width=depth+1;canvas.height=64;
   ctx.resetTransform();
   if(!vertical)ctx.setTransform(0,1,1,0,0,0);
   const origin=reverse?length-depth-1:0;
   if(vertical)ctx.drawImage(image,origin,0,depth+1,h,0,0,depth+1,64);
   else ctx.drawImage(image,0,origin,w,depth+1,0,0,64,depth+1);
   const pixels=ctx.getImageData(0,0,depth+1,64).data;
   for(let col=0;col<=depth;col++){
    let black=0;
    for(let row=0;row<64;row++){
     const index=(row*(depth+1)+(reverse?depth-col:col))*4;
     if(pixels[index+3]===255&&Math.max(pixels[index],pixels[index+1],pixels[index+2])<=3)black++;
    }
    // Move one source pixel inside the edge so bilinear scaling cannot reintroduce a seam.
    if(black<64)return col>=2 && black<12 ? col+1 : 0;
   }
   return 0;
  }
  const left=edge(true,false),right=edge(true,true),top=edge(false,false),bottom=edge(false,true);
  if(!(left||right||top||bottom))return;
  const width=w-left-right,height=h-top-bottom;
  sizePreview(frame,width,height);
  image.style.width=w/width*100+'%';
  image.style.transform='translate('+(-left/w*100)+'%,'+(-top/h*100)+'%)';
 }

 function button(name, description, action) {
  const b = document.createElement('button');
  b.type = 'button';
  b.innerHTML = icon(name);
  b.setAttribute('aria-label',description);
  b.title = description;
  b.onclick = action;
  return b;
 }
 function status(text = '') {
  const n = q('.receipt');
  n.hidden = !text;
  n.textContent = text;
 }
 let previousLayout='',openDown=false;
 const reduceMotion=matchMedia('(prefers-reduced-motion: reduce)');
 const article=q('article'),body=q('.body'),receipt=q('.receipt');
 let available=0,preferredHeight=0;
 function fitPanel(){
  if(!available)return;
  // The transparent calendar strip counts toward the native window limit.
  // Measure editor, translation and footer together, preserving the user's
  // preferred list height when those transient controls disappear again.
  const notice=receipt.hidden?0:receipt.offsetHeight+8;
  // On short displays allow scrolling inside the editor, never the footer.
  const chrome=article.offsetHeight-body.offsetHeight-desk.offsetHeight-notice;
  const spare=available-210-chrome-8;
  receipt.style.maxHeight=Math.min(110,Math.max(26,spare-(desk.hidden?8:90)))+'px';
  desk.style.maxHeight=Math.max(54,spare-(receipt.hidden?0:receipt.offsetHeight+8))+'px';
  const fixed=article.offsetHeight-body.offsetHeight;
  const budget=Math.max(210,available-fixed-8);
  const height=Math.min(preferredHeight||348,budget);
  const count=clamp(Math.floor((height-132)/36),2,16);
  if(preferredHeight)body.style.setProperty('--list-height',height+'px');
  else body.style.removeProperty('--list-height');
  body.style.maxHeight=budget+'px';
  if(count!==pageSize){
   pageSize=count;
   page=Math.floor(Math.max(0,records.findIndex(r=>r.id===selected))/pageSize);
   if(wheelOpen)previewRows=Math.min(previewRows,pageSize);
   render();
  }
  const reserve=height+fixed+132<=available?132:0;
  root.style.paddingTop=reserve+'px';
  if(!reserve)openDown=true;
 }
 function syncSize(animate=false) {
  fitPanel();
  const rect=picker.getBoundingClientRect();
  const layout={folded:root.classList.contains('folded'),width:root.offsetWidth,height:root.getBoundingClientRect().height, head:q('article').offsetTop,expanded:wheelOpen,reduceMotion:reduceMotion.matches,
   x:rect.x,y:rect.y,w:rect.width,h:rect.height};
  const key=JSON.stringify(layout);
  if(key!==previousLayout){previousLayout=key;send('size',{...layout,animate:animate===true&&!reduceMotion.matches});}
 }
 const layoutObserver=new ResizeObserver(()=>syncSize());
 for(const el of [root,desk,receipt])layoutObserver.observe(el);
 new ResizeObserver(()=>reposition()).observe(rail);
 function updatePaste() {
  const paste = q('.paste');
  paste.disabled = desk.hidden ? !current() && !pasteSystemClipboard : !draft.value.length;
  const label = root.dataset.mode==='resident' ? (desk.hidden?'复制所选内容':'复制草稿')
    : desk.hidden ? pasteSystemClipboard ? '粘贴系统剪贴板' : '粘贴所选内容' : '粘贴草稿';
  paste.setAttribute('aria-label',label);
  paste.title = label;
 }
 function getDetails(id) {
  if (!id || details.has(id) || requestedDetail === id) return;
  requestedDetail = id;
  send('details',{id});
 }
 function reposition(y) {
  rail.hidden = !current();
  if (rail.hidden) return;
  const node = [...marks.children].find(n => n.dataset.id === selected);
  if (node) aimRail(y ?? (node.offsetTop+node.offsetHeight/2));
 }
 function switchTo(id, focus = false, y) {
  if (id !== selected || pasteSystemClipboard) { selected = id; pasteSystemClipboard=false;status();render(); }
  if (focus) [...marks.children].find(n => n.dataset.id === id)?.focus();
  if (y !== undefined) reposition(y);
 }
 let hoverDay='',previewTimer=0,previewRows=0,hoverY;
 function renderDates(y) {
  if (!dates.length) return;
  dateButton.setAttribute('aria-label','选择日期，'+day);
  dateButton.disabled = tab === 'saved' || !!appliedQuery;
  dateButton.setAttribute('aria-expanded',String(wheelOpen));
  if (wheelOpen) {
   dateSlots = dates.slice(Math.max(0,dates.length-(datePage+1)*5),dates.length-datePage*5);
   if(picker.classList.contains('down'))dateSlots.reverse();
  } else {
   dateSlots = [day];
  }
  const key = dateSlots.join(',');
  const changed=picker.dataset.key!==key;
  if (changed) {
   picker.dataset.key = key;
   picker.replaceChildren(...dateSlots.map(date => {
    const b = document.createElement('button');
    b.textContent = date.slice(-2);
    b.title = date;
    b.setAttribute('aria-label',date);
    b.onclick = () => setWheel(false,date);
    return b;
   }), dayLens);
  }
  const index = Math.max(0,dateSlots.indexOf(day));
  const center = 18.5+index*37;
  if(!wheelOpen)optics.paintGlass(dateButton.querySelector('canvas'),'date',center);
  [...picker.querySelectorAll('button')].forEach((b,i) => b.setAttribute('aria-pressed',dateSlots[i]===day));
  if (wheelOpen) aimDay(y ?? hoverY ?? center,changed);
 }
 function cancelPreview(){
  clearTimeout(previewTimer);
  previewTimer=0;hoverDay='';hoverY=undefined;
 }
 function setWheel(show,chosen=hoverDay) {
  if(show===wheelOpen)return;
  if (show && dateButton.disabled) return;
  cancelPreview();
  const truncated=wheelOpen && list.length<Math.min(pageSize,records.length-page*pageSize);
  wheelOpen = show;
  if (show) {
   picker.classList.toggle('down',openDown);
   const height=body.offsetHeight;
   previewRows=clamp(Math.floor((height-132)/36),2,pageSize);
   body.style.setProperty('--browse-height',height+'px');
   datePage=pageForDay();
  } else body.style.removeProperty('--browse-height');
  picker.hidden = !show;
  if(!show&&chosen&&chosen!==day){
   day=chosen;page=0;pasteSystemClipboard=false;render();
  }else if(!show&&truncated)render();
  else renderDates();
  syncSize();
 }
 function entry(r) {
  const row = document.createElement('div');
  row.className = 'row';
  const active = r.id === selected;
  const head = document.createElement('div');
  head.className = 'rowhead';
  const label = document.createElement('button');
  label.className = 'summary';
  const time=timeFormat.format(new Date(r.copied));
  label.textContent = r.title || '空白文本';
  label.title = accessibleKind[r.kind]+' · '+time;
  if(!active && r.kind==='IMG'){
   const thumb=document.createElement('img');
   thumb.className='thumb';
   thumb.alt='';
   thumb.decoding='async';
   thumb.loading='lazy';
   thumb.src='https://clip-images.local/'+r.id+'.png';
   label.prepend(thumb);
  }
  label.setAttribute('aria-pressed',active);
  label.onclick = () => switchTo(r.id);
  head.append(label);
  row.append(head);
  if (!active) return row;
  row.classList.add('selected');
  label.hidden=true;
  const meta = document.createElement('div');
  meta.className = 'meta';
  if (r.kind !== 'IMG') meta.append(button('pencil','编辑',() => openDraft(r.id)));
  const bookmark = button('bookmark',r.saved ? '移除书签' : '加入书签',() => send('bookmark',{id:r.id}));
  bookmark.setAttribute('aria-pressed',r.saved);
  bookmark.title+=' · '+time+' · 近 7 天粘贴 '+r.uses+' 次 · 关联指数 '+Math.min(99,r.uses*7+r.days*9);
  meta.append(bookmark);
  head.append(meta);
  const detail = document.createElement('div');
  detail.className = 'detail';
  if (r.kind === 'IMG') {
   const frame=document.createElement('div');
   frame.className='picture';
   sizePreview(frame,r.width,r.height);
   frame.title=r.title+' · '+time;
   const image = document.createElement('img');
   image.crossOrigin='anonymous';
   image.onload=()=>{
    if(!image.isConnected)return;
    try{fitPreview(image,frame);}catch(error){if(error.name!=='SecurityError')throw error;}
   };
   image.onerror=()=>{
    if(image.hasAttribute('crossorigin')){image.removeAttribute('crossorigin');image.src='https://clip-images.local/'+r.id+'.png';}
    else frame.replaceWith(document.createTextNode('图片暂时无法预览'));
   };
   image.src = 'https://clip-images.local/'+r.id+'.png';
   image.alt = '剪贴图片，'+r.title;
   frame.append(image);
   detail.append(frame);
  } else {
   const p = document.createElement('p');
   p.title=time;
   p.textContent = details.get(r.id) ?? r.title;
   detail.append(p);
   getDetails(r.id);
  }
  row.append(detail);
  return row;
 }
 function render(railY, dateY) {
  const now=new Date();
  const today = dateFormat.format(now);
  const recentDays=Array.from({length:5},(_,i)=>dateFormat.format(new Date(now.getFullYear(),now.getMonth(),now.getDate()-i)));
  dates = [...new Set([...recentDays,...state.records.map(localDay)])].sort();
  if (!dates.includes(day)) day=today;
  records = state.records.filter(r =>
   (tab === 'saved' ? r.saved : !!appliedQuery || localDay(r) === day) && (!appliedQuery || r.matches));
  if (tab === 'saved') records.sort((a,b) => (b.lastUsed??b.copied).localeCompare(a.lastUsed??a.copied));
  page = clamp(page,0,Math.max(0,Math.ceil(records.length/pageSize)-1));
  list = records.slice(page*pageSize,page*pageSize+(wheelOpen?previewRows:pageSize));
  main.parentElement.style.setProperty('--rows',list.length);
  if (!current() && !pasteSystemClipboard) selected=list[0]?.id ?? '';
  renderDates(dateY);
  const key = list.map(r=>r.id).join(',');
  if (marks.dataset.key !== key) {
   marks.dataset.key = key;
   marks.replaceChildren(...list.map(r => {
    const n = document.createElement('button');
    n.className = 'node';
    n.dataset.id = r.id;
    n.style.setProperty('--type','var(--dot-'+r.kind+')');
    n.setAttribute('aria-label',accessibleKind[r.kind]+'，'+r.title);
    n.onclick = () => switchTo(r.id,true);
    return n;
   }));
  }
  [...marks.children].forEach(n=>n.setAttribute('aria-pressed',n.dataset.id===selected));
  if (list.length) main.replaceChildren(...list.map(entry));
  else {
   const empty = document.createElement('p');
   empty.className = 'empty';
   empty.textContent = pasteSystemClipboard ? '可直接粘贴' : appliedQuery ? '无结果' : tab === 'saved' ? '暂无书签' : '暂无记录';
   main.replaceChildren(empty);
  }
  root.querySelectorAll('[data-tab]').forEach(b=>b.setAttribute('aria-pressed',b.dataset.tab===tab));
  reposition(railY);
  updatePaste();
 }
 function scrub(e) {
  if (!list.length) return;
  const centers = [...marks.children].map(n => n.offsetTop+n.offsetHeight/2);
  const y = clamp(e.clientY-rail.getBoundingClientRect().top,centers[0],centers.at(-1));
  let best = 0;
  centers.forEach((v,i)=>{if(Math.abs(v-y)<Math.abs(centers[best]-y))best=i});
  switchTo(list[best].id,false,y);
 }
 rail.onpointermove = e => {
  if(e.isTrusted && !(e.movementX || e.movementY) && e.pointerType==='mouse')return;
  if(e.pointerType==='mouse'||rail.hasPointerCapture(e.pointerId))scrub(e);
 };
 rail.onpointerdown = e => { if(e.pointerType!=='mouse'){rail.setPointerCapture(e.pointerId);scrub(e);} };
 rail.onpointerup = () => reposition();
 rail.onpointerleave = () => reposition();
 function previewDay(){
  previewTimer=0;
  if(!wheelOpen||!hoverDay||hoverDay===day)return;
  day=hoverDay;page=0;pasteSystemClipboard=false;
  render();
 }
 function scrubDay(e) {
  if(!wheelOpen)return;
  if(e.isTrusted && !(e.movementX || e.movementY) && e.pointerType==='mouse')return;
  const y=clamp(e.clientY-picker.getBoundingClientRect().top,18.5,18.5+(dateSlots.length-1)*37);
  const i=Math.round((y-18.5)/37);
  hoverY=y;
  aimDay(y);
  if(hoverDay===dateSlots[i])return;
  hoverDay=dateSlots[i];
  [...picker.querySelectorAll('button')].forEach((b,n)=>b.setAttribute('aria-pressed',n===i));
  clearTimeout(previewTimer);
  if(hoverDay!==day)previewTimer=setTimeout(previewDay,48);
 }
 picker.onpointermove = scrubDay;
 picker.onpointerdown = e => { if(e.pointerType!=='mouse')picker.setPointerCapture(e.pointerId); };
 picker.onpointerup = e => { if(e.pointerType!=='mouse'){scrubDay(e);setWheel(false);} };
 picker.onpointerleave = () => {
  if(!wheelOpen)return;
  hoverY=undefined;
  clearTimeout(previewTimer);previewDay();renderDates();
 };
 picker.onwheel = e => {
  e.preventDefault();
  const p=clamp(datePage+Math.sign(e.deltaY),0,Math.ceil(dates.length/5)-1);
   if(p!==datePage){cancelPreview();datePage=p;day=dates[dates.length-1-p*5];page=0;pasteSystemClipboard=false;render();}
 };
 dateButton.onclick = () => setWheel(!wheelOpen);
 function pageForDay(){return Math.floor(Math.max(0,dates.length-1-dates.indexOf(day))/5);}
 root.addEventListener('pointerdown',e=>{
  send('interact');
  if(e.target.closest('.search,textarea')&&!e.defaultPrevented)send('activate');
  if(wheelOpen&&!e.target.closest('.datewrap'))setWheel(false);
 });
 function changePage(delta) {
  const next=clamp(page+delta,0,Math.max(0,Math.ceil(records.length/pageSize)-1));
  if(next!==page){page=next;render();}
 }
 rail.onwheel = e => { e.preventDefault(); changePage(Math.sign(e.deltaY)); };
 main.onwheel = e => {
  const body=e.target.closest('.detail p');
  if(body && body.scrollHeight>body.clientHeight)return;
  if(records.length>pageSize){e.preventDefault();changePage(Math.sign(e.deltaY));}
 };
 function openDraft(id) {
  if(!details.has(id)){editPending=id;getDetails(id);return;}
  if(draftId)drafts.set(draftId,draft.value);
  draftId=id;
  draft.value=drafts.get(id)??details.get(id);
  desk.hidden=false;
  result.replaceChildren();
  translation++;
  updatePaste();
  send('activate');
  draft.focus({preventScroll:true});
 }
 const closeDraft=() => { if(draftId)drafts.set(draftId,draft.value);desk.hidden=true;editPending='';translation++;updatePaste(); };
 q('.close').onclick=closeDraft;
 draft.oninput=()=>{translation++;result.replaceChildren();updatePaste();};
 const selection=()=>({lo:draft.selectionStart,hi:draft.selectionEnd,text:draft.value.slice(draft.selectionStart,draft.selectionEnd)||draft.value});
 q('[data-action=translate]').onclick=()=>{
  const snapshot=selection();
  if(!snapshot.text.trim())return;
  result.textContent='翻译中…';
  q('.result').snapshot=snapshot;
  send('translate',{text:snapshot.text,request:String(++translation)});
 };
 q('[data-action=search]').onclick=()=>send('search',{text:selection().text});
 q('[data-action=insert]').onclick=()=>{
  const r=current();
  if(r?.kind==='IMG'||!r)return;
  if(details.has(r.id)){draft.setRangeText(details.get(r.id),draft.selectionStart,draft.selectionEnd,'end');draft.oninput();draft.focus();}
 };
 function paste(){
  if(desk.hidden){if(pasteSystemClipboard)send('paste-current');else if(current())send('paste',{id:selected});}
  else if(draft.value)send('paste',{text:draft.value});
 }
 q('.paste').onclick=paste;
 search.addEventListener('focus',()=>{if(root.classList.contains('folded'))send('activate');});
 search.addEventListener('click',e=>{if(!e.detail&&root.classList.contains('folded'))send('activate');});
  root.querySelectorAll('[data-tab]').forEach(b=>b.onclick=()=>{tab=b.dataset.tab;page=0;pasteSystemClipboard=false;setWheel(false);render();});
 search.oninput=()=>{
  clearTimeout(queryTimer);
  pasteSystemClipboard=false;
  queryTimer=setTimeout(()=>{queryTimer=0;page=0;setWheel(false);send('filter',{text:search.value});},90);
 };
 root.addEventListener('keydown',e=>{
  send('interact');
  if(e.key==='Escape'){e.preventDefault();if(wheelOpen)setWheel(false);else if(!desk.hidden)closeDraft();else send('close');return;}
  if(e.isComposing)return;
  if(e.target===search && desk.hidden && !queryTimer && appliedQuery===search.value.trim()){
   if(e.key==='Enter'){e.preventDefault();paste();return;}
   if(e.key==='ArrowDown'||e.key==='ArrowUp'){
    e.preventDefault();
    const next=records[clamp(records.indexOf(current())+(e.key==='ArrowDown'?1:-1),0,records.length-1)];
    if(next){page=Math.floor(records.indexOf(next)/pageSize);switchTo(next.id);}
    return;
   }
  }
  if(e.target.matches('textarea,input'))return;
  if(e.key==='Enter'&&(!e.target.matches('button')||e.target.matches('.node,.summary'))){e.preventDefault();paste();return;}
  if(!['ArrowUp','ArrowDown','PageUp','PageDown'].includes(e.key))return;
  e.preventDefault();
  const delta=e.key.endsWith('Up')?-1:1;
  if(wheelOpen){cancelPreview();day=dates[clamp(dates.indexOf(day)+delta,0,dates.length-1)];datePage=pageForDay();page=0;pasteSystemClipboard=false;render();return;}
  const index=records.findIndex(r=>r.id===selected);
  const next=records[clamp(index+delta*(e.key.startsWith('Page')?pageSize:1),0,records.length-1)];
  if(next){page=Math.floor(records.indexOf(next)/pageSize);switchTo(next.id,true);}
 });
 bridge.addEventListener('message',({data:{type,data}})=>{
  if(type==='calendar-placement'){openDown=data.down;return;}
  if(type==='settings'){
   const animate=!data.instant && data.folded!==root.classList.contains('folded');
   if(data.folded&&!root.classList.contains('folded')){
    setWheel(false);
    if(!desk.hidden)closeDraft();
    clearTimeout(queryTimer);queryTimer=0;
    search.value='';status();
    document.activeElement?.blur();
   }
   applyControls(data);
   if(data.instant)previousLayout='';
   available=data.available;
   preferredHeight=data.listHeight;
   updatePaste();
   reposition();
   syncSize(animate);
   return;
  }
  if(type==='panel-key'){
   const keys={13:'Enter',27:'Escape',33:'PageUp',34:'PageDown',38:'ArrowUp',40:'ArrowDown'};
   if(keys[data.key])root.dispatchEvent(new KeyboardEvent('keydown',{key:keys[data.key]}));
   return;
  }
  if(type==='layout'){previousLayout='';syncSize();return;}
  if(type==='state'){
   const priorPinned=state.pinned;
   state={...state,...data};
   if(data.records){
    const valid=new Set(data.records.map(r=>r.id));
    for(const cache of [details,drafts])for(const id of cache.keys())if(!valid.has(id))cache.delete(id);
   }
   appliedQuery=data.query??'';
   if(data.open){
    setWheel(false,'');
    clearTimeout(queryTimer);
    queryTimer=0;
    const previousSelection=selected;
    const sameView=tab==='recent'&&!search.value&&page===0&&!wheelOpen&&desk.hidden&&pasteSystemClipboard===!!data.nativeClipboard;
    search.value='';appliedQuery='';tab='recent';page=0;
    const fresh=state.records.find(r=>r.id===data.copied)??state.records[0];
    day=fresh ? localDay(fresh) : dateFormat.format(new Date());
    pasteSystemClipboard=!!data.nativeClipboard;
    selected=pasteSystemClipboard?'':fresh?.id??'';
    if(selected)page=Math.floor(state.records.filter(r=>localDay(r)===day).findIndex(r=>r.id===selected)/pageSize);
    closeDraft();status();setWheel(false);
    if(root.dataset.mode==='resident'&&!root.classList.contains('folded'))search.focus();
    else if(data.passive)document.activeElement?.blur();
    else root.focus();
    if(!data.records&&sameView&&previousSelection===selected&&priorPinned===state.pinned&&current())return;
   }
   if(!data.open && data.copied){
    const clip=state.records.find(r=>r.id===data.copied);
    if(clip){selected=clip.id;day=localDay(clip);page=0;pasteSystemClipboard=false;}
   }
   render();
  }
  if(type==='details'){
   requestedDetail='';
   details.set(data.id,data.text);
   if(data.id===selected && q('.detail p'))q('.detail p').textContent=data.text;
   if(data.id===editPending){editPending='';openDraft(data.id);}
  }
  if(type==='status')status(data.text);
  if(type==='translation' && data.request===String(translation)){
   const snapshot=result.snapshot;
   result.textContent=data.text??data.error??'';
   if(data.web) result.append(button('arrow-up-right','在浏览器翻译',()=>send('translate-web',{text:snapshot.text})));
   if(data.text)result.append(button('check','采用译文',()=>{
    const selected=snapshot.lo!==snapshot.hi;
    draft.setRangeText(data.text,selected?snapshot.lo:0,selected?snapshot.hi:draft.value.length,'end');
    draft.oninput();draft.focus();
   }));
  }
 });
 root.querySelectorAll('[data-lucide]').forEach(el=>{el.outerHTML=icon(el.dataset.lucide);});
 root.tabIndex=-1;
 root.style.outline='none';
 const refreshGlass=()=>{optics.invalidate();renderDates();reposition();};
 root.addEventListener('palette',()=>{renderDates();reposition();});
 matchMedia('(prefers-color-scheme: dark)').addEventListener('change',()=>{renderDates();reposition();});
 Promise.all([document.fonts.load('400 12px "Clipboard PingFang Full"'),document.fonts.load('700 12px "Clipboard PingFang Full"')]).then(refreshGlass,()=>{});
 render();
 send('ready');
 syncSize();
})();
