using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Reflection;
using static LangToggle.Win32;

namespace LangToggle;

/// 화면에 뜨는 키캡. 맥의 IconView 자리다.
///
/// ponytail: 맥에 있는 텍스트 배지 폴백을 뺐다. 저쪽은 번들 PNG 를 못 읽을 수 있어 대비가
/// 필요했지만, 여긴 PNG 가 exe 안에 박혀 있어 en.png 는 반드시 있다. 배지가 없으니 스크립트별
/// 폰트를 고르는 문제(맑은 고딕·Yu Gothic·YaHei…)도 통째로 없다.
static class Keycap
{
    /// 크기 한계. 최대는 에셋이 정한다 — 키캡 PNG 가 176px 다.
    /// ponytail: 맥의 pt 와 달리 이 숫자는 그냥 물리 픽셀이다. 매니페스트에 PerMonitorV2 를 걸어
    /// 뿌예지지는 않고, 배율 높은 화면에선 조금 작게 보인다 — 끌어서 키우면 되는 값이라 두었다.
    public const int MinSide = 28, MaxSide = 88;

    public static IntPtr Hwnd;
    static int side = 44, x, y;
    static bool hover, inGrip, didDrag, didResize;
    static bool down; // 우리 창에서 누른 것이 맞는가
    static POINT downMouse;
    static int startSide, startX, startY;
    static bool tracking;

    // MARK: 이미지

    static readonly Dictionary<string, Bitmap?> images = [];

    /// 사용자 커스텀 아이콘이 우선이다(%APPDATA%\LangToggle). exe 안을 고칠 수는 없으니
    /// 맥이 Application Support 를 쓰는 것과 같은 이유로 바깥에 둔다.
    static string OverrideDir =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "LangToggle");

    static byte[]? Embedded(string name)
    {
        using var s = Assembly.GetExecutingAssembly().GetManifestResourceStream(name);
        if (s is null) return null;
        using var m = new MemoryStream();
        s.CopyTo(m);
        return m.ToArray();
    }

    /// 스트레이트 알파(PNG) → 프리멀티플라이드. 레이어드 윈도우가 요구하는 형식이기도 하고,
    /// 부드러운 가장자리를 축소할 때 후광이 안 생기는 것도 이 공간에서 리샘플할 때다.
    static Bitmap? Load(string name)
    {
        if (images.TryGetValue(name, out var cached)) return cached;

        Bitmap? found = null;
        try
        {
            string custom = Path.Combine(OverrideDir, name + ".png");
            // 바이트로 먼저 읽는다 — new Bitmap(경로) 는 파일을 물고 있고(사용자가 그림을 못 갈아치운다),
            // new Bitmap(스트림) 은 그리는 순간까지 그 스트림이 살아 있기를 요구한다.
            byte[]? bytes = File.Exists(custom) ? File.ReadAllBytes(custom) : Embedded($"assets/{name}.png");
            if (bytes is not null)
            {
                using var stream = new MemoryStream(bytes, writable: false);
                using var raw = new Bitmap(stream);
                found = new Bitmap(raw.Width, raw.Height, PixelFormat.Format32bppPArgb);
                // PNG 의 pHYs 청크가 들어오면 DPI 가 96 이 아니게 잡힌다. 목적지 사각형을 주는
                // 오버로드만 쓰므로 문제는 안 되지만, 값 자체를 정리해 두는 편이 안전하다.
                found.SetResolution(96f, 96f);
                using var g = Graphics.FromImage(found);
                g.CompositingMode = CompositingMode.SourceCopy;
                g.DrawImage(raw, 0, 0, raw.Width, raw.Height);
            }
        }
        catch { found = null; }

        // 매핑 없는 언어면 그릴 때마다 디스크를 두드리게 되므로 실패도 캐시한다.
        images[name] = found;
        return found;
    }

    public static void ReloadImages()
    {
        foreach (var b in images.Values) b?.Dispose();
        images.Clear();
        Draw();
    }

    // MARK: 그리기

    /// 32비트 프리멀티플라이드 top-down DIB 한 장. 크기가 바뀔 때만 다시 만든다.
    sealed class Surface : IDisposable
    {
        public readonly IntPtr Bitmap;
        public readonly Bitmap Canvas;
        public readonly int Side;

        public Surface(int side)
        {
            Side = side;
            var header = new BITMAPINFOHEADER
            {
                biSize = (uint)System.Runtime.InteropServices.Marshal.SizeOf<BITMAPINFOHEADER>(),
                biWidth = side,
                biHeight = -side, // 음수 = 위에서 아래로
                biPlanes = 1,
                biBitCount = 32,
                biCompression = BI_RGB,
            };
            Bitmap = CreateDIBSection(IntPtr.Zero, ref header, DIB_RGB_COLORS, out var bits, IntPtr.Zero, 0);
            if (Bitmap == IntPtr.Zero) throw new InvalidOperationException("DIB 를 못 만들었다");
            // 32bpp 라 stride 는 정확히 side*4 다. Canvas 는 이 메모리를 빌려 쓸 뿐 소유하지 않는다.
            Canvas = new Bitmap(side, side, side * 4, PixelFormat.Format32bppPArgb, bits);
        }

        public void Dispose()
        {
            Canvas.Dispose(); // DeleteObject 보다 먼저여야 한다
            DeleteObject(Bitmap);
        }
    }

    static Surface? surface;
    static double press;             // 0(올라옴) → 1(눌림)
    static string language = "en";   // Poll() 이 갱신한다. Draw() 는 이것만 읽는다.

    /// 그려서 화면에 올린다. UpdateLayeredWindow 한 번이 위치·크기·그림을 한꺼번에 바꾼다 —
    /// SetWindowPos 로 옮기고 따로 그리면 한 프레임 동안 둘이 어긋나 보인다.
    public static void Draw()
    {
        if (surface is null || surface.Side != side)
        {
            surface?.Dispose();
            surface = new Surface(side);
        }

        using (var g = Graphics.FromImage(surface.Canvas))
        {
            // Clear 는 기본 모드(SourceOver)에서 투명색을 지우지 못한다 — 덮어쓰기로 바꿔야 한다.
            g.CompositingMode = CompositingMode.SourceCopy;
            // 알파 0 인 픽셀은 클릭이 밑으로 통과한다. 1 이면 눈에 안 보이면서 판정에는 잡혀서,
            // 맥에서 뷰 사각형 전체가 눌리던 것과 같아진다(모서리 손잡이가 죽지 않는다).
            g.Clear(Color.FromArgb(1, 0, 0, 0));

            g.CompositingMode = CompositingMode.SourceOver;
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.SmoothingMode = SmoothingMode.AntiAlias;

            // 눌리면 살짝 작아지면서 아래로 가라앉는다 — 3/4 뷰에서 키캡이 눌리는 방향.
            float inset = (float)(side * 0.05 * press);
            var rect = new RectangleF(inset, inset + (float)(side * 0.05 * press),
                                      side - inset * 2, side - inset * 2);

            // 바디는 모든 언어가 공유하고, 그 위에 언어별 글리프 레이어만 갈아 끼운다.
            // 언어는 캐시된 값을 쓴다 — 여기는 애니메이션 중 초당 60번 도는 자리인데, 조회는
            // 다른 프로세스에 메시지를 보내는 일이라 상대가 바쁘면 한 번에 200ms 까지 매달린다.
            if (Load("keycap") is { } body) g.DrawImage(body, rect);
            foreach (var name in Input.AssetChain(language))
                if (Load(name) is { } glyph) { g.DrawImage(glyph, rect); break; }

            DrawGrip(g, rect);
        }

        Present();
    }

    /// 손잡이에 마우스를 올렸을 때만 뜨는 화살표. 평소엔 키캡을 깨끗하게 둔다.
    /// 좌표는 키캡 아트의 오른쪽 옆면 위 — 정확히 모서리에 두면 투명한 여백에 그려진다.
    ///
    /// 맥 코드의 0.28 은 **아래에서** 0.28 이다(NSRect 의 y 는 위로 간다). 여기선 y 가 아래로 가므로
    /// 같은 자리가 위에서 0.72 다. 그대로 옮기면 화살표가 키캡 윗면에 뜬다 — 손잡이가 있는 곳의 반대쪽.
    static void DrawGrip(Graphics g, RectangleF rect)
    {
        if (!hover) return;
        float d = rect.Width * 0.24f;
        float cx = rect.X + rect.Width * 0.66f, cy = rect.Y + rect.Height * 0.72f;

        // ponytail: 아이콘 폰트(Segoe MDL2) 대신 도형 하나. 폰트가 깔려 있는지 안 따져도 된다.
        // 자루와 화살촉을 따로 칠하면 맞닿는 자리에 안티에일리어싱 이음매가 보인다 —
        // 한 경로에 넣고 Winding 으로 한 번에 칠한다.
        float length = d * 0.92f, half = length / 2, head = length * 0.30f;
        float headHalf = length * 0.185f, shaft = Math.Max(1f, length * 0.085f), overlap = shaft / 2;

        using var path = new GraphicsPath(FillMode.Winding);
        path.AddRectangle(new RectangleF(-half + head - overlap, -shaft / 2,
                                         length - 2 * (head - overlap), shaft));
        path.AddPolygon([new PointF(half, 0), new PointF(half - head, -headHalf), new PointF(half - head, headHalf)]);
        path.AddPolygon([new PointF(-half, 0), new PointF(-half + head, -headHalf), new PointF(-half + head, headHalf)]);

        var saved = g.Save();
        g.TranslateTransform(cx, cy);
        g.RotateTransform(45f); // y 가 아래로 가는 좌표계라 +X 가 ↘ 로, -X 가 ↖ 로 간다
        using (var brush = new SolidBrush(Color.FromArgb(217, 255, 255, 255)))
            g.FillPath(brush, path);
        g.Restore(saved);
    }

    /// --dump. 실제 표시 크기(최대)로 한 장 구워서 눈으로 확인한다. 창이 없어도 된다.
    public static void Dump(string path)
    {
        side = MaxSide;
        language = Input.CurrentLanguage(); // 지금 언어로 굽는다 — 맥의 --dump 와 같다
        Draw();

        // 화면에 올리는 표면은 프리멀티플라이드다. 그대로 저장하면 뷰어에 따라 반투명한 자리가
        // 어둡게 나온다 — 눈으로 확인하려고 굽는 것이라 보통의 스트레이트 알파로 옮겨서 낸다.
        using var flat = new Bitmap(side, side, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(flat))
        {
            g.CompositingMode = CompositingMode.SourceCopy;
            g.DrawImage(surface!.Canvas, 0, 0, side, side);
        }
        flat.Save(path, ImageFormat.Png);
    }

    static void Present()
    {
        if (surface is null || Hwnd == IntPtr.Zero) return;
        GdiFlush(); // GDI+ 가 DIB 에 다 썼는지 확실히 한 뒤에 GDI 가 읽게 한다

        IntPtr screen = GetDC(IntPtr.Zero);
        IntPtr mem = CreateCompatibleDC(screen);
        IntPtr old = SelectObject(mem, surface.Bitmap);
        try
        {
            var dst = new POINT { x = x, y = y };
            var size = new SIZE { cx = side, cy = side };
            var src = new POINT { x = 0, y = 0 };
            var blend = new BLENDFUNCTION
            {
                BlendOp = AC_SRC_OVER,
                BlendFlags = 0,
                SourceConstantAlpha = 255, // 픽셀별 알파만 쓴다
                AlphaFormat = AC_SRC_ALPHA,
            };
            UpdateLayeredWindow(Hwnd, screen, ref dst, ref size, mem, ref src, 0, ref blend, ULW_ALPHA);
        }
        finally
        {
            SelectObject(mem, old);
            DeleteDC(mem);
            ReleaseDC(IntPtr.Zero, screen);
        }
    }

    // MARK: 눌림 애니메이션

    public const uint TimerAnim = 2;
    static readonly System.Diagnostics.Stopwatch clock = new();
    static double from, target, duration;

    /// 누를 땐 즉각 내려가고, 뗄 땐 감쇠 진동으로 튕겨 올라온다. 맥과 같은 식이다.
    static void SetPress(double to)
    {
        from = press;
        target = to;
        duration = to > 0 ? 0.05 : 0.32;
        clock.Restart();
        SetTimer(Hwnd, TimerAnim, 16, IntPtr.Zero);
    }

    /// WM_TIMER 는 최저 우선순위라 간격이 흔들린다 — 프레임을 세지 않고 실제 시간으로 푼다.
    public static void Tick()
    {
        double t = Math.Min(1, clock.Elapsed.TotalSeconds / duration);
        double e = target > 0 ? t : 1 - Math.Exp(-7 * t) * Math.Cos(9 * t); // 뗄 때만 오버슈트
        press = from + (target - from) * e;
        if (t >= 1)
        {
            press = target;
            KillTimer(Hwnd, TimerAnim);
        }
        Draw();
    }

    // MARK: 위치·크기

    public static void Restore()
    {
        language = Input.CurrentLanguage();
        side = Math.Clamp((int)Settings.GetDouble("side", 44), MinSide, MaxSide);
        var primary = WorkArea(0, 0); // 저장된 적이 없을 때의 기본 자리 — 주 모니터 우상단
        x = (int)Settings.GetDouble("x", primary.right - side - 20);
        y = (int)Settings.GetDouble("y", primary.top + 20);
        Clamp();
    }

    /// 창이 아니라 **점** 기준으로 모니터를 찾는다. 창 기준으로 하면 아직 자리를 안 잡은 시점
    /// (Restore)에는 늘 주 모니터가 나와서, 보조 모니터에 뒀던 키캡이 실행할 때마다 끌려온다.
    static RECT WorkArea(int px, int py)
    {
        var info = new MONITORINFO { cbSize = (uint)System.Runtime.InteropServices.Marshal.SizeOf<MONITORINFO>() };
        return GetMonitorInfoW(MonitorFromPoint(new POINT { x = px, y = py }, MONITOR_DEFAULTTONEAREST), ref info)
            ? info.rcWork
            : new RECT { left = 0, top = 0, right = 1920, bottom = 1080 };
    }

    /// 화면 밖으로 나가면 다음 실행 때 안 보이는 자리에서 뜬다. 들어오게 민다.
    static void Clamp()
    {
        var work = WorkArea(x + side / 2, y + side / 2);
        x = Math.Clamp(x, work.left, Math.Max(work.left, work.right - side));
        y = Math.Clamp(y, work.top, Math.Max(work.top, work.bottom - side));
    }

    static void Save()
    {
        Settings.SetDouble("x", x);
        Settings.SetDouble("y", y);
        Settings.SetDouble("side", side);
    }

    /// 좌상단을 고정해 손잡이 쪽으로 자란다. 기본 위치가 화면 우상단이라 그대로 두면
    /// 오른쪽/아래로 삐져나간다.
    static void Resize(int to)
    {
        side = Math.Clamp(to, MinSide, MaxSide);
        Clamp();
        Draw();
        Save();
    }

    /// 드래그한 거리 → 새 크기. 많이 움직인 축을 1:1 로 따라간다(오른쪽·아래가 확대).
    /// 두 축을 섞어 평균 내면 커서보다 느리게 따라와서 손에 안 붙는다. 맥과 같은 계산이다.
    public static int DragSize(int start, int dx, int dy) => start + (Math.Abs(dx) > Math.Abs(dy) ? dx : dy);

    /// 우하단 리사이즈 손잡이. 화살표가 그려지는 자리를 넉넉히 덮는다.
    /// 여기서 끌면 크기가 바뀌고, 그냥 누르면 평소대로 전환된다 —
    /// 안 그러면 키캡 우하단을 눌렀을 때 아무 일도 안 일어난다.
    static bool InGrip(int cx, int cy)
    {
        int g = (int)(side * 0.42);
        return cx >= side - g && cy >= side - g;
    }

    // MARK: 마우스

    public static void MouseDown(int cx, int cy)
    {
        GetCursorPos(out downMouse);
        down = true;
        inGrip = InGrip(cx, cy);
        didDrag = didResize = false;
        startSide = side;
        startX = x;
        startY = y;
        SetCapture(Hwnd);
        SetPress(1);
        Sound.Down();
    }

    public static void MouseMove(int cx, int cy, bool pressed)
    {
        // 다른 데서 버튼을 누른 채 키캡 위를 지나가도 MK_LBUTTON 은 서 있다. 우리 창에서 시작한
        // 누름이 아니면 지난번 시작점으로 계산해 창이 순간이동한다 — 우리 것만 끈다.
        if (!pressed || !down)
        {
            // 창이 포커스를 안 가져도 마우스 메시지는 그대로 온다 — 맥처럼 폴링할 이유가 없다.
            bool over = InGrip(cx, cy);
            if (over != hover) { hover = over; Draw(); }
            Track();
            return;
        }

        GetCursorPos(out var now);
        int dx = now.x - downMouse.x, dy = now.y - downMouse.y;

        if (inGrip)
        {
            if (!didResize)
            {
                if (Math.Abs(dx) + Math.Abs(dy) <= 3) return;
                didResize = true;
                hover = true; // 끄는 동안은 화살표를 붙잡아 둔다
                SetPress(0);  // 취소 신호라 조용히 올라온다 — MouseUp 의 주석을 같이 본다
            }
            side = Math.Clamp(DragSize(startSide, dx, dy), MinSide, MaxSide);
            x = startX;
            y = startY;
            Clamp();
            Draw();
            return;
        }

        if (!didDrag)
        {
            if (Math.Abs(dx) + Math.Abs(dy) <= 3) return;
            didDrag = true;
            SetPress(0);
        }
        // 화면 좌표의 절대 델타로 옮긴다 — 메시지를 한둘 놓쳐도 창이 밀리지 않는다.
        x = startX + dx;
        y = startY + dy;
        Draw();
    }

    /// 올라오는 소리는 "전환됐다"는 신호다. 그래서 눌렀다 뗀 이 자리에서만 난다 —
    /// 옮기기·크기조절은 전환을 취소한 제스처라 키캡이 조용히 올라온다.
    /// 소리를 내면 창만 옮겼는데도 전환된 것처럼 들린다.
    public static void MouseUp()
    {
        // 플래그를 먼저 읽고 먼저 지운다. ReleaseCapture 는 WM_CAPTURECHANGED 를 **동기로** 보내고,
        // 그게 CancelDrag 로 들어와 플래그를 지워 버린다 — 나중에 읽으면 옮기기만 했는데도
        // 전환한 것으로 판정돼서, 창을 끌 때마다 언어가 바뀐다.
        // 다른 데서 누르고 키캡 위에서 떼면 여기로 온다 — 그걸 전환으로 치면 언어가 저절로 바뀐다.
        if (!down) return;
        bool moved = didDrag || didResize;
        down = didDrag = didResize = false;

        ReleaseCapture();
        SetPress(0);
        if (moved) Save();
        else { Sound.Up(); Input.Toggle(); }
    }

    /// 포커스를 못 가지는 창은 캡처가 온전하지 않다 — 커서를 확 뿌리치면 마우스 메시지가 끊겨
    /// 끌던 상태로 굳는다. 캡처를 잃거나(WM_CAPTURECHANGED) 버튼이 이미 떨어져 있으면 푼다.
    public static void CancelDrag()
    {
        if (!down) return;
        if (didDrag || didResize) Save();
        down = didDrag = didResize = false;
        SetPress(0); // 움직이기 전에 캡처를 잃어도 키캡이 눌린 채로 굳지 않게 한다
    }

    public static void MouseLeave()
    {
        tracking = false;
        if (!hover) return;
        hover = false;
        Draw();
    }

    static void Track()
    {
        if (tracking) return;
        var t = new TRACKMOUSEEVENT
        {
            cbSize = (uint)System.Runtime.InteropServices.Marshal.SizeOf<TRACKMOUSEEVENT>(),
            dwFlags = TME_LEAVE,
            hwndTrack = Hwnd,
        };
        tracking = TrackMouseEvent(ref t);
    }

    /// 200ms 마다. 사용자가 직접 한/영 키를 눌러도 그림이 따라와야 한다 —
    /// 맥의 kTISNotifySelectedKeyboardInputSourceChanged 에 해당하는 알림이 윈도엔 없다.
    static bool menuOpen;

    public static void Poll()
    {
        // TrackPopupMenuEx 는 자기 메시지 루프를 돌린다. 그 안에서 최상위를 다시 주장하면
        // 키캡이 열려 있는 메뉴 위로 올라온다.
        if (menuOpen) return;
        if (didDrag || didResize)
        {
            // 캡처를 놓친 채 버튼이 떨어졌으면 여기서 알아챈다. MouseUp 이 옮기기로 판정하므로
            // 언어가 저절로 바뀌지는 않는다.
            if ((GetAsyncKeyState(VK_LBUTTON) & 0x8000) == 0) MouseUp();
            return;
        }
        var now = Input.CurrentLanguage();
        if (now != language)
        {
            language = now;
            Draw();
        }
        // 최상위 띠 안에서는 나중에 올라온 창이 위다 — 다른 위젯이나 알림에 덮이면 다시 올린다.
        SetWindowPos(Hwnd, HWND_TOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
    }

    // MARK: 메뉴

    const int CmdLogin = 1, CmdReload = 2, CmdUpdate = 3, CmdQuit = 4,
              CmdSizeBase = 100, CmdSoundBase = 200;
    static readonly int[] SizePresets = [32, 44, 64, 88];
    static readonly string[] SizeNames = ["작게", "보통", "크게", "최대"];

    /// 우클릭 메뉴. 맥과 달리 여기선 **잠깐 포커스를 가져간다** — TrackPopupMenu 는 자기를 띄운
    /// 창이 포그라운드일 것을 요구하고(그렇지 않으면 바깥을 눌러도 안 닫힌다), 이건 문서화된
    /// 규칙이라 우회할 방법이 없다. 트레이 아이콘들도 전부 이렇게 한다. 닫히면 원래 창에 돌려준다.
    public static void ShowMenu()
    {
        var menu = CreatePopupMenu();

        AppendMenuW(menu, MF_STRING | (Settings.RunAtLogin ? MF_CHECKED : 0), CmdLogin, "로그인 시 자동 실행");
        AppendMenuW(menu, MF_SEPARATOR, 0, null);

        // 손잡이(우하단 드래그)는 눈에 잘 안 띈다 — 여기가 크기 조절의 발견 경로다.
        var sizes = CreatePopupMenu();
        for (int i = 0; i < SizePresets.Length; i++)
            AppendMenuW(sizes, MF_STRING | (side == SizePresets[i] ? MF_CHECKED : 0),
                        (UIntPtr)(CmdSizeBase + i), $"{SizeNames[i]} ({SizePresets[i]}px)");
        AppendMenuW(menu, MF_POPUP, (UIntPtr)sizes.ToInt64(), "크기");

        // 소리는 Sound.Profiles 표를 그대로 옮긴다 — 프리셋을 늘리면 메뉴도 같이 는다.
        var sounds = CreatePopupMenu();
        var current = Sound.Current;
        AppendMenuW(sounds, MF_STRING | (current is null ? MF_CHECKED : 0), (UIntPtr)CmdSoundBase, "끄기");
        AppendMenuW(sounds, MF_SEPARATOR, 0, null);
        for (int i = 0; i < Sound.Profiles.Length; i++)
            AppendMenuW(sounds, MF_STRING | (current?.Id == Sound.Profiles[i].Id ? MF_CHECKED : 0),
                        (UIntPtr)(CmdSoundBase + 1 + i), Sound.Profiles[i].Name);
        AppendMenuW(menu, MF_POPUP, (UIntPtr)sounds.ToInt64(), "소리");

        AppendMenuW(menu, MF_SEPARATOR, 0, null);
        AppendMenuW(menu, MF_STRING, CmdReload, "아이콘 새로고침");
        AppendMenuW(menu, MF_STRING, CmdUpdate, "업데이트 확인");
        AppendMenuW(menu, MF_STRING, CmdQuit, "종료");

        GetCursorPos(out var at);
        menuOpen = true;
        var victim = GetForegroundWindow(); // 지금 타이핑하던 창을 기억해 둔다
        SetForegroundWindow(Hwnd);          // 이게 없으면 바깥을 눌러도 메뉴가 안 닫힌다

        uint align = GetSystemMetrics(SM_MENUDROPALIGNMENT) != 0 ? TPM_RIGHTALIGN : TPM_LEFTALIGN;
        int cmd = TrackPopupMenuEx(menu, TPM_RETURNCMD | TPM_NONOTIFY | TPM_RIGHTBUTTON | align,
                                   at.x, at.y, Hwnd, IntPtr.Zero);

        // 이걸 빼면 두 번째로 열 때 떴다가 바로 사라진다. 문서에 그렇게 적혀 있다.
        PostMessageW(Hwnd, WM_NULL, IntPtr.Zero, IntPtr.Zero);
        menuOpen = false;
        DestroyMenu(menu); // 붙어 있는 하위 메뉴까지 같이 지운다 — 따로 지우면 두 번 지우는 셈이다.

        // 명령을 실행하기 **전에** 포커스를 돌려준다 — 언어 전환은 그 창을 향해 나가야 한다.
        if (victim != IntPtr.Zero && victim != Hwnd) SetForegroundWindow(victim);

        Dispatch(cmd);
    }

    static void Dispatch(int cmd)
    {
        switch (cmd)
        {
            case 0: return;
            case CmdLogin: Settings.RunAtLogin = !Settings.RunAtLogin; return;
            case CmdReload: ReloadImages(); return;
            case CmdUpdate: Updater.CheckNow(); return;
            case CmdQuit: PostQuitMessage(0); return;
        }
        if (cmd >= CmdSizeBase && cmd < CmdSizeBase + SizePresets.Length)
        {
            Resize(SizePresets[cmd - CmdSizeBase]);
            return;
        }
        if (cmd == CmdSoundBase)
        {
            Sound.Select(Sound.Off);
            return;
        }
        if (cmd > CmdSoundBase && cmd <= CmdSoundBase + Sound.Profiles.Length)
        {
            var chosen = Sound.Profiles[cmd - CmdSoundBase - 1];
            Sound.Select(chosen.Id);
            Sound.Preview(chosen); // 고르는 즉시 들려준다 — 이름만 보고는 어떤 소리인지 모른다
        }
    }
}
