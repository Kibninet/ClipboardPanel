using System.Diagnostics;
using System.Net.Http.Json;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;
using Microsoft.Win32;

namespace ClipboardPanel;

internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        ApplicationConfiguration.Initialize();
        bool verify = args.Contains("--verify") || args.Contains("--verify-ui");
        using var mutex = new Mutex(true, @"Local\ClipboardPanel", out bool first);
        if (!first && !verify) return;
        string root = verify ? Path.Combine(Path.GetTempPath(), "ClipboardPanel-" + Guid.NewGuid())
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ClipboardPanel");
        try { Application.Run(new PanelWindow(root, args.Contains("--background"), verify, args.Contains("--verify-ui"))); }
        catch (Exception ex)
        {
            if (verify) File.WriteAllText(Path.Combine(AppContext.BaseDirectory, "verify-result.txt"), ex.ToString());
            else MessageBox.Show(ex.Message, "剪贴板", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }
}

internal sealed partial class PanelWindow : Form
{
    private const string AppUrl = "https://clipboard-panel.local/index.html";
    private const string RunName = "ClipboardPanel";
    private const string RunPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private static readonly JsonSerializerOptions WebJson = new(JsonSerializerDefaults.Web);
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(15) };
    private readonly ClipboardHistory history;
    private WebView2 web = CreateView();
    private static WebView2 CreateView() => new() { Dock = DockStyle.Fill, DefaultBackgroundColor = Color.Transparent };
    private bool rebuilding;
    private bool hasLoaded;
    private bool pasting;
    private long focusLostAt;
    private long shownAt;
    private int recoveryCount;
    private readonly NotifyIcon tray;
    private readonly string root;
    private readonly bool verify;
    private readonly bool verifyUi;
    private readonly bool startHidden;
    private DesktopKeys? shortcuts;
    private nint target;
    private uint? observed;
    private Clip? lastCapture;
    private bool paused;
    private bool ready;
    private bool exiting;
    private bool requireManualPaste;
    private int headPadding;
    private string query = "";
    private (long Revision,string Query,DateTime Day)? sentRecords;
    private int invocation;
    private uint readingSequence;
    private Task<Clip?>? reading;
    private int followCapture;
    private bool passive;
    private readonly System.Windows.Forms.Timer focusWatch = new() { Interval = 100 };

    public PanelWindow(string root, bool startHidden, bool verify, bool verifyUi)
    {
        this.root = root;
        this.startHidden = startHidden;
        this.verify = verify;
        this.verifyUi = verifyUi;
        if (verifyUi) Opacity = 0;
        target = DesktopKeys.GetForegroundWindow();
        history = new ClipboardHistory(root);
        settings=ReadSettings();
        folded=resident;
        fade.Tick+=(_,_)=>StepFade();
        AutoScaleMode = AutoScaleMode.Dpi;
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.Manual;
        Size = new Size(408, 370);
        Location = settings.Anchor ?? Cursor.Position;
        LocationChanged+=(_,_)=>UpdateCalendarPlacement();
        Text = "剪贴板";
        BackColor = SystemColors.Window;
        Controls.Add(web);
        var menu = new ContextMenuStrip();
        menu.Items.Add("打开剪贴板", null, (_, _) => ShowPanel(DesktopKeys.GetForegroundWindow()));
        var pause = new ToolStripMenuItem("暂停监听") { CheckOnClick = true };
        pause.CheckedChanged += (_, _) =>
        {
            paused = pause.Checked;
            observed = null;
            lastCapture = null;
            if (paused) Hide();
            else if (resident) ShowResident();
        };
        menu.Items.Add(pause);
        menu.Items.Add("重置大小和位置",null,(_,_)=>ResetGeometry());
        var startup = new ToolStripMenuItem("登录时自动启动") { CheckOnClick = true };
        if (!verify)
        {
            bool initialized = File.Exists(Path.Combine(root, "startup-initialized"));
            if (!initialized) { SetStartup(true); File.WriteAllText(Path.Combine(root, "startup-initialized"), "1"); }
            startup.Checked = IsStartupEnabled();
            startup.CheckedChanged += (_, _) => SetStartup(startup.Checked);
            menu.Items.Add(startup);
        }
        menu.Items.Add("清理未收藏历史", null, (_, _) =>
        {
            if (MessageBox.Show("清理未收藏的剪贴记录？", Text, MessageBoxButtons.OKCancel) == DialogResult.OK)
            { history.ClearUnbookmarked(); lastCapture = null; SendState(); }
        });
        menu.Items.Add("退出", null, (_, _) => { exiting = true; Close(); });
        Icon = System.Drawing.Icon.ExtractIcon(Application.ExecutablePath, 0, SystemInformation.SmallIconSize.Width)
            ?? System.Drawing.Icon.ExtractAssociatedIcon(Application.ExecutablePath);
        tray = new NotifyIcon { Icon = Icon, Text = Text, ContextMenuStrip = menu, Visible = !verify };
        tray.DoubleClick += (_, _) => ShowPanel(DesktopKeys.GetForegroundWindow());
        Shown += async (_, _) => await Initialize();
        focusWatch.Tick += (_, _) =>
        {
            nint foreground = DesktopKeys.GetForegroundWindow();
            long now = Environment.TickCount64;
            if (verifyUi || !Visible || !ready || pinned || folded || drag!=null || requireManualPaste || foreground == 0 || IsPanel(foreground)
                || (passive && foreground == target) || now - shownAt < 200)
                focusLostAt = 0;
            else if (focusLostAt == 0) focusLostAt = now;
            else if (now - focusLostAt >= 120) Fold();
        };
        VisibleChanged += (_, _) =>
        {
            if (exiting || Disposing) return;
            focusWatch.Enabled=Visible;
            if (!Visible && passive)
            {
                passive=false;
                if (!pinned && !resident) TopMost=false;
            }
        };
    }

    private async Task Initialize()
    {
        Hide();
        try
        {
            Width = LogicalToDeviceUnits(settings.Width);
            UpdateFade(true);
            DpiChanged += (_, e) => BeginInvoke(() =>
            {
                Width = LogicalToDeviceUnits(settings.Width);
                if (ready) { SendSettings(); Send("layout",new { }); }
            });
            SystemEvents.UserPreferenceChanged += ThemeChanged;
            await LoadView();
            if (verifyUi) return;
            if (!DesktopKeys.AddClipboardFormatListener(Handle)) throw new InvalidOperationException("无法监听剪贴板。");
            shortcuts = new DesktopKeys(QueueShortcut,QueuePanelKey);
        }
        catch (Exception ex)
        {
            if (verify) FinishVerification(ex.ToString());
            else { MessageBox.Show("剪贴板初始化失败。\n" + ex.Message, Text); exiting = true; Close(); }
        }
    }

    private async Task LoadView()
    {
        var environment = await CoreWebView2Environment.CreateAsync(userDataFolder: Path.Combine(root, "webview"));
        if (exiting) return;
        await web.EnsureCoreWebView2Async(environment);
        if (exiting) return;
        var core = web.CoreWebView2;
        ApplyAppearance();
        core.SetVirtualHostNameToFolderMapping("clipboard-panel.local", Path.Combine(AppContext.BaseDirectory, "ui"), CoreWebView2HostResourceAccessKind.DenyCors);
        core.SetVirtualHostNameToFolderMapping("clip-images.local", history.ImageDirectory, CoreWebView2HostResourceAccessKind.Allow);
        core.Settings.AreDefaultContextMenusEnabled = false;
        core.Settings.AreDevToolsEnabled = verify;
        core.Settings.AreBrowserAcceleratorKeysEnabled = false;
        core.Settings.IsZoomControlEnabled = false;
        core.NavigationStarting += (_, e) => e.Cancel = e.Uri != AppUrl;
        core.NewWindowRequested += (_, e) => e.Handled = true;
        core.WebMessageReceived += OnMessage;
        core.ProcessFailed += (_, e) =>
        {
            if (e.ProcessFailedKind is CoreWebView2ProcessFailedKind.BrowserProcessExited or
                CoreWebView2ProcessFailedKind.RenderProcessExited or CoreWebView2ProcessFailedKind.RenderProcessUnresponsive)
                ScheduleRecovery(e.ProcessFailedKind.ToString());
        };
        core.Navigate(AppUrl);
    }

    private void ScheduleRecovery(string reason)
    {
        if (rebuilding || exiting || IsDisposed || !IsHandleCreated) return;
        ready = false;
        rebuilding = true;
        sentRecords = null;
        BeginInvoke(async () =>
        {
            if (exiting) return;
            LogProblem(reason);
            for (int attempt = 0; attempt < 3 && !exiting; attempt++)
            {
                try
                {
                    Controls.Remove(web);
                    web.Dispose();
                    web = CreateView();
                    Controls.Add(web);
                    await LoadView();
                    for (int i = 0; i < 80 && !ready && !exiting; i++) await Task.Delay(100);
                    if (ready) { rebuilding=false; recoveryCount++; return; }
                }
                catch (Exception ex) { LogProblem("view-recovery",ex); }
                await Task.Delay(400);
            }
            rebuilding = false;
            if (!exiting) { Hide(); tray.ShowBalloonTip(4000,Text,"界面恢复失败。双击托盘图标重试。",ToolTipIcon.Warning); }
        });
    }

    private void LogProblem(string operation,Exception? error=null)
    {
        try
        {
            var path = Path.Combine(root,"diagnostics.log");
            if (File.Exists(path) && new FileInfo(path).Length > 256_000) File.Move(path,path+".old",true);
            File.AppendAllText(path,$"{DateTimeOffset.Now:O} {operation} {error?.GetType().Name} {error?.HResult:X} {error?.StackTrace}\n");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    private bool QueueShortcut(nint source)
    {
        if (!ready || paused || exiting || source == 0 || IsPanel(source)) return false;
        if (resident)
        {
            uint sequence=DesktopKeys.GetClipboardSequenceNumber();
            BeginInvoke(async () =>
            {
                if (paused || exiting || !resident || sequence!=DesktopKeys.GetClipboardSequenceNumber()) return;
                try
                {
                    var clip=await CaptureClipboard();
                    if (clip!=null && !paused && !exiting && resident && sequence==observed)
                    {
                        history.RecordPaste(clip);
                        if (!folded) SendState();
                    }
                }
                catch(Exception ex) { LogProblem("native-paste",ex); }
            });
            return false;
        }
        BeginInvoke(async () =>
        {
            if (exiting || paused || resident || !ready || DesktopKeys.GetForegroundWindow() != source) return;
            int request = ++invocation;
            try
            {
                bool cached = observed == DesktopKeys.GetClipboardSequenceNumber();
                followCapture = cached ? 0 : request;
                ShowPanel(source, cached ? lastCapture?.Id : null, !cached || lastCapture is null, withoutFocus: true);
                if (!cached) await CaptureClipboard();
            }
            catch (Exception) { Tell("操作失败，请重试。"); }
        });
        return true;
    }

    private bool IsPanel(nint hwnd) => hwnd == Handle || DesktopKeys.IsChild(Handle, hwnd);
    protected override bool ShowWithoutActivation => passive || folded || verifyUi;
    private bool QueuePanelKey(nint source,uint key)
    {
        if (!ready || paused || resident || !passive || !Visible || source != target) return false;
        BeginInvoke(() => { if (passive && Visible && target == source) Send("panel-key",new { key }); });
        return true;
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == 0x21 && passive) { m.Result = 3; return; } // MA_NOACTIVATE
        if (m.Msg == 0x031D && !exiting && !paused && shortcuts is not null)
        {
            BeginInvoke(async () =>
            {
                try { await CaptureClipboard(); }
                catch (Exception) { Tell("无法保存这条剪贴记录。"); }
            });
        }
        base.WndProc(ref m);
    }

    private Task<Clip?> CaptureClipboard()
    {
        uint sequence = DesktopKeys.GetClipboardSequenceNumber();
        if (sequence == observed) return Task.FromResult(lastCapture);
        if (readingSequence == sequence && reading is { IsCompleted: false }) return reading;
        readingSequence = sequence;
        return reading = ReadSequence(sequence);
    }

    private async Task<Clip?> ReadSequence(uint sequence)
    {
        using var next = await history.ReadOnSta(sequence);
        if (paused || exiting) return null;
        if (DesktopKeys.GetClipboardSequenceNumber() != sequence) return await CaptureClipboard();
        lastCapture = history.Accept(next);
        observed = sequence;
        if (Visible && !folded)
        {
            SendState(copied: followCapture == invocation && followCapture != 0 ? lastCapture?.Id : null);
            followCapture = 0;
        }
        return lastCapture;
    }

    private void ShowPanel(nint source, string? copied = null, bool nativeClipboard = false, bool withoutFocus = false)
    {
        if (!ready) { if (hasLoaded) ScheduleRecovery("tray-retry"); return; }
        if (resident) Expand();
        shownAt = Environment.TickCount64;
        focusLostAt = 0;
        if (!IsPanel(source)) target = source;
        passive = withoutFocus;
        SendState(true, copied, nativeClipboard);
        if (!Visible)
        {
            var cursor = settings.Anchor ?? Cursor.Position;
            var area = Screen.FromPoint(cursor).WorkingArea;
            int bottom = Math.Max(area.Top,area.Bottom-PanelHeight);
            int top = Math.Min(bottom,area.Top + LogicalToDeviceUnits(135));
            Location = settings.Anchor.HasValue
                ? new Point(Math.Clamp(cursor.X,area.Left,Math.Max(area.Left,area.Right-Width)),Math.Clamp(cursor.Y,area.Top,bottom)-headPadding)
                : new Point(Math.Clamp(cursor.X - LogicalToDeviceUnits(116), area.Left, Math.Max(area.Left, area.Right - Width)),
                    Math.Clamp(cursor.Y - LogicalToDeviceUnits(32), top, bottom)-headPadding);
            Show();
        }
        TopMost=passive || pinned || resident;
        if (!passive) ActivatePanel();
    }
    private void ActivatePanel()
    {
        passive=false;
        if (verifyUi) return;
        if (!pinned && !resident) TopMost=false;
        DesktopKeys.FocusWindow(Handle);
        web.Focus();
    }

    private void Send(string type, object data)
    {
        if (!ready || exiting || web.IsDisposed) return;
        try { web.CoreWebView2.PostWebMessageAsJson(JsonSerializer.Serialize(new { type, data }, WebJson)); }
        catch (Exception ex) when (ex is InvalidOperationException or COMException) { ScheduleRecovery("web-message"); }
    }
    private void Tell(string text) => Send("status", new { text });

    private void SendState(bool open = false, string? copied = null, bool nativeClipboard = false)
    {
        if (open) query = "";
        var signature = (history.Revision,query,DateTime.Today);
        if (signature == sentRecords)
        {
            Send("state",new { open,copied,nativeClipboard,pinned,passive,query });
            return;
        }
        var list = history.Records.OrderByDescending(x => x.Copied).Select(c =>
        {
            var stats = ClipboardHistory.Stats(c);
            string title = c.Kind == "IMG" ? $"{c.Width} × {c.Height}" : c.Text[..Math.Min(100,c.Text.Length)].Trim().Split('\n',2)[0];
            return new { c.Id, c.Kind, title = title[..Math.Min(title.Length, 100)], c.Saved, c.Copied,
                c.LastUsed, uses = stats.Count, days = stats.Days, c.Width, c.Height,
                matches = query.Length == 0 || c.Text.Contains(query, StringComparison.OrdinalIgnoreCase)
                    || (c.Kind == "IMG" && ("图片 " + title).Contains(query, StringComparison.OrdinalIgnoreCase)) };
        });
        Send("state", new { records = list, open, copied, nativeClipboard, pinned, passive, query });
        sentRecords = signature;
    }

    private async void OnMessage(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        try
        {
            if (exiting || e.Source != AppUrl || !ReferenceEquals(sender,web.CoreWebView2)) return;
            using var doc = JsonDocument.Parse(e.WebMessageAsJson);
            var msg = doc.RootElement;
            string? Read(string name) => msg.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
            var id = Read("id");
            var clip = history.Get(id);
            var text = Read("text") ?? "";
            switch (Read("type"))
            {
                case "interact": followCapture = 0; break;
                case "activate": Expand(); ActivatePanel(); break;
                case "drag": HandleDrag(msg); break;
                case "hover": pointerOver=msg.GetProperty("over").GetBoolean(); UpdateFade(); break;
                case "theme":
                    if (Read("theme") is string theme && theme is "system" or "light" or "dark")
                    {
                        settings.Theme=theme;
                        ApplyAppearance();
                        SendSettings();
                        SaveSettings();
                    }
                    break;
                case "ready":
                    ready = true;
                    calendarDown=null;
                    SendSettings(true);
                    if (hasLoaded) { sentRecords = null; SendState(!folded,lastCapture?.Id); break; }
                    hasLoaded = true;
                    if (verifyUi) BeginInvoke(async () => await VerifyLayout());
                    else if (verify) BeginInvoke(async () => await Verify());
                    else if (resident) ShowResident();
                    else if (!startHidden || pinned)
                    {
                        ShowPanel(startHidden ? 0 : target,withoutFocus:startHidden);
                        if (startHidden) passive=false;
                    }
                    break;
                case "details":
                    if (clip is not null) Send("details", new { clip.Id, clip.Text });
                    break;
                case "bookmark":
                    if (clip is not null) { history.ToggleBookmark(clip); SendState(); }
                    break;
                case "pin": SwitchMode(); break;
                case "close": Fold(); break;
                case "filter":
                    query = text.Trim()[..Math.Min(text.Trim().Length, 500)];
                    SendState();
                    break;
                case "size":
                    await LayoutGlass(msg);
                    if (showWhenFolded && folded && !paused && PanelHeight<=LogicalToDeviceUnits(52))
                    {
                        showWhenFolded=false;
                        Show();
                    }
                    break;
                case "paste":
                    if (text.Length is > 0 and <= ClipboardHistory.MaxText) clip = ClipboardHistory.TextClip(text);
                    if (clip is not null) await Paste(clip);
                    break;
                case "paste-current": await Paste(null); break;
                case "search":
                    if (!string.IsNullOrWhiteSpace(text)) OpenBrowser("https://www.bing.com/search?q=" + Uri.EscapeDataString(text[..Math.Min(text.Length, 1800)]));
                    break;
                case "translate-web":
                    if (!string.IsNullOrWhiteSpace(text)) OpenBrowser("https://translate.google.com/?sl=auto&tl=" + TargetLanguage(text, "zh-CN") + "&text=" + Uri.EscapeDataString(text[..Math.Min(text.Length, 3500)]) + "&op=translate");
                    break;
                case "translate": await Translate(text, Read("request")); break;
            }
        }
        catch (Exception ex) { LogProblem("action",ex); Tell("操作失败，请重试。"); }
    }

    private async Task Paste(Clip? clip)
    {
        if (pasting || !Visible) return;
        pasting = true;
        try { await PasteOnce(clip); }
        finally { pasting = false; }
    }

    private async Task PasteOnce(Clip? clip)
    {
        int request = invocation;
        if (clip is not null)
        {
            history.WriteClipboard(clip);
            observed = DesktopKeys.GetClipboardSequenceNumber();
            lastCapture = clip;
        }
        if (resident) { Fold(); return; }
        if (target == 0 || !DesktopKeys.IsWindow(target) || IsPanel(target))
        {
            Tell("已复制，切回目标窗口后按右键粘贴。");
            return;
        }
        nint destination=target;
        if (pinned) passive=false;
        else Hide();
        if (DesktopKeys.GetForegroundWindow()!=destination) DesktopKeys.FocusWindow(destination);
        for (int i = 0; i < 30 && (DesktopKeys.GetForegroundWindow() != destination || DesktopKeys.Down(0x11)); i++)
            await Task.Delay(15);
        if (exiting || invocation != request) return;
        if (DesktopKeys.GetForegroundWindow() == destination && !DesktopKeys.Down(0x11) && DesktopKeys.SendChord(0x56))
        {
            if (clip is not null) history.RecordPaste(clip);
            return;
        }
        requireManualPaste = true;
        try { Show(); Tell("已复制。目标窗口未接收粘贴，请在目标位置用右键粘贴。"); }
        finally { requireManualPaste = false; }
    }

    private static void OpenBrowser(string url) => Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });

    private static string TargetLanguage(string text, string chinese) => Han().IsMatch(text) ? "en" : chinese;
    [GeneratedRegex(@"\p{IsCJKUnifiedIdeographs}")] private static partial Regex Han();

    private async Task Translate(string text, string? request)
    {
        if (string.IsNullOrWhiteSpace(text)) return;
        if (text.Length > 5000) { Send("translation", new { request, error = "请选择 5,000 字以内的文本。" }); return; }
        var key = Environment.GetEnvironmentVariable("CLIPBOARD_TRANSLATOR_KEY");
        if (string.IsNullOrWhiteSpace(key)) { Send("translation", new { request, web = true }); return; }
        try
        {
            using var msg = new HttpRequestMessage(HttpMethod.Post,
                "https://api.cognitive.microsofttranslator.com/translate?api-version=3.0&to=" + TargetLanguage(text, "zh-Hans"))
                { Content = JsonContent.Create(new[] { new { Text = text } }) };
            msg.Headers.Add("Ocp-Apim-Subscription-Key", key);
            var region = Environment.GetEnvironmentVariable("CLIPBOARD_TRANSLATOR_REGION");
            if (!string.IsNullOrWhiteSpace(region)) msg.Headers.Add("Ocp-Apim-Subscription-Region", region);
            using var response = await Http.SendAsync(msg);
            response.EnsureSuccessStatusCode();
            using var body = JsonDocument.Parse(await response.Content.ReadAsStreamAsync());
            var translation = body.RootElement[0].GetProperty("translations")[0].GetProperty("text").GetString();
            Send("translation", new { request, text = translation });
        }
        catch (Exception) { Send("translation", new { request, error = "翻译服务暂时不可用。", web = true }); }
    }

    private static bool IsStartupEnabled()
    {
        using var key = Registry.CurrentUser.OpenSubKey(RunPath);
        return key?.GetValue(RunName) is not null;
    }
    private static void SetStartup(bool enabled)
    {
        using var key = Registry.CurrentUser.CreateSubKey(RunPath);
        if (enabled) key.SetValue(RunName, $"\"{Application.ExecutablePath}\" --background");
        else key.DeleteValue(RunName, false);
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (!exiting && e.CloseReason == CloseReason.UserClosing) { e.Cancel = true; Fold(); return; }
        exiting = true;
        ready = false;
        shortcuts?.Dispose();
        focusWatch.Dispose();
        fade.Dispose();
        SystemEvents.UserPreferenceChanged -= ThemeChanged;
        try { history.Flush(); }
        catch (Exception ex) { LogProblem("save",ex); }
        DesktopKeys.RemoveClipboardFormatListener(Handle);
        tray.Dispose();
        base.OnFormClosing(e);
    }
}
