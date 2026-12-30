using System.Reflection;
using System.Text.Json;
using DeadlockTranslate.Setup;

internal static class ReviewRefreshFixture
{
    internal static void Run(Action<bool,string> check)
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
        foreach (var stage in new[]{"queued-update","migration-record","steam-launch-options","runtime-copy","commit"})
            check(!Wizard.IsStaleReview(JsonSerializer.SerializeToElement(new { code="file-changed",stage })),
                stage+" errors are never treated as an outdated preview");
        check(!Wizard.IsStaleReview(JsonSerializer.SerializeToElement(new { code="file-changed",stage="review",rollback=new[]{"pending"} })) &&
              !Wizard.IsStaleReview(JsonSerializer.SerializeToElement(new { code="cancelled",stage="review" })),
            "pending rollback and cancellation never cause a replan");
    }
}
