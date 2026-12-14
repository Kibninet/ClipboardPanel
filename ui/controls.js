function installControls(root,send,icon) {
 const q=selector=>root.querySelector(selector);
 const dial=q('.dial'),pin=q('.pin'),paste=q('.paste');
 const glyph=paths=>'<svg viewBox="0 0 24 24" stroke="currentColor" fill="none" stroke-linejoin="round" stroke-linecap="round" aria-hidden="true">'+paths+'</svg>';
 const themes=[
  ['light','白天',glyph('<circle cx="12" cy="12" r="4"/><path d="M12 1v3m0 16v3M1 12h3m16 0h3M4 4l2 2m12 12 2 2M4 20l2-2M18 6l2-2"/>')],
  ['system','跟随系统',glyph('<circle cx="12" cy="12" r="9"/><path fill="currentColor" d="M12 3a9 9 0 0 1 0 18Z"/>')],
  ['dark','黑夜',glyph('<path d="M21 14A9.3 9.3 0 0 1 10 3a9.3 9.3 0 1 0 11 11Z"/>')]
 ];
 const modes={normal:'一般 · 点击置顶',pinned:'置顶 · 点击常驻',resident:'常驻 · 点击恢复一般'};
 const desktop=glyph('<rect x="2" y="4" width="20" height="13" rx="3"/><path d="M12 17v3m-4 0h8"/>');
 const copy=glyph('<rect x="8" y="8" width="13" height="13" rx="3"/><path d="M15 5a2 2 0 0 0-2-2H6a3 3 0 0 0-3 3v7a2 2 0 0 0 2 2"/>');
 let index=1,turn=null,drag=null,frame=0,glide;
 let systemLight=true,blendFrame=0;
 const targetLight=n=>n===1?Number(systemLight):1-n/2;
 function blend(light){
  if(index===1&&!turn&&light===targetLight(1))root.style.removeProperty('--daylight');
  else root.style.setProperty('--daylight',light);
  root.dispatchEvent(new Event('palette'));
 }
 function settle(n,smooth){
  cancelAnimationFrame(blendFrame);
  const from=Number(getComputedStyle(root).getPropertyValue('--daylight'));
  const to=targetLight(n);
  if(!smooth||reduced.matches||Math.abs(from-to)<.001){
   blend(to);
   root.classList.remove('mixing');
   return;
  }
  root.classList.add('mixing');
  const start=performance.now(),duration=130+200*Math.abs(from-to);
  const motion=glide;
  function step(now){
   const t=motion?(motion.effect.getComputedTiming().progress??1)
    :1-(1-Math.min(1,Math.max(0,(now-start)/duration)))**3;
   blend(from+(to-from)*t);
   if(t<1)blendFrame=requestAnimationFrame(step);
   else root.classList.remove('mixing');
  }
  blendFrame=requestAnimationFrame(step);
 }
 const knob=q('.dial .pointer');
 const reduced=matchMedia('(prefers-reduced-motion: reduce)');
 q('.symbol').innerHTML=themes.map(t=>t[2]).join('');
 function knobPosition(){
  return new DOMMatrixReadOnly(getComputedStyle(knob).transform).m41;
 }
 function turnTo(angle,smooth=false){
  const from=smooth?knobPosition():0;
  const to=32+32*angle/105;
  glide?.cancel();
  glide=null;
  dial.style.setProperty('--angle',angle+'deg');
  dial.style.setProperty('--offset',to+'px');
  if(!smooth||reduced.matches||Math.abs(to-from)<.4)return;
  const pose=(x,s=1)=>'translateX('+x+'px) scale('+s+','+(1/Math.sqrt(s))+') rotate('+((x-32)*105/32)+'deg)';
  const distance=to-from;
  glide=knob.animate([
   {transform:pose(from)},
   {transform:pose(from+distance*.46,1+Math.min(.14,Math.abs(distance)*.003)),offset:.46},
   {transform:pose(to)}
  ],{duration:245+Math.min(150,Math.abs(distance)*2.5),easing:'cubic-bezier(.24,.08,.16,1)'});
 }
 function setDial(n,smooth=false){
  index=n;
  const [name,label]=themes[n];
  dial.dataset.theme=name;
  dial.title=label+' · 点击或拖动切换';
  dial.setAttribute('aria-label','主题，'+label);
  turnTo((n-1)*105,smooth);
  settle(n,smooth);
  q('.symbol').querySelectorAll('svg').forEach((el,i)=>el.classList.toggle('active',i===n));
 }
 function choose(n){
  n=(n+3)%3;
  setDial(n,true);
  send('theme',{theme:themes[n][0]});
 }
 dial.onpointerdown=e=>{
  if(e.button!==0||turn)return;
  dial.setPointerCapture(e.pointerId);
  turn={id:e.pointerId,x:e.clientX,from:knobPosition(),moved:false};
 };
 dial.onpointermove=e=>{
  if(turn?.id!==e.pointerId)return;
  const d=e.clientX-turn.x;
  if(!turn.moved && Math.abs(d)<2)return;
  if(!turn.moved){
   cancelAnimationFrame(blendFrame);
   turn.light=Number(getComputedStyle(root).getPropertyValue('--daylight'));
   root.classList.add('mixing');
  }
  turn.moved=true;
  dial.classList.add('dragging');
  turn.angle=Math.max(-105,Math.min(105,(turn.from-32+d)*105/32));
  turnTo(turn.angle);
  // The centre detent follows the OS. Start from the actual displayed tone
  // so the first pixel of a drag never jumps to an artificial mid-grey.
  const x=32+turn.angle*32/105;
  blend(x===turn.from?turn.light:x>turn.from
   ?turn.light*(64-x)/(64-turn.from)
   :1-(1-turn.light)*x/turn.from);
 };
 dial.onpointerup=e=>{
  if(turn?.id!==e.pointerId)return;
  dial.classList.remove('dragging');
  const ended=turn;
  turn=null;
  if(ended.moved)choose(Math.round(ended.angle/105)+1);
  else choose(Math.max(0,Math.min(2,Math.floor((e.clientX-dial.getBoundingClientRect().left)/34))));
 };
 dial.onpointercancel=dial.onlostpointercapture=e=>{if(turn?.id!==e.pointerId)return;turn=null;dial.classList.remove('dragging');setDial(index,true);};
 dial.onclick=e=>{if(!e.detail)choose(index+1);};
 dial.onwheel=e=>{e.preventDefault();choose(index+Math.sign(e.deltaY));};
 dial.onkeydown=e=>{
  if(!['ArrowLeft','ArrowUp','ArrowRight','ArrowDown'].includes(e.key))return;
  e.preventDefault();e.stopPropagation();
  choose(index+(['ArrowLeft','ArrowUp'].includes(e.key)?-1:1));
 };
 function flush(){
  frame=0;
  if(drag?.moved)send('drag',{phase:'update',dx:drag.dx,dy:drag.dy});
 }
 for(const handle of root.querySelectorAll('[data-drag],.search')){
  const compactBar=handle.matches('.search');
  handle.onpointerdown=e=>{
   if(e.button!==0||drag||(compactBar&&!root.classList.contains('folded')))return;
   e.preventDefault();
   handle.setPointerCapture(e.pointerId);
   drag={x:e.screenX,y:e.screenY,id:e.pointerId,dx:0,dy:0,moved:false};
   send('drag',{phase:'begin',kind:handle.dataset.drag||'move',height:q('.body').offsetHeight});
  };
  handle.onpointermove=e=>{
   if(!drag||drag.id!==e.pointerId)return;
   drag.dx=Math.round(e.screenX-drag.x);
   drag.dy=Math.round(e.screenY-drag.y);
   if(!drag.moved&&Math.abs(drag.dx)+Math.abs(drag.dy)<3)return;
   drag.moved=true;
   if(!frame)frame=requestAnimationFrame(flush);
  };
  handle.onlostpointercapture=handle.onpointerup=handle.onpointercancel=e=>{
   if(!drag||drag.id!==e.pointerId)return;
   if(frame){cancelAnimationFrame(frame);flush();}
   send('drag',{phase:'end'});
   if(!drag.moved&&(compactBar||handle.matches('.move'))&&e.type==='pointerup'){
    send('activate');q('input').focus();
   }
   drag=null;
  };
 }
 root.onpointerenter=()=>send('hover',{over:true});
 root.onpointerleave=()=>send('hover',{over:false});
 pin.onclick=()=>send('pin');
 return ({mode,theme,folded,instant,systemLight:light})=>{
  const changed=systemLight!==light;
  systemLight=light;
  if(instant)root.classList.add('instant');
  if(root.dataset.mode!==mode){
   root.dataset.mode=mode;
   pin.title=modes[mode];
   pin.setAttribute('aria-label',pin.title);
   pin.setAttribute('aria-pressed',mode==='resident'?'mixed':String(mode==='pinned'));
   pin.innerHTML=mode==='resident'?desktop:icon('pin');
   paste.innerHTML=mode==='resident'?copy:icon('corner-down-left');
  }
  if(!turn && (theme!==dial.dataset.theme || (changed&&theme==='system')))setDial(themes.findIndex(t=>t[0]===theme),!instant);
  root.classList.toggle('folded',folded);
  q('.drawer').inert=folded;
  q('.utilities').inert=folded;
  if(instant){void root.offsetHeight;root.classList.remove('instant');}
 };
}
