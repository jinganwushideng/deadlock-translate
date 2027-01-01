using System.Diagnostics;
using System.Drawing;
using System.Security.Principal;
using System.Text;
using System.Text.Json;

namespace DeadlockTranslate.Setup;
public sealed partial class Wizard : Form {
    readonly Color bg=FirstSetupColors.Shell,card=FirstSetupColors.Card,ink=FirstSetupColors.Ink,accent=FirstSetupColors.Brass;
    Package package=new();readonly bool preview;Runner? runner;bool ready,busy,writing,completionNotes;int step;
    CancellationTokenSource? cancellation;JsonElement snapshot,plan;Dictionary<string,object?>? reviewed;
    readonly Panel content=new BufferedContentPanel(){Dock=DockStyle.Fill,AutoScroll=true,Padding=new Padding(24)};
    readonly Label title=new(){AutoSize=true},subtitle=new(){AutoSize=true},stage=new(){AutoSize=true};
    readonly ActionButton previous=new(){Text="上一步",WizardStyle=true},next=new(ButtonKind.Primary){Text="准备安装包",WizardStyle=true},cancelScan=new(){Text="取消扫描",Visible=false,WizardStyle=true};
    readonly ProgressBar progress=new(){Dock=DockStyle.Bottom,Height=5,Style=ProgressBarStyle.Marquee,Visible=false};
    readonly InstallerModes mode=new();
    readonly ComboBox game=new NativeComboBox(wizard:true){DropDownStyle=ComboBoxStyle.DropDown};
    readonly SelectionList user = new("steamAccount") { AccessibleName = "选择 Steam 账号" };
    readonly TextBox runtime=new(),steam=new(),launch=new(){ReadOnly=true},details=new(){Multiline=true,ReadOnly=true,ScrollBars=ScrollBars.Vertical};
    readonly DecisionRow configure = new("configure", "所选账号的 Deadlock 启动项", "手动", "自动", true);
    readonly DecisionRow stopSteam = new("stopSteam", "正常退出并重开 Steam（不会强制结束）", "不允许", "允许", true);
    readonly DecisionRow related = new("related", "保留相关聊天 / HUD Mod，需进游戏验证共存", "待确认", "确认共存");
    readonly DecisionRow preferTongpinChat = new("preferTongpinChat", "检测到异锁帮聊天翻译时的加载顺序", "异锁帮优先", "同频优先", true);
    readonly DecisionRow restoreConflicts = new("restoreConflicts", "安装器曾停用且未被修改的冲突包", "不恢复", "恢复", true);
    readonly DecisionRow removeCertificate = new("removeCertificate", "本机证书信任（Windows 可能要求确认）", "保留", "移除", caution:true);
    readonly DecisionRow renew = new("renew", "续期或重建证书时将备份旧证书", "默认", "续期重建");
    readonly SelectionList previousTranslator = new("previousTranslator") { AccessibleName = "备份并替换旧同频包" };
    string previousTranslatorBackup = "";
    readonly SelectionList conflicts = new("conflict") { AccessibleName = "选择要停用的资源包" };
    readonly DecisionRow cleanHistory = new("cleanHistory", "升级后备份并清理旧版同频的 Steam 通信记录", "跳过", "备份清理");
    string historyResult="";
    bool OfferCleanup => !preview && Mode=="install" && Flag(plan,"installed") && LegacyHistory.Available;
    readonly DecisionRow repairMissing = new("repairMissing", "缺失或损坏的程序文件（保留自定义词库）", "不修复", "同意修复");
    readonly DecisionRow removeRuntime = new("removeRuntime", "同频后台与程序文件", "保留", "一起卸载", true, true);
    readonly List<string> log=new();readonly string state=InstallerCompletion.State;
    readonly string logFile=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"DeadlockTranslate-Installer","installer.log");
    string completedRuntime="";
    readonly InstallerAudit audit;readonly ResumeState? resume;bool resumeApplied;
    readonly DecisionRow allowReadOnly = new("allowReadOnly", "临时解除 gameinfo.gi 只读属性，操作后恢复", "不允许", "允许");
    readonly DecisionRow repairGameVpk = new("repairGameVpk", "恢复翻译包或修复改名关联，保留其他 Mod", "不修复", "同意修复");
    public Wizard(bool preview=false,ResumeState? resume=null,bool maintenance=false,string[]? steamIds=null,string? updateFailure=null,bool updateRecovery=false){
        this.preview=preview;
        audit=new InstallerAudit(persist:!preview);
        this.resume=resume;
        requestedSteamIds=steamIds??resume?.UserIds??[];
        steamOnly=steamIds!=null||resume?.SteamOnly==true;
        Text=BuildInfo.IsLite?"同频精简版 · Deadlock 翻译安装器":"同频 · Deadlock 翻译安装器";
        AutoScaleDimensions=new SizeF(96,96);AutoScaleMode=AutoScaleMode.Dpi;
        Font=new Font("Microsoft YaHei UI",10);BackColor=bg;ForeColor=ink;
        // The window is frameless. Resize hit testing is handled by Wizard.Chrome.cs,
        // so keeping an extra inset here only creates an old-style border around the UI.
        FormBorderStyle=FormBorderStyle.None; Padding=Padding.Empty;
        ClientSize=new Size(1240,838);MinimumSize=new Size(980,650);StartPosition=FormStartPosition.CenterScreen;
        var area=Screen.PrimaryScreen?.WorkingArea??new Rectangle(0,0,1120,800);
        MinimumSize=new Size(Math.Min(MinimumSize.Width,area.Width),Math.Min(MinimumSize.Height,area.Height));
        Size=new Size(Math.Min(Width,area.Width),Math.Min(Height,area.Height));
        BuildLayout();
        navigation.ReturnRequested+=ReturnToStep;
        user.SelectionChanged+=(_,_)=>RefreshAccountDecision();
        renew.CheckedChanged+=(_,_)=>RefreshModeControls();
        mode.SelectedIndexChanged+=(_,_)=>RefreshModeControls();
        next.Click+=async(_,_)=>await Next();
        previous.Click+=(_,_)=>{if(step==FirstSetupPage)BackFirstSetup();else ReturnToStep(step-1);};
        firstSetupSkip.Click+=(_,_)=>SkipFirstSetup();
        cancelScan.Click+=(_,_)=>{cancelScan.Enabled=false;operationCancellation?.Cancel();};
        FormClosing+=(_,e)=>{
            if(busy){e.Cancel=true;if(writing&&!suppressDialogs&&MessageBox.Show("安全停止安装并恢复后关闭？",Text,MessageBoxButtons.YesNo)!=DialogResult.Yes)return;closeAfterWork=true;operationCancellation?.Cancel();}
            else if(step==FirstSetupPage&&guideOperation==GuideOperation.Save){e.Cancel=true;SetGuideStatus("正在确认保存结果，请稍候。");}
            else StopFirstSetup();
        };
        Disposed+=(_,_)=>{mode.Dispose();StopFirstSetup();package.Dispose();releaseUpdates.Dispose();};
        Draw();
        if(!preview)Shown+=async(_,_)=>{
            if(updateFailure!=null){
                Log("自动更新未完成。"+updateFailure);
                MessageBox.Show(this,updateFailure+Environment.NewLine+Environment.NewLine+"请在安装器中检查后继续。","同频 · 自动更新未完成",MessageBoxButtons.OK,MessageBoxIcon.Warning);
            }
            await Prepare();
            if(!ready||closeAfterWork)return;
            if(updateRecovery)ShowUpdates(this);
            else if(steamOnly){step=1;Draw();}
            else if(maintenance)await ShowHealth();
        };
    }
    string Mode=>mode.SelectedIndex switch{1=>"repair",2=>"uninstall",_=>"install"};
    static string Str(JsonElement e,string n,string fallback="")=>e.ValueKind==JsonValueKind.Object&&e.TryGetProperty(n,out var p)&&p.ValueKind==JsonValueKind.String?p.GetString()??fallback:fallback;
    static bool Flag(JsonElement e,string n)=>e.ValueKind==JsonValueKind.Object&&e.TryGetProperty(n,out var p)&&p.ValueKind==JsonValueKind.True;
    static JsonElement Field(JsonElement e,string n)=>e.ValueKind==JsonValueKind.Object&&e.TryGetProperty(n,out var p)?p:default;
    static IEnumerable<JsonElement> Items(JsonElement e)=>e.ValueKind==JsonValueKind.Array?e.EnumerateArray():[];
    string Clean(string s)=>Environment.ExpandEnvironmentVariables(s.Trim().Trim('"'));
    Dictionary<string,object?> Request(string action)=>new(){["action"]=action,["state"]=state,["game"]=Clean(game.Text),["runtime"]=Clean(runtime.Text),["steam"]=Clean(steam.Text),["userId"]=SelectedSteamIds().FirstOrDefault()??"",["userIds"]=SelectedSteamIds(),["mode"]=Mode,["configureSteam"]=ConfigureSelectedSteam,["stopSteam"]=stopSteam.Checked,["allowRelated"]=related.Checked,["preferTongpinChat"]=preferTongpinChat.Checked,["restoreConflicts"]=restoreConflicts.Checked,["removeCertificate"]=removeCertificate.Checked,["removeRuntime"]=removeRuntime.Checked,["allowReadOnlyGameinfo"]=allowReadOnly.Checked};
    void Log(string text){if(InvokeRequired){BeginInvoke(()=>Log(text));return;}text=InstallerAudit.Redact(text).Replace('\r',' ').Replace('\n',' ');statusLine.Visible=step!=FirstSetupPage;statusLine.Text=text;log.Add(DateTimeOffset.Now.ToString("yyyy-MM-dd HH:mm:ss.fff zzz")+"  "+text);if(log.Count>400)log.RemoveAt(0);details.Text=string.Join(Environment.NewLine,log);if(details.Visible){details.SelectionStart=details.TextLength;details.ScrollToCaret();}if(preview)return;try{Directory.CreateDirectory(Path.GetDirectoryName(logFile)!);if(File.Exists(logFile)&&new FileInfo(logFile).Length>1024*1024)File.Move(logFile,logFile+".1",true);File.AppendAllText(logFile,log[^1]+Environment.NewLine,Encoding.UTF8);}catch{}}
    async Task Work(Func<Task> action,bool mutating=false){if(busy)return;using var cancellationForWork=new CancellationTokenSource();operationCancellation=cancellationForWork;busy=true;writing=mutating;errorMessage="";cancelScan.Text=mutating?"安全停止":"取消检查";cancelScan.Enabled=true;cancelScan.Visible=true;progress.Visible=true;LayoutGuideChrome(step==FirstSetupPage);SetInteractive(false);next.Enabled=previous.Enabled=false;navigation.Busy=true;navigation.Invalidate();try{await action();}catch(OperationCanceledException){Log("检查已取消。");}catch(InstallStepException e) when(Str(e.Failure,"code")=="cancelled"){Log(e.Message);}catch(Exception e){audit.Record("ui-failure",new{type=e.GetType().Name,message=InstallerAudit.Redact(e.Message)});errorMessage=e.Message;Log(e.Message);if(!suppressDialogs)MessageBox.Show(e.Message,"同频 · 当前步骤未完成",MessageBoxButtons.OK,MessageBoxIcon.Warning);}finally{operationCancellation=null;busy=writing=false;progress.Visible=false;cancelScan.Visible=false;if(closeAfterWork)BeginInvoke(Close);else Draw();}}
    async Task Prepare()=>await Work(async()=>{ready=false;Log("准备并校验内置安装包…");package.Dispose();package=new();await package.Prepare(Log,operationCancellation!.Token);runner=new(package,Log,audit,message=>statusLine.Text=message,()=>operationCancellation?.Token??default);if(resume!=null&&!resumeApplied)RestoreSelections(resume);await Inspect();if(resume!=null&&!resumeApplied){RestoreSelections(resume);resumeApplied=true;Log("已恢复管理员重开前的目录和选项。请重新检查并确认；不会自动安装。");}ready=true;Log("已完成本机检查。" );});
    async Task Inspect(){snapshot=await runner!.Run(Request("inspect"));var selectedGame=game.Text;game.Items.Clear();game.Text=selectedGame;foreach(var p in Items(Field(snapshot,"games")))game.Items.Add(p.GetString()!);if(string.IsNullOrWhiteSpace(game.Text))game.Text=Str(snapshot,"game");if(string.IsNullOrWhiteSpace(runtime.Text))runtime.Text=Str(snapshot,"runtime");if(string.IsNullOrWhiteSpace(steam.Text))steam.Text=Str(snapshot,"steam");ReadSteamAccounts(snapshot);renew.Checked=Str(Field(snapshot,"certificate"),"state") is "expired" or "private-missing";}
    async Task Next(){
        if(busy||writing)return;
        if(!ready){await Prepare();return;}
        if(step==FirstSetupPage){await AdvanceFirstSetup();return;}
        if(step==0&&Items(Field(snapshot,"pending")).Any()){MessageBox.Show("请先处理上次未完成的安装。",Text);return;}
        if(step==0){
            if(RequiresTrust){await RunCertificateAction(continueAfterTrust:true);return;}
            step=1;Draw();return;
        }
        if(step==1){if(steamOnly)await RetrySteam(default);else await PlanInstallation();return;}
        if(step==2){
            if(Flag(plan,"blocked")||Flag(plan,"gameRunning")){step=1;Draw();return;}
            if(Flag(plan,"needsReadOnlyConsent")&&!allowReadOnly.Checked){MessageBox.Show("游戏配置为只读，请确认检查页的临时解除只读选项，或自行处理后重新检测。",Text);return;}
            if(previousTranslator.Count>0 && !previousTranslator.AnySelected){
                Log("已保留旧包。要继续安装，请勾选“备份并替换旧同频包”，或移走旧包后重新检查。");
                content.ScrollControlIntoView(previousTranslator);
                previousTranslator.Controls[0].Focus();
                return;
            }
            var selected=conflicts.Selected.Cast<Conflict>().ToArray();if((Mode=="install"||Flag(plan,"fullRepair"))&&conflicts.Values.Cast<Conflict>().Any(c=>c.Kind=="exact"&&!selected.Contains(c))){MessageBox.Show("检测到与翻译资源重叠的资源包。请选择要停用的具体包，或返回处理；不会自动覆盖整包。",Text);return;}
            if((Mode=="install"||Flag(plan,"fullRepair"))&&conflicts.Values.Cast<Conflict>().Any(c=>c.Kind=="related")&&!related.Checked){MessageBox.Show("请确认相关聊天/HUD Mod 的共存选项，或先处理这些 Mod。",Text);return;}
            if((Mode=="install"||Flag(plan,"fullRepair"))&&Flag(plan,"needsRepair")&&!repairMissing.Checked){MessageBox.Show("请确认修复缺失程序文件，或返回选择正确的旧程序目录。",Text);return;}
            if((Mode=="install"||Flag(plan,"fullRepair"))&&Flag(plan,"needsGameRepair")&&!repairGameVpk.Checked){MessageBox.Show("请确认检查页的游戏 VPK 恢复选项。原位置已被占用时只使用新的空槽位。",Text);return;}
            if(Mode=="uninstall"&&!configure.Checked&&MessageBox.Show("需要自行删除所有相关 Steam 账号中的翻译启动前缀，否则残留前缀可能阻止游戏启动。确认采用手动清理？",Text,MessageBoxButtons.YesNo)!=DialogResult.Yes)return;
            if(selected.Length>0&&MessageBox.Show("所选资源包会整体停用，可能同时影响其皮肤或 UI。是否按当前选择继续？",Text,MessageBoxButtons.YesNo,MessageBoxIcon.Warning)!=DialogResult.Yes)return;
            bool cleanAfterUpgrade=OfferCleanup && cleanHistory.Checked;
            historyResult="";
            reviewed=Request("apply");BindReviewedRuntime(reviewed);reviewed["reviewedRecordHash"]=Str(plan,"recordHash");reviewed["reviewFingerprint"]=Str(plan,"reviewFingerprint");reviewed["repairMissing"]=Flag(plan,"needsRepair")&&repairMissing.Checked;reviewed["repairGameVpk"]=Flag(plan,"needsGameRepair")&&repairGameVpk.Checked;reviewed["recoveryTarget"]=Str(Field(plan,"gameVpk"),"target");reviewed["disable"]=selected.Select(c=>new{file=c.File,hash=c.Hash}).ToArray();
            previousTranslatorBackup="";
            if(previousTranslator.Selected.SingleOrDefault() is PreviousTranslator old)
                reviewed["replaceTranslator"]=new{file=old.File,hash=old.Hash};
            if (!Flag(Field(plan,"externalChat"),"enabled") || (Mode!="install" && !Flag(plan,"fullRepair"))) reviewed.Remove("preferTongpinChat");
            reviewed["offerFirstSetup"]=Flag(plan,"firstSetup");
            step=3;Draw();
            await Work(async()=>{
                JsonElement? result;
                try { result=await RunWithBackendConfirmation(reviewed); }
                catch (InstallStepException error) when (IsStaleReview(error.Failure))
                {
                    // Only pre-write review failures come here. Never replay apply or reuse consent.
                    reviewed=null;
                    step=1;
                    operationCancellation!.Token.ThrowIfCancellationRequested();
                    Log("安装内容有变化，正在重新检查…");
                    await LoadInstallationPlan(refresh:true);
                    if(step==2)Log("已更新安装预览，请核对后继续。");
                    return;
                }
                if(!result.HasValue){step=2;return;}
                var outcome=result.Value;
                if(reviewed.ContainsKey("replaceTranslator") && Flag(outcome,"coreDone"))previousTranslatorBackup=Str(outcome,"backup");
                completedRuntime=Str(outcome,"runtime");completionNotes=!Flag(outcome,"complete");
                foreach(var w in Items(Field(outcome,"warnings")))Log(w.GetString()!);
                foreach(var f in Items(Field(outcome,"failures")))Log(new InstallStepException(f).Message);
                LogSkippedSteamAccounts(Field(outcome,"steamAccounts"));Log("核心操作已完成。");
                if(Mode!="uninstall" && Flag(outcome,"coreDone"))
                    await InstallerCompletion.Remember(state, audit, releaseUpdates, outcome, Mode=="install" || Flag(plan,"fullRepair"));
                if(cleanAfterUpgrade && Flag(outcome,"coreDone")){
                    try{historyResult=await Task.Run(()=>LegacyHistory.Run(Log,operationCancellation!.Token));}
                    catch(Exception){historyResult="已跳过旧通信记录清理，核心升级已完成。";}
                    Log(historyResult);
                    cleanHistory.Checked=false;
                }
                firstSetupIncluded=ShouldOfferFirstSetup(outcome);
                firstSetupTourUnavailable=false;
                step=firstSetupIncluded?FirstSetupPage:4;
                try{await Inspect();}
                catch(Exception e) when(firstSetupIncluded&&e is not OperationCanceledException){
                    completionNotes=true;
                    Log("安装后的状态检查尚未完成："+e.Message);
                }
                if(Mode!="uninstall"){
                    try{health=await runner!.Run(Request("health"));}
                    catch(Exception e){Log("安装后体检尚未完成："+e.Message);}
                }
            },true);
            if(step==FirstSetupPage&&!closeAfterWork)await LoadFirstSetup();
            if(step==3&&!closeAfterWork){
                var applyError=errorMessage;
                step=0;await Work(Inspect);
                if(applyError.Length>0){errorMessage=applyError;Draw();}
            }
            return;
        }
        if(step==4){step=0;reviewed=null;firstSetupIncluded=false;if(Mode=="uninstall")mode.SelectedIndex=0;await Work(Inspect);}
    }
    internal static bool IsStaleReview(JsonElement failure) =>
        Str(failure,"code")=="file-changed" && Str(failure,"stage") is "review" or "record-review" &&
        !Items(Field(failure,"rollback")).Any();

    private async Task<JsonElement?> RunWithBackendConfirmation(Dictionary<string,object?> request)
    {
        while(true)
        {
            try{return await runner!.Run(request);}
            catch(InstallStepException error) when(Str(error.Failure,"code")=="backend-stop-confirmation")
            {
                operationCancellation?.Token.ThrowIfCancellationRequested();
                var consent=Str(error.Failure,"backendConsent");
                if(consent.Length!=64 || !consent.All(Uri.IsHexDigit) || Equals(request.GetValueOrDefault("backendConsent"),consent))throw;
                bool approved=!suppressDialogs && MessageBox.Show(this,
                    "检测到旧同频后台仍在运行。是否关闭它并继续？\n\n安装器会先请求正常退出。如果它没有响应，会结束这次检测到的同频后台进程。",
                    "同频 · 关闭旧后台",MessageBoxButtons.YesNo,MessageBoxIcon.Question,MessageBoxDefaultButton.Button2)==DialogResult.Yes;
                audit.Record("backend-stop-confirmation",new{approved});
                if(!approved){Log("已保留旧后台，当前步骤已暂停。");return null;}
                request["backendConsent"]=consent;
            }
        }
    }
    void Browse(Control field){using var dialog=new FolderBrowserDialog{Description="请选择目录",UseDescriptionForTitle=true};if(Directory.Exists(field.Text))dialog.InitialDirectory=field.Text;if(dialog.ShowDialog(this)==DialogResult.OK)field.Text=dialog.SelectedPath;}
    async Task Deep(){using var dialog=new FolderBrowserDialog{Description="选择深层扫描的磁盘或目录（最多 60 秒）",UseDescriptionForTitle=true};if(dialog.ShowDialog(this)!=DialogResult.OK)return;cancellation=new();cancelScan.Visible=true;await Work(async()=>{var q=Request("deep");q["scanRoot"]=dialog.SelectedPath;var result=await runner!.Run(q,cancellation.Token);game.Items.Clear();foreach(var p in Items(Field(result,"Paths")))game.Items.Add(p.GetString()!);if(game.Items.Count==1)game.SelectedIndex=0;Log("扫描完成，找到 "+game.Items.Count+" 个候选。"+(Flag(result,"Limited")?"已达到范围/时间限额，可缩小范围或手动输入。":""));});cancellation.Dispose();cancellation=null;}
    void CopyLaunch(){if(launch.Text.Length>0){try{Clipboard.SetText(launch.Text);Log("启动项已复制。" );}catch{MessageBox.Show("剪贴板暂不可用，请选择文本手动复制。",Text);}}}
    void OpenFolder(string path){try{if(Directory.Exists(path))Process.Start(new ProcessStartInfo("explorer.exe"){UseShellExecute=true,ArgumentList={path}});else MessageBox.Show("目录尚不存在。",Text);}catch(Exception e){MessageBox.Show(e.Message,Text);}}
    void ShowNotices(){using var window=new Form{Text="同频 · 许可与说明",Size=new Size(820,600),StartPosition=FormStartPosition.CenterParent,BackColor=bg};var text=new TextBox{Dock=DockStyle.Fill,Multiline=true,ReadOnly=true,ScrollBars=ScrollBars.Vertical,BackColor=card,ForeColor=ink,Font=Font};using var stream=System.Reflection.Assembly.GetExecutingAssembly().GetManifestResourceStream("installer-notices.txt");text.Text=stream==null?"同频安装器遵循项目 GPL-3.0-only 许可。完整源码位于内置运行包的 source 目录；运行库使用其各自许可。":new StreamReader(stream).ReadToEnd();window.Controls.Add(text);window.ShowDialog(this);}
    void ShowReleaseNotes() => ShowReleaseNotes(this);
    void ShowReleaseNotes(IWin32Window owner){
        try { using var window=new ReleaseNotesWindow(); window.ShowDialog(owner); }
        catch(Exception e) when(e is IOException or JsonException or InvalidOperationException or FormatException){ MessageBox.Show(owner,"无法读取内置更新日志："+e.Message,Text,MessageBoxButtons.OK,MessageBoxIcon.Information); }
    }
    public void ShowFirstLaunchNotice(){
        if(preview)return;
        var marker=new InstallerAnnouncement(Path.GetDirectoryName(logFile)!);
        var show=true;
        string? revision=null;
        try{revision=InstallerAnnouncement.ContentRevision(ReleaseHistory.Load().Current,GameUpdateNoticeWindow.Content);show=marker.ShouldShow(InstallerVersion.Current,revision);}catch(Exception e)when(e is IOException or UnauthorizedAccessException or JsonException or FormatException){audit.Record("update-announcement-marker-unavailable",new{type=e.GetType().Name});}
        if(!show)return;
        try{
            using var window=new GameUpdateNoticeWindow(owner=>ShowUpdates(owner,checkOnOpen:true),ShowReleaseNotes);
            window.ShowDialog(this);
            if(revision!=null)marker.MarkSeen(InstallerVersion.Current,revision);audit.Record("update-announcement",new{shown=true,version=InstallerVersion.Current});
        }catch(Exception e)when(e is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException or ArgumentException){
            // A broken/missing marker or image must not prevent certificate preparation/install.
            audit.Record("update-announcement-unavailable",new{type=e.GetType().Name});
        }
    }
    void RestoreSelections(ResumeState value){
        mode.SelectedIndex=value.Mode switch{"repair"=>1,"uninstall"=>2,_=>0};game.Text=value.Game;runtime.Text=value.Runtime;steam.Text=value.Steam;
        SetSteamSelection(value.UserIds??(value.UserId.Length>0?[value.UserId]:[]));configure.Checked=value.ConfigureSteam;stopSteam.Checked=value.StopSteam;
        restoreConflicts.Checked=value.RestoreConflicts;removeRuntime.Checked=value.RemoveRuntime;removeCertificate.Checked=value.RemoveCertificate;
        allowReadOnly.Checked=related.Checked=repairMissing.Checked=false;step=0;
    }
    void Elevate(){
        if(busy)return;using var identity=WindowsIdentity.GetCurrent();
        if(new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator)){MessageBox.Show("当前已是管理员权限。",Text);return;}
        if(MessageBox.Show("将保存已选目录和选项并重新打开安装器。请使用原 Windows 用户确认 UAC；重开后重新检查，不会自动安装。",Text,MessageBoxButtons.OKCancel)!=DialogResult.OK)return;
        string? file=null;
        try{
            file=new ResumeState(identity.User!.Value,audit.Version,DateTimeOffset.UtcNow,Mode,Clean(game.Text),Clean(runtime.Text),Clean(steam.Text),SelectedSteamIds().FirstOrDefault()??"",configure.Checked,stopSteam.Checked,false,restoreConflicts.Checked,removeRuntime.Checked,removeCertificate.Checked,SelectedSteamIds(),steamOnly).Save();
            var info=new ProcessStartInfo(Environment.ProcessPath!){UseShellExecute=true,Verb="runas"};info.ArgumentList.Add("--owner");info.ArgumentList.Add(identity.User.Value);info.ArgumentList.Add("--resume");info.ArgumentList.Add(file);
            Process.Start(info);audit.Record("elevation",new{selectionsSaved=true});Close();
        }catch(System.ComponentModel.Win32Exception){if(file!=null)File.Delete(file);Log("管理员重开未完成或已取消，当前选择已保留。" );}
        catch(Exception e){if(file!=null&&File.Exists(file))File.Delete(file);Log("管理员重开失败："+e.Message);}
    }
    record Account(string Id,bool Active,string Name=""){public override string ToString()=>(Name.Length>0?Name+" · ":"")+Id+(Active?"（当前登录）":"（已保存账号）");}
    record PreviousTranslator(string File,string Hash){public override string ToString()=>"备份并替换旧同频包 · "+File;}
    record Conflict(string File,string Hash,string Kind,string Resources){public override string ToString()=>File+" · "+(Kind=="exact"?"资源重叠":Kind=="related"?"相关聊天/HUD":"未读取，保留")+" · "+Resources;}
}
