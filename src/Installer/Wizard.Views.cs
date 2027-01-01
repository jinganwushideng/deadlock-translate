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
    readonly ActionButton changeMode=new(ButtonKind.Quiet){Text="切换操作",Visible=false,WizardStyle=true};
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

    private bool RequiresTrust => Mode=="install" && (!Flag(Field(snapshot,"certificate"),"ready") || renew.Checked);
    private void RefreshModeControls()
    {
        if(step!=0 || steamOnly || certificateAction is not {IsDisposed:false} action || modeHint is not {IsDisposed:false} hint)return;
        var uninstall=Mode=="uninstall";
        var valid=ready&&Flag(Field(snapshot,"certificate"),"ready");
        var pending=Items(Field(snapshot,"pending")).Any();
        action.Kind=uninstall?ButtonKind.Danger:ButtonKind.Secondary;
        action.Text=uninstall?"撤销本程序证书信任…":renew.Checked?"重新生成证书":valid?"检查现有证书":"准备并信任证书";
        action.Visible=!RequiresTrust;
        if(content.Controls.Find("trustNote",true).FirstOrDefault() is Label trust)
            trust.Visible=!uninstall;
        if(content.Controls.Find("certificateName",true).FirstOrDefault() is Label certificateName)
            certificateName.Visible=!uninstall;
        action.Invalidate();
        renew.Enabled=ready&&!busy&&!uninstall;
        if(renew.Parent is Control detailsPanel)
            renew.Visible=!uninstall && detailsPanel.Controls[0].Tag is true;
        hint.Text=Mode switch {
            "uninstall"=>"先选择要移除的组件。个人设置和词库会保留。",
            "repair"=>"检查并修复已有安装。成套修复需要有效证书。",
            _ when Flag(snapshot,"installed")=>"已安装 "+Str(snapshot,"installedVersion")+"，更新将沿用原目录和个人设置。",
            _=>"安装游戏内翻译组件和本机翻译服务。"
        };
        title.Text=uninstall?"卸载同频":Mode=="repair"?"修复同频":Flag(snapshot,"installed")?"更新同频":"安装同频";
        subtitle.Text=BuildInfo.IsLite?"精简版  ·  文字聊天翻译与词库，使用独立更新通道。":"完整版  ·  聊天翻译、语音字幕与出装翻译";
        next.Text=!ready?"重新检测":pending?"请先处理未完成项":uninstall?"选择卸载内容":RequiresTrust?
            (renew.Checked?"重建并信任证书":"信任证书并继续"):Mode=="repair"?"选择修复位置":"确认安装位置";
        next.Enabled=!busy&&(!ready||!pending);
        AcceptButton=RequiresTrust||pending?null:next;
    }

    private async Task RunCertificateAction(bool continueAfterTrust=false)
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
            if(continueAfterTrust&&Flag(Field(snapshot,"certificate"),"ready")&&!Items(Field(snapshot,"pending")).Any()&&!closeAfterWork)
                step=1;
        },true);
    }

    string errorMessage = "";
    static readonly string[] StepNames = ["准备开始", "选择安装位置", "检查并确认", "正在执行", "操作结果"];
    static readonly string[] StepDescriptions = [
        "已有有效证书可直接沿用。",
        "自动填写已发现的位置；找不到时可浏览、扫描或直接粘贴路径。",
        "检查目录、启动方式与资源冲突，确认后执行。",
        "请保持窗口开启，并确认 Windows 弹窗。",
        "查看结果与待办，再从 Steam 启动游戏。"
    ];

    // A silhouette in the empty end of the heading. Never overlap a wrapped subtitle.
    private void PaintSkyline(object? sender, PaintEventArgs e)
    {
        if (sender is not Control area || title.Parent == null) return;
        var width = Math.Min(area.Width - Math.Max(title.Right,subtitle.Right) - 20, area.Height * 3);
        if (width < 175 || area.Height < 90) return;
        var g = e.Graphics;
        var saved = g.Save();
        float scale = Math.Min(width / 300f, (area.Height - 4) / 112f);
        g.TranslateTransform(area.Width - 300 * scale, area.Height - 112 * scale);
        g.ScaleTransform(scale, scale);
        g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
        using var haze = new SolidBrush(Color.FromArgb(25,FirstSetupColors.Brass));
        using var moon = new SolidBrush(Color.FromArgb(165,FirstSetupColors.Brass));
        using var shadow = new SolidBrush(FirstSetupColors.Shell);
        using var roof = new SolidBrush(FirstSetupColors.Field);
        using var cable = new Pen(FirstSetupColors.Field,1.6f);
        using var wire = new Pen(Color.FromArgb(97,FirstSetupColors.Brass),.9f);
        g.FillEllipse(haze,137,6,90,90);
        g.FillEllipse(moon,146,15,72,72);
        g.FillEllipse(shadow,149,16,66,66);
        g.DrawEllipse(wire,141,10,82,82);
        for(int i=0;i<24;i++){
            float angle = MathF.PI*i/12, x=MathF.Cos(angle), y=MathF.Sin(angle);
            float end = i%3==0 ? 53 : 46;
            g.DrawLine(wire,182+x*42,51+y*42,182+x*end,51+y*end);
        }
        g.DrawLine(wire,182,33,182,65);
        g.FillPolygon(moon,new Point[]{new(171,49),new(182,42),new(193,49),new(182,56)});
        g.FillEllipse(roof,179,46,6,6);
        for (int i=0;i<18;i++){
            int top = 100 - i*2 - (i*17)%21;
            g.FillRectangle(haze, 15+i*16,top,17,112-top);
        }
        void Tower(int x,int y,int w,bool spire){
            g.FillRectangle(roof,x,y,w,112-y);
            g.FillRectangle(roof,x-2,y,w+4,3);
            if(spire){
                g.FillRectangle(roof,x+3,y-7,w-6,8);
                g.FillRectangle(roof,x+w/2-3,y-13,6,7);
                g.DrawLine(cable,x+w/2,y-33,x+w/2,y);
            }
            for(int j=5;j<w-2;j+=6)
                for(int h=y+6;h<105;h+=9)
                    if((h+j)%4==0)g.FillRectangle(moon,x+j,h,2,4);
        }
        Tower(41,94,22,false); Tower(63,77,29,false); Tower(91,58,20,true);
        Tower(111,93,29,false); Tower(140,82,24,true); Tower(164,99,18,false);
        Tower(182,87,25,false); Tower(207,67,30,true); Tower(237,78,19,false);
        Tower(256,41,32,true); Tower(288,54,21,false);
        g.DrawBezier(cable,0,56,51,83,80,58,101,36);
        g.DrawBezier(cable,101,36,181,103,230,54,272,15);
        g.DrawBezier(cable,101,42,176,109,231,62,272,22);
        g.Restore(saved);
    }

    void BuildLayout()
    {
        var outer = new ShellGrid { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, Margin = Padding.Empty, Padding = Padding.Empty };
        outer.ColumnStyles.Add(sidebarColumn);
        outer.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        outer.Controls.Add(navigation, 0, 0);
        Controls.Add(outer);
        var main = new ShellGrid { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 4, Margin = Padding.Empty, Padding = Padding.Empty };
        main.RowStyles.Add(new RowStyle(SizeType.Absolute,44));
        main.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        main.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        main.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        outer.Controls.Add(main, 1, 0);

        var headerGrid = new TableLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, ColumnCount = 2, RowCount = 2, Padding = new Padding(24, 9, 22, 14), Margin = Padding.Empty };
        installerHeader = headerGrid;
        headerGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        headerGrid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        var header = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true, Margin = Padding.Empty };
        stage.Font = new Font("Segoe UI", 8, FontStyle.Bold); stage.ForeColor = accent; stage.Margin = new Padding(0, 0, 0, 1);
        title.ForeColor = ink; title.Font = new Font("Microsoft YaHei UI", 18, FontStyle.Bold); title.Margin = new Padding(0, 0, 0, 3);
        subtitle.ForeColor = FirstSetupColors.Soft; subtitle.Margin = Padding.Empty;
        changeMode.Click+=(_,_)=>ReturnToStep(0);
        var headerActions=new FlowLayoutPanel{AutoSize=true,WrapContents=false,Anchor=AnchorStyles.Top|AnchorStyles.Right,Margin=new Padding(12,0,0,0)};
        foreach(var tool in new[] { steamManagement,browserSettings,changeMode }){
            tool.Font=new Font(Font.FontFamily,9f);
            tool.MinimumSize=new Size(64,34);
            tool.Padding=new Padding(8,5,8,5);
            tool.Margin=new Padding(0,3,6,0);
        }
        steamManagement.Margin=new Padding(0,3,6,0);
        steamManagement.Click+=(_,_)=>{if(steamOnly)CloseSteamManagement();else OpenSteamManagement();};

        browserSettings.Click+=async(_,_)=>await OpenBrowserSettings();
        headerActions.Controls.AddRange([steamManagement,browserSettings,changeMode]);
        header.Controls.AddRange([stage, title, subtitle]);
        header.Paint += PaintSkyline;
        header.Resize += (_,_) => header.Invalidate();
        subtitle.SizeChanged += (_,_) => header.Invalidate();
        title.SizeChanged += (_,_) => header.Invalidate();
        headerGrid.Controls.Add(header,0,0); BuildTitleBar(main,headerActions);
        headingMark = new HeadingMark { Size = new Size(150, 86), Anchor = AnchorStyles.Top | AnchorStyles.Right, Margin = Padding.Empty, Visible = false };
        headerGrid.Controls.Add(headingMark, 1, 1);
        headerGrid.SetRowSpan(header, 2);
        main.Controls.Add(headerGrid,0,1);
        content.Padding = Padding.Empty; content.Margin = Padding.Empty; content.BackColor = bg;
        main.Controls.Add(content, 0, 2);
        content.Resize += (_, _) => LayoutView();

        var footer = new TableLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, ColumnCount = 2, RowCount = 2, Padding = new Padding(24, 11, 24, 14), Margin = Padding.Empty };
        installerFooter = footer;
        footer.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        footer.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        statusLine.Font = new Font(Font.FontFamily, 8.5f); statusLine.ForeColor = FirstSetupColors.Soft; statusLine.Height = 24;
        statusLine.Margin = new Padding(0, 0, 0, 10); statusLine.Text = "";
        footer.Controls.Add(statusLine, 0, 0); footer.SetColumnSpan(statusLine, 2);

        var more = Button("更多选项", () => { }, ButtonKind.Quiet);
        var menu = new ContextMenuStrip();
        gameLogMenuItem = new ToolStripMenuItem("导出诊断日志（三合一）…", null, (_, _) => ExportLog()) { Name = "exportGameLogMenuItem" };
        menu.Items.Add(gameLogMenuItem);
        menu.Disposed += (_, _) => gameLogMenuItem = null;
        more.Disposed += (_, _) => menu.Dispose();
        menu.Items.Add("以管理员权限重开…", null, (_, _) => Elevate());
        menu.Items.Add(new ToolStripSeparator());
        var historyEntry=menu.Items.Add("更新日志",null,(_,_)=>ShowReleaseNotes());
        menu.Opening+=(_,_)=>historyEntry.Visible=toolButtons.Controls["updateHistoryButton"]?.Visible!=true;
        menu.Items.Add("检查更新…", null, (_, _) => ShowUpdates());
        menu.Items.Add("GitHub 项目 ↗", null, (_, _) => ReleaseNotesWindow.OpenProject(this));
        menu.Items.Add("关于与许可证…", null, (_, _) => ShowNotices());
        more.Click += (_, _) => menu.Show(more, new Point(0, -menu.GetPreferredSize(Size.Empty).Height));
        toolButtons.Controls.Add(more);
        var healthShortcut = AsyncButton("一键体检", ShowHealth, ButtonKind.Quiet);
        healthShortcut.Name = "healthShortcut"; healthShortcut.Padding=new Padding(8,6,8,6);
        toolButtons.Controls.Add(healthShortcut);
        content.Resize += (_, _) => FitHealthShortcut();
        var updates = Button("更新日志", ShowReleaseNotes, ButtonKind.Quiet); updates.Name = "updateHistoryButton";
        toolButtons.Controls.Add(updates); footer.Controls.Add(toolButtons, 0, 1);
        var actions = new FlowLayoutPanel { AutoSize = true, WrapContents = false, FlowDirection = FlowDirection.LeftToRight, Margin = Padding.Empty };
        previous.MinimumSize = next.MinimumSize = new Size(112, 42);
        next.Padding = new Padding(20,9,20,9); next.Margin = Padding.Empty; actions.Controls.AddRange([cancelScan, firstSetupSkip, previous, next]);
        footer.Controls.Add(actions, 1, 1); main.Controls.Add(footer, 0, 3);
        footer.Paint += (_, e) =>
        {
            using var rule = new Pen(FirstSetupColors.Border);
            e.Graphics.DrawLine(rule, footer.Padding.Left, 2, footer.Width - footer.Padding.Right - 1, 2);
        };
        progress.ForeColor = accent; progress.Height = 4; Controls.Add(progress);
        AcceptButton = next;content.HandleCreated+=(_,_)=>SetWindowTheme(content.Handle,"DarkMode_Explorer",null);
        details.HandleCreated+=(_,_)=>SetWindowTheme(details.Handle,"DarkMode_Explorer",null);
        ClientSizeChanged += (_, _) => { LayoutGuideChrome(step == FirstSetupPage); };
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
        var row = new FlowLayoutPanel { AutoSize = true, WrapContents = true, Margin = new Padding(0, 7, 0, 0), Tag = "full-width" };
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
            BackColor = Color.Transparent, Font = heading ? new Font(Font.FontFamily, 10.5f, FontStyle.Bold) : Font,
            Margin = new Padding(0, heading ? 0 : 6, 0, heading ? 5 : 4), Tag = "wrap-text"
        };
        parent.Controls.Add(label);
        return label;
    }
    void Note(FlowLayoutPanel parent, string text)
    {
        Label(parent, text);
        var l = (Label)parent.Controls[^1]; l.Font = new Font(Font.FontFamily, 9); l.ForeColor = FirstSetupColors.Soft;
    }
    void AddDecision(FlowLayoutPanel parent, DecisionRow box)
    {
        box.BackColor = parent.BackColor;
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
    void FitHealthShortcut()
    {
        if (toolButtons.Controls["healthShortcut"] is Control shortcut)
            shortcut.Visible = step == 0 && !steamOnly && !Items(Field(snapshot,"pending")).Any() && !VisibleHealthChecks().Any();
    }

    void SetInteractive(bool enabled)
    {
        void Walk(Control parent)
        {
            foreach (Control c in parent.Controls)
            {
                if (c is SelectionButton { Locked:true }) continue;
                if (c is System.Windows.Forms.Button or ComboBox or CheckBox or RadioButton or LinkLabel || c is TextBox { ReadOnly: false }) c.Enabled = enabled;
                Walk(c);
            }
        }
        // Keep labels and cards enabled so system-disabled text cannot turn the page black.
        Walk(content); toolButtons.Enabled = !busy; changeMode.Enabled = enabled && !busy && !writing;
        steamManagement.Enabled=enabled&&!writing;
        browserSettings.Enabled=enabled&&!writing&&!openingBrowserSettings;
        FitHealthShortcut();
        if (toolButtons.Controls["healthShortcut"] is Control shortcut) shortcut.Enabled = enabled && ready;
        if(gameLogMenuItem != null) gameLogMenuItem.Enabled = ready && enabled && !busy && !writing;
        mode.Enabled=enabled;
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
        var actionsWidth=guide&&headingMark?.Visible==true?headingMark.Width:0;
        subtitle.MaximumSize = new Size(Math.Max(180, content.ClientSize.Width - 72 - actionsWidth), 0);
        foreach (var section in sections)
        {
            section.MinimumSize = new Size(width, 0); section.MaximumSize = new Size(width, 32767); section.Width = width;
            var inner = width - section.Padding.Horizontal;
            foreach (Control c in section.Controls)
            {
                if (c.Tag as string == "wrap-text") c.MaximumSize = new Size(inner, 0);
                if (c is ActionButton fold && fold.Name.StartsWith("expand",StringComparison.Ordinal)) fold.Width = inner;
                else if (c is DecisionRow decision) decision.FitWidth(inner);
                else if (c is SelectionList list) list.FitWidth(inner);
                else if (c.Tag as string == "full-width") { c.Width = inner; c.MaximumSize = new Size(inner, 32767); }
            }
        }
    }
    private bool CompactGuide => ClientSize.Width < GuidePx(650) || ClientSize.Height < GuidePx(415);
    private int GuideGutter => GuidePx(CompactGuide ? 10 : 18);

    private void LayoutGuideChrome(bool guide)
    {
        var compact = guide && CompactGuide;
        sidebarColumn.Width = compact ? GuidePx(ClientSize.Width < GuidePx(460) ? 56 : 108) : Math.Clamp(ClientSize.Width - 870, 210, Math.Min(500, Math.Max(210, ClientSize.Height / 2)));
        if (headingMark != null) headingMark.Visible = false;
        changeMode.Visible=step==2&&!steamOnly&&!guide&&content.Width>=720;
        browserSettings.Text=content.Width<650?"后台设置":"浏览器后台设置";
        steamManagement.Text=steamOnly?"返回安装器":content.Width<650?"启动项":"启动项管理";
        if (installerHeader != null) installerHeader.Padding = guide ? new Padding(GuideGutter, compact ? 10 : 21, GuideGutter, compact ? 8 : 15) : new Padding(24, 9, 22, 14);
        if (installerFooter != null) installerFooter.Padding = compact ? new Padding(GuideGutter, 6, GuideGutter, 10) : new Padding(24, 11, 24, 14);
        previous.MinimumSize = next.MinimumSize = new Size(compact ? GuidePx(58) : 112, 42);
        if(toolButtons.Controls["updateHistoryButton"] is Control updates)updates.Visible=content.Width>=735&&!busy;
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
        foreach (var c in new Control[] { mode, game, user, runtime, steam, launch, details, configure, stopSteam, cleanHistory, related, preferTongpinChat, restoreConflicts, removeCertificate, renew, previousTranslator, conflicts, repairMissing, repairGameVpk, allowReadOnly, removeRuntime }) c.Parent?.Controls.Remove(c);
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
        toolButtons.Visible=!guide;
        statusLine.Visible=!guide && (busy || statusLine.Text.Length>0);
        navigation.CanReturn=!steamOnly && step is 1 or 2;
        navigation.Step = visibleStep;
        navigation.FirstSetup = showGuide;
        navigation.Busy = busy;
        navigation.Invalidate();
        changeMode.Visible = step==2 && !steamOnly && !guide && content.Width>=720;
        changeMode.Enabled = !busy && !writing;
        steamManagement.Visible = browserSettings.Visible = !guide;
        steamManagement.Text=steamOnly?"返回安装器":"启动项管理";
        previous.Enabled = !steamOnly && !busy && step > 0 && step < 3;
        previous.Visible = !steamOnly && step is 1 or 2;
        firstSetupSkip.Visible = guide;
        next.Enabled = !busy; next.Text = !ready ? "重新检测" : step switch { 0 => "下一步", 1 => "检查并预览", 2 => Mode == "uninstall" ? "确认卸载" : "开始执行", 3 => "执行中…", _ => "返回首页" };
        next.Kind=Mode=="uninstall"&&step==2?ButtonKind.Danger:ButtonKind.Primary;
        next.Invalidate();
        AcceptButton = guide || step==2 ? null : next;
        if(step==1&&!steamOnly) {
            title.Text=Mode=="uninstall"?"选择卸载内容":Mode=="repair"?"确认修复位置":"确认安装位置";
            subtitle.Text="核对检测到的路径和 Steam 账号，下一步会先检查改动。";
        }
        if(step==2){
            next.Text=Mode=="uninstall"?"确认卸载":Mode=="repair"?"开始修复":Flag(plan,"installed")?"确认更新":"确认安装";
            if(Flag(plan,"blocked")||Flag(plan,"gameRunning")){
                next.Text="返回处理问题";
                title.Text="需要先处理以下问题";
            }
        }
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
        // Pending work and completed diagnostics must stay above the normal install flow.
        var maintenanceFirst = Items(Field(snapshot,"pending")).Any() || VisibleHealthChecks().Any();
        if (maintenanceFirst) DrawMaintenance();
        var operation = new SectionPanel { BackColor = FirstSetupColors.Shell, Padding = new Padding(0, 0, 0, 6) };
        sections.Add(operation);
        column!.Controls.Add(operation);
        operation.Controls.Add(mode);
        modeHint=Label(operation,"");
        modeHint.Margin=new Padding(0,11,0,3);
        var cert=Field(snapshot,"certificate");
        var valid=ready && Flag(cert,"ready");
        var card=Section(valid?"本机证书已就绪":"本机 HTTPS 证书",
            ready?Str(cert,"message","暂时无法获取证书状态。"):busy?"正在校验安装包…":"正在等待本机检查。");
        var certificateHeader = card.Controls[0];
        certificateHeader.Padding = new Padding(GuidePx(24),0,0,0);
        certificateHeader.Paint += (_,e) => {
            var g=e.Graphics;
            var state=g.Save();
            g.SmoothingMode=System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            var unit=Math.Min(certificateHeader.Height/25f,GuidePx(18)/20f);
            g.TranslateTransform(1,(certificateHeader.Height-unit*22)/2);
            g.ScaleTransform(unit,unit);
            using var line=new Pen(FirstSetupColors.Primary,1.8f) {LineJoin=System.Drawing.Drawing2D.LineJoin.Round};
            g.DrawPolygon(line,new Point[]{new(10,1),new(19,4),new(18,14),new(14,19),new(10,21),new(6,19),new(2,14),new(1,4)});
            g.DrawEllipse(line,8,7,4,4);
            g.DrawLine(line,10,11,10,15);
            g.Restore(state);
        };
        if(!valid){
            Note(card,"请在 Windows 弹窗中核对证书名称后再信任。");
            var trustNote=(Label)card.Controls[^1];trustNote.Name="trustNote";
            trustNote.Text="游戏通过 HTTPS 连接本机翻译服务。请核对 Windows 弹窗中的证书名称。";
            var certificateName = Label(card,"DeadlockTranslate localhost");
            certificateName.Name = "certificateName";
            certificateName.BackColor = FirstSetupColors.Field;
            certificateName.ForeColor = FirstSetupColors.Ink;
            certificateName.Font = new Font("Consolas",10);
            certificateName.Padding = new Padding(10,6,10,6);
        }
        var check=AsyncButton("重新检测",async()=>await Work(Inspect),ButtonKind.Secondary);
        certificateAction=(ActionButton)AsyncButton("检查现有证书",()=>RunCertificateAction());
        ButtonRow(card,certificateAction,check);
        var info=Section("证书详情与续期");
        if(valid)Note(info,"DeadlockTranslate localhost  ·  有效期至 "+Str(cert,"expires"));
        var thumb=Str(cert,"thumbprint");
        if(thumb.Length>0)Note(info,"指纹  "+thumb);
        AddDecision(info,renew);
        Note(info,"只使用当前 Windows 用户的证书。目录权限不足时，可从「更多选项」以管理员身份重开。");
        Fold(info,"证书详情与续期",renew.Checked);
        if(Str(snapshot,"recordError").Length>0)Label(operation,Str(snapshot,"recordError"));
        RefreshModeControls();
    }

    void Fold(SectionPanel panel,string caption,bool expanded=false)
    {
        var children=panel.Controls.Cast<Control>().Skip(1).ToArray();
        var heading=panel.Controls[0];
        heading.Dispose();
        var toggle=new ActionButton(ButtonKind.Quiet){WizardStyle=true,Name="expand"+caption,AutoSize=false,Height=GuidePx(29),Margin=Padding.Empty,Padding=new Padding(4,4,10,4)};
        panel.Controls.Add(toggle);panel.Controls.SetChildIndex(toggle,0);
        void UpdateFold(){
            panel.SuspendLayout();
            toggle.Text=caption;
            toggle.Invalidate();
            toggle.Tag=expanded;
            toggle.AccessibleName=caption+(expanded?"，已展开":"，已收起");
            foreach(var child in children)child.Visible=expanded && (child!=renew || Mode!="uninstall");
            panel.Padding=new Padding(18,expanded?10:5,18,expanded?14:5);
            panel.ResumeLayout(true);
        }
        toggle.Click+=(_,_)=>{expanded=!expanded;UpdateFold();};
        UpdateFold();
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
        Row(paths, "Steam 目录", steam, Button("浏览…", () => Browse(steam)), AsyncButton("读取账号", async () => await Work(Inspect)));
        var summary=Label(paths,"");
        summary.Font=new Font(Font.FontFamily,9.25f);
        summary.UseMnemonic=false;
        var editor=paths.Controls.Cast<Control>().Skip(1).Where(c=>c!=summary).ToArray();
        bool editPaths=new[]{game.Text,runtime.Text,steam.Text}.Any(string.IsNullOrWhiteSpace)||
            errorMessage.Length>0||runtimeChoice.ValueKind==JsonValueKind.Object||user.Count==0;
        var edit=Button("修改路径",()=>{},ButtonKind.Secondary);
        edit.Name="editPaths";
        var heading = paths.Controls[0];
        heading.Margin=Padding.Empty;
        heading.Anchor=AnchorStyles.Left;
        edit.Margin=Padding.Empty;
        edit.Padding=new Padding(9,4,9,4);
        edit.MinimumSize=new Size(88,34);
        var top = new TableLayoutPanel { Margin=Padding.Empty, RowCount=1, ColumnCount=2,
            Height=edit.GetPreferredSize(Size.Empty).Height, Tag="full-width" };
        top.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
        top.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        top.Controls.Add(heading,0,0);
        top.Controls.Add(edit,1,0);
        paths.Controls.Add(top);
        paths.Controls.SetChildIndex(top,0);
        void ShowEditor(){
            paths.SuspendLayout();
            summary.Text="游戏    "+game.Text+"\n程序    "+runtime.Text+"\nSteam  "+steam.Text;
            summary.Visible=!editPaths;
            foreach(var c in editor)c.Visible=editPaths;
            edit.Text=editPaths?"收起路径设置":"修改路径";
            paths.ResumeLayout(true);
        }
        edit.Click+=(_,_)=>{editPaths=!editPaths;ShowEditor();if(editPaths)game.Focus();};
        ShowEditor();
        var launchCard = Section("Steam 启动项");
        if (Mode != "uninstall") DrawSteamAccounts(launchCard);
        configure.SetLabels(Mode == "uninstall"
            ? "清除此 Steam 目录所有账号的同频启动前缀"
            : "所选账号的 Deadlock 启动项", "手动", "自动");
        AddDecision(launchCard, configure); AddDecision(launchCard, stopSteam);
        RefreshAccountDecision();
        if (Mode != "uninstall") {
            Note(launchCard,"启动项会保留原有参数并补上 -condebug，供游戏在本地记录日志。需要管理员权限时请由当前 Windows 用户确认 UAC。");
        }
        if (Mode == "uninstall")
        {
            var cleanup = Section("卸载选项");
            AddDecision(cleanup, restoreConflicts); AddDecision(cleanup, removeCertificate); AddDecision(cleanup, removeRuntime);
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
        Fold(recovery,"恢复安装记录",errorMessage.Length>0||Str(snapshot,"recordError").Length>0);
    }
    void DrawReview()
    {
        var reinstall = Field(plan, "reinstall");
        var invalidRecord = Str(reinstall, "recordState") == "invalid";
        var showRecovery = reinstall.ValueKind == JsonValueKind.Object && (Str(reinstall, "kind") != "fresh" || invalidRecord);
        var summary = Section(Mode switch
        {
            "uninstall" => "卸载同频",
            "repair" => "修复安装",
            _ when previousTranslator.Count > 0 || showRecovery => "重新安装同频",
            _ when Flag(plan, "installed") => "覆盖更新",
            _ => "首次安装"
        });
        if (reviewUpdated) Note(summary, "安装文件或启动项有变化，已自动重新检查。请核对最新预览后继续。");
        var targetEdition = BuildInfo.IsLite ? "精简版" : "完整版";
        var installedEdition = Str(plan, "installedEdition") == "lite" ? "精简版" : "完整版";
        Label(summary, Mode == "install" && Flag(plan, "installed")
            ? installedEdition + " " + Str(plan, "version") + "  →  " + targetEdition + " " + InstallerVersion.Current
            : "本安装包为同频" + targetEdition + " " + InstallerVersion.Current);
        if (Mode != "uninstall" && Flag(plan, "installed") && installedEdition != targetEdition)
            Note(summary, "直接安装当前版本即可切换。安装器会自动带入个人词库、收发语言、发送快捷键、收发开关、双语选项和大模型配置与密钥。");
        if (Mode == "uninstall")
            Note(summary, "确认后会移除游戏目录中核实属于同频的翻译包，游戏内的聊天翻译、语音字幕和出装翻译随之卸载。");
        Label(summary, "游戏：" + game.Text + "\n程序：" + runtime.Text + "\n启动项：" + (ConfigureSelectedSteam ? "自动配置" : "手动配置") + (Mode != "uninstall" ? "\n已选账号：" + user.Selected.Count() : ""));
        if (previousTranslator.Count > 0)
        {
            var reason = Str(reinstall, "recordState") switch
            {
                "missing" => "找不到安装记录",
                "invalid" => "安装记录已损坏",
                _ => "游戏文件与原安装记录不一致"
            };
            var legacy = Section("发现疑似旧同频包", reason+"。这个包的资源清单与独立版同频一致，请核对文件名。");
            previousTranslator.Margin = new Padding(0, 5, 0, 7);
            previousTranslator.BackColor = card;
            previousTranslator.ForeColor = ink;
            legacy.Controls.Add(previousTranslator);
            Note(legacy, "确认执行后才会备份旧包、校验备份并安装新包。卸载时不会恢复旧包。如果由其他 Mod 管理器维护，请取消勾选，在管理器中处理后重新检查。");
        }
        if (OfferCleanup)
        {
            AddDecision(summary, cleanHistory);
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
        if (showRecovery)
        {
            var recovery = Section(invalidRecord ? "备份并重建损坏的安装记录" : "重建缺失的安装记录", Str(reinstall, "message"));
            var original = Str(reinstall, "originalRuntime");
            var destination = Str(reinstall, "runtime");
            if (original.Length > 0 && !string.Equals(original, destination, StringComparison.OrdinalIgnoreCase))
                Label(recovery, "原程序目录：" + original + "\n本次安装目录：" + destination);
            Note(recovery, "无需先卸载或手动复制旧包。个人设置、密钥和有效证书会保留。卸载时只还原能确认由本次安装修改的游戏配置。");
        }
        if(Flag(plan,"needsGameRepair") && !(previousTranslator.Count>0 && Flag(Field(plan,"gameVpk"),"replacingOldTranslator"))){
            var gameVpk=Field(plan,"gameVpk");var repair=Section("自动恢复游戏 VPK",Str(gameVpk,"message"));
            Label(repair,"原记录："+Str(gameVpk,"recordedTarget")+"\n恢复目标："+Str(gameVpk,"target"));
            foreach(var item in Items(Field(gameVpk,"matches")))Note(repair,item.GetString()??"");
            if(Mode=="install"||Flag(plan,"fullRepair"))AddDecision(repair,repairGameVpk);else Note(repair,"没有可确认的安装记录时，请先恢复安装记录或选择首次安装。");
        }
        var externalChat = Field(plan, "externalChat");
        if ((Mode == "install" || Flag(plan, "fullRepair")) && Flag(externalChat, "enabled"))
        {
            var status = Str(externalChat, "status");
            var chat = Section("异锁帮聊天翻译兼容", status == "ysb-first"
                ? "检测到异锁帮聊天翻译资源。当前异锁帮优先，确认后可将同频聊天资源排在前面。"
                : "检测到异锁帮聊天翻译资源。两边共用聊天布局，安装器只调整加载顺序，不删除异锁帮文件。");
            AddDecision(chat, preferTongpinChat);
            Note(chat, "安装器按所选优先级调整 gameinfo.gi 的搜索顺序。卸载同频时会在文件未被其他程序改动的情况下恢复原顺序。");
        }
        if ((Mode == "install" || Flag(plan,"fullRepair")) && Flag(plan, "needsRepair"))
        {
            var repair = Section("自动成套修复程序"); AddDecision(repair, repairMissing);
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
        if(Flag(plan,"needsReadOnlyConsent"))AddDecision(readiness,allowReadOnly);
        var tools=Section("检查工具");
        ButtonRow(tools, AsyncButton("重新检查",()=>PlanInstallation()),Button("管理员重开",Elevate),Button("导出诊断日志（三合一）…",ExportLog));
        ButtonRow(tools,Button("打开游戏 Mod 目录",()=>OpenFolder(Path.Combine(game.Text,"game","citadel","addons"))),Button("打开程序目录",()=>OpenFolder(runtime.Text)));
        Fold(tools,"重新检查、诊断与目录",Flag(plan,"blocked"));
        var hasUnreadable = conflicts.Values.Cast<Conflict>().Any(c => c.Kind == "unreadable");
        var resourceHint = conflicts.Count == 0
            ? previousTranslator.Count > 0 ? "除上方列出的旧包外，未发现其他资源冲突。" : "未发现需要处理的资源冲突。已识别的 QOL 包会自动忽略。"
            : hasUnreadable
                ? "无法读取的包会保留。请先检查文件是否损坏或正被占用，处理后重新检查。"
                : "QOL 包按兼容规则自动忽略。点选资源包表示同意停用整包，请先核对其功能。";
        var resources = Section("游戏资源检查", resourceHint);
        if (conflicts.Count > 0)
        {
            conflicts.Tag = "full-width"; conflicts.Margin = new Padding(0, 5, 0, 7); conflicts.BackColor = card; conflicts.ForeColor = ink;
            resources.Controls.Add(conflicts);
            if (conflicts.Values.Cast<Conflict>().Any(c => c.Kind == "related")) AddDecision(resources, related);
        }
        if (Mode != "uninstall")
        {
            var prefix = Section("Steam 启动项"); Row(prefix, "", launch, Button("复制", CopyLaunch));
            Note(prefix, "手动配置时粘贴到 Steam → Deadlock 属性 → 启动选项。保留原有游戏参数，-condebug 用于生成本地游戏日志，只需一份。");
            Fold(prefix,"查看 Steam 启动命令",!ConfigureSelectedSteam);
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
        details.Visible=true; details.Tag = "full-width"; details.Height = step == 3 ? 320 : 230; details.Margin = new Padding(0, 6, 0, 4);
        details.BackColor = card; details.ForeColor = ink; details.Font = new Font("Microsoft YaHei UI", 9);
        details.BorderStyle=BorderStyle.None;
        if(step==4){
            var logCard=Section("操作日志");
            logCard.Controls.Add(details);
            Fold(logCard,"操作日志",completionNotes||errorMessage.Length>0);
        }else result.Controls.Add(details);
        if (step == 4)
        {
            if (previousTranslatorBackup.Length>0)
            {
                Note(result,"已备份并替换旧同频包。备份保存在 "+previousTranslatorBackup);
                ButtonRow(result,Button("打开旧包备份",()=>OpenFolder(previousTranslatorBackup)));
            }
            if (historyResult.Length>0) Note(result,historyResult);
            if (Items(Field(snapshot,"pending")).Any()) DrawMaintenance();
            else if(VisibleHealthChecks().Any())DrawHealthReport(Section("安装后体检"));
            if (Mode != "uninstall")
            {
                var manual = Section("手动启动项备用"); Row(manual, "", launch, Button("复制", CopyLaunch)); Fold(manual,"手动启动项备用",completionNotes||!ConfigureSelectedSteam);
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
        if(!preview)return;
        var rects=new Dictionary<string,int[]>();
        var choices = new Dictionary<string,object>();
        void Record(string name,Rectangle r){
            if(r.Width>0&&r.Height>0)rects[name]=[r.X,r.Y,r.Width,r.Height];
        }
        void Visit(Control parent){
            foreach(Control c in parent.Controls){
                if(!c.Visible||!c.Enabled)continue;
                if(c is System.Windows.Forms.Button or RadioButton or SelectionButton){
                    var bounds=RectangleToClient(c.RectangleToScreen(c.ClientRectangle));
                    for(var ancestor=c.Parent; ancestor!=null && ancestor!=this; ancestor=ancestor.Parent)
                        bounds=Rectangle.Intersect(bounds,RectangleToClient(ancestor.RectangleToScreen(ancestor.ClientRectangle)));
                    if(c is FirstSetupRadio radio && c.Parent is DecisionRow row)
                        choices[c.Name]=new {group=row.Name,label=c.Text,active=radio.Checked,caution=radio.Caution};
                    if(c is SelectionButton account && account.Value is Account)
                        choices[c.Name]=new {group="accounts",label=c.Text,active=account.Checked,caution=false};
                    Record(c==next?"next":c==previous?"previous":c.Name.Length>0?c.Name:c.Text,bounds);
                }
                Visit(c);
            }
        }
        Visit(this);
        if(navigation.CanReturn)for(int j=0;j<2;j++){
            var rect=navigation.BackTarget(j);
            rect.Offset(navigation.Location+new Size(navigation.Parent!.Location));
            Record("back"+j,rect);
        }
        File.WriteAllText(Path.ChangeExtension(path,"map.json"),JsonSerializer.Serialize(new {width=Width,height=Height,rects,choices}));
    }
    public void SavePreview(string path)
    {
        ready = true; suppressDialogs = true;
        snapshot = JsonSerializer.SerializeToElement(new { installed = true, installedVersion = "0.6.8", certificate = new { ready = true, message = "已有有效且受信任的证书，无需重复安装。", expires = "2027-10-11", thumbprint = new string('A', 40) } });
        plan = JsonSerializer.SerializeToElement(new { installed = true, version = "0.6.8", conflicts = Array.Empty<object>() });
        runtime.Text = @"D:\Apps\DeadlockTranslate"; game.Text = @"D:\SteamLibrary\steamapps\common\Deadlock"; steam.Text = @"D:\Steam";
        launch.Text = "\"" + runtime.Text + "\\DeadlockTranslate.exe\" --steam-game %command% -condebug";
        user.AddChoice(new Account("123456789", true, "Steam 玩家"), true);
        user.AddChoice(new Account("123456790", false, "第二个账号"), true);
        ShowOffscreen();
        string Variant(string name) => Path.Combine(Path.GetDirectoryName(path)!, Path.GetFileNameWithoutExtension(path) + "-" + name + ".png");
        if(FormBorderStyle!=FormBorderStyle.None || titleBar.Controls["minimizeWindow"]!.Right>zoomWindow.Left ||
            zoomWindow.Right>titleBar.Controls["closeWindow"]!.Left)throw new InvalidOperationException("Invalid window controls.");
        var initialSnapshot = snapshot;
        snapshot = JsonSerializer.SerializeToElement(new { installed = false, certificate = new { ready = false, message = "尚未生成本机证书。" } });
        step = 0; Draw(); CaptureImage(Variant("fresh"));
        if(AcceptButton!=null||next.Text!="信任证书并继续"||renew.Visible)throw new InvalidOperationException("Unexpected trust action.");
        var expand=(ActionButton)content.Controls.Find("expand证书详情与续期",true).Single();
        expand.PerformClick();
        if(!renew.Visible)throw new InvalidOperationException("Renewal disclosure unavailable.");
        CaptureImage(Variant("trust-details"));
        snapshot = JsonSerializer.SerializeToElement(new { pending = new[] { new { version = "0.6.8", game = game.Text, phase = "steam" } } });
        Draw(); CaptureImage(Variant("pending"));
        if(next.Enabled)throw new InvalidOperationException("Pending recovery must block navigation.");
        snapshot = initialSnapshot;
        health = JsonSerializer.SerializeToElement(new { checks = new[] {
            new { status = "ok", message = "证书有效", action = "" },
            new { status = "attention", message = "Steam 启动项未配置", action = "steam-retry" }
        } });
        Draw(); CaptureImage(Variant("health"));
        health = default;
        step = 0; Draw(); CaptureImage(path);
        File.WriteAllText(Path.ChangeExtension(path,"layout.json"),JsonSerializer.Serialize(new{dpi=DeviceDpi,size=Size,mode=mode.Controls[0].Bounds,row=mode.Bounds,section=mode.Parent!.Bounds,visible=mode.Visible,sidebar=navigation.Bounds,updateHistoryAvailable=toolButtons.Controls.Cast<Control>().Any(c=>c.Name=="updateHistoryButton"&&c.Visible)}));
        IEnumerable<Control> Descendants(Control parent) => parent.Controls.Cast<Control>().SelectMany(c => new[] { c }.Concat(Descendants(c)));
        if(!next.Enabled||next.Text!="确认安装位置")throw new InvalidOperationException("Valid certificate should not require setup.");
        var hoverButton = Descendants(content).OfType<ActionButton>().First(b => b.Text == "重新检测");
        typeof(ActionButton).GetMethod("OnMouseEnter", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.Invoke(hoverButton, [EventArgs.Empty]);
        CaptureImage(Variant("hover"));
        typeof(ActionButton).GetMethod("OnMouseLeave", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.Invoke(hoverButton, [EventArgs.Empty]);
        var focusMessage = Message.Create(Handle, 0x127, new IntPtr(0x10002), IntPtr.Zero);
        base.WndProc(ref focusMessage); hoverButton.Focus(); CaptureImage(Variant("focus"));
        busy = true; Draw(); CaptureImage(Variant("busy")); busy = false;
        errorMessage = "检测未完成，请确认程序目录可访问后重新检测。"; Draw(); CaptureImage(Variant("error")); errorMessage = "";
        Draw();
        var pageBeforeMode=column;
        var modeParent=mode.Parent;
        var modeHandle=mode.Handle;
        var certBeforeMode=certificateAction;
        bool KeepsModeControls()=>ReferenceEquals(pageBeforeMode,column)&&ReferenceEquals(modeParent,mode.Parent)&&
            mode.IsHandleCreated&&mode.Handle==modeHandle&&ReferenceEquals(certBeforeMode,certificateAction);
        ((RadioButton)mode.Controls["repairButton"]!).PerformClick();
        if(!KeepsModeControls()||!renew.Enabled||modeHint?.Text.Contains("成套修复")!=true)throw new InvalidOperationException("Repair mode rebuilt or failed to update the existing controls.");
        CaptureImage(Variant("repair-mode"));
        ((RadioButton)mode.Controls["uninstallButton"]!).PerformClick();
        if(step!=0||next.Text!="选择卸载内容")throw new InvalidOperationException("Changing the selection must never start uninstall.");
        CaptureImage(Variant("mode-uninstall"));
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
        mode.SelectedIndex=2; step=1; Draw(); CaptureImage(Variant("uninstall-options"));
        step=2;Draw();CaptureImage(Variant("uninstall-review"));
        mode.SelectedIndex=1;step=1;Draw();CaptureImage(Variant("repair-locations"));
        step=2;Draw();CaptureImage(Variant("repair-review"));
        mode.SelectedIndex=0;
        step = 1; Draw(); CaptureImage(Variant("locations"));
        if (!ConfigureSelectedSteam || user.Count != 2) throw new InvalidOperationException("Missing default accounts.");
        configure.Off.PerformClick();
        if(ConfigureSelectedSteam || !configure.Off.Checked || configure.On.Checked) throw new InvalidOperationException("Manual choice ignored.");
        configure.On.PerformClick();
        SetSteamSelection([]);
        if(ConfigureSelectedSteam || configure.Visible) throw new InvalidOperationException("Cannot configure without an account.");
        SetSteamSelection(["123456789","123456790"]);
        if(!ConfigureSelectedSteam || !configure.Visible) throw new InvalidOperationException("Selection not restored.");
        var pathToggle=(ActionButton)content.Controls.Find("editPaths",true).Single();
        var expectedPath=game.Text;
        if(game.Visible)throw new InvalidOperationException("Detected paths must initially show the summary.");
        pathToggle.PerformClick();
        if(!game.Visible||!runtime.Visible||!steam.Visible)throw new InvalidOperationException("Path editor unavailable.");
        CaptureImage(Variant("edit-paths"));
        pathToggle.PerformClick();
        if(game.Visible||game.Text!=expectedPath)throw new InvalidOperationException("Path summary lost the draft.");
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
        if(AcceptButton!=null)throw new InvalidOperationException("Writing changes must not be the implicit Enter action.");
        var beforeReturn=plan;
        busy=true;ReturnToStep(0);busy=false;
        if(step!=2)throw new InvalidOperationException("A busy operation allowed navigation.");
        ReturnToStep(1);
        if(step!=1||runtime.Text!=previousRuntime||plan.ValueKind!=JsonValueKind.Undefined)throw new InvalidOperationException("Back failed to invalidate the preview or preserve the draft.");
        step=2;plan=beforeReturn;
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
        step=2;Draw();CaptureImage(Variant("fresh-review"));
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
