using System.Text.RegularExpressions;

namespace SwapLR;

/// <summary>Textes de l'interface : anglais par défaut, français et espagnol en traduction.</summary>
public static class Loc
{
    public static string Language = "en";

    public static readonly (string Code, string Label)[] Languages = { ("en", "English"), ("fr", "Français"), ("es", "Español") };

    public static string T(string key)
    {
        if (Texts.TryGetValue(key, out var t))
            return Language switch { "fr" => t.Fr, "es" => t.Es, _ => t.En };
        return key;
    }

    public static string T(string key, params object?[] args) => string.Format(T(key), args);

    /// <summary>Défauts du dictionnaire : traduction vide, ou jokers {0} différents d'une langue à l'autre.</summary>
    public static List<string> Check()
    {
        var problems = new List<string>();
        static string Holes(string s) => string.Join(",", Regex.Matches(s, @"\{\d+").Select(m => m.Value).OrderBy(v => v));
        foreach (var (key, t) in Texts)
        {
            if (string.IsNullOrWhiteSpace(t.En) || string.IsNullOrWhiteSpace(t.Fr) || string.IsNullOrWhiteSpace(t.Es))
                problems.Add($"{key} : traduction vide");
            if (Holes(t.En) != Holes(t.Fr) || Holes(t.En) != Holes(t.Es))
                problems.Add($"{key} : jokers différents");
        }
        return problems;
    }

    public static int Count => Texts.Count;

    static readonly Dictionary<string, (string En, string Fr, string Es)> Texts = new()
    {
        // Fenêtre
        ["Speaker"] = ("Speaker", "Enceinte", "Altavoz"),
        ["Relay"] = ("Relay output", "Sortie relais", "Salida puente"),
        ["RelayHelp"] = (
            "An output with nothing plugged in. Windows sends the sound to it; SwapLR picks it up, swaps it and plays it on the speaker.",
            "Une sortie où rien n'est branché. Windows lui envoie le son, SwapLR le récupère, l'inverse et le joue sur l'enceinte.",
            "Una salida sin nada conectado. Windows le envía el sonido; SwapLR lo recoge, lo invierte y lo reproduce en el altavoz."),
        ["Disabled"] = ("disabled", "désactivée", "desactivada"),
        ["Start"] = ("Turn on", "Activer", "Activar"),
        ["Stop"] = ("Turn off", "Arrêter", "Detener"),
        ["Advanced"] = ("Advanced options", "Options avancées", "Opciones avanzadas"),
        ["Swap"] = ("Swap left and right", "Inverser gauche et droite", "Invertir izquierda y derecha"),
        ["Exclusive"] = ("Lowest delay (speaker reserved for SwapLR)", "Retard minimal (enceinte réservée à SwapLR)", "Retardo mínimo (altavoz reservado a SwapLR)"),
        ["Autostart"] = ("Start with Windows", "Lancer au démarrage de Windows", "Iniciar con Windows"),
        ["CloseToTray"] = ("Keep running in the tray when closed", "Réduire près de l'heure à la fermeture", "Minimizar a la bandeja al cerrar"),
        ["TestLeft"] = ("◀  Test left", "◀  Tester gauche", "◀  Probar izquierda"),
        ["TestRight"] = ("Test right  ▶", "Tester droite  ▶", "Probar derecha  ▶"),
        ["Language"] = ("Language", "Langue", "Idioma"),

        // État
        ["Starting"] = ("Starting…", "Démarrage…", "Iniciando…"),
        ["On"] = ("On", "Activé", "Activado"),
        ["OnNoSwap"] = ("On, not swapped", "Activé, sans inversion", "Activado, sin invertir"),
        ["Waiting"] = ("Waiting", "En attente", "En espera"),
        ["Off"] = ("Off", "Arrêté", "Detenido"),
        ["Delay"] = ("delay ~{0} ms", "retard ~{0} ms", "retardo ~{0} ms"),
        ["Unavailable"] = ("The speaker or the relay output is not available.", "L'enceinte ou la sortie relais n'est pas disponible.", "El altavoz o la salida puente no está disponible."),
        ["ChooseFirst"] = ("Choose the speaker and the relay output first.", "Choisis d'abord l'enceinte et la sortie relais.", "Elige primero el altavoz y la salida puente."),
        ["SpeakerMissing"] = ("The speaker is not plugged in.", "L'enceinte n'est pas branchée.", "El altavoz no está conectado."),
        ["RelayMissing"] = ("The relay output is not available.", "La sortie relais n'est pas disponible.", "La salida puente no está disponible."),

        // Mise à jour
        ["CheckUpdate"] = ("Check for updates", "Chercher une mise à jour", "Buscar actualizaciones"),
        ["ForceUpdate"] = ("Force reinstall", "Forcer la réinstallation", "Forzar reinstalación"),
        ["UpdInstall"] = ("Install", "Installer", "Instalar"),
        ["UpdChecking"] = ("Checking…", "Recherche…", "Buscando…"),
        ["UpdNoRelease"] = ("No published version found.", "Aucune version publiée pour l'instant.", "No hay ninguna versión publicada."),
        ["UpdAvailable"] = ("Version {0} available", "Version {0} disponible", "Versión {0} disponible"),
        ["UpdUpToDate"] = ("SwapLR is up to date.", "SwapLR est à jour.", "SwapLR está actualizado."),
        ["UpdCheckFailed"] = ("Check failed: {0}", "Recherche impossible : {0}", "Búsqueda fallida: {0}"),
        ["UpdDownloading"] = ("Downloading… {0} %", "Téléchargement… {0} %", "Descargando… {0} %"),
        ["UpdFailed"] = ("Update failed: {0}", "Mise à jour impossible : {0}", "Actualización fallida: {0}"),

        // Icône près de l'heure
        ["TrayOpen"] = ("Open", "Ouvrir", "Abrir"),
        ["TrayQuit"] = ("Quit", "Quitter", "Salir"),
        ["TrayHint"] = ("SwapLR keeps running here, in the tray.", "SwapLR reste actif ici, près de l'heure.", "SwapLR sigue activo aquí, en la bandeja."),
    };
}
