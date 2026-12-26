// Run the unmodified game fixture using the actual installed adapter or local source.
const fs=require('node:fs'),path=require('node:path'),Module=require('node:module'),assert=require('node:assert/strict');
const fixture=path.join(__dirname,'outgoing-ui.test.cjs'),mod=new Module(fixture,module);
mod.filename=fixture;mod.paths=Module._nodeModulePaths(__dirname);
let code=fs.readFileSync(fixture,'utf8').split('const channelOfTarget =')[0];
if(process.env.DLT_SEND_SOURCE)code=code.replace(/const CHAT_SCRIPT = [^\n]+;/,'const CHAT_SCRIPT = fs.readFileSync(process.env.DLT_SEND_SOURCE,"utf8");');
code=code.replace('outgoing, dictation: w.dictation, config: w.config','localChatRevision:w.rev, outgoing, dictation: w.dictation, config: w.config');
mod._compile(code+'\nmodule.exports=world;',fixture);
const setup=(deferResult=false)=>{const w=mod.exports({nativeClasses:true,diagnostics:true,statusCapability:true,versionedHotkeys:true,keepSubmittedText:true,undefinedDispatch:true,deferResult});w.step(60);w.openChat('team');return w};
const logs=w=>w.packets.flatMap(p=>p.logs||[]);
function press(w,precise=false){w.now++;w.pressDelayed();Object.assign(w.hotkeyEvents.at(-1),{guarded:true,precise});}
let failures=0;
function test(title,fn){try{fn();console.log('PASS',title)}catch(e){failures++;console.log('FAIL',title,e.message.slice(0,120))}}
test('normal Enter, no repeat after uncertain dispatch',()=>{
 const w=setup();w.typeDraft('等我大招');press(w);w.releaseHotkeys=true;w.step(120);
 assert.equal(w.submitted.length,1);assert.equal(w.submitted[0].text,'Wait for my ult');
 assert(logs(w).some(x=>x.code==='send-echo-unobserved'&&x.reason==='timeout'));
});
for(const [title,action] of [
 ['candidate changed',w=>w.typeDraft('刚完成选词')],['new target',w=>{w.setTarget('all');w.typeDraft('下一条')}],
 ['closed input',w=>w.closeChat()],['expired key',w=>w.step(20)],
 ['new epoch with identical words',w=>{w.closeChat();w.openChat('team');w.typeDraft('临时拼音')}],
]){
 test('guard '+title,()=>{
  const w=setup();w.typeDraft('临时拼音');press(w);w.now++;action(w);const text=w.input.text;
  w.releaseHotkeys=true;w.step(42);
  assert.equal(w.queueMirror.length,0);assert.equal(w.submitted.length,0);assert.equal(w.input.text,text);
  assert(logs(w).some(x=>x.code==='hotkey-dropped'));
 });
}
test('two duplicate key reports map to one translation',()=>{
 const w=setup();w.typeDraft('等我大招');press(w);press(w);w.releaseHotkeys=true;w.step(40);
 assert.equal(w.submitted.length,1);assert.equal(w.queueMirror.length,1);
});
test('a slow normal translation cannot post stale orders',()=>{
 const w=setup(true);w.typeDraft('现在开团');press(w);w.releaseHotkeys=true;w.step(65);w.deferResult=false;w.step(60);
 assert.equal(w.submitted.length,0);assert(logs(w).some(x=>x.code==='send-failed'&&x.reason==='timeout'));
});
test('explicit precision has the full existing budget',()=>{
 const w=setup(true);w.typeDraft('等我大招');press(w,true);w.releaseHotkeys=true;w.step(85);w.deferResult=false;w.step(45);
 assert.equal(w.submitted.length,1);
});
test('wrong channel in response is never dispatched',()=>{
 const w=setup(true);w.typeDraft('保持频道');press(w);w.releaseHotkeys=true;w.step(10);
 const result=w.resultFor(w.jobs['send-1'].item);result.channel='all';w.synthetic.push(result);w.step(60);
 assert.equal(w.submitted.length,0);assert(logs(w).some(x=>x.code==='send-failed'&&x.reason==='channel-mismatch'));
});
for(const mode of ['old reply','missing guard','label only','conflicting targets','wrong label','known revision']){
 test('versioned Enter '+mode,()=>{
  const w=setup();w.rev=mode==='old reply'?0:1;w.config.outgoingHotkey='Enter';w.step(5);
  if(mode==='label only')w.context.classes.delete('ChatTarget_GameAllies');
  if(mode==='conflicting targets')w.context.classes.add('ChatTarget_GameAll');
  if(mode==='wrong label')w.target.text='[所有人]';
  w.typeDraft('等我大招');press(w);if(mode==='missing guard')w.hotkeyEvents.at(-1).guarded=false;
  w.releaseHotkeys=true;w.step(50);
  const expected=mode==='known revision'?1:0;
  assert.equal(w.submitted.length,expected);
  assert.equal(w.queueMirror.length,expected);
  if(!expected)assert.equal(w.input.text,'等我大招');
 });
}
if(failures)process.exitCode=1;
