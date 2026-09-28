// Offline authoring only. Shared parts/tracks remain the source of every frame.
const fs = require('node:fs');
const {parts,packs} = require('./parts.js');
const {sample} = require('./motion.js');
const pack=packs[process.argv[3]||'duck'];
if(!pack)throw new Error('Unknown character pack');
const clips = {walk: Array.from({length:6},(_,i)=>[280+i*75,75]),
  drag: Array.from({length:12},(_,i)=>[380+i*120,120]),
  land: [[240,110],[350,140],[490,130],[620,130],[750,195],[945,195],[1140,60],[1200,110],[1310,190]]};
const frames=[];
for(const [clip,times] of Object.entries(clips)) for(const [index,[time,durationMs]] of times.entries()) {
  const p=sample(clip==='drag'?'lift':clip,time);
  // The real window follows the pointer / behavior. Do not bake stage travel into art.
  const point=([x,y],kind)=>{
    const [bx,by]=pack.bodyScale,[hx,hy]=pack.headScale;
    if(kind==='head'||kind==='eye'){
      x=52+(x-52)*hx+p.headX;y=82+(59-82)*by+(y-59)*hy+p.headY;
    } else if(kind==='frontFoot'||kind==='backFoot') {
      const front=kind==='frontFoot';
      x+=(front?-1:1)*pack.feetSpread+(front?p.frontX:p.backX);y+=front?p.frontY:p.backY;
    } else {
      x=53+(x-53)*bx;y=82+(y-82)*by;
      if(kind==='wing'){x+=p.wingX;y+=p.wingY;}
    }
    if(!kind.includes('Foot')){y=82+(y-82)*p.squash+p.bob;x+=p.lean*(82-y)/62;}
    return [Math.round(x),Math.round(y)];
  };
  const shapes=[];
  for(const kind of ['backFoot','frontFoot','body','neck','head','eye','wing']) {
    const source=kind==='eye'&&p.blink?[{points:[[55,39],[59,39],[59,40],[55,40]],fill:'#272D34'}]:parts[kind];
    for(const shape of source)shapes.push({...shape,points:shape.points.map(pt=>point(pt,kind))});
  }
  frames.push({clip,file:`duck-${clip}-${index.toString().padStart(2,'0')}.png`,durationMs,shapes});
}
fs.writeFileSync(process.argv[2],JSON.stringify(frames));
