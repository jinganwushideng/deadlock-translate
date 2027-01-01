using DeadlockTranslate.Setup;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
if (args is ["--unified-log-fixture", var unifiedFixtureRoot])
{
    UnifiedLogFixture.Run(Path.GetFullPath(unifiedFixtureRoot));
    return;
}
var root=Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,"../../../../../"));var temp=Path.Combine(root,"artifacts","gui-package-tests-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(temp);int passed=0;
void Check(bool v,string n){if(!v)throw new Exception(n);passed++;Console.WriteLine("PASS "+n);}
HistoryFixture.Run(temp,Check);
UnifiedLogFixture.Run(Path.Combine(temp,"unified"));
var history=ReleaseHistory.Load();
var lite = DeadlockTranslate.BuildInfo.IsLite;
Check(history.Current.Version==InstallerVersion.Current,"embedded release notes select current installer version");
var queuedArgs = new[] { "--queued-update", "0.0.0", new string('a', 64), "1234" };
Check(QueuedInstallRequest.Parse(queuedArgs,0).BackendPid==1234,"installer recognizes a newer queued update and its backend process");
await QueuedUpdateFixture.Run(Check);
await QueuedUpdateFixture.Cleanup(temp,Check);
queuedArgs[1]=InstallerVersion.Current;
try { QueuedInstallRequest.Parse(queuedArgs,0); throw new InvalidOperationException("same-version queued update accepted"); }
catch(ArgumentException) { Console.WriteLine("PASS same-version queued launch is rejected"); }
var announcements=new InstallerAnnouncement(Path.Combine(temp,"announcement-marker"));
Check(announcements.ShouldShow("0.6.24"),"first launch of a version needs an announcement");announcements.MarkSeen("0.6.24");
Check(!new InstallerAnnouncement(Path.Combine(temp,"announcement-marker")).ShouldShow("0.6.24"),"moving or reopening an installer version cannot repeat its announcement");
Check(announcements.ShouldShow("0.6.25"),"a later version has its own first-open announcement");announcements.MarkSeen("0.6.25");
Check(!announcements.ShouldShow("0.6.24")&&!announcements.ShouldShow("0.6.25"),"announcement history survives alternating installer versions");
var firstRevision=InstallerAnnouncement.ContentRevision(history.Current);
Check(announcements.ShouldShow("0.6.24",firstRevision),"legacy version-only marker does not hide revised same-version notes");
announcements.MarkSeen("0.6.24",firstRevision);
Check(!new InstallerAnnouncement(Path.Combine(temp,"announcement-marker")).ShouldShow("0.6.24",firstRevision),"same content remains seen when installer is moved or reopened");
Check(firstRevision==InstallerAnnouncement.ContentRevision(history.Current with{Changes=history.Current.Changes.ToArray()}),"announcement identity depends on content rather than array identity");
var secondRevision=InstallerAnnouncement.ContentRevision(history.Current with{Title=history.Current.Title+" 修订"});
Check(announcements.ShouldShow("0.6.24",secondRevision),"same version with changed announcement displays once again");
announcements.MarkSeen("0.6.24",secondRevision);
Check(!announcements.ShouldShow("0.6.24",firstRevision)&&!announcements.ShouldShow("0.6.24",secondRevision),"alternating same-version revisions keep their read state");
Check(!announcements.ShouldShow("0.6.24"),"revision-aware marker remains compatible with version-only checks");
var noticeRevision=InstallerAnnouncement.ContentRevision(history.Current,GameUpdateNoticeWindow.Content);
announcements.MarkSeen(history.Current.Version,firstRevision);
Check(announcements.ShouldShow(history.Current.Version,noticeRevision),"users who read the old release notes still see the new update reminder");
announcements.MarkSeen(history.Current.Version,noticeRevision);
Check(!announcements.ShouldShow(history.Current.Version,noticeRevision),"the new update reminder appears once per version and content");
if (lite)
{
 Check(history.Entries.Any(e=>e.Version=="0.1.1"&&e.Changes.Any(x=>x.Contains("自定义"))),"Lite history retains custom translation prompts");
 Check(history.Entries.Any(e=>e.Version=="0.1.0")&&history.Entries.All(e=>e.Version.StartsWith("0.1.")),"Lite history retains its independent release line");
}
else
{
 Check(history.Entries.Any(e=>e.Version=="0.7.3"&&e.Title.Contains("体检")&&e.Changes.Any(x=>x.Contains("中断"))&&e.Changes.Any(x=>x.Contains("更新"))),"0.7.3 announcement retains interruption recovery and update checks");
 Check(history.Entries.Any(e=>e.Version=="0.7.4"&&e.Changes.Any(x=>x.Contains("DeepSeek"))&&e.Changes.Any(x=>x.Contains("Steam"))),"0.7.4 announcement includes presets and Steam launch fixes");
 Check(history.Entries.Any(e=>e.Version=="0.6.24"&&e.Changes.Any(x=>x.Contains("备份"))),"previous backup-cleanup update remains in history");
 Check(Enumerable.Range(0,21).All(i=>history.Entries.Any(e=>e.Version=="0.6."+i)),"all existing 0.6.x releases remain in installer history");
 Check(history.Entries.Any(e=>e.Version=="0.5.0")&&history.Entries.Any(e=>e.Version=="0.4.0"),"earlier release and source-only records remain available");
}
Check(typeof(ReleaseNotesWindow).Assembly.GetManifestResourceNames().Contains("community-qr.png"),"feedback QR is embedded for offline display");
for (int chapter = 0; chapter < 4; chapter++)
{
    using var art = typeof(StepNavigation).Assembly.GetManifestResourceStream($"story/scene{chapter}.png");
    Check(art is { Length: > 0 }, $"installer navigation scene {chapter} is embedded");
}
using(var maintenance=typeof(ReleaseNotesWindow).Assembly.GetManifestResourceStream("scripts/Backup-Maintenance.ps1")){
 Check(maintenance!=null,"backup maintenance helper is embedded in the offline installer");
 using var reader=new StreamReader(maintenance!);Check(reader.ReadToEnd().Contains("function Invoke-DltBackupCleanup"),"embedded helper contains the shared cleanup policy");
}
Check(history.Entries.Select(e=>e.Version).Distinct().Count()==history.Entries.Count,"repeated same-version changelog sections appear as one selectable version");
foreach(var name in new[]{"../outside","/absolute","C:/drive","a/b:stream","a/CON.txt","a/trailing.","a/space ","a//b","a/../b"}){bool failed=false;try{Package.SafePath(temp,name);}catch(InvalidDataException){failed=true;}Check(failed,"unsafe path rejected "+name);}
Check(Package.SafePath(temp,"中文 空格/file.txt").StartsWith(temp),"Unicode paths remain inside chosen root");
var audit=new InstallerAudit(temp);var secret="sk-"+new string('X',32);audit.Record("failure",new{message="Authorization: Bearer "+secret});
using(var json=JsonDocument.Parse(audit.Export())){Check(!audit.Export().Contains(secret),"diagnostic export redacts credential formats");Check(json.RootElement.GetProperty("events")[0].GetProperty("data").TryGetProperty("architecture",out _),"diagnostics include architecture and version");}
if(!args.Contains("--isolated"))using(var identity=System.Security.Principal.WindowsIdentity.GetCurrent()){
 var value=new ResumeState(identity.User!.Value,"fixture",DateTimeOffset.UtcNow,"install",@"D:\游戏",@"D:\Apps\中文",@"D:\Steam","123",false,true,true,true,false,false);
 var file=value.Save();var restored=ResumeState.Load(file,value.Owner,value.Version);Check(restored==value&&!File.Exists(file),"administrator resume retains whitelisted choices and consumes owned file");
 foreach(var bad in new[]{value with{Owner="S-1-5-invalid"},value with{Version="old"},value with{Created=DateTimeOffset.UtcNow.AddHours(-1)},value with{Mode="execute"}}){file=bad.Save();bool rejected=false;try{ResumeState.Load(file,value.Owner,value.Version);}catch(IOException){rejected=true;}finally{File.Delete(file);}Check(rejected,"invalid resume owner version age or mode rejected");}
 bool outside=false;try{ResumeState.Load(Path.Combine(temp,"resume-"+Guid.NewGuid().ToString("N")+".json"),value.Owner,value.Version);}catch(IOException){outside=true;}Check(outside,"resume file outside installer state rejected");
}
string Make(string id,bool badHash=false,string? extra=null,bool duplicate=false){
 var archive=Path.Combine(temp,id+".zip");using var zip=ZipFile.Open(archive,ZipArchiveMode.Create);var files=new List<object>();
 foreach(var name in new[]{"DeadlockTranslate.exe","dlt_translate_dir.vpk","pairing.key","wwwroot/index.html","data/terms.json"}){var bytes=System.Text.Encoding.UTF8.GetBytes("fixture "+name);using(var s=zip.CreateEntry("package/"+name).Open())s.Write(bytes);files.Add(new{file=name,sha256=badHash?new string('0',64):Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant()});}
 using(var writer=new StreamWriter(zip.CreateEntry("package/package-manifest.json").Open()))writer.Write(JsonSerializer.Serialize(new{version="0.6.8",files}));
 if(extra!=null)using(zip.CreateEntry(extra).Open()){}
 if(duplicate)using(zip.CreateEntry("package/PAIRING.KEY").Open()){}
 return archive;
}
var good=Package.Extract(Make("valid"),Path.Combine(temp,"valid"),CancellationToken.None);Check(File.Exists(Path.Combine(good,"wwwroot/index.html")),"valid archive extracted and every file hash verified");
foreach(var c in new[]{("bad-hash",true,(string?)null,false),("zip-slip",false,"../outside.txt",false),("case-alias",false,null,true),("unlisted",false,"package/extra.txt",false)}){
 bool failed=false;try{Package.Extract(Make(c.Item1,c.Item2,c.Item3,c.Item4),Path.Combine(temp,c.Item1),CancellationToken.None);}catch(InvalidDataException){failed=true;}Check(failed,"bad archive rejected "+c.Item1);
}
using(var cancel=new CancellationTokenSource()){cancel.Cancel();bool cancelled=false;try{Package.Extract(Make("cancel"),Path.Combine(temp,"cancel"),cancel.Token);}catch(OperationCanceledException){cancelled=true;}Check(cancelled,"cancelled preparation cannot continue extracting");}
File.WriteAllText(Path.Combine(root,"artifacts","gui-package-tests.json"),JsonSerializer.Serialize(new{passed,realInstallation=false,certificateTrustChanged=false}));
{
 var settingsState=Path.Combine(temp,"settings-launch-state");Directory.CreateDirectory(settingsState);
 var runtime=Path.Combine(temp,"已安装 程序");Directory.CreateDirectory(runtime);
 var exe=Path.Combine(runtime,"DeadlockTranslate.exe");File.WriteAllText(exe,"fixture backend executable");
 File.WriteAllText(Path.Combine(settingsState,"install-manifest.json"),JsonSerializer.Serialize(new{runtimeFolder=runtime,version="0.7.3"}));
 File.WriteAllText(Path.Combine(runtime,"package-manifest.json"),JsonSerializer.Serialize(new{version="0.7.3",files=new[]{new{file="DeadlockTranslate.exe",sha256=Package.Hash(exe)}}}));
 System.Diagnostics.ProcessStartInfo? requested=null;
 await InstalledSettingsLauncher.OpenAsync(settingsState,info=>requested=info);
 Check(requested?.FileName==exe&&requested.WorkingDirectory==runtime&&requested.ArgumentList.SequenceEqual(new[]{"--settings"}),"browser settings uses the verified installed executable and existing settings startup argument");
 using (var session = new FirstSetupSession())
 {
  var id = session.Id;
  using var completed = EventWaitHandle.OpenExisting($"Local\\DLT-FirstSetup-{id}-completed");
  using var skipped = EventWaitHandle.OpenExisting($"Local\\DLT-FirstSetup-{id}-skipped");
  Check(Guid.TryParseExact(id,"N",out var parsed)&&parsed.ToString("N")==id&&session.Outcome==FirstSetupOutcome.Waiting,
      "installer owns an unsignaled completion and skip event for a lowercase first-setup ID");
  await InstalledSettingsLauncher.OpenAsync(settingsState,info=>requested=info,id);
  Check(requested?.ArgumentList.SequenceEqual(new[]{"--settings","--first-setup",id})==true,
      "first setup passes exactly the verified executable's settings and session arguments");
  using(var operationLock=File.Open(Path.Combine(settingsState,"installation-operation.lock"),FileMode.Open,FileAccess.ReadWrite,FileShare.None)){
   requested=null;
   try{await InstalledSettingsLauncher.OpenAsync(settingsState,info=>requested=info,id);}catch(IOException){}
   Check(requested==null,"first setup cannot launch while the installation worker holds the write lock");
  }
  completed.Set();
  Check(session.Outcome==FirstSetupOutcome.Completed&&completed.WaitOne(0)&&!skipped.WaitOne(0),
      "browser completion stays signaled until installer cleanup");
  session.Dispose();
  Check(!skipped.WaitOne(0),"completion does not mark the browser session skipped");
 }
 string abandonedId;
 using (var abandoned = new FirstSetupSession())
 {
  abandonedId=abandoned.Id;
  using var skipped = EventWaitHandle.OpenExisting($"Local\\DLT-FirstSetup-{abandonedId}-skipped");
  abandoned.Dispose();
  Check(skipped.WaitOne(0),"installer abandonment invalidates the session before releasing it");
  using var replacement = new FirstSetupSession();
  Check(replacement.Id!=abandonedId&&replacement.Outcome==FirstSetupOutcome.Waiting,"retry starts a separate unsignaled session");
 }
 Check(!EventWaitHandle.TryOpenExisting($"Local\\DLT-FirstSetup-{abandonedId}-skipped",out _),"obsolete event disappears after the final handle closes");
 bool invalidId=false;
 try{await InstalledSettingsLauncher.OpenAsync(settingsState,_=>throw new Exception("unexpected launch"),new string('A',32));}
 catch(ArgumentException){invalidId=true;}
 Check(invalidId,"launcher rejects an uppercase or noncanonical first-setup ID");
 File.AppendAllText(exe," changed");requested=null;bool rejected=false;
 try{await InstalledSettingsLauncher.OpenAsync(settingsState,info=>requested=info);}catch(IOException){rejected=true;}
 Check(rejected&&requested==null,"browser settings rejects an executable that differs from the installed package manifest");
}
Check(Wizard.ShouldOfferFirstSetup(JsonSerializer.SerializeToElement(new{mode="install",coreDone=true,firstSetup=true,complete=false,pendingSteam=true})),
    "optional Steam work does not suppress successful first core installation");
Check(new[]{"install","repair","uninstall"}.All(mode=>!Wizard.ShouldOfferFirstSetup(JsonSerializer.SerializeToElement(new{mode,coreDone=mode!="install",firstSetup=true}))),
    "failed core installs, repairs and uninstall results cannot open first setup");
Check(new[]{0x0005,0x0006,0x0018,0x0047,0x007E,0x0085,0x0086,0x001A,0x02E0,0x031E,0x031F,0x0320,0x0321}.All(Wizard.IsChromeRefreshMessage),
    "size, activation, non-client paint, display, DPI and DWM messages refresh the dark chrome");
Check(!new[]{0x0083,0x0084,0x0100,0x0101}.Any(Wizard.IsChromeRefreshMessage),
    "non-client hit testing and ordinary key messages do not trigger chrome refresh");
using (var fixture = new Package()) {
    Directory.CreateDirectory(fixture.Scripts);
    var script=Path.Combine(fixture.Scripts,"Installer-Workflow.ps1");
    var fixtureAudit=new InstallerAudit(temp);
    async Task Expect<T>(string body,string code) where T : Exception {
        File.WriteAllText(script,"param($RequestFile,$ResultFile)\r\n"+body);
        var runner=new Runner(fixture,_=>{},fixtureAudit,readTimeoutMilliseconds:typeof(T)==typeof(TimeoutException)?3000:60_000);
        bool failed=false;
        try { await runner.Run(new(){["action"]="inspect"}); }
        catch (T) { failed=true; }
        Check(failed&&fixtureAudit.Export().Contains(code,StringComparison.Ordinal),"worker supervision reports "+code);
    }
    await Expect<IOException>("exit 37","step-missing-result");
    await Expect<IOException>("[IO.File]::WriteAllText($ResultFile,'{')","step-invalid-result");
    // The older, shared trace must not be replayed on this run or the next run.
    var prior = Path.Combine(fixture.Root,"operations.jsonl");
    File.WriteAllText(prior,"""{"stage":"child-process","childProcess":{"script":"Update-Mod.ps1","stage":"core-update-preflight","outcome":"complete","exitCode":0}}""");
    await Expect<TimeoutException>("""
        $trace=$ResultFile.Replace('-result.json','-operations.jsonl')
        [IO.File]::WriteAllText($trace,'{"stage":"child-process","childProcess":{"script":"Configure-Steam.ps1","stage":"steam-uninstall-preview","outcome":"child-reported-failure","failureCode":"steam-no-game-record","exitCode":1}}')
        Start-Sleep -Seconds 20
        ""","step-timeout");
    await Expect<IOException>("exit 38","step-missing-result");
    var projected=DeadlockTranslate.SupplementalLogs.InstallerSession(fixtureAudit.Export());
    Check(projected.Split("child-process").Length==2 && projected.Contains("steam-no-game-record") &&
        !projected.Contains("core-update-preflight") && File.Exists(prior) && !Directory.EnumerateFiles(fixture.Root,"*-operations.jsonl").Any(),
        "timed out worker trace is consumed once and isolated from the previous request");
}
File.WriteAllText(Path.Combine(root,"artifacts","gui-package-tests.json"),JsonSerializer.Serialize(new{passed,realInstallation=false,certificateTrustChanged=false}));
Exception? uiError=null;
var uiThread=new Thread(()=>{
 try{
  ReviewRefreshFixture.Run(Check,temp);
  using var wizard=new Wizard(preview:true);var preview=Path.Combine(temp,"installer-ui.png");wizard.SavePreview(preview);
  using var layout=JsonDocument.Parse(File.ReadAllText(Path.ChangeExtension(preview,"layout.json")));
  Check(layout.RootElement.GetProperty("row").GetProperty("Height").GetInt32()>0,"input rows retain height after responsive layout");
  Check(layout.RootElement.GetProperty("mode").GetProperty("Height").GetInt32()<=layout.RootElement.GetProperty("row").GetProperty("Height").GetInt32(),"dropdown fits its input row");
  Check(layout.RootElement.GetProperty("updateHistoryAvailable").GetBoolean(),"release notes entry is visible without a settings or browser dependency");
  Check(new[]{"busy","error","locations","review","readonly","recovery","reinstall","migration","orphan-uninstall","complete","manual-steam","small",
      "first-setup-connect","first-setup","first-setup-sending","first-setup-service","first-setup-deepseek","first-setup-custom",
      "first-setup-review","first-setup-conflict","first-setup-saved","first-setup-trial-retry","first-setup-trial-result","first-setup-install",
      "first-setup-complete","first-setup-skipped","first-setup-small","first-setup-small-model"}
      .All(n=>File.Exists(Path.Combine(temp,"installer-ui-"+n+".png"))),"maintenance and each first-setup path render at normal and compact sizes");
  using var completion = new Wizard(preview:true);
  const System.Reflection.BindingFlags members = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance;
  typeof(Wizard).GetField("health",members)!.SetValue(completion,JsonSerializer.SerializeToElement(new { checks = new[] {
      new { status = "verify", message = "游戏还未启动" },
      new { status = "attention", message = "Steam 启动项需处理" },
      new { status = "ok", message = "安装文件校验通过" }
  } }));
  string ControlText(Control control) => control.Text + "\n" + string.Join("\n", control.Controls.Cast<Control>().Select(ControlText));
  string PageText(int page) {
      typeof(Wizard).GetField("step",members)!.SetValue(completion,page);
      typeof(Wizard).GetMethod("Draw",members)!.Invoke(completion,null);
      return ControlText(completion);
  }
  var finished=PageText(4);
  Check(!finished.Contains("待游戏验证")&&!finished.Contains("游戏还未启动")&&finished.Contains("Steam 启动项需处理")&&finished.Contains("安装文件校验通过"),"completion page hides passive checks and retains actual check results");
  Check(PageText(0).Contains("待游戏验证 · 游戏还未启动"),"maintenance still shows the passive connection diagnosis");
  void Set(string field,object value)=>typeof(Wizard).GetField(field,members)!.SetValue(completion,value);
  void Invoke(string method)=>typeof(Wizard).GetMethod(method,members)!.Invoke(completion,null);
  T SetupField<T>(string name) where T:Control => (T)completion.Controls.Find(name,true).Single();
  Button WizardButton(string field) => (Button)typeof(Wizard).GetField(field,members)!.GetValue(completion)!;
  void SelectValue(string name,string value) {
      var combo=SetupField<ComboBox>(name);
      combo.SelectedItem=combo.Items.OfType<FirstSetupChoice>().Single(item=>item.Value==value);
  }
  void LaunchGuide(FirstSetupPreviewClient fixture) {
      Set("firstSetupPreviewFactory",(Func<IFirstSetupClient>)(()=>fixture));
      Check(PageText(5).Contains("STEP 05 / 06"),"the native first-setup page is step five of six");
      ((Task)typeof(Wizard).GetMethod("LoadFirstSetup",members)!.Invoke(completion,null)!).GetAwaiter().GetResult();
  }
  Set("ready",true);
  Set("firstSetupIncluded",true);
  Set("suppressDialogs",true);
  completion.MinimumSize=System.Drawing.Size.Empty;
  completion.ClientSize=new System.Drawing.Size(800,575);
  Invoke("ShowOffscreen");
  var fixtureGuide = new FirstSetupPreviewClient { ConflictOnSave = true, FailFirstTrial = true, FailTour = true };
  LaunchGuide(fixtureGuide);
  var skip=SetupField<Button>("skipFirstSetup");
  var next=WizardButton("next");
  var back=WizardButton("previous");
  var wizardBounds=completion.RectangleToScreen(completion.ClientRectangle);
  Check(next.Visible&&skip.Visible&&wizardBounds.Contains(next.RectangleToScreen(next.ClientRectangle))&&
      wizardBounds.Contains(skip.RectangleToScreen(skip.ClientRectangle))&&completion.AcceptButton==null,
      "native next and explicit skip fit inside the compact first-setup window");
  SelectValue("outgoingLanguage","custom");
  SetupField<TextBox>("outgoingCustomLanguage").Text="荷兰语";
  next.PerformClick();
  Check(ControlText(completion).Contains("打开队伍或全体聊天")&&ControlText(completion).Contains("Enter"),"keyboard page teaches the in-game chat and original send controls");
  SelectValue("sendAlt","");
  next.PerformClick();
  Check(ControlText(completion).Contains("请加上 Ctrl"),"invalid shortcuts cannot advance");
  SetupField<Button>("resetFirstSetupHotkey").PerformClick();
  SetupField<RadioButton>("sendBilingual").Checked=true;
  back.PerformClick();
  Check(SetupField<TextBox>("outgoingCustomLanguage").Text=="荷兰语","going back retains unsaved custom language");
  next.PerformClick();
  Check(SetupField<RadioButton>("sendBilingual").Checked,"going forward retains the selected send format");
  next.PerformClick();
  next.PerformClick();
  Check(ControlText(completion).Contains("免费翻译需要发送语言代码"),"free translation rejects missing custom language code before review");
  back.PerformClick();
  back.PerformClick();
  SetupField<TextBox>("outgoingCustomLanguageCode").Text="nl";
  next.PerformClick();
  next.PerformClick();
  SetupField<RadioButton>("qualityFirstSetup").Checked=true;
  var keyInput=SetupField<TextBox>("firstSetupApiKey");
  Check(keyInput.UseSystemPasswordChar&&SetupField<LinkLabel>("firstSetupDeepSeekLink").Visible,"DeepSeek shows the external Key instructions and masks the credential");
  keyInput.Text="fake-key-for-test";
  SelectValue("firstSetupApiProvider","custom");
  Check(keyInput.Text=="","switching API presets clears a typed key");
  SetupField<TextBox>("firstSetupApiAddress").Text="https://api.example.invalid/v1";
  var modelInput=SetupField<TextBox>("firstSetupApiModel");
  modelInput.Text="example";
  var scroll=(Panel)typeof(Wizard).GetField("content",members)!.GetValue(completion)!;
  scroll.ScrollControlIntoView(modelInput);
  Application.DoEvents();
  Check(scroll.RectangleToScreen(scroll.ClientRectangle).Contains(modelInput.RectangleToScreen(modelInput.ClientRectangle))&&
      !scroll.HorizontalScroll.Visible,"compact custom API keeps its last field reachable without horizontal scrolling");
  keyInput.Text="fake-key-for-test";
  SetupField<TextBox>("firstSetupApiAddress").Text="https://api.example.invalid/gateway";
  Check(keyInput.Text=="","changing a gateway path clears a typed key");
  Check(FirstSetupDraft.SameEndpoint("https://api.example.invalid/v1/","https://api.example.invalid/v1/chat/completions")&&
      !FirstSetupDraft.SameEndpoint("https://api.example.invalid/v1","https://api.example.invalid/gateway")&&
      !FirstSetupDraft.SameEndpoint("https://example.invalid/v1","https://other.invalid/v1"),
      "saved Key reuse matches the exact service route, including its host and gateway path");
  SetupField<RadioButton>("freeFirstSetup").Checked=true;
  next.PerformClick();
  Check(fixtureGuide.Saves==0&&ControlText(completion).Contains("荷兰语"),"review shows the draft and performs no write");
  next.PerformClick();
  Check(fixtureGuide.Saves==0&&!next.Enabled&&SetupField<Button>("refreshFirstSetup").Visible,"a revision conflict disables saving until the live profile is reloaded");
  SetupField<Button>("refreshFirstSetup").PerformClick();
  next.PerformClick();
  var persisted=FirstSetupProfile.Read(fixtureGuide.GetConfigAsync(default).GetAwaiter().GetResult()).Settings;
  Check(fixtureGuide.Saves==1&&fixtureGuide.SaveAttempts==2&&fixtureGuide.Tours==0&&!back.Visible&&!skip.Visible&&
      FirstSetupProfile.Text(persisted,"incomingScope")=="teammates"&&FirstSetupProfile.Text(persisted,"outgoingCustomLanguageCode")=="nl",
      "explicit save writes once, overlays the draft over the new revision and shows the optional trial");
  var test=SetupField<Button>("trialFirstSetup");
  test.PerformClick();
  Check(ControlText(completion).Contains("试译失败")&&test.Enabled,"failed manual trial can be retried");
  test.PerformClick();
  Check(fixtureGuide.Trials==2&&fixtureGuide.Saves==1&&ControlText(completion).Contains("Let's hold this lane first."),"manual trial returns translated text without rewriting settings");
  next.PerformClick();
  Check(fixtureGuide.Tours==1&&fixtureGuide.Disposed&&ControlText(completion).Contains("STEP 06 / 06")&&
      ControlText(completion).Contains("Steam 启动项需处理")&&ControlText(completion).Contains("浏览器教学未能打开"),
      "continuing attempts the browser once and preserves install results even if the browser launch fails");

  var skippedGuide=new FirstSetupPreviewClient();
  LaunchGuide(skippedGuide);
  var session=(FirstSetupSession)typeof(Wizard).GetField("firstSetupSession",members)!.GetValue(completion)!;
  using(var signal=EventWaitHandle.OpenExisting($"Local\\DLT-FirstSetup-{session.Id}-skipped")){
    skip.PerformClick();
    Check(signal.WaitOne(0)&&skippedGuide.Disposed&&skippedGuide.Saves==0&&skippedGuide.Tours==0&&
        ControlText(completion).Contains("STEP 06 / 06"),"skip invalidates the session and advances without saving or opening a browser");
  }
  var closedGuide=new FirstSetupPreviewClient();
  LaunchGuide(closedGuide);
  completion.Close();
  Check(closedGuide.Disposed&&closedGuide.Saves==0&&closedGuide.Tours==0,"closing the wizard discards the draft and releases its connection");
  using var notes=new ReleaseNotesWindow();
  var project = notes.Controls.Find("openGitHubProject", true).Single();
  Check(project.AccessibleDescription=="https://github.com/jinganwushideng/deadlock-translate","installer release notes expose the public project address");
  Check(notes.SelectedVersion==InstallerVersion.Current&&notes.RenderedText.Contains(history.Current.Title)&&history.Current.Changes.All(notes.RenderedText.Contains),"release notes default to current version and all current feature text");
  var archived = history.Entries.Single(entry => entry.Version == (lite ? "0.1.1" : "0.6.0"));
  notes.SelectVersion(archived.Version);
  Check(notes.RenderedText.Contains(archived.Title)&&!notes.RenderedText.Contains(history.Current.Title),"selecting old version replaces the content rather than appending current notes");
  if (!lite)
  {
      notes.SelectVersion("0.4.0");Check(notes.RenderedText.Contains("历史源码版本记录"),"source-only history is distinguished from an installer release");
  }
  var notesFolder=Path.Combine(temp,"release-notes");ReleaseNotesWindow.SavePreviews(notesFolder);
  Check(new[]{"current","history","small"}.All(n=>File.Exists(Path.Combine(notesFolder,n+".png"))),"current history and compact release notes layouts render offline");
  IWin32Window? checkOwner=null, notesOwner=null;
  using var notice=new GameUpdateNoticeWindow(owner=>checkOwner=owner,owner=>notesOwner=owner)
  {
      StartPosition=FormStartPosition.Manual, Location=new System.Drawing.Point(-32000,-32000)
  };
  notice.Show();
  Control NoticeField(string name)=>notice.Controls.Find(name,true).Single();
  var reminder=new[]{"crashHeading","updateInstruction","updateContext","updateNextStep"}.Select(NoticeField).ToArray();
  var dismiss=NoticeField("closeUpdateNotice");
  foreach(var size in new[]{notice.ClientSize,new System.Drawing.Size(540,386)})
  {
      notice.ClientSize=size;
      notice.PerformLayout();
      Application.DoEvents();
      var screen=notice.RectangleToScreen(notice.ClientRectangle);
      var bounds=reminder.Select(field=>field.RectangleToScreen(field.ClientRectangle)).ToArray();
      var copyVisible=reminder.All(field=>field.Parent!.RectangleToScreen(field.Parent.ClientRectangle).Contains(field.RectangleToScreen(field.ClientRectangle)));
      Check(copyVisible&&bounds.All(screen.Contains)&&bounds[^1].Bottom<dismiss.RectangleToScreen(dismiss.ClientRectangle).Top,
          $"the update reminder fits above the buttons at {size.Width}x{size.Height}");
  }
  ((Button)NoticeField("checkModUpdate")).PerformClick();
  ((Button)NoticeField("showCurrentNotes")).PerformClick();
  Check(ReferenceEquals(checkOwner,notice)&&ReferenceEquals(notesOwner,notice),"update check and release notes open from the reminder");
 }catch(Exception e){uiError=e;}
});uiThread.SetApartmentState(ApartmentState.STA);uiThread.Start();uiThread.Join();if(uiError!=null)throw uiError;
File.WriteAllText(Path.Combine(root,"artifacts","gui-package-tests.json"),JsonSerializer.Serialize(new{passed,realInstallation=false,certificateTrustChanged=false}));
