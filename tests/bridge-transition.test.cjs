const vm=require('node:vm'),fs=require('node:fs'),path=require('node:path'),assert=require('node:assert/strict');
(async()=>{
 const root=path.resolve(__dirname,'..'),key=fs.readFileSync(path.join(root,'artifacts/pairing.key'),'utf8').trim(),base='http://localhost:17868';
 const response=await fetch(base+'/bridge/'+key);assert.equal(response.status,200);const html=await response.text(),script=html.match(/<script>([\s\S]*)<\/script>/)[1];
 const data=(seq,session)=>({seq,session,messages:[],poll:[]}),window={addEventListener(){}},document={},calls=[];
 const location={href:'https://localhost:17866/bridge/fixture'},wire=require('./helpers/bridge-wire.cjs'),navigate=wire.simulate(window,location);
 vm.runInNewContext(script,{window,location,document,setTimeout,clearTimeout,decodeURIComponent,JSON,fetch:(url,options)=>new Promise((resolve,reject)=>calls.push({body:JSON.parse(options.body),resolve,reject}))});
 let passed=0;const check=(v,n)=>{assert(v,n);passed++;console.log('PASS '+n);},flush=()=>new Promise(r=>setImmediate(r));
 const send=(i,scene)=>navigate('#dlt='+wire.encode(data(i,scene)));
 assert.equal(document.title,'DLT:probe');send(0,'ignored');assert(!calls.length);
 navigate('#dlt-check',false);assert.equal(document.title,'DLT:unsupported');send(0,'ignored');assert(!calls.length);
 navigate('#dlt-check');
 check(document.title==='DLT:ready'&&!calls.length,'no packet before first dispatch');send(1,'old-scene');
 check(calls.length===1&&calls[0].body.session==='old-scene','initial request begins once');
 for(let i=2;i<=20;i++){send(i,'new-scene');}
 check(calls.length===1,'busy browser bridge does not launch parallel duplicate requests');
 calls[0].resolve({ok:true,json:async()=>data(1,'old-scene')});await flush();
 check(calls.length===2&&calls[1].body.seq===20&&calls[1].body.session==='new-scene','after transition the latest packet drains without reloading HTML');
 calls[1].resolve({ok:true,json:async()=>data(20,'new-scene')});await flush();send(20,'new-scene');await flush();
 check(calls.length===2&&JSON.parse(document.title.slice(4)).session==='new-scene','completed packet is not submitted repeatedly');
 send(21,'new-scene');calls[2].reject(new Error('PRIVATE_ERROR_MUST_NOT_ENTER_GAME_TITLE'));await flush();
 check(document.title==='DLT:'+JSON.stringify({error:'bridge-request-failed'}),'request errors cannot leak arbitrary text into game title');
 const r=await fetch(base+'/game/'+key,{method:'POST',headers:{Origin:base,'Content-Type':'application/json'},body:JSON.stringify(data(22,'scope-check'))});
 check(r.status===200&&(await r.json()).session==='scope-check','real backend response carries explicit scene-session ownership');
 // This server and its data directory belong exclusively to this test.
 const info=await (await fetch(base+'/health')).json();
 const exchange=async(seq,extra={})=>{
   const body={...data(seq,'scope-check'),clientVersion:info.version,clientBuildId:info.buildId,...extra};
   const res=await fetch(base+'/game/'+key,{method:'POST',headers:{Origin:base,'Content-Type':'application/json'},body:JSON.stringify(body)});
   assert.equal(res.status,200);
   return res.json();
 };
 const initial=await exchange(23);
 const full=await exchange(24,{serverId:initial.serverId});
 const ack={serverId:full.serverId,configStamp:full.configStamp};
 check(full.config && full.buildTextConfig && full.configStamp>0,'complete initial settings');
 const delta=await exchange(25,ack);
 check(delta.config==null&&delta.buildTextConfig==null&&delta.configStamp===full.configStamp&&
       delta.session===full.session&&delta.seq===25&&delta.results&&delta.outgoing,'acknowledged settings omit only static fields');
 const size=x=>Buffer.byteLength(JSON.stringify(x));
 check(size(delta)<size(full)*0.75,'compact reply is at least 25% smaller');
 console.log('GAME_REPLY_BYTES',JSON.stringify({full:size(full),compact:size(delta)}));
 const resend=await exchange(26,{serverId:full.serverId});
 assert.deepEqual(resend.config,full.config);
 assert.deepEqual(resend.buildTextConfig,full.buildTextConfig);
 check(!!(await exchange(27,{...ack,configStamp:full.configStamp+1})).config,'unknown stamp never suppresses settings');
 check(!!(await exchange(28,{...ack,metrics:{}})).config,'metrics heartbeat forces a full snapshot');
 check(!!(await exchange(29,{...ack,serverId:'retired-process'})).config,'a process restart invalidates acknowledgements');
 check(!!(await exchange(30,{...ack,clientBuildId:'0.1.0-test'})).config,'older builds keep full settings');
 fs.writeFileSync(path.join(root,'artifacts/bridge-transition-tests.json'),JSON.stringify({passed,realTranslationApi:false,realGame:false},null,2));
})().catch(e=>{console.error(e);process.exit(1);});
