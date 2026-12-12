using System.Runtime.InteropServices;
using System.Windows.Threading;
using TidyDeck.Services;
using TidyDeck.Shell;

namespace TidyDeck.Boxes;

/// <summary>
/// Notices double-clicks anywhere (a low-level mouse hook on a thread of its own, so the mouse never waits on TidyDeck's window) and
/// hands their spot to the UI thread, which decides whether it was on an empty part of the desktop.
/// </summary>
internal sealed class MouseHook : IDisposable
{
    private readonly Dispatcher _ui;
    private readonly Action<POINT> _doubleClick;
    private Thread? _thread;
    private uint _threadId;
    private IntPtr _hook;
    private Native.HookProc? _proc;   // kept alive while hooked
    private uint _lastTime;
    private POINT _lastPoint;

    public MouseHook(Dispatcher ui, Action<POINT> doubleClick)
    {
        _ui = ui;
        _doubleClick = doubleClick;
    }

    public void Start()
    {
        if (_thread is not null) return;
        using var ready = new ManualResetEventSlim();
        _thread = new Thread(() =>
        {
            _threadId = Native.GetCurrentThreadId();
            _proc = Proc;
            _hook = Native.SetWindowsHookExW(14 /* WH_MOUSE_LL */, _proc, Native.GetModuleHandleW(null), 0);
            if (_hook == IntPtr.Zero) Log.Write($"Mouse hook failed: {Marshal.GetLastWin32Error()}");
            ready.Set();
            while (Native.GetMessageW(out var msg, IntPtr.Zero, 0, 0) > 0) { }
            if (_hook != IntPtr.Zero) Native.UnhookWindowsHookEx(_hook);
            _hook = IntPtr.Zero;
        })
        { IsBackground = true, Name = "TidyDeck mouse" };
        _thread.Start();
        ready.Wait(2000);
    }

    private IntPtr Proc(int code, IntPtr w, IntPtr l)
    {
        if (code >= 0 && w == 0x0201 /* WM_LBUTTONDOWN */)
        {
            var data = Marshal.PtrToStructure<Native.MSLLHOOKSTRUCT>(l);
            var within = data.time - _lastTime <= Native.GetDoubleClickTime()
                         && Math.Abs(data.pt.X - _lastPoint.X) <= Native.GetSystemMetrics(36 /* SM_CXDOUBLECLK */) / 2 + 1
                         && Math.Abs(data.pt.Y - _lastPoint.Y) <= Native.GetSystemMetrics(37 /* SM_CYDOUBLECLK */) / 2 + 1;
            if (within)
            {
                _lastTime = 0;   // a third click starts over
                var at = data.pt;
                _ui.BeginInvoke(() => _doubleClick(at));
            }
            else
            {
                _lastTime = data.time;
                _lastPoint = data.pt;
            }
        }
        return Native.CallNextHookEx(_hook, code, w, l);
    }

    public void Dispose()
    {
        if (_thread is null) return;
        Native.PostThreadMessageW(_threadId, 0x0012 /* WM_QUIT */, IntPtr.Zero, IntPtr.Zero);
        _thread.Join(1000);
        _thread = null;
    }
}
