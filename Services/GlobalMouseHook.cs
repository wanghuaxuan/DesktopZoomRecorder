using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using DesktopZoomRecorder.Interop;
using DesktopZoomRecorder.Models;

namespace DesktopZoomRecorder.Services;

public sealed class GlobalMouseHook : IDisposable
{
    private NativeMethods.LowLevelMouseProc? _callback;
    private IntPtr _hookHandle;

    public event Action<MouseClickInfo>? LeftButtonDown;
    public event Func<MouseClickInfo, bool>? PreviewLeftButtonDown;

    public void Start()
    {
        if (_hookHandle != IntPtr.Zero)
        {
            return;
        }

        _callback = HookCallback;
        using var process = Process.GetCurrentProcess();
        using var module = process.MainModule;
        var moduleHandle = NativeMethods.GetModuleHandle(module?.ModuleName);
        _hookHandle = NativeMethods.SetWindowsHookEx(NativeMethods.WhMouseLl, _callback, moduleHandle, 0);

        if (_hookHandle == IntPtr.Zero)
        {
            throw new Win32Exception(Marshal.GetLastWin32Error(), "无法安装全局鼠标钩子。");
        }
    }

    public void Stop()
    {
        if (_hookHandle == IntPtr.Zero)
        {
            return;
        }

        NativeMethods.UnhookWindowsHookEx(_hookHandle);
        _hookHandle = IntPtr.Zero;
        _callback = null;
    }

    public void Dispose()
    {
        Stop();
        GC.SuppressFinalize(this);
    }

    private IntPtr HookCallback(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode >= 0 && wParam == (IntPtr)NativeMethods.WmLButtonDown)
        {
            var hookData = Marshal.PtrToStructure<NativeMethods.MsllHookStruct>(lParam);
            var clickInfo = new MouseClickInfo(hookData.Pt.X, hookData.Pt.Y);
            if (PreviewLeftButtonDown?.Invoke(clickInfo) == true)
            {
                return new IntPtr(1);
            }

            LeftButtonDown?.Invoke(clickInfo);
        }

        return NativeMethods.CallNextHookEx(_hookHandle, nCode, wParam, lParam);
    }
}
