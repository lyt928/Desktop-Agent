const fs=require('node:fs'),path=require('node:path');
const dir=__dirname;
const target=process.argv[2];
if(!target)throw Error('Provide the absolute inline fragment destination.');
const sources=['parts.js','motion.js','controller.js'].map(file=>fs.readFileSync(path.join(dir,file),'utf8')).join('\n');
const template=fs.readFileSync(path.join(dir,'preview.fragment.html'),'utf8');
const fragment=template.replace('<!-- MOTION_SOURCES -->','<script>\n'+sources+'\n</script>');
fs.writeFileSync(target,fragment,'utf8');
console.log('Built local preview fragment: '+Buffer.byteLength(fragment)+' bytes');
