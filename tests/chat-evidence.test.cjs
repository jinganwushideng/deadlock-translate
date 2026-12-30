const fs=require('node:fs'),path=require('node:path'),Module=require('node:module'),assert=require('node:assert/strict');
const fixture=path.join(__dirname,'outgoing-ui.test.cjs'),loaded=new Module(fixture,module);
loaded.filename=fixture;loaded.paths=Module._nodeModulePaths(__dirname);
let code=fs.readFileSync(fixture,'utf8').split('const channelOfTarget =')[0];
if(process.env.DLT_SEND_SOURCE)code=code.replace(/const CHAT_SCRIPT = [^\n]+;/,'const CHAT_SCRIPT = fs.readFileSync(process.env.DLT_SEND_SOURCE,"utf8");');
code=code.replace('results: [], hotkey:',"results: (data.messages||[]).map(m=>({id:m.id,text:'返回译文',done:true,revision:1})), hotkey:");
code=code.replace('vm.runInNewContext(CHAT_SCRIPT, sandbox);',"sandbox.$.Localize=(k)=>({'#citadel_chat_allies':'[味方]','#citadel_chat_all':'[全体]','#citadel_chat_placeholder_party':'To (PARTY):'})[k]||k;vm.runInNewContext(CHAT_SCRIPT, sandbox);");
loaded._compile(code+'\nmodule.exports=world;',fixture);
const setup=()=>{const w=loaded.exports({nativeClasses:true,diagnostics:true,statusCapability:true,keepSubmittedText:true,undefinedDispatch:true,deferResult:false});w.step(60);return w;};
const logs=w=>w.packets.flatMap(p=>p.logs||[]);
function echo(w,ch,label,kind='regular',self=true,value='Wait for my ult'){
 const r=w.addEcho(kind,ch,self,value);r.FindChildrenWithClassTraverse('ChannelName')[0].text=label;w.step(100);
}
for(const [ch,label,ok] of [['team','[友方]',true],['team','[隊友]',true],['team','[ALLIES]',true],['team','对（友军）：',true],['all','[所有人]',true],['party','[队伍]',true],['team','',false],['team','[所有人]',false],['team','非友方聊天',false],['team','[未知]',false],['team','[味方]',true],['team','非友军聊天',false],['team','Not my team',false],['team','[ALLIES] [ALL]',false],['all','Call all',false]]){
 const w=setup();w.openChat(ch);w.capture('等我大招');w.step(12);echo(w,ch,label);
 assert.equal(w.submitted.length,1);
 const ev=logs(w).filter(x=>/^send-echo-(observed|unobserved)$/.test(x.code));
 assert.equal(ev.length,1);assert.equal(ev[0].code,ok?'send-echo-observed':'send-echo-unobserved',label);
 assert.equal(ev[0].channel,ch);assert(ev[0].elapsedMs>=0);
 if(!ok)assert.equal(ev[0].reason,label==='[所有人]'?'channel-mismatch':'timeout');
 console.log('PASS',ch,label||'blank',ev[0].code,ev[0].reason||'');
}
for(const hud of [false,true]){
 const w=setup();w.openChat('team');w.capture('等我大招');w.step(12);echo(w,'team',hud?'[友方]':'',hud?'hud':'regular');
 assert(logs(w).some(x=>x.code===(hud?'echo-hud-only':'echo-label-unknown')));
 assert(!logs(w).some(x=>x.code==='send-echo-observed'));
}
const w=setup();echo(w,'team','[友方]','regular',false,'test chat secret');
const audit=logs(w);
for(const c of ['row-peer','receive-queued','receive-result','chat-written']){
 const entries=audit.filter(x=>x.code===c);assert.equal(entries.length,1,c);assert.equal(entries[0].channel,'team');
}
assert(!JSON.stringify(audit).match(/test chat secret|返回译文|友方/));
console.log('PASS self HUD, unknown label, incoming row -> queue -> result -> history, privacy');
for(const mode of ['late channel','late role','late both','stale row','player row','wrong label','same row later send']){
 const w=setup();let r,label;
 const add=()=>{
   r=w.addEcho('regular','team',!['late role','late both','player row'].includes(mode));
   label=r.FindChildrenWithClassTraverse('ChannelName')[0];if(mode!=='late role')label.text='';
 };
 const send=()=>{w.openChat('team');w.capture('等我大招');w.step(12);};
 if(mode==='stale row'||mode==='same row later send'){add();w.step(12);send();}
 else{send();add();w.step(6);}
 if(mode==='same row later send')w.step(8);
 if(mode!=='player row')r.classes.add('IsSelf');label.text=mode==='wrong label'?'[所有人]':'[友方]';
 w.step(105);
 const ev=logs(w).filter(x=>/^send-echo-(observed|unobserved)$/.test(x.code));
 assert.equal(w.submitted.length,1);
 assert.equal(ev.length,1,mode);
 assert.equal(ev[0].code,mode.startsWith('late')?'send-echo-observed':'send-echo-unobserved',mode);
 if(mode==='wrong label')assert.equal(ev[0].reason,'channel-mismatch');
 console.log('PASS',mode);
}
