const fs = require('node:fs'), path = require('node:path'), vm = require('node:vm');
const {chromium} = require('playwright');
const assert = require('node:assert/strict');
const world = require('./helpers/bridge-world.cjs'), wire = require('./helpers/bridge-wire.cjs');
const root = path.join(__dirname, '..');
const read = p => fs.readFileSync(path.join(root,p),'utf8');
const page = p => read('src/Bridge/'+p+'.cs').match(/<!doctype html>[\s\S]*?<\/script>/)[0];
const text = "汉字🙂 50% %20 + # ? ' ~ ! \\\\ \n \" & )";
function packets() {
    const w = world(), input = w.chat.FindChildTraverse('ChatInput');
    input.focused=true;
    w.chat.cls.add('ChatExpanded');
    input.text=text; w.step(12500,100);
    w.transport='navigation'; w.step(1400,100);
    assert(w.packets.length>1000);

    assert.equal(new Set(w.urls.filter(x=>!x.url.includes('#')).map(x=>x.url)).size,1);
    assert(w.urls.every(x=>!x.url.includes('?')));
    const commands=w.urls.map(x=>x.url).filter(x=>x.includes('#dlt='));
    assert.equal(commands.length,w.packets.length);
    const build=[], scope={$:{RegisterEventHandler(){}}};
    vm.runInNewContext(read('mod/panorama/scripts/dlt_build_transport.js'),scope);
    const panel={SetURL(url){build.push(url)}};
    const transport=scope.DLTBuildTransport(panel);
    transport.send(7,encodeURIComponent(JSON.stringify({id:7,text})));
    assert.equal(build.length,1);
    assert.match(build[0],/^https:\/\/localhost:17866\/build-text\/[^?#]+$/);
    panel.title='DLTBUILD:ready';transport.read(7);
    assert.deepEqual(wire.read(build[1]),{id:7,text});
    for(let i=8;i<110;i++)transport.send(i,encodeURIComponent(JSON.stringify({id:i,text})));
    assert.equal(build.filter(x=>!x.includes('#')).length,1);
    w.silent=true;w.step(600,100);
    assert(w.urls.filter(x=>!x.url.includes('#')).length>1);
    assert(w.urls.every(x=>!x.url.includes('?')),'timeouts must never use query transport');
    return {chat:commands.slice(0,128).concat(commands.slice(-32)),build:build.slice(1)};
}
async function idleTest() {
    const w=world(), window={addEventListener(name,fn){this[name]=fn}}, document={};
    w.destroy(w.chat);w.chat=w.createChat();
    const panel=w.chat.FindChildTraverse('DltBridge'), location={href:'https://localhost:17866/bridge/fixture'};
    const fire=wire.simulate(window,location);
    let calls=0,loads=0,probes=0,packets=0,timer=0,next=0,fn=null,fail=false,actions=0;
    const script=page('Endpoints/ControlEndpoints').match(/<script>([\s\S]*?)<\/script>/)[1];
    Object.defineProperty(document,'title',{set(t){panel.title=t}});
    vm.runInNewContext(script,{window,location,document,Date:{now:()=>w.now},
        setTimeout(f,ms){fn=f;next=w.now+ms;return ++timer},clearTimeout(){fn=null},
        fetch: async (_,o)=>{
            calls++;if(fail)throw Error('offline');
            const q=JSON.parse(o.body);
            if(q.messages.length||q.outgoing.length||q.openSettings||q.nativeEditor||q.logs.length){
                assert(!q.pageInterval); actions++;
            }
            return {ok:true,json:async()=>({seq:q.seq,session:q.session,serverId:'fixture',results:[],outgoing:[],
                logAck:q.logs.at(-1)?.seq||0,capabilities:['diagnostic-logs'],
                config:{enabled:true,incomingScope:'all_players',transport:'fragment',scanIntervalMs:200,outgoingEnabled:true,fontSize:17}})};
        }});
    panel.SetURL=u=>{
        if(!u.includes('#')){loads++;panel.title='DLT:probe';return;}
        if(u.endsWith('#dlt-check'))probes++;else packets++;
        fire(u.slice(u.indexOf('#')));
    };
    panel.title=''; w.boot(w.chat);
    async function advance(n){
        for(let i=0;i<n;i++){
            if(fn && next<=w.now){const f=fn;fn=null;f();}
            w.step(1,100);
            await new Promise(r=>setImmediate(r));
        }
    }
    await advance(36000);
    console.log('1h idle', {loads,probes,packets,calls,actions});
    assert.equal(loads,1);assert.equal(probes,1);assert(calls>1000);assert(packets<75);
    const a=calls,b=packets;
    w.chat.cls.add('ChatExpanded');w.chat.FindChildTraverse('ChatInput').focused=true;
    await advance(700);
    assert(calls>a+60);assert(packets>b && packets<b+8);
    const online=calls;
    fail=true;await advance(150);fail=false;await advance(170);
    assert(calls>online+5);assert(loads>1);
    window.pagehide(); const count=calls;
    await advance(100);assert.equal(calls,count);
}
(async()=>{
    await idleTest();
    const sample=packets(), persistent=process.env.DLT_HISTORY_TEST_DIR;
    const profile=fs.mkdtempSync(path.join(persistent || require('node:os').tmpdir(),'DLT-history-'));
    const ctx=await chromium.launchPersistentContext(profile,{channel:'msedge',headless:true});
    try {
        const origin='https://localhost:17866';
        await ctx.route('**/*',route=>route.abort());
        for(const [kind,commands] of Object.entries(sample)){
            const p=await ctx.newPage(), chat=kind==='chat', url=origin+(chat?'/bridge/':'/build-text/')+'fixture';
            const html=page(chat?'Endpoints/ControlEndpoints':'BuildTextBridge').replaceAll('PAIRING','fixture');
            const seen=[];
            await p.route(origin+'/**',r=>{
                if(r.request().method()==='GET') {
                    assert.equal(r.request().url(),url);
                    return r.fulfill({contentType:'text/html',body:html,headers:{'Content-Security-Policy':"default-src 'self'; script-src 'self' 'unsafe-inline'; connect-src 'self'"}});
                }
                assert.equal(r.request().url(),chat?origin+'/game/fixture':url);
                const data=r.request().postDataJSON();seen.push(data);
                return r.fulfill({json:chat?{seq:data.seq}:{id:data.id}});
            });
            await p.goto(url);
            const before=await p.evaluate(()=>history.length);
            const cdp=await ctx.newCDPSession(p);
            assert.equal(await p.title(),chat?'DLT:probe':'DLTBUILD:probe');
            await cdp.send('Page.navigate',{url:url+'#dlt-check'});
            await p.waitForFunction(t=>document.title===t,chat?'DLT:ready':'DLTBUILD:ready',{timeout:2500});
            for(const command of commands){
                const expected=wire.read(command);
                await cdp.send('Page.navigate',{url:url+command.slice(command.indexOf('#'))});
                const result=chat?'DLT:'+JSON.stringify({seq:expected.seq}):'DLTBUILD:'+JSON.stringify({id:expected.id});
                await p.waitForFunction(t=>document.title===t,result,{polling:5,timeout:3500});
                assert.deepEqual(seen.at(-1),expected);
            }
            assert.equal(seen.length,commands.length);
            assert.equal(p.url(),url);assert.equal(await p.evaluate(()=>history.length),before);
            console.log(kind,commands.length,'POSTs, one stable URL, unchanged history length');
            await p.close();
        }
        if(persistent){
            const legacy=await ctx.newPage();
            await legacy.route('https://localhost:17866/old-control',r=>r.fulfill({contentType:'text/html',body:'<title>control</title>'}));
            await legacy.goto('https://localhost:17866/old-control');
            for(let i=0;i<30;i++)await legacy.evaluate(i=>{location.hash='seq'+i},i);
            await legacy.close();
        }
    } finally {
        await ctx.close();
        if(!persistent)fs.rmSync(profile,{recursive:true,force:true});
    }
})().catch(e=>{console.error(e);process.exitCode=1});
