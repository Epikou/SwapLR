using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;

namespace SwapLR;

public partial class MainWindow : Window
{
    readonly Settings settings;
    readonly Engine engine = new();
    readonly Tray tray;
    readonly DispatcherTimer timer;
    bool loading, busy, quitting, updating;
    int ticks;
    Updater.Release? pendingUpdate;
    string? error;
    long lastAttempt;

    [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

    public MainWindow(Settings settings)
    {
        this.settings = settings;
        InitializeComponent();
        SourceInitialized += (_, _) =>
        {
            int dark = 1;   // barre de titre sombre
            DwmSetWindowAttribute(new WindowInteropHelper(this).Handle, 20, ref dark, sizeof(int));
        };

        Loc.Language = settings.Language;
        tray = new Tray(this);
        foreach (var (code, label) in Loc.Languages)
        {
            var chip = new RadioButton { Content = label, Tag = code, Style = (Style)FindResource("Chip"), GroupName = "language", IsChecked = code == Loc.Language };
            chip.Click += OnLanguage;
            LanguageList.Children.Add(chip);
        }
        // Code de langue inconnu dans les réglages : l'anglais est affiché, sa pastille est cochée.
        if (!Loc.Languages.Any(l => l.Code == Loc.Language)) ((RadioButton)LanguageList.Children[0]).IsChecked = true;
        engine.Swap = settings.Swap;
        SwapBox.IsChecked = settings.Swap;
        engine.Exclusive = settings.Exclusive;
        ExclusiveBox.IsChecked = settings.Exclusive;
        try { AutostartBox.IsChecked = Settings.Autostart; } catch (Exception) { }
        CloseToTrayBox.IsChecked = settings.CloseToTray;
        AdvancedToggle.IsChecked = settings.Advanced;
        AdvancedPanel.Visibility = settings.Advanced ? Visibility.Visible : Visibility.Collapsed;
        VersionText.Text = $"SwapLR {Updater.CurrentText}";
        ApplyTexts();
        _ = CheckUpdateAsync(silent: true, force: false);
        LoadDevices();

        timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        timer.Tick += (_, _) => Tick();
        timer.Start();

        if (settings.Active) Apply();
        else Task.Run(() => Engine.RepairDefault(settings.SpeakerId, settings.RelayId));
        Refresh();
    }

    // ------------------------------------------------------------------ langue

    void OnLanguage(object sender, RoutedEventArgs e)
    {
        settings.Language = Loc.Language = (string)((RadioButton)sender).Tag;
        settings.Save();
        ApplyLanguage();
    }

    /// <summary>Repose tous les textes dans la langue choisie. Ne touche pas au moteur : le son continue.</summary>
    void ApplyLanguage()
    {
        ApplyTexts();
        LoadDevices();      // le suffixe « désactivée » des sorties est traduit
        if (error != null) error = null;
        if (pendingUpdate != null) UpdateBannerText.Text = Loc.T("UpdAvailable", pendingUpdate.Tag.TrimStart('v'));
        UpdateStatus.Visibility = Visibility.Collapsed;
        Refresh();
    }

    void ApplyTexts()
    {
        SpeakerLabel.Text = Loc.T("Speaker");
        RelayLabel.Text = Loc.T("Relay");
        RelayHelp.Text = Loc.T("RelayHelp");
        AdvancedToggle.Content = Loc.T("Advanced");
        SwapBox.Content = Loc.T("Swap");
        ExclusiveBox.Content = Loc.T("Exclusive");
        AutostartBox.Content = Loc.T("Autostart");
        CloseToTrayBox.Content = Loc.T("CloseToTray");
        TestLeftButton.Content = Loc.T("TestLeft");
        TestRightButton.Content = Loc.T("TestRight");
        LanguageLabel.Text = Loc.T("Language");
        CheckUpdateButton.Content = Loc.T("CheckUpdate");
        ForceUpdateButton.Content = Loc.T("ForceUpdate");
        UpdateInstallButton.Content = Loc.T("UpdInstall");
    }

    // ------------------------------------------------------------------ périphériques

    void LoadDevices()
    {
        loading = true;
        try
        {
            var speakers = Engine.Speakers();
            // Premier lancement : l'enceinte est la sortie par défaut du moment.
            settings.SpeakerId ??= Engine.DefaultOutputId();
            SpeakerBox.ItemsSource = speakers;
            SpeakerBox.SelectedItem = speakers.FirstOrDefault(d => d.Id == settings.SpeakerId);

            var relays = Engine.Relays(settings.SpeakerId);
            RelayBox.ItemsSource = relays;
            RelayBox.SelectedItem = relays.FirstOrDefault(d => d.Id == settings.RelayId);
            if (RelayBox.SelectedItem == null && relays.Count > 0 && Engine.IsSilentOutput(relays[0].Name))
            {
                RelayBox.SelectedItem = relays[0];      // proposition : une sortie numérique, muette
                settings.RelayId = relays[0].Id;
            }
        }
        catch (Exception ex) { error = ex.Message; }
        finally { loading = false; }
    }

    void OnDeviceChanged(object sender, SelectionChangedEventArgs e)
    {
        if (loading) return;
        string? speaker = (SpeakerBox.SelectedItem as AudioDevice)?.Id;
        string? relay = (RelayBox.SelectedItem as AudioDevice)?.Id;
        bool speakerChanged = speaker != null && speaker != settings.SpeakerId;
        if (speaker != null) settings.SpeakerId = speaker;
        if (relay != null) settings.RelayId = relay;
        if (speakerChanged)
        {
            // L'enceinte ne peut pas être son propre relais : la liste des relais dépend d'elle.
            if (settings.RelayId == speaker) settings.RelayId = null;
            LoadDevices();
        }
        settings.Save();
        if (settings.Active) Apply();
        Refresh();
    }

    // ------------------------------------------------------------------ marche / arrêt

    void OnRun(object sender, RoutedEventArgs e) => ToggleRun();

    public void ToggleRun()
    {
        if (!settings.Active && (settings.SpeakerId == null || settings.RelayId == null))
        {
            error = Loc.T("ChooseFirst");
            Refresh();
            return;
        }
        settings.Active = !settings.Active;
        settings.Save();
        error = null;
        Apply();
    }

    /// <summary>Met le moteur dans l'état voulu. Le travail audio se fait hors de l'interface.</summary>
    void Apply()
    {
        if (busy) return;
        busy = true;
        lastAttempt = Environment.TickCount64;
        bool active = settings.Active;
        string? speaker = settings.SpeakerId, relay = settings.RelayId;
        Refresh();
        Task.Run(() =>
        {
            string? failure = null;
            try
            {
                // Dernières mesures avant un arrêt ou un redémarrage : c'est souvent là qu'un défaut se voit.
                try { var line = engine.Stats(); if (!string.IsNullOrEmpty(line)) Log.Write("avant arrêt : " + line); } catch (Exception) { }
                if (active && speaker != null && relay != null) { engine.Start(speaker, relay); Log.Write($"--- DÉMARRÉ (v{Updater.CurrentText}) : {engine.Info} ; {engine.Detail}"); }
                else { engine.Stop(); Log.Write("--- ARRÊTÉ"); }
            }
            catch (Exception ex)
            {
                failure = ex.Message;
                Log.Write("ÉCHEC du démarrage : " + ex.Message);
                try { engine.Stop(); } catch (Exception) { }
            }
            Dispatcher.BeginInvoke(() =>
            {
                busy = false;
                error = failure;
                if (active != settings.Active) Apply();      // l'utilisateur a changé d'avis entre-temps
                else
                {
                    if (active && failure == null) LoadDevices();   // un relais désactivé vient d'être réactivé
                    Refresh();
                }
            });
        });
    }

    void Tick()
    {
        // Enceinte débranchée, sortie retirée… : on relâche tout, puis on réessaie toutes les 3 secondes.
        if (settings.Active && !busy && !engine.Running && Environment.TickCount64 - lastAttempt > 3000) Apply();
        // Journal de diagnostic : une ligne de mesures toutes les 10 secondes pendant que l'inversion tourne.
        if (++ticks % 10 == 0 && engine.Running)
            Task.Run(() => { try { var line = engine.Stats(); if (!string.IsNullOrEmpty(line)) Log.Write(line); } catch (Exception) { } });
        Refresh();
    }

    void Refresh()
    {
        bool running = engine.Running;
        string state, delay = "";
        string? detail = error;
        Color color;
        if (busy && settings.Active && !running)
        {
            state = Loc.T("Starting");
            color = Color.FromRgb(0xE6, 0xAA, 0x28);
        }
        else if (running)
        {
            state = Loc.T(engine.Swap ? "On" : "OnNoSwap");
            delay = Loc.T("Delay", engine.TotalMs.ToString("0"));
            color = Color.FromRgb(0x3C, 0xB4, 0x64);
        }
        else if (settings.Active)
        {
            state = Loc.T("Waiting");
            detail ??= Loc.T("Unavailable");
            color = Color.FromRgb(0xDC, 0x50, 0x50);
        }
        else
        {
            state = Loc.T("Off");
            color = Color.FromRgb(0x9A, 0x9A, 0x9A);
        }
        StateText.Text = state;
        DelayText.Text = delay;
        StateDetail.Text = detail ?? "";
        StateDetail.Visibility = detail == null ? Visibility.Collapsed : Visibility.Visible;
        StateDot.Fill = new SolidColorBrush(color);
        RunButton.Content = Loc.T(settings.Active ? "Stop" : "Start");
        tray.Update(color, running ? $"SwapLR: {state}, {delay}" : "SwapLR: " + state, settings.Active);
    }

    // ------------------------------------------------------------------ options

    void OnSwapChanged(object sender, RoutedEventArgs e)
    {
        settings.Swap = engine.Swap = SwapBox.IsChecked == true;
        settings.Save();
        Refresh();
    }

    void OnExclusiveChanged(object sender, RoutedEventArgs e)
    {
        settings.Exclusive = engine.Exclusive = ExclusiveBox.IsChecked == true;
        settings.Save();
        if (settings.Active) Apply();       // le mode se choisit à l'ouverture de la sortie
    }

    void OnCloseToTrayChanged(object sender, RoutedEventArgs e)
    {
        settings.CloseToTray = CloseToTrayBox.IsChecked == true;
        settings.Save();
    }

    void OnAdvancedToggled(object sender, RoutedEventArgs e)
    {
        settings.Advanced = AdvancedToggle.IsChecked == true;
        AdvancedPanel.Visibility = settings.Advanced ? Visibility.Visible : Visibility.Collapsed;
        settings.Save();
    }

    void OnAutostartChanged(object sender, RoutedEventArgs e)
    {
        try { Settings.Autostart = AutostartBox.IsChecked == true; }
        catch (Exception ex) { error = ex.Message; Refresh(); }
    }

    void OnTestLeft(object sender, RoutedEventArgs e) => Test(true);
    void OnTestRight(object sender, RoutedEventArgs e) => Test(false);

    static void Test(bool left) => Task.Run(() =>
    {
        try { Engine.Beep(left); } catch (Exception) { }
    });

    // ------------------------------------------------------------------ mise à jour

    void OnCheckUpdate(object sender, RoutedEventArgs e) => _ = CheckUpdateAsync(silent: false, force: false);
    void OnForceUpdate(object sender, RoutedEventArgs e) => _ = CheckUpdateAsync(silent: false, force: true);
    void OnInstallUpdate(object sender, RoutedEventArgs e) { if (pendingUpdate != null) _ = InstallAsync(pendingUpdate); }

    void SetUpdateStatus(string text)
    {
        UpdateStatus.Text = text;
        UpdateStatus.Visibility = Visibility.Visible;
    }

    /// <param name="silent">Vérification automatique au lancement : on ne dit rien s'il n'y a rien de neuf.</param>
    /// <param name="force">Réinstaller la dernière version publiée, même si c'est déjà celle-ci.</param>
    async Task CheckUpdateAsync(bool silent, bool force)
    {
        if (updating) return;
        try
        {
            if (!silent) SetUpdateStatus(Loc.T("UpdChecking"));
            var latest = await Updater.GetLatestAsync();
            if (latest == null)
            {
                if (!silent) SetUpdateStatus(Loc.T("UpdNoRelease"));
                return;
            }
            if (force) await InstallAsync(latest);
            else if (Updater.IsNewer(latest))
            {
                pendingUpdate = latest;
                string text = Loc.T("UpdAvailable", latest.Tag.TrimStart('v'));
                UpdateBannerText.Text = text;
                UpdateBanner.Visibility = Visibility.Visible;
                if (!silent) SetUpdateStatus(text + ".");
            }
            else if (!silent) SetUpdateStatus(Loc.T("UpdUpToDate"));
        }
        catch (Exception ex)
        {
            if (!silent) SetUpdateStatus(Loc.T("UpdCheckFailed", ex.Message));
        }
    }

    async Task InstallAsync(Updater.Release release)
    {
        if (updating) return;
        updating = true;
        CheckUpdateButton.IsEnabled = ForceUpdateButton.IsEnabled = UpdateInstallButton.IsEnabled = false;
        try
        {
            void Progress(int percent) => Dispatcher.BeginInvoke(() =>
            {
                string text = Loc.T("UpdDownloading", percent);
                SetUpdateStatus(text);
                UpdateBannerText.Text = text;
            });
            string file = await Updater.DownloadAsync(release, Progress);

            // « Actif » reste tel quel dans les réglages : la nouvelle version reprendra l'inversion toute seule.
            settings.Save();
            timer.Stop();
            await Task.Run(() => { try { engine.Stop(); } catch (Exception) { } });
            try { Updater.ApplyAndRestart(file, minimized: !IsVisible); }
            catch (Exception) { timer.Start(); throw; }
            quitting = true;
            tray.Dispose();
            Application.Current.Shutdown();
        }
        catch (Exception ex)
        {
            SetUpdateStatus(Loc.T("UpdFailed", ex.Message));
            if (pendingUpdate != null) UpdateBannerText.Text = Loc.T("UpdAvailable", pendingUpdate.Tag.TrimStart('v'));
            updating = false;
            CheckUpdateButton.IsEnabled = ForceUpdateButton.IsEnabled = UpdateInstallButton.IsEnabled = true;
        }
    }

    // ------------------------------------------------------------------ fenêtre

    public void ShowFromTray()
    {
        Show();
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
    }

    public void ToggleVisible()
    {
        if (IsVisible && WindowState != WindowState.Minimized) Hide();
        else ShowFromTray();
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        if (!quitting && !settings.CloseToTray)
        {
            // Option décochée : fermer la fenêtre arrête tout.
            base.OnClosing(e);
            Quit();
            return;
        }
        if (!quitting)
        {
            // Fermer la fenêtre ne coupe pas l'inversion : l'appli reste près de l'heure.
            e.Cancel = true;
            Hide();
            if (!settings.HintShown)
            {
                settings.HintShown = true;
                settings.Save();
                tray.ShowHint();
            }
        }
        base.OnClosing(e);
    }

    /// <summary>Arrêt complet : Windows retrouve l'enceinte comme sortie par défaut.</summary>
    public void Quit()
    {
        if (quitting) return;
        quitting = true;
        timer.Stop();
        try { engine.Stop(); } catch (Exception) { }
        tray.Dispose();
        Application.Current.Shutdown();
    }

    /// <summary>Fermeture de session Windows : on rend la sortie par défaut sans attendre.</summary>
    public void ReleaseNow()
    {
        try { engine.Stop(); } catch (Exception) { }
    }
}
