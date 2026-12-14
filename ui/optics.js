// Lens profile adapted from Glisse 1.0.2 (MIT, see GLISSE-LICENSE).
function glassDisplacement(distance, bezel, thickness) {
 const t = Math.min(1,Math.max(.001,distance/bezel));
 const surface = (1-(1-t)**4)**.25;
 const incident = Math.atan((1-t)**3 / surface**3);
 const refracted = Math.asin(Math.sin(incident)/1.5);
 return Math.tan(incident-refracted)*(thickness+surface*bezel);
}

function applyGlass(root) {
 const ns='http://www.w3.org/2000/svg';
 const svg=document.createElementNS(ns,'svg');
 svg.style.cssText='position:absolute;width:0;height:0;pointer-events:none';
 svg.setAttribute('aria-hidden','true');
 root.append(svg);
 const maps=new Map(), active=new Map();
 function lens(width,height,radius){
  const key=width+'-'+height+'-'+radius;
  if(maps.has(key))return maps.get(key);
  const depth=Math.min(6,radius*.48);
  const maxShift=glassDisplacement(0,depth,4);
  const canvas=document.createElement('canvas');
  const scale=width*height>15000?1:2;
  canvas.width=width*scale;
  canvas.height=height*scale;
  const context=canvas.getContext('2d');
  const field=context.createImageData(canvas.width,canvas.height);
  // Interior pixels have no displacement. Only trace the bevel.
  new Uint32Array(field.data.buffer).fill(0xff008080);
  const inner=Math.ceil(radius*scale);
  for(let y=0;y<canvas.height;y++)for(let x=0;x<canvas.width;x++){
   if(x===inner && y>=inner && y<canvas.height-inner && canvas.width>inner*2)x=canvas.width-inner;
   const dx=(x+.5)/scale-width/2,dy=(y+.5)/scale-height/2;
   const nx=Math.sign(dx)*Math.max(0,Math.abs(dx)-width/2+radius);
   const ny=Math.sign(dy)*Math.max(0,Math.abs(dy)-height/2+radius);
   const norm=Math.hypot(nx,ny);
   if(norm<=radius-depth||norm>radius+.5)continue;
   const shift=glassDisplacement(radius-norm,depth,4)/maxShift;
   const i=(y*canvas.width+x)*4;
   field.data[i]=127.5+127.5*shift*nx/(norm||1);
   field.data[i+1]=127.5+127.5*shift*ny/(norm||1);
   field.data[i+3]=255;
  }
  context.putImageData(field,0,0);
  const filter=document.createElementNS(ns,'filter');
  filter.id='refract-'+key;
  filter.setAttribute('color-interpolation-filters','sRGB');
  filter.setAttribute('filterUnits','userSpaceOnUse');
  for(const [attr,value] of Object.entries({x:0,y:0,width,height}))filter.setAttribute(attr,value);
  const map=document.createElementNS(ns,'feImage');
  map.setAttribute('href',canvas.toDataURL());
  map.setAttribute('result','field');
  map.setAttribute('preserveAspectRatio','none');
  const warp=document.createElementNS(ns,'feDisplacementMap');
  for(const [attr,value] of Object.entries({in:'SourceGraphic',in2:'field',scale:2*maxShift,xChannelSelector:'R',yChannelSelector:'G'}))warp.setAttribute(attr,value);
  filter.append(map,warp);
  svg.append(filter);
  maps.set(key,'url(#'+filter.id+')');
  return maps.get(key);
 }
 const pending=new Map();
 function refresh(target){
   const w=target.offsetWidth,h=target.offsetHeight;
   if(w&&h){
    const radius=Math.min(w/2,h/2,parseFloat(getComputedStyle(target).borderTopLeftRadius)||Math.min(w,h)/2);
    const url=lens(w,h,radius);
    active.set(target,url);
    target.style.setProperty('--bend',url);
   }
  if(maps.size>16){
   const used=new Set(active.values());
   for(const [key,url] of maps){
    if(used.has(url))continue;
    document.getElementById('refract-'+key)?.remove();
    maps.delete(key);
    if(maps.size<=12)break;
   }
  }
 }
 const observer=new ResizeObserver(entries=>{
  for(const {target} of entries){
   if(!active.has(target)){refresh(target);continue;}
   // During a drag or fold, defer PNG displacement work until the size settles.
   clearTimeout(pending.get(target));
   target.style.removeProperty('--bend');
   pending.set(target,setTimeout(()=>refresh(target),85));
  }
 });
 root.querySelectorAll('.pin,.paste,.dial,.search,.switch,.rail,.desk,.actions,.wheel').forEach(el=>observer.observe(el));
 let frame=0,latest;
 root.addEventListener('pointermove',event=>{
  if(event.target.closest('.wheel'))return;
  latest=event;
  if(frame)return;
  frame=requestAnimationFrame(()=>{
   frame=0;
   const article=root.querySelector('article');
   const x=Math.round(latest.clientX),y=Math.round(latest.clientY-article.offsetTop);
   const angle=Math.round(135+38*(x/article.offsetWidth-.5)+18*(y/article.offsetHeight-.5));
   root.style.setProperty('--beam-x',x+'px');
   root.style.setProperty('--beam-y',y+'px');
   root.style.setProperty('--gloss',angle+'deg');
  });
 });
}

function createOptics(root,rail,marks,readData) {
 // One palette drives both the real marks and their refracted counterparts.
 const types={TXT:30,IMG:110,URL:189};
 const gray=v=>'rgb('+v+' '+v+' '+v+')';
 const daylight=()=>Number(root.style.getPropertyValue('--daylight') || !darkMode.matches);
 // Keep the symbols readable when the slider rests halfway between themes.
 function markLight(){
  const t=daylight();
  return t+.72*t*(1-t);
 }
 function tintMarks(){
  const light=markLight();
  for(const [kind,v] of Object.entries(types)){
   const tone=Math.round(v*light+(255-v)*(1-light));
   root.style.setProperty('--dot-'+kind,gray(tone));
  }
 }
 // Build an optical image from the same fixed marks and coordinates as the track.
 // The inverse radial map keeps the centre legible and bends strokes at the bevel.
 const density=3,stripWidth=72,margin=36;
 const darkMode=matchMedia('(prefers-color-scheme: dark)'),reducedMotion=matchMedia('(prefers-reduced-motion: reduce)');
 const opticalScenes=new Map(),opticalMaps=new Map();
 tintMarks();
 root.addEventListener('palette',tintMarks);
 darkMode.addEventListener('change',tintMarks);
 function scene(mode,dark){
  const {list,dateSlots}=readData();
  const isRail=mode==='rail',height=isRail?rail.offsetHeight:dateSlots.length*37;
  const points=isRail?[...marks.children].map((el,i)=>({y:el.offsetTop+el.offsetHeight/2,color:types[list[i].kind],label:list[i].kind})):dateSlots.map((d,i)=>({y:18.5+i*37,label:d.slice(-2)}));
  const ink=dark?'#f7f7f7':'#252525',key=JSON.stringify([height,points]);
  const cached=opticalScenes.get(mode+dark);if(cached?.key===key)return cached;
  const src=document.createElement('canvas');src.width=stripWidth*density;src.height=(height+margin*2)*density;
  const ctx=src.getContext('2d',{willReadFrequently:true});ctx.scale(density,density);ctx.translate(stripWidth/2,margin);
  const width=isRail?18:39,radius=width/2;
  const fill=ctx.createLinearGradient(-radius,-margin,radius,height+margin);
  fill.addColorStop(0,dark?'#545454':'#f8f8f8');fill.addColorStop(1,dark?'#242424':'#d5d5d5');
  ctx.fillStyle=fill;ctx.fillRect(-stripWidth/2,-margin,stripWidth,height+margin*2);
  ctx.beginPath();ctx.roundRect(-radius,0,width,height,radius);ctx.fillStyle=dark?'#8c8c8c36':'#ffffff54';ctx.fill();
  ctx.strokeStyle=dark?'#f0f0f034':'#ffffff94';ctx.lineWidth=.7;ctx.stroke();ctx.textAlign='center';ctx.textBaseline='middle';
  for(const p of points){
   if(isRail){
    const tone=dark?255-p.color:p.color;
    ctx.fillStyle=gray(tone);ctx.beginPath();ctx.arc(0,p.y,5.25,0,Math.PI*2);ctx.fill();
    const glint=ctx.createLinearGradient(0,p.y-5,0,p.y+5);
    glint.addColorStop(0,'#ffffff55');glint.addColorStop(.45,'#ffffff00');glint.addColorStop(1,'#00000012');
    ctx.fillStyle=glint;ctx.fill();
    ctx.lineWidth=.18;ctx.strokeStyle=dark?'#ffffff66':'#00000020';ctx.stroke();
    // Microtype on a dot resolves into its type abbreviation through the lens.
    ctx.fillStyle=tone>=128?'#111':'#fff';ctx.font='600 3.8px '+getComputedStyle(root).fontFamily;ctx.fillText(p.label,0,p.y+.12);
   }else{ctx.font='400 11.5px '+getComputedStyle(root).fontFamily;ctx.fillStyle=ink;ctx.fillText(p.label,0,p.y+.25)}
  }
  const result={key,image:ctx.getImageData(0,0,src.width,src.height)};opticalScenes.set(mode+dark,result);return result
 }
 function opticalMap(size,mode){
  const key=size+mode;if(opticalMaps.has(key))return opticalMaps.get(key);
  const pixels=[],radius=size/2,zoom=mode==='rail'?2.65:1.45;
  for(let y=0;y<size;y++)for(let x=0;x<size;x++){
   const nx=(x+.5-radius)/radius,ny=(y+.5-radius)/radius,r=Math.hypot(nx,ny);
   if(r>=1)continue;
   const distance=(1-r)*radius/density;
   const bend=1/zoom+glassDisplacement(distance,6,6)*density/radius;
   const light=(-nx*.55-ny*.83)/Math.max(.001,r);
   const glint=Math.exp(-Math.pow((distance-.52)/.43,2))*(.11+.82*Math.max(0,light)**3+.56*Math.max(0,-light)**3);
   const caustic=Math.exp(-Math.pow((distance-2.4)/1.15,2))*.22*Math.max(0,-light)**2;
   const shade=Math.exp(-Math.pow((distance-1.35)/.8,2))*.13;
   pixels.push({i:(y*size+x)*4,x:(x+.5-radius)*bend,y:(y+.5-radius)*bend,shine:glint+caustic,shade,alpha:Math.min(1,(1-r)*radius)*255})
  }
  opticalMaps.set(key,pixels);return pixels
 }
 const layers=new WeakMap(),rendered=new WeakMap();
 function paintGlass(canvas,mode,cy){
  const light=markLight();
  if(!layers.has(canvas))layers.set(canvas,[document.createElement('canvas'),document.createElement('canvas')]);
  const [night,day]=layers.get(canvas);
  if(light<1)paintLayer(night,mode,cy,true);
  if(light>0)paintLayer(day,mode,cy,false);
  const base=light===1?day:night;
  if(canvas.width!==base.width||canvas.height!==base.height){canvas.width=base.width;canvas.height=base.height;}
  const ctx=canvas.getContext('2d');
  ctx.globalCompositeOperation='copy';
  ctx.drawImage(base,0,0);
  if(light>0&&light<1){
   ctx.globalCompositeOperation='source-over';
   ctx.globalAlpha=light;ctx.drawImage(day,0,0);ctx.globalAlpha=1;
  }
 }
 function paintLayer(canvas,mode,cy,dark){
  if(mode==='rail' && (rail.hidden || !marks.childElementCount))return;
  const size=(mode==='rail'?38:39)*density;
  if(canvas.width!==size||canvas.height!==size){canvas.width=size;canvas.height=size}
  const ctx=canvas.getContext('2d'),image=scene(mode,dark).image,prior=rendered.get(canvas);
  cy=Math.max(0,Math.min(cy,image.height/density-2*margin));
  if(prior?.image===image && prior.cy===cy)return;
  const frame=prior?.frame??ctx.createImageData(size,size);
  rendered.set(canvas,{frame,image,cy});
  const baseX=image.width/2,baseY=(cy+margin)*density;
  for(const p of opticalMap(size,mode)){
   const sx=baseX+p.x,sy=baseY+p.y,ix=Math.floor(sx),iy=Math.floor(sy),fx=sx-ix,fy=sy-iy;
   const a=(iy*image.width+ix)*4,b=a+image.width*4;
   for(let k=0;k<3;k++){
    const upper=image.data[a+k]*(1-fx)+image.data[a+4+k]*fx,lower=image.data[b+k]*(1-fx)+image.data[b+4+k]*fx;
    const v=(upper*(1-fy)+lower*fy)*(1-p.shade);
    frame.data[p.i+k]=v+(255-v)*p.shine
   }
   frame.data[p.i+3]=p.alpha
  }
  ctx.putImageData(frame,0,0)
 }
 // Move the optical centre and its sampled image together on each animation frame.
 function movingGlass(canvas,mode){
  let position,target,frame=0,last=0;
  function draw(){if(mode==='rail')canvas.style.setProperty('--y',position-19+'px');else canvas.style.transform='translateY('+(position-18.5)+'px)';paintGlass(canvas,mode,position)}
  function step(ts){frame=0;const dt=last?ts-last:16;last=ts;position+=(target-position)*(1-Math.exp(-dt/32));if(Math.abs(target-position)<.07)position=target;draw();if(position!==target)frame=requestAnimationFrame(step);else last=0}
  return (y,snap=false)=>{
   target=y;
   if(snap||position===undefined||reducedMotion.matches){
    cancelAnimationFrame(frame);frame=last=0;position=y;draw();
   }else if(!frame){
    if(position===y)draw();else frame=requestAnimationFrame(step);
   }
  }
 }
 return {paintGlass,movingGlass,invalidate:()=>opticalScenes.clear()};
}
