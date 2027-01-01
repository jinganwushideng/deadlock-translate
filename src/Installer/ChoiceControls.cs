using System.Drawing.Drawing2D;

namespace DeadlockTranslate.Setup;

// Two native buttons in their own tab group. Selecting the current value is idempotent.
internal sealed class DecisionRow : Panel
{
    private readonly Label caption;
    internal readonly FirstSetupRadio Off, On;
    internal event EventHandler? CheckedChanged;
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    internal bool Checked
    {
        get => On.Checked;
        set => (value ? On : Off).Checked = true;
    }

    internal DecisionRow(string id, string title, string no, string yes, bool initial = false, bool caution = false)
    {
        Name = id;
        Tag = "full-width";
        Margin = new Padding(0, 3, 0, 3);
        TabStop = false;
        AccessibleRole = AccessibleRole.Grouping;
        DoubleBuffered = true;
        caption = new Label { AutoSize = false, UseMnemonic = false, TextAlign = ContentAlignment.MiddleLeft,
            ForeColor = FirstSetupColors.Ink, BackColor = Color.Transparent, Margin = Padding.Empty };
        Off = new FirstSetupRadio(36) { Name = id + "Off", TabIndex = 0 };
        On = new FirstSetupRadio(36) { Name = id + "On", TabIndex = 1, Caution = caution };
        Controls.AddRange([caption, Off, On]);
        SetLabels(title, no, yes);
        Checked = initial;
        On.CheckedChanged += (_, _) => CheckedChanged?.Invoke(this,EventArgs.Empty);
    }

    internal void SetLabels(string title, string no, string yes)
    {
        AccessibleName = caption.Text = title;
        Off.Text = no;
        On.Text = yes;
        Off.AccessibleName = title + "，" + no;
        On.AccessibleName = title + "，" + yes;
    }

    internal void FitWidth(int available)
    {
        var w = Math.Max(1, available);
        int P(int n) => LogicalToDeviceUnits(n);
        int h = Math.Max(P(29), Font.Height + P(7));
        var gap = P(4);
        var cell = Math.Max(P(68), Math.Max(TextRenderer.MeasureText(Off.Text,Font).Width,
            TextRenderer.MeasureText(On.Text,Font).Width) + P(14));
        var buttons = 2 * cell + gap;
        var labelWidth = w - buttons - P(10);
        var stacked = labelWidth < Math.Min(P(150), TextRenderer.MeasureText(caption.Text,Font).Width);
        if (stacked) { labelWidth = w; cell = Math.Max(1,(w-gap)/2); }
        int labelHeight = caption.GetPreferredSize(new Size(Math.Max(1,labelWidth),0)).Height;
        int total = stacked ? labelHeight + gap + h : Math.Max(h, labelHeight);
        int left = stacked ? 0 : w - buttons;
        int y = stacked ? total - h : (total - h)/2;
        Size = new Size(w,total);
        caption.SetBounds(0,0,labelWidth,stacked ? labelHeight : total);
        Off.SetBounds(left,y,cell,h);
        On.SetBounds(left+cell+gap,y,cell,h);
    }
}

// Independent pressed buttons for multi-selection. No hidden second copy of the selection.
internal sealed class SelectionList : Panel
{
    private readonly List<SelectionButton> choices = [];
    internal event EventHandler? SelectionChanged;
    internal IEnumerable<int> SelectedIndices => choices.Select((button,index)=>(button,index))
        .Where(row => !row.button.Locked && row.button.Checked).Select(row => row.index);
    private readonly ToolTip tips = new() { AutoPopDelay=15000 };
    protected override void Dispose(bool disposing)
    {
        if (disposing) tips.Dispose();
        base.Dispose(disposing);
    }

    internal IEnumerable<object> Values => choices.Select(b => b.Value);
    internal IEnumerable<object> Selected => choices.Where(b => b.Checked && !b.Locked).Select(b => b.Value);
    internal int Count => choices.Count;
    internal bool AnySelected => choices.Any(b => b.Checked && !b.Locked);
    internal SelectionList(string id)
    {
        Name = id;
        Tag = "full-width";
        AutoScroll = true;
        Margin = Padding.Empty;
        DoubleBuffered = true;
        TabStop = false;
        AccessibleRole = AccessibleRole.Grouping;
    }

    internal void ClearChoices()
    {
        tips.RemoveAll();
        foreach (var b in choices) b.Dispose();
        choices.Clear();
        AutoScrollPosition = Point.Empty;
    }

    internal void AddChoice(object item, bool selected = false, bool locked = false)
    {
        var b = new SelectionButton(item, locked) { Name = Name + choices.Count, Checked = selected && !locked };
        b.CheckedChanged += (_,_)=>SelectionChanged?.Invoke(this,EventArgs.Empty);
        tips.SetToolTip(b,b.Text);
        choices.Add(b);
        Controls.Add(b);
    }

    internal void SelectWhere(Func<object,bool> selected)
    {
        foreach(var b in choices) b.Checked = !b.Locked && selected(b.Value);
    }

    internal void FitWidth(int available)
    {
        int w = Math.Max(1,available);
        int gap = LogicalToDeviceUnits(7);
        bool accounts = Name == "steamAccount";
        int cols = accounts && w >= LogicalToDeviceUnits(410) && Count > 1 ? 2 : 1;
        int rows = (Count + cols - 1) / cols;
        int visible = Math.Min(rows, accounts ? 3 : 2);
        int height = Math.Max(LogicalToDeviceUnits(46), 2 * Font.Height + LogicalToDeviceUnits(10));
        int scroll = rows > visible ? SystemInformation.VerticalScrollBarWidth : 0;
        int cell = Math.Max(1,(w - (cols-1)*gap - scroll)/cols);
        SuspendLayout();
        try
        {
            Size = new Size(w,Math.Max(0,visible*(height+gap)-gap));
            var origin = AutoScrollPosition;
            for(int i=0;i<Count;i++)
                choices[i].SetBounds(origin.X + (i%cols)*(cell+gap),origin.Y + (i/cols)*(height+gap),cell,height);
        }
        finally { ResumeLayout(true); }
    }
}

internal sealed class SelectionButton : CheckBox
{
    internal object Value { get; }
    internal bool Locked { get; }
    private bool hover;
    internal SelectionButton(object value, bool locked)
    {
        Value = value;
        Text = value.ToString() ?? "";
        AccessibleName = Text;
        Locked = locked;
        AutoCheck = !locked;
        Enabled = !locked;
        TabStop = !locked;
        Appearance = Appearance.Button;
        Cursor = locked ? Cursors.Default : Cursors.Hand;
        AutoSize = false;
        UseMnemonic = false;
        Margin = Padding.Empty;
        SetStyle(ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw,true);
    }

    protected override void OnMouseEnter(EventArgs e) { hover=true; Invalidate(); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { hover=false; Invalidate(); base.OnMouseLeave(e); }
    protected override void OnPaint(PaintEventArgs e)
    {
        if (Width < 10 || Height < 10) return;
        var g = e.Graphics;
        g.Clear(Parent?.BackColor ?? FirstSetupColors.Card);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        var account = Parent?.Name == "steamAccount";
        var danger = Parent?.Name == "conflict";
        var color = danger ? FirstSetupColors.Error : FirstSetupColors.Primary;
        bool selected = Checked && !Locked;
        using var fill = new SolidBrush(selected ? FirstSetupColors.Slate : hover && Enabled ? FirstSetupColors.Inset : FirstSetupColors.Field);
        using var pen = new Pen(selected || hover && Enabled ? color : FirstSetupColors.Border);
        var bounds = new Rectangle(1,1,Width-3,Height-3);
        using var path = InstallerColors.Rounded(bounds,LogicalToDeviceUnits(7));
        g.FillPath(fill,path);
        g.DrawPath(pen,path);
        var status = Locked ? "仅提示" : Parent?.Name == "previousTranslator" ? selected ? "将替换" : "保留" :
            danger ? selected ? "将停用" : "保留" : selected ? "已选" : "选择";
        var sw = TextRenderer.MeasureText(status,Font).Width + LogicalToDeviceUnits(12);
        var left = LogicalToDeviceUnits(11);
        var textWidth = Math.Max(1,Width-left-sw);
        var flags = TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis | TextFormatFlags.VerticalCenter;
        var split = Text.LastIndexOf(" · ", StringComparison.Ordinal);
        if (account && split>=0)
        {
            using var small = new Font(Font.FontFamily,Math.Max(8f,Font.Size-1));
            TextRenderer.DrawText(g,Text[..split],Font,new Rectangle(left,2,textWidth,Height/2),FirstSetupColors.Ink,flags|TextFormatFlags.SingleLine);
            TextRenderer.DrawText(g,Text[(split+3)..],small,new Rectangle(left,Height/2-1,textWidth,Height/2),FirstSetupColors.Soft,flags|TextFormatFlags.SingleLine);
        }
        else TextRenderer.DrawText(g,Text,Font,new Rectangle(left,1,textWidth,Height-2),FirstSetupColors.Ink,flags|TextFormatFlags.WordBreak);
        TextRenderer.DrawText(g,status,Font,new Rectangle(Width-sw,0,sw,Height),selected ? color : FirstSetupColors.Soft,
            flags|TextFormatFlags.HorizontalCenter|TextFormatFlags.SingleLine);
        if (Focused && ShowFocusCues) ControlPaint.DrawFocusRectangle(g,Rectangle.Inflate(bounds,-4,-4),FirstSetupColors.Ink,fill.Color);
    }
}
