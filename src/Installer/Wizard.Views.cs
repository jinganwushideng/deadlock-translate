using System.Text.Json;
using System.Runtime.InteropServices;

namespace DeadlockTranslate.Setup;

public sealed partial class Wizard
{
    readonly StepNavigation navigation = new();
    readonly Label statusLine = new() { AutoEllipsis = true, Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft };
    readonly FlowLayoutPanel toolButtons = new() { AutoSize = true, WrapContents = false };
    readonly List<SectionPanel> sections = [];
    readonly ColumnStyle sidebarColumn = new(SizeType.Absolute, 210);
    TableLayoutPanel? installerHeader, installerFooter;
    Control? headingMark;
    FlowLayoutPanel? column;
    bool suppressDialogs;
    readonly ActionButton changeMode=new(ButtonKind.Quiet){Text="更改操作模式",Visible=false,WizardStyle=true};
    readonly ActionButton steamManagement=new(ButtonKind.Quiet){Name="steamManagementButton",Text="启动项管理",WizardStyle=true};
    readonly ActionButton browserSettings=new(ButtonKind.Quiet){Name="browserSettingsButton",Text="浏览器后台设置",WizardStyle=true};
    ActionButton? certificateAction;
    ToolStripMenuItem? gameLogMenuItem;
    Label? modeHint;
    [System.Runtime.InteropServices.DllImport("uxtheme.dll",CharSet=System.Runtime.InteropServices.CharSet.Unicode)]static extern int SetWindowTheme(IntPtr handle,string? app,string? id);
    [DllImport("user32.dll")] static extern IntPtr SendMessage(IntPtr window,uint message,IntPtr wParam,IntPtr lParam);

    private sealed class BufferedContentPanel : Panel
    {
        public BufferedContentPanel() { DoubleBuffered = true; ResizeRedraw = true; }

        protected override void OnPaintBackground(PaintEventArgs e)
        {
            base.OnPaintBackground(e);
            using var texture = new TextureBrush(InstallerTexture.Grain);
            e.Graphics.FillRectangle(texture, ClientRectangle);
        }
    }

    private sealed class HeadingMark : Control
    {
        public HeadingMark()
        {
            TabStop = false;
            AccessibleRole = AccessibleRole.None;
            SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.UserPaint, true);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var size = Math.Min(Height - 6, Width * 0.7f);
            var middle = Height / 2f;
            using var line = new Pen(Color.FromArgb(61, FirstSetupColors.SlateLine));
            e.Graphics.DrawLine(line, 8, middle, Width - 6, middle);
            e.Graphics.DrawLine(line, 20, middle - size * 0.22f, Width - size * 0.58f, middle);
            e.Graphics.DrawLine(line, 20, middle + size * 0.22f, Width - size * 0.58f, middle);
            InstallerTrim.DrawStar(e.Graphics, new RectangleF(Width - size - 3, (Height - size) / 2f, size, size),
                Color.FromArgb(144, FirstSetupColors.SlateLine));
        }
    }

    private void RefreshModeControls()
    {
        if(step!=0 || steamOnly || certificateAction is not {IsDisposed:false} action || modeHint is not {IsDisposed:false} hint)return;
        var uninstall=Mode=="uninstall";
        var valid=ready&&Flag(Field(snapshot,"certificate"),"ready");
        action.Kind=uninstall?ButtonKind.Danger:valid?ButtonKind.Secondary:ButtonKind.Primary;
        action.Text=uninstall?"撤销本程序证书信任…":valid?"检查现有证书":"准备并信任证书";
        action.Invalidate();
        renew.Enabled=ready&&!busy&&!uninstall;
        hint.Text=Mode switch {
            "uninstall"=>"卸载可直接进入下一步，无需安装证书。",
            "repair"=>"成套修复需要证书就绪。已有有效证书可直接沿用。",
            _=>"证书就绪后，点击下一步选择游戏与程序位置。"
        };
    }

    private async Task RunCertificateAction()
    {
        if(Mode=="uninstall"){
            if(MessageBox.Show("只撤销本程序当前证书的信任，Windows 可能需要确认。继续？",Text,MessageBoxButtons.YesNo)!=DialogResult.Yes)return;
            await Work(async()=>{await runner!.Run(Request("remove-certificate"));await Inspect();Log("证书信任撤销步骤完成。");},true);
            return;
        }
        await Work(async()=>{
            var q=Request("certificate");q["renew"]=renew.Checked;
            if(!(await RunWithBackendConfirmation(q)).HasValue)return;
            await Inspect();
            Log("证书检查完成。首次信任后请完整重启 Steam。");
        },true);
    }

    string errorMessage = "";
    static readonly string[] StepNames = ["准备开始", "选择安装位置", "检查并确认", "正在执行", "操作结果"];
    static readonly string[] StepDescriptions = [
        "先确认本机证书，再选择游戏位置。已有证书可直接沿用。",
        "自动填写已发现的位置；找不到时可浏览、扫描或直接粘贴路径。",
        "检查目录、启动方式与资源冲突，确认后执行。",
        "请保持窗口开启，并确认 Windows 弹窗。",
        "查看结果与待办，再从 Steam 启动游戏。"
    ];

    void BuildLayout()
    {
        var outer = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, Margin = Padding.Empty, Padding = Padding.Empty };
        outer.ColumnStyles.Add(sidebarColumn);
        outer.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        outer.Controls.Add(navigation, 0, 0);
        Controls.Add(outer);
        var main = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3, Margin = Padding.Empty, Padding = Padding.Empty };
        main.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        main.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        main.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        outer.Controls.Add(main, 1, 0);

        var headerGrid = new TableLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, ColumnCount = 2, RowCount = 2, Padding = new Padding(28, 25, 22, 16), Margin = Padding.Empty };
        installerHeader = headerGrid;
        headerGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        headerGrid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        var header = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true, Margin = Padding.Empty };
        stage.Font = new Font("Georgia", 9, FontStyle.Bold); stage.ForeColor = accent; stage.Margin = new Padding(0, 0, 0, 6);
        title.ForeColor = ink; title.Font = new Font(Font.FontFamily, 22, FontStyle.Bold); title.Margin = new Padding(0, 0, 0, 5);
        subtitle.ForeColor = FirstSetupColors.Soft; subtitle.Margin = Padding.Empty;
        changeMode.Click+=(_,_)=>{if(busy||writing||step==FirstSetupPage)return;reviewed=null;plan=default;firstSetupIncluded=false;step=0;Draw();};
        var headerActions=new FlowLayoutPanel{AutoSize=true,WrapContents=false,Anchor=AnchorStyles.Top|AnchorStyles.Right,Margin=new Padding(12,0,0,0)};
        steamManagement.Margin=new Padding(0,0,8,0);
        steamManagement.Click+=(_,_)=>{if(steamOnly)CloseSteamManagement();else OpenSteamManagement();};
        browserSettings.Margin=Padding.Empty;
        browserSettings.Click+=async(_,_)=>await OpenBrowserSettings();
        headerActions.Controls.AddRange([steamManagement,browserSettings]);
        header.Controls.AddRange([stage, title, subtitle, changeMode]);
        headerGrid.Controls.Add(header,0,0);headerGrid.Controls.Add(headerActions,1,0);
        headingMark = new HeadingMark { Size = new Size(150, 86), Anchor = AnchorStyles.Top | AnchorStyles.Right, Margin = Padding.Empty, Visible = false };
        headerGrid.Controls.Add(headingMark, 1, 1);
        headerGrid.SetRowSpan(header, 2);
        main.Controls.Add(headerGrid,0,0);
        content.Padding = Padding.Empty; content.Margin = Padding.Empty; content.BackColor = bg;
        main.Controls.Add(content, 0, 1);
        content.Resize += (_, _) => LayoutView();

        var footer = new TableLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, ColumnCount = 2, RowCount = 2, Padding = new Padding(24, 9, 24, 15), Margin = Padding.Empty };
        installerFooter = footer;
        footer.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        footer.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        statusLine.Font = new Font(Font.FontFamily, 8.5f); statusLine.ForeColor = FirstSetupColors.Soft; statusLine.Height = 24;
        statusLine.Margin = new Padding(0, 0, 0, 10); statusLine.Text = "内置完整运行包 · 后台与游戏 Mod 一起更新";
        footer.Controls.Add(statusLine, 0, 0); footer.SetColumnSpan(statusLine, 2);

        var more = Button("更多选项", () => { }, ButtonKind.Quiet);
        var menu = new ContextMenuStrip();
        gameLogMenuItem = new ToolStripMenuItem("导出诊断日志（三合一）…", null, (_, _) => ExportLog()) { Name = "exportGameLogMenuItem" };
        menu.Items.Add(gameLogMenuItem);
        menu.Disposed += (_, _) => gameLogMenuItem = null;
        more.Disposed += (_, _) => menu.Dispose();
        menu.Items.Add("以管理员权限重开…", null, (_, _) => Elevate());
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("检查更新…", null, (_, _) => ShowUpdates());
        menu.Items.Add("GitHub 项目 ↗", null, (_, _) => ReleaseNotesWindow.OpenProject(this));
        menu.Items.Add("关于与许可证…", null, (_, _) => ShowNotices());
        more.Click += (_, _) => menu.Show(more, new Point(0, -menu.GetPreferredSize(Size.Empty).Height));
        toolButtons.Controls.Add(more);
        var updates = Button("更新日志", ShowReleaseNotes, ButtonKind.Quiet); updates.Name = "updateHistoryButton";
        toolButtons.Controls.Add(updates); footer.Controls.Add(toolButtons, 0, 1);
        var actions = new FlowLayoutPanel { AutoSize = true, WrapContents = false, FlowDirection = FlowDirection.LeftToRight, Margin = Padding.Empty };
        previous.MinimumSize = next.MinimumSize = new Size(112, 42);
        next.Margin = Padding.Empty; actions.Controls.AddRange([cancelScan, firstSetupSkip, previous, next]);
        footer.Controls.Add(actions, 1, 1); main.Controls.Add(footer, 0, 2);
        footer.Paint += (_, e) =>
        {
            using var rule = new Pen(FirstSetupColors.Border);
            e.Graphics.DrawLine(rule, footer.Padding.Left, 2, footer.Width - footer.Padding.Right - 1, 2);
        };
        progress.ForeColor = accent; progress.Height = 4; Controls.Add(progress);
        AcceptButton = next;content.HandleCreated+=(_,_)=>SetWindowTheme(content.Handle,"DarkMode_Explorer",null);
        details.HandleCreated+=(_,_)=>SetWindowTheme(details.Handle,"DarkMode_Explorer",null);
        ClientSizeChanged += (_, _) => { if (step == FirstSetupPage) LayoutGuideChrome(guide: true); };
    }

    Button Button(string text, Action action, ButtonKind kind = ButtonKind.Secondary)
    {
        var b = new ActionButton(kind) { Text = text, Font = Font, WizardStyle = true };
        b.Click += (_, _) => { if (!busy) action(); };
        return b;
    }
    Button AsyncButton(string text, Func<Task> action, ButtonKind kind = ButtonKind.Secondary)
    {
        var b = new ActionButton(kind) { Text = text, Font = Font, WizardStyle = true };
        b.Click += async (_, _) => { if (!busy) await action(); };
        return b;
    }
    FlowLayoutPanel ButtonRow(FlowLayoutPanel parent, params Control[] controls)
    {
        var row = new FlowLayoutPanel { AutoSize = true, WrapContents = true, Margin = new Padding(0, 9, 0, 0), Tag = "full-width" };
        row.Controls.AddRange(controls); parent.Controls.Add(row); return row;
    }
    SectionPanel Section(string name, string? description = null)
    {
        var panel = new SectionPanel(); sections.Add(panel); column!.Controls.Add(panel);
        Label(panel, name, true);
        if (description != null) Label(panel, description);
        return panel;
    }
    Label Label(FlowLayoutPanel parent, string text, bool heading = false)
    {
        var label = new Label
        {
            Text = text, AutoSize = true, ForeColor = heading ? ink : FirstSetupColors.Soft,
            BackColor = Color.Transparent, Font = heading ? new Font(Font.FontFamily, 11, FontStyle.Bold) : Font,
            Margin = new Padding(0, heading ? 0 : 6, 0, heading ? 10 : 5), Tag = "wrap-text"
        };
        parent.Controls.Add(label);
        return label;
    }
    void Note(FlowLayoutPanel parent, string text)
    {
        Label(parent, text);
        var l = (Label)parent.Controls[^1]; l.Font = new Font(Font.FontFamily, 9); l.ForeColor = FirstSetupColors.Soft;
    }
    void Check(FlowLayoutPanel parent, CheckBox box)
    {
        box.ForeColor = ink; box.BackColor = FirstSetupColors.Card; box.Margin = new Padding(0, 9, 0, 4); box.Tag = "wrap-text";
        parent.Controls.Add(box);
    }
    void Row(FlowLayoutPanel parent, string caption, Control field, params Control[] buttons)
    {
        if (caption.Length > 0) Label(parent, caption, true);
        var row = new TableLayoutPanel { ColumnCount = 1 + buttons.Length, RowCount = 1, Height = 42, Margin = new Padding(0, 0, 0, 10), Padding = Padding.Empty, Tag = "full-width" };
        row.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        row.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        field.Font = Font; field.ForeColor = ink; field.BackColor = FirstSetupColors.Field;
        field.Margin = new Padding(0, 4, buttons.Length > 0 ? 8 : 0, 4);
        field.Anchor = AnchorStyles.Left | AnchorStyles.Right; field.TabStop = true;
        if (field is TextBox box) box.BorderStyle = BorderStyle.FixedSingle;
        if (field is ComboBox combo && combo is not NativeComboBox) combo.FlatStyle = FlatStyle.Standard;
        var frame=new RoundedField(field){Dock=DockStyle.Fill,Margin=new Padding(0,0,buttons.Length>0?8:0,0)};row.Controls.Add(frame, 0, 0);
        for (int i = 0; i < buttons.Length; i++)
        {
            row.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            buttons[i].Margin = new Padding(0, 0, i == buttons.Length - 1 ? 0 : 8, 0);
            row.Controls.Add(buttons[i], i + 1, 0);
        }
        parent.Controls.Add(row);
    }
    void SetInteractive(bool enabled)
    {
        void Walk(Control parent)
        {
            foreach (Control c in parent.Controls)
            {
                if (c is System.Windows.Forms.Button or ComboBox or CheckBox or CheckedListBox or RadioButton or LinkLabel || c is TextBox { ReadOnly: false }) c.Enabled = enabled;
                Walk(c);
            }
        }
        // Keep labels and cards enabled so system-disabled text cannot turn the page black.
        Walk(content); toolButtons.Enabled = !busy; changeMode.Enabled = enabled && !busy && !writing;
        steamManagement.Enabled=enabled&&!writing;
        browserSettings.Enabled=enabled&&!writing&&!openingBrowserSettings;
        if(gameLogMenuItem != null) gameLogMenuItem.Enabled = ready && enabled && !busy && !writing;
        if (enabled) user.Enabled = steamOnly || Mode != "uninstall";
        if(step==0)renew.Enabled=enabled&&Mode!="uninstall";
    }
    void LayoutView()
    {
        if (column == null || column.IsDisposed) return;
        var guide = step == FirstSetupPage;
        var side = guide ? GuideGutter : 24;
        var width = Math.Max(guide ? 1 : 340, content.Width - side * 2 - SystemInformation.VerticalScrollBarWidth);
        if (guide && column.Left != side) column.Left = side;
        column.MaximumSize = new Size(width, 32767);
        column.MinimumSize = new Size(width, 0);
        column.Width = width;
        if (guide && firstSetupView is { IsDisposed: false }) firstSetupView.FitWidth(width);
        var actionsWidth=guide?(headingMark?.Visible == true ? headingMark.Width : 0):steamManagement.Parent?.GetPreferredSize(Size.Empty).Width??0;
        subtitle.MaximumSize = new Size(Math.Max(180, content.ClientSize.Width - 72 - actionsWidth), 0);
        foreach (var section in sections)
        {
            section.MinimumSize = new Size(width, 0); section.MaximumSize = new Size(width, 32767); section.Width = width;
            var inner = width - section.Padding.Horizontal;
            foreach (Control c in section.Controls)
            {
                if (c.Tag as string == "wrap-text") c.MaximumSize = new Size(inner, 0);
                if (c.Tag as string == "full-width") { c.Width = inner; c.MaximumSize = new Size(inner, 32767); }
            }
        }
    }
    private bool CompactGuide => ClientSize.Width < GuidePx(650) || ClientSize.Height < GuidePx(415);
    private int GuideGutter => GuidePx(CompactGuide ? 10 : 18);

    private void LayoutGuideChrome(bool guide)
    {
        var compact = guide && CompactGuide;
        sidebarColumn.Width = compact ? GuidePx(ClientSize.Width < GuidePx(460) ? 56 : 108) : 210;
        if (headingMark != null) headingMark.Visible = guide && !compact;
        if (installerHeader != null) installerHeader.Padding = guide ? new Padding(GuideGutter, compact ? 10 : 21, GuideGutter, compact ? 8 : 15) : new Padding(28, 25, 22, 16);
        if (installerFooter != null) installerFooter.Padding = compact ? new Padding(GuideGutter, 6, GuideGutter, 10) : new Padding(24, 9, 24, 15);
        previous.MinimumSize = next.MinimumSize = new Size(compact ? GuidePx(58) : 112, 42);
        LayoutView();
    }

    void Draw()
    {
        const uint wmSetRedraw=0x000B;
        var window=content.IsHandleCreated&&content.Visible?content.Handle:IntPtr.Zero;
        if(window!=IntPtr.Zero)SendMessage(window,wmSetRedraw,IntPtr.Zero,IntPtr.Zero);
        content.SuspendLayout();
        try{
        certificateAction=null;modeHint=null;
        foreach (var c in new Control[] { mode, game, user, runtime, steam, launch, details, configure, stopSteam, cleanHistory, related, restoreConflicts, removeCertificate, renew, conflicts, repairMissing, repairGameVpk, allowReadOnly, removeRuntime }) c.Parent?.Controls.Remove(c);
        foreach (var c in content.Controls.Cast<Control>().ToArray()) c.Dispose();
        var guide = step == FirstSetupPage;
        firstSetupView = null;
        sections.Clear(); content.AutoScrollPosition = Point.Empty;
        column = new FlowLayoutPanel { Location = new Point(guide ? GuideGutter : 24, 0), AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false, Margin = Padding.Empty, Padding = new Padding(0, 0, 0, 10) };
        content.Controls.Add(column);
        var showGuide = !steamOnly && (guide || (step == 4 && firstSetupIncluded) ||
            (step is 2 or 3 && Mode == "install" && Flag(plan, "firstSetup")));
        var visibleStep = guide ? 4 : step == 4 && showGuide ? 5 : step;
        title.Text = guide ? "首次设置" : StepNames[step];
        subtitle.Text = guide ? "游戏翻译组件已安装。" : StepDescriptions[step];
        stage.Text = $"STEP {visibleStep + 1:00} / {(showGuide ? 6 : 5):00}";
        statusLine.Visible = toolButtons.Visible = !guide;
        navigation.Step = visibleStep;
        navigation.FirstSetup = showGuide;
        navigation.Busy = busy;
        navigation.Invalidate();
        changeMode.Visible = step > 0 && !steamOnly && !guide;
        changeMode.Enabled = !busy && !writing;
        steamManagement.Visible = browserSettings.Visible = !guide;
        steamManagement.Text=steamOnly?"返回安装器":"启动项管理";
        previous.Enabled = !steamOnly && !busy && step > 0 && step < 3;
        previous.Visible = !guide;
        firstSetupSkip.Visible = guide;
        next.Enabled = !busy; next.Text = !ready ? "重新检测" : step switch { 0 => "下一步", 1 => "检查并预览", 2 => Mode == "uninstall" ? "确认卸载" : "开始执行", 3 => "执行中…", _ => "返回首页" };
        AcceptButton = guide ? null : next;
        if(steamOnly&&step==1){title.Text="Steam 启动项";subtitle.Text="检查所选账号，确认后再执行。";next.Text="预览所选账号";}

        if (errorMessage.Length > 0)
        {
            var error = Section("当前步骤未完成", errorMessage);
            ButtonRow(error, Button("导出诊断日志（三合一）…", ExportLog));
        }
        if (step == 0) DrawCertificate();
        else if (step == 1) {if(steamOnly)DrawSteamOnly();else DrawLocations();}
        else if (step == 2) DrawReview();
        else if (guide) DrawFirstSetup();
        else DrawResults();
        LayoutGuideChrome(guide); SetInteractive(ready && !busy && (!guide || guideOperation == GuideOperation.None));
        if (guide) RefreshFirstSetupActions();
        }finally{
            content.ResumeLayout(true);
            if(window!=IntPtr.Zero){SendMessage(window,wmSetRedraw,(IntPtr)1,IntPtr.Zero);content.Invalidate(true);}
        }
    }
    void DrawCertificate()
    {
        DrawMaintenance();
        var operation = Section("选择操作");
        var uninstall = AsyncButton("卸载同频…", async () =>
        {
            mode.SelectedIndex = 2;
            await Next();
        }, ButtonKind.Danger);
        uninstall.Name = "uninstallButton";
        Row(operation, "", mode, uninstall);
        if (BuildInfo.IsLite)
            Note(operation, "你正在安装同频精简版 " + InstallerVersion.Current + "。精简版提供文字聊天翻译与词库，使用独立的版本号和更新通道。");
        Note(operation, Flag(snapshot, "installed") ? "已检测到 " + Str(snapshot, "installedVersion") + "，更新将沿用原程序目录。" : "首次安装将使用独立程序目录。");
        var cert = Field(snapshot, "certificate");
        var valid = ready && Flag(cert, "ready");
        var card = Section("本机 HTTPS 证书", ready ? Str(cert, "message", "证书状态暂不可用，请重新检测。") : busy ? "正在校验运行包并读取本机状态…" : "本机检测尚未完成，请点击右下角“重新检测”。");
        if (valid) Note(card, "证书名称：DeadlockTranslate localhost  ·  有效期至 " + Str(cert, "expires"));
        else Note(card, "首次安装需要本人在 Windows 弹窗确认信任，请留在电脑前完成这一步。");
        var thumb = Str(cert, "thumbprint"); if (thumb.Length > 0) Note(card, "指纹：" + thumb);
        certificateAction=(ActionButton)AsyncButton("撤销本程序证书信任…",RunCertificateAction);
        certificateAction.Size=certificateAction.GetPreferredSize(Size.Empty);
        certificateAction.AutoSize=false;
        ButtonRow(card,certificateAction,AsyncButton("重新检测",async()=>await Work(Inspect)));
        Check(card,renew);
        var note = Section("接下来");
        modeHint=Label(note,"");
        modeHint.AutoSize=false;modeHint.AutoEllipsis=true;modeHint.Height=modeHint.Font.Height+2;modeHint.Tag="full-width";
        Note(note, "安装器使用当前 Windows 用户。目录需要写入权限时，可在“更多选项”中选择管理员重开。");
        if (Str(snapshot, "recordError").Length > 0) Label(note, Str(snapshot, "recordError"));
        RefreshModeControls();
    }
    void DrawLocations()
    {
        DrawRuntimeChoice();
        var paths = Section("游戏与程序", Mode == "uninstall"
            ? "卸载会移除游戏内的同频组件。请确认原游戏和程序位置。"
            : "更新会同时处理后台、设置页和游戏 VPK。");
        Row(paths, "Deadlock 游戏目录", game, Button("浏览…", () => Browse(game)), AsyncButton("深层扫描", Deep));
        Note(paths, "可粘贴游戏根目录、citadel 文件夹或 deadlock.exe。扫描最多 60 秒，支持取消。");
        Row(paths, "翻译程序目录", runtime, Button("浏览…", () => Browse(runtime)));
        Note(paths, "留空会自动使用上次目录或建议目录。要换位置，可选择游戏目录之外的空文件夹。");
        var launchCard = Section("Steam 与启动方式");
        Row(launchCard, "Steam 目录", steam, Button("浏览…", () => Browse(steam)), AsyncButton("读取账号", async () => await Work(Inspect)));
        if (Mode != "uninstall") DrawSteamAccounts(launchCard);
        configure.Text = Mode == "uninstall" ? "清除此 Steam 目录所有账号中指向本程序的启动前缀" : "自动配置所选账号的 Deadlock 启动项";
        Check(launchCard, configure); Check(launchCard, stopSteam);
        if (Mode != "uninstall") {
            Note(launchCard,"启动项会按游戏所需权限运行。需要管理员权限时请由当前 Windows 用户确认 UAC。");
        }
        if (Mode == "uninstall")
        {
            var cleanup = Section("卸载选项");
            Check(cleanup, restoreConflicts); Check(cleanup, removeCertificate); Check(cleanup, removeRuntime);
            Note(cleanup, "游戏内同频组件随卸载自动移除。重装时可继续使用已有词库、设置和密钥。");
        }
        var recovery = Section("安装记录恢复", "手动删除后可以直接选择安装或修复；这里也可以检测旧包，找不到时会引导重新安装。");
        ButtonRow(recovery, AsyncButton("恢复安装记录…", async () =>
        {
            if (MessageBox.Show("将检测原翻译包并尝试恢复记录；旧包已经删除时会引导重新安装，不要求手动复制旧 VPK。损坏记录会先备份。继续？", Text, MessageBoxButtons.YesNo) != DialogResult.Yes) return;
            await Work(async () => {
                var q= Request("recover");q["replaceBrokenRecord"]=true;
                var result=await runner!.Run(q);
                if(Field(result,"runtimeChoice").ValueKind==JsonValueKind.Object){ShowRuntimeChoice(result);return;}
                await Inspect();
                if(Flag(result,"reinstallRequired")){
                    runtime.Text=Str(result,"runtime",runtime.Text);
                    game.Text=Str(result,"game",game.Text);
                    Log(Str(result,"message"));
                }else Log("安装记录已恢复。");
            }, true);
        }));
    }
    void DrawReview()
    {
        var summary = Section(Mode == "install" ? Flag(plan, "installed") ? "覆盖更新" : "首次安装" : Mode == "repair" ? "修复安装" : "卸载同频");
        var targetEdition = BuildInfo.IsLite ? "精简版" : "完整版";
        var installedEdition = Str(plan, "installedEdition") == "lite" ? "精简版" : "完整版";
        Label(summary, Mode == "install" && Flag(plan, "installed")
            ? installedEdition + " " + Str(plan, "version") + "  →  " + targetEdition + " " + InstallerVersion.Current
            : "本安装包为同频" + targetEdition + " " + InstallerVersion.Current);
        if (Mode != "uninstall" && Flag(plan, "installed") && installedEdition != targetEdition)
            Note(summary, "直接安装当前版本即可切换。安装器会自动带入个人词库、收发语言、发送快捷键、收发开关、双语选项和大模型配置与密钥。");
        if (Mode == "uninstall")
            Note(summary, "确认后会移除游戏目录中核实属于同频的翻译包，游戏内的聊天翻译、语音字幕和出装翻译随之卸载。");
        Label(summary, "游戏：" + game.Text + "\n程序：" + runtime.Text + "\n启动项：" + (ConfigureSelectedSteam ? "自动配置" : "手动配置") + (Mode != "uninstall" ? "\n已勾选账号：" + user.CheckedItems.Count : ""));
        if (OfferCleanup)
        {
            Check(summary, cleanHistory);
            Note(summary, "可选。请先完整退出 Steam，运行中会跳过。仅处理当前 Windows 用户下确认属于同频的旧聊天和出装请求。大库可能耗时数分钟。备份含私人数据，保存在 %LOCALAPPDATA%\\DeadlockTranslate-HistoryBackup，请勿分享。");
        }
        var correction=Field(plan,"gameCorrection");
        if(correction.ValueKind==JsonValueKind.Object)Note(summary,Str(correction,"message")+"\n原选择："+Str(correction,"requested"));
        if(Flag(plan,"runtimeDefaulted"))Note(summary,"程序目录留空，已选择建议位置。");
        var runtimeMove=Field(plan,"runtimeMove");
        if(runtimeMove.ValueKind==JsonValueKind.Object){
            var paths=Section("本次程序位置");
            Label(paths,"上次目录："+Str(runtimeMove,"oldRuntime","无法从旧记录确认")+"\n本次目录："+Str(runtimeMove,"runtime"));
            Note(paths,"新目录会接收完整程序，旧目录文件保留。安装记录会在成套更新后指向新位置，请按完成页确认 Steam 启动项。");
        }
        var migration=Field(plan,"migration");
        if(migration.ValueKind==JsonValueKind.Object){
            var recovery=Section("游戏重装 / 目录迁移",Str(migration,"message"));
            Label(recovery,"旧游戏："+Str(migration,"oldGame")+"\n当前游戏："+Str(migration,"newGame"));
            Note(recovery,"点击执行后自动备份旧记录、重建当前游戏记录并成套恢复。旧位置只停用哈希确认的本程序 VPK，不改写其他 Mod 或旧游戏配置；失败时尝试回退。");
        }
        var reinstall=Field(plan,"reinstall");
        if(reinstall.ValueKind==JsonValueKind.Object&&(Str(reinstall,"kind")!="fresh"||Str(reinstall,"recordState")=="invalid")){
            var recovery=Section("手动删除后的重新安装",Str(reinstall,"message"));
            Label(recovery,"原程序目录："+Str(reinstall,"originalRuntime")+"\n本次安装目录："+Str(reinstall,"runtime"));
            Note(recovery,"无需先卸载，也不需要复制旧 VPK 或手动修改记录。个人设置、密钥和有效证书保留；原记录缺失时，不猜测旧游戏配置的卸载归属。");
        }
        if(Flag(plan,"needsGameRepair")){
            var gameVpk=Field(plan,"gameVpk");var repair=Section("自动恢复游戏 VPK",Str(gameVpk,"message"));
            Label(repair,"原记录："+Str(gameVpk,"recordedTarget")+"\n恢复目标："+Str(gameVpk,"target"));
            foreach(var item in Items(Field(gameVpk,"matches")))Note(repair,item.GetString()??"");
            if(Mode=="install"||Flag(plan,"fullRepair"))Check(repair,repairGameVpk);else Note(repair,"没有可确认的安装记录时，请先恢复安装记录或选择首次安装。");
        }
        if ((Mode == "install" || Flag(plan,"fullRepair")) && Flag(plan, "needsRepair"))
        {
            var repair = Section("自动成套修复程序"); Check(repair, repairMissing);
            Note(repair, "确认后会恢复程序文件，自定义词库保持原样。");
            var integrity=Field(plan,"runtimeIntegrity");
            foreach(var issue in Items(Field(integrity,"issues"))){var code=Str(issue,"code");var reason=code switch{"missing-file"=>"文件缺失","hash-mismatch"=>"内容与原包清单不一致","record-runtime-mismatch"=>"运行目录 VPK 与游戏安装记录不一致","version-mismatch"=>"运行包与安装记录版本不同","invalid-pairing-format"=>"后台配对文件格式损坏","pairing-vpk-mismatch"=>"后台与 VPK 配对不一致","missing-manifest"=>"原运行包清单缺失","missing-file-hash"=>"原清单缺少该文件哈希","invalid-manifest"=>"原运行包清单损坏",_=>code};Label(repair,Str(issue,"file")+" · "+reason);}
            Note(repair,"配对检查只显示是否匹配，不显示配对凭据。后台与 VPK 将用同一份已校验的运行包成套替换。");
        }
        var readiness=Section("安装前检查", "此页不写入配置。开始执行前会再次检查，并测试目标目录的写入权限。");
        var checks=Items(Field(plan,"preflight")).ToArray();
        Note(readiness, "已检查 "+checks.Length+" 个目标；程序、游戏 VPK 与安装记录一起校验。");
        DrawSteamPreview(readiness);
        foreach(var check in checks.Where(v=>Flag(v,"blocking")||Flag(v,"requiresReadOnlyConsent")||Str(v,"code") is "file-locked" or "steam-manual-fallback")){
            var child = Field(check,"childProcess");
            var message = child.ValueKind == JsonValueKind.Object
                ? InstallStepException.StageName(Str(child,"stage")) + "\n" + Str(check,"message")
                : Str(check,"message") + "\n" + Str(check,"path");
            Label(readiness,message);Note(readiness,Str(check,"remedy"));
        }
        if(Flag(plan,"needsReadOnlyConsent"))Check(readiness,allowReadOnly);
        ButtonRow(readiness, Button("重新检查",()=>{step=1;Draw();}),Button("管理员重开",Elevate),Button("导出诊断日志（三合一）…",ExportLog));
        ButtonRow(readiness,Button("打开游戏 Mod 目录",()=>OpenFolder(Path.Combine(game.Text,"game","citadel","addons"))),Button("打开程序目录",()=>OpenFolder(runtime.Text)));
        var resources = Section("游戏资源检查", conflicts.Items.Count == 0 ? "未发现需要处理的资源冲突。已识别的 QOL 包会自动忽略。" : "QOL 包按兼容规则自动忽略。勾选表示同意停用其他所选整包，请核对其功能。");
        if (conflicts.Items.Count > 0)
        {
            conflicts.Tag = "full-width"; conflicts.Margin = new Padding(0, 5, 0, 7); conflicts.BackColor = card; conflicts.ForeColor = ink;
            conflicts.Height = 150; resources.Controls.Add(conflicts); Check(resources, related);
        }
        if (Mode != "uninstall")
        {
            var prefix = Section("Steam 启动项"); Row(prefix, "", launch, Button("复制", CopyLaunch));
            Note(prefix, "自动配置失败时可粘贴到 Steam → Deadlock 属性 → 启动选项。普通游戏参数保留在末尾。");
        }
        if (Flag(plan, "gameRunning")) Label(summary, "检测时游戏仍在运行。请先退出，再返回上一步重新检查。");
    }
    void DrawResults()
    {
        var result = Section(step == 3 ? "执行进度" : completionNotes ? "核心操作完成，请查看后续事项" : "操作完成");
        if (step == 4)
        {
            var exportGame = Button("导出诊断日志（三合一）…", ExportLog);
            exportGame.Name = "exportGameLogButton";
            if(Mode == "uninstall") ButtonRow(result, exportGame);
            else
            {
                var settings = AsyncButton("打开浏览器设置", OpenBrowserSettings);
                settings.Name = "openBrowserSettingsButton";
                ButtonRow(result, settings, exportGame);
            }
        }
        details.Tag = "full-width"; details.Height = step == 3 ? 320 : 230; details.Margin = new Padding(0, 6, 0, 4);
        details.BackColor = card; details.ForeColor = ink; details.Font = new Font("Microsoft YaHei UI", 9);
        result.Controls.Add(details);
        if (step == 4)
        {
            if (historyResult.Length>0) Note(result,historyResult);
            if (Items(Field(snapshot,"pending")).Any()) DrawMaintenance();
            else if(VisibleHealthChecks().Any())DrawHealthReport(Section("安装后体检"));
            if (Mode != "uninstall")
            {
                var manual = Section("手动启动项备用"); Row(manual, "", launch, Button("复制", CopyLaunch));
            }
            var follow = Section("下一步", Mode == "uninstall" ? "如采用手动清理启动项，请移除翻译前缀后再启动游戏。" : "首次信任证书后，完整退出并重启 Steam，再从游戏库启动 Deadlock。");
            if (firstSetupIncluded && firstSetupTourUnavailable)
                Note(follow, "翻译设置已保存。浏览器教学未能打开，可用窗口顶部的「浏览器后台设置」查看和修改配置。");
            ButtonRow(follow, Button("打开程序目录", () => OpenFolder(completedRuntime.Length > 0 ? completedRuntime : runtime.Text)), Button("打开备份", () => OpenFolder(Path.Combine(state, "backups"))));
        }
    }

    void ShowOffscreen()
    {
        StartPosition = FormStartPosition.Manual; Location = new Point(-32000, -32000); ShowInTaskbar = false; Show();
    }
    void CaptureImage(string path)
    {
        Application.DoEvents(); LayoutView(); PerformLayout(); content.PerformLayout(); Application.DoEvents();
        using var bitmap = new Bitmap(Width, Height); DrawToBitmap(bitmap, new Rectangle(Point.Empty, Size));
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!); bitmap.Save(path);
    }
    public void SavePreview(string path)
    {
        ready = true; suppressDialogs = true;
        snapshot = JsonSerializer.SerializeToElement(new { installed = true, installedVersion = "0.6.8", certificate = new { ready = true, message = "已有有效且受信任的证书，无需重复安装。", expires = "2027-10-11", thumbprint = new string('A', 40) } });
        plan = JsonSerializer.SerializeToElement(new { installed = true, version = "0.6.8", conflicts = Array.Empty<object>() });
        runtime.Text = @"D:\Apps\DeadlockTranslate"; game.Text = @"D:\SteamLibrary\steamapps\common\Deadlock"; steam.Text = @"D:\Steam";
        launch.Text = "\"" + runtime.Text + "\\DeadlockTranslate.exe\" --steam-game %command%";
        user.Items.Add(new Account("123456789", true, "Steam 玩家"), true);
        user.Items.Add(new Account("123456790", false, "第二个账号"), true);
        ShowOffscreen();
        string Variant(string name) => Path.Combine(Path.GetDirectoryName(path)!, Path.GetFileNameWithoutExtension(path) + "-" + name + ".png");
        step = 0; Draw(); CaptureImage(path);
        File.WriteAllText(Path.ChangeExtension(path,"layout.json"),JsonSerializer.Serialize(new{dpi=DeviceDpi,size=Size,mode=mode.Bounds,row=mode.Parent!.Bounds,section=mode.Parent.Parent!.Bounds,visible=mode.Visible,sidebar=navigation.Bounds,updateHistoryAvailable=toolButtons.Controls.Cast<Control>().Any(c=>c.Name=="updateHistoryButton"&&c.Visible)}));
        IEnumerable<Control> Descendants(Control parent) => parent.Controls.Cast<Control>().SelectMany(c => new[] { c }.Concat(Descendants(c)));
        var hoverButton = Descendants(content).OfType<ActionButton>().First(b => b.Text == "重新检测");
        typeof(ActionButton).GetMethod("OnMouseEnter", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.Invoke(hoverButton, [EventArgs.Empty]);
        CaptureImage(Variant("hover"));
        typeof(ActionButton).GetMethod("OnMouseLeave", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.Invoke(hoverButton, [EventArgs.Empty]);
        var focusMessage = Message.Create(Handle, 0x127, new IntPtr(0x10002), IntPtr.Zero);
        base.WndProc(ref focusMessage); hoverButton.Focus(); CaptureImage(Variant("focus"));
        busy = true; Draw(); CaptureImage(Variant("busy")); busy = false;
        errorMessage = "检测未完成，请确认程序目录可访问后重新检测。"; Draw(); CaptureImage(Variant("error")); errorMessage = "";
        var pageBeforeMode=column;
        var modeParent=mode.Parent;
        var modeHandle=mode.Handle;
        var certBeforeMode=certificateAction;
        bool KeepsModeControls()=>ReferenceEquals(pageBeforeMode,column)&&ReferenceEquals(modeParent,mode.Parent)&&
            mode.IsHandleCreated&&mode.Handle==modeHandle&&ReferenceEquals(certBeforeMode,certificateAction);
        mode.SelectedIndex=1;
        if(!KeepsModeControls()||!renew.Enabled||modeHint?.Text.Contains("成套修复")!=true)throw new InvalidOperationException("Repair mode rebuilt or failed to update the existing controls.");
        mode.SelectedIndex=2; CaptureImage(Variant("mode-uninstall"));
        if(!KeepsModeControls()||renew.Enabled||certificateAction?.Text!="撤销本程序证书信任…")throw new InvalidOperationException("Uninstall mode rebuilt or failed to update the existing controls.");
        mode.SelectedIndex=0;
        if(!KeepsModeControls()||!renew.Enabled)throw new InvalidOperationException("Install mode rebuilt the current page.");
        if(!steamManagement.Visible||steamManagement.PointToScreen(Point.Empty).Y>=content.PointToScreen(Point.Empty).Y)
            throw new InvalidOperationException("Steam management is not available in the installer header.");
        if(!browserSettings.Visible||!ReferenceEquals(steamManagement.Parent,browserSettings.Parent)||
            browserSettings.Top!=steamManagement.Top||browserSettings.Left<steamManagement.Right)
            throw new InvalidOperationException("Browser settings is not beside Steam management.");
        if (gameLogMenuItem?.Text != "导出诊断日志（三合一）…" || !gameLogMenuItem.Enabled)
            throw new InvalidOperationException("Game log export is unavailable in installer tools.");
        step = 1; Draw(); CaptureImage(Variant("locations"));
        var previousRuntime=runtime.Text;
        steamManagement.PerformClick();
        if(!steamOnly||step!=1||steamManagement.Text!="返回安装器")throw new InvalidOperationException("The header button did not open Steam management.");
        CaptureImage(Variant("steam-multi"));
        SetSteamSelection([]);
        steamManagement.PerformClick();
        if(steamOnly||step!=1||runtime.Text!=previousRuntime||SelectedSteamIds().Length!=2)throw new InvalidOperationException("Returning from Steam management did not restore the installation draft.");
        runtimeChoice=JsonSerializer.SerializeToElement(new{current=runtime.Text,previous=@"D:\Old\DeadlockTranslate",canUseCurrent=true,recordHash=new string('0',64)});
        Draw(); CaptureImage(Variant("runtime-choice")); runtimeChoice=default;
        step = 2; Draw(); CaptureImage(Variant("review"));
        plan=JsonSerializer.SerializeToElement(new{installed=true,version="0.6.16",needsReadOnlyConsent=true,blocked=false,preflight=new[]{new{path=@"D:\SteamLibrary\steamapps\common\Deadlock\game\citadel\gameinfo.gi",code="read-only",requiresReadOnlyConsent=true,blocking=false,message="游戏配置为只读，需要明确允许临时解除只读",remedy="仅修改这一个配置文件的只读属性，操作后恢复；不会修改整个目录权限。"}}});
        Draw();CaptureImage(Variant("readonly"));
        plan=JsonSerializer.SerializeToElement(new{installed=true,version="0.6.20",needsGameRepair=true,needsRepair=true,gameVpk=new{state="occupied",recordedTarget=@"D:\SteamLibrary\steamapps\common\Deadlock\game\citadel\addons\pak90_dir.vpk",target=@"D:\SteamLibrary\steamapps\common\Deadlock\game\citadel\addons\pak91_dir.vpk",message="原位置内容已改变，将保留原文件，在新的空槽位恢复完整翻译包"},runtimeIntegrity=new{issues=new[]{new{file="pairing.key",code="pairing-vpk-mismatch"},new{file="DeadlockTranslate.exe",code="hash-mismatch"}}}});
        repairMissing.Checked=repairGameVpk.Checked=true;Draw();CaptureImage(Variant("recovery"));
        plan=JsonSerializer.SerializeToElement(new{installed=true,version="0.6.20",needsGameRepair=true,needsRepair=true,reinstall=new{kind="reinstall-in-place",recordState="missing",originalRuntime=runtime.Text,runtime=runtime.Text,message="安装记录已丢失，已确认原程序目录。保留个人数据，自动重建记录并成套重装，无需先卸载。"},gameVpk=new{state="missing",recordedTarget=@"D:\SteamLibrary\steamapps\common\Deadlock\game\citadel\addons\pak90_dir.vpk",target=@"D:\SteamLibrary\steamapps\common\Deadlock\game\citadel\addons\pak90_dir.vpk",message="游戏翻译 VPK 已被手动删除，将从完整安装包恢复"}});
        Draw();CaptureImage(Variant("reinstall"));
        plan=JsonSerializer.SerializeToElement(new{installed=true,version="0.7.1",needsGameRepair=true,needsRepair=true,blocked=false,migration=new{oldGame=@"D:\Steam\steamapps\common\Deadlock",newGame=game.Text,oldState="missing",message="检测到游戏重装或迁移：将备份旧记录，在当前游戏恢复成套翻译包。"},gameCorrection=new{requested=@"D:\Steam\steamapps\common\Deadlock",selected=game.Text,message="原游戏已不完整，已找到唯一有效的新游戏目录。"},preflight=new[]{new{code="steam-manual-fallback",blocking=false,message="自动配置 Steam 暂不可用，核心安装可以继续；完成页会提供完整启动项。",remedy="尚未选择可用的 Steam 账号。"}}});
        Draw();CaptureImage(Variant("migration"));
        mode.SelectedIndex=2;
        plan=JsonSerializer.SerializeToElement(new{installed=true,version="0.7.1",blocked=false,gameCorrection=new{requested=game.Text,selected=@"D:\Steam\steamapps\common\Deadlock",message="将按旧安装记录卸载；旧游戏已不完整，保留个人数据，不修改新游戏。"}});
        Draw();CaptureImage(Variant("orphan-uninstall"));mode.SelectedIndex=0;
        step = 4; details.Text = "✓ 后台程序与游戏 VPK 已成套更新\r\n✓ 个人设置、密钥与证书已保留\r\n✓ Steam 启动项已检查"; Draw(); CaptureImage(Variant("complete"));
        var exportControl = content.Controls.Find("exportGameLogButton", true).Single();
        var settingsControl = content.Controls.Find("openBrowserSettingsButton", true).Single();
        if (!exportControl.Visible || !settingsControl.Visible || exportControl.Parent != settingsControl.Parent ||
            exportControl.Left < settingsControl.Right || exportControl.Right > exportControl.Parent!.ClientSize.Width)
            throw new InvalidOperationException("Completion shortcuts are missing or clipped.");
        completionNotes=true;details.Text="✓ 后台、设置页和游戏 VPK 已成套恢复\r\n✓ 旧安装记录与已确认的旧 VPK 已备份\r\nSteam 自动配置未完成，请复制下方完整启动项到 Steam → Deadlock 属性 → 启动选项。";Draw();CaptureImage(Variant("manual-steam"));completionNotes=false;
        plan = JsonSerializer.SerializeToElement(new { firstSetup = true, installed = false, conflicts = Array.Empty<object>() });
        step = 3;
        details.Text = "✓ 后台程序与游戏 VPK 已安装\r\n✓ 安装文件校验通过\r\n✓ Steam 启动项已配置";
        busy = true; Draw(); CaptureImage(Variant("first-setup-install")); busy = false;
        firstSetupIncluded = true;
        step = FirstSetupPage;
        var demo = new FirstSetupPreviewClient { ConflictOnSave = true, FailFirstTrial = true };
        firstSetupPreviewFactory = () => demo;
        Draw(); CaptureImage(Variant("first-setup-connect"));
        LoadFirstSetup().GetAwaiter().GetResult(); CaptureImage(Variant("first-setup"));
        next.PerformClick(); CaptureImage(Variant("first-setup-sending"));
        next.PerformClick(); CaptureImage(Variant("first-setup-service"));
        ((RadioButton)content.Controls.Find("qualityFirstSetup", true).Single()).Checked = true;
        CaptureImage(Variant("first-setup-deepseek"));
        SetGuideValue((ComboBox)content.Controls.Find("firstSetupApiProvider", true).Single(), "custom");
        ((TextBox)content.Controls.Find("firstSetupApiAddress", true).Single()).Text = "https://api.example.com/v1";
        ((TextBox)content.Controls.Find("firstSetupApiModel", true).Single()).Text = "example-chat";
        CaptureImage(Variant("first-setup-custom"));
        var regularSize = ClientSize;
        MinimumSize = Size.Empty; ClientSize = new Size(800, 575);
        CaptureImage(Variant("first-setup-small"));
        content.ScrollControlIntoView(content.Controls.Find("firstSetupApiKey", true).Single());
        CaptureImage(Variant("first-setup-small-fields"));
        content.ScrollControlIntoView(content.Controls.Find("firstSetupApiModel", true).Single());
        CaptureImage(Variant("first-setup-small-model"));
        content.AutoScrollPosition = Point.Empty;
        ClientSize = regularSize;
        ((RadioButton)content.Controls.Find("freeFirstSetup", true).Single()).Checked = true;
        next.PerformClick(); CaptureImage(Variant("first-setup-review"));
        next.PerformClick(); CaptureImage(Variant("first-setup-conflict"));
        firstSetupAlternate!.PerformClick();
        next.PerformClick(); CaptureImage(Variant("first-setup-saved"));
        firstSetupAlternate!.PerformClick(); CaptureImage(Variant("first-setup-trial-retry"));
        firstSetupAlternate.PerformClick(); CaptureImage(Variant("first-setup-trial-result"));
        next.PerformClick(); CaptureImage(Variant("first-setup-complete"));
        firstSetupPreviewFactory = null;
        step = FirstSetupPage;
        Draw();
        LoadFirstSetup().GetAwaiter().GetResult();
        firstSetupSkip.PerformClick(); CaptureImage(Variant("first-setup-skipped"));
        firstSetupIncluded = false;
        step = 0; MinimumSize = Size.Empty; ClientSize = new Size(900, 610); Draw(); CaptureImage(Variant("small"));
        if(new Control[]{allowReadOnly,repairMissing,repairGameVpk}.Any(c=>c.IsDisposed))throw new InvalidOperationException("Shared repair controls were disposed while switching installer pages.");
        Close();
    }
    public async Task RunStartupCheck(string folder)
    {
        suppressDialogs = true; ShowOffscreen(); await Prepare();
        CaptureImage(Path.Combine(folder, "startup.png"));
        var result = new
        {
            ok = ready, error = errorMessage, version = InstallerVersion.Current,
            gameCandidates = Items(Field(snapshot, "games")).Count(), steamAccounts = Items(Field(snapshot, "users")).Count(),
            certificateReady = Flag(Field(snapshot, "certificate"), "ready"), installed = false,
            labelsEnabled = sections.SelectMany(s => s.Controls.Cast<Control>()).OfType<Label>().All(l => l.Enabled),
            disabledButtonText = previous.DisplayTextColor.ToArgb()
        };
        await File.WriteAllTextAsync(Path.Combine(folder, "startup-check.json"), JsonSerializer.Serialize(result));
        Close();
    }
}
