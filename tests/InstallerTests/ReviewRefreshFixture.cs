using System.Reflection;
using System.Text.Json;
using DeadlockTranslate.Setup;

internal static class ReviewRefreshFixture
{
    internal static void Run(Action<bool,string> check,string temp)
    {
        // Exercise Next -> Work -> Runner -> read-only replan on the wizard's STA thread.
        foreach (var stage in new[] { "review", "record-review" })
        {
            using var wizard = new Wizard(preview:true);
            const BindingFlags flags = BindingFlags.NonPublic | BindingFlags.Instance;
            T Get<T>(string name) => (T)typeof(Wizard).GetField(name,flags)!.GetValue(wizard)!;
            void Set(string name,object value) => typeof(Wizard).GetField(name,flags)!.SetValue(wizard,value);
            object? Call(string name) => typeof(Wizard).GetMethod(name,flags)!.Invoke(wizard,null);
            var fixture = Get<Package>("package");
            Directory.CreateDirectory(fixture.Scripts);
            File.WriteAllText(Path.Combine(fixture.Scripts,"Installer-Workflow.ps1"), """
                param($RequestFile,$ResultFile)
                $q=Get-Content -LiteralPath $RequestFile -Raw -Encoding UTF8 | ConvertFrom-Json
                Add-Content -LiteralPath (Join-Path $PSScriptRoot 'actions.txt') -Value $q.action -Encoding ASCII
                if($q.action -eq 'apply'){
                    $reply=@{ok=$false;failure=@{stage='STAGE';code='file-changed';message='old preview';rollback=@()}}
                }elseif($q.action -eq 'plan' -and -not $q.transactionId -and -not $q.reviewFingerprint -and -not $q.backendConsent){
                    $reply=@{ok=$true;data=@{reviewFingerprint='new';recordHash='changed';runtime=$q.runtime;game=$q.game;
                        launch='updated %command% -condebug';needsReadOnlyConsent=$true;conflicts=@(@{file='pak42_dir.vpk';kind='exact';hash='fixture'})}}
                }else{$reply=@{ok=$false;error='unexpected action or stale consent'}}
                $reply|ConvertTo-Json -Depth 6|Set-Content -LiteralPath $ResultFile -Encoding UTF8
                """.Replace("STAGE",stage));
            Set("ready",true);
            Set("suppressDialogs",true);
            Set("runner",new Runner(fixture,_=>{}));
            Get<TextBox>("runtime").Text=Path.Combine(fixture.Root,"runtime");
            Get<ComboBox>("game").Text=Path.Combine(fixture.Root,"game");
            Set("step",2);
            Set("plan",JsonSerializer.SerializeToElement(new { reviewFingerprint="old",recordHash="old" }));
            Call("ShowOffscreen");
            Call("Draw");
            var task=(Task)Call("Next")!;
            var limit=DateTime.UtcNow.AddSeconds(30);
            while(!task.IsCompleted && DateTime.UtcNow<limit){Application.DoEvents();Thread.Sleep(10);}
            if(!task.IsCompleted) throw new TimeoutException("Review refresh never returned.");
            task.GetAwaiter().GetResult();
            var calls=File.ReadAllLines(Path.Combine(fixture.Scripts,"actions.txt"));
            check(calls.SequenceEqual(new[]{"apply","plan"}) && Get<int>("step")==2 &&
                Get<string>("errorMessage")=="" && Get<bool>("reviewUpdated") && !Get<bool>("busy") &&
                Get<object?>("reviewed")==null,stage+" silently refreshes once without reapplying or returning home");
            check(Get<JsonElement>("plan").GetProperty("reviewFingerprint").GetString()=="new" &&
                Get<TextBox>("launch").Text=="updated %command% -condebug" &&
                !Get<DecisionRow>("allowReadOnly").Checked && Get<SelectionList>("conflicts").Count==1 &&
                !Get<SelectionList>("conflicts").AnySelected,stage+" shows the new command and requires fresh consent for new writes");
        }
        using (var wizard = new Wizard(preview:true))
        {
            const BindingFlags flags = BindingFlags.NonPublic | BindingFlags.Instance;
            T Get<T>(string name) => (T)typeof(Wizard).GetField(name,flags)!.GetValue(wizard)!;
            void Set(string name,object value) => typeof(Wizard).GetField(name,flags)!.SetValue(wizard,value);
            object? Call(string name,params object[] args) => typeof(Wizard).GetMethod(name,flags)!.Invoke(wizard,args);
            Task Advance() => ((Task)Call("Next")!).WaitAsync(TimeSpan.FromSeconds(30));
            var fixture=Get<Package>("package");
            Directory.CreateDirectory(fixture.Scripts);
            var proof=Path.Combine(fixture.Scripts,"approved.txt");
            File.WriteAllText(Path.Combine(fixture.Scripts,"Installer-Workflow.ps1"), """
                param($RequestFile,$ResultFile)
                $q=Get-Content -LiteralPath $RequestFile -Raw -Encoding UTF8 | ConvertFrom-Json
                if($q.action -eq 'plan'){
                    $status=if(Test-Path -LiteralPath (Join-Path $PSScriptRoot 'approved.txt')){'invalid'}else{'missing'}
                    $reply=@{ok=$true;data=@{reviewFingerprint='reviewed';recordHash='';runtime=$q.runtime;game=$q.game
                        reinstall=@{kind='fresh';identity='empty';recordState=$status}
                        conflicts=@(@{file='pak90_dir.vpk';kind='exact';hash=('a'*64);existingTranslator=$true;replaceableTranslator=$true})}}
                }elseif($q.action -eq 'apply'){
                    if($q.replaceTranslator.file -ceq 'pak90_dir.vpk' -and $q.replaceTranslator.hash -ceq ('a'*64) -and
                        $q.disable.Count -eq 0 -and $q.reviewFingerprint -ceq 'reviewed'){
                        Set-Content -LiteralPath (Join-Path $PSScriptRoot 'approved.txt') -Value 'ok'
                    }
                    $reply=@{ok=$false;failure=@{stage='review';code='file-changed';message='fixture';rollback=@()}}
                }else{$reply=@{ok=$false;error='unexpected action'}}
                $reply|ConvertTo-Json -Depth 6|Set-Content -LiteralPath $ResultFile -Encoding UTF8
                """);
            Set("ready",true);Set("step",1);Set("suppressDialogs",true);
            var audit=new InstallerAudit(persist:false);
            Set("runner",new Runner(fixture,_=>{},audit));
            Get<TextBox>("runtime").Text=@"D:\Apps\DeadlockTranslate";
            Get<ComboBox>("game").Text=@"D:\SteamLibrary\steamapps\common\Deadlock";
            // Keep the same UI message loop across the initial review, deselection and fresh review.
            wizard.StartPosition=FormStartPosition.Manual;
            wizard.Location=new Point(-32000,-32000);
            wizard.ShowInTaskbar=false;
            Exception? failure=null;
            wizard.Shown+=async (_,_)=>{
                try
                {
                    Call("Draw");
                    await Advance();
                    var old=Get<SelectionList>("previousTranslator");
                    check(Get<int>("step")==2 && old.Count==1 && old.AnySelected && old.Controls[0].Text.Contains("pak90_dir.vpk") &&
                        Get<SelectionList>("conflicts").Count==0,"legacy translator is preselected separately from third-party disable actions");
                    string ReviewText() => string.Join(" ", Get<List<SectionPanel>>("sections")
                        .SelectMany(section=>section.Controls.OfType<Label>()).Select(label=>label.Text));
                    check(ReviewText().Contains("找不到安装记录") && !ReviewText().Contains("损坏"),"missing record has its own explanation");
                    Call("CaptureImage",Path.Combine(temp,"legacy-review.png"));
                    old.SelectWhere(_=>false);
                    await Advance();
                    check(Get<int>("step")==2 && !File.Exists(proof) && !old.AnySelected && !audit.Export().Contains("\"action\": \"apply\""),
                        "clearing the legacy replacement option blocks apply and preserves the reviewed file");
                    old.SelectWhere(_=>true);
                    await Advance();
                    check(File.Exists(proof) && Get<int>("step")==2 && Get<bool>("reviewUpdated"),
                        "explicit install sends the legacy filename, digest and review fingerprint separately from disabled mods");
                    var refreshed=ReviewText();
                    check(refreshed.Contains("备份并重建损坏的安装记录") && !refreshed.Contains("手动删除") &&
                        !refreshed.Contains("找不到安装记录") && !refreshed.Contains("安装记录不存在"),
                        "invalid record offers backup and rebuild without attributing a manual deletion");
                    Call("CaptureImage",Path.Combine(temp,"legacy-corrupt-review.png"));
                }
                catch(Exception e){failure=e;}
                finally{wizard.Close();}
            };
            Application.Run(wizard);
            if(failure!=null)throw failure;
        }
        foreach (var stage in new[]{"queued-update","migration-record","steam-launch-options","runtime-copy","commit"})
            check(!Wizard.IsStaleReview(JsonSerializer.SerializeToElement(new { code="file-changed",stage })),
                stage+" errors are never treated as an outdated preview");
        check(!Wizard.IsStaleReview(JsonSerializer.SerializeToElement(new { code="file-changed",stage="review",rollback=new[]{"pending"} })) &&
              !Wizard.IsStaleReview(JsonSerializer.SerializeToElement(new { code="cancelled",stage="review" })),
            "pending rollback and cancellation never cause a replan");
    }
}
