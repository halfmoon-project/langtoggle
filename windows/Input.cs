using System;
using System.Globalization;
using static LangToggle.Win32;

namespace LangToggle;

/// 입력 소스. 맥의 Carbon TIS 자리다.
///
/// 맥은 입력 소스가 평평한 목록이라 순환 하나로 끝나지만 윈도는 두 겹이다:
///
///   1. HKL 레이아웃      — 영어·러시아어·태국어… 전환은 WM_INPUTLANGCHANGEREQUEST
///   2. IME 변환 모드     — 한국어 HKL **안에서** 한글/영문. 레이아웃은 그대로다
///
/// 그래서 "한/영" 은 사람마다 다른 층에 있다. 영어 레이아웃을 따로 깔아 둔 사람은 (1) 이고,
/// 한국어 레이아웃만 쓰는 사람은 (2) 다 — 국내에선 이쪽이 오히려 흔하다.
/// 레이아웃이 하나뿐일 때 맥 코드처럼 `count > 1` 로 막아 버리면 그 사람들은 눌러도 아무 일이 안 난다.
static class Input
{
    /// 켜져 있는 레이아웃 전부. 맥의 keyboardSources() 자리다.
    public static IntPtr[] Layouts()
    {
        int n = GetKeyboardLayoutList(0, null);
        if (n <= 0) return [];
        var list = new IntPtr[n];
        n = GetKeyboardLayoutList(n, list);
        return n == list.Length ? list : list[..Math.Max(0, n)];
    }

    /// 지금 타이핑 중인 창과 그 창의 레이아웃. 우리 창은 절대 포커스를 안 가지므로
    /// 우리 스레드의 레이아웃(GetKeyboardLayout(0))은 아무 의미가 없다.
    public static (IntPtr Window, IntPtr Layout) Foreground()
    {
        var hwnd = GetForegroundWindow();
        if (hwnd == IntPtr.Zero) return (IntPtr.Zero, IntPtr.Zero);
        uint tid = GetWindowThreadProcessId(hwnd, IntPtr.Zero);
        return (hwnd, tid == 0 ? IntPtr.Zero : GetKeyboardLayout(tid));
    }

    /// HKL 의 아래 워드가 LANGID 다. 윈도 8 부터는 언어 ID 가 없는 레이아웃이 있어서
    /// LOCALE_TRANSIENT_KEYBOARD1(0x2000) 같은 값이 올라온다 — CultureInfo 는 여기서 던진다.
    /// 그래서 OS 에게 먼저 물어보고(LCIDToLocaleName), 실패하면 en 으로 떨어진다.
    public static string LanguageOf(IntPtr hkl)
    {
        uint langid = (uint)(hkl.ToInt64() & 0xFFFF);
        if (langid == 0) return "en";

        var buffer = new char[LOCALE_NAME_MAX_LENGTH];
        int n = LCIDToLocaleName(langid, buffer, buffer.Length, 0);
        if (n > 1) return new string(buffer, 0, n - 1); // 끝의 NUL 은 뺀다

        try { return CultureInfo.GetCultureInfo((int)langid).Name; }
        catch { return "en"; }
    }

    public static bool IsIme(IntPtr hkl) => hkl != IntPtr.Zero && ImmIsIME(hkl);

    // MARK: IME 변환 모드
    //
    // 여기가 이 포팅에서 제일 미덥지 못한 곳이다. 다른 프로세스의 IME 모드를 읽는
    // 공개 API 가 사실상 없다 — WM_IME_CONTROL 은 윈도 10/11 의 새 IME(TSF)에서 그냥 0 을
    // 돌려주거나 실패한다. 되면 쓰고, 안 되면 우리가 마지막에 바꾼 값을 믿는다.
    // 레이아웃이 하나뿐이라 우리만 바꾸는 경우엔 그 가정이 실제로 맞는다.

    const int IMC_GETCONVERSIONMODE = 0x0001; // 공개 헤더에 없다. SET(0x2)/SENTENCE(0x4) 사이의 관례값이다.
    const int IMC_SETCONVERSIONMODE = 0x0002; // immdev.h
    const int IME_CMODE_NATIVE = 0x0001;      // ime_cmodes.h — 한글/かな/中文 이면 서 있다

    static bool assumed = true;

    /// 지금 원문 모드인가. 못 읽으면 마지막으로 우리가 만든 상태를 돌려준다.
    static bool Native(IntPtr fg)
    {
        var mode = ConversionMode(fg);
        if (mode is null) return assumed;
        assumed = (mode.Value & IME_CMODE_NATIVE) != 0;
        return assumed;
    }

    /// 조회에 한 번이라도 0 이 아닌 값으로 답한 IME 를 만난 적이 있는가.
    ///
    /// 0 은 "영문 모드" 이기도 하고 "새 IME 라 안 알려 준다" 이기도 해서 그 자체로는 구분이 안 된다.
    /// 구분 없이 영문으로 읽으면, 조회가 안 되는 기계에서는 한글을 치는 내내 키캡이 A 로 굳는다 —
    /// 고장 난 것처럼 보이는 쪽이다. 그래서 답한 적이 있는 IME 의 0 만 곧이곧대로 믿는다.
    /// 전환 한 번이면(FlipNative 의 되읽기) 판별되고, 그 뒤로는 영문 모드도 제대로 뜬다.
    static bool answered;

    static int? ConversionMode(IntPtr fg)
    {
        var ime = ImmGetDefaultIMEWnd(fg);
        if (ime == IntPtr.Zero) return null;
        // 남의 스레드에 보내는 것이라 매달릴 수 있다 — 반드시 시간제한을 건다.
        if (SendMessageTimeoutW(ime, WM_IME_CONTROL, IMC_GETCONVERSIONMODE, IntPtr.Zero,
                                SMTO_ABORTIFHUNG, 200, out var result) == IntPtr.Zero)
            return null;

        int mode = (int)result;
        if (mode != 0) answered = true;
        return mode == 0 && !answered ? null : mode;
    }

    /// 원문/영문을 뒤집는다. 메시지가 먹으면 그걸로 끝이고, 안 먹으면 키를 흘려 넣는다.
    /// 키 주입은 포커스 가진 앱으로 그대로 간다 — 우리 창이 포커스를 안 뺏는 게 여기선 이점이다.
    static void FlipNative(IntPtr fg, IntPtr hkl)
    {
        bool want = !Native(fg);
        var ime = ImmGetDefaultIMEWnd(fg);
        if (ime != IntPtr.Zero)
        {
            int mode = (ConversionMode(fg) ?? 0);
            mode = want ? mode | IME_CMODE_NATIVE : mode & ~IME_CMODE_NATIVE;
            SendMessageTimeoutW(ime, WM_IME_CONTROL, IMC_SETCONVERSIONMODE, mode,
                                SMTO_ABORTIFHUNG, 200, out _);
            if (ConversionMode(fg) is { } now && ((now & IME_CMODE_NATIVE) != 0) == want)
            {
                assumed = want;
                return;
            }
        }

        // 한국어는 한/영 키 하나로 뒤집는 게 제일 확실하다. 나머지는 켜기/끄기 키가 따로 있다.
        ushort vk = (uint)(hkl.ToInt64() & 0xFFFF) == 0x0412 ? VK_HANGUL : want ? VK_IME_ON : VK_IME_OFF;
        Tap(vk);
        assumed = want;
    }

    static void Tap(ushort vk)
    {
        var events = new INPUT[2];
        events[0] = new INPUT { type = INPUT_KEYBOARD, wVk = vk };
        events[1] = new INPUT { type = INPUT_KEYBOARD, wVk = vk, dwFlags = KEYEVENTF_KEYUP };
        SendInput(2, events, System.Runtime.InteropServices.Marshal.SizeOf<INPUT>());
    }

    // MARK: 바깥에서 쓰는 것

    /// 키캡에 그릴 언어. IME 레이아웃인데 영문 모드면 사실상 영어다 —
    /// 맥이 ABC 라는 별도 입력 소스로 표현하던 상태가 윈도에선 이 비트 하나다.
    public static string CurrentLanguage()
    {
        var (fg, hkl) = Foreground();
        if (hkl == IntPtr.Zero) return "en";
        if (IsIme(hkl) && !Native(fg)) return "en";
        return LanguageOf(hkl);
    }

    /// 맥의 toggleLanguage(). 레이아웃이 여럿이면 돌리고, 하나뿐이면 그 안의 모드를 뒤집는다.
    public static void Toggle()
    {
        var (fg, hkl) = Foreground();
        if (fg == IntPtr.Zero) return;
        var layouts = Layouts();
        if (layouts.Length == 0) return;

        if (layouts.Length == 1)
        {
            // 영어 레이아웃이 따로 없는 사람. IME 도 아니면 바꿀 게 없다.
            if (IsIme(layouts[0])) FlipNative(fg, layouts[0]);
            return;
        }

        // 목록에 없는 레이아웃이면(어디 있는지 모르면) 첫 번째로 간다. 맥 코드는 같은 상황에서
        // 두 번째로 가는데, 그건 `?? 0` 뒤에 +1 이 붙어 생긴 결과라 일부러 따라가지 않는다.
        int i = Array.IndexOf(layouts, hkl);
        var next = layouts[i < 0 ? 0 : (i + 1) % layouts.Length];
        // 포커스 가진 창에 "부치는" 메시지다. 보내는 게 아니라서 반환값은 의미가 없고,
        // 관리자 권한으로 뜬 창이면 UIPI 가 조용히 버린다(README 참고).
        PostMessageW(GetAncestor(fg, GA_ROOT), WM_INPUTLANGCHANGEREQUEST, IntPtr.Zero, next);
        // 도착한 레이아웃의 IME 모드는 건드리지 않는다 — IME 가 자기 마지막 상태를 기억하고 있고,
        // 아직 바뀌지도 않은 레이아웃에 모드를 밀어 넣으면 엉뚱한 쪽이 바뀐다.
    }

    /// "zh-Hans" → ["zh-Hans", "zh", "en"]. 지역 태그가 붙어도 기본 아이콘을 찾아가고,
    /// 매핑이 없는 언어(독일어·프랑스어처럼 라틴 자판)는 en 으로 떨어진다. 맥과 같은 규칙이다.
    public static string[] AssetChain(string lang)
    {
        var chain = new System.Collections.Generic.List<string> { lang };
        int dash = lang.IndexOf('-');
        if (dash > 0) chain.Add(lang[..dash]);
        if (!chain.Contains("en")) chain.Add("en");
        return [.. chain];
    }
}
