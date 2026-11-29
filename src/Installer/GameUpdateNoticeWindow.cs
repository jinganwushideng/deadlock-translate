namespace DeadlockTranslate.Setup;

internal sealed class GameUpdateNoticeWindow : Form
{
    internal const string Heading = "游戏更新后闪退？";
    internal const string Instruction = "先检查 Mod 更新";
    internal const string Context = "Deadlock 更新后，旧版同频可能与新版游戏冲突。";
    internal const string NextStep = "发现新版后，退出游戏，再运行新版安装器覆盖更新。";
    internal static string Content => string.Join("\n", Heading, Instruction, Context, NextStep);

    public GameUpdateNoticeWindow(Action<IWin32Window> checkUpdates, Action<IWin32Window> showReleaseNotes)
    {
        Text = "同频 · 游戏更新提醒";
        Font = new Font("Microsoft YaHei UI", 10);
        BackColor = InstallerColors.Paper;
        ForeColor = InstallerColors.Ink;
        AutoScaleDimensions = new SizeF(96, 96);
        AutoScaleMode = AutoScaleMode.Dpi;
        ClientSize = new Size(700, 350);
        StartPosition = FormStartPosition.CenterParent;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = MinimizeBox = ShowInTaskbar = false;

        var main = new TableLayoutPanel
        {
            Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2,
            Padding = new Padding(32, 24, 32, 24)
        };
        main.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        main.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        main.RowStyles.Add(new RowStyle(SizeType.Absolute, 68));
        var scroll = new Panel { Dock = DockStyle.Fill, AutoScroll = true, Margin = Padding.Empty };
        var textColumn = new FlowLayoutPanel
        {
            Dock = DockStyle.Top, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
            FlowDirection = FlowDirection.TopDown, WrapContents = false, Margin = Padding.Empty
        };
        scroll.Controls.Add(textColumn);
        main.Controls.Add(scroll, 0, 0);

        Label heading = NoticeLabel("crashHeading", Heading, 20, InstallerColors.Ink, FontStyle.Bold);
        Label instruction = NoticeLabel("updateInstruction", Instruction, 26, InstallerColors.Gold, FontStyle.Bold);
        instruction.Margin = new Padding(0, 2, 0, 16);
        textColumn.Controls.Add(heading);
        textColumn.Controls.Add(instruction);

        var explanation = new FlowLayoutPanel
        {
            AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
            FlowDirection = FlowDirection.TopDown, WrapContents = false,
            Padding = new Padding(20, 0, 0, 0), Margin = Padding.Empty
        };
        explanation.Paint += (_, e) =>
        {
            using var accent = new SolidBrush(InstallerColors.Gold);
            e.Graphics.FillRectangle(accent, 0, 4, Math.Max(3, explanation.Padding.Left / 4), Math.Max(1, explanation.Height - 8));
        };
        Label context = NoticeLabel("updateContext", Context, 12, InstallerColors.Ink);
        context.Margin = new Padding(0, 0, 0, 6);
        Label nextStep = NoticeLabel("updateNextStep", NextStep, 12, InstallerColors.Muted);
        explanation.Controls.AddRange([context, nextStep]);
        textColumn.Controls.Add(explanation);

        var footer = new TableLayoutPanel
        {
            Dock = DockStyle.Fill, ColumnCount = 2,
            Padding = new Padding(0, 14, 0, 0), Margin = new Padding(0, 8, 0, 0)
        };
        footer.Paint += (_, e) =>
        {
            using var guide = new Pen(Color.FromArgb(68, 68, 60));
            e.Graphics.DrawLine(guide, 0, 0, footer.Width, 0);
        };
        footer.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        footer.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        var options = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, Margin = Padding.Empty };
        var check = new ActionButton(ButtonKind.Quiet) { Name = "checkModUpdate", Text = "查看 Mod 更新", Font = Font };
        check.Click += (_, _) => checkUpdates(this);
        var releaseNotes = new ActionButton(ButtonKind.Quiet) { Name = "showCurrentNotes", Text = "本次更新", Font = Font };
        releaseNotes.Click += (_, _) => showReleaseNotes(this);
        options.Controls.AddRange([check, releaseNotes]);
        footer.Controls.Add(options, 0, 0);
        var close = new ActionButton(ButtonKind.Primary)
        {
            Name = "closeUpdateNotice", Text = "知道了", Font = Font, MinimumSize = new Size(108, 40),
            Anchor = AnchorStyles.Top | AnchorStyles.Right, Margin = Padding.Empty, DialogResult = DialogResult.OK
        };
        close.Click += (_, _) => Close();
        footer.Controls.Add(close, 1, 0);
        main.Controls.Add(footer, 0, 1);
        Controls.Add(main);
        AcceptButton = CancelButton = close;
        ActiveControl = close;

        void WrapText()
        {
            int inner = ClientSize.Width - main.Padding.Horizontal;
            heading.MaximumSize = instruction.MaximumSize = new Size(Math.Max(1, inner), 0);
            context.MaximumSize = nextStep.MaximumSize = new Size(Math.Max(1, inner - explanation.Padding.Left), 0);
        }
        Resize += (_, _) => WrapText();
        WrapText();
    }

    Label NoticeLabel(string name, string text, float size, Color color, FontStyle style = FontStyle.Regular) =>
        new() { Name = name, Text = text, AutoSize = true, UseMnemonic = false, Font = new Font(Font.FontFamily, size, style), ForeColor = color, Margin = Padding.Empty };

    protected override void OnShown(EventArgs e)
    {
        var area = Screen.FromControl(this).WorkingArea;
        Width = Math.Min(Width, area.Width);
        Height = Math.Min(Height, area.Height);
        base.OnShown(e);
    }

    internal static void SavePreviews(string folder)
    {
        Directory.CreateDirectory(folder);
        using var notice = new GameUpdateNoticeWindow(_ => { }, _ => { })
        {
            StartPosition = FormStartPosition.Manual, Location = new Point(-32000, -32000)
        };
        notice.Show();
        void Capture(string name)
        {
            notice.PerformLayout();
            Application.DoEvents();
            using var bitmap = new Bitmap(notice.Width, notice.Height);
            notice.DrawToBitmap(bitmap, new Rectangle(Point.Empty, notice.Size));
            bitmap.Save(Path.Combine(folder, name + ".png"));
        }
        Capture("current");
        notice.ClientSize = new Size(540, 386);
        Capture("small");
    }
}
