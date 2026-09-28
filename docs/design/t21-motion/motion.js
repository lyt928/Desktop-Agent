/* Pure, pack-independent clip sampler. Positions are in the 96-unit source grid. */
(function(scope) {
  const durations = {walk:2600,lift:1800,land:1500,sequence:6600,idle:0};
  const base = () => ({x:0,y:0,bob:0,headX:0,headY:0,wingX:0,wingY:0,
    frontX:0,frontY:0,backX:0,backY:0,squash:1,lean:0,blink:false,phase:'대기'});
  const clamp = (x,a,b) => Math.max(a,Math.min(b,x));
  const ease = t => {t=clamp(t,0,1);return 1-(1-t)**3;};
  function sample(name,ms) {
    let p=base(); ms=Math.max(0,ms);
    if (!durations[name]) return p;
    ms=Math.min(ms,durations[name]);
    if (name==='sequence') {
      if(ms<2600)return sample('walk',ms);
      if(ms<3300){p.x=-10;return p;}
      p=ms<5100?sample('lift',ms-3300):sample('land',ms-5100);
      p.x-=10;return p;
    }
    if(name==='walk') {
      p.phase='방향 확인';
      if(ms<280){p.headX=-Math.round(2*Math.sin(ms/280*Math.PI));return p;}
      if(ms<2080) {
        const t=ms-280, cycle=(t%450)/450, frame=Math.floor(cycle*6);
        const foot=[[-3,0,3,-2],[-1,0,1,-3],[1,0,-1,-2],[3,-2,-3,0],[1,-3,-1,0],[-1,-2,1,0]][frame];
        [p.frontX,p.frontY,p.backX,p.backY]=foot;
        p.x=-Math.round(t/1800*10);p.bob=frame%3===1?-1:0;p.headY=frame%3===2?-1:0;
        p.phase='네 걸음';return p;
      }
      p.x=-10;p.headX=ms<2250?-1:0;p.blink=ms>2360&&ms<2470;p.phase=ms===2600?'대기':'멈춤 · 눈깜빡임';return p;
    }
    if(name==='lift') {
      p.y=-Math.round(28*ease(ms/380));p.lean=ms<1300?2:1;
      const frame=Math.floor(ms/160)%4;
      p.frontY=ms>300&&ms<1080?[3,1,4,1][frame]:2;
      p.backY=ms>300&&ms<1080?[1,4,1,3][frame]:2;
      p.frontX=ms>300&&ms<1080?-2:0;p.wingY=-3;p.headY=-1;
      p.phase=ms<380?'들어 올림':ms<1080?'발 허우적':'들린 채 잠깐 멈춤';return p;
    }
    if(name==='land') {
      if(ms===1500)return p;
      if(ms<240){p.y=-Math.round(28*(1-(ms/240)**2));p.frontY=2;p.wingY=-3;p.phase='내려놓기';}
      else if(ms<490){p.squash=ms<350?.88:.96;p.headY=ms<350?4:1;p.wingX=-2;p.phase='착지';}
      else if(ms<750){p.squash=1.02;p.wingY=-2;p.phase='균형 회복';}
      else {p.headX=ms<1140?2:0;p.blink=ms>=1200&&ms<1310;p.phase='한 박자 뒤 바라보기';}
      return p;
    }
    return p;
  }
  const api={durations,sample};
  if(typeof module!=='undefined')module.exports=api;else scope.T21Motion=api;
})(globalThis);
