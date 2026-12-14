using System.Drawing.Drawing2D;

namespace DeadlockTranslate.Setup;

internal static class FirstSetupColors
{
    internal static readonly Color Shell = Color.FromArgb(27, 27, 27);
    internal static readonly Color Sidebar = Color.FromArgb(23, 26, 28);
    internal static readonly Color Card = Color.FromArgb(41, 40, 39);
    internal static readonly Color Inset = Color.FromArgb(53, 52, 52);
    internal static readonly Color Field = Color.FromArgb(25, 25, 25);
    internal static readonly Color Border = Color.FromArgb(115, 111, 105);
    internal static readonly Color Ink = Color.FromArgb(247, 239, 222);
    internal static readonly Color Soft = Color.FromArgb(205, 198, 182);
    internal static readonly Color Slate = Color.FromArgb(68, 80, 87);
    internal static readonly Color SlateLine = Color.FromArgb(144, 162, 170);
    internal static readonly Color Primary = Color.FromArgb(234, 224, 203);
    internal static readonly Color PrimaryHover = Color.FromArgb(254, 243, 222);
    internal static readonly Color Brass = Color.FromArgb(209, 175, 116);
    internal static readonly Color Error = Color.FromArgb(255, 177, 155);
}

internal static class InstallerTrim
{
    internal static GraphicsPath Ticket(Rectangle bounds, int corner)
    {
        var path = new GraphicsPath();
        var cut = Math.Min(corner, Math.Min(bounds.Width, bounds.Height) / 2);
        path.AddPolygon([
            new(bounds.Left + cut, bounds.Top), new(bounds.Right - cut, bounds.Top),
            new(bounds.Right, bounds.Top + cut), new(bounds.Right, bounds.Bottom - cut),
            new(bounds.Right - cut, bounds.Bottom), new(bounds.Left + cut, bounds.Bottom),
            new(bounds.Left, bounds.Bottom - cut), new(bounds.Left, bounds.Top + cut)]);
        return path;
    }

    internal static void DrawPanel(Graphics graphics, Rectangle bounds, Color border, int corner = 6)
    {
        if (bounds.Width < 2 || bounds.Height < 2) return;
        using var texture = new TextureBrush(InstallerTexture.Grain);
        graphics.FillRectangle(texture, bounds);
        using var rule = new Pen(border);
        using var frame = Ticket(new Rectangle(bounds.X, bounds.Y, bounds.Width - 1, bounds.Height - 1), corner);
        graphics.DrawPath(rule, frame);
    }

    internal static void DrawStar(Graphics graphics, RectangleF bounds, Color color)
    {
        if (bounds.Width < 12 || bounds.Height < 12) return;
        var side = Math.Min(bounds.Width, bounds.Height);
        var state = graphics.Save();
        graphics.TranslateTransform(bounds.X + (bounds.Width - side) / 2, bounds.Y + (bounds.Height - side) / 2);
        graphics.ScaleTransform(side / 100f, side / 100f);
        graphics.SmoothingMode = SmoothingMode.AntiAlias;
        using var faint = new Pen(Color.FromArgb(color.A / 3, color), 1);
        using var outline = new Pen(color, 1.3f);
        using var core = new SolidBrush(color);
        graphics.DrawEllipse(faint, 20, 20, 60, 60);
        graphics.DrawEllipse(faint, 9, 9, 82, 82);
        for (var i = 0; i < 12; i++)
        {
            var angle = Math.PI * i / 6;
            var x = (float)Math.Cos(angle);
            var y = (float)Math.Sin(angle);
            var start = i % 3 == 0 ? 15 : 31;
            var end = i % 3 == 0 ? 48 : 42;
            graphics.DrawLine(i % 3 == 0 ? outline : faint, 50 + x * start, 50 + y * start, 50 + x * end, 50 + y * end);
        }
        graphics.DrawPolygon(outline, [new Point(50, 21), new Point(76, 50), new Point(50, 79), new Point(24, 50)]);
        graphics.FillPolygon(core, [new Point(50, 39), new Point(61, 50), new Point(50, 61), new Point(39, 50)]);
        graphics.Restore(state);
    }
}

internal sealed class FirstSetupFlow : FlowLayoutPanel
{
    private readonly bool surface;

    internal FirstSetupFlow(Color color, Padding padding, bool surface = false)
    {
        this.surface = surface;
        BackColor = color;
        ForeColor = FirstSetupColors.Ink;
        Padding = padding;
        Margin = Padding.Empty;
        FlowDirection = FlowDirection.TopDown;
        WrapContents = false;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
            ControlStyles.ResizeRedraw | ControlStyles.UserPaint, true);
    }

    protected override void OnPaintBackground(PaintEventArgs e)
    {
        base.OnPaintBackground(e);
        if (surface) InstallerTrim.DrawPanel(e.Graphics, ClientRectangle, FirstSetupColors.Border);
    }

    internal void FitWidth(int width)
    {
        width = Math.Max(1, width);
        if (Width == width && MinimumSize.Width == width) return;
        SuspendLayout();
        try
        {
            MaximumSize = new Size(width, 0);
            MinimumSize = new Size(width, 0);
            Width = width;
            foreach (Control child in Controls)
            {
                int inner = Math.Max(1, width - Padding.Horizontal - child.Margin.Horizontal);
                switch (child)
                {
                    case FirstSetupFlow block:
                        block.FitWidth(inner);
                        break;
                    case FirstSetupGrid grid:
                        grid.FitWidth(inner);
                        break;
                    case FirstSetupRadio:
                        child.Width = inner;
                        break;
                    case Label or CheckBox or RadioButton:
                        child.MaximumSize = new Size(inner, 0);
                        break;
                    case TextBox or ComboBox or FirstSetupProgress or FirstSetupRule:
                        child.Width = inner;
                        break;
                    case FlowLayoutPanel row when row.Tag as string == "full-width":
                        row.MaximumSize = new Size(inner, 0);
                        break;
                }
            }
        }
        finally { ResumeLayout(true); }
    }
}

internal sealed class FirstSetupGrid : TableLayoutPanel
{
    private readonly int defaultColumns;
    private readonly int minColWidth;
    private readonly Control[] items;
    private readonly Padding[] margins;

    internal FirstSetupGrid(int columns, int minColWidth, params Control[] items)
    {
        defaultColumns = columns;
        this.minColWidth = minColWidth;
        this.items = items;
        margins = items.Select(item => item.Margin).ToArray();
        Margin = Padding.Empty;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        Arrange(columns);
    }

    private void Arrange(int columns)
    {
        ColumnStyles.Clear();
        RowStyles.Clear();
        ColumnCount = columns;
        RowCount = (items.Length + columns - 1) / columns;
        for (var i = 0; i < columns; i++) ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f / columns));
        for (var i = 0; i < RowCount; i++) RowStyles.Add(new RowStyle(SizeType.AutoSize));
        for (var i = 0; i < items.Length; i++)
        {
            items[i].Anchor = AnchorStyles.Top | AnchorStyles.Left;
            items[i].Margin = columns == 1
                ? new Padding(0, 0, 0, Math.Max(margins[i].Bottom, LogicalToDeviceUnits(5)))
                : margins[i];
            if (items[i].Parent == this)
                SetCellPosition(items[i], new TableLayoutPanelCellPosition(i % columns, i / columns));
            else Controls.Add(items[i], i % columns, i / columns);
        }
    }

    internal void FitWidth(int width)
    {
        SuspendLayout();
        try
        {
            var columns = width / defaultColumns >= LogicalToDeviceUnits(minColWidth)
                ? defaultColumns : defaultColumns == 4 && width / 2 >= LogicalToDeviceUnits(minColWidth) ? 2 : 1;
            if (ColumnCount != columns) Arrange(columns);
            MaximumSize = MinimumSize = new Size(width, 0);
            Width = width;
            foreach (Control child in Controls)
            {
                var available = Math.Max(1, width / ColumnCount - child.Margin.Horizontal - 1);
                if (child is FirstSetupFlow block) block.FitWidth(available);
                else if (child is FirstSetupRadio) child.Width = available;
                else child.MaximumSize = new Size(available, 0);
            }
        }
        finally { ResumeLayout(true); }
    }
}

internal sealed class FirstSetupRule : Control
{
    internal FirstSetupRule(int height)
    {
        Height = height;
        Margin = new Padding(0, 0, 0, height / 2);
        TabStop = false;
        SetStyle(ControlStyles.UserPaint | ControlStyles.ResizeRedraw | ControlStyles.OptimizedDoubleBuffer, true);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var y = Height / 2;
        using var border = new Pen(FirstSetupColors.Border);
        using var ink = new SolidBrush(FirstSetupColors.Brass);
        e.Graphics.DrawLine(border, 0, y, Width - 1, y);
        e.Graphics.FillPolygon(ink, [new(0, y), new(y, 0), new(Height, y), new(y, Height)]);
    }
}

internal sealed class FirstSetupRadio : RadioButton
{
    internal FirstSetupRadio(int height)
    {
        Height = height;
        AutoSize = false;
        Cursor = Cursors.Hand;
        SetStyle(ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var bounds = new Rectangle(0, 0, Width - 1, Height - 1);
        if (bounds.Width < 2 || bounds.Height < 2) return;
        var selected = Checked;
        using var outline = InstallerTrim.Ticket(bounds, LogicalToDeviceUnits(5));
        using var fill = new SolidBrush(selected ? Enabled ? FirstSetupColors.Slate : FirstSetupColors.Inset : FirstSetupColors.Field);
        using var border = new Pen(selected ? FirstSetupColors.SlateLine : FirstSetupColors.Border);
        e.Graphics.FillPath(fill, outline);
        e.Graphics.DrawPath(border, outline);
        var text = Enabled ? FirstSetupColors.Ink : FirstSetupColors.Soft;
        var glyphX = LogicalToDeviceUnits(17);
        var radius = LogicalToDeviceUnits(6);
        var y = Height / 2;
        using var pen = new Pen(selected ? FirstSetupColors.Brass : FirstSetupColors.Border);
        Point[] diamond = [new(glyphX - radius, y), new(glyphX, y - radius), new(glyphX + radius, y), new(glyphX, y + radius)];
        e.Graphics.DrawPolygon(pen, diamond);
        if (selected)
        {
            using var mark = new SolidBrush(FirstSetupColors.Brass);
            e.Graphics.FillPolygon(mark, diamond);
        }
        var offset = LogicalToDeviceUnits(30);
        using var emphasis = selected ? new Font(Font, FontStyle.Bold) : null;
        TextRenderer.DrawText(e.Graphics, Text, emphasis ?? Font, new Rectangle(offset, 0, Math.Max(1, Width - offset - radius), Height),
            text, TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
        if (Focused && ShowFocusCues) ControlPaint.DrawFocusRectangle(e.Graphics, Rectangle.Inflate(bounds, -3, -3), text, fill.Color);
    }
}

internal sealed class FirstSetupCheck : CheckBox
{
    internal FirstSetupCheck()
    {
        AutoSize = true;
        FlatStyle = FlatStyle.Flat;
        FlatAppearance.CheckedBackColor = FirstSetupColors.Card;
        ForeColor = FirstSetupColors.Ink;
        Cursor = Cursors.Hand;
    }
}

internal sealed class FirstSetupProgress : Control
{
    private static readonly string[] Labels = ["收发语言", "按键与格式", "翻译服务", "确认保存", "开始使用"];
    private static readonly string[] ShortLabels = ["语言", "按键", "服务", "确认", "使用"];
    private readonly int current;
    private readonly Font activeFont;

    internal FirstSetupProgress(int current, int height)
    {
        this.current = current;
        Height = height;
        Margin = new Padding(0, 0, 0, height / 4);
        AccessibleRole = AccessibleRole.StaticText;
        AccessibleName = current >= 0 ? $"首次设置进度，第 {current + 1} 阶段，共 5 阶段，{Labels[current]}" : "首次设置正在连接";
        BackColor = FirstSetupColors.Shell;
        activeFont = new Font("Microsoft YaHei UI", 9.5f, FontStyle.Bold);
        SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.UserPaint, true);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        var gap = LogicalToDeviceUnits(6);
        var flags = TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix;
        for (var i = 0; i < Labels.Length; i++)
        {
            var x = i * (Width + gap) / Labels.Length;
            var right = (i + 1) * (Width + gap) / Labels.Length - gap - 1;
            var bounds = Rectangle.FromLTRB(x, 0, Math.Max(x + 1, right), Height - 1);
            var active = i == current;
            var font = active ? activeFont : Font;
            var color = active ? FirstSetupColors.Ink : FirstSetupColors.Soft;
            using var fill = new SolidBrush(active ? FirstSetupColors.Slate : i < current ? FirstSetupColors.Card : FirstSetupColors.Shell);
            using var border = new Pen(active ? FirstSetupColors.SlateLine : FirstSetupColors.Border);
            using var ticket = InstallerTrim.Ticket(bounds, LogicalToDeviceUnits(5));
            e.Graphics.FillPath(fill, ticket);
            e.Graphics.DrawPath(border, ticket);
            if (active)
            {
                using var brass = new Pen(FirstSetupColors.Brass, LogicalToDeviceUnits(2));
                e.Graphics.DrawLine(brass, bounds.Left + gap, bounds.Bottom - 3, bounds.Right - gap, bounds.Bottom - 3);
            }
            var text = TextRenderer.MeasureText(e.Graphics, Labels[i], font).Width + gap < bounds.Width ? Labels[i] : ShortLabels[i];
            TextRenderer.DrawText(e.Graphics, text, font, Rectangle.Inflate(bounds, -2, -2), color, flags);
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) activeFont.Dispose();
        base.Dispose(disposing);
    }
}
