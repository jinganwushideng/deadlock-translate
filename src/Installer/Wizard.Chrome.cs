using System.Runtime.InteropServices;

namespace DeadlockTranslate.Setup;

public sealed partial class Wizard
{
    private const int CaptionHit = 2;
    private readonly DragStrip titleBar = new() { Name="titleBar", Dock=DockStyle.Fill, Height=44, Margin=Padding.Empty };
    private readonly CaptionButton zoomWindow = new("最大化", "zoomWindow");

    private sealed class DragStrip : Panel
    {
        // Empty title area delegates to the form for native dragging, double-click and system menu.
        protected override void WndProc(ref Message m)
        {
            if(m.Msg==0x84){m.Result=-1;return;}
            base.WndProc(ref m);
        }
    }
    private sealed class ShellGrid : TableLayoutPanel
    {
        protected override void WndProc(ref Message m)
        {
            // Pass empty hit zones through both nested layout windows.
            if(m.Msg==0x84){m.Result=-1;return;}
            base.WndProc(ref m);
        }
    }
    [DllImport("user32.dll")] private static extern bool IsZoomed(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern bool RedrawWindow(IntPtr hwnd, IntPtr updateRect, IntPtr updateRegion, uint flags);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr hwnd, IntPtr insertAfter, int x, int y, int width, int height, uint flags);
    [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

    private const uint RedrawFrame = 0x0400;
    private const uint RedrawInvalidate = 0x0001;
    private const uint RedrawUpdateNow = 0x0100;
    private const uint FrameChanged = 0x0020;
    private const uint NoMove = 0x0002;
    private const uint NoSize = 0x0001;
    private const uint NoZOrder = 0x0004;
    private const uint NoActivate = 0x0010;
    private bool refreshingChrome;
    private readonly System.Windows.Forms.Timer chromeRetry = new() { Interval = 120 };

    internal static bool IsChromeRefreshMessage(int message) => message is
        0x0005 or // WM_SIZE
        0x0006 or // WM_ACTIVATE
        0x0018 or // WM_SHOWWINDOW
        0x0047 or // WM_WINDOWPOSCHANGED
        0x007E or // WM_DISPLAYCHANGE
        0x0086 or // WM_NCACTIVATE
        0x0085 or // WM_NCPAINT
        0x001A or // WM_SETTINGCHANGE
        0x02E0 or // WM_DPICHANGED
        0x031E or // WM_DWMCOMPOSITIONCHANGED
        0x031F or // WM_DWMNCRENDERINGCHANGED
        0x0320 or // WM_DWMCOLORIZATIONCOLORCHANGED
        0x0321;  // WM_DWMWINDOWMAXIMIZEDCHANGE

    private void ApplyDwmChrome(bool redrawFrame = false)
    {
        if (refreshingChrome || !IsHandleCreated || !OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000)) return;
        refreshingChrome = true;
        try
        {
            int darkMode = 1, round = 2;
            int border = ColorTranslator.ToWin32(FirstSetupColors.Shell);
            int caption = ColorTranslator.ToWin32(FirstSetupColors.Shell);
            int text = ColorTranslator.ToWin32(FirstSetupColors.Ink);
            DwmSetWindowAttribute(Handle, 20, ref darkMode, sizeof(int));
            DwmSetWindowAttribute(Handle, 33, ref round, sizeof(int));
            // Reapply both active and inactive colors. DWM can restore its default
            // light frame after activation, non-client repaint, DPI changes, or a composition restart.
            DwmSetWindowAttribute(Handle, 34, ref border, sizeof(int));
            DwmSetWindowAttribute(Handle, 35, ref caption, sizeof(int));
            DwmSetWindowAttribute(Handle, 36, ref text, sizeof(int));
            if (redrawFrame)
            {
                // DWM may retain the old light non-client frame after activation.
                // SWP_FRAMECHANGED forces it to recalculate the border immediately.
                SetWindowPos(Handle, IntPtr.Zero, 0, 0, 0, 0,
                    FrameChanged | NoMove | NoSize | NoZOrder | NoActivate);
                RedrawWindow(Handle, IntPtr.Zero, IntPtr.Zero, RedrawFrame | RedrawInvalidate | RedrawUpdateNow);
            }
        }
        finally { refreshingChrome = false; }
    }

    private void ScheduleChromeRetry()
    {
        if (!IsHandleCreated || IsDisposed) return;
        try { BeginInvoke((MethodInvoker)(() => ApplyDwmChrome(redrawFrame: true))); } catch { }
        chromeRetry.Stop();
        chromeRetry.Start();
    }

    private void RetryChrome(object? sender, EventArgs e)
    {
        chromeRetry.Stop();
        ApplyDwmChrome(redrawFrame: true);
    }

    // Keep Windows' move/resize loop, system menu and taskbar commands.
    protected override CreateParams CreateParams {
        get {
            var cp = base.CreateParams;
            cp.Style |= 0x00040000 | 0x00080000 | 0x00020000 | 0x00010000; // thick frame, sysmenu, min/max
            return cp;
        }
    }
    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        chromeRetry.Tick -= RetryChrome;
        chromeRetry.Tick += RetryChrome;
        ApplyDwmChrome(redrawFrame: true);
        ScheduleChromeRetry();
    }

    protected override void OnHandleDestroyed(EventArgs e)
    {
        chromeRetry.Stop();
        base.OnHandleDestroyed(e);
    }

    protected override void OnActivated(EventArgs e) { base.OnActivated(e); ApplyDwmChrome(redrawFrame: true); ScheduleChromeRetry(); }
    protected override void OnDeactivate(EventArgs e) { base.OnDeactivate(e); ApplyDwmChrome(redrawFrame: true); ScheduleChromeRetry(); }

    internal static int FrameHit(Point p, Size size, int edge)
    {
        bool left=p.X<edge, right=p.X>=size.Width-edge;
        if(p.Y<edge)return left?13:right?14:12;
        if(p.Y>=size.Height-edge)return left?16:right?17:15;
        return left?10:right?11:1;
    }

    protected override void WndProc(ref Message m)
    {
        const int NcCalcSize=0x83, NcHitTest=0x84;
        const int NcActivate=0x86;
        if(m.Msg==NcCalcSize && m.LParam!=IntPtr.Zero)
        {
            // The first RECT is the proposed window bounds in both forms of WM_NCCALCSIZE.
            if(IsZoomed(m.HWnd))
            {
                var r=Marshal.PtrToStructure<NativeBounds>(m.LParam);
                var area=Screen.FromRectangle(Rectangle.FromLTRB(r.L,r.T,r.R,r.B)).WorkingArea;
                Marshal.StructureToPtr(new NativeBounds(area.Left,area.Top,area.Right,area.Bottom),m.LParam,false);
            }
            m.Result=IntPtr.Zero;
            return;
        }
        if(m.Msg==NcHitTest)
        {
            var pos=PointToClient(new Point(unchecked((int)m.LParam.ToInt64())));
            int hit=IsZoomed(m.HWnd)?1:FrameHit(pos,ClientSize,Math.Max(4,LogicalToDeviceUnits(4)));
            if(hit==1 && titleBar is {IsHandleCreated:true})
            {
                var local=titleBar.PointToClient(PointToScreen(pos));
                if(titleBar.ClientRectangle.Contains(local)&&titleBar.GetChildAtPoint(local)==null)hit=CaptionHit;
            }
            m.Result=hit;
            return;
        }
        if (m.Msg == NcActivate)
        {
            // Let DWM keep the same dark frame for both activation states. The
            // default WinForms non-client handler repaints a light frame after
            // WM_NCACTIVATE, even when the DWM border attributes were applied.
            ApplyDwmChrome(redrawFrame: false);
            m.Result = new IntPtr(1);
            ScheduleChromeRetry();
            return;
        }
        base.WndProc(ref m);
        if (IsChromeRefreshMessage(m.Msg)) ApplyDwmChrome(redrawFrame: true);
        if (m.Msg is 0x0006 or 0x0086 or 0x031E or 0x031F or 0x0320 or 0x0321)
            ScheduleChromeRetry();
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct NativeBounds(int l,int t,int r,int b) { public int L=l,T=t,R=r,B=b; }

    private void ReturnToStep(int target)
    {
        if(busy||writing||steamOnly||step is not (1 or 2)||target<0||target>=step)return;
        reviewed=null;plan=default;firstSetupIncluded=false;
        step=target;
        Draw();
    }

    protected override bool ProcessCmdKey(ref Message msg,Keys keyData)
    {
        if(keyData==(Keys.Alt|Keys.Left)&&!busy&&!writing)
        {
            if(steamOnly)CloseSteamManagement();
            else if(previous.Visible&&previous.Enabled)previous.PerformClick();
            else return base.ProcessCmdKey(ref msg,keyData);
            return true;
        }
        return base.ProcessCmdKey(ref msg,keyData);
    }

    private void ToggleZoom() => WindowState=WindowState==FormWindowState.Maximized
        ? FormWindowState.Normal : FormWindowState.Maximized;

    private void BuildTitleBar(TableLayoutPanel main, FlowLayoutPanel tools)
    {
        var close=new CaptionButton("关闭","closeWindow");
        var minimize=new CaptionButton("最小化","minimizeWindow");
        close.Click+=(_,_)=>Close();
        minimize.Click+=(_,_)=>WindowState=FormWindowState.Minimized;
        zoomWindow.Click+=(_,_)=>ToggleZoom();
        titleBar.TabIndex=40;
        titleBar.Controls.AddRange([minimize,zoomWindow,close]);

        tools.Dock=DockStyle.Left;
        tools.Padding=new Padding(12,0,0,0);
        titleBar.Controls.Add(tools);
        main.Controls.Add(titleBar,0,0);
        Resize+=(_,_)=>{
            bool max=WindowState==FormWindowState.Maximized;
            zoomWindow.AccessibleName=max?"还原":"最大化";
            zoomWindow.Invalidate();
            // Keep the content flush with the shell in both normal and maximized states.
            // Native resize zones remain available through WM_NCHITTEST.
            if(WindowState!=FormWindowState.Minimized)Padding=Padding.Empty;
        };
    }

    private sealed class CaptionButton : Button
    {
        private bool over;
        public CaptionButton(string label,string name)
        {
            AccessibleName=label; Name=name; Dock=DockStyle.Right; Width=46;
            FlatStyle=FlatStyle.Flat; FlatAppearance.BorderSize=0;
            DoubleBuffered=true; Margin=Padding.Empty;TabStop=false;
        }
        protected override void OnMouseEnter(EventArgs e){over=true;Invalidate();base.OnMouseEnter(e);}
        protected override void OnMouseLeave(EventArgs e){over=false;Invalidate();base.OnMouseLeave(e);}
        protected override void OnPaint(PaintEventArgs e)
        {
            var g=e.Graphics;
            g.Clear(over ? Name=="closeWindow"? Color.FromArgb(185,60,54):FirstSetupColors.Slate : FirstSetupColors.Shell);
            var mid=new Point(Width/2, Height/2);
            int s=LogicalToDeviceUnits(5);
            g.TranslateTransform(mid.X,mid.Y);
            using var line=new Pen(FirstSetupColors.Ink, Math.Max(1,DeviceDpi/96f));
            switch(Name){
                case "closeWindow":g.DrawLine(line,-s,-s,s,s);g.DrawLine(line,-s,s,s,-s);break;
                case "minimizeWindow":g.DrawLine(line,-s,0,s,0);break;
                default:
                    if(AccessibleName=="还原"){
                        g.DrawRectangle(line,-s,2-s,2*s-2,2*s-2);
                        g.DrawLines(line,new Point[]{new(2-s,1-s),new(2-s,-s),new(s,-s),new(s,s-2),new(s-1,s-2)});
                    }else g.DrawRectangle(line,-s,-s,s*2,s*2);
                    break;
            }
            g.ResetTransform();
            if(Focused&&ShowFocusCues)ControlPaint.DrawFocusRectangle(g,Rectangle.Inflate(ClientRectangle,-3,-3));
        }
    }
}
