using System.ComponentModel;

namespace DeadlockTranslate.Setup;

// Native radio semantics give the group one tab stop, arrow-key navigation and a checked state.
internal sealed class InstallerModes : TableLayoutPanel
{
    private readonly RadioButton[] options = new RadioButton[3];
    internal event EventHandler? SelectedIndexChanged;
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    internal int SelectedIndex {
        get => Array.FindIndex(options,x=>x.Checked);
        set => options[value].Checked=true;
    }
    internal InstallerModes()
    {
        Name="operationModes"; AccessibleName="选择操作"; AccessibleRole=AccessibleRole.Grouping;
        ColumnCount=3; RowCount=1; RowStyles.Add(new RowStyle(SizeType.Percent,100));
        BackColor=FirstSetupColors.Shell; Padding=Padding.Empty; Margin=Padding.Empty;
        Tag="full-width"; Height=112; DoubleBuffered=true;
        string[] labels=["安装 / 更新","修复","卸载"];
        for(int i=0;i<options.Length;i++){
            ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100f/3));
            var option=options[i]=new ModeChoice(i){
                Text=labels[i], Name=new[]{"installButton","repairButton","uninstallButton"}[i],
                Appearance=Appearance.Button, Dock=DockStyle.Fill, TextAlign=ContentAlignment.MiddleCenter,
                Margin=new Padding(i==0?0:6,0,i==2?0:6,0), FlatStyle=FlatStyle.Flat, Cursor=Cursors.Hand, TabIndex=i,
                UseVisualStyleBackColor=false, ForeColor=FirstSetupColors.Soft, BackColor=FirstSetupColors.Field
            };
            option.FlatAppearance.BorderSize=0;
            option.CheckedChanged+=(_,_)=>{
                option.Invalidate();
                if(option.Checked)SelectedIndexChanged?.Invoke(this,EventArgs.Empty);
            };
            Controls.Add(option,i,0);
        }
        SelectedIndex=0;
    }

    private sealed class ModeChoice(int index) : RadioButton
    {
        private bool hover;
        protected override void OnMouseEnter(EventArgs e) { hover=true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { hover=false; Invalidate(); base.OnMouseLeave(e); }

        protected override void OnPaint(PaintEventArgs e)
        {
            if (Width < 10 || Height < 10) return;
            var g = e.Graphics;
            g.Clear(FirstSetupColors.Shell);
            g.SmoothingMode=System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            var selected = Checked && Enabled;
            var fill=selected ? index==2 ? FirstSetupColors.Error : FirstSetupColors.Primary :
                hover && Enabled ? FirstSetupColors.Inset : FirstSetupColors.Card;
            var text=selected ? FirstSetupColors.Field : Enabled ? FirstSetupColors.Ink : FirstSetupColors.Soft;
            var bounds = new Rectangle(1,1,Width-3,Height-3);
            using var plate=InstallerColors.Rounded(bounds,LogicalToDeviceUnits(10));
            using var brush=new SolidBrush(fill);
            g.FillPath(brush,plate);
            int pad = Math.Max(8, Math.Min(Width/10, LogicalToDeviceUnits(14)));
            var clip = g.Save();
            g.SetClip(plate);
            using var ring = new Pen(Color.FromArgb(selected ? 31 : 18,selected ? FirstSetupColors.Field : FirstSetupColors.Brass),2);
            int r = Height*4/5;
            for(int i=0;i<3;i++,r+=LogicalToDeviceUnits(8))
                g.DrawEllipse(ring,Width-r+pad,-r/2,r*2,r*2);
            g.Restore(clip);
            var flags=TextFormatFlags.NoPadding|TextFormatFlags.SingleLine|TextFormatFlags.VerticalCenter|TextFormatFlags.EndEllipsis;
            var label=ClientRectangle;
            var span=TextRenderer.MeasureText(g,Text,Font,new Size(4096,Height),TextFormatFlags.NoPadding|TextFormatFlags.SingleLine).Width;
            int icon=Math.Min(Height/3,LogicalToDeviceUnits(23));
            var tall = Height > Font.Height*2 + icon + 12;
            if (tall)
            {
                int x=pad;
                var state=g.Save();
                g.TranslateTransform(x,pad);
                g.ScaleTransform(icon/24f,icon/24f);
                using var pen=new Pen(selected ? text : FirstSetupColors.Brass,2f) {
                    LineJoin=System.Drawing.Drawing2D.LineJoin.Round, StartCap=System.Drawing.Drawing2D.LineCap.Round, EndCap=System.Drawing.Drawing2D.LineCap.Round };
                if(index==0){
                    g.DrawLine(pen,12,2,12,15);
                    g.DrawLines(pen,new Point[]{new(6,9),new(12,15),new(18,9)});
                    g.DrawLines(pen,new Point[]{new(3,15),new(3,21),new(21,21),new(21,15)});
                } else if(index==1){
                    g.DrawArc(pen,9,2,13,13,-10,290);
                    g.DrawLines(pen,new Point[]{new(17,2),new(14,7),new(17,10),new(22,7)});
                    g.DrawLines(pen,new Point[]{new(9,10),new(2,18),new(6,22),new(14,15)});
                } else {
                    g.DrawLine(pen,3,6,21,6); g.DrawLine(pen,9,3,15,3);
                    g.DrawLines(pen,new Point[]{new(5,6),new(6,21),new(18,21),new(19,6)});
                    g.DrawLine(pen,10,10,10,17);g.DrawLine(pen,14,10,14,17);
                }
                g.Restore(state);
                label=new Rectangle(pad, Height-Font.Height-pad,Width-pad*2, Font.Height+2);
                if(selected)
                {
                    using var arrow = new Pen(text,Math.Max(2,icon/12));
                    int right=Width-pad-2, top=pad+4, length=icon/2;
                    g.DrawLines(arrow,new Point[]{new(right-length,top),new(right,top),new(right,top+length)});
                    g.DrawLine(arrow,right-length,top+length,right,top);
                }
            } else flags|=TextFormatFlags.HorizontalCenter;
            using var bold = new Font(Font,FontStyle.Bold);
            TextRenderer.DrawText(g,Text,span+pad*2>Width ? Font : bold,label,text,flags);
            if(Focused && ShowFocusCues) ControlPaint.DrawFocusRectangle(g,Rectangle.Inflate(ClientRectangle,-5,-5),text,fill);
        }
    }
}
