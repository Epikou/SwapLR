using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using NAudio.CoreAudioApi;

namespace SwapLR;

static class Program
{
    [STAThread]
    static int Main(string[] args)
    {
        Realtime.ConfigureProcess();

        // Contrôle du dictionnaire de textes (développement).
        int check = Array.IndexOf(args, "--loccheck");
        if (check >= 0)
        {
            var problems = Loc.Check();
            if (Loc.T("__absente__") != "__absente__") problems.Add("une clé inconnue doit renvoyer la clé");
            Loc.Language = "xx";
            if (Loc.T("Start") != "Turn on") problems.Add("une langue inconnue doit donner l'anglais");
            foreach (var (code, _) in Loc.Languages)
            {
                Loc.Language = code;
                try { Loc.T("Delay", 9); Loc.T("UpdAvailable", "1.0"); Loc.T("UpdFailed", "x"); Loc.T("UpdCheckFailed", "x"); Loc.T("UpdDownloading", 50); }
                catch (Exception ex) { problems.Add($"{code} : {ex.Message}"); }
            }
            File.WriteAllText(args[check + 1], problems.Count == 0 ? $"OK {Loc.Count} clés" : string.Join("\n", problems));
            return problems.Count == 0 ? 0 : 1;
        }

        // Mise à jour sans interface (développement) : installe la dernière version publiée si elle est plus récente.
        int update = Array.IndexOf(args, "--selfupdate");
        if (update >= 0)
        {
            string result;
            try
            {
                var latest = Updater.GetLatestAsync().GetAwaiter().GetResult();
                if (latest == null) result = "aucune version publiée";
                else if (!Updater.IsNewer(latest)) result = $"à jour ({Updater.CurrentText}, publiée {latest.Tag})";
                else
                {
                    string file = Updater.DownloadAsync(latest, _ => { }).GetAwaiter().GetResult();
                    Updater.ApplyAndRestart(file, minimized: true);
                    result = $"{Updater.CurrentText} -> {latest.Tag} installée, relancée";
                }
            }
            catch (Exception ex) { result = "ERREUR : " + ex; }
            File.WriteAllText(args[update + 1], result);
            return 0;
        }

        int test = Array.IndexOf(args, "--selftest");
        if (test >= 0) return SelfTest(args[test + 1], args.Length > test + 2 ? args[test + 2] : null);

        // Une seule instance : une deuxième demande à la première d'afficher sa fenêtre, puis s'arrête.
        using var mutex = new Mutex(false, "SwapLR.Instance");
        using var showEvent = new EventWaitHandle(false, EventResetMode.AutoReset, "SwapLR.Show");
        bool owned;
        bool updated = args.Contains("--updated");
        try { owned = mutex.WaitOne(updated ? 15000 : 0); }       // après une mise à jour, on attend la fin de l'ancienne
        catch (AbandonedMutexException) { owned = true; }
        if (!owned)
        {
            showEvent.Set();
            return 0;
        }

        try
        {
            Updater.CleanUp();
            Settings.RefreshAutostartPath();
            var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            app.DispatcherUnhandledException += (_, e) => e.Handled = true;

            var loaded = Settings.Load();
            int lang = Array.IndexOf(args, "--lang");       // pour les images de contrôle
            if (lang >= 0) loaded.Language = args[lang + 1];
            var window = new MainWindow(loaded);
            app.SessionEnding += (_, _) => window.ReleaseNow();
            AppDomain.CurrentDomain.ProcessExit += (_, _) => window.ReleaseNow();

            var listener = new Thread(() =>
            {
                while (showEvent.WaitOne())
                    window.Dispatcher.BeginInvoke(window.ShowFromTray);
            }) { IsBackground = true, Name = "instance" };
            listener.Start();

            if (!args.Contains("--tray")) window.ShowFromTray();

            // Image de la fenêtre, pour vérifier l'interface sans capture d'écran.
            int shot = Array.IndexOf(args, "--shot");
            if (shot >= 0)
            {
                string path = args[shot + 1];
                window.ContentRendered += (_, _) => window.Dispatcher.BeginInvoke(() =>
                {
                    var root = (FrameworkElement)window.Content;
                    double scale = 2;
                    var bitmap = new System.Windows.Media.Imaging.RenderTargetBitmap(
                        (int)(root.ActualWidth * scale), (int)(root.ActualHeight * scale), 96 * scale, 96 * scale,
                        System.Windows.Media.PixelFormats.Pbgra32);
                    var visual = new System.Windows.Media.DrawingVisual();
                    using (var dc = visual.RenderOpen())
                    {
                        dc.DrawRectangle(window.Background, null, new Rect(0, 0, root.ActualWidth, root.ActualHeight));
                        dc.DrawRectangle(new System.Windows.Media.VisualBrush(root), null, new Rect(0, 0, root.ActualWidth, root.ActualHeight));
                    }
                    bitmap.Render(visual);
                    var encoder = new System.Windows.Media.Imaging.PngBitmapEncoder();
                    encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bitmap));
                    using (var file = File.Create(path)) encoder.Save(file);
                    window.Quit();
                }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            }
            app.Run();
            return 0;
        }
        finally
        {
            try { mutex.ReleaseMutex(); } catch (Exception) { }
        }
    }

    // ------------------------------------------------------------------ auto-test

    /// <summary>
    /// Vérifie la chaîne complète sans toucher à la sortie par défaut : une note sur le seul canal gauche est
    /// jouée sur le relais, et on mesure sur quel canal elle ressort de l'enceinte, avec quel retard.
    /// </summary>
    static int SelfTest(string reportPath, string? relayId)
    {
        var report = new StringBuilder();
        var thread = new Thread(() =>
        {
            try { RunSelfTest(report, relayId); }
            catch (Exception ex) { report.AppendLine("ERREUR : " + ex); }
        });
        thread.Start();     // fil MTA : les objets audio y sont utilisables depuis n'importe quel fil de travail
        thread.Join();
        File.WriteAllText(reportPath, report.ToString());
        return 0;
    }

    static void RunSelfTest(StringBuilder report, string? relayId)
    {
        const double Frequency = 1000;
        // L'enceinte et le relais sont ceux des réglages ; si l'appli a été arrêtée de force, on rend d'abord
        // l'enceinte à Windows.
        var saved = Settings.Load();
        Engine.RepairDefault(saved.SpeakerId, saved.RelayId);
        relayId ??= saved.RelayId;
        string speakerId = saved.SpeakerId ?? Engine.DefaultOutputId() ?? throw new InvalidOperationException("Aucune sortie par défaut.");
        using var en = new MMDeviceEnumerator();
        var speaker = en.GetDevice(speakerId);
        var relay = relayId != null
            ? en.GetDevice(relayId)
            : en.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active).First(d => d.ID != speakerId);
        report.AppendLine($"enceinte : {speaker.FriendlyName}");
        report.AppendLine($"relais   : {relay.FriendlyName}");

        var engine = new Engine();
        if (double.TryParse(Environment.GetEnvironmentVariable("SWAPLR_MARGIN"), System.Globalization.CultureInfo.InvariantCulture, out double m)) engine.MarginMs = m;
        if (int.TryParse(Environment.GetEnvironmentVariable("SWAPLR_AHEAD"), out int ahead)) engine.AheadPeriods = ahead;
        engine.Exclusive = Environment.GetEnvironmentVariable("SWAPLR_EXCLUSIVE") != "0";
        engine.Start(speakerId, relay.ID, takeDefault: false, mirrorVolume: false);

        report.AppendLine($"formats : {engine.Detail}");
        report.AppendLine($"périodes : {engine.Info} ; marge {engine.MarginMs} ms ; avance {engine.AheadPeriods}");
        // En mode exclusif, Windows ne permet pas d'écouter ce qui sort de l'enceinte : la sonde est alors absente.
        Engine.LoopbackCapture? probe = null;
        try { probe = new Engine.LoopbackCapture(speaker); probe.StartRecording(); probe.StopRecording(); probe.Dispose(); probe = new Engine.LoopbackCapture(speaker); }
        catch (Exception ex) { probe = null; report.AppendLine($"sonde indisponible ({ex.Message.Trim()})"); }
        int rate = probe?.WaveFormat.SampleRate ?? 48000, channels = probe?.WaveFormat.Channels ?? 2;
        double reL = 0, imL = 0, reR = 0, imR = 0;
        long frames = 0, firstTick = 0;
        int quiet = 0, gaps = 0;
        bool inTone = false;
        var gate = new object();
        if (probe != null) probe.DataAvailable += (_, e) =>
        {
            var data = MemoryMarshal.Cast<byte, float>(e.Buffer.AsSpan(0, e.BytesRecorded));
            lock (gate)
            {
                for (int i = 0; i + channels <= data.Length; i += channels, frames++)
                {
                    float l = data[i], r = channels > 1 ? data[i + 1] : 0;
                    double angle = 2 * Math.PI * Frequency * frames / rate;
                    double c = Math.Cos(angle), s = Math.Sin(angle);
                    reL += l * c; imL += l * s; reR += r * c; imR += r * s;
                    bool loud = Math.Abs(l) > 1e-4f || Math.Abs(r) > 1e-4f;
                    if (firstTick == 0 && loud) firstTick = Stopwatch.GetTimestamp();
                    // Coupure : un blanc d'au moins 0,5 ms au milieu de la note, suivi d'une reprise.
                    if (loud) { if (inTone && quiet >= rate / 2000) gaps++; inTone = true; quiet = 0; }
                    else if (++quiet > rate / 10) inTone = false;
                }
            }
        };
        probe?.StartRecording();

        (double left, double right, double delayMs, float peak) Measure(bool swap)
        {
            engine.Swap = swap;
            Thread.Sleep(1500);
            lock (gate) { reL = imL = reR = imR = 0; frames = 0; firstTick = 0; }
            engine.ResetProbe();
            Engine.Beep(true, relay.ID, 0.02f, 1500, Frequency);
            Thread.Sleep(400);
            lock (gate)
            {
                double n = Math.Max(1, frames);
                double delay = firstTick != 0 && engine.FirstSignalTick != 0
                    ? (firstTick - engine.FirstSignalTick) * 1000.0 / Stopwatch.Frequency : double.NaN;
                return (Math.Sqrt(reL * reL + imL * imL) / n, Math.Sqrt(reR * reR + imR * imR) / n, delay, engine.Peak);
            }
        }

        var a = Measure(true);
        report.AppendLine($"inversion ON  : note gauche -> enceinte G={a.left:E2} D={a.right:E2}  retard={a.delayMs:0} ms  tampon={engine.LatencyMs:0.0} ms  coupures={gaps}  crête={a.peak:E2}");
        bool quick = Environment.GetEnvironmentVariable("SWAPLR_QUICK") == "1";
        var b = Measure(false);
        report.AppendLine($"inversion OFF : note gauche -> enceinte G={b.left:E2} D={b.right:E2}  retard={b.delayMs:0.0} ms  tampon={engine.LatencyMs:0.0} ms  crête={b.peak:E2}");

        // Le son capté dépend-il du volume du relais ? (Il ne doit pas : sinon le volume serait appliqué deux fois.)
        var volume = relay.AudioEndpointVolume;
        float before = volume.MasterVolumeLevelScalar;
        bool muted = volume.Mute;
        try
        {
            volume.Mute = false;
            volume.MasterVolumeLevelScalar = 1f;
            float full = quick ? 0 : Measure(true).peak;
            volume.MasterVolumeLevelScalar = 0.2f;
            float low = Measure(true).peak;
            volume.Mute = true;
            float mute = Measure(true).peak;
            report.AppendLine($"crête captée : volume 100 % = {full:E2}, volume 20 % = {low:E2}, muet = {mute:E2}");
        }
        finally
        {
            volume.MasterVolumeLevelScalar = before;
            volume.Mute = muted;
        }

        // Stabilité : 20 secondes de lecture continue, sans trou attendu.
        // Stabilité : une note continue de 20 secondes, sans coupure attendue.
        lock (gate) { gaps = 0; inTone = false; quiet = 0; }
        if (!quick) Engine.Beep(true, relay.ID, 0.02f, 20000, Frequency);
        Thread.Sleep(300);
        report.AppendLine($"note de 20 s : tampon vide {engine.Underruns} fois, coupures entendues = {gaps}, réveils tardifs = {engine.Late}, avance minimale = {engine.TotalMs - 0:0.0} ms au total, tampon moyen = {engine.LatencyMs:0.0} ms, total estimé = {engine.TotalMs:0.0} ms");

        probe?.StopRecording();
        engine.Stop();
        report.AppendLine($"sortie par défaut inchangée : {Engine.DefaultOutputId() == speakerId}");

        // L'appel qui choisit la sortie par défaut, sans rien changer : on redonne celle qui l'est déjà.
        Policy.SetDefault(speakerId);
        report.AppendLine($"choix de la sortie par défaut : OK ({Engine.DefaultOutputId() == speakerId})");
    }
}
