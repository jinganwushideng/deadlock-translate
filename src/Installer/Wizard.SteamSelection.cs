using System.Text.Json;

namespace DeadlockTranslate.Setup;

public sealed partial class Wizard
{
    private bool accountChoicesLoaded;
    private readonly string[] requestedSteamIds;
    private bool steamOnly;
    private SteamManagementReturn? steamManagementReturn;
    private bool steamManagementSubmitted;

    private sealed record SteamManagementReturn(int Step,string Game,string Runtime,string Steam,
        Account[] Accounts,string[] Selected,bool AccountsLoaded,bool StopSteam,string Error);

    private void OpenSteamManagement()
    {
        if(!ready || busy || writing || steamOnly || step==FirstSetupPage)return;
        steamManagementReturn=new(step,game.Text,runtime.Text,steam.Text,user.Values.Cast<Account>().ToArray(),
            SelectedSteamIds(),accountChoicesLoaded,stopSteam.Checked,errorMessage);
        steamManagementSubmitted=false;
        steamOnly=true;
        step=1;
        errorMessage="";
        runtime.Text=Str(snapshot,"runtime",runtime.Text);
        Draw();
    }

    private void CloseSteamManagement()
    {
        if(busy || !steamOnly)return;
        steamOnly=false;
        var previousState=steamManagementReturn;
        steamManagementReturn=null;
        step=previousState?.Step??0;
        errorMessage=previousState?.Error??"";
        if(previousState!=null){
            game.Text=previousState.Game;runtime.Text=previousState.Runtime;steam.Text=previousState.Steam;
            user.SuspendLayout();
            try{user.ClearChoices();foreach(var a in previousState.Accounts) user.AddChoice(a);SetSteamSelection(previousState.Selected);}
            finally{user.ResumeLayout(true);}
            accountChoicesLoaded=previousState.AccountsLoaded;
            stopSteam.Checked=previousState.StopSteam;
        }
        if(steamManagementSubmitted && step==2){
            // The open installation preview may refer to previous launch options.
            plan=default;reviewed=null;step=1;
        }
        steamManagementSubmitted=false;
        Draw();
    }

    private string[] SelectedSteamIds() => user.Selected.Cast<Account>().Select(account => account.Id).ToArray();
    private bool ConfigureSelectedSteam => configure.Checked && (Mode == "uninstall" || user.AnySelected);

    private void SetSteamSelection(IEnumerable<string> ids)
    {
        var wanted = ids.ToHashSet(StringComparer.Ordinal);
        user.SelectWhere(item => wanted.Contains(((Account)item).Id));
    }

    private void ReadSteamAccounts(JsonElement source)
    {
        var selected = SelectedSteamIds();
        var accounts = Items(Field(source,"users"))
            .Select(x => new Account(Str(x,"id"),Flag(x,"active"),Str(x,"name"))).ToArray();
        user.SuspendLayout();
        try {
            user.ClearChoices();
            foreach(var account in accounts) user.AddChoice(account);
            if (accountChoicesLoaded) SetSteamSelection(selected);
            else if (requestedSteamIds.Length > 0) SetSteamSelection(requestedSteamIds);
            else SetSteamSelection(accounts.Where(a=>a.Active || accounts.Length == 1).Select(a=>a.Id));
            accountChoicesLoaded = true;
        } finally { user.ResumeLayout(true); }
    }

    private void RefreshAccountDecision()
    {
        if (steamOnly || step != 1 || configure.Parent == null) return;
        configure.Visible = Mode == "uninstall" || user.AnySelected;
    }

    private void DrawSteamAccounts(FlowLayoutPanel card)
    {
        if(steamOnly)Label(card,"配置哪些 Steam 账号");
        card.Controls.Add(user);
        if (user.Count == 0) Note(card,"未读到账号。请确认 Steam 目录后点击“读取账号”。");
        else ButtonRow(card, Button("仅选当前登录",()=>SetSteamSelection(user.Values.Cast<Account>().Where(a=>a.Active).Select(a=>a.Id))),
            Button("全部账号",()=>SetSteamSelection(user.Values.Cast<Account>().Select(a=>a.Id))), Button("清空选择",()=>SetSteamSelection([])));
        Note(card,"可多选，保留原游戏参数。未选账号时需手动配置。");
    }

    private void DrawSteamOnly()
    {
        var card=Section("Steam 启动项", "退出 Deadlock 后可执行写入。预览可以在游戏运行时查看。");
        Row(card,"Steam 目录",steam,Button("浏览…",()=>Browse(steam)),AsyncButton("读取账号",async()=>await Work(Inspect)));
        DrawSteamAccounts(card);
        AddDecision(card,stopSteam);
        Note(card,"自动补上 -condebug，供游戏在本地记录日志。游戏需要管理员权限时，由当前 Windows 用户确认 UAC。");
        if(errorMessage.Length==0)Note(card,"只调整所选账号的 Deadlock 启动项。原文件会先备份。");
        ButtonRow(card,Button("返回安装器",CloseSteamManagement));
    }

    private void DrawSteamPreview(FlowLayoutPanel section)
    {
        var accounts=Items(Field(plan,"steamAccounts")).ToArray();
        if(accounts.Length==0)return;
        Label(section,"Steam 账号检查");
        foreach(var account in accounts)
        {
            Note(section,DescribeSteamAccount(account));
        }
    }

    private string DescribeSteamAccount(JsonElement account)
    {
        var id=Str(account,"id");
        var name=user.Values.Cast<Account>().FirstOrDefault(a=>a.Id==id)?.ToString()??id;
        var status=Flag(account,"skipped")?"跳过 · "+Str(account,"reason"):
            Str(account,"error") is {Length:>0} problem?problem:Flag(account,"alreadyConfigured")?"已匹配":"将配置启动项";
        return name+" · "+status;
    }

    private void LogSkippedSteamAccounts(JsonElement accounts)
    {
        foreach(var account in Items(accounts).Where(value=>Flag(value,"skipped")))Log(DescribeSteamAccount(account));
    }
}
