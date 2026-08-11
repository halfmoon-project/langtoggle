using System;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Threading;
using static LangToggle.Win32;

namespace LangToggle;

static class Program
{
    const uint TimerPoll = 1;

    // 창이 하나뿐이라 상태를 static 으로 둔다. 그래야 WndProc 를 UnmanagedCallersOnly 로 쓸 수 있고,
    // 그러면 델리게이트가 아예 없으니 GC 가 콜백을 수거해 가는 고전적인 사고가 구조적으로 안 난다.
    static Mutex? instance;

    [STAThread]
    static int Main(string[] args)
    {
        // 어떤 Console.* 보다 먼저여야 한다 — 콘솔 없이 한 번 건드리면 .NET 이 그 자리에서
        // 빈 출력을 캐시해 버려서, 그다음부터 찍는 게 전부 조용히 사라진다.
        if (args.Length > 0) AttachToParentConsole();

        if (args.Contains("--click")) { Sound.Demo(); return 0; }
        if (args.Contains("--check-update")) { Updater.Probe(); return 0; }
        if (args.Contains("--dump"))
        {
            string path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "langtoggle-render.png");
            Keycap.Dump(path);
            Console.WriteLine("dumped " + path);
            return 0;
        }
        if (args.Contains("--selftest")) return SelfTest.Run();

        // 로그인 항목 + 더블클릭이면 키캡이 두 개 겹친다.
        // Local\ 이라 다른 사용자(빠른 사용자 전환·원격 데스크톱)는 자기 것을 따로 띄운다.
        instance = new Mutex(true, @"Local\LangToggle.SingleInstance", out bool mine);
        if (!mine) return 0;

        Run();
        GC.KeepAlive(instance);
        return 0;
    }

    static unsafe void Run()
    {
        var moduleName = Marshal.StringToHGlobalUni("LangToggleKeycap");
        var wc = new WNDCLASSEXW
        {
            cbSize = (uint)Marshal.SizeOf<WNDCLASSEXW>(),
            style = 0, // CS_OWNDC/CS_CLASSDC 는 레이어드 윈도우와 같이 못 쓴다
            lpfnWndProc = (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, uint, IntPtr, IntPtr, IntPtr>)&WndProc,
            hInstance = GetModuleHandleW(null),
            hCursor = LoadCursorW(IntPtr.Zero, 32512), // IDC_ARROW
            hbrBackground = IntPtr.Zero,               // 안 칠한다. 그림은 UpdateLayeredWindow 로 온다
            lpszClassName = moduleName,
        };
        if (RegisterClassExW(ref wc) == 0) throw new InvalidOperationException("창 클래스 등록 실패");

        // WS_VISIBLE 없이 만든다 — UpdateLayeredWindow 를 한 번 부르기 전엔 보여 줄 그림이 없다.
        Keycap.Hwnd = CreateWindowExW(
            WS_EX_LAYERED | WS_EX_TOPMOST | WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW,
            moduleName, "LangToggle", WS_POPUP,
            0, 0, Keycap.MaxSide, Keycap.MaxSide,
            IntPtr.Zero, IntPtr.Zero, wc.hInstance, IntPtr.Zero);
        if (Keycap.Hwnd == IntPtr.Zero) throw new InvalidOperationException("창 생성 실패");

        Keycap.Restore();
        Keycap.Draw();
        ShowWindow(Keycap.Hwnd, SW_SHOWNOACTIVATE);
        SetWindowPos(Keycap.Hwnd, HWND_TOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);

        // 입력 소스가 바뀌었는지 지켜본다. 맥에는 알림이 있지만 윈도에는 없다.
        SetTimer(Keycap.Hwnd, TimerPoll, 200, IntPtr.Zero);
        Updater.Start();

        while (GetMessageW(out var msg, IntPtr.Zero, 0, 0) > 0)
        {
            TranslateMessage(ref msg);
            DispatchMessageW(ref msg);
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    static IntPtr WndProc(IntPtr hwnd, uint msg, IntPtr w, IntPtr l)
    {
        switch (msg)
        {
            // 맥의 acceptsFirstMouse 자리. 이게 없으면 첫 클릭이 활성화에 먹힌다.
            case WM_MOUSEACTIVATE:
                return MA_NOACTIVATE;

            case WM_LBUTTONDOWN:
                Keycap.MouseDown(LoWord(l), HiWord(l));
                return IntPtr.Zero;

            case WM_MOUSEMOVE:
                Keycap.MouseMove(LoWord(l), HiWord(l), (w.ToInt64() & 0x0001) != 0); // MK_LBUTTON
                return IntPtr.Zero;

            case WM_LBUTTONUP:
                Keycap.MouseUp();
                return IntPtr.Zero;

            case WM_RBUTTONDOWN:
                Keycap.ShowMenu();
                return IntPtr.Zero;

            case WM_MOUSELEAVE:
                Keycap.MouseLeave();
                return IntPtr.Zero;

            case WM_CAPTURECHANGED:
                Keycap.CancelDrag();
                return IntPtr.Zero;

            case WM_TIMER:
                if ((uint)w == Keycap.TimerAnim) Keycap.Tick();
                else if ((uint)w == TimerPoll) Keycap.Poll();
                return IntPtr.Zero;

            // 해상도나 모니터 구성이 바뀌면 화면 밖에 남을 수 있다.
            case WM_DISPLAYCHANGE:
                Keycap.Restore();
                Keycap.Draw();
                return IntPtr.Zero;

            case WM_DESTROY:
                PostQuitMessage(0);
                return IntPtr.Zero;
        }
        return DefWindowProcW(hwnd, msg, w, l);
    }

    // lParam 의 좌표는 부호 있는 16비트다. 모니터가 왼쪽에 붙어 있으면 음수가 온다 —
    // 그냥 & 0xFFFF 로 자르면 65000 같은 값이 되어 판정이 통째로 틀어진다.
    static int LoWord(IntPtr l) => (short)(l.ToInt64() & 0xFFFF);
    static int HiWord(IntPtr l) => (short)((l.ToInt64() >> 16) & 0xFFFF);

    /// GUI 서브시스템 앱이라 콘솔이 없다. 부모(cmd·PowerShell)의 콘솔에 붙어야 출력이 보인다.
    static void AttachToParentConsole()
    {
        if (!AttachConsole(ATTACH_PARENT_PROCESS)) return;
        // 리디렉션(`> out.txt`)이 걸려 있으면 표준 핸들이 이미 살아 있다 — 그건 건드리면 안 된다.
        if (GetStdHandle(STD_OUTPUT_HANDLE) is var h && (h == IntPtr.Zero || h == new IntPtr(-1))) return;
        var stdout = new System.IO.StreamWriter(Console.OpenStandardOutput()) { AutoFlush = true };
        Console.SetOut(stdout);
        Console.SetError(stdout);
    }
}
