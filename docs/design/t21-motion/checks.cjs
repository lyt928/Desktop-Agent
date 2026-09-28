const assert=require('node:assert/strict');
const {sample,durations}=require('./motion.js');
const {parts,packs,props}=require('./parts.js');
for(const [clip,duration]of Object.entries(durations)) {
  for(let ms=0;ms<=duration+200;ms+=25){
    const p=sample(clip,ms);
    for(const value of Object.values(p))if(typeof value==='number')assert(Number.isFinite(value));
    assert(p.y>=-28&&p.y<=0);assert(p.squash>=.88&&p.squash<=1.02);
  }
}
// A completed walk must not teleport back, nor may the sequence drop between clips.
assert.equal(sample('walk',2600).x,-10);
assert.equal(sample('sequence',3299).x,sample('sequence',3300).x);
assert.equal(sample('sequence',5099).y,sample('sequence',5100).y);
assert.equal(sample('lift',1800).y,-28);
assert.equal(sample('land',1500).y,0);
assert.equal(sample('sequence',6600).phase,'대기');
assert.deepEqual(sample('missing-motion',10),sample('idle',0));
assert.notDeepEqual(sample('walk',350),sample('walk',600));
assert.notDeepEqual(packs.duck.headScale,packs.round.headScale);
assert.notDeepEqual(packs.duck.bodyScale,packs.round.bodyScale);
for(const p of Object.values(packs)){assert.equal(p.grip.length,2);assert.equal(p.bodyScale.length,2);}
for(const name of ['none','box','memo'])assert(Object.hasOwn(props,name));
assert(parts.holdingWing.length>0);
console.log('PASS: clip bounds, sequence continuity, resting/held endpoints, missing-motion fallback, proportion changes, prop contract.');
