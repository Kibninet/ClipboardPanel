using System.Runtime.InteropServices;
using System.Text.Json;

namespace ClipboardPanel;

internal sealed partial class PanelWindow
{
    // A private fixture for layout checks without keyboard hooks or system clipboard access.
    private async Task VerifyLayout()
    {
        try
        {
            Assert(DesktopKeys.PasteGesture(0x56,true,false,false,false)
                && !DesktopKeys.PasteGesture(0x43,true,false,false,false)
                && !DesktopKeys.PasteGesture(0x56,true,true,false,false)
                && !DesktopKeys.PasteGesture(0x56,false,false,false,false),"只匹配 Ctrl+V");
            settings.Mode="pinned";
            SendSettings(true);
            var text=ClipboardHistory.TextClip("周五下午三点，图书馆一楼见。");
            var url=ClipboardHistory.TextClip("https://github.com/0kzh/glisse");
            history.RecordPaste(ClipboardHistory.TextClip("山色空蒙雨亦奇"));
            history.RecordPaste(url);
            var photo=new Clip { Id=new string('B',64), Kind="IMG", Width=960, Height=540 };
            using (var picture=new Bitmap(photo.Width,photo.Height))
            {
                using var g=Graphics.FromImage(picture);
                using var sky=new System.Drawing.Drawing2D.LinearGradientBrush(new Rectangle(0,0,960,540),Color.FromArgb(131,161,184),Color.FromArgb(252,224,195),90f);
                g.FillRectangle(sky,0,0,960,540);
                g.FillEllipse(Brushes.Ivory,600,135,128,128);
                using var hill=new SolidBrush(Color.FromArgb(85,110,118));
                g.FillEllipse(hill,-600,285,1480,750);
                using var slope=new SolidBrush(Color.FromArgb(37,64,73));
                g.FillEllipse(slope,300,326,1320,820);
                picture.Save(Path.Combine(history.ImageDirectory,photo.Id+".png"),System.Drawing.Imaging.ImageFormat.Png);
            }
            history.RecordPaste(photo);
            history.RecordPaste(text);
            passive=true;
            Show();
            SendState(true,text.Id);
            await WaitForUi("document.querySelector('.thumb')?.naturalWidth===960","缩略图加载");
            await VerifyStableRail();
            await web.ExecuteScriptAsync("document.querySelector('.summary').click()");
            Send("panel-key",new {key=40});
            await WaitForUi("document.querySelector('.picture img')?.naturalWidth===960","被动模式键盘切换");
            Send("panel-key",new {key=38});
            await WaitForUi("!!document.querySelector('.detail p')","返回文本");
            foreach (var mode in new[]{"dark","light"})
            {
                await web.CoreWebView2.CallDevToolsProtocolMethodAsync("Emulation.setEmulatedMedia",
                    JsonSerializer.Serialize(new { features = new[]{new{name="prefers-color-scheme",value=mode}} }));
                await WaitForUi("getComputedStyle(document.querySelector('article'),'::after').opacity==="+(mode=="light"?"'1'":"'0'"),"跟随系统主题");
                var levels=mode=="light"?"[30,110,189,30]":"[225,145,66,225]";
                await WaitForUi("[...document.querySelectorAll('.node')].every((n,i)=>getComputedStyle(n,'::before').backgroundColor==='rgb('+Array(3).fill("+levels+"[i]).join(', ')+')')","三种类型点灰阶反色 "+mode);
                foreach (var clip in new[]{text,photo})
                {
                    SendState(true,clip.Id);
                    await WaitForUi(clip==text ? "!!document.querySelector('.detail p')" : "document.querySelector('.picture img')?.naturalWidth===960","详情显示");
                    await Task.Delay(360);
                    using var output=File.Create(Path.Combine(root,$"{mode}-{clip.Kind}.png"));
                    await web.CoreWebView2.CapturePreviewAsync(Microsoft.Web.WebView2.Core.CoreWebView2CapturePreviewImageFormat.Png,output);
                }
            }
            await VerifyDates(text,photo);
            await web.ExecuteScriptAsync("const box=document.querySelector('input');box.value='github';box.dispatchEvent(new Event('input'))");
            await WaitForUi("document.querySelectorAll('.row').length===1 && document.querySelector('.detail p')?.textContent.includes('github')","搜索定位");
            await VerifyModes(text);
            FinishVerification("PASS: shortcut matching, passive navigation, mixed clipboard, fixed rail, inverted type marks, live theme drag, stationary calendar, search, fold/expand, resident pass-through, drag, resize, persistence");
        }
        catch (Exception ex) { FinishVerification("FAIL: "+ex); }
    }

    private async Task VerifyDates(Clip sample,Clip photo)
    {
        var previous=photo.Copied;
        photo.Copied=DateTimeOffset.Now.AddDays(-1);
        for(int i=0;i<6;i++){
            var entry=ClipboardHistory.TextClip("日程 "+i);
            history.RecordPaste(entry);
            entry.Copied=DateTimeOffset.Now.AddDays(-2);
        }
        sentRecords=null;
        SendState(true,sample.Id);
        await WaitForUi("document.querySelectorAll('.row').length===3","日期测试准备");
        await Task.Delay(150);
        var area=Screen.FromControl(this).WorkingArea;
        Location=new Point(area.Left+10,area.Top+5);
        await WaitForUi("document.querySelector('article').offsetTop===132","预留日期空间");
        var bounds=Bounds;
        int changes=0;
        void Track(object? s,EventArgs e)=>changes++;
        SizeChanged+=Track;
        LocationChanged+=Track;
        for(int i=0;i<3;i++){
            await web.ExecuteScriptAsync("document.querySelector('.date').click()");
            await Until(()=>calendarOpen,"快速展开日期");
            await Task.Delay(40);
            await web.ExecuteScriptAsync("document.querySelector('.wheel button:last-of-type').click()");
            await Until(()=>!calendarOpen,"快速关闭日期");
        }
        await web.ExecuteScriptAsync("document.querySelector('.date').click()");
        await Until(()=>calendarOpen,"打开日期条");
        await Task.Delay(275);
        Assert(changes==0 && bounds==Bounds && web.Bounds==ClientRectangle,"点击日期不移动窗口或改变渲染区域");
        Assert(Region!.IsVisible(Width-LogicalToDeviceUnits(80),LogicalToDeviceUnits(21)),"日期条上方可见");
        SizeChanged-=Track;
        LocationChanged-=Track;
        await web.ExecuteScriptAsync("""
        (()=>{
          const wheel=document.querySelector('.wheel'), top=wheel.getBoundingClientRect().top;
          const rows=document.querySelector('main');
          window.timings={renders:0,cost:0,frames:[],heights:[]};
          const t=window.timings;
          const obs=new MutationObserver(()=>t.renders++);
          obs.observe(rows,{childList:true});
          let i=0;
          function step(ts){
            t.frames.push(Math.round(ts));
            t.heights.push(document.querySelector('article').offsetHeight);
            const tick=performance.now();
            const j=i<=12?4-i/3:(i-12)/3;
            wheel.dispatchEvent(new PointerEvent('pointermove',{clientY:top+18.5+j*37,pointerType:'mouse'}));
            t.cost+=performance.now()-tick;
            if(++i<=21)requestAnimationFrame(step);
            else setTimeout(()=>{obs.disconnect();t.done=true;},160);
          }
          requestAnimationFrame(step);
        })()
        """);
        await WaitForUi("window.timings.done && document.querySelector('.picture img')?.naturalWidth===960","跨日切换文本、图片和空列表");
        File.WriteAllText(Path.Combine(root,"date.json"),await web.ExecuteScriptAsync("window.timings"));
        await WaitForUi("new Set(window.timings.heights).size===1","滑动日期时窗口高度固定");
        await web.ExecuteScriptAsync("document.querySelector('.wheel button:last-of-type').click()");
        await Until(()=>!calendarOpen,"选择后收回日期条");
        await Task.Delay(100);
        Assert(!Region!.IsVisible(Width-LogicalToDeviceUnits(80),LogicalToDeviceUnits(21)),"关闭日期释放顶部区域");
        photo.Copied=previous;
        sentRecords=null;
        SendState(true,sample.Id);
        await WaitForUi("document.querySelectorAll('.row').length===4","日期恢复");
    }

    private async Task VerifyModes(Clip sample)
    {
        async Task Shot(string name)
        {
            await Task.Delay(420);
            using var stream=File.Create(Path.Combine(root,name+".png"));
            await web.CoreWebView2.CapturePreviewAsync(Microsoft.Web.WebView2.Core.CoreWebView2CapturePreviewImageFormat.Png,stream);
        }
        await web.CoreWebView2.CallDevToolsProtocolMethodAsync("Emulation.setEmulatedMedia","{\"features\":[]}");
        await web.ExecuteScriptAsync("document.querySelector('.dial').click()");
        await Until(()=>settings.Theme=="dark","旋钮切到深色");
        await WaitForUi("matchMedia('(prefers-color-scheme:dark)').matches","手动深色");
        await WaitForUi("!document.querySelector('#tidal-clip').classList.contains('mixing') && getComputedStyle(document.querySelector('article'),'::after').opacity==='0'","深色过渡完成");
        await web.ExecuteScriptAsync("""
        (()=>{
          window.themeSteps=[];
          const knob=document.querySelector('.dial .pointer'),panel=document.querySelector('article');
          document.querySelector('.dial').click();
          const animation=knob.getAnimations()[0];
          if(!animation)return;
          // Hidden WebViews can throttle frames. Sample the actual animation timeline.
          animation.pause();
          const duration=animation.effect.getTiming().duration;
          function sample(){
            themeSteps.push([new DOMMatrixReadOnly(getComputedStyle(knob).transform).m41,Number(getComputedStyle(panel,'::after').opacity)]);
            animation.play();
          }
          animation.currentTime=duration*.35;
          requestAnimationFrame(()=>requestAnimationFrame(sample));
        })()
        """);
        await Until(()=>settings.Theme=="light","旋钮切到浅色");
        await WaitForUi("matchMedia('(prefers-color-scheme:light)').matches","手动浅色");
        await WaitForUi("!document.querySelector('#tidal-clip').classList.contains('mixing') && getComputedStyle(document.querySelector('article'),'::after').opacity==='1'","浅色过渡完成");
        File.WriteAllText(Path.Combine(root,"theme.json"),await web.ExecuteScriptAsync("window.themeSteps"));
        await WaitForUi("matchMedia('(prefers-reduced-motion: reduce)').matches || (themeSteps.some(([x])=>x>1&&x<63)&&themeSteps.some(([,o])=>o>0&&o<1))","日夜旋钮和明暗过渡");
        await web.ExecuteScriptAsync("""
        (()=>{
          const dial=document.querySelector('.dial'),panel=document.querySelector('article');
          const ev=x=>({button:0,pointerId:7,clientX:x});
          dial.setPointerCapture=()=>{};
          dial.onpointerdown(ev(0));
          window.tones=[16,32,48,64,16].map(x=>{
            dial.onpointermove(ev(x));
            return Number(getComputedStyle(panel,'::after').opacity);
          });
          dial.onpointercancel(ev(16));
          delete dial.setPointerCapture;
        })()
        """);
        await WaitForUi("tones.every((v,i)=>Math.abs(v-[.75,.5,.25,0,.75][i])<.01)","拖动时同步渐变及反向跟随");
        await WaitForUi("getComputedStyle(document.querySelector('article'),'::after').opacity==='1'","取消拖动恢复主题");
        Assert(settings.Theme=="light","拖动预览不写入设置");
        await web.ExecuteScriptAsync("document.querySelector('.pin').click()");
        await Until(()=>resident && folded && TopMost,"常驻搜索栏置顶");
        await Shot("compact");
        await Until(()=>Math.Abs(PanelHeight-LogicalToDeviceUnits(51))<=2,"仅保留搜索栏 "+await web.ExecuteScriptAsync("[...document.querySelectorAll('article,.drawer,.tools,.contents,.search')].map(n=>[n.className,n.getBoundingClientRect().height,getComputedStyle(n).paddingTop])"));
        Assert(Region is not null && !Region.IsVisible(2,headPadding+2),"收起后保持圆角");
        Hide();
        ShowResident();
        await Until(()=>Visible && folded && TopMost && PanelHeight<=LogicalToDeviceUnits(52),"隐藏后恢复置顶常驻搜索栏");
        Assert(!QueuePanelKey(target,13),"常驻不接管回车");
        lastCapture=sample;
        observed=DesktopKeys.GetClipboardSequenceNumber();
        int pastes=sample.Uses.Count;
        Assert(!QueueShortcut(new IntPtr(-1)),"常驻放行 Ctrl+V");
        await Until(()=>sample.Uses.Count==pastes+1,"常驻统计原生粘贴");
        Assert(folded && Visible,"常驻记录不唤出");
        await VerifyTallPanel(sample);
        var frames=new List<(double Ms,int H)>();
        var clock=System.Diagnostics.Stopwatch.StartNew();
        void Measure(object? sender,EventArgs args)
        {
            if(Region is null)return;
            int a=headPadding,b=Height;
            while(b-a>1) {
                int mid=(a+b)/2;
                if(Region.IsVisible(Width/2,mid))a=mid;else b=mid;
            }
            frames.Add((Math.Round(clock.Elapsed.TotalMilliseconds,1),b));
        }
        RegionChanged+=Measure;
        await web.ExecuteScriptAsync("document.querySelector('input').click()");
        await Until(()=>resident && !folded,"点击搜索栏展开");
        await Until(()=>!movingEdge && visibleHeight-headPadding>LogicalToDeviceUnits(330),"展开到最终高度");
        await Shot("expanded");
        RegionChanged-=Measure;
        File.WriteAllLines(Path.Combine(root,"expand.csv"),frames.Select(f=>FormattableString.Invariant($"{f.Ms},{f.H}")));
        Assert(PanelHeight>LogicalToDeviceUnits(330) && frames.Count>0 && frames.Zip(frames.Skip(1),(a,b)=>a.H<=b.H).All(v=>v),"展开历史不回跳");
        await web.ExecuteScriptAsync("document.querySelector('input').dispatchEvent(new KeyboardEvent('keydown',{key:'Escape',bubbles:true}))");
        await Until(()=>folded && TopMost,"Esc 收起后搜索栏保持置顶");
        await Until(()=>!movingEdge && PanelHeight<=LogicalToDeviceUnits(52),"收起结束");
        await web.ExecuteScriptAsync("document.querySelector('input').click()");
        await Until(()=>!folded && visibleHeight-headPadding>LogicalToDeviceUnits(75),"再次展开中");
        Fold();
        await Until(()=>folded && !movingEdge && PanelHeight<=LogicalToDeviceUnits(52),"中途反向收起");
        await web.ExecuteScriptAsync("document.querySelector('input').click()");
        await Until(()=>!folded,"再次展开");
        await Until(()=>!movingEdge && visibleHeight-headPadding>LogicalToDeviceUnits(330),"重复展开恢复");
        await web.ExecuteScriptAsync("document.querySelector('button[aria-label=编辑]').click()");
        await WaitForUi("!document.querySelector('.desk').hidden && ['.desk','.actions'].every(x=>document.querySelector(x).style.getPropertyValue('--bend').startsWith('url(')) && ['.meta','.row.selected'].every(x=>getComputedStyle(document.querySelector(x)).backdropFilter==='none')","编辑控件折射及平面选中行");
        await Shot("editor");
        await web.ExecuteScriptAsync("document.querySelector('.close').click()");
        await web.ExecuteScriptAsync("document.querySelector('.pin').click()");
        await Until(()=>settings.Mode=="normal" && !TopMost,"常驻切到一般并撤销置顶");
        var area=Screen.FromControl(this).WorkingArea;
        Location=new Point(area.Left+20,area.Top+20-headPadding); settings.Anchor=PanelBounds.Location;
        var origin=Location;
        await web.ExecuteScriptAsync("""
            window.testDrag=(kind,dx,dy)=>{
              const el=document.querySelector('[data-drag='+kind+']');
              const ev=(x,y)=>({screenX:x,screenY:y,pointerId:1,button:0,preventDefault(){}});
              el.setPointerCapture=()=>{};
              el.onpointerdown(ev(100,100));el.onpointermove(ev(100+dx,100+dy));el.onpointerup(ev(100+dx,100+dy));
              delete el.setPointerCapture;
            };
            testDrag('move',22,14)
            """);
        await Until(()=>Location.X==origin.X+LogicalToDeviceUnits(22) && drag==null,"拖动窗口位置");
        await web.ExecuteScriptAsync("document.querySelector('.date').click()");
        await WaitForUi("document.querySelector('.wheel.down:not([hidden])')?.getBoundingClientRect().top>=132","贴近屏幕顶端向下展开");
        await web.ExecuteScriptAsync("document.querySelector('.wheel button').click()");
        await Until(()=>!calendarOpen,"收回向下展开的日期");
        await web.ExecuteScriptAsync("testDrag('resize',52,88)");
        await Until(()=>settings.Width==460 && settings.ListHeight>276 && drag==null,"拖动窗口大小");
        await Shot("resized");
        var saved=ReadSettings();
        Assert(saved.Theme=="light" && saved.Width==460 && saved.Anchor==PanelBounds.Location && saved.ListHeight==settings.ListHeight,"保存窗口偏好");
        var fixedHeight=Height;
        await web.ExecuteScriptAsync("testDrag('width',40,0)");
        await Until(()=>settings.Width==500 && Region!=null && Region.IsVisible(Width-5,Height/2) && Height==fixedHeight,"只调整宽度时同步更新裁切区域");
        await web.ExecuteScriptAsync("testDrag('resize',-300,-300)");
        await Until(()=>settings.Width==310 && settings.ListHeight==210,"最小尺寸");
        await VerifyStableRail();
        await Shot("minimum");
        await web.ExecuteScriptAsync("document.querySelector('.pin').click()");
        await Until(()=>pinned,"一般切到置顶");
        await web.ExecuteScriptAsync("document.querySelector('.dial').click()");
        await Until(()=>settings.Theme=="system","旋钮恢复系统");
        if (Environment.GetEnvironmentVariable("CLIPBOARD_VERIFY_OPACITY")=="1") await VerifyCapsule();
    }

    private async Task VerifyTallPanel(Clip sample)
    {
        var area=Screen.FromControl(this).WorkingArea;
        var oldAnchor=settings.Anchor;
        settings.Width=357;
        settings.ListHeight=856;
        settings.Anchor=new Point(area.Left+30,area.Top+16);
        Width=LogicalToDeviceUnits(settings.Width);
        SendSettings(true);
        await Task.Delay(160);
        lastCapture=history.Records.First(c=>c.Kind=="IMG");
        await web.ExecuteScriptAsync("document.querySelector('input').click()");
        await Until(()=>!folded && !movingEdge && PanelHeight>LogicalToDeviceUnits(330),"展开高面板");
        async Task Inspect(string name)
        {
            await Task.Delay(330);
            string metrics=await web.ExecuteScriptAsync("""
                (()=>{
                  const rect=s=>document.querySelector(s).getBoundingClientRect();
                  return {viewport:innerHeight,top:rect('article').top,bottom:rect('article').bottom,
                    footer:rect('footer').bottom,list:rect('.body').height,scroll:scrollY};
                })()
                """);
            File.AppendAllText(Path.Combine(root,"tall.txt"),$"{name} dpi={DeviceDpi} screen={area} bounds={Bounds} {metrics}\n");
            using var info=JsonDocument.Parse(metrics);
            var m=info.RootElement;
            Assert(area.Contains(PanelBounds) && m.GetProperty("scroll").GetDouble()==0 &&
                m.GetProperty("bottom").GetDouble()<=m.GetProperty("viewport").GetDouble()+.5 &&
                m.GetProperty("footer").GetDouble()+14<=m.GetProperty("viewport").GetDouble(),
                $"底部工具栏完整显示 {name} {Bounds} {metrics}");
        }
        await Inspect("resident");
        await web.ExecuteScriptAsync("document.querySelector('.date').click()");
        await WaitForUi("document.querySelector('.wheel.down:not([hidden])')?.getBoundingClientRect().top>=0","高面板日期向下展开");
        await web.ExecuteScriptAsync("document.querySelector('.wheel button').click()");
        await Until(()=>!calendarOpen,"关闭高面板日期");
        SendState(true,sample.Id);
        await WaitForUi("!!document.querySelector('button[aria-label=编辑]')","高面板切换至文本");
        await web.ExecuteScriptAsync("document.querySelector('button[aria-label=编辑]').click()");
        await WaitForUi("!document.querySelector('.desk').hidden","高面板打开草稿");
        await Inspect("draft");
        await web.ExecuteScriptAsync("document.querySelector('textarea').style.height='180px';document.querySelector('.result').textContent='示例译文'.repeat(180)");
        await Inspect("translation");
        foreach(int available in new[]{720,540,450}){
            Send("settings",new {settings.Mode,settings.Theme,systemLight,settings.ListHeight,folded,instant=true,available});
            await WaitForUi($"document.querySelector('article').offsetHeight<={available} && document.querySelector('.desk').clientHeight>0","小屏保留工具栏");
            await Inspect($"short-{available}");
        }
        SendSettings(true);
        await web.ExecuteScriptAsync("document.querySelector('textarea').style.height='';document.querySelector('.close').click()");
        await Inspect("restored");
        Assert(settings.ListHeight==856,"临时让出空间不改变保存高度");
        Fold();
        await Until(()=>folded && !movingEdge && PanelHeight<=LogicalToDeviceUnits(52),"高面板折叠");
        settings.Anchor=oldAnchor;
        settings.Width=408;
        settings.ListHeight=0;
        Width=LogicalToDeviceUnits(settings.Width);
        lastCapture=sample;
        SendSettings(true);
        await Task.Delay(250);
    }

    private sealed class TestSurface : Form
    {
        protected override bool ShowWithoutActivation => true;
    }

    private async Task VerifyCapsule()
    {
        settings.Theme="light";
        ApplyAppearance();
        SwitchMode();
        await Until(()=>folded && !movingEdge && PanelHeight<=LogicalToDeviceUnits(52),"常驻胶囊高度");
        await Task.Delay(100);
        using var backing = new TestSurface {
            FormBorderStyle=FormBorderStyle.None,ShowInTaskbar=false,StartPosition=FormStartPosition.Manual,
            TopMost=true,BackColor=Color.FromArgb(40,84,111)
        };
        backing.Bounds=Rectangle.Inflate(PanelBounds,16,16);
        backing.Show();
        backing.Bounds=Rectangle.Inflate(PanelBounds,16,16);
        Owner=backing;
        try
        {
            Opacity=.78;
            DesktopKeys.RaiseWithoutFocus(Handle);
            Invalidate(true);
            await Task.Delay(350);
            using var capture=new Bitmap(backing.Width,backing.Height);
            using (var g=Graphics.FromImage(capture))g.CopyFromScreen(backing.Location,Point.Empty,backing.Size);
            var fill=capture.GetPixel(backing.Width/2,backing.Height/2);
            Assert(fill.R>145 && fill.R<224 && fill.B>fill.R,"透明度合成 "+fill);
            double r=PanelHeight/2d;
            for(int y=0;y<PanelHeight;y++)
            for(int x=0;x<r;x++)
            {
                if(Math.Pow(x+.5-r,2)+Math.Pow(y+.5-r,2)<=Math.Pow(r+1,2))continue;
                foreach(int px in new[]{x,Width-x-1})
                {
                    var edge=capture.GetPixel(16+px,16+y);
                    Assert(Math.Abs(edge.R-40)+Math.Abs(edge.G-84)+Math.Abs(edge.B-111)<8,"半圆外侧透明");
                }
            }
            capture.Save(Path.Combine(root,"capsule.png"),System.Drawing.Imaging.ImageFormat.Png);
        }
        finally { Opacity=0;Owner=null; }
    }

    private async Task Verify()
    {
        string report;
        int saved = OleGetClipboard(out var original);
        if (saved < 0) { FinishVerification($"FAIL unable to preserve clipboard: {saved}"); return; }
        try
        {
            const string sample = "剪贴板 verification specimen";
            const string edited = "实际贴回的编辑内容";
            using var host = new Form { Text = "ClipboardPanel 自检", ShowInTaskbar = false, Size = new Size(320, 120) };
            var input = new TextBox { Text = sample, Dock = DockStyle.Fill };
            host.Controls.Add(input);
            host.Show();
            host.Activate();
            DesktopKeys.FocusWindow(host.Handle);
            input.Focus();
            input.SelectAll();
            await Task.Delay(120);
            await Until(() => DesktopKeys.GetForegroundWindow() == host.Handle && input.Focused && input.SelectionLength==sample.Length &&
                !DesktopKeys.Down(0x11) && !DesktopKeys.Down(0x10) && !DesktopKeys.Down(0x12),"测试窗口焦点与选区");
            Assert(DesktopKeys.SendChord(0x43, false), "发送 Ctrl+C");
            await Until(() => history.Records.Any(r => r.Text == sample), "Ctrl+C 静默复制");
            await Task.Delay(180);
            Assert(!Visible && input.Focused && invocation==0,"Ctrl+C 不抢焦点且不唤出");
            Assert(DesktopKeys.SendChord(0x56,false),"Ctrl+V 打开复制的文本");
            await Until(()=>Visible,"Ctrl+V 首次唤出");
            await WaitForUi("document.querySelector('.detail')?.textContent.includes('verification specimen')", "真实面板显示复制的文本");
            await web.ExecuteScriptAsync("document.querySelector('button[aria-label=编辑]').click()");
            await WaitForUi("!document.querySelector('.desk').hidden", "打开编辑框");
            await web.ExecuteScriptAsync($"document.querySelector('textarea').value={JsonSerializer.Serialize(edited)};document.querySelector('textarea').dispatchEvent(new Event('input'));document.querySelector('.paste').click()");
            await Until(() => input.Text == edited, "编辑后贴回原窗口");
            Assert(!Visible, "粘贴后收起");

            input.Select(0, 0);
            Assert(DesktopKeys.SendChord(0x56, false), "发送 Ctrl+V");
            await Until(() => Visible, "Ctrl+V 唤出");
            Assert(input.Text == edited, "Ctrl+V 等待面板确认");
            Assert(DesktopKeys.GetForegroundWindow() == host.Handle && input.Focused, $"唤出时原输入框保留焦点，目标前台 {DesktopKeys.GetForegroundWindow()==host.Handle}，面板前台 {IsPanel(DesktopKeys.GetForegroundWindow())}，被动模式 {passive}");
            await WaitForUi("document.querySelector('.detail')?.textContent.includes('实际贴回')", "最新条目的预览");
            Assert(DesktopKeys.SendChord(0x0D, false, control:false), "按回车贴回原输入框");
            await Until(() => !Visible && input.Text == edited + edited, "验收保留焦点的粘贴");
            input.Text = edited;
            Assert(DesktopKeys.SendChord(0x56,false),"重新唤出");
            await Until(() => Visible,"再次显示");
            await web.ExecuteScriptAsync("document.querySelector('button[aria-label=编辑]').click()");
            await WaitForUi("document.activeElement === document.querySelector('textarea')", "编辑区焦点");
            await web.ExecuteScriptAsync("document.querySelector('textarea').select()");
            Assert(DesktopKeys.SendChord(0x43, false), "面板内 Ctrl+C");
            await Task.Delay(150);
            await web.ExecuteScriptAsync("const draft=document.querySelector('textarea');draft.setSelectionRange(draft.value.length,draft.value.length)");
            Assert(DesktopKeys.SendChord(0x56, false), "面板内 Ctrl+V");
            await WaitForUi("document.querySelector('textarea').value === '实际贴回的编辑内容实际贴回的编辑内容'", "面板内原生复制和粘贴");

            using (var image = new Bitmap(8, 10))
            {
                image.SetPixel(0, 0, Color.Red);
                Clipboard.SetImage(image);
            }
            await Until(() => history.Records.Any(x => x.Kind == "IMG" && x.Width == 8 && x.Height == 10), "图片记录");
            ShowPanel(host.Handle);
            await WaitForUi("document.querySelector('.detail img')?.naturalWidth === 8", "真实图片加载");
            if(File.Exists(Path.Combine(AppContext.BaseDirectory,"ui","fonts","PingFangSC-Regular.woff2")))
                await WaitForUi("[...document.fonts].some(f => f.family.includes('Clipboard PingFang Full') && f.status === 'loaded')", "本地苹方加载");
            await web.ExecuteScriptAsync("document.querySelector('button[aria-label=加入书签]').click()");
            await Until(() => history.Records.Any(x => x.Kind == "IMG" && x.Saved), "手动书签");

            var reused = ClipboardHistory.TextClip(edited);
            var previous = history.Get(reused.Id)!;
            previous.Uses.Add(DateTimeOffset.Now.AddDays(-2));
            history.RecordPaste(reused);
            Assert(previous.AutoSaved, "跨天复用规则");
            history.Flush();
            var reopened = new ClipboardHistory(root);
            Assert(reopened.Get(reused.Id)?.Saved == true && reopened.Records.Any(x => x.Kind == "IMG"), "历史和书签可恢复");
            var panelTop = Top;
            await web.ExecuteScriptAsync("document.querySelector('.date').click()");
            await Until(()=>calendarOpen,"日期条向上展开");
            Assert(Math.Abs(panelTop-Top)<=2,"日期展开时面板锚点");
            Assert(Region is not null && !Region.IsVisible(10,10),"胶囊外区域透明");
            await WaitForUi("document.querySelectorAll('.wheel button').length===5", "五个日期");
            await web.ExecuteScriptAsync("const calendar=document.querySelector('.wheel');calendar.dispatchEvent(new PointerEvent('pointermove',{clientY:calendar.getBoundingClientRect().top+19,pointerType:'mouse'}))");
            await WaitForUi("document.querySelector('.wheel button').getAttribute('aria-pressed')==='true'","滑动日期");
            await web.ExecuteScriptAsync("document.querySelector('.wheel button').click()");
            await Until(()=>!calendarOpen,"日期收起");
            ShowPanel(host.Handle, previous.Id);
            await WaitForUi("document.querySelector('.detail p')?.textContent.includes('实际贴回')","恢复当天预览");
            await WaitForUi("Math.abs(document.querySelector('article').getBoundingClientRect().width-408)<=2","面板逻辑宽度");
            Assert(Region is not null && new[]{new Point(0,headPadding),new Point(Width-1,headPadding),new Point(0,Height-1),new Point(Width-1,Height-1)}.All(p=>!Region.IsVisible(p)),"窗口四角裁切");
            await WaitForUi("getComputedStyle(document.querySelector('article')).boxShadow==='none'","面板外层没有残余阴影");
            await web.ExecuteScriptAsync("document.querySelector('.date').click()");
            await Until(()=>calendarOpen,"日期镜片重新展开");
            foreach (var mode in new[]{"light","dark"})
            {
                await web.CoreWebView2.CallDevToolsProtocolMethodAsync("Emulation.setEmulatedMedia",
                    JsonSerializer.Serialize(new { features = new[]{new{name="prefers-color-scheme",value=mode}} }));
                await WaitForUi($"matchMedia('(prefers-color-scheme:{mode})').matches","系统配色");
                await WaitForUi(@"(()=>{const c=getComputedStyle(document.querySelector('#tidal-clip')).color.match(/\d+/g);return c[0]===c[1]&&c[1]===c[2]})()","中性灰阶");
                if (Environment.GetEnvironmentVariable("CLIPBOARD_VERIFY_CAPTURE") == "1")
                {
                    await Task.Delay(120);
                    using var screenshot = File.Create(Path.Combine(root,mode+".png"));
                    await web.CoreWebView2.CapturePreviewAsync(Microsoft.Web.WebView2.Core.CoreWebView2CapturePreviewImageFormat.Png,screenshot);
                }
            }
            await web.ExecuteScriptAsync("document.querySelector('.wheel button:last-of-type').click()");
            var timings = new List<string>();
            await web.ExecuteScriptAsync("window.chrome.webview.addEventListener('message',e=>{if(e.data.type==='state'&&e.data.data.open)requestAnimationFrame(()=>window.openPainted=true)})");
            foreach (var key in new ushort[] {0x56})
            {
                var samples = new List<long>();
                for (int i = 0; i < 5; i++)
                {
                    Hide();
                    DesktopKeys.FocusWindow(host.Handle);
                    input.Focus();
                    input.Select(0,0);
                    await Task.Delay(70);
                    await web.ExecuteScriptAsync("window.openPainted=false");
                    await Until(()=>DesktopKeys.GetForegroundWindow()==host.Handle && input.Focused &&
                        !DesktopKeys.Down(0x11) && !DesktopKeys.Down(0x10) && !DesktopKeys.Down(0x12),"唤出测试窗口焦点与修饰键");
                    int before = invocation;
                    var timer = System.Diagnostics.Stopwatch.StartNew();
                    Assert(DesktopKeys.SendChord(key,false),"测试快捷键");
                    while (await web.ExecuteScriptAsync("window.openPainted") != "true")
                    {
                        if (timer.ElapsedMilliseconds >= 2500)
                            throw new InvalidOperationException($"唤出超时 {(char)key} {i}，调用 {invocation-before}，可见 {Visible}，就绪 {ready}，目标焦点 {DesktopKeys.GetForegroundWindow()==host.Handle}，面板焦点 {IsPanel(DesktopKeys.GetForegroundWindow())}");
                        await Task.Delay(5);
                    }
                    samples.Add(timer.ElapsedMilliseconds);
                }
                timings.Add(((char)key) + ": " + string.Join(",", samples) + " ms");
            }
            await VerifyImageTransitions(host.Handle);
            int previousRecovery = recoveryCount;
            ScheduleRecovery("self-test");
            for (int i = 0; i < 140 && recoveryCount == previousRecovery; i++) await Task.Delay(100);
            Assert(ready && recoveryCount > previousRecovery, "重建渲染器");
            await WaitForUi("document.querySelectorAll('.row').length >= 3", "重建后恢复记录");
            history.ClearUnbookmarked();
            history.Flush();
            File.WriteAllText(Path.Combine(root,"history.json"),"[");
            var fallback = new ClipboardHistory(root);
            Assert(fallback.Records.Count>0 && fallback.Records.All(x=>x.Saved),"损坏时恢复已清理的历史");
            File.WriteAllText(Path.Combine(root,"history.json.bak"),"[");
            Assert(new ClipboardHistory(root).Records.Count==0,"备份损坏时仍可启动");
            report = "PASS: desktop regression suite, edge margins, transparent PNG, renderer recovery. Warm shortcut to render frame: " + string.Join(" / ",timings);
        }
        catch (Exception ex) { report = "FAIL: " + ex; }
        finally
        {
            paused = true;
            OleSetClipboard(original);
            OleFlushClipboard();
        }
        FinishVerification(report);
    }

    private async Task VerifyImageTransitions(nint source)
    {
        using var image = new Bitmap(801,888);
        using (var g = Graphics.FromImage(image))
        {
            g.Clear(Color.Black);
            g.FillRectangle(Brushes.White,13,0,775,888);
            g.FillRectangle(Brushes.DarkOrange,30,132,730,300);
        }
        image.SetPixel(350,50,Color.Transparent);
        using var stream = new MemoryStream();
        image.Save(stream,System.Drawing.Imaging.ImageFormat.Png);
        stream.Position=0;
        var data = new DataObject();
        data.SetImage(image);
        data.SetData("PNG", false, stream);
        Clipboard.SetDataObject(data,true);
        await Until(()=>history.Records.Any(x=>x.Width==801),"读取 PNG");
        var original = history.Records.Single(x=>x.Width==801);
        using (var check = new Bitmap(Path.Combine(history.ImageDirectory,original.Id+".png")))
            Assert(check.GetPixel(350,50).A == 0 && check.GetPixel(0,0).ToArgb()==Color.Black.ToArgb(),"原图透明度和边缘");
        ShowPanel(source,original.Id);
        await WaitForUi("document.querySelector('.picture img')?.style.transform.includes('translate')","预览识别黑条");
        await WaitForUi("document.querySelector('.picture img').naturalWidth===801","源图尺寸");
        await VerifyStableRail();
        await WaitForUi("document.querySelectorAll('.meta').length===1","快速切换详情");
        ShowPanel(source,original.Id);
        await WaitForUi("document.querySelector('.picture img')?.naturalWidth===801","切回原图");
        if (Environment.GetEnvironmentVariable("CLIPBOARD_VERIFY_CAPTURE") == "1")
        {
            using var surface = new Form
            {
                FormBorderStyle=FormBorderStyle.None,
                ShowInTaskbar=false,
                StartPosition=FormStartPosition.Manual,
                Bounds=Rectangle.Inflate(PanelBounds,14,14),
                BackColor=Color.FromArgb(227,218,201)
            };
            surface.Paint += (_,e) =>
            {
                using var brush = new SolidBrush(Color.FromArgb(69,90,97));
                e.Graphics.FillEllipse(brush,-surface.Width/3,surface.Height/2,surface.Width*2,surface.Height);
            };
            surface.Show();
            surface.Bounds=Rectangle.Inflate(PanelBounds,14,14);
            ShowPanel(surface.Handle,original.Id);
            await Task.Delay(350);
            foreach (var mode in new[]{"light","dark"})
            {
                await web.CoreWebView2.CallDevToolsProtocolMethodAsync("Emulation.setEmulatedMedia",
                    JsonSerializer.Serialize(new { features = new[]{new{name="prefers-color-scheme",value=mode}} }));
                await WaitForUi($"matchMedia('(prefers-color-scheme:{mode})').matches","桌面配色");
                await Task.Delay(200);
                Assert(DesktopKeys.GetForegroundWindow()==Handle && surface.Bounds.Contains(PanelBounds),"测试底板覆盖窗口");
                using var capture = new Bitmap(Width,PanelHeight);
                using var g = Graphics.FromImage(capture);
                g.CopyFromScreen(PanelBounds.Location,Point.Empty,PanelBounds.Size);
                capture.Save(Path.Combine(root,"window-"+mode+".png"),System.Drawing.Imaging.ImageFormat.Png);
                double r = 31*DeviceDpi/96d;
                for(int y=0;y<r;y++)
                for(int x=0;x<r;x++)
                {
                    if ((r-x-.5)*(r-x-.5)+(r-y-.5)*(r-y-.5)<=r*r) continue;
                    foreach (int px in new[]{x,Width-1-x})
                    foreach (int py in new[]{y,PanelHeight-1-y})
                    {
                        var expected = py < PanelHeight/2 ? surface.BackColor : Color.FromArgb(69,90,97);
                        var actual = capture.GetPixel(px,py);
                        Assert(Math.Abs(actual.R-expected.R)+Math.Abs(actual.G-expected.G)+Math.Abs(actual.B-expected.B)<6,$"桌面圆弧外侧 {mode} ({px},{py}) {actual}");
                    }
                }
            }
            using var screenshot = File.Create(Path.Combine(root,"image.png"));
            await web.CoreWebView2.CapturePreviewAsync(Microsoft.Web.WebView2.Core.CoreWebView2CapturePreviewImageFormat.Png,screenshot);
        }
    }

    private async Task VerifyStableRail()
    {
        var stable = await web.ExecuteScriptAsync("""
            (() => {
              const measure=()=>JSON.stringify([
                document.querySelector('article').offsetHeight,
                document.querySelector('.rail').offsetHeight,
                ...Array.from(document.querySelectorAll('.node'),b=>b.offsetTop)]);
              const first=measure();
              const colors=new Set(Array.from(document.querySelectorAll('.node'),b=>getComputedStyle(b,'::before').backgroundColor));
              if(colors.size<2 || [...colors].some(c=>new Set(c.match(/\d+/g)).size!==1))return [...colors];
              for(let i=0;i<35;i++){
                const rows=document.querySelectorAll('.summary');
                rows[i%rows.length].click();
                const main=document.querySelector('main');
                if(measure()!==first || main.scrollHeight>main.clientHeight+1)return {i,first,now:measure(),height:main.clientHeight,scroll:main.scrollHeight,rows:Array.from(main.children,r=>r.offsetHeight)};
              }
              return true;
            })()
            """);
        Assert(stable=="true","图片和文字连续切换时轨道高度与圆点位置固定 "+stable);
    }

    private async Task WaitForUi(string condition, string name)
    {
        for (int i = 0; i < 45; i++)
        {
            if (await web.ExecuteScriptAsync($"Boolean({condition})") == "true") return;
            await Task.Delay(60);
        }
        string ui = await web.ExecuteScriptAsync("JSON.stringify({selected:document.querySelector('.summary[aria-pressed=true]')?.textContent,imageWidth:document.querySelector('.detail img')?.naturalWidth,rows:document.querySelectorAll('.row').length})");
        throw new InvalidOperationException(name+" "+ui);
    }
    private static async Task Until(Func<bool> check, string name)
    {
        for (int i = 0; i < 45 && !check(); i++) await Task.Delay(60);
        Assert(check(), name);
    }
    private static void Assert(bool check, string name)
    {
        if (!check) throw new InvalidOperationException(name);
    }
    private void FinishVerification(string message)
    {
        File.WriteAllText(Path.Combine(AppContext.BaseDirectory, "verify-result.txt"), message);
        exiting = true;
        Close();
    }
    [DllImport("ole32")] private static extern int OleGetClipboard(out System.Runtime.InteropServices.ComTypes.IDataObject? data);
    [DllImport("ole32")] private static extern int OleSetClipboard(System.Runtime.InteropServices.ComTypes.IDataObject? data);
    [DllImport("ole32")] private static extern int OleFlushClipboard();
}
