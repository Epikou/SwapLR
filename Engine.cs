using System.Diagnostics;
using NAudio.CoreAudioApi;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;

namespace SwapLR;

public sealed record AudioDevice(string Id, string Name, bool Disabled)
{
    public string Label => Disabled ? $"{Name}  ({Loc.T("Disabled")})" : Name;
}

/// <summary>
/// Inversion gauche/droite pour tout le son de Windows, sans pilote.
/// Windows n'offre aucun réglage pour échanger les canaux d'une sortie. On fait donc un détour : une autre
/// sortie, où rien n'est branché (le « relais »), devient la sortie par défaut ; l'appli capte ce que Windows
/// y envoie, échange gauche et droite, et le rejoue sur l'enceinte.
/// </summary>
public sealed class Engine
{
    readonly object gate = new();
    Session? session;

    /// <summary>Échange des canaux ; modifiable pendant la lecture.</summary>
    public volatile bool Swap = true;

    public bool Running { get { var s = session; return s != null && !s.Failed; } }
    public bool Failed { get { var s = session; return s != null && s.Failed; } }
    /// <summary>Marge visée dans le tampon, et avance gardée dans la sortie (en périodes).</summary>
    public double MarginMs = 1.5;
    public int AheadPeriods = 1;
    /// <summary>Parler directement au pilote de l'enceinte : le retard le plus court, mais elle est réservée à SwapLR.</summary>
    public bool Exclusive = true;
    public int Late => session?.Late ?? 0;
    /// <summary>Une ligne de mesures pour le journal ; nul si l'inversion ne tourne pas.</summary>
    public string? Stats() => session?.Stats();

    public double LatencyMs => session?.Buffer.LatencyMs ?? 0;
    /// <summary>Retard ajouté, estimé : l'avance minimale gardée dans le tampon, plus le trajet vers l'enceinte.
    /// (Le niveau moyen du tampon est plus haut, mais ce surplus n'est que le découpage en blocs du relais.)</summary>
    public double TotalMs { get { var s = session; return s == null ? 0 : s.Buffer.FloorMs + s.PathMs; } }
    public string Info => session?.Info ?? "";
    public string Detail => session?.Detail ?? "";
    public int Underruns => session?.Buffer.Underruns ?? 0;

    // Mesures pour l'auto-test.
    public long FirstSignalTick => session?.FirstSignalTick ?? 0;
    public float Peak => session?.Peak ?? 0;
    public void ResetProbe() { var s = session; if (s != null) { s.FirstSignalTick = 0; s.Peak = 0; } }

    /// <param name="takeDefault">Faire du relais la sortie par défaut de Windows (faux pour l'auto-test).</param>
    /// <param name="mirrorVolume">Reporter le volume de Windows (réglé sur le relais) sur l'enceinte.</param>
    public void Start(string speakerId, string relayId, bool takeDefault = true, bool mirrorVolume = true)
    {
        lock (gate)
        {
            session?.Dispose();
            session = null;
            session = new Session(this, speakerId, relayId, takeDefault, mirrorVolume);
        }
    }

    public void Stop()
    {
        lock (gate)
        {
            session?.Dispose();
            session = null;
        }
    }

    // ------------------------------------------------------------------ périphériques

    public static List<AudioDevice> Speakers()
    {
        using var en = new MMDeviceEnumerator();
        return en.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active)
                 .Select(d => new AudioDevice(d.ID, d.FriendlyName, false)).ToList();
    }

    /// <summary>Sorties utilisables comme relais : actives ou désactivées, les sorties numériques d'abord
    /// (rien n'y est branché en général, elles restent donc muettes).</summary>
    public static List<AudioDevice> Relays(string? speakerId)
    {
        using var en = new MMDeviceEnumerator();
        return en.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active | DeviceState.Disabled)
                 .Where(d => d.ID != speakerId)
                 .Select(d => new AudioDevice(d.ID, d.FriendlyName, d.State != DeviceState.Active))
                 .OrderByDescending(d => IsSilentOutput(d.Name)).ThenBy(d => d.Disabled).ThenBy(d => d.Name)
                 .ToList();
    }

    public static bool IsSilentOutput(string name) =>
        name.Contains("Digital", StringComparison.OrdinalIgnoreCase) ||
        name.Contains("numérique", StringComparison.OrdinalIgnoreCase) ||
        name.Contains("SPDIF", StringComparison.OrdinalIgnoreCase) ||
        name.Contains("S/PDIF", StringComparison.OrdinalIgnoreCase);

    public static string? DefaultOutputId()
    {
        try
        {
            using var en = new MMDeviceEnumerator();
            return en.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia).ID;
        }
        catch (Exception) { return null; }
    }

    /// <summary>Si l'appli s'est arrêtée brutalement, Windows est resté sur le relais (donc sans son) :
    /// on lui rend l'enceinte.</summary>
    public static void RepairDefault(string? speakerId, string? relayId)
    {
        try
        {
            if (speakerId == null || relayId == null || DefaultOutputId() != relayId) return;
            using var en = new MMDeviceEnumerator();
            if (en.GetDevice(speakerId).State == DeviceState.Active) Policy.SetDefault(speakerId);
        }
        catch (Exception) { }
    }

    /// <summary>Petit son sur un seul côté de la sortie par défaut, pour vérifier à l'oreille.</summary>
    public static void Beep(bool left, string? deviceId = null, float gain = 0.25f, int ms = 700, double frequency = 660)
    {
        using var en = new MMDeviceEnumerator();
        var device = deviceId != null ? en.GetDevice(deviceId) : en.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
        int rate;
        using (var client = device.AudioClient) rate = client.MixFormat.SampleRate;
        using var output = new WasapiOut(device, AudioClientShareMode.Shared, true, 50);
        output.Init(new OneSide(rate, left, gain, ms, frequency));
        output.Play();
        var limit = Stopwatch.StartNew();
        while (output.PlaybackState == PlaybackState.Playing && limit.ElapsedMilliseconds < ms + 2000) Thread.Sleep(30);
    }

    /// <summary>Note pure sur un seul canal, avec une montée et une descente douces (pas de clic).</summary>
    sealed class OneSide : ISampleProvider
    {
        readonly int total, channel;
        readonly float gain;
        readonly double step;
        int position;

        public OneSide(int rate, bool left, float gain, int ms, double frequency)
        {
            WaveFormat = WaveFormat.CreateIeeeFloatWaveFormat(rate, 2);
            total = rate * ms / 1000;
            channel = left ? 0 : 1;
            this.gain = gain;
            step = 2 * Math.PI * frequency / rate;
        }

        public WaveFormat WaveFormat { get; }

        public int Read(float[] buffer, int offset, int count)
        {
            int frames = Math.Min(count / 2, total - position);
            int fade = WaveFormat.SampleRate / 50;
            for (int i = 0; i < frames; i++, position++)
            {
                float envelope = Math.Min(1f, Math.Min(position, total - position) / (float)fade);
                float value = (float)Math.Sin(step * position) * gain * envelope;
                buffer[offset + i * 2] = channel == 0 ? value : 0f;
                buffer[offset + i * 2 + 1] = channel == 1 ? value : 0f;
            }
            return frames * 2;
        }
    }

    // ------------------------------------------------------------------ session

    /// <summary>Capture du son d'une sortie, pilotée par événements (la capture standard de NAudio relit le son
    /// toutes les 50 ms, ce qui ajouterait autant de retard).</summary>
    public sealed class LoopbackCapture : WasapiCapture
    {
        public LoopbackCapture(MMDevice device) : base(device, true, 20) { }
        protected override AudioClientStreamFlags GetAudioClientStreamFlags() => AudioClientStreamFlags.Loopback;
    }

    sealed class Session : IDisposable
    {
        readonly Engine owner;
        readonly MMDeviceEnumerator enumerator = new();
        readonly MMDevice speaker, relay;
        readonly RenderStream? output, keepAlive;
        readonly CaptureStream? capture;
        readonly AudioEndpointVolume? relayVolume, speakerVolume;
        readonly bool tookDefault, relaySoftVolume, speakerSoftVolume;
        volatile bool disposing;
        volatile float gain = 1f;
        public int Late => output?.Late ?? 0;
        int clipped;
        float peakOut;

        public string Stats()
        {
            if (output == null || capture == null || relayVolume == null || speakerVolume == null) return "";
            float peak = peakOut;
            peakOut = 0;
            return $"{(Failed ? "ECHEC " : "")}mode={output.Mode} tardifs={output.Late} ecartLecture={output.TakeMaxGap():0.0}ms " +
                   $"ecartCapture={capture.TakeMaxGap():0.0}ms discontinus={capture.Discontinuities} " +
                   $"{Buffer.Stats()} gain={gain:0.000} crete={peak:0.000} satures={clipped} " +
                   $"relais={relayVolume.MasterVolumeLevel:0.0}dB/{relayVolume.MasterVolumeLevelScalar * 100:0}%{(relayVolume.Mute ? "/muet" : "")} " +
                   $"enceinte={speakerVolume.MasterVolumeLevel:0.0}dB/{speakerVolume.MasterVolumeLevelScalar * 100:0}%{(speakerVolume.Mute ? "/muet" : "")}";
        }

        public readonly DriftBuffer Buffer = null!;
        public readonly string Info = "";
        public string Detail = "";
        public readonly double PathMs;
        public volatile bool Failed;
        public long FirstSignalTick;
        public float Peak;

        public Session(Engine owner, string speakerId, string relayId, bool takeDefault, bool mirrorVolume)
        {
            this.owner = owner;
            speaker = enumerator.GetDevice(speakerId);
            if (speaker.State != DeviceState.Active) throw new InvalidOperationException(Loc.T("SpeakerMissing"));

            relay = enumerator.GetDevice(relayId);
            if (relay.State == DeviceState.Disabled)
            {
                // Sortie désactivée dans le panneau Son : on la réactive, puis on attend que Windows la monte.
                Policy.SetEnabled(relayId, true);
                var wait = Stopwatch.StartNew();
                while (relay.State != DeviceState.Active && wait.ElapsedMilliseconds < 4000)
                {
                    Thread.Sleep(150);
                    relay = enumerator.GetDevice(relayId);
                }
            }
            if (relay.State != DeviceState.Active) throw new InvalidOperationException(Loc.T("RelayMissing"));

            try
            {
                // Un flux muet reste ouvert sur le relais. Sans lui, Windows cesse de livrer le son capté dès
                // que plus rien ne joue. Ouvert en basse latence, il fait aussi tourner le relais par petits
                // blocs : le son capté arrive alors toutes les 2 à 3 ms au lieu de 10.
                keepAlive = new RenderStream(relayId);
                output = new RenderStream(speakerId, owner.Exclusive);
                capture = new CaptureStream(relayId);
                Buffer = new DriftBuffer(output.Rate, owner.MarginMs);
                // En exclusif, deux blocs sont en route vers l'enceinte ; en partagé, l'avance gardée plus le
                // bloc que Windows mélange.
                PathMs = output.Exclusive ? output.PeriodMs * 2 : output.PeriodMs * (owner.AheadPeriods + 1);
                Info = output.Mode;
                Detail = $"relais {capture.Rate} Hz {capture.Channels} canaux, enceinte {output.Rate} Hz {output.Channels} canaux";

                // Fréquences différentes entre les deux sorties : conversion au passage.
                Queue? queue = null;
                WdlResamplingSampleProvider? resampler = null;
                if (capture.Rate != output.Rate)
                {
                    queue = new Queue(capture.Rate);
                    resampler = new WdlResamplingSampleProvider(queue, output.Rate);
                }
                var converted = new float[8192];

                void Push(float[] block, int n)
                {
                    float g = gain;
                    if (g != 1f)
                        for (int i = 0; i < n; i++) block[i] *= g;
                    float peak = 0;
                    for (int i = 0; i < n; i++) { float a = Math.Abs(block[i]); if (a > peak) peak = a; }
                    if (peak > Peak) Peak = peak;
                    if (peak > peakOut) peakOut = peak;
                    if (peak > 1f) for (int i = 0; i < n; i++) if (Math.Abs(block[i]) > 1f) clipped++;
                    if (peak > 1e-4f && FirstSignalTick == 0) FirstSignalTick = Stopwatch.GetTimestamp();
                    if (owner.Swap)
                        for (int i = 0; i < n; i += 2) (block[i], block[i + 1]) = (block[i + 1], block[i]);
                    Buffer.Add(block, n);
                }

                void Fail() => Failed = true;
                keepAlive.Start(null, Fail);
                output.Start(Buffer, Fail, owner.AheadPeriods);
                capture.Start((block, n) =>
                {
                    if (resampler == null) { Push(block, n); return; }
                    queue!.Add(block, n);
                    int got;
                    while ((got = resampler.Read(converted, 0, converted.Length)) > 0) Push(converted, got - got % 2);
                }, Fail);

                // Volume. Les touches de volume agissent désormais sur le relais (la sortie par défaut) : chaque
                // changement est recopié sur l'enceinte, qui reste la référence. Deux cas demandent un gain
                // appliqué ici, au passage du son :
                // - le relais n'a pas de volume matériel : Windows baisse alors le son AVANT la capture, il
                //   faut annuler cette baisse, sinon le volume serait appliqué deux fois ;
                // - l'enceinte n'a pas de volume matériel et joue en exclusif : Windows ne s'en occupe plus.
                relayVolume = relay.AudioEndpointVolume;
                speakerVolume = speaker.AudioEndpointVolume;
                relaySoftVolume = (relayVolume.HardwareSupport & EEndpointHardwareSupport.Volume) == 0;
                speakerSoftVolume = output.Exclusive && (speakerVolume.HardwareSupport & EEndpointHardwareSupport.Volume) == 0;
                Detail += $" ; volume matériel : relais {(relaySoftVolume ? "non" : "oui")}, enceinte {((speakerVolume.HardwareSupport & EEndpointHardwareSupport.Volume) != 0 ? "oui" : "non")}";
                this.mirrorVolume = mirrorVolume;
                if (mirrorVolume)
                {
                    relayVolume.MasterVolumeLevelScalar = speakerVolume.MasterVolumeLevelScalar;
                    relayVolume.Mute = speakerVolume.Mute;
                }
                relayVolume.OnVolumeNotification += OnRelayVolume;
                speakerVolume.OnVolumeNotification += OnSpeakerVolume;
                UpdateGain();

                if (takeDefault)
                {
                    Policy.SetDefault(relay.ID);
                    tookDefault = true;
                }
            }
            catch (Exception)
            {
                Dispose();
                throw;
            }
        }

        /// <summary>File d'attente lue par le convertisseur de fréquence.</summary>
        sealed class Queue : ISampleProvider
        {
            readonly float[] data;
            int count;

            public Queue(int rate)
            {
                WaveFormat = WaveFormat.CreateIeeeFloatWaveFormat(rate, 2);
                data = new float[rate * 2];
            }

            public WaveFormat WaveFormat { get; }

            public void Add(float[] block, int n)
            {
                n = Math.Min(n, data.Length - count);
                Array.Copy(block, 0, data, count, n);
                count += n;
            }

            public int Read(float[] buffer, int offset, int n)
            {
                n = Math.Min(n - n % 2, count);
                Array.Copy(data, 0, buffer, offset, n);
                count -= n;
                Array.Copy(data, n, data, 0, count);
                return n;
            }
        }

        readonly bool mirrorVolume;

        void OnRelayVolume(AudioVolumeNotificationData data)
        {
            float level = data.MasterVolume;
            bool muted = data.Muted;
            // Hors de la notification elle-même : toucher au volume depuis son propre rappel peut bloquer.
            ThreadPool.QueueUserWorkItem(_ =>
            {
                try
                {
                    if (disposing || speakerVolume == null) return;
                    if (mirrorVolume)
                    {
                        speakerVolume.MasterVolumeLevelScalar = level;
                        speakerVolume.Mute = muted;
                    }
                    UpdateGain();
                }
                catch (Exception) { }
            });
        }

        void OnSpeakerVolume(AudioVolumeNotificationData data) => ThreadPool.QueueUserWorkItem(_ =>
        {
            try { if (!disposing) UpdateGain(); } catch (Exception) { }
        });

        void UpdateGain()
        {
            if (relayVolume == null || speakerVolume == null) return;
            double db = 0;
            if (relaySoftVolume) db -= Math.Max(relayVolume.MasterVolumeLevel, -70f);
            bool silent = false;
            if (speakerSoftVolume)
            {
                db += speakerVolume.MasterVolumeLevel;
                silent = speakerVolume.Mute;
            }
            gain = silent ? 0f : (float)Math.Pow(10, db / 20);
        }

        public void Dispose()
        {
            disposing = true;
            try { if (relayVolume != null) relayVolume.OnVolumeNotification -= OnRelayVolume; } catch (Exception) { }
            try { if (speakerVolume != null) speakerVolume.OnVolumeNotification -= OnSpeakerVolume; } catch (Exception) { }

            // On ne rend la sortie par défaut à l'enceinte que si elle est toujours sur le relais : si
            // l'utilisateur a choisi autre chose entre-temps (un casque), on respecte son choix.
            try
            {
                if (tookDefault && DefaultOutputId() == relay.ID && enumerator.GetDevice(speaker.ID).State == DeviceState.Active)
                    Policy.SetDefault(speaker.ID);
            }
            catch (Exception) { }

            try { capture?.Dispose(); } catch (Exception) { }
            try { output?.Dispose(); } catch (Exception) { }
            try { keepAlive?.Dispose(); } catch (Exception) { }
            try { enumerator.Dispose(); } catch (Exception) { }
        }
    }

    // ------------------------------------------------------------------ tampon

    /// <summary>
    /// Petit tampon entre la capture et la lecture. Les deux sorties n'ont pas la même horloge : sans
    /// correction, le tampon finirait par se vider ou par gonfler. Il mesure en continu son niveau le plus bas
    /// (le « plancher ») et le ramène vers la marge voulue en sautant ou en répétant une paire d'échantillons
    /// sur 48 au plus (2 %, inaudible).
    /// </summary>
    public sealed class DriftBuffer : ISampleProvider
    {
        readonly float[] ring;
        readonly object gate = new();
        readonly int rate, margin;
        int extra, read, count, toDrop, toAdd, phase;
        int shortMin = int.MaxValue, longMin = int.MaxValue;
        long shortStart, longStart, lastUnderrun = Environment.TickCount64;
        bool buffering = true;
        int underruns;
        double average, sum, floor;
        int reads;

        public DriftBuffer(int rate, double marginMs)
        {
            this.rate = rate;
            WaveFormat = WaveFormat.CreateIeeeFloatWaveFormat(rate, 2);
            ring = new float[rate * 2 * 2];
            margin = ToSamples(marginMs);
        }

        public WaveFormat WaveFormat { get; }
        /// <summary>Niveau moyen du tampon sur la dernière seconde, en millisecondes.</summary>
        public double LatencyMs { get { lock (gate) return average / 2 * 1000.0 / rate; } }
        /// <summary>Niveau le plus bas atteint sur la dernière seconde : l'avance réelle du son.</summary>
        public double FloorMs { get { lock (gate) return floor / 2 * 1000.0 / rate; } }
        public int Underruns { get { lock (gate) return underruns; } }
        long added, dropped;
        int skips;
        public string Stats()
        {
            lock (gate)
                return $"vide={underruns} sauts={skips} plancher={floor / 2 * 1000.0 / rate:0.0}ms moyen={average / 2 * 1000.0 / rate:0.0}ms " +
                       $"marge+={extra / 2 * 1000.0 / rate:0.0}ms ajoutes={added} retires={dropped}";
        }

        int ToSamples(double ms) => (int)(rate * ms / 1000) * 2;

        // Avance reconstituée avant de (re)jouer.
        int Refill => margin + extra + ToSamples(1);

        public void Add(float[] pcm, int n)
        {
            lock (gate)
            {
                // Gros retard accumulé (l'ordinateur a calé un instant) : on saute au son le plus récent.
                if (count + n > Refill + ToSamples(60))
                {
                    int skip = count + n - Refill;
                    skip = Math.Min(skip - skip % 2, count);
                    read = (read + skip) % ring.Length;
                    count -= skip;
                    skips++;
                }

                int write = (read + count) % ring.Length;
                int first = Math.Min(n, ring.Length - write);
                Array.Copy(pcm, 0, ring, write, first);
                Array.Copy(pcm, first, ring, 0, n - first);
                count += n;
                if (buffering && count >= Refill)
                {
                    buffering = false;
                    shortStart = longStart = Environment.TickCount64;
                    shortMin = longMin = int.MaxValue;
                }
            }
        }

        public int Read(float[] buffer, int offset, int n)
        {
            lock (gate)
            {
                if (buffering)
                {
                    for (int i = 0; i < n; i++) buffer[offset + i] = 0f;
                    return n;
                }

                bool starved = false;
                int o = offset, end = offset + n - 1;
                while (o < end)
                {
                    if (count >= 2)
                    {
                        float left = ring[read], right = ring[read + 1];
                        buffer[o++] = left;
                        buffer[o++] = right;
                        read += 2;
                        if (read >= ring.Length) read = 0;
                        count -= 2;

                        if (++phase >= 48)
                        {
                            phase = 0;
                            if (toDrop > 0 && count >= 2)
                            {
                                read += 2;
                                if (read >= ring.Length) read = 0;
                                count -= 2;
                                toDrop -= 2;
                                dropped++;
                            }
                            else if (toAdd > 0 && o < end)
                            {
                                buffer[o++] = left;
                                buffer[o++] = right;
                                toAdd -= 2;
                                added++;
                            }
                        }
                    }
                    else
                    {
                        starved = true;
                        buffer[o++] = 0f;
                        buffer[o++] = 0f;
                    }
                }
                if (o < offset + n) buffer[o] = 0f;

                long now = Environment.TickCount64;
                if (starved)
                {
                    // Tampon vide : silence, un peu plus de marge, puis on reconstitue l'avance.
                    buffering = true;
                    underruns++;
                    lastUnderrun = now;
                    extra = Math.Min(extra + ToSamples(1.5), ToSamples(40));
                    toDrop = toAdd = 0;
                    return n;
                }

                if (count < shortMin) shortMin = count;
                if (count < longMin) longMin = count;
                sum += count + n / 2.0;     // niveau à mi-lecture
                reads++;

                // Fenêtre courte : le plancher passe sous la marge, on regonfle avant que le tampon ne se vide.
                if (now - shortStart >= 1000)
                {
                    floor = shortMin;
                    int lack = margin + extra - shortMin;
                    if (lack > ToSamples(0.5))
                    {
                        toAdd = lack - lack % 2;
                        toDrop = 0;
                        longMin = int.MaxValue;
                        longStart = now;
                    }
                    shortMin = int.MaxValue;
                    shortStart = now;
                    average = sum / Math.Max(1, reads);
                    sum = 0;
                    reads = 0;
                }

                // Fenêtre longue : le plancher dépasse la marge, cet excédent n'est que du retard.
                if (now - longStart >= 5000)
                {
                    int excess = longMin - (margin + extra);
                    toDrop = excess > ToSamples(1) && toAdd == 0 ? excess - excess % 2 : 0;
                    longMin = int.MaxValue;
                    longStart = now;

                    // Une minute sans trou : on rend un peu de la marge ajoutée.
                    if (extra > 0 && now - lastUnderrun > 60_000)
                    {
                        extra = Math.Max(0, extra - ToSamples(0.5));
                        lastUnderrun = now;
                    }
                }
                return n;
            }
        }
    }
}
