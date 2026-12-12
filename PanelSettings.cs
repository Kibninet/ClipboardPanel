using System.Text.Json;

namespace ClipboardPanel;

internal sealed partial class PanelWindow
{
    private sealed class PanelSettings
    {
        public string Mode { get; set; } = "normal";
        public string Theme { get; set; } = "system";
        public int Width { get; set; } = 408;
        public int ListHeight { get; set; }
        public Point? Anchor { get; set; }
    }

    private PanelSettings settings = new();
    private bool pinned => settings.Mode == "pinned";
    private bool resident => settings.Mode == "resident";
    private bool folded;
    private bool showWhenFolded;
    private bool pointerOver;
    private string SettingsPath => Path.Combine(root,"panel.json");
    private readonly System.Windows.Forms.Timer fade = new() { Interval = 15 };
    private double fadeStart, fadeEnd;
    private long fadeAt;
    private (string Kind,Point Anchor,int Width,int Height,int Extra)? drag;

    private PanelSettings ReadSettings()
    {
        try
        {
            if (File.Exists(SettingsPath) && JsonSerializer.Deserialize<PanelSettings>(File.ReadAllText(SettingsPath)) is { } s)
            {
                if (s.Mode is not ("normal" or "pinned" or "resident")) s.Mode = "normal";
                if (s.Theme is not ("system" or "light" or "dark")) s.Theme = "system";
                s.Width=Math.Clamp(s.Width,310,880);
                if (s.ListHeight!=0) s.ListHeight=Math.Clamp(s.ListHeight,210,900);
                return s;
            }
        }
        catch(Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { LogProblem("settings",e); }
        return new();
    }

    private void SaveSettings()
    {
        try
        {
            File.WriteAllText(SettingsPath+".tmp",JsonSerializer.Serialize(settings));
            File.Move(SettingsPath+".tmp",SettingsPath,true);
        }
        catch(Exception e) when (e is IOException or UnauthorizedAccessException) { LogProblem("save-settings",e); }
    }

    private void UpdateFade(bool instant=false)
    {
        if (verifyUi) return;
        double value=pinned ? 1 : !resident ? .96 : !folded ? .97 : pointerOver ? .94 : .78;
        if (!instant && fadeEnd==value) return;
        fade.Stop();
        fadeEnd=value;
        if (instant || !Visible || !SystemInformation.IsMenuAnimationEnabled) { Opacity=value; return; }
        fadeStart=Opacity;
        fadeAt=Environment.TickCount64;
        fade.Start();
    }

    private void StepFade()
    {
        double t=Math.Min(1,(Environment.TickCount64-fadeAt)/210d);
        Opacity=fadeStart+(fadeEnd-fadeStart)*(t*t*(3-2*t));
        if (t>=1) fade.Stop();
    }

    private void SendSettings(bool instant=false)
    {
        int available=(int)(Screen.FromControl(this).WorkingArea.Height*96d/DeviceDpi);
        Send("settings",new {settings.Mode, settings.Theme, settings.ListHeight, folded, instant, available});
        UpdateFade(instant);
    }

    private void SwitchMode()
    {
        FinishReveal();
        if (pinned && settings.Anchor is null) settings.Anchor=new Point(Left,Top+headPadding);
        settings.Mode=settings.Mode switch { "normal"=>"pinned","pinned"=>"resident",_=>"normal" };
        folded=resident;
        followCapture=0;
        invocation++;
        focusLostAt=0;
        if (!verifyUi)
        {
            if (pinned) DesktopKeys.RaiseWithoutFocus(Handle);
            else DesktopKeys.RemoveTemporaryTopmost(Handle);
        }
        if (resident) passive=false;
        SaveSettings();
        SendSettings();
        SendState();
    }

    private void Fold()
    {
        if (!resident) { Hide(); return; }
        if (folded) return;
        folded=true;
        passive=false;
        focusLostAt=0;
        SendSettings();
    }

    private void Expand()
    {
        if (!resident || !folded) return;
        folded=false;
        shownAt=Environment.TickCount64;
        focusLostAt=0;
        SendSettings();
        SendState(true,lastCapture?.Id);
    }

    private void ShowResident()
    {
        folded=true;
        passive=false;
        showWhenFolded=!Visible;
        SendSettings(true);
        SendState();
    }

    private void ResetGeometry()
    {
        FinishReveal();
        settings.Width=408;
        settings.ListHeight=0;
        settings.Anchor=null;
        Width=LogicalToDeviceUnits(settings.Width);
        CenterToScreen();
        if (resident) settings.Anchor=Location;
        SendSettings();
        SaveSettings();
    }

    private void HandleDrag(JsonElement m)
    {
        string? phase=m.GetProperty("phase").GetString();
        if (phase=="begin")
        {
            string? kind=m.GetProperty("kind").GetString();
            if (kind is not ("move" or "resize" or "width" or "height")) return;
            FinishReveal();
            int list=m.GetProperty("height").GetInt32();
            drag=(kind,new Point(Left,Top+headPadding),settings.Width,list,(int)Math.Round(Height*96d/DeviceDpi)-list);
            return;
        }
        if (drag is not { } start) return;
        if (phase=="end") { drag=null; SaveSettings(); return; }
        int dx=m.GetProperty("dx").GetInt32(),dy=m.GetProperty("dy").GetInt32();
        if (start.Kind=="move")
        {
            var p=new Point(start.Anchor.X+LogicalToDeviceUnits(dx),start.Anchor.Y+LogicalToDeviceUnits(dy));
            var bounds=Screen.FromRectangle(new Rectangle(p,Size)).WorkingArea;
            Location=new Point(Math.Clamp(p.X,bounds.Left,Math.Max(bounds.Left,bounds.Right-Width)),
                Math.Clamp(p.Y-headPadding,bounds.Top,Math.Max(bounds.Top,bounds.Bottom-Height)));
            settings.Anchor=new Point(Left,Top+headPadding);
            return;
        }
        var area=Screen.FromControl(this).WorkingArea;
        if (start.Kind!="height")
        {
            settings.Width=Math.Clamp(start.Width+dx,310,Math.Clamp((int)((area.Right-Left)*96d/DeviceDpi),310,880));
            Width=LogicalToDeviceUnits(settings.Width);
        }
        if (start.Kind!="width" && !folded)
        {
            int limit=Math.Clamp((int)((area.Bottom-Top)*96d/DeviceDpi)-start.Extra,210,900);
            settings.ListHeight=Math.Clamp(start.Height+dy,210,limit);
        }
        settings.Anchor=start.Anchor;
        SendSettings();
    }
}
