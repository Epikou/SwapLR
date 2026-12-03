using System.Runtime.InteropServices;

namespace SwapLR;

/// <summary>
/// Flux audio Windows (WASAPI) écrits à la main pour le retard le plus court possible. Depuis Windows 10, une
/// sortie peut tourner par blocs de 2 à 3 ms au lieu de 10 (IAudioClient3) quand son pilote le permet ; les
/// bibliothèques courantes ne proposent pas ce mode, et gardent en plus un tampon plein côté lecture.
/// </summary>
static class Wasapi
{
    // Créé par son identifiant : NAudio déclare déjà une classe pour cet objet, et .NET n'en admet qu'une.
    static readonly Type DeviceEnumerator = Type.GetTypeFromCLSID(new Guid("BCDE0395-E52F-467C-8E3D-C4579291692E"))!;

    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IMMDeviceEnumerator
    {
        [PreserveSig] int EnumAudioEndpoints(int flow, int mask, out IntPtr devices);
        [PreserveSig] int GetDefaultAudioEndpoint(int flow, int role, out IntPtr device);
        [PreserveSig] int GetDevice([MarshalAs(UnmanagedType.LPWStr)] string id, out IMMDevice device);
    }

    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IMMDevice
    {
        [PreserveSig] int Activate(ref Guid iid, int context, IntPtr parameters, [MarshalAs(UnmanagedType.IUnknown)] out object instance);
    }

    [ComImport, Guid("7ED4EE07-8E67-4CD4-8C1A-2B7A5987AD42"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IAudioClient3
    {
        // IAudioClient
        [PreserveSig] int Initialize(int shareMode, int flags, long bufferDuration, long periodicity, IntPtr format, IntPtr session);
        [PreserveSig] int GetBufferSize(out uint frames);
        [PreserveSig] int GetStreamLatency(out long latency);
        [PreserveSig] int GetCurrentPadding(out uint frames);
        [PreserveSig] int IsFormatSupported(int shareMode, IntPtr format, out IntPtr closest);
        [PreserveSig] int GetMixFormat(out IntPtr format);
        [PreserveSig] int GetDevicePeriod(out long defaultPeriod, out long minimumPeriod);
        [PreserveSig] int Start();
        [PreserveSig] int Stop();
        [PreserveSig] int Reset();
        [PreserveSig] int SetEventHandle(IntPtr handle);
        [PreserveSig] int GetService(ref Guid iid, [MarshalAs(UnmanagedType.IUnknown)] out object service);
        // IAudioClient2
        [PreserveSig] int IsOffloadCapable(int category, out int capable);
        [PreserveSig] int SetClientProperties(IntPtr properties);
        [PreserveSig] int GetBufferSizeLimits(IntPtr format, int eventDriven, out long minimum, out long maximum);
        // IAudioClient3
        [PreserveSig] int GetSharedModeEnginePeriod(IntPtr format, out uint defaultFrames, out uint fundamentalFrames, out uint minFrames, out uint maxFrames);
        [PreserveSig] int GetCurrentSharedModeEnginePeriod(out IntPtr format, out uint currentFrames);
        [PreserveSig] int InitializeSharedAudioStream(int flags, uint periodFrames, IntPtr format, IntPtr session);
    }

    [ComImport, Guid("F294ACFC-3146-4483-A7BF-ADDCA7C260E2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IAudioRenderClient
    {
        [PreserveSig] int GetBuffer(uint frames, out IntPtr data);
        [PreserveSig] int ReleaseBuffer(uint frames, int flags);
    }

    [ComImport, Guid("C8ADBD64-E71E-48A0-A4DE-185C395CD317"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IAudioCaptureClient
    {
        [PreserveSig] int GetBuffer(out IntPtr data, out uint frames, out int flags, out long devicePosition, out long counterPosition);
        [PreserveSig] int ReleaseBuffer(uint frames);
        [PreserveSig] int GetNextPacketSize(out uint frames);
    }

    public const int Loopback = 0x00020000, EventCallback = 0x00040000, Silent = 0x2;

    public static IAudioClient3 Activate(string deviceId)
    {
        var enumerator = (IMMDeviceEnumerator)Activator.CreateInstance(DeviceEnumerator)!;
        try
        {
            Marshal.ThrowExceptionForHR(enumerator.GetDevice(deviceId, out var device));
            try
            {
                var iid = typeof(IAudioClient3).GUID;
                Marshal.ThrowExceptionForHR(device.Activate(ref iid, 23 /* CLSCTX_ALL */, IntPtr.Zero, out object client));
                return (IAudioClient3)client;
            }
            finally { Marshal.ReleaseComObject(device); }
        }
        finally { Marshal.ReleaseComObject(enumerator); }
    }

    /// <summary>Format de mélange de la sortie (toujours des flottants 32 bits en mode partagé).</summary>
    public static (IntPtr format, int channels, int rate) MixFormat(IAudioClient3 client)
    {
        Marshal.ThrowExceptionForHR(client.GetMixFormat(out IntPtr format));
        int channels = Marshal.ReadInt16(format, 2), rate = Marshal.ReadInt32(format, 4), bits = Marshal.ReadInt16(format, 14);
        if (bits != 32) { Marshal.FreeCoTaskMem(format); throw new NotSupportedException("Format audio inattendu."); }
        return (format, channels, rate);
    }
}

/// <summary>
/// Lecture sur une sortie avec le moins d'avance possible. Trois modes, du plus rapide au plus lent :
/// exclusif (l'appli parle directement au pilote, par blocs de quelques millisecondes), partagé basse latence,
/// partagé ordinaire (blocs de 10 ms).
/// </summary>
sealed class RenderStream : IDisposable
{
    enum Sample { Float32, Pcm16, Pcm24In32, Pcm32, Pcm24 }

    Wasapi.IAudioClient3 client;
    readonly Wasapi.IAudioRenderClient render;
    readonly AutoResetEvent ready = new(false);
    readonly uint bufferFrames;
    readonly Sample sample = Sample.Float32;
    Thread? thread;
    volatile bool stop;
    int late;
    double maxGap;

    /// <summary>Plus long intervalle entre deux réveils du pilote depuis la dernière lecture de cette valeur (ms).</summary>
    public double TakeMaxGap() { double g = maxGap; maxGap = 0; return g; }

    public int Rate { get; }
    public int Channels { get; }
    public int PeriodFrames { get; }
    public bool Exclusive { get; }
    public bool LowLatency { get; }
    public double PeriodMs => PeriodFrames * 1000.0 / Rate;
    /// <summary>Réveils arrivés trop tard pour remplir la sortie à temps (coupure probable).</summary>
    public int Late => late;
    public string Mode => Exclusive ? $"exclusif {PeriodMs:0.#} ms" : LowLatency ? $"basse latence {PeriodMs:0.#} ms" : $"partagé {PeriodMs:0.#} ms";

    public RenderStream(string deviceId, bool exclusive = false)
    {
        client = Wasapi.Activate(deviceId);
        var (format, channels, rate) = Wasapi.MixFormat(client);
        try
        {
            Rate = rate;
            Channels = channels;
            if (exclusive && TryExclusive(deviceId, rate, out sample, out int frames))
            {
                Exclusive = true;
                Channels = 2;
                PeriodFrames = frames;
            }
            else if (client.GetSharedModeEnginePeriod(format, out uint normal, out _, out uint minimum, out _) >= 0 && minimum > 0 &&
                     client.InitializeSharedAudioStream(Wasapi.EventCallback, minimum, format, IntPtr.Zero) >= 0)
            {
                // Mode basse latence : la plus petite période que le pilote accepte.
                PeriodFrames = (int)minimum;
                LowLatency = minimum < normal;
            }
            else
            {
                Marshal.ThrowExceptionForHR(client.Initialize(0, Wasapi.EventCallback, 0, 0, format, IntPtr.Zero));
                Marshal.ThrowExceptionForHR(client.GetDevicePeriod(out long period, out _));
                PeriodFrames = (int)(rate * period / 10_000_000);
            }
        }
        finally { Marshal.FreeCoTaskMem(format); }

        Marshal.ThrowExceptionForHR(client.GetBufferSize(out bufferFrames));
        Marshal.ThrowExceptionForHR(client.SetEventHandle(ready.SafeWaitHandle.DangerousGetHandle()));
        var iid = typeof(Wasapi.IAudioRenderClient).GUID;
        Marshal.ThrowExceptionForHR(client.GetService(ref iid, out object service));
        render = (Wasapi.IAudioRenderClient)service;
    }

    /// <summary>Cherche un format que le pilote accepte en direct, puis ouvre la sortie avec sa plus petite période.</summary>
    bool TryExclusive(string deviceId, int rate, out Sample chosen, out int frames)
    {
        chosen = Sample.Float32;
        frames = 0;
        if (client.GetDevicePeriod(out _, out long minimum) < 0) return false;
        long period = Math.Max(minimum, 20_000);    // pas moins de 2 ms : en dessous, le moindre retard s'entend

        foreach (var candidate in new[] { Sample.Pcm24In32, Sample.Pcm32, Sample.Pcm24, Sample.Pcm16, Sample.Float32 })
        {
            IntPtr format = BuildFormat(candidate, rate);
            try
            {
                if (client.IsFormatSupported(1, format, out _) != 0) continue;
                int hr = client.Initialize(1, Wasapi.EventCallback, period, period, format, IntPtr.Zero);
                if (hr == unchecked((int)0x88890019))   // taille de tampon non alignée : le pilote indique la bonne
                {
                    client.GetBufferSize(out uint aligned);
                    long exact = (long)(10_000_000.0 * aligned / rate + 0.5);
                    Reopen(deviceId);
                    hr = client.Initialize(1, Wasapi.EventCallback, exact, exact, format, IntPtr.Zero);
                }
                if (hr >= 0)
                {
                    client.GetBufferSize(out uint size);
                    chosen = candidate;
                    frames = (int)size;
                    return true;
                }
                Reopen(deviceId);
            }
            finally { Marshal.FreeCoTaskMem(format); }
        }
        return false;
    }

    void Reopen(string deviceId)
    {
        try { Marshal.ReleaseComObject(client); } catch (Exception) { }
        client = Wasapi.Activate(deviceId);
    }

    /// <summary>WAVEFORMATEXTENSIBLE stéréo.</summary>
    static IntPtr BuildFormat(Sample sample, int rate)
    {
        int container = sample switch { Sample.Pcm16 => 16, Sample.Pcm24 => 24, _ => 32 };
        int valid = sample switch { Sample.Pcm16 => 16, Sample.Pcm24 or Sample.Pcm24In32 => 24, _ => 32 };
        int align = 2 * container / 8;
        IntPtr p = Marshal.AllocCoTaskMem(40);
        Marshal.WriteInt16(p, 0, unchecked((short)0xFFFE));
        Marshal.WriteInt16(p, 2, 2);
        Marshal.WriteInt32(p, 4, rate);
        Marshal.WriteInt32(p, 8, rate * align);
        Marshal.WriteInt16(p, 12, (short)align);
        Marshal.WriteInt16(p, 14, (short)container);
        Marshal.WriteInt16(p, 16, 22);
        Marshal.WriteInt16(p, 18, (short)valid);
        Marshal.WriteInt32(p, 20, 3);       // avant gauche + avant droite
        var sub = new Guid(sample == Sample.Float32 ? "00000003-0000-0010-8000-00aa00389b71" : "00000001-0000-0010-8000-00aa00389b71");
        Marshal.Copy(sub.ToByteArray(), 0, p + 24, 16);
        return p;
    }

    /// <param name="source">Son à jouer (stéréo entrelacé) ; nul pour du silence.</param>
    /// <param name="aheadPeriods">Avance gardée dans la sortie en mode partagé, en périodes.</param>
    public void Start(Engine.DriftBuffer? source, Action failed, int aheadPeriods = 1)
    {
        thread = new Thread(() =>
        {
            using var priority = Realtime.AudioThread();
            try
            {
                if (Exclusive) RunExclusive(source);
                else RunShared(source, aheadPeriods);
            }
            catch (Exception) { if (!stop) failed(); }
        }) { IsBackground = true, Name = "lecture", Priority = ThreadPriority.Highest };
        thread.Start();
    }

    void RunShared(Engine.DriftBuffer? source, int aheadPeriods)
    {
        uint target = (uint)Math.Min(bufferFrames, (long)PeriodFrames * aheadPeriods);
        var stereo = new float[bufferFrames * 2];
        var wide = Channels == 2 ? stereo : new float[bufferFrames * Channels];
        Marshal.ThrowExceptionForHR(client.Start());
        while (!stop)
        {
            ready.WaitOne(100);
            if (stop) break;
            Marshal.ThrowExceptionForHR(client.GetCurrentPadding(out uint padding));
            if (padding >= target) continue;
            uint frames = target - padding;
            Marshal.ThrowExceptionForHR(render.GetBuffer(frames, out IntPtr data));
            if (source == null)
            {
                Marshal.ThrowExceptionForHR(render.ReleaseBuffer(frames, Wasapi.Silent));
                continue;
            }
            source.Read(stereo, 0, (int)frames * 2);
            if (Channels == 1)
                for (int i = 0; i < frames; i++) wide[i] = (stereo[i * 2] + stereo[i * 2 + 1]) * 0.5f;
            else if (Channels > 2)
            {
                Array.Clear(wide, 0, (int)frames * Channels);
                for (int i = 0; i < frames; i++)
                {
                    wide[i * Channels] = stereo[i * 2];
                    wide[i * Channels + 1] = stereo[i * 2 + 1];
                }
            }
            Marshal.Copy(wide, 0, data, (int)frames * Channels);
            Marshal.ThrowExceptionForHR(render.ReleaseBuffer(frames, 0));
        }
    }

    void RunExclusive(Engine.DriftBuffer? source)
    {
        int count = (int)bufferFrames * 2;
        var stereo = new float[count];
        int width = sample switch { Sample.Pcm16 => 2, Sample.Pcm24 => 3, _ => 4 };
        var bytes = new byte[count * width];

        // Premier bloc de silence, puis un bloc entier à chaque réveil du pilote.
        Marshal.ThrowExceptionForHR(render.GetBuffer(bufferFrames, out _));
        Marshal.ThrowExceptionForHR(render.ReleaseBuffer(bufferFrames, Wasapi.Silent));
        Marshal.ThrowExceptionForHR(client.Start());
        long last = System.Diagnostics.Stopwatch.GetTimestamp();
        double limit = PeriodMs * 1.9;
        while (!stop)
        {
            if (!ready.WaitOne(200)) continue;
            if (stop) break;
            long now = System.Diagnostics.Stopwatch.GetTimestamp();
            double gap = (now - last) * 1000.0 / System.Diagnostics.Stopwatch.Frequency;
            if (gap > limit) late++;
            if (gap > maxGap) maxGap = gap;
            last = now;

            Marshal.ThrowExceptionForHR(render.GetBuffer(bufferFrames, out IntPtr data));
            if (source == null)
            {
                Marshal.ThrowExceptionForHR(render.ReleaseBuffer(bufferFrames, Wasapi.Silent));
                continue;
            }
            source.Read(stereo, 0, count);
            Convert(stereo, bytes, count);
            Marshal.Copy(bytes, 0, data, bytes.Length);
            Marshal.ThrowExceptionForHR(render.ReleaseBuffer(bufferFrames, 0));
        }
    }

    void Convert(float[] input, byte[] output, int count)
    {
        switch (sample)
        {
            case Sample.Float32:
                Buffer.BlockCopy(input, 0, output, 0, count * 4);
                break;
            case Sample.Pcm16:
            {
                var target = MemoryMarshal.Cast<byte, short>(output.AsSpan());
                for (int i = 0; i < count; i++) target[i] = (short)Math.Round(Math.Clamp(input[i], -1f, 1f) * 32767f);
                break;
            }
            case Sample.Pcm24In32:
            {
                var target = MemoryMarshal.Cast<byte, int>(output.AsSpan());
                for (int i = 0; i < count; i++) target[i] = (int)Math.Round(Math.Clamp(input[i], -1f, 1f) * 8388607.0) << 8;
                break;
            }
            case Sample.Pcm32:
            {
                var target = MemoryMarshal.Cast<byte, int>(output.AsSpan());
                for (int i = 0; i < count; i++) target[i] = (int)Math.Round(Math.Clamp(input[i], -1f, 1f) * 2147483647.0);
                break;
            }
            case Sample.Pcm24:
                for (int i = 0; i < count; i++)
                {
                    int value = (int)Math.Round(Math.Clamp(input[i], -1f, 1f) * 8388607.0);
                    output[i * 3] = (byte)value;
                    output[i * 3 + 1] = (byte)(value >> 8);
                    output[i * 3 + 2] = (byte)(value >> 16);
                }
                break;
        }
    }

    public void Dispose()
    {
        stop = true;
        ready.Set();
        thread?.Join(1000);
        try { client.Stop(); } catch (Exception) { }
        try { Marshal.ReleaseComObject(render); } catch (Exception) { }
        try { Marshal.ReleaseComObject(client); } catch (Exception) { }
        ready.Dispose();
    }
}

/// <summary>Capture de ce que Windows envoie à une sortie.</summary>
sealed class CaptureStream : IDisposable
{
    readonly Wasapi.IAudioClient3 client;
    readonly Wasapi.IAudioCaptureClient capture;
    readonly AutoResetEvent ready = new(false);
    Thread? thread;
    volatile bool stop;
    int discontinuities;
    double maxGap;

    /// <summary>Blocs que Windows signale comme discontinus (du son a été perdu avant la capture).</summary>
    public int Discontinuities => discontinuities;
    /// <summary>Plus long intervalle entre deux blocs captés depuis la dernière lecture (ms).</summary>
    public double TakeMaxGap() { double g = maxGap; maxGap = 0; return g; }

    public int Rate { get; }
    public int Channels { get; }

    public CaptureStream(string deviceId)
    {
        client = Wasapi.Activate(deviceId);
        var (format, channels, rate) = Wasapi.MixFormat(client);
        try
        {
            Rate = rate;
            Channels = channels;
            Marshal.ThrowExceptionForHR(client.Initialize(0, Wasapi.Loopback | Wasapi.EventCallback, 2_000_000, 0, format, IntPtr.Zero));
        }
        finally { Marshal.FreeCoTaskMem(format); }

        Marshal.ThrowExceptionForHR(client.SetEventHandle(ready.SafeWaitHandle.DangerousGetHandle()));
        var iid = typeof(Wasapi.IAudioCaptureClient).GUID;
        Marshal.ThrowExceptionForHR(client.GetService(ref iid, out object service));
        capture = (Wasapi.IAudioCaptureClient)service;
    }

    /// <param name="received">Reçoit chaque bloc en stéréo entrelacé (tableau, nombre de valeurs).</param>
    public void Start(Action<float[], int> received, Action failed)
    {
        thread = new Thread(() =>
        {
            using var priority = Realtime.AudioThread();
            try
            {
                var raw = new float[Rate * Channels];
                var stereo = new float[Rate * 2];
                Marshal.ThrowExceptionForHR(client.Start());
                long last = System.Diagnostics.Stopwatch.GetTimestamp();
                bool first = true;
                while (!stop)
                {
                    ready.WaitOne(20);
                    while (!stop)
                    {
                        Marshal.ThrowExceptionForHR(capture.GetNextPacketSize(out uint next));
                        if (next == 0) break;
                        Marshal.ThrowExceptionForHR(capture.GetBuffer(out IntPtr data, out uint frames, out int flags, out _, out _));
                        long now = System.Diagnostics.Stopwatch.GetTimestamp();
                        double gap = (now - last) * 1000.0 / System.Diagnostics.Stopwatch.Frequency;
                        if (gap > maxGap) maxGap = gap;
                        last = now;
                        if ((flags & 1) != 0 && !first) discontinuities++;
                        first = false;
                        int n = (int)Math.Min(frames, (uint)(raw.Length / Channels));
                        if ((flags & Wasapi.Silent) != 0) Array.Clear(stereo, 0, n * 2);
                        else if (Channels == 2) Marshal.Copy(data, stereo, 0, n * 2);
                        else
                        {
                            Marshal.Copy(data, raw, 0, n * Channels);
                            for (int i = 0; i < n; i++)
                            {
                                stereo[i * 2] = raw[i * Channels];
                                stereo[i * 2 + 1] = Channels > 1 ? raw[i * Channels + 1] : raw[i];
                            }
                        }
                        Marshal.ThrowExceptionForHR(capture.ReleaseBuffer(frames));
                        received(stereo, n * 2);
                    }
                }
            }
            catch (Exception) { if (!stop) failed(); }
        }) { IsBackground = true, Name = "capture", Priority = ThreadPriority.Highest };
        thread.Start();
    }

    public void Dispose()
    {
        stop = true;
        ready.Set();
        thread?.Join(1000);
        try { client.Stop(); } catch (Exception) { }
        try { Marshal.ReleaseComObject(capture); } catch (Exception) { }
        try { Marshal.ReleaseComObject(client); } catch (Exception) { }
        ready.Dispose();
    }
}
