using System.Drawing.Drawing2D;

namespace DeadlockTranslate.Setup;

// The operating system still owns text selection, input, IME, dropdown and keyboard
// navigation. Only the outer border and the dropdown button are painted here.
internal sealed class NativeComboBox : ComboBox {
    private readonly bool wizard;

    public NativeComboBox(bool wizard = false)
    {
        this.wizard = wizard;
        FlatStyle = FlatStyle.Flat;
        BackColor = wizard ? FirstSetupColors.Field : Color.FromArgb(78, 76, 66);
        ForeColor = wizard ? FirstSetupColors.Ink : InstallerColors.Ink;
        DrawMode = DrawMode.OwnerDrawFixed;
        ItemHeight = 28;
        IntegralHeight = false;
    }

    protected override void OnDrawItem(DrawItemEventArgs e)
    {
        if (e.Index < 0) return;
        var selected = (e.State & DrawItemState.Selected) != 0;
        var inField = (e.State & DrawItemState.ComboBoxEdit) != 0;
        var fillColor = wizard
            ? selected && !inField ? FirstSetupColors.Slate : FirstSetupColors.Field
            : selected ? Color.FromArgb(101, 111, 87) : Color.FromArgb(67, 66, 58);
        using var fill = new SolidBrush(fillColor);
        e.Graphics.FillRectangle(fill, e.Bounds);
        TextRenderer.DrawText(e.Graphics, GetItemText(Items[e.Index]), Font,
            new Rectangle(e.Bounds.X + 8, e.Bounds.Y, Math.Max(1, e.Bounds.Width - 12), e.Bounds.Height),
            ForeColor, TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);
    }

    protected override void OnDropDown(EventArgs e)
    {
        if (wizard && Items.Count > 0)
        {
            var maxText = Items.Cast<object>().Max(item => TextRenderer.MeasureText(GetItemText(item), Font).Width);
            DropDownWidth = Math.Min(Screen.FromControl(this).WorkingArea.Width, Math.Max(Width, maxText + LogicalToDeviceUnits(30)));
        }
        base.OnDropDown(e);
    }

    protected override void WndProc(ref Message m)
    {
        base.WndProc(ref m);
        if (m.Msg is 0x000F or 0x0085 or 0x0086)
        {
            using var graphics = Graphics.FromHwnd(Handle);
            PaintChrome(graphics);
        }
        else if (m.Msg is 0x0317 or 0x0318 && m.WParam != IntPtr.Zero)
        {
            using var graphics = Graphics.FromHdc(m.WParam);
            PaintChrome(graphics);
        }
    }

    private void PaintChrome(Graphics graphics)
    {
        if (Width < 8 || Height < 8) return;
        graphics.SmoothingMode = SmoothingMode.AntiAlias;
        var arrowWidth = wizard ? Math.Min(Width / 2, LogicalToDeviceUnits(22)) : 31;
        var box = new Rectangle(Width - arrowWidth, 0, arrowWidth, Height);
        using var fill = new SolidBrush(wizard ? FirstSetupColors.Inset : Enabled ? BackColor : Color.FromArgb(51, 54, 46));
        graphics.FillRectangle(fill, box);
        using var arrow = new Pen(wizard ? FirstSetupColors.Soft : Color.FromArgb(204, 197, 177), 1.9f);
        var x = Width - arrowWidth / 2;
        var y = Height / 2;
        graphics.DrawLines(arrow, [new Point(x - 5, y - 2), new Point(x, y + 3), new Point(x + 5, y - 2)]);
        using var border = new Pen(wizard ? Focused ? FirstSetupColors.SlateLine : FirstSetupColors.Border : Color.FromArgb(78, 76, 66),
            wizard && !Focused ? 1 : 2);
        graphics.DrawRectangle(border, 1, 1, Width - 3, Height - 3);
    }
}
internal sealed class RoundedField : Panel {
 public Control Input {get;}
 public RoundedField(Control input){Input=input;Height=46;Padding=new Padding(7,7,7,7);Margin=new Padding(0,0,0,5);BackColor=FirstSetupColors.Field;input.Location=new Point(7,8);input.BackColor=BackColor;input.ForeColor=FirstSetupColors.Ink;if(input is TextBox t)t.BorderStyle=BorderStyle.None;Controls.Add(input);SetStyle(ControlStyles.UserPaint|ControlStyles.OptimizedDoubleBuffer|ControlStyles.AllPaintingInWmPaint|ControlStyles.ResizeRedraw,true);Resize+=(_,_)=>{input.Width=Math.Max(20,Width-14);input.Height=Math.Max(20,Height-14);};input.GotFocus+=(_,_)=>Invalidate();input.LostFocus+=(_,_)=>Invalidate();}
 protected override void OnPaint(PaintEventArgs e){base.OnPaint(e);if(Width<4||Height<4)return;using var path=InstallerTrim.Ticket(new Rectangle(1,1,Width-3,Height-3),4);using var pen=new Pen(Input.Focused?FirstSetupColors.SlateLine:FirstSetupColors.Border);e.Graphics.DrawPath(pen,path);}
}
internal static class InstallerTexture {
 public static readonly Bitmap Grain=Build();
 static Bitmap Build(){var b=new Bitmap(180,180);var random=new Random(24);using var g=Graphics.FromImage(b);g.Clear(Color.FromArgb(0,0,0,0));for(var i=0;i<4500;i++){using var ink=new SolidBrush(i%2==0?Color.FromArgb(7,240,233,209):Color.FromArgb(9,10,14,10));g.FillRectangle(ink,random.Next(180),random.Next(180),1,1);}return b;}
}
