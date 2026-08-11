using System;
using Microsoft.Win32;

namespace LangToggle;

/// 맥의 UserDefaults 자리. 창 위치·크기·소리 id 네 개가 전부라 파일을 만들 이유가 없다 —
/// HKCU 아래 값 몇 개면 되고, 지우려면 regedit 에서 키 하나만 지우면 된다.
static class Settings
{
    const string Key = @"HKEY_CURRENT_USER\Software\LangToggle";

    public static string? GetString(string name) => Registry.GetValue(Key, name, null) as string;

    public static void SetString(string name, string value) =>
        Registry.SetValue(Key, name, value, RegistryValueKind.String);

    /// 실수는 REG_SZ 로 넣는다. DWORD 로 반올림해 넣으면 창 위치가 매번 1px 씩 튄다.
    /// 저장된 적이 없거나 값이 깨졌으면 fallback 을 준다 — 맥의 double(forKey:) 가 0 을 주는 자리다.
    public static double GetDouble(string name, double fallback) =>
        double.TryParse(GetString(name), System.Globalization.NumberStyles.Float,
                        System.Globalization.CultureInfo.InvariantCulture, out var v) ? v : fallback;

    public static void SetDouble(string name, double value) =>
        SetString(name, value.ToString("R", System.Globalization.CultureInfo.InvariantCulture));

    // MARK: 로그인 시 자동 실행 (맥의 SMAppService 자리)

    const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    /// 설정 앱의 "시작 프로그램" 에서 끄면 Run 값은 그대로 두고 여기에 껐다는 표시만 남긴다.
    /// 이걸 안 보면 사용자가 끈 걸 우리 메뉴가 켜진 것처럼 보여 준다. 문서화되지 않은 키다.
    const string ApprovedKey = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run";
    const string Name = "LangToggle";

    public static bool RunAtLogin
    {
        get
        {
            using var run = Registry.CurrentUser.OpenSubKey(RunKey);
            if (run?.GetValue(Name) is not string) return false;
            using var approved = Registry.CurrentUser.OpenSubKey(ApprovedKey);
            // 표시가 없으면 켜진 것이다. 0x03 이 사용자가 끈 상태다.
            return approved?.GetValue(Name) is not byte[] { Length: > 0 } flag || flag[0] != 0x03;
        }
        set
        {
            using var run = Registry.CurrentUser.CreateSubKey(RunKey);
            if (value)
            {
                // 단일 파일로 배포하므로 Assembly.Location 은 빈 문자열이다. 경로에 공백이 있을 수 있어 따옴표로 싼다.
                if (Environment.ProcessPath is { } exe) run?.SetValue(Name, $"\"{exe}\"", RegistryValueKind.String);
                // 사용자가 설정 앱에서 껐던 흔적을 지운다 — 표시가 없으면 켜진 것으로 친다.
                using var approved = Registry.CurrentUser.OpenSubKey(ApprovedKey, writable: true);
                approved?.DeleteValue(Name, throwOnMissingValue: false);
            }
            else
            {
                run?.DeleteValue(Name, throwOnMissingValue: false);
            }
        }
    }
}
