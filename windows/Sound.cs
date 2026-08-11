using System;
using System.Collections.Concurrent;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;

namespace LangToggle;

/// 키캡 소리. 맥 버전(Sound.swift)과 같은 녹음을 쓰고 같은 음량으로 맞춘다.
///
/// ponytail: 맥에 있는 파형 합성 폴백을 여기선 뺐다. 저쪽은 번들 안 파일을 못 읽을 수 있어서
/// 대비가 필요했지만, 여긴 WAV 가 exe 안에 박혀 있어 없어질 수가 없다 — 못 읽으면 그건 파일이
/// 없는 게 아니라 빌드가 깨진 것이고, 그때 조용히 합성음이 나면 오히려 알아채기 어렵다.
///
/// 소리를 하나 더 넣으려면 Profiles 에 한 줄 더하고 windows/assets/sounds/ 에 WAV 를 넣는다 —
/// 우클릭 메뉴는 이 표를 그대로 따라간다.
static class Sound
{
    /// 소리 한 벌. peak 는 녹음마다 다른 레벨을 한 곳에서 맞추는 목표 최고 진폭이다.
    /// 녹음은 축마다 한 벌만 두고 누름·뗌에서 음량만 달리한다 — 실제 키도 뗄 때가 조용하다.
    public readonly record struct Profile(string Id, string Name, float Down, float Up);

    /// 메뉴에 이 순서로 뜬다. 첫 줄이 기본값이다. 숫자는 Sound.swift 의 Voice.peak 와 같다.
    public static readonly Profile[] Profiles =
    [
        new("blue", "청축 — 찰칵찰칵", 0.50f, 0.34f),
        new("brown", "갈축 — 도각도각", 0.42f, 0.24f),
        new("red", "적축 — 툭툭", 0.40f, 0.20f),
    ];

    public const string Off = "off";

    /// 고른 소리. 끄면 null 이다. 모르는 id 가 저장돼 있으면(프리셋을 지웠거나 구버전 설정)
    /// 조용해지는 대신 기본 소리로 떨어진다 — 껐다고 착각할 자리를 안 만든다.
    public static Profile? Current
    {
        get
        {
            var id = Settings.GetString("sound");
            if (id is null) return Profiles[0];
            if (id == Off) return null;
            foreach (var p in Profiles) if (p.Id == id) return p;
            return Profiles[0];
        }
    }

    public static void Select(string id) => Settings.SetString("sound", id);

    // MARK: WAV 읽기

    /// 44.1k 모노 16비트 고정. 세 파일 다 그렇게 구워 넣었고, 아니면 빌드가 잘못된 것이다.
    public const int SampleRate = 44100;

    /// RIFF 청크를 걸어서 fmt 와 data 를 찾는다. data 가 44바이트에 있다고 가정하면 안 된다 —
    /// 인코더에 따라 LIST·fact 청크가 앞에 끼어든다. 홀수 크기 청크 뒤엔 패딩 1바이트가 붙는다.
    public static short[] DecodeWav(byte[] wav)
    {
        if (wav.Length < 12 || BitConverter.ToUInt32(wav, 0) != 0x46464952u /* "RIFF" */
            || BitConverter.ToUInt32(wav, 8) != 0x45564157u /* "WAVE" */)
            throw new InvalidDataException("RIFF/WAVE 가 아니다");

        int pos = 12;
        short channels = 0, bits = 0;
        int rate = 0;
        while (pos + 8 <= wav.Length)
        {
            uint id = BitConverter.ToUInt32(wav, pos);
            int size = BitConverter.ToInt32(wav, pos + 4);
            int body = pos + 8;
            if (size < 0 || body + size > wav.Length) throw new InvalidDataException("청크가 파일 밖으로 나간다");

            if (id == 0x20746D66u /* "fmt " */)
            {
                channels = BitConverter.ToInt16(wav, body + 2);
                rate = BitConverter.ToInt32(wav, body + 4);
                bits = BitConverter.ToInt16(wav, body + 14);
            }
            else if (id == 0x61746164u /* "data" */)
            {
                if (channels != 1 || bits != 16 || rate != SampleRate)
                    throw new InvalidDataException($"44100Hz 모노 16비트가 아니다: {rate}Hz {channels}ch {bits}bit");
                var pcm = new short[size / 2];
                Buffer.BlockCopy(wav, body, pcm, 0, pcm.Length * 2);
                return pcm;
            }
            pos = body + size + (size & 1); // 홀수 크기면 패딩 1바이트
        }
        throw new InvalidDataException("data 청크가 없다");
    }

    /// 원본 녹음마다 레벨이 달라도 Profile 의 peak 가 최종 음량의 한 곳짜리 기준이 된다.
    /// 최고점을 목표에 맞추는 것이라 원본이 작으면 키우고 크면 줄인다.
    public static short[] Normalize(short[] pcm, float peak)
    {
        int loudest = 0;
        foreach (var s in pcm) loudest = Math.Max(loudest, Math.Abs((int)s));
        if (loudest == 0) return pcm;

        double gain = peak * short.MaxValue / loudest;
        var outp = new short[pcm.Length];
        for (int i = 0; i < pcm.Length; i++)
            outp[i] = (short)Math.Clamp(Math.Round(pcm[i] * gain), short.MinValue, short.MaxValue);
        return outp;
    }

    static byte[] Resource(string name)
    {
        using var s = Assembly.GetExecutingAssembly().GetManifestResourceStream(name)
            ?? throw new FileNotFoundException($"exe 안에 {name} 이 없다");
        using var m = new MemoryStream();
        s.CopyTo(m);
        return m.ToArray();
    }

    static readonly System.Collections.Generic.Dictionary<string, short[]> Cache = [];

    /// 한 벌의 누름/뗌 파형. 첫 호출에만 디코딩하고 그다음은 캐시에서 나간다.
    public static short[] Wave(Profile p, bool down)
    {
        string key = p.Id + (down ? ".down" : ".up");
        if (Cache.TryGetValue(key, out var hit)) return hit;
        var made = Normalize(DecodeWav(Resource($"assets/sounds/{p.Id}.wav")), down ? p.Down : p.Up);
        Cache[key] = made;
        return made;
    }

    // MARK: 재생

    public static void Down() { if (Current is { } p) Enqueue(Wave(p, true)); }
    public static void Up() { if (Current is { } p) Enqueue(Wave(p, false)); }

    /// 설정과 무관하게 한 벌을 들려준다 — 톡탁 하고 이어 난다. 메뉴에서 고르는 즉시 부르는
    /// 자리라 기다리지 않는다(메뉴가 멈춘다).
    ///
    /// 맥은 두 파형을 한 노드에 줄 세우지만 여기선 이어 붙여 한 번에 넘긴다 — waveOut 은
    /// 슬롯 하나에 헤더를 두 개 걸어야 같은 게 되는데, 붙이는 쪽이 결과가 같고 훨씬 짧다.
    public static void Preview(Profile p)
    {
        var down = Wave(p, true);
        var up = Wave(p, false);
        var both = new short[down.Length + up.Length];
        down.CopyTo(both, 0);
        up.CopyTo(both, down.Length);
        Enqueue(both);
    }

    /// 전부 한 번씩(--click). 프리셋을 손볼 때 귀로 비교하는 자리다.
    public static void Demo()
    {
        foreach (var p in Profiles)
        {
            Console.WriteLine(p.Name);
            Preview(p);
            Thread.Sleep(700); // 소리는 작업 스레드에서 난다 — 다 나기 전에 끝내지 않으려고 기다린다.
        }
    }

    /// 재생은 전부 이 스레드에서 한다. waveOutOpen 은 엔드포인트를 깨우느라 수십~수백 ms 를
    /// 잡아먹을 수 있고(블루투스면 특히), 그걸 클릭 핸들러에서 하면 키캡이 눈에 띄게 멈춘다.
    static readonly BlockingCollection<short[]> Queue = new(new ConcurrentQueue<short[]>());

    static void Enqueue(short[] pcm)
    {
        StartWorker();
        Queue.Add(pcm);
    }

    static Thread? worker;

    static void StartWorker()
    {
        if (worker is not null) return;
        worker = new Thread(Work) { IsBackground = true, Name = "LangToggle sound" };
        worker.Start();
    }

    /// 큐가 3초 동안 비어 있으면 장치를 놓는다. 스트림을 계속 열어 두면 블루투스 헤드셋이
    /// 유휴로 못 내려가 종일 깨어 있다 — 맥에서 3초 뒤 엔진을 놓는 것과 같은 이유다.
    /// ponytail: 큐의 타임아웃이 곧 유휴 타이머다. 타이머를 따로 두지 않는다.
    static void Work()
    {
        var pool = new WaveOut();
        while (true)
        {
            if (Queue.TryTake(out var pcm, 3000)) pool.Play(MemoryMarshal.AsBytes<short>(pcm));
            else pool.CloseDevices();
        }
    }
}

/// waveOut 핸들 네 개를 돌려 쓴다. 한 핸들에 몰아주면 앞 소리가 끝나야 다음이 나가서
/// 연타하면 소리가 밀린다(한 벌이 약 160~180ms다). 돌려 쓰면 겹쳐서 나고, 앞 소리의 여운 위에
/// 다음 소리가 얹히는 건 실제 키보드도 마찬가지다.
///
/// 네이티브 메모리를 쓰는 건 취향이 아니라 요구사항이다 — 드라이버가 WAVEHDR 포인터를 재생이
/// 끝날 때까지 들고 있다가 거기에 WHDR_DONE 을 써 넣는다. `ref WAVEHDR` 로 넘기면 마셜러가
/// 호출 동안만 복사본을 고정하므로, 그다음부터는 없어진 주소를 드라이버가 만지게 된다.
sealed class WaveOut
{
    const uint WAVE_MAPPER = 0xFFFFFFFF, CALLBACK_NULL = 0, WHDR_DONE = 1, MMSYSERR_NOERROR = 0;
    const ushort WAVE_FORMAT_PCM = 1;

    // mmreg.h 는 pshpack1.h 를 깔고 시작한다 — WAVEFORMATEX 는 18바이트여야 한다.
    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    struct WAVEFORMATEX
    {
        public ushort wFormatTag, nChannels;
        public uint nSamplesPerSec, nAvgBytesPerSec;
        public ushort nBlockAlign, wBitsPerSample, cbSize;
    }

    // mmeapi.h 에는 packing pragma 가 없다 — 자연 정렬 그대로(x64 에서 48바이트).
    [StructLayout(LayoutKind.Sequential)]
    struct WAVEHDR
    {
        public IntPtr lpData;
        public uint dwBufferLength, dwBytesRecorded;
        public IntPtr dwUser;
        public uint dwFlags, dwLoops;
        public IntPtr lpNext, reserved;
    }

    const string MM = "winmm.dll";
    [DllImport(MM, ExactSpelling = true)] static extern uint waveOutOpen(out IntPtr phwo, uint uDeviceID, in WAVEFORMATEX pwfx, IntPtr cb, IntPtr inst, uint flags);
    [DllImport(MM, ExactSpelling = true)] static extern uint waveOutPrepareHeader(IntPtr hwo, IntPtr pwh, uint cb);
    [DllImport(MM, ExactSpelling = true)] static extern uint waveOutWrite(IntPtr hwo, IntPtr pwh, uint cb);
    [DllImport(MM, ExactSpelling = true)] static extern uint waveOutUnprepareHeader(IntPtr hwo, IntPtr pwh, uint cb);
    [DllImport(MM, ExactSpelling = true)] static extern uint waveOutReset(IntPtr hwo);
    [DllImport(MM, ExactSpelling = true)] static extern uint waveOutClose(IntPtr hwo);

    /// --selftest 가 확인하는 값. 여기가 어긋나면 winmm 은 실패를 알려 주지 않고 그냥 안 울린다.
    public static (int Format, int Header) Sizes => (Marshal.SizeOf<WAVEFORMATEX>(), Marshal.SizeOf<WAVEHDR>());

    static readonly int HdrSize = Marshal.SizeOf<WAVEHDR>();
    static readonly int FlagsOffset = Marshal.OffsetOf<WAVEHDR>(nameof(WAVEHDR.dwFlags)).ToInt32();

    sealed class Slot
    {
        public IntPtr Dev, Hdr, Buf;
        public int Capacity;
        public bool Prepared;
        public long Stamp;
    }

    readonly Slot[] slots = new Slot[4];

    public WaveOut()
    {
        for (int i = 0; i < slots.Length; i++) slots[i] = new Slot { Hdr = Marshal.AllocHGlobal(HdrSize) };
    }

    readonly WAVEFORMATEX format = new()
    {
        wFormatTag = WAVE_FORMAT_PCM,
        nChannels = 1,
        nSamplesPerSec = Sound.SampleRate,
        nBlockAlign = 2,
        nAvgBytesPerSec = Sound.SampleRate * 2,
        wBitsPerSample = 16,
        cbSize = 0,
    };
    long tick;

    public void Play(ReadOnlySpan<byte> pcm)
    {
        if (pcm.IsEmpty) return;
        var s = Claim();
        if (s.Dev == IntPtr.Zero && waveOutOpen(out s.Dev, WAVE_MAPPER, in format, IntPtr.Zero, IntPtr.Zero, CALLBACK_NULL) != MMSYSERR_NOERROR)
        {
            // 다른 앱이 배타 모드로 잡고 있거나 출력 장치가 없다. 조용히 넘어간다 —
            // 소리 하나 때문에 키캡이 안 눌리면 안 된다.
            s.Dev = IntPtr.Zero;
            return;
        }

        if (s.Capacity < pcm.Length) // 헤더가 unprepare 된 상태에서만 온다 — 여기서 갈아도 안전하다.
        {
            if (s.Buf != IntPtr.Zero) Marshal.FreeHGlobal(s.Buf);
            s.Buf = Marshal.AllocHGlobal(pcm.Length);
            s.Capacity = pcm.Length;
        }
        unsafe { fixed (byte* p = pcm) Buffer.MemoryCopy(p, (void*)s.Buf, s.Capacity, pcm.Length); }

        // dwFlags 는 prepare 전에 0 이어야 한다 — 통째로 새 구조체를 써서 확실히 0 으로 둔다.
        Marshal.StructureToPtr(new WAVEHDR { lpData = s.Buf, dwBufferLength = (uint)pcm.Length }, s.Hdr, false);
        if (waveOutPrepareHeader(s.Dev, s.Hdr, (uint)HdrSize) != MMSYSERR_NOERROR) return;
        s.Prepared = true;
        waveOutWrite(s.Dev, s.Hdr, (uint)HdrSize);
        s.Stamp = ++tick;
    }

    /// 빈 슬롯. 넷 다 울리고 있으면 제일 오래된 걸 끊고 쓴다 — 초당 스무 번 넘게 눌러야 온다.
    Slot Claim()
    {
        Slot oldest = slots[0];
        foreach (var s in slots)
        {
            if (!s.Prepared || ((uint)Marshal.ReadInt32(s.Hdr, FlagsOffset) & WHDR_DONE) != 0)
            {
                Unprepare(s);
                return s;
            }
            if (s.Stamp < oldest.Stamp) oldest = s;
        }
        waveOutReset(oldest.Dev); // 남은 버퍼를 WHDR_DONE 으로 만든다 — 그래야 unprepare 가 통한다.
        Unprepare(oldest);
        return oldest;
    }

    void Unprepare(Slot s)
    {
        if (s.Prepared && s.Dev != IntPtr.Zero) waveOutUnprepareHeader(s.Dev, s.Hdr, (uint)HdrSize);
        s.Prepared = false;
    }

    /// 버퍼는 두고 엔드포인트만 놓는다. 다시 울릴 때 waveOutOpen 값만 다시 치르면 된다.
    public void CloseDevices()
    {
        foreach (var s in slots)
        {
            if (s.Dev == IntPtr.Zero) continue;
            waveOutReset(s.Dev); // 이걸 빼면 waveOutClose 가 WAVERR_STILLPLAYING 으로 실패한다.
            Unprepare(s);
            waveOutClose(s.Dev);
            s.Dev = IntPtr.Zero;
        }
    }
}
