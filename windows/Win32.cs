using System;
using System.Runtime.InteropServices;

namespace LangToggle;

/// P/Invoke 선언과 상수. 값은 전부 Windows SDK 헤더에서 온 것이고, 주석에 헤더 이름을 남긴다 —
/// 여기서 숫자 하나 틀리면 컴파일은 되고 실행만 조용히 이상해진다.
static class Win32
{
    const string U32 = "user32.dll", G32 = "gdi32.dll", K32 = "kernel32.dll", IMM = "imm32.dll";

    // MARK: 창 스타일 (winuser.h)

    public const uint WS_EX_TOPMOST = 0x00000008, WS_EX_TOOLWINDOW = 0x00000080,
                      WS_EX_LAYERED = 0x00080000, WS_EX_NOACTIVATE = 0x08000000;
    public const uint WS_POPUP = 0x80000000;
    public const int SW_SHOWNOACTIVATE = 4;

    // MARK: 메시지 (winuser.h)

    public const uint WM_DESTROY = 0x0002, WM_MOUSEACTIVATE = 0x0021, WM_TIMER = 0x0113,
                      WM_MOUSEMOVE = 0x0200, WM_LBUTTONDOWN = 0x0201, WM_LBUTTONUP = 0x0202,
                      WM_RBUTTONDOWN = 0x0204, WM_MOUSELEAVE = 0x02A3, WM_CAPTURECHANGED = 0x0215,
                      WM_NULL = 0x0000, WM_DISPLAYCHANGE = 0x007E;
    public const int MA_NOACTIVATE = 3;
    public const uint WM_INPUTLANGCHANGEREQUEST = 0x0050, WM_IME_CONTROL = 0x0283;

    // MARK: SetWindowPos (winuser.h)

    public const uint SWP_NOSIZE = 0x0001, SWP_NOMOVE = 0x0002, SWP_NOACTIVATE = 0x0010;
    public static readonly IntPtr HWND_TOPMOST = new(-1);

    // MARK: 레이어드 윈도우 (wingdi.h / winuser.h)

    public const byte AC_SRC_OVER = 0x00, AC_SRC_ALPHA = 0x01;
    public const uint ULW_ALPHA = 0x00000002;
    public const uint BI_RGB = 0, DIB_RGB_COLORS = 0;

    // MARK: 메뉴 (winuser.h)

    public const uint MF_STRING = 0x0000, MF_POPUP = 0x0010, MF_SEPARATOR = 0x0800,
                      MF_CHECKED = 0x0008, MF_GRAYED = 0x0001;
    public const uint TPM_LEFTALIGN = 0x0000, TPM_RIGHTALIGN = 0x0008,
                      TPM_RIGHTBUTTON = 0x0002, TPM_NONOTIFY = 0x0080, TPM_RETURNCMD = 0x0100;
    public const int SM_MENUDROPALIGNMENT = 40;

    // MARK: 마우스 추적 (winuser.h)

    public const uint TME_LEAVE = 0x00000002;
    public const int VK_LBUTTON = 0x01;

    // MARK: 콘솔 (wincon.h / winbase.h)

    public const uint ATTACH_PARENT_PROCESS = 0xFFFFFFFF;
    public const int STD_OUTPUT_HANDLE = -11;

    // MARK: 구조체

    [StructLayout(LayoutKind.Sequential)]
    public struct POINT { public int x, y; }

    [StructLayout(LayoutKind.Sequential)]
    public struct SIZE { public int cx, cy; }

    [StructLayout(LayoutKind.Sequential)]
    public struct RECT { public int left, top, right, bottom; }

    [StructLayout(LayoutKind.Sequential)]
    public struct BLENDFUNCTION
    {
        public byte BlendOp, BlendFlags, SourceConstantAlpha, AlphaFormat;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct BITMAPINFOHEADER
    {
        public uint biSize;
        public int biWidth, biHeight; // biHeight 가 음수면 위에서 아래로 가는 DIB 다
        public ushort biPlanes, biBitCount;
        public uint biCompression, biSizeImage;
        public int biXPelsPerMeter, biYPelsPerMeter;
        public uint biClrUsed, biClrImportant;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    public struct WNDCLASSEXW
    {
        public uint cbSize, style;
        public IntPtr lpfnWndProc;
        public int cbClsExtra, cbWndExtra;
        public IntPtr hInstance, hIcon, hCursor, hbrBackground, lpszMenuName, lpszClassName, hIconSm;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct MSG
    {
        public IntPtr hwnd;
        public uint message;
        public IntPtr wParam, lParam;
        public uint time;
        public POINT pt;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct TRACKMOUSEEVENT
    {
        public uint cbSize, dwFlags;
        public IntPtr hwndTrack;
        public uint dwHoverTime;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct MONITORINFO
    {
        public uint cbSize;
        public RECT rcMonitor, rcWork;
        public uint dwFlags;
    }

    /// SendInput 용. INPUT 은 공용체(MOUSEINPUT | KEYBDINPUT | HARDWAREINPUT)라 순서대로 늘어놓으면
    /// 안 된다 — 공용체가 ULONG_PTR 정렬 때문에 오프셋 8 에서 시작하고, 제일 큰 MOUSEINPUT(32바이트)이
    /// 전체 크기를 40 으로 만든다. 필드를 그냥 이어 쓰면 wVk 가 4 에 놓이고 크기도 32 가 되어,
    /// SendInput 이 cbSize 검사에서 조용히 실패한다.
    /// x64 전용 배포라 오프셋을 박아 둔다.
    [StructLayout(LayoutKind.Explicit, Size = 40)]
    public struct INPUT
    {
        [FieldOffset(0)] public uint type; // INPUT_KEYBOARD = 1
        [FieldOffset(8)] public ushort wVk;
        [FieldOffset(10)] public ushort wScan;
        [FieldOffset(12)] public uint dwFlags;
        [FieldOffset(16)] public uint time;
        [FieldOffset(24)] public IntPtr dwExtraInfo;
    }

    public const uint INPUT_KEYBOARD = 1, KEYEVENTF_KEYUP = 0x0002;
    public const ushort VK_IME_ON = 0x16, VK_IME_OFF = 0x1A, VK_HANGUL = 0x15;

    // MARK: 창

    [DllImport(U32, CharSet = CharSet.Unicode, SetLastError = true)]
    public static extern ushort RegisterClassExW(ref WNDCLASSEXW c);

    [DllImport(U32, CharSet = CharSet.Unicode, SetLastError = true)]
    public static extern IntPtr CreateWindowExW(uint exStyle, IntPtr className, string? windowName,
        uint style, int x, int y, int w, int h, IntPtr parent, IntPtr menu, IntPtr inst, IntPtr param);

    [DllImport(U32, CharSet = CharSet.Unicode)]
    public static extern IntPtr DefWindowProcW(IntPtr hwnd, uint msg, IntPtr w, IntPtr l);

    [DllImport(U32)] public static extern bool ShowWindow(IntPtr hwnd, int cmd);
    [DllImport(U32)] public static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int cx, int cy, uint flags);
    [DllImport(U32)] public static extern void PostQuitMessage(int code);
    [DllImport(U32, CharSet = CharSet.Unicode)] public static extern IntPtr LoadCursorW(IntPtr inst, IntPtr name);

    [DllImport(K32, CharSet = CharSet.Unicode, SetLastError = true)]
    public static extern IntPtr GetModuleHandleW(string? name);

    // MARK: 메시지 루프

    [DllImport(U32, CharSet = CharSet.Unicode)] public static extern int GetMessageW(out MSG msg, IntPtr hwnd, uint min, uint max);
    [DllImport(U32)] public static extern bool TranslateMessage(ref MSG msg);
    [DllImport(U32, CharSet = CharSet.Unicode)] public static extern IntPtr DispatchMessageW(ref MSG msg);
    [DllImport(U32, EntryPoint = "PostMessageW", CharSet = CharSet.Unicode)]
    public static extern bool PostMessageW(IntPtr hwnd, uint msg, IntPtr w, IntPtr l);
    [DllImport(U32, SetLastError = true)] public static extern IntPtr SetTimer(IntPtr hwnd, UIntPtr id, uint ms, IntPtr proc);
    [DllImport(U32)] public static extern bool KillTimer(IntPtr hwnd, UIntPtr id);

    // MARK: 레이어드 윈도우 그리기

    [DllImport(U32, SetLastError = true)]
    public static extern bool UpdateLayeredWindow(IntPtr hwnd, IntPtr hdcDst, ref POINT dst, ref SIZE size,
        IntPtr hdcSrc, ref POINT src, uint key, ref BLENDFUNCTION blend, uint flags);

    [DllImport(G32, SetLastError = true)]
    public static extern IntPtr CreateDIBSection(IntPtr hdc, ref BITMAPINFOHEADER bmi, uint usage,
        out IntPtr bits, IntPtr section, uint offset);

    [DllImport(G32)] public static extern IntPtr CreateCompatibleDC(IntPtr hdc);
    [DllImport(G32)] public static extern IntPtr SelectObject(IntPtr hdc, IntPtr obj);
    [DllImport(G32)] public static extern bool DeleteDC(IntPtr hdc);
    [DllImport(G32)] public static extern bool DeleteObject(IntPtr obj);
    [DllImport(G32)] public static extern bool GdiFlush();
    [DllImport(U32)] public static extern IntPtr GetDC(IntPtr hwnd);
    [DllImport(U32)] public static extern int ReleaseDC(IntPtr hwnd, IntPtr hdc);

    // MARK: 마우스

    [DllImport(U32)] public static extern IntPtr SetCapture(IntPtr hwnd);
    [DllImport(U32)] public static extern bool ReleaseCapture();
    [DllImport(U32)] public static extern bool GetCursorPos(out POINT p);
    [DllImport(U32)] public static extern short GetAsyncKeyState(int vk);
    [DllImport(U32, SetLastError = true)] public static extern bool TrackMouseEvent(ref TRACKMOUSEEVENT e);
    [DllImport(U32)] public static extern int GetSystemMetrics(int index);

    [DllImport(U32)] public static extern IntPtr MonitorFromPoint(POINT pt, uint flags);
    [DllImport(U32)] public static extern bool GetMonitorInfoW(IntPtr monitor, ref MONITORINFO mi);
    public const uint MONITOR_DEFAULTTONEAREST = 2;

    // MARK: 메뉴

    [DllImport(U32, SetLastError = true)] public static extern IntPtr CreatePopupMenu();
    [DllImport(U32, SetLastError = true)] public static extern bool DestroyMenu(IntPtr menu);

    [DllImport(U32, EntryPoint = "AppendMenuW", CharSet = CharSet.Unicode, SetLastError = true)]
    public static extern bool AppendMenuW(IntPtr menu, uint flags, UIntPtr idOrSubmenu, string? text);

    [DllImport(U32, SetLastError = true)]
    public static extern int TrackPopupMenuEx(IntPtr menu, uint flags, int x, int y, IntPtr hwnd, IntPtr param);

    [DllImport(U32)] public static extern IntPtr GetForegroundWindow();
    [DllImport(U32)] public static extern bool SetForegroundWindow(IntPtr hwnd);

    // MARK: 입력 소스

    [DllImport(U32)] public static extern int GetKeyboardLayoutList(int count, [Out] IntPtr[]? list);
    [DllImport(U32)] public static extern IntPtr GetKeyboardLayout(uint threadId);
    [DllImport(U32, SetLastError = true)] public static extern uint GetWindowThreadProcessId(IntPtr hwnd, IntPtr pid);
    [DllImport(U32)] public static extern IntPtr GetAncestor(IntPtr hwnd, uint flags);
    public const uint GA_ROOT = 2;

    [DllImport(U32, SetLastError = true)]
    public static extern IntPtr SendMessageTimeoutW(IntPtr hwnd, uint msg, IntPtr w, IntPtr l,
        uint flags, uint timeoutMs, out IntPtr result);
    public const uint SMTO_ABORTIFHUNG = 0x0002;

    [DllImport(U32, SetLastError = true)]
    public static extern uint SendInput(uint count, INPUT[] inputs, int size);

    [DllImport(IMM)] [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool ImmIsIME(IntPtr hkl);

    [DllImport(IMM)] public static extern IntPtr ImmGetDefaultIMEWnd(IntPtr hwnd);

    [DllImport(K32, CharSet = CharSet.Unicode, SetLastError = true)]
    public static extern int LCIDToLocaleName(uint lcid, [Out] char[]? name, int cch, uint flags);
    public const int LOCALE_NAME_MAX_LENGTH = 85;

    // MARK: 콘솔

    [DllImport(K32, SetLastError = true)] public static extern bool AttachConsole(uint pid);
    [DllImport(K32, SetLastError = true)] public static extern IntPtr GetStdHandle(int which);
}
