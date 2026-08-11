using System;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Xml.Linq;
using Org.BouncyCastle.Crypto.Parameters;
using Org.BouncyCastle.Crypto.Signers;

namespace LangToggle;

/// 자동 업데이트.
///
/// 맥은 Sparkle 을 쓰지만 여기선 직접 한다. WinSparkle 은 받은 파일을 ShellExecute 로 "실행"할
/// 뿐이라 설치 프로그램이 전제이고(zip 을 풀거나 exe 를 갈아 끼우는 경로가 없다), 무음 설치가
/// 아예 없어서 하루에 한 번 대화상자가 뜬다. 게다가 그 대화상자는 우리 창(HWND_TOPMOST)에
/// 가려지고 하필 우리 창 위에 중앙 정렬된다. "할 게 없다" 는 이 앱의 업데이트 방식과 정반대다.
///
/// 그래서 하는 일만 옮겼다 — appcast 를 읽고, 받고, **맥과 똑같은 EdDSA 키로 검증하고**, 파일을
/// 갈아 둔다. 검증에 쓰는 서명은 맥 릴리스와 같은 `vendor/bin/sign_update` 가 만든다.
///
/// 실행 중인 앱을 그 자리에서 갈아치우지 않는 것도 맥과 같다. 윈도는 실행 중인 exe 를 지우지는
/// 못해도 **이름은 바꿀 수 있어서**, 헌 것을 .old 로 밀고 새 것을 제자리에 둔다. 지금 돌고 있는
/// 프로세스는 이름이 바뀐 파일에서 그대로 돌고, 다음에 뜰 때 새 버전이 된다.
static class Updater
{
    /// 맥 릴리스와 섞이지 않게 파일을 따로 둔다. 맥 쪽 appcast.xml 은 손대지 않는다 —
    /// 이미 나간 항목에 sparkle:os 를 뒤늦게 박는 것보다 이쪽이 위험이 없다.
    const string Feed = "https://raw.githubusercontent.com/halfmoon-project/langtoggle/main/appcast-win.xml";

    /// 맥과 같은 EdDSA 공개키(make_app.sh 의 SPARKLE_PUBKEY). 개인키는 맥 키체인에만 있고
    /// 서명도 거기서 한다 — 윈도 쪽에 키가 없다는 뜻이다.
    /// 이 키가 exe 안에 박혀 있으므로 배포 경로가 뚫려도 남의 빌드는 설치되지 않는다.
    const string PublicKey = "8EueKaIIlZa0mxS2D/68ftBLP7xgViyRWuyAO3jay94=";

    const int CheckIntervalHours = 24;
    static readonly XNamespace Spk = "http://www.andymatuschak.org/xml-namespaces/sparkle";

    /// ToString(3) 을 쓰므로 구성요소가 셋은 있어야 한다 — new Version(0, 0) 은 거기서 던진다.
    public static Version Current =>
        Assembly.GetExecutingAssembly().GetName().Version ?? new Version(0, 0, 0);

    /// 앱이 뜬 뒤 한 번 부른다. 지난번 확인이 하루 넘었으면 백그라운드로 확인하고, 아니면 아무것도 안 한다.
    public static void Start()
    {
        CleanUp();
        var last = new DateTime(long.TryParse(Settings.GetString("lastCheck"), out var t) ? t : 0, DateTimeKind.Utc);
        if (DateTime.UtcNow - last < TimeSpan.FromHours(CheckIntervalHours)) return;
        new Thread(() => { try { Check(); } catch { /* 업데이트 실패로 앱이 멈추면 안 된다 */ } })
        { IsBackground = true, Name = "LangToggle update" }.Start();
    }

    /// 우클릭 메뉴의 "업데이트 확인". 기다리기 싫은 사람용이라 결과를 눈에 보이게 알려 준다.
    public static void CheckNow()
    {
        new Thread(() =>
        {
            string message;
            try
            {
                var found = Check();
                message = found is null
                    ? $"최신 버전이다 ({Current.ToString(3)})."
                    : $"{found} 를 받아 뒀다. 다음에 실행될 때 새 버전으로 뜬다.";
            }
            catch (Exception e)
            {
                message = "업데이트를 확인하지 못했다 — " + e.Message;
            }
            // MB_OK | MB_SETFOREGROUND | MB_TOPMOST. 사용자가 방금 누른 자리라 앞으로 나와도 된다.
            MessageBoxW(IntPtr.Zero, message, "LangToggle", 0x00000000 | 0x00010000 | 0x00040000);
        })
        { IsBackground = true }.Start();
    }

    /// --check-update. 업데이트가 왜 안 오는지 볼 때 쓴다. 받지는 않고 뭘 보고 있는지만 찍는다.
    public static void Probe()
    {
        Console.WriteLine($"현재 버전   : {Current.ToString(3)}");
        Console.WriteLine($"피드        : {Feed}");
        Console.WriteLine($"공개키      : {PublicKey}");
        Console.WriteLine($"실행 파일   : {Environment.ProcessPath}");
        Console.WriteLine($"마지막 확인 : {Settings.GetString("lastCheck") ?? "(없음)"}");
        Console.WriteLine("--- 피드 읽는 중 ---");
        try
        {
            var xml = XDocument.Parse(Http(FeedTimeout).GetStringAsync(Feed).GetAwaiter().GetResult());
            foreach (var (v, url, _) in Items(xml))
                Console.WriteLine($"  {v}  {url}");
            var newest = Newest(xml);
            Console.WriteLine(newest is null
                ? "새 버전 없음"
                : $"새 버전 {newest.Value.Version} — 받으려면 우클릭 메뉴의 '업데이트 확인'");
        }
        catch (Exception e)
        {
            Console.WriteLine("실패 — " + e);
        }
    }

    // MARK: 알맹이

    /// https 만 본다 — .NET 은 https → http 리다이렉트를 따라가지 않는다.
    /// 크기 상한은 피드가 뚫렸을 때 메모리를 다 먹지 않게 하는 것뿐이다(exe 는 12MB 대다).
    ///
    /// Timeout 은 본문을 다 받는 데까지 걸린다. 12MB 짜리를 30초 안에 못 받는 회선이 흔하므로
    /// 내려받기는 넉넉히 준다 — 짧게 두면 느린 회선에서는 영원히 업데이트가 안 된다.
    static HttpClient Http(int seconds) => new()
    {
        Timeout = TimeSpan.FromSeconds(seconds),
        MaxResponseContentBufferSize = 64 * 1024 * 1024,
    };

    const int FeedTimeout = 30, DownloadTimeout = 600;

    static System.Collections.Generic.IEnumerable<(Version Version, string Url, string Signature)> Items(XDocument xml) =>
        from item in xml.Descendants("item")
        let enclosure = item.Element("enclosure")
        where enclosure is not null
        let raw = (string?)item.Element(Spk + "version") ?? (string?)enclosure.Attribute(Spk + "version")
        where Version.TryParse(raw, out _)
        select (Version.Parse(raw!), (string?)enclosure.Attribute("url") ?? "",
                (string?)enclosure.Attribute(Spk + "edSignature") ?? "");

    static (Version Version, string Url, string Signature)? Newest(XDocument xml)
    {
        var best = Items(xml).Where(i => i.Url.Length > 0 && i.Version > Current)
                             .OrderByDescending(i => i.Version).ToList();
        return best.Count > 0 ? best[0] : null;
    }

    /// 확인하고, 새 버전이 있으면 검증까지 마친 뒤 제자리에 둔다. 돌려주는 값은 설치한 버전이다.
    static Version? Check()
    {
        var http = Http(FeedTimeout);
        http.DefaultRequestHeaders.UserAgent.ParseAdd($"LangToggle/{Current.ToString(3)}");
        var xml = XDocument.Parse(http.GetStringAsync(Feed).GetAwaiter().GetResult());
        // 확인 시각은 결과와 무관하게 남긴다 — 실패해도 매분 다시 두드리면 안 된다.
        Settings.SetString("lastCheck", DateTime.UtcNow.Ticks.ToString());

        if (Newest(xml) is not { } next) return null;

        var payload = Http(DownloadTimeout).GetByteArrayAsync(next.Url).GetAwaiter().GetResult();
        if (!Verify(payload, next.Signature))
            throw new InvalidDataException($"{next.Version} 의 EdDSA 서명이 맞지 않는다 — 설치하지 않았다");
        // 서명은 "이 바이트가 우리 키로 서명됐다" 만 말해 준다. 같은 키로 서명한 **다른** 산출물
        // (맥 릴리스 zip)을 피드에 끼워 넣으면 검증은 통과하고 exe 자리에 zip 이 들어앉는다 —
        // 그러면 다음 실행 때 앱이 아예 안 뜬다. 넣기 전에 실행 파일이 맞는지 한 번 본다.
        if (payload.Length < 2 || payload[0] != (byte)'M' || payload[1] != (byte)'Z')
            throw new InvalidDataException($"{next.Version} 은 실행 파일이 아니다 — 설치하지 않았다");
        // ponytail: 버전은 파일에 묶여 있지 않다. 피드를 쥔 쪽이 예전에 정식 서명된 exe 를 높은
        // 버전으로 다시 내밀면 다운그레이드가 된다. 막으려면 PE 버전 리소스를 읽어 대조해야 하는데,
        // 리포 쓰기 권한이 전제인 위협에 그만한 코드를 들일 일은 아니다 — 서명 없는 빌드는 여전히 못 들어온다.

        Install(payload);
        return next.Version;
    }

    /// 맥 Sparkle 과 같은 검증이다: 내려받은 **파일 바이트 전체**에 대한 raw ed25519 서명.
    /// 어떤 이유로든 검증에 실패하면 false 다 — 예외를 삼켜서 통과시키는 길이 없어야 한다.
    static bool Verify(byte[] payload, string signatureBase64)
    {
        try
        {
            var signature = Convert.FromBase64String(signatureBase64);
            if (signature.Length != 64) return false;
            var verifier = new Ed25519Signer();
            verifier.Init(false, new Ed25519PublicKeyParameters(Convert.FromBase64String(PublicKey), 0));
            verifier.BlockUpdate(payload, 0, payload.Length);
            return verifier.VerifySignature(signature);
        }
        catch
        {
            return false;
        }
    }

    /// 검증이 끝난 뒤에만 부른다. 헌 exe 를 .old 로 밀고 새 것을 제자리에 둔다.
    /// 도중에 실패하면 헌 것을 되돌린다 — 반쯤 갈린 상태로 남으면 다음 실행 때 안 뜬다.
    static void Install(byte[] payload)
    {
        string exe = Environment.ProcessPath ?? throw new InvalidOperationException("실행 파일 경로를 모른다");
        string old = exe + ".old";
        string fresh = exe + ".new";

        File.WriteAllBytes(fresh, payload);
        try
        {
            Delete(old);
            // ponytail: 한 번 실행하는 동안 두 번 갈면 두 번째는 실패한다 — .old 가 아직 이 프로세스의
            // 이미지라 지워지지 않는다. 그땐 조용히 넘어가고 다음 실행 때 CleanUp 뒤에 다시 받는다.
            File.Move(exe, old); // 실행 중이어도 이름은 바뀐다. 지우는 건 다음 실행 때(CleanUp).
            try
            {
                File.Move(fresh, exe);
            }
            catch
            {
                File.Move(old, exe); // 되돌린다
                throw;
            }
        }
        catch
        {
            Delete(fresh); // 반쯤 받다 만 파일을 옆에 남기지 않는다
            throw;
        }
    }

    /// 지난번 업데이트가 남긴 헌 exe 를 치운다. 그때는 아직 실행 중이라 못 지웠다.
    static void CleanUp()
    {
        if (Environment.ProcessPath is { } exe) Delete(exe + ".old");
    }

    static void Delete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); } catch { /* 다음 기회에 */ }
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern int MessageBoxW(IntPtr hWnd, string text, string caption, uint type);
}
