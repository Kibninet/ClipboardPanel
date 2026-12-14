using System.Drawing.Drawing2D;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;
using Microsoft.Win32;
using Microsoft.Web.WebView2.Core;

namespace ClipboardPanel;

internal sealed partial class PanelWindow
{
    private void ThemeChanged(object sender, UserPreferenceChangedEventArgs e)
    {
        if (!exiting && !IsDisposed && IsHandleCreated) BeginInvoke(() =>
        {
            if (!ready || exiting || rebuilding) return;
            try { ApplyAppearance(); SendSettings(); }
            catch (Exception ex) when (ex is COMException or InvalidOperationException) { ScheduleRecovery("theme"); }
        });
    }

    private bool systemLight;
    private void ApplyAppearance()
    {
        using var settings = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
        systemLight=settings?.GetValue("AppsUseLightTheme") is not int value || value != 0;
        bool light = this.settings.Theme switch {
            "light"=>true,"dark"=>false,
            _=>systemLight
        };
        BackColor = light ? Color.FromArgb(236,236,236) : Color.FromArgb(36,36,36);
        web.CoreWebView2.Profile.PreferredColorScheme = light ? CoreWebView2PreferredColorScheme.Light : CoreWebView2PreferredColorScheme.Dark;
        int dark = light ? 0 : 1;
        int instant = 1;
        int squareNative = 1;
        int noBorder = unchecked((int)0xFFFFFFFE);
        DesktopKeys.DwmSetWindowAttribute(Handle,3,ref instant,4);
        DesktopKeys.DwmSetWindowAttribute(Handle,20,ref dark,4);
        DesktopKeys.DwmSetWindowAttribute(Handle,33,ref squareNative,4);
        DesktopKeys.DwmSetWindowAttribute(Handle,34,ref noBorder,4);
        if (OperatingSystem.IsWindowsVersionAtLeast(10,0,22621))
        {
            // System backdrops fill a rectangular compositor surface outside SetWindowRgn.
            int noSystemBackdrop = 1;
            DesktopKeys.DwmSetWindowAttribute(Handle,38,ref noSystemBackdrop,4);
        }
    }

    private int visibleHeight;
    private int motionVersion;
    private bool movingEdge;
    private Rectangle revealGoal;
    [DllImport("dwmapi.dll")] private static extern int DwmFlush();

    private void FinishReveal()
    {
        if(!movingEdge)return;
        motionVersion++;
        movingEdge=false;
        Bounds=revealGoal;
        ClipPanel(Height);
        Invalidate(true);
    }

    // Keep the WebView and its parent stationary. The transparent space above
    // the panel is excluded from painting and hit-testing until the wheel opens.
    private int PanelHeight => Height-headPadding;
    private Rectangle PanelBounds => new(Left,Top+headPadding,Width,PanelHeight);
    private bool calendarOpen;
    private bool? calendarDown;
    private void UpdateCalendarPlacement()
    {
        if(!ready)return;
        bool down=headPadding==0 || Top<Screen.FromRectangle(PanelBounds).WorkingArea.Top;
        if(calendarDown==down)return;
        calendarDown=down;
        Send("calendar-placement",new {down});
    }

    private void ClipPanel(int height,Rectangle? calendar=null)
    {
        visibleHeight=height;
        float scale=DeviceDpi/96f;
        using var outline=Rounded(1,headPadding+1,ClientSize.Width-2,height-headPadding-2,31*scale-1);
        var shape=new Region(outline);
        if(calendar is Rectangle wheel)
        {
            using var path=Rounded(wheel.X,wheel.Y,wheel.Width,wheel.Height,20*scale);
            shape.Union(path);
        }
        Region=shape;
    }

    // The WebView has its final size throughout the reveal. Only the rounded
    // native clipping region moves, so resizing Chromium cannot stall each frame.
    private async Task Reveal(int left,int top,int height,int version)
    {
        int from=visibleHeight, startTop=Top;
        bool opening=height>from;
        double distance=Math.Abs(height-from)*96d/DeviceDpi;
        double duration=(opening?345:275)*Math.Clamp(Math.Sqrt(distance/305),.45,1.1);
        movingEdge=true;
        revealGoal=new Rectangle(left,top,Width,height);
        SetBounds(left,startTop,Width,Math.Max(height,Height));
        var watch=Stopwatch.StartNew();
        while(true)
        {
            var tick=watch.Elapsed.TotalMilliseconds;
            int result=await Task.Run(DwmFlush);
            if(result!=0 || watch.Elapsed.TotalMilliseconds-tick<2) await Task.Delay(8);
            if(exiting || IsDisposed || version!=motionVersion) return;
            double t=Math.Min(1,watch.Elapsed.TotalMilliseconds/duration);
            double eased=t*t*(3-2*t)+.85*t*t*(1-t)*(1-t);
            int h=(int)Math.Round(from+(height-from)*eased);
            int y=(int)Math.Round(startTop+(top-startTop)*eased);
            if(Top!=y) Top=y;
            if(visibleHeight!=h) ClipPanel(h);
            if(t>=1) break;
        }
        movingEdge=false;
        SetBounds(left,top,Width,height);
        // Refresh once after the layered window and WebView agree on the final size.
        Invalidate(true);
    }

    private async Task LayoutGlass(JsonElement message)
    {
        if(message.GetProperty("folded").GetBoolean()!=folded)return;
        double scale = DeviceDpi / 96d;
        int Px(string key) => (int)Math.Round(message.GetProperty(key).GetDouble() * scale);
        int nextHead = Px("head");
        var area = Screen.FromControl(this).WorkingArea;
        int height = Math.Clamp(folded ? nextHead+LogicalToDeviceUnits(51) : (int)Math.Ceiling(message.GetProperty("height").GetDouble()*scale),nextHead+3,area.Height+nextHead);
        int top = Math.Clamp((settings.Anchor?.Y ?? (Top + headPadding)) - nextHead,area.Top-nextHead,area.Bottom-height);
        int left = Math.Clamp(settings.Anchor?.X ?? Left,area.Left,Math.Max(area.Left,area.Right-Width));
        int version=++motionVersion;
        bool openingCalendar=!calendarOpen && message.GetProperty("expanded").GetBoolean();
        calendarOpen=message.GetProperty("expanded").GetBoolean();
        int offset=nextHead-headPadding;
        headPadding=nextHead;
        if(visibleHeight>0)visibleHeight+=offset;
        if ((message.GetProperty("animate").GetBoolean()||movingEdge) && Visible && resident
            && !calendarOpen && visibleHeight>nextHead && height!=visibleHeight && drag is null)
        {
            try
            {
                if(offset!=0)
                {
                    SetBounds(left,Top-offset,Width,Height+offset);
                    ClipPanel(visibleHeight);
                }
                await Reveal(left,top,height,version);
            }
            catch(Exception error) when (error is InvalidOperationException or ExternalException)
            {
                LogProblem("reveal",error);
                if(!exiting && !IsDisposed && motionVersion==version)
                {
                    movingEdge=false;
                    SetBounds(left,top,Width,height);
                    ClipPanel(height);
                }
            }
            return;
        }
        movingEdge=false;
        if(Top!=top || Left!=left || Height!=height)SetBounds(left,top,Width,height);
        UpdateCalendarPlacement();
        if(!calendarOpen || Px("y")>=nextHead)
        {
            ClipPanel(height);
            return;
        }
        var wheel=new Rectangle(Px("x"),Px("y"),Px("w"),Px("h"));
        if(openingCalendar && Visible && !message.GetProperty("reduceMotion").GetBoolean())
        {
            // Reveal only pixels already rendered by Chromium. A second CSS
            // clip here would expose the flat Form back colour between frames.
            var watch=Stopwatch.StartNew();
            while(watch.ElapsedMilliseconds<205)
            {
                long tick=watch.ElapsedMilliseconds;
                if(await Task.Run(DwmFlush)!=0 || watch.ElapsedMilliseconds-tick<2)await Task.Delay(8);
                if(exiting || IsDisposed || version!=motionVersion)return;
                double progress=1-Math.Pow(1-Math.Min(1,watch.Elapsed.TotalMilliseconds/205),3);
                int h=(int)Math.Round(wheel.Width+(wheel.Height-wheel.Width)*progress);
                ClipPanel(height,new Rectangle(wheel.X,wheel.Bottom-h,wheel.Width,h));
            }
        }
        ClipPanel(height,wheel);
    }

    private static GraphicsPath Rounded(float x,float y,float w,float h,float radius)
    {
        var path = new GraphicsPath();
        float d = Math.Max(1,Math.Min(2*radius,Math.Min(w,h)));
        path.AddArc(x,y,d,d,180,90);
        path.AddArc(x+w-d,y,d,d,270,90);
        path.AddArc(x+w-d,y+h-d,d,d,0,90);
        path.AddArc(x,y+h-d,d,d,90,90);
        path.CloseFigure();
        return path;
    }
}
