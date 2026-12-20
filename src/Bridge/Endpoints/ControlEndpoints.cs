using System.Net;

namespace DeadlockTranslate;

internal static class ControlEndpoints
{
    internal static void MapControlEndpoints(
        this WebApplication app,
        BridgeSession session,
        InstanceScope instanceScope,
        GameLifecycle gameLifecycle,
        string gameExecutable,
        DiagnosticLog audit)
    {
        app.MapGet("/bridge/{key}", (string key) =>
        {
            if (!session.ValidKey(key)) return Results.NotFound();
            // Steam can persist even cancelled navigations. Repeat only clean
            // read-only polls here, without asking the game for another URL.
            var script = """
            <!doctype html><meta charset="utf-8"><script>
            let busy=false, last='', queued='', timer=0, closed=false;
            const actions=['messages','outgoing','outgoingSent','outgoingPartAcks','outgoingRefused','outgoingStatus','logs'];
            function interval(data){
                if(!data.serverId||data.openSettings||data.nativeEditor||data.draftText!=null||
                   data.draftSeq||data.heroCorrectionRoster||data.metrics||actions.some(name=>data[name]?.length))return 0;
                const ms=data.pageInterval;
                return Number.isInteger(ms)&&ms>=80&&ms<=3000?ms:0;
            }
            window.dltChat=function(packet){
                if(closed||typeof packet!=='string'||!packet||packet.length>65536||packet===last)return;
                clearTimeout(timer);queued=packet;
                if(!busy)dispatch();
            };
            async function dispatch(repeat,step=0,expires=0){
                busy=true;
                try{
                    const packet=repeat||queued;
                    if(!repeat){last=packet;queued='';expires=Date.now()+125000;}
                    const raw=decodeURIComponent(packet), data=JSON.parse(raw);
                    const res=await fetch('/game/PAIRING',{method:'POST',headers:{'Content-Type':'application/json'},body:raw});
                    if(!res.ok)throw new Error('bridge');
                    const reply=await res.json(), ms=interval(data);
                    if(closed||queued)return;
                    if(ms&&reply.serverId===data.serverId&&reply.session===data.session&&reply.seq===data.seq&&Date.now()<expires){
                        reply.pageStep=step;
                        timer=setTimeout(()=>{
                            if(!closed&&!busy&&!queued&&last===packet&&Date.now()<expires)dispatch(packet,step+1,expires);
                        },ms);
                    }
                    document.title='DLT:'+JSON.stringify(reply);
                }catch{
                    if(!closed&&!queued)document.title='DLT:'+JSON.stringify({error:'bridge-request-failed'});
                }finally{
                    busy=false;
                    if(!closed&&queued)dispatch();
                }
            }
            window.addEventListener('pagehide',()=>{closed=true;clearTimeout(timer);queued='';});
            if(window.navigation && !location.hash && !location.search){
                const base=location.href;
                let verified=false;
                window.navigation.addEventListener('navigate',event=>{
                    const url=event.destination.url;
                    if(!event.hashChange || !url.startsWith(base+'#dlt'))return;
                    if(event.cancelable)event.preventDefault();
                    if(!event.defaultPrevented){
                        verified=false;document.title='DLT:unsupported';return;
                    }
                    if(url===base+'#dlt-check'){
                        verified=true;document.title='DLT:ready';
                    }else if(verified && url.startsWith(base+'#dlt=')){
                        window.dltChat(url.slice(base.length+5));
                    }
                });
                document.title='DLT:probe';
            }else document.title='DLT:unsupported';
            </script>
            """.Replace("PAIRING", session.Pairing);
            return Results.Content(script, "text/html; charset=utf-8");
        });
        app.MapPost("/control/{key}/settings", (string key, HttpContext ctx) =>
        {
            if (!session.ValidKey(key) || (ctx.Request.Headers.Origin.Count > 0 && ctx.Request.Headers.Origin != session.Origin(ctx)))
                return Results.NotFound();
            if (!session.CanOpenDesktop()) return Results.Conflict();
            session.OpenSettings();
            return Results.Ok();
        });
        app.MapGet("/menu/{key}", (string key) =>
        {
            if (!session.ValidKey(key)) return Results.NotFound();
            return Results.Content("<!doctype html><meta charset=\"utf-8\"><title>DLTMENU:loading</title><script>fetch('/control/" + session.Pairing + "/settings',{method:'POST'}).then(r=>{document.title=r.ok?'DLTMENU:opened':'DLTMENU:error';}).catch(()=>document.title='DLTMENU:error');</script>", "text/html; charset=utf-8");
        });
        app.MapPost("/control/{key}/session", (string key, HttpContext ctx) =>
        {
            if (!session.ValidKey(key) || (ctx.Request.Headers.Origin.Count > 0 && ctx.Request.Headers.Origin != session.Origin(ctx)))
                return Results.NotFound();
            return Results.Ok(new { url = session.SettingsUrl() });
        });
        app.MapPost("/control/{key}/first-setup", (string key, FirstSetupControlRequest request, HttpContext ctx) =>
        {
            if (!session.ValidKey(key) || ctx.Connection.RemoteIpAddress is not { } remote || !IPAddress.IsLoopback(remote) ||
                ctx.Request.Headers.ContainsKey("Origin") || ctx.Request.Headers.ContainsKey("Sec-Fetch-Site") || ctx.Request.Headers["X-DLT-Request"] != "1")
                return Results.NotFound();
            if (!InstanceCoordinator.Matches(request.Scope, instanceScope)) return Results.Conflict();
            if (!FirstSetupSession.IsId(request.Id)) return FirstSetupSession.Gone();
            var admission = session.FirstSetup.Admit(request.Id);
            if (admission == FirstSetupSession.Admission.Gone) return FirstSetupSession.Gone();
            if (admission == FirstSetupSession.Admission.Busy) return Results.Conflict();
            // Only the installation's pinned HTTPS connection may acquire the setup cookie here.
            if (ctx.Request.IsHttps) session.SetSessionCookie(ctx);
            return Results.Ok(new
            {
                active = true,
                alreadyActive = admission == FirstSetupSession.Admission.AlreadyActive,
                lite = BuildInfo.IsLite,
                buildId = BuildInfo.Id
            });
        });
        app.MapPost("/control/{key}/instance", (string key, InstanceScope requested, HttpContext ctx) =>
        {
            if (!session.ValidKey(key) || (ctx.Request.Headers.Origin.Count > 0 && ctx.Request.Headers.Origin != session.Origin(ctx))) return Results.NotFound();
            return InstanceCoordinator.Matches(requested, instanceScope)
                ? Results.Ok(new InstanceInfo(BuildInfo.Version, session.BackendElevated, !session.BackendElevated, true))
                : Results.Conflict();
        });
        app.MapPost("/control/{key}/admin-handoff", (string key, InstanceScope requested, HttpContext ctx) =>
        {
            if (!session.ValidKey(key) || (ctx.Request.Headers.Origin.Count > 0 && ctx.Request.Headers.Origin != session.Origin(ctx))) return Results.NotFound();
            if (session.BackendElevated || !InstanceCoordinator.Matches(requested, instanceScope)) return Results.Conflict();
            audit.Record("backend", LogKind.AdminHandoff, new(Stage: "handoff"));
            _ = Task.Run(async () =>
            {
                await Task.Delay(300);
                app.Lifetime.StopApplication();
            });
            return Results.Ok();
        });
        app.MapPost("/control/{key}/permission-handoff", (string key, InstanceScope requested, HttpContext ctx) =>
        {
            if (!session.ValidKey(key) || (ctx.Request.Headers.Origin.Count > 0 && ctx.Request.Headers.Origin != session.Origin(ctx))) return Results.NotFound();
            if (!InstanceCoordinator.Matches(requested, instanceScope)) return Results.Conflict();
            audit.Record("backend", LogKind.AdminHandoff, new(Stage: "handoff"));
            _ = Task.Run(async () =>
            {
                await Task.Delay(300);
                app.Lifetime.StopApplication();
            });
            return Results.Ok();
        });
        app.MapPost("/control/{key}/follow-game", (string key, HttpContext ctx) =>
        {
            if (!session.ValidKey(key) || (ctx.Request.Headers.Origin.Count > 0 && ctx.Request.Headers.Origin != session.Origin(ctx)))
                return Results.NotFound();
            if (gameExecutable.Length == 0) return Results.Conflict();
            gameLifecycle.Arm();
            return Results.Ok();
        });
    }
}
