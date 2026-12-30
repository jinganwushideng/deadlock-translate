using System.Drawing.Drawing2D;

namespace DeadlockTranslate.Setup;

// The story follows the existing wizard. It never advances steps or infers success.
internal sealed partial class StepNavigation
{
    private readonly Rectangle[] backTargets=new Rectangle[2];
    internal bool CanReturn;
    internal event Action<int>? ReturnRequested;
    internal Rectangle BackTarget(int i)=>backTargets[i];
    private int Target(Point p)=>CanReturn&&!Busy?Array.FindIndex(backTargets,r=>r.Contains(p)):-1;
    protected override void OnMouseMove(MouseEventArgs e)
    {
        Cursor=Target(e.Location)>=0?Cursors.Hand:Cursors.Default;
        base.OnMouseMove(e);
    }
    protected override void OnMouseClick(MouseEventArgs e)
    {
        int i=Target(e.Location);
        if(e.Button==MouseButtons.Left&&i>=0)ReturnRequested?.Invoke(i);
        base.OnMouseClick(e);
    }
    private Bitmap? scene;
    private int loadedChapter = -1;

    internal static int ChapterFor(int step, bool withSetup) =>
        step == 0 ? 0 : step <= 2 ? 1 : step >= (withSetup ? 5 : 4) ? 3 : 2;

    private Bitmap? LoadChapter(int chapter)
    {
        if (chapter == loadedChapter) return scene;
        scene?.Dispose();
        scene = null;
        loadedChapter = chapter;
        using var stream = typeof(StepNavigation).Assembly
            .GetManifestResourceStream($"story/scene{chapter}.png");
        if (stream == null) return null;
        try
        {
            using var source = Image.FromStream(stream);
            scene = new Bitmap(source);
        }
        catch (ArgumentException) { return null; }
        return scene;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) scene?.Dispose();
        base.Dispose(disposing);
    }

    private bool PaintStory(Graphics g, string[] labels)
    {
        if (Width < 200 || Height < 540 || Width < LogicalToDeviceUnits(132)) return false;
        var index = ChapterFor(Step, FirstSetup);
        var image = LoadChapter(index);
        if (image == null) return false;

        var u = Math.Min(1.42f, Math.Min(Width / 320f, Height / 740f));
        int P(int value) => (int)Math.Round(value * u);
        var gap = P(24);
        var row = P(39);
        var y = Height - P(65) - labels.Length * row;
        // Keep faces and the flight path visible in tall, narrow windows.
        int artHeight = Math.Min(y + P(102), Width * 17 / 10);
        int artWidth = Math.Max(Width, (int)Math.Ceiling(artHeight * (float)image.Width / image.Height));
        int fullHeight = (int)Math.Ceiling(artWidth * (float)image.Height / image.Width);
        var saved = g.Save();
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
        g.SetClip(new Rectangle(0, 0, Width, artHeight), CombineMode.Intersect);
        g.DrawImage(image, new Rectangle((Width - artWidth) / 2, -Math.Max(0, fullHeight - artHeight) / 4, artWidth, fullHeight));
        var fadeHeight = Math.Min(artHeight / 2, P(297));
        var fade = new Rectangle(0, artHeight - fadeHeight, Width, fadeHeight);
        using (var shadow = new LinearGradientBrush(new Point(0, fade.Top - 2), new Point(0, fade.Bottom + 2), Color.FromArgb(0, BackColor), BackColor))
        {
            shadow.WrapMode = WrapMode.TileFlipY;
            shadow.Blend = new Blend { Factors = [0, .58f, .93f, 1, 1], Positions = [0, .37f, .69f, .96f, 1] };
            g.FillRectangle(shadow, fade.X, fade.Y + 2, fade.Width, fade.Height - 2);
        }
        g.Restore(saved);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using var fine = new Pen(Color.FromArgb(88, FirstSetupColors.SlateLine));
        using var accent = new SolidBrush(FirstSetupColors.Primary);
        using var selection = new SolidBrush(FirstSetupColors.Ink);
        using var brand = new Font("STZhongsong", P(51), FontStyle.Bold, GraphicsUnit.Pixel);
        using var serif = new Font("Georgia", P(14), FontStyle.Bold, GraphicsUnit.Pixel);
        using var caption = new Font("Microsoft YaHei UI", Math.Max(12, P(17)), FontStyle.Bold, GraphicsUnit.Pixel);
        using var label = new Font("Microsoft YaHei UI", Math.Max(13, P(16)), FontStyle.Regular, GraphicsUnit.Pixel);
        using var small = new Font("Microsoft YaHei UI", Math.Max(11, P(13)), FontStyle.Regular, GraphicsUnit.Pixel);
        void Print(string text, Font font, Color color, int x, int top, int width, int height, bool center = false)
        {
            var f = TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding |
                TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis;
            if (center) f |= TextFormatFlags.HorizontalCenter;
            TextRenderer.DrawText(g, text, font, new Rectangle(x, top, width, height), color, f);
        }

        int mid = Width / 2, by = y - P(98);
        int r = P(25), cy = by + P(33);
        Print("同", brand, FirstSetupColors.Ink, mid - P(98), by, P(63), P(64), true);
        Print("频", brand, FirstSetupColors.Ink, mid + P(35), by, P(63), P(64), true);
        using var gold = new Pen(FirstSetupColors.Brass, Math.Max(1.2f, 1.7f * u));
        g.DrawEllipse(fine, mid-r, cy-r, 2*r, 2*r);
        g.DrawEllipse(gold, mid-r/3, cy-r/3, r*2/3, r*2/3);
        foreach(int sign in new[]{ -1,1 })
        {
            int dy = sign * P(19);
            g.DrawBezier(gold, mid-r,cy,mid-P(8),cy+dy,mid+P(8),cy+dy,mid+r,cy);
            g.DrawLine(gold,mid,cy+sign*P(10),mid,cy+sign*P(30));
            for (int t=1;t<=3;t++)
            {
                int dx=t*P(5);
                g.DrawLine(fine,mid-dx,cy+sign*P(13),mid-dx,cy+sign*(P(25)-t*P(3)));
                g.DrawLine(fine,mid+dx,cy+sign*P(13),mid+dx,cy+sign*(P(25)-t*P(3)));
            }
        }
        g.FillEllipse(accent,mid-P(4),cy-P(4),P(8),P(8));
        g.DrawLine(fine,gap,cy,mid-P(106),cy);
        g.DrawLine(fine,mid+P(106),cy,Width-gap,cy);
        for (int j = 0; j < labels.Length; j++, y += row)
        {
            bool active = j == Step;
            var bounds = new Rectangle(gap, y, Width - gap * 2, row - P(4));
            if(j<backTargets.Length && j<Step && CanReturn) backTargets[j]=bounds;
            if (active)
            {
                using var shape = InstallerTrim.Ticket(bounds,P(5));
                g.FillPath(selection, shape);
                int x = bounds.Right-P(24), h = bounds.Top+bounds.Height/2;
                using var nib = new SolidBrush(FirstSetupColors.Field);
                g.FillPolygon(nib,new Point[]{new(x-P(5),h-P(6)),new(x+P(4),h),new(x-P(5),h+P(6))});
            }
            var color = active ? FirstSetupColors.Field : FirstSetupColors.Soft;
            Print(j < Step ? "✓" : (j+1).ToString("00"), j < Step ? caption : serif, active ? color : FirstSetupColors.Brass,
                gap, y, P(56), bounds.Height, true);
            Print(labels[j],active ? caption : label,color,gap+P(64),y,bounds.Width-P(99),bounds.Height);
        }
        var bottom = Height - P(52);
        g.DrawLine(fine, gap, bottom, Width - gap, bottom);
        Print((BuildInfo.IsLite ? "精简版" : "完整版") + "  v" + InstallerVersion.Current + "  ·  " + BuildInfo.Id.Split('-').Last()[..8],
            small, FirstSetupColors.Soft, gap, bottom, Width - gap * 2, P(46), true);
        return true;
    }
}
