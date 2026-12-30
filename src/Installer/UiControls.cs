using System.Drawing.Drawing2D;

namespace DeadlockTranslate.Setup;

internal static class InstallerColors
{
    public static readonly Color Paper = Color.FromArgb(20, 20, 20);
    public static readonly Color Card = Color.FromArgb(88, 88, 88);
    public static readonly Color Ink = Color.FromArgb(241, 237, 226);
    public static readonly Color Muted = Color.FromArgb(209, 203, 185);
    public static readonly Color Border = Color.FromArgb(122, 118, 104);
    public static readonly Color Gold = FirstSetupColors.Primary;
    public static readonly Color Sidebar = Color.FromArgb(20, 20, 20);
    public static readonly Color Cream = Color.FromArgb(237, 230, 213);
    public static readonly Color DisabledText = Color.FromArgb(171, 173, 160);
    public static readonly Color DisabledFill = Color.FromArgb(53, 57, 51);

    public static GraphicsPath Rounded(RectangleF bounds, float radius)
    {
        var path = new GraphicsPath();
        var d = Math.Min(radius * 2, Math.Min(bounds.Width, bounds.Height));
        path.AddArc(bounds.X, bounds.Y, d, d, 180, 90);
        path.AddArc(bounds.Right - d, bounds.Y, d, d, 270, 90);
        path.AddArc(bounds.Right - d, bounds.Bottom - d, d, d, 0, 90);
        path.AddArc(bounds.X, bounds.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }
}

internal enum ButtonKind { Secondary, Primary, Quiet, Danger }

// Native Button semantics preserve keyboard activation, focus and accessibility.
// Painting the disabled state ourselves avoids Windows drawing black text on dark fills.
internal sealed class ActionButton : Button
{
    bool hovered, pressed;
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public ButtonKind Kind { get; set; }
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    internal bool WizardStyle { get; set; }

    public ActionButton(ButtonKind kind = ButtonKind.Secondary)
    {
        Kind = kind;
        FlatStyle = FlatStyle.Flat;
        FlatAppearance.BorderSize = 0;
        UseVisualStyleBackColor = false;
        AutoSize = true;
        Padding = new Padding(15, 8, 15, 8);
        Margin = new Padding(0, 0, 8, 0);
        MinimumSize = new Size(96, 40);
        Cursor = Cursors.Hand;
        SetStyle(ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint | ControlStyles.ResizeRedraw, true);
    }

    public override Size GetPreferredSize(Size proposedSize)
    {
        var text = TextRenderer.MeasureText(Text, Font);
        return new Size(Math.Max(MinimumSize.Width, text.Width + Padding.Horizontal + 4), Math.Max(MinimumSize.Height, text.Height + Padding.Vertical));
    }

    public Color DisplayTextColor => WizardStyle
        ? !Enabled ? FirstSetupColors.Soft : Kind == ButtonKind.Primary ? FirstSetupColors.Field :
            Kind == ButtonKind.Danger ? FirstSetupColors.Error : FirstSetupColors.Ink
        : !Enabled ? InstallerColors.DisabledText :
        Kind == ButtonKind.Quiet ? InstallerColors.Cream : Kind == ButtonKind.Danger ? Color.FromArgb(255, 180, 168) : Color.FromArgb(38, 38, 32);

    protected override void OnPaintBackground(PaintEventArgs e)
    {
        // Paint every pixel around the rounded shape ourselves. Button's native
        // background can leave its rectangular border behind after a repaint.
        e.Graphics.Clear(Parent?.BackColor ?? InstallerColors.Paper);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        e.Graphics.Clear(Parent?.BackColor ?? InstallerColors.Paper);
        if (WizardStyle)
        {
            PaintWizardButton(e.Graphics);
            return;
        }
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        var fill = !Enabled ? InstallerColors.DisabledFill : Kind == ButtonKind.Primary ? Color.FromArgb(237,230,213) : Kind == ButtonKind.Quiet ? InstallerColors.Paper : Kind == ButtonKind.Danger ? Color.FromArgb(89,53,47) : Color.FromArgb(215,208,190);
        if (Enabled && (hovered || pressed)) fill = Kind == ButtonKind.Quiet ? Color.FromArgb(51, 54, 47) : Kind == ButtonKind.Danger ? Color.FromArgb(103, 62, 54) : Color.FromArgb(239, 233, 216);
        using var shape = InstallerColors.Rounded(new RectangleF(1, 1, Width - 3, Height - 3), Height / 2f);
        using var brush = new SolidBrush(fill);
        using var pen = new Pen(!Enabled ? InstallerColors.Border : Kind == ButtonKind.Primary ? InstallerColors.Sidebar : InstallerColors.Border);
        e.Graphics.FillPath(brush, shape);
        e.Graphics.DrawPath(pen, shape);
        using var inset=InstallerColors.Rounded(new RectangleF(4,4,Width-9,Height-9), Height/2f);
        using var insetPen=new Pen(Color.FromArgb(131,123,106),1);
        e.Graphics.DrawPath(insetPen,inset);
        TextRenderer.DrawText(e.Graphics, Text, Font, ClientRectangle, DisplayTextColor,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | (ShowKeyboardCues ? TextFormatFlags.Default : TextFormatFlags.HidePrefix));
        if (Focused && ShowFocusCues)
        {
            using var focus = InstallerColors.Rounded(new RectangleF(4, 4, Width - 9, Height - 9), 5);
            using var focusPen = new Pen(Kind == ButtonKind.Quiet ? InstallerColors.Gold : Color.FromArgb(40,56,43), 1.5f);
            e.Graphics.DrawPath(focusPen, focus);
        }
    }

    private void PaintWizardButton(Graphics graphics)
    {
        if (Width < 8 || Height < 8) return;
        var primary = Kind == ButtonKind.Primary;
        var fill = !Enabled ? FirstSetupColors.Card : primary
            ? pressed || hovered ? FirstSetupColors.PrimaryHover : FirstSetupColors.Primary
            : pressed || hovered ? FirstSetupColors.Slate : FirstSetupColors.Inset;
        var bounds = new Rectangle(1, 1, Width - 3, Height - 3);
        var labelBounds = Rectangle.Inflate(bounds, -3, -2);
        if (Kind != ButtonKind.Quiet || hovered || Focused && ShowFocusCues)
        {
            graphics.SmoothingMode=SmoothingMode.AntiAlias;
            using var plate = InstallerColors.Rounded(bounds, LogicalToDeviceUnits(7));
            if (Kind == ButtonKind.Danger && Enabled) fill = Color.FromArgb(80, 46, 40);
            using var brush = new SolidBrush(fill);
            using var border = new Pen(Focused&&ShowFocusCues?FirstSetupColors.Primary:fill);
            graphics.FillPath(brush, plate);
            graphics.DrawPath(border, plate);
        }
        var flags=TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis |
            (ShowKeyboardCues ? TextFormatFlags.Default : TextFormatFlags.HidePrefix);
        bool disclosure = Name.StartsWith("expand",StringComparison.Ordinal);
        if(disclosure)
        {
            graphics.SmoothingMode=SmoothingMode.AntiAlias;
            int x = Width-LogicalToDeviceUnits(14), y=Height/2;
            int rise=LogicalToDeviceUnits(3)*(Tag is true ? -1 : 1);
            using var pen=new Pen(FirstSetupColors.Brass,2f);
            graphics.DrawLines(pen,new Point[]{new(x-6,y-rise),new(x,y+rise),new(x+6,y-rise)});
            labelBounds.Width-=LogicalToDeviceUnits(28);
        }
        else flags|=TextFormatFlags.HorizontalCenter;
        using var strong = primary && Width > TextRenderer.MeasureText(Text,Font).Width + 16 ? new Font(Font,FontStyle.Bold) : null;
        TextRenderer.DrawText(graphics,Text,strong ?? Font,labelBounds,DisplayTextColor,flags);
        if (Focused && ShowFocusCues)
            ControlPaint.DrawFocusRectangle(graphics, Rectangle.Inflate(labelBounds, -1, -2), DisplayTextColor, fill);
    }

    protected override void OnMouseEnter(EventArgs e) { hovered = true; Invalidate(); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { hovered = pressed = false; Invalidate(); base.OnMouseLeave(e); }
    protected override void OnMouseDown(MouseEventArgs e) { pressed = e.Button == MouseButtons.Left; Invalidate(); base.OnMouseDown(e); }
    protected override void OnMouseUp(MouseEventArgs e) { pressed = false; Invalidate(); base.OnMouseUp(e); }
    protected override void OnEnabledChanged(EventArgs e) { Cursor = Enabled ? Cursors.Hand : Cursors.Default; Invalidate(); base.OnEnabledChanged(e); }
}

internal sealed class SectionPanel : FlowLayoutPanel
{
    public SectionPanel()
    {
        FlowDirection = FlowDirection.TopDown;
        WrapContents = false;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        Padding = new Padding(18, 12, 18, 12);
        Margin = new Padding(0, 0, 0, 12);
        BackColor = FirstSetupColors.Card;
        SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint, true);
    }
    protected override void OnPaintBackground(PaintEventArgs e)
    {
        if(Width<4||Height<4)return;
        e.Graphics.Clear(FirstSetupColors.Shell);
        e.Graphics.SmoothingMode=SmoothingMode.AntiAlias;
        using var surface=InstallerColors.Rounded(new Rectangle(0,0,Width-1,Height-1),LogicalToDeviceUnits(10));
        using var fill=new SolidBrush(BackColor);
        e.Graphics.FillPath(fill,surface);
    }
}

internal sealed partial class StepNavigation : Control
{
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public int Step { get; set; }
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public bool Busy { get; set; }
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public bool FirstSetup { get; set; }
    public StepNavigation() { Dock = DockStyle.Fill; Margin = Padding.Empty; BackColor = FirstSetupColors.Sidebar; ForeColor = FirstSetupColors.Ink; DoubleBuffered = true; ResizeRedraw = true; TabStop = false; }
    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        Array.Clear(backTargets);
        if (Width < 45 || Height < 64) return;
        string[] labels = FirstSetup
            ? ["选择操作", "安装位置", "检查与预览", "执行安装", "首次设置", "完成"]
            : ["选择操作", "安装位置", "检查与预览", "执行安装", "完成"];
        if (PaintStory(e.Graphics, labels)) return;
        var flags = TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding;
        var compact = Width < LogicalToDeviceUnits(115) || Height < LogicalToDeviceUnits(395);
        var numbersOnly = Width < LogicalToDeviceUnits(90);
        var gutter = LogicalToDeviceUnits(numbersOnly ? 9 : compact ? 13 : 16);
        var width = Width - gutter * 2;
        using var brandFont = new Font("Microsoft YaHei UI", compact ? 17 : 22, FontStyle.Bold);
        using var smallFont = new Font("Georgia", compact ? 7.5f : 7.2f, FontStyle.Bold);
        using var labelFont = new Font("Microsoft YaHei UI", compact ? 8f : 9.2f, FontStyle.Bold);
        using var numberFont = new Font("Georgia", 9.4f, FontStyle.Bold);
        using var line = new Pen(Color.FromArgb(66, 72, 74));
        using var highlight = new Pen(FirstSetupColors.SlateLine);
        using var quiet = new SolidBrush(Color.FromArgb(32, 36, 39));
        using var selected = new SolidBrush(FirstSetupColors.Slate);
        using var brass = new SolidBrush(FirstSetupColors.Brass);
        using var texture = new TextureBrush(InstallerTexture.Grain);
        e.Graphics.FillRectangle(texture, ClientRectangle);
        var geometrySize = Math.Max(Width * 2, Height * 0.78f);
        InstallerTrim.DrawStar(e.Graphics, new RectangleF(-geometrySize * 0.58f, Height * 0.24f, geometrySize, geometrySize),
            Color.FromArgb(31, FirstSetupColors.SlateLine));
        e.Graphics.DrawLine(line, Width - 1, 0, Width - 1, Height);
        var mark = LogicalToDeviceUnits(compact ? 30 : 40);
        var y = LogicalToDeviceUnits(compact ? 12 : 18);
        InstallerTrim.DrawStar(e.Graphics, new RectangleF(gutter, y, mark, mark), FirstSetupColors.SlateLine);
        var nameX = gutter + mark + LogicalToDeviceUnits(5);
        if (!numbersOnly)
            TextRenderer.DrawText(e.Graphics, "同频", brandFont, new Rectangle(nameX, y, Width - nameX, mark), FirstSetupColors.Ink, flags);
        if (!compact)
        {
            y += mark + LogicalToDeviceUnits(6);
            var subtitle = "DEADLOCK TRANSLATE";
            var lineHeight = LogicalToDeviceUnits(13);
            var brandLines = TextRenderer.MeasureText(e.Graphics, subtitle, smallFont, Size.Empty, TextFormatFlags.NoPadding).Width <= width - 2
                ? new[] { subtitle } : new[] { "DEADLOCK", "TRANSLATE" };
            foreach (var brandLine in brandLines)
            {
                TextRenderer.DrawText(e.Graphics, brandLine, smallFont, new Rectangle(gutter, y, width, lineHeight),
                    FirstSetupColors.Soft, flags);
                y += lineHeight;
            }
        }
        else y += mark;
        y += LogicalToDeviceUnits(9);
        e.Graphics.DrawLine(line, gutter, y, Width - gutter, y);
        y += LogicalToDeviceUnits(compact ? 10 : 15);
        var spacing = LogicalToDeviceUnits(compact ? 5 : 7);
        var rowHeight = Math.Clamp((Height - y - LogicalToDeviceUnits(18) - spacing * labels.Length) / labels.Length,
            LogicalToDeviceUnits(17), LogicalToDeviceUnits(compact ? 28 : 34));
        for (int i = 0; i < labels.Length; i++)
        {
            var bounds = new Rectangle(gutter, y, width, rowHeight);
            using var ticket = InstallerTrim.Ticket(bounds, LogicalToDeviceUnits(5));
            e.Graphics.FillPath(i == Step ? selected : quiet, ticket);
            e.Graphics.DrawPath(i == Step ? highlight : line, ticket);
            if (i == Step) e.Graphics.FillRectangle(brass, bounds.Left + 1, y + 7, 3, rowHeight - 14);
            var numberWidth = numbersOnly ? width : LogicalToDeviceUnits(compact ? 21 : 24);
            var number = new Rectangle(gutter, y, numberWidth, rowHeight);
            TextRenderer.DrawText(e.Graphics, (i + 1).ToString(compact ? "0" : "00"), numberFont, number,
                i == Step ? FirstSetupColors.Brass : FirstSetupColors.Soft, flags | TextFormatFlags.HorizontalCenter);
            if (!numbersOnly)
            {
                e.Graphics.DrawLine(i == Step ? highlight : line, number.Right, y + 7, number.Right, bounds.Bottom - 7);
                var text = new Rectangle(number.Right + 4, y, Math.Max(1, width - numberWidth - 6), rowHeight);
                TextRenderer.DrawText(e.Graphics, labels[i], labelFont, text, i == Step ? FirstSetupColors.Ink : FirstSetupColors.Soft, flags);
            }
            y += rowHeight + spacing;
        }
        var bandHeight = LogicalToDeviceUnits(60);
        if (numbersOnly || Height - y < bandHeight) return;
        var bottom = Height - bandHeight;
        e.Graphics.DrawLine(line, gutter, bottom, Width - gutter, bottom);
        TextRenderer.DrawText(e.Graphics, BuildInfo.IsLite ? "精简版安装器" : "完整版安装器", labelFont,
            new Rectangle(gutter, bottom + 5, width, bandHeight / 2), FirstSetupColors.Ink, flags);
        var version = "v" + InstallerVersion.Current;
        if (!compact) version += " · " + BuildInfo.Id.Split('-').Last()[..8];
        TextRenderer.DrawText(e.Graphics, version, smallFont,
            new Rectangle(gutter, bottom + bandHeight / 2, width, bandHeight / 3), FirstSetupColors.Soft, flags);
    }
}
