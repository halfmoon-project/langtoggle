using System;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;

namespace LangToggle;

/// --selftest. 맥의 것과 같은 것들을 본다.
///
/// Debug.Assert 는 Release 빌드에서 통째로 사라지므로 쓰지 않는다 — 배포한 것과 같은 빌드로
/// 돌려야 의미가 있는 검사다. 실패하면 무엇이 틀렸는지 찍고 종료 코드 1 로 나간다.
static class SelfTest
{
    static int failed;

    static void Check(bool ok, string what)
    {
        Console.WriteLine((ok ? "  ok   " : "  FAIL ") + what);
        if (!ok) failed++;
    }

    public static int Run()
    {
        // 드래그 → 크기.
        Check(Keycap.DragSize(44, 12, 0) == 56, "오른쪽으로 끌면 커진다");
        Check(Keycap.DragSize(44, -12, 0) == 32, "왼쪽으로 끌면 줄어든다");
        Check(Keycap.DragSize(44, 0, 12) == 56, "아래로 끌면 커진다");
        Check(Keycap.DragSize(44, 3, -12) == 32, "많이 움직인 축을 따른다");

        // 구조체 레이아웃. 여기가 틀리면 컴파일도 되고 실행도 되는데 API 만 조용히 실패한다 —
        // INPUT 은 공용체라 그냥 이어 쓰면 40 이 아니라 32 가 되고, SendInput 이 아무 말 없이 안 먹는다.
        Check(Marshal.SizeOf<Win32.INPUT>() == 40, "INPUT 은 40바이트");
        Check(Marshal.OffsetOf<Win32.INPUT>("wVk").ToInt32() == 8, "INPUT.wVk 는 오프셋 8");
        Check(Marshal.SizeOf<Win32.BITMAPINFOHEADER>() == 40, "BITMAPINFOHEADER 는 40바이트");
        Check(Marshal.SizeOf<Win32.WNDCLASSEXW>() == 80, "WNDCLASSEXW 는 80바이트");
        Check(Marshal.SizeOf<Win32.MSG>() == 48, "MSG 는 48바이트");
        var (formatSize, headerSize) = WaveOut.Sizes;
        Check(formatSize == 18, "WAVEFORMATEX 는 18바이트 (Pack=1)");
        Check(headerSize == 48, "WAVEHDR 는 48바이트");

        // 아이콘 찾는 순서.
        Check(Input.AssetChain("zh-Hans").SequenceEqual(["zh-Hans", "zh", "en"]), "지역 태그는 기본 언어로 떨어진다");
        Check(Input.AssetChain("ko").SequenceEqual(["ko", "en"]), "매핑 없는 언어는 en 으로");
        Check(Input.AssetChain("en").SequenceEqual(["en"]), "en 은 자기 자신에서 끝난다");

        // 에셋. exe 안에 다 들어 있어야 한다 — 하나라도 빠지면 그 언어가 A 로 뜬다.
        foreach (var name in new[] { "keycap", "en", "ko", "ja", "zh", "ru", "el", "th", "ar", "he", "hi", "vi" })
            Check(HasResource($"assets/{name}.png"), $"{name}.png 이 exe 안에 있다");

        // 클릭 파형. 소리 자체는 귀로 확인하고(--click) 여기선 모양만 본다.
        foreach (var p in Sound.Profiles)
        {
            foreach (var down in new[] { true, false })
            {
                var wave = Sound.Wave(p, down);
                float peak = down ? p.Down : p.Up;
                int loudest = wave.Max(s => Math.Abs((int)s));
                double seconds = wave.Length / (double)Sound.SampleRate;
                string tag = p.Id + (down ? ".down" : ".up");
                Check(seconds > 0.10 && seconds < 0.25, $"{tag}: 실제 녹음을 읽는다 ({seconds:F3}초)");
                Check(Math.Abs(loudest - peak * short.MaxValue) < 2, $"{tag}: 최고점을 peak={peak} 에 맞춘다");
                Check(loudest <= (int)(peak * short.MaxValue) + 1, $"{tag}: 안 넘친다");
            }
            Check(Sound.Wave(p, true).Max(s => Math.Abs((int)s)) > Sound.Wave(p, false).Max(s => Math.Abs((int)s)),
                  $"{p.Id}: 뗄 때가 누를 때보다 조용하다");
        }

        // 소리 고르기. 사용자 설정을 건드리므로 끝나면 되돌려 놓는다.
        var keep = Settings.GetString("sound");
        Sound.Select(Sound.Off);
        Check(Sound.Current is null, "끄면 무음");
        Sound.Select("red");
        Check(Sound.Current?.Id == "red", "고른 소리를 그대로 돌려준다");
        Sound.Select("없어진프리셋");
        Check(Sound.Current?.Id == Sound.Profiles[0].Id, "모르는 id 는 무음 말고 기본 소리로");
        Sound.Select(keep ?? Sound.Profiles[0].Id);

        // 실제 전환. 이 콘솔 창이 포그라운드라 그쪽으로 요청이 나간다.
        var layouts = Input.Layouts();
        Console.WriteLine($"  레이아웃 {layouts.Length}개: " +
            string.Join(", ", layouts.Select(h => $"{Input.LanguageOf(h)}{(Input.IsIme(h) ? "(IME)" : "")}")));

        if (layouts.Length == 1 && !Input.IsIme(layouts[0]))
        {
            Console.WriteLine("  skip  전환 검사 — 레이아웃이 하나뿐이고 IME 도 아니라 바꿀 게 없다");
        }
        else
        {
            var before = Input.CurrentLanguage();
            Input.Toggle();
            Thread.Sleep(300);
            var after = Input.CurrentLanguage();
            Check(before != after, $"전환된다 ({before} -> {after})");
            Input.Toggle();
            Thread.Sleep(300);
            Check(Input.CurrentLanguage() == before, $"되돌아온다 ({Input.CurrentLanguage()} == {before})");
        }

        Console.WriteLine(failed == 0 ? "selftest ok" : $"selftest 실패 {failed}건");
        return failed == 0 ? 0 : 1;
    }

    static bool HasResource(string name)
    {
        using var s = typeof(SelfTest).Assembly.GetManifestResourceStream(name);
        return s is not null;
    }
}
