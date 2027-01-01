using System.Diagnostics;
using System.Security.Principal;

namespace DeadlockTranslate.Setup;
internal static class Program {
    [STAThread]static void Main(string[] args){
        ApplicationConfiguration.Initialize();
        if(args.Length==2&&args[0] is "--release-notes-preview" or "--announcement-preview"){
            try{
                if(args[0]=="--announcement-preview")GameUpdateNoticeWindow.SavePreviews(args[1]);
                else ReleaseNotesWindow.SavePreviews(args[1]);
            }catch{Environment.ExitCode=1;}
            return;
        }
        var ownerIndex=Array.IndexOf(args,"--owner");
        bool updateRecovery = args is ["--update-recovery"];
        var queueIndex = Array.IndexOf(args, "--queued-update");
        void WaitBeforeUpdateUi(){
            if(updateRecovery || queueIndex>=0)
                QueuedUpdate.WaitForGameExit(ReleaseUpdates.StableGameCheck(ReleaseUpdates.GameRunning),CancellationToken.None).GetAwaiter().GetResult();
        }
        using var identity=WindowsIdentity.GetCurrent();
        if(ownerIndex>=0&&(ownerIndex+1>=args.Length||args[ownerIndex+1]!=identity.User?.Value)){WaitBeforeUpdateUi();MessageBox.Show("请使用原 Windows 用户确认 UAC，不能切换到另一个管理员账户。没有执行安装。","同频安装器");return;}
        QueuedInstallRequest? queuedUpdate = null;
        if(queueIndex>=0){
            try{queuedUpdate=QueuedInstallRequest.Parse(args,queueIndex);}
            catch(ArgumentException e){WaitBeforeUpdateUi();MessageBox.Show(e.Message,"同频安装器");return;}
        }
        ResumeState? resume=null;var resumeIndex=Array.IndexOf(args,"--resume");
        if(resumeIndex>=0){try{if(ownerIndex<0||resumeIndex+1>=args.Length)throw new IOException("恢复选择需要原用户标识。");resume=ResumeState.Load(args[resumeIndex+1],identity.User!.Value,InstallerVersion.Current);}catch(Exception e){MessageBox.Show(e.Message,"同频安装器");return;}}
        if(args.Length==2&&args[0]=="--verify-package"){
            try{using var package=new Package();package.Prepare(_=>{},CancellationToken.None).GetAwaiter().GetResult();File.WriteAllText(args[1],System.Text.Json.JsonSerializer.Serialize(new{verified=true,version=InstallerVersion.Current,files=Directory.GetFiles(package.Payload,"*",SearchOption.AllDirectories).Length,installed=false}));}
            catch(Exception e){File.WriteAllText(args[1],System.Text.Json.JsonSerializer.Serialize(new{verified=false,error=e.Message}));Environment.ExitCode=1;}return;
        }
        var shot=Array.IndexOf(args,"--preview");
        if(shot>=0&&shot+1<args.Length){using var preview=new Wizard(preview:true);preview.SavePreview(args[shot+1]);return;}
        var smoke=Array.IndexOf(args,"--startup-check");
        void ReportBusy(string message){
            if(smoke>=0&&smoke+1<args.Length){
                var folder=args[smoke+1];
                Directory.CreateDirectory(folder);
                File.WriteAllText(Path.Combine(folder,"startup-check.json"),System.Text.Json.JsonSerializer.Serialize(new{ok=false,error=message,code="installer-active"}));
                Environment.ExitCode=1;
                return;
            }
            WaitBeforeUpdateUi();
            MessageBox.Show(message,"同频安装器");
        }
        Mutex mutex;try{mutex=new Mutex(false,"Local\\DeadlockTranslate-Setup-"+identity.User?.Value);}catch(UnauthorizedAccessException){ReportBusy("另一个权限级别的安装器可能仍在运行，请先关闭它后重试。");return;}
        using var mutexScope=mutex;
        var first=false;try{first=mutex.WaitOne(ownerIndex>=0||args.Contains("--wait-previous")?10000:0);}catch(AbandonedMutexException){first=true;}
        if(!first){ReportBusy("已有一个安装器窗口，请先完成或关闭它。");return;}
        var steamIndex=Array.IndexOf(args,"--steam-users");
        string[]? steamIds=null;
        if(steamIndex>=0){
            steamIds=steamIndex+1<args.Length?args[steamIndex+1].Split(','):[];
            if(steamIds.Length is <1 or >32||steamIds.Any(id=>!uint.TryParse(id,out var parsed)||parsed==0||parsed.ToString()!=id)){
                MessageBox.Show("Steam 账号选择无效，请在游戏设置中重新选择。","同频安装器");mutex.ReleaseMutex();return;
            }
        }
        try{
            string? updateFailure = null;
            if(queuedUpdate!=null){
                updateFailure=QueuedUpdate.Run(queuedUpdate).GetAwaiter().GetResult();
                if(updateFailure==null)return;
            }
            WaitBeforeUpdateUi();
            using var form=new Wizard(shot>=0||smoke>=0,resume,args.Contains("--maintenance"),steamIds,updateFailure,updateRecovery);
            if(smoke<0&&steamIds==null&&queuedUpdate==null&&!updateRecovery){form.Shown+=(_,_)=>form.ShowFirstLaunchNotice();}
            if(shot>=0&&shot+1<args.Length){form.SavePreview(args[shot+1]);return;}
            if(smoke>=0&&smoke+1<args.Length){
                form.StartPosition=FormStartPosition.Manual;form.Location=new System.Drawing.Point(-32000,-32000);form.ShowInTaskbar=false;
                form.Shown+=async(_,_)=>{try{await form.RunStartupCheck(args[smoke+1]);}catch(Exception e){Directory.CreateDirectory(args[smoke+1]);File.WriteAllText(Path.Combine(args[smoke+1],"startup-check.json"),System.Text.Json.JsonSerializer.Serialize(new{ok=false,error=e.Message}));form.Close();Environment.ExitCode=1;}};
            }
            Application.Run(form);
        }finally{mutex.ReleaseMutex();}
    }
}
