"""Run the Windows release checks in a fresh, isolated directory (Python 3.11+)."""
import argparse, concurrent.futures, hashlib, json, os, re, secrets, shutil, socket
import subprocess as sp
import sys, tempfile, threading, time, urllib.request
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
ART = next((p for p in ROOT.parents if p.name == "artifacts"), ROOT / "artifacts")
TOOLS = Path(os.getenv("DLT_BUILD_BASE", ART / "dlt-077-013"))
GAME = Path(os.getenv("DEADLOCK_TRANSLATE_GAME", r"G:\SteamLibrary\steamapps\common\Deadlock"))
VIEWER = Path(os.getenv("DLT_RESOURCE_VIEWER", ART / "deadlock-translate-full-0.7.6.3/tools/vrf-21.1/Source2Viewer-CLI.exe"))
DOT = ["-c","Release","-p:NuGetAudit=false"]
EDITIONS = ("Full","Lite")

def read(p):
    def unique(pairs):
        obj = {}
        for k,v in pairs:
            if k in obj:
                raise ValueError(f"{p.name} 重复键 {k}")
            obj[k] = v
        return obj
    return json.loads(p.read_text(encoding="utf-8-sig"), object_pairs_hook=unique)

def write(p,data):
    temp = p.with_name(p.name+"."+secrets.token_hex(6)+".tmp")
    temp.write_text(json.dumps(data,ensure_ascii=False,indent=2)+"\n","utf8")
    # Windows file watchers can briefly hold the previous report without
    # delete sharing. Keep the last complete report available while retrying.
    for attempt in range(10):
        try:
            temp.replace(p)
            return
        except PermissionError:
            if os.name!="nt" or attempt==9:
                raise
            time.sleep(min(.05 * (2**attempt),1.0))

def digest(p):
    with p.open("rb") as f:
        return hashlib.file_digest(f,"sha256").hexdigest()

def require(ok, reason):
    if not ok:
        raise ValueError(reason)

def catalog(folder, archive):
    from build_term_icons import archive_has_icon, image_path
    terms, icons = folder/"terms.json", folder/"term-icons.json"
    rows = read(terms)
    entries = read(icons)["entries"]
    require(isinstance(rows,list) and 0<len(rows)<=5000, "词库为空或超过 5000 条")
    require(isinstance(entries,dict) and entries and icons.stat().st_size<=2_000_000, "图标表为空或过大")
    sources, names, mapped = set(), set(), set()
    for i,t in enumerate(rows,1):
        for field,limit in (("source",100),("target",150),("english",100),("legacyTarget",150)):
            v = t.get(field,"" if field=="legacyTarget" else None)
            require(isinstance(v,str) and len(v.encode("utf-16-le"))<=2*limit and
                    (field not in ("source","target") or v.strip()), f"词条 {i} 的 {field} 无效")
        key = t["source"].strip().casefold()
        require(key not in sources, f"重复 Source {t['source']} (第 {i} 条)")
        sources.add(key)
        require(t.get("kind") in ("name","phrase"),f"词条 {i} 的 Kind 无效")
        if t["kind"]=="name" and t["english"].strip():
            names.add(t["english"].strip().casefold())
    for name,item in entries.items():
        k = name.strip().casefold()
        require(k and k not in mapped, f"图标名称为空或重复 {name}")
        mapped.add(k)
        require(item.get("kind") in ("hero","item","ability","term"),f"图标 {name} 的 Kind 无效")
        uri = item.get("icon")
        require(image_path(uri) and len(uri)<=256 and re.fullmatch(r"(?:[a-z0-9_-]+/)*[a-z0-9_-]+\.(?:png|psd|svg|vsvg|vtex)",image_path(uri)) and archive_has_icon(uri,archive), f"无效图标或游戏资源不存在 {name} {uri}")
    missing = [t["source"] for t in rows if t["kind"]!="name" or t["english"].casefold() not in mapped]
    return dict(terms=len(rows),icons=len(mapped),sourcesWithoutIcon=len(missing),
                phrases=sum(t["kind"]=="phrase" for t in rows),canonicalNames=len(names),
                missingNames=sorted(names-mapped),unusedIcons=sorted(mapped-names))

def hero_coverage(log, folder):
    prefix = "HERO_PREVIEW "
    rows = [line[len(prefix):] for line in log.read_text("utf8",errors="replace").splitlines()
            if line.startswith(prefix)]
    require(len(rows) == 1, "缺少英雄预览与收发测试结果或重复运行")
    result = json.loads(rows[0])
    catalog = read(folder/"hero-correction.json")
    roster = {hero["english"] for hero in catalog["heroes"]}
    names = roster | set(catalog["localizedOnly"])
    aliases = [t for t in read(folder/"terms.json") if t["kind"] == "name" and
               t["english"] in names and t["source"] not in (t["english"], t["target"])]
    standalone = sum(not t["ambiguous"] or bool(t.get("outgoingStandalone")) for t in aliases)
    expected = dict(rosterCount=len(roster), localized=len(names), aliases=len(aliases),
                    standalone=standalone, receiveRequests=0)
    for key, value in expected.items():
        require(result.get(key) == value, f"英雄测试 {key} 应为 {value}，实际为 {result.get(key)}")
    require(result["receives"] >= 2*len(names) and result["sends"] >= 2*(4*len(names)+standalone)
            and result["checkedCases"] >= 13*len(names)+len(aliases)+standalone, "英雄测试覆盖不完整")
    return result

def equipment_coverage(log, folder):
    # Recount from the published catalog independently. A skipped suite must block release
    # even if the executable exits successfully or only the small smoke cases ran.
    prefix = "EQUIPMENT_STRESS "
    rows = [line[len(prefix):] for line in log.read_text("utf8",errors="replace").splitlines()
            if line.startswith(prefix)]
    require(len(rows)==1, "缺少装备压力测试结果或重复运行")
    result = json.loads(rows[0])
    icons = read(folder/"term-icons.json")["entries"]
    gear = {name.casefold() for name,entry in icons.items() if entry["kind"]=="item"}
    n = sum(1 for t in read(folder/"terms.json")
            if t.get("outgoingStandalone") and t["english"].casefold() in gear)
    require(n>=92, f"可测试的装备别名减少到 {n} 个，基线为 92 个")
    expected = dict(aliases=n, pairs=3*n*n, extended=12*n, negatives=7*n, total=3*n*n+19*n)
    for key,value in expected.items():
        require(result.get(key)==value, f"装备压力测试 {key} 应为 {value}，实际为 {result.get(key)}")
    return result

class Gate:
    def __init__(self,work):
        self.work = work
        self.logs = work/"logs"
        self.logs.mkdir()
        self.lock = threading.Lock()
        self.compiler_lock = threading.Lock()
        self.data = dict(status="RUNNING", checks={}, liveGame=False)
        self.env = {k:v for k,v in os.environ.items() if not k.startswith("DLT_")}
        self.env.update(PYTHONUTF8="1",PYTHONDONTWRITEBYTECODE="1",DOTNET_CLI_TELEMETRY_OPTOUT="1",
                        DEADLOCK_TRANSLATE_GAME=str(GAME),DLT_RESOURCE_VIEWER=str(VIEWER),
                        NODE_PATH=os.pathsep.join(map(str,[ROOT/"tests/node_modules",ART.parent/"tests/node_modules",
                                                           Path(os.getenv("NODE_PATH",ROOT/"node_modules"))])))

    def check(self, name, task):
        start = time.monotonic()
        record = {"status":"PASS"}
        try:
            result = task()
            if result is not None:
                record["result"] = result
        except Exception as exc:
            record.update(status="FAIL",error=str(exc)[:500])
        record["seconds"] = round(time.monotonic()-start,2)
        with self.lock:
            self.data["checks"][name] = record
            write(self.work/"report.json",self.data)
            print(record["status"],name,record.get("error",""),flush=True)
        return record["status"]=="PASS"

    def run(self,root,name,*args,env=None,timeout=300):
        path = self.logs/(name+".log")
        # A Windows scanner may briefly hold a newly built DLL or apphost. Keep
        # every failed attempt and never retry an assertion or a timed-out suite.
        # Scan queues can keep a fresh assembly open for several minutes.
        # The timeout below still applies to each actual test invocation.
        attempts = 28
        for attempt in range(attempts):
            with path.open("wb") as log:
                result = sp.run(list(map(str,args)),cwd=root,env=self.env| (env or {}),
                                stdout=log,stderr=sp.STDOUT,timeout=timeout)
            if not result.returncode:
                return
            msg = path.read_text("utf8",errors="replace")
            locked = any(t in msg for t in ("0x80070020", "being used by another process",
                "正在使用此文件", "Win32Exception (32)", "[WinError 32]"))
            if args[0] == "dotnet" and len(args)>1 and str(args[1]).endswith(".dll"):
                # Windows may temporarily deny assembly lookup in the freshly built output.
                # A missing reference is only transient if that exact dependency is present.
                missing = re.search(r"FileNotFoundException: Could not load file or assembly '([\w.\-]+),", msg)
                if missing and (Path(args[1]).parent/(missing.group(1)+".dll")).is_file():
                    locked = True
            if args[0] == "node" and "--test" in args:
                locked = bool(re.search(r"(?m)^Error: spawn EBUSY\s*$", msg))
            if (attempt+1 == attempts or os.name != "nt" or args[0] not in ("dotnet","node") or not locked
                    or re.search(r"(?mi)^FAIL\b|AssertionError|AssertException", msg)):
                break
            shutil.copyfile(path,self.logs/(name+f".locked-{attempt+1}.log"))
            time.sleep(min(20,2+2*attempt))
        require(result.returncode==0, f"退出码 {result.returncode}，见 logs/{name}.log")

    def start_runtime(self, *args, **kwargs):
        for attempt in range(28):
            try:
                return sp.Popen(*args, **kwargs)
            except OSError as exc:
                if getattr(exc, "winerror", None) != 32 or attempt == 27:
                    raise
                time.sleep(min(20,2+2*attempt))

    def root(self,edition):
        return self.work/edition

    def runtime(self,edition):
        v = read(self.root(edition)/"version.json")
        return self.root(edition)/"dist"/("DeadlockTranslate-"+v["version"] if edition=="Full" else "DeadlockTranslate-Lite-"+v["liteVersion"])

    def prepare(self,edition):
        root = self.root(edition)
        from export_source import public_files
        for f in public_files(ROOT):
            dest = root/f.relative_to(ROOT)
            dest.parent.mkdir(parents=True,exist_ok=True)
            shutil.copyfile(f,dest)
        (root/"artifacts").mkdir()
        (root/"artifacts/pairing.key").write_text(secrets.token_hex(24),"ascii")
        lite = edition=="Lite"
        for step in ("build_terms","build_hero_labels","build_chat_terms","verify_lexicon_consistency","build_identity","release_history"):
            opts = ["--lite"] if lite and step in ("build_identity","release_history") else []
            if step=="verify_lexicon_consistency":
                opts = ["--chat","artifacts/chat/MessageTerms.tsv"]
            self.run(root,edition+"-"+step,sys.executable,"scripts/"+step+".py",*opts)
        tsc = next(p for p in [ROOT/"src/Settings/node_modules/typescript/bin/tsc",
            TOOLS/edition/"srcroot/src/Settings/node_modules/typescript/bin/tsc",
            ART.parent/"src/Settings/node_modules/typescript/bin/tsc"] if p.is_file())
        self.run(root/"src/Settings",edition+"-tsc","node",tsc,"-p","tsconfig.lite.json" if lite else "tsconfig.json")
        ident = read(root/"build-info.json")
        self.run(root,edition+"-publish","dotnet","publish","src/Bridge",*DOT,
                 "-r","win-x64","--self-contained","true","-p:PublishSingleFile=true",
                 "-p:IncludeNativeLibrariesForSelfExtract=true",*(["-p:LiteEdition=true","-p:Version="+ident["version"]] if lite else []),
                 "-o",self.runtime(edition))
        dest = self.runtime(edition)
        if not lite:
            self.voice()
            maintenance = "Backup-Maintenance.ps1"
            shutil.copyfile(root/"scripts"/maintenance, dest/maintenance)
            require(digest(root/"scripts"/maintenance)==digest(dest/maintenance),"备份维护组件校验失败")
        if lite:
            shutil.copyfile(root/"src/Bridge/wwwroot/lite.html",dest/"wwwroot/index.html")
        shutil.copyfile(root/"artifacts/chat/MessageTerms.provenance.json",dest/"chat-terms-provenance.json")
        message_terms = (root/"artifacts/chat/MessageTerms.tsv").read_bytes()
        require(100 <= len(message_terms) <= 4_800_000 and
                (dest/"DeadlockTranslate.exe").read_bytes().count(message_terms)==1,
                "后台缺少完整的内嵌聊天词库")
        for rel in ("artifacts/pairing.key","build-info.json"):
            shutil.copyfile(root/rel,dest/Path(rel).name)
        for rel in ("data/terms.json","data/term-icons.json","data/hero-correction.json","wwwroot/app.js","wwwroot/index.html"):
            source = "wwwroot/lite.html" if lite and rel=="wwwroot/index.html" else rel
            require(digest(root/"src/Bridge"/source)==digest(dest/rel),f"发布文件不一致 {rel}")
        return dict(buildId=ident["buildId"],exeSha256=digest(dest/"DeadlockTranslate.exe"))

    def voice(self):
        root = self.root("Full")
        self.run(root,"Full-voice","dotnet","publish","src/VoiceWorker",*DOT,
                 "-r","win-x64","--self-contained","true","-p:PublishSingleFile=true",
                 "-p:IncludeNativeLibrariesForSelfExtract=true","-p:VoiceIncludeCuda=true",
                 "-o",self.runtime("Full")/"voice")

    def csharp(self):
        root = self.root("Full")
        projects = sorted((root/"tests").rglob("*.csproj"))
        require(any(p.stem=="HeroChatPipelineTests" for p in projects),"缺少装备压力测试项目")
        self.data["projects"] = [str(p.relative_to(root)) for p in projects]
        # Build shared references once in this clean tree. Rebuilding the
        # same reference assembly for every suite races Windows file scanners.
        for project in ("Bridge","Installer"):
            self.run(root,"test-ref-"+project,"dotnet","build","src/"+project,*DOT)
        # Finish copying newly built dependencies before executing the console
        # tests. Queue each successful build exactly once, keeping the outputs
        # isolated per project and preserving failures in the final report.
        pending = []
        for proj in projects:
            name = "cs-"+proj.stem
            xml = proj.read_text(encoding="utf-8-sig")
            if proj.stem=="SteamLaunchFixture":
                self.check(name, lambda: self.run(root,name,"dotnet","publish",proj,*DOT,
                                                   "-o",root/"artifacts/Steam fixture 中文"))
                continue
            if "Microsoft.NET.Test.Sdk" in xml or re.search(r"<IsTestProject>\s*true",xml,re.I):
                def test_project():
                    self.run(root,name,"dotnet","test",proj,*DOT,"--logger","trx","--results-directory",self.work/name)
                    import xml.etree.ElementTree as ET
                    require(any(ET.parse(p).findall(".//{*}UnitTestResult") for p in (self.work/name).glob("*.trx")),"没有执行任何测试")
                self.check(name,test_project)
                continue
            refs = re.findall(r'ProjectReference\s+Include="([^"]+)"',xml)
            known = all(Path(ref.replace(chr(92),"/")).stem in {"Bridge","Installer"} for ref in refs)
            flags = ["--no-dependencies"] if refs and known else []
            built = self.check("build-"+name, lambda: self.run(root,"build-"+name,"dotnet","build",proj,*DOT,*flags))
            pending.append((name,proj,built))

        for name,proj,built in pending:
            def execute_project():
                require(built, "测试项目编译失败 "+proj.stem)
                assemblies = list((proj.parent/"bin/Release").glob("*/"+proj.stem+".dll"))
                require(len(assemblies)==1,"找不到唯一测试程序集 "+proj.stem)
                if proj.stem=="CoreTests":
                    return self.core_tests(root,name,assemblies[0])
                args = {"HeroNameCorrectionTests":["src/Bridge/data/terms.json",root/"artifacts"],
                        "HeroChatPipelineTests":["src/Bridge/data/terms.json"],
                        "FirstSetupBridgeTests":[self.runtime("Full")/"DeadlockTranslate.exe","full"]}.get(proj.stem,[])
                self.run(root,name,"dotnet",assemblies[0],*args)
                if proj.stem=="HeroChatPipelineTests":
                    log, folder = self.logs/(name+".log"), self.runtime("Full")/"data"
                    return dict(equipment_coverage(log, folder), heroes=hero_coverage(log, folder))
            self.check(name,execute_project)

    def core_tests(self,root,name,assembly):
        # Bind our own loopback fixture so this suite cannot silently skip
        # the send path or accidentally contact another service on port 17870.
        path = self.logs/"fake-llm.log"
        with path.open("wb") as log:
            proc = sp.Popen(["node","tests/fake-llm.cjs"],cwd=root,env=self.env|{"DLT_FAKE_LLM_PORT":"0"},
                            stdout=log,stderr=sp.STDOUT)
            try:
                for _ in range(150):
                    require(proc.poll() is None, "本地模拟服务提前退出")
                    match = re.search(rb"listening on http://127\.0\.0\.1:(\d+)\r?\n",path.read_bytes())
                    if match: break
                    time.sleep(.1)
                else: raise RuntimeError("本地模拟服务启动超时")
                port = int(match.group(1))
                require(0 < port <= 65535, "无效的本地模拟端口")
                self.run(root,name,"dotnet",assembly,env={"DLT_FAKE_LLM_PORT":str(port)})
                require(b"fake-llm request " in path.read_bytes() and b"SKIP:" not in (self.logs/(name+".log")).read_bytes(),
                        "未验证本地模拟服务的发送链路")
            finally:
                if proc.poll() is None: proc.terminate()
                proc.wait(timeout=15)

    def javascript(self,live=False):
        root = self.root("Full")
        full,lite = map(self.runtime,EDITIONS)
        env = dict(DLT_TEST_RUNTIME=str(full),DLT_TEST_FULL_RUNTIME=str(full),DLT_TEST_LITE_RUNTIME=str(lite),
            DLT_UPDATE_TEST_LITE_JS=str(lite/"wwwroot/app.js"),
            DLT_FULL_UI_RUNTIME=str(full),DLT_LITE_UI_RUNTIME=str(lite),DLT_HERO_UI_OUTPUT=str(self.work/"hero-ui"))
        paths = sorted(p for p in (root/"tests").rglob("*") if p.is_file() and
                       p.name.endswith((".test.cjs",".test.js",".test.mjs")) and "node_modules" not in p.parts)
        require(paths,"没有找到 JS 测试")
        self.data["nodeFiles"] = len(paths)
        server = {"admin-ui","bridge-transition","browser","diagnostics-http","hotkey-browser",
                  "https","in-game-page","language-browser","providers","outgoing-http"}
        external = {"providers","outgoing-http"}
        def single(p):
            tag = p.name.split(".test.")[0]
            name = "js-"+str(p.relative_to(root/"tests")).replace("\\","-").replace("/","-")
            extra = dict(env)
            if tag=="lite-settings":
                extra["DLT_TEST_RUNTIME"] = str(lite)
            if tag in external and not live:
                self.data.setdefault("liveOnly",[]).append(p.name)
                return
            if tag in external:
                extra["DLT_ALLOW_REAL_API"]="1"
            def execute():
                def start():
                    self.run(root,name,"node","--test","--test-timeout=120000",p,env=extra,timeout=155)
                    output = (self.logs/(name+".log")).read_text("utf8",errors="replace")
                    require(not re.search(r"(?m)^(?:#|ℹ) (?:tests 0|skipped [1-9]|todo [1-9])",output),"存在未执行的测试")
                if tag not in server:
                    return start()
                state = root/"artifacts"/("state-"+tag)
                state.mkdir()
                if tag=="hotkey-browser":
                    write(state/"settings.json",{"outgoingHotkey":"Ctrl+Enter"})
                extra["DLT_TLS_TEST_STATE"]=str(state)
                http,tls = (17865,17917) if tag=="providers" else (17868,17869)
                with socket.socket() as probe:
                    probe.bind(("127.0.0.1",http))
                proc = self.start_runtime([full/"DeadlockTranslate.exe","--no-shell","--no-hotkey","--port",str(http),
                    "--https-port",str(tls),"--data-dir",state],cwd=full,env=self.env,stdout=sp.DEVNULL,stderr=sp.DEVNULL)
                try:
                    fetch = urllib.request.build_opener(urllib.request.ProxyHandler({}))
                    for _ in range(100):
                        require(proc.poll() is None,"测试后台提前退出")
                        try:
                            with fetch.open(f"http://localhost:{http}/health",timeout=1) as res:
                                if res.status==200: break
                        except OSError:
                            time.sleep(.1)
                    else:
                        raise RuntimeError("测试后台启动超时")
                    start()
                finally:
                    if proc.poll() is None: proc.terminate()
                    proc.wait(timeout=15)
            self.check(name,execute)
        parallel = [p for p in paths if p.name.split(".test.")[0] not in server|{"lifecycle","compatibility-http",
            "expired-certificate","steam-launch","upgrade-0623-http","first-setup-ui","backup-maintenance-http-ui",
            "community-ui","keepalive-http-ui","lite-settings"}]
        with concurrent.futures.ThreadPoolExecutor(max_workers=3) as pool:
            list(pool.map(single,parallel))
        for p in paths:
            if p not in parallel: single(p)
        self.check("hero-ui",lambda:self.run(root,"hero-ui","node","tests/hero-correction-ui.cjs",env=env))

    def compile_vpk(self, edition):
        """Use the normal Source 2 build in the isolated gate, with its own fresh key."""
        from vpk import Vpk
        sdk = Path(self.env["CSDK_GAME"]).resolve(strict=True)
        root, runtime = self.root(edition), self.runtime(edition)
        lite = edition=="Lite"
        compiler = sdk/"bin/win64/resourcecompiler.exe"
        tools = ROOT/"tools/vpkedit"
        require(compiler.is_file() and (tools/"vpkeditcli.exe").is_file(),"缺少编译器或 VPKEdit")
        shutil.copytree(tools,root/"tools/vpkedit")
        initial = read(runtime/"build-info.json")
        # The two editions share the same Source 2 tool DLLs via junctions.
        # Keep the other build and verification work parallel.
        with self.compiler_lock:
            self.run(root,edition+"-vpk","powershell.exe","-NoProfile","-NonInteractive","-ExecutionPolicy",
                "Bypass","-File",root/"scripts/build.ps1","-Compiler",compiler,"-CorePath",sdk/"core",
                "-ModBinPath",sdk/"citadel/bin","-GamePath",GAME,"-ModOnly",*(["-Lite"] if lite else []),timeout=900)
        require(initial==read(runtime/"build-info.json")==read(root/"build-info.json"),"资源和后台构建编号不一致")
        for name in ("terms.json","term-icons.json","hero-correction.json"):
            require(digest(root/"src/Bridge/data"/name)==digest(runtime/"data"/name),"编译时词库发生变化 "+name)
        key = (root/"artifacts/pairing.key").read_bytes().strip()
        require(len(key)==48 and key==(runtime/"pairing.key").read_bytes().strip(),"资源配对不一致")
        area = root/"artifacts/gate-vpk"
        area.mkdir()
        addon = root/"artifacts"/("addon-lite" if lite else "addon")
        compiled = addon/"game/citadel"
        pack = root/"artifacts"/("pack-"+runtime.name)
        vpk = runtime/"dlt_translate_dir.vpk"
        archive = Vpk(vpk)
        require(len(archive.entries)==(15 if lite else 24) and set(archive.entries)=={
            f.relative_to(pack).as_posix() for f in pack.rglob("*") if f.is_file()},"资源列表不一致")
        for name in archive.entries:
            require(archive.read(name)==(compiled/name).read_bytes()==(pack/name).read_bytes(),name)
        decoded = {}
        for stem in ["dlt_chat","dlt_settings_window"]+([] if lite else ["dlt_build_transport"]):
            js = area/(stem+".js")
            self.run(root,edition+"-decode-"+stem,VIEWER,"-i",vpk,"-d","-f","panorama/scripts/"+stem+".vjs_c",
                     "-o",js,"--game",compiled/"gameinfo.gi")
            text = js.read_text("utf8")
            source = addon/"content/citadel/panorama/scripts"/js.name
            require(text==source.read_text("utf8") and key in js.read_bytes() and "__PAIRING__" not in text,stem)
            if stem=="dlt_chat":
                require(initial["buildId"] in text and "var LITE = "+str(lite).lower()+";" in text
                        and "__DLT_" not in text and text.count(key.decode("ascii"))==2,"聊天脚本配对或版本不符")
            self.run(root,edition+"-syntax-"+stem,"node","--check",js)
            decoded[stem] = digest(js)
        shutil.copyfile(vpk,area/vpk.name)
        write(area/"proof.json",dict(buildId=initial["buildId"],sha256=digest(vpk),resources=len(archive.entries),
            compilerSha256=digest(compiler),decoded=decoded,checksums=True,paired=True))

    def vpk(self,edition):
        root = self.root(edition)
        if self.env.get("CSDK_GAME"):
            self.compile_vpk(edition)
        else:
            self.run(root,edition+"-vpk",sys.executable,ROOT/"scripts/gate_vpk.py",edition,TOOLS)
        area = root/"artifacts/gate-vpk"
        proof = read(area/"proof.json")
        require(proof["buildId"]==read(self.runtime(edition)/"build-info.json")["buildId"],"版本标记不一致")
        target = self.runtime(edition)/"dlt_translate_dir.vpk"
        shutil.copyfile(area/target.name,target)
        require(digest(target)==proof["sha256"],"VPK 校验不一致")
        self.run(root,edition+"-polling","node","--test","tests/idle-polling.test.cjs",
                 env={"DLT_CHAT_TEST_SOURCE":str(area/"dlt_chat.js")})
        return proof

    def packed_chat(self, edition):
        # Test only a fresh fixture profile and a built binary. Do not use a
        # running user instance, live game chat, global hotkeys or cloud APIs.
        root = self.root(edition)
        runtime = self.runtime(edition)
        name = "packed-chat-" + edition
        state = root / "artifacts" / "state-packed-chat"
        state.mkdir()
        write(state / "settings.json", {"enabled": True, "outgoingEnabled": True, "outgoingTermHints": True})
        with socket.socket() as http, socket.socket() as tls:
            http.bind(("127.0.0.1", 0))
            tls.bind(("127.0.0.1", 0))
            port, secure = http.getsockname()[1], tls.getsockname()[1]
        proc = self.start_runtime([runtime / "DeadlockTranslate.exe", "--no-shell", "--no-hotkey",
                         "--port", str(port), "--https-port", str(secure), "--data-dir", state,
                         "--pairing-file", root / "artifacts/pairing.key"],
                        cwd=runtime, env=self.env, stdout=sp.DEVNULL, stderr=sp.DEVNULL)
        try:
            fetch = urllib.request.build_opener(urllib.request.ProxyHandler({}))
            for _ in range(100):
                require(proc.poll() is None, "测试后台提前退出")
                try:
                    with fetch.open(f"http://localhost:{port}/health", timeout=1) as res:
                        if res.status == 200: break
                except OSError:
                    time.sleep(.1)
            else:
                raise RuntimeError("测试后台启动超时")
            self.run(root, name, "node", "tests/packed-chat.cjs", port, timeout=90)
            return read(self.logs / (name + ".log"))
        finally:
            if proc.poll() is None: proc.terminate()
            proc.wait(timeout=15)

    def prerequisites(self):
        root = self.root("Full")
        self.run(root,"npm",shutil.which("npm.cmd") or "npm","ci","--prefix","tests",
                 "--offline","--ignore-scripts","--no-audit","--no-fund")
        self.run(root,"debug","dotnet","build","src/Bridge","-c","Debug","-p:NuGetAudit=false")
        rel = "artifacts/send-ui-recovery-20261026/before/mod/panorama/scripts/dlt_chat.js"
        original = next((p/rel for p in (ROOT, ART.parent) if (p/rel).is_file()), None)
        if original:
            (root/rel).parent.mkdir(parents=True,exist_ok=True)
            shutil.copyfile(original,root/rel)
        self.data["references"] = dict(reader="2026-10-26" if original else "same-source-without-budget",
            stylesheet="current-publish",background="current-settings-page")

    def lite_setup(self):
        root = self.root("Lite")
        version = read(root/"version.json")["liteVersion"]
        self.run(root,"first-setup-Lite","dotnet","run","--project","tests/FirstSetupBridgeTests",
                 *DOT,"-p:LiteEdition=true","-p:Version="+version,"--",
                 self.runtime("Lite")/"DeadlockTranslate.exe","lite")

    def execute(self,live):
        from vpk import Vpk
        archive = Vpk(GAME/"game/citadel/pak01_dir.vpk")
        folder = ROOT/"src/Bridge/data"
        if any((folder/f).exists() for f in ("terms.json","term-icons.json")):
            self.check("catalog-source",lambda:catalog(folder,archive))
        def edition(e):
            if not self.check("build-"+e,lambda:self.prepare(e)):
                return False
            self.check("catalog-"+e,lambda:catalog(self.runtime(e)/"data",archive))
            if self.check("vpk-"+e, lambda: self.vpk(e)):
                self.check("packed-chat-"+e, lambda: self.packed_chat(e))
            return True
        with concurrent.futures.ThreadPoolExecutor(max_workers=2) as pool:
            full,lite = pool.map(edition,EDITIONS)
        if not full:
            raise RuntimeError("完整版构建未完成，无法运行测试")
        if lite:
            def consistent():
                for filename in ("terms.json","term-icons.json","hero-correction.json"):
                    a,b = (self.runtime(e)/"data"/filename for e in EDITIONS)
                    require(read(a)==read(b),f"两个版本的 {filename} 不一致")
                    if (folder/filename).exists():
                        require(read(a)==read(folder/filename),f"{filename} 和重新生成结果不同")
            self.check("catalog-consistency",consistent)
            self.check("first-setup-Lite",self.lite_setup)
        self.check("chat-module-assembly",lambda:self.run(self.root("Full"),"chat-module-assembly",
            sys.executable,"-B","tests/build-identity.test.py"))
        self.check("js-prerequisites",self.prerequisites)
        self.csharp()
        self.check("installer-delta",lambda:self.run(self.root("Full"),"installer-delta",
            sys.executable,"-B","tests/build-delta.test.py","tests/ReleaseUpdateTests/bin/Release/net10.0/ReleaseUpdateTests.dll"))
        self.javascript(live)
        observed = self.data["checks"]
        require(len([k for k in observed if k.startswith("cs-")])==len(self.data["projects"]), "C# 测试项目未全部执行")
        require(len([k for k in observed if k.startswith("js-") and k!="js-prerequisites"])+
                len(self.data.get("liveOnly",[]))==self.data["nodeFiles"],"JS 测试清单与执行数量不一致")

def summary(work,data):
    lines = ["# 同频发版自检", "", "**"+data["status"]+"**", "",
             f"通过 {data['passed']} 项，失败 {len(data['failed'])} 项。"]
    if "fatal" in data: lines.extend(["", "运行中断。"+data["fatal"]])
    stress = data["checks"].get("cs-HeroChatPipelineTests",{}).get("result")
    if stress:
        if heroes := stress.get("heroes"):
            lines.extend(["", f"英雄预览覆盖 {heroes['localized']} 组本地化正名和 {heroes['aliases']} 个别称。"
                          f"空缓存接收 {heroes['receives']} 例，翻译服务请求 {heroes['receiveRequests']} 次。"])
        lines.extend(["",f"装备识别压力测试覆盖 {stress['aliases']} 个别名，共 {stress['total']} 例。"
                      f"其中两两组合 {stress['pairs']} 例，口语变体 {stress['extended']} 例，"
                      f"误触反例 {stress['negatives']} 例。每例均核对浮窗顺序和发送前词条保护。"])
    overview = data["checks"].get("catalog-Full",{}).get("result")
    if overview:
        lines.extend(["",f"词库共 {overview['terms']} 条，图标表共 {overview['icons']} 项。"
                      f"没有图标的词条共 {overview['sourcesWithoutIcon']} 条，包含 {overview['phrases']} 条短语。",
                      "缺少图标的标准专名有 "+("、".join(overview["missingNames"]) or "0 个")+"。"])
    for edition in EDITIONS:
        entry = data["checks"].get("build-"+edition,{}).get("result")
        if entry: lines.extend(["",f"{edition} 构建号为 "+entry["buildId"]+"。"])
    if "references" in data:
        reader = "2026-10-26 原始快照" if data["references"]["reader"]=="2026-10-26" else "当前源码关闭读取预算的受控对照（缺少原始快照）"
        lines.extend(["", "读取性能参照为"+reader+"。仅比较模拟查找耗时，不代表游戏帧率。",
                      "样式表已按本轮发布目录设置检查，背景测试使用当前设置页。两项都不验证历史界面是否一致。"])
    if data.get("liveOnly"):
        lines.extend(["","未启用真实翻译服务测试。","",*["- "+t for t in data["liveOnly"]]])
    lines.extend(["","检查范围包括本机后台和游戏资源包。未启动游戏，也未生成对外发布的安装器。"])
    if data["failed"]:
        lines.extend(["","## 失败项",""])
        for key in data["failed"]:
            lines.append(f"- {key}　{data['checks'][key]['error']}")
    (work/"summary.md").write_text("\n".join(lines)+"\n","utf8")

def main():
    cli=argparse.ArgumentParser(description=__doc__)
    cli.add_argument("--output",type=Path,default=ROOT/"artifacts/release-checks")
    cli.add_argument("--live",action="store_true",help="显式允许两个真实翻译服务测试")
    opts=cli.parse_args()
    opts.output.mkdir(parents=True,exist_ok=True)
    work=Path(tempfile.mkdtemp(prefix=time.strftime("%Y%m%d-%H%M%S-"),dir=opts.output.resolve()))
    gate=Gate(work)
    print(work,flush=True)
    gate.data["mode"]="live" if opts.live else "local"
    write(work/"report.json",gate.data)
    try:
        gate.execute(opts.live)
    except Exception as exc:
        gate.data["fatal"]=str(exc)
        print("ERROR",exc,flush=True)
    failed=[k for k,v in gate.data["checks"].items() if v["status"]!="PASS"]
    blocked=bool(failed or "fatal" in gate.data)
    gate.data.update(status="BLOCKED" if blocked else "PASS" if opts.live else "LOCAL_PASS",
                     failed=failed,passed=len(gate.data["checks"])-len(failed))
    write(work/"report.json",gate.data)
    summary(work,gate.data)
    print(gate.data["status"],work/"report.json",flush=True)
    if gate.data.get("liveOnly"): print("未运行外部服务测试",gate.data["liveOnly"])
    return int(blocked)

if __name__=="__main__":
    sys.exit(main())
