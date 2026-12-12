using System.ComponentModel;
using System.Runtime.InteropServices;

namespace ClipboardPanel;

internal sealed class DesktopKeys : IDisposable
{
    private const uint InjectedByPanel = 0x43504E4C;
    private readonly Hook callback;
    private readonly nint handle;
    private bool pasteHeld;
    internal static bool PasteGesture(uint key, bool control, bool shift, bool alt, bool windows) =>
        key == 0x56 && control && !shift && !alt && !windows;

    public DesktopKeys(Func<nint, bool> shortcut, Func<nint,uint,bool> panelKey)
    {
        callback = (code, message, info) =>
        {
            if (code < 0) return CallNextHookEx(0, code, message, info);
            var k = Marshal.PtrToStructure<KeyEvent>(info);
            if (k.Extra == InjectedByPanel)
                return CallNextHookEx(0, code, message, info);
            bool up = message is 0x101 or 0x105;
            if (k.Key is 0x0D or 0x1B or 0x21 or 0x22 or 0x26 or 0x28)
            {
                if (up && capturedKeys.Remove(k.Key)) return 1;
                if (capturedKeys.Contains(k.Key)) return 1;
                if (message == 0x100 && !Down(0x11) && !Down(0x10) && !Down(0x12)
                    && panelKey(GetForegroundWindow(),k.Key))
                {
                    capturedKeys.Add(k.Key);
                    return 1;
                }
            }
            if (k.Key != 0x56) return CallNextHookEx(0,code,message,info);
            if (up)
            {
                if (pasteHeld) { pasteHeld = false; return 1; }
            }
            else if (pasteHeld) return 1;
            else if (message == 0x100 && PasteGesture(k.Key,Down(0x11),Down(0x10),Down(0x12),Down(0x5B)||Down(0x5C)))
            {
                if (shortcut(GetForegroundWindow())) { pasteHeld = true; return 1; }
            }
            return CallNextHookEx(0, code, message, info);
        };
        handle = SetWindowsHookEx(13, callback, GetModuleHandle(null), 0);
        if (handle == 0) throw new Win32Exception();
    }
    private readonly HashSet<uint> capturedKeys = [];

    public void Dispose() => UnhookWindowsHookEx(handle);
    public static bool Down(int key) => (GetAsyncKeyState(key) & 0x8000) != 0;

    public static bool FocusWindow(nint window)
    {
        if (GetForegroundWindow() == window || SetForegroundWindow(window)) return true;
        nint currentWindow = GetForegroundWindow();
        if (currentWindow == 0) return false;
        uint current = GetCurrentThreadId(), foreground = GetWindowThreadProcessId(currentWindow, out _);
        if (current == foreground || !AttachThreadInput(current, foreground, true)) return false;
        try { return SetForegroundWindow(window); }
        finally { AttachThreadInput(current, foreground, false); }
    }

    public static void RaiseWithoutFocus(nint window) => SetWindowPos(window,-1,0,0,0,0,0x0013);
    public static void RemoveTemporaryTopmost(nint window) => SetWindowPos(window,-2,0,0,0,0,0x0013);

    public static bool SendChord(ushort key, bool skipPanel = true, bool control = true)
    {
        Input Key(ushort vk, uint flags) => new()
        {
            Type = 1,
            Data = new InputData { Keyboard = new KeyboardInput { Key = vk, Flags = flags, Extra = skipPanel ? InjectedByPanel : 0 } }
        };
        var events = control ? new[] { Key(0xA2, 0), Key(key, 0), Key(key, 2), Key(0xA2, 2) }
            : new[] { Key(key,0),Key(key,2) };
        return SendInput((uint)events.Length, events, Marshal.SizeOf<Input>()) == events.Length;
    }

    private delegate nint Hook(int code, nint message, nint info);
    [StructLayout(LayoutKind.Sequential)] private struct KeyEvent { public uint Key, Scan, Flags, Time; public nuint Extra; }
    [StructLayout(LayoutKind.Sequential)] private struct Input { public uint Type; public InputData Data; }
    [StructLayout(LayoutKind.Explicit)] private struct InputData
    {
        [FieldOffset(0)] public KeyboardInput Keyboard;
        [FieldOffset(0)] public MouseInput Mouse;
    }
    [StructLayout(LayoutKind.Sequential)] private struct KeyboardInput { public ushort Key, Scan; public uint Flags, Time; public nuint Extra; }
    [StructLayout(LayoutKind.Sequential)] private struct MouseInput { public int X, Y; public uint Data, Flags, Time; public nuint Extra; }
    [DllImport("user32", SetLastError = true)] private static extern nint SetWindowsHookEx(int id, Hook callback, nint module, uint thread);
    [DllImport("user32")] private static extern bool UnhookWindowsHookEx(nint hook);
    [DllImport("user32")] private static extern nint CallNextHookEx(nint hook, int code, nint message, nint info);
    [DllImport("kernel32", CharSet = CharSet.Unicode)] private static extern nint GetModuleHandle(string? name);
    [DllImport("user32")] private static extern short GetAsyncKeyState(int key);
    [DllImport("user32")] private static extern uint SendInput(uint count, Input[] input, int size);
    [DllImport("user32")] internal static extern bool SetForegroundWindow(nint window);
    [DllImport("user32")] private static extern bool SetWindowPos(nint window,nint after,int x,int y,int width,int height,uint flags);
    [DllImport("user32")] private static extern bool AttachThreadInput(uint source, uint target, bool attach);
    [DllImport("user32")] private static extern uint GetWindowThreadProcessId(nint window, out uint process);
    [DllImport("kernel32")] private static extern uint GetCurrentThreadId();
    [DllImport("user32")] internal static extern nint GetForegroundWindow();
    [DllImport("user32")] internal static extern bool IsWindow(nint window);
    [DllImport("user32")] internal static extern bool IsChild(nint window, nint child);
    [DllImport("user32")] internal static extern uint GetClipboardSequenceNumber();
    [DllImport("user32", SetLastError = true)] internal static extern bool AddClipboardFormatListener(nint window);
    [DllImport("user32")] internal static extern bool RemoveClipboardFormatListener(nint window);
    [DllImport("dwmapi")] internal static extern int DwmSetWindowAttribute(nint window, int attribute, ref int value, int size);
}
