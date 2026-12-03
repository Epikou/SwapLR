using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using WinForms = System.Windows.Forms;

namespace SwapLR;

/// <summary>Icône près de l'heure : couleur selon l'état, clic pour ouvrir, menu au clic droit.</summary>
public sealed class Tray : IDisposable
{
    readonly WinForms.NotifyIcon icon;
    readonly MainWindow window;
    readonly Dictionary<int, Icon> icons = new();
    string key = "";

    [DllImport("user32.dll")] static extern bool DestroyIcon(IntPtr handle);

    public Tray(MainWindow window)
    {
        this.window = window;
        icon = new WinForms.NotifyIcon { Icon = Get(Color.FromArgb(0x9A, 0x9A, 0x9A)), Text = "SwapLR", Visible = true };
        icon.MouseClick += (_, e) => { if (e.Button == WinForms.MouseButtons.Left) window.ToggleVisible(); };
    }

    Icon Get(Color color)
    {
        if (!icons.TryGetValue(color.ToArgb(), out var value)) icons[color.ToArgb()] = value = Draw(color);
        return value;
    }

    /// <summary>Deux flèches opposées, d'une seule couleur pour rester lisibles en 16 px.</summary>
    public static Icon Draw(Color color)
    {
        using var bmp = new Bitmap(32, 32);
        using (var g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Color.Transparent);
            DrawArrows(g, color, 32);
        }
        IntPtr handle = bmp.GetHicon();
        try { return (Icon)Icon.FromHandle(handle).Clone(); }
        finally { DestroyIcon(handle); }
    }

    public static void DrawArrows(Graphics g, Color color, float size)
    {
        float u = size / 32f;
        using var pen = new Pen(color, 3.6f * u) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round };
        // Flèche du haut, vers la droite.
        g.DrawLine(pen, 4 * u, 11 * u, 27 * u, 11 * u);
        g.DrawLines(pen, new[] { new PointF(21 * u, 5 * u), new PointF(27 * u, 11 * u), new PointF(21 * u, 17 * u) });
        // Flèche du bas, vers la gauche.
        g.DrawLine(pen, 28 * u, 22 * u, 5 * u, 22 * u);
        g.DrawLines(pen, new[] { new PointF(11 * u, 16 * u), new PointF(5 * u, 22 * u), new PointF(11 * u, 28 * u) });
    }

    public void Update(System.Windows.Media.Color color, string tooltip, bool active)
    {
        icon.Icon = Get(Color.FromArgb(color.R, color.G, color.B));
        icon.Text = tooltip.Length > 63 ? tooltip[..63] : tooltip;

        // Le menu n'est reconstruit que si son contenu change.
        string k = $"{Loc.Language}|{active}";
        if (k == key) return;
        key = k;

        var menu = new WinForms.ContextMenuStrip();
        menu.Items.Add(Loc.T("TrayOpen"), null, (_, _) => window.ShowFromTray());
        menu.Items.Add(Loc.T(active ? "Stop" : "Start"), null, (_, _) => window.ToggleRun());
        menu.Items.Add(new WinForms.ToolStripSeparator());
        menu.Items.Add(Loc.T("TrayQuit"), null, (_, _) => window.Quit());

        var old = icon.ContextMenuStrip;
        icon.ContextMenuStrip = menu;
        old?.Dispose();
    }

    public void ShowHint()
    {
        try { icon.ShowBalloonTip(3000, "SwapLR", Loc.T("TrayHint"), WinForms.ToolTipIcon.None); }
        catch (Exception) { }
    }

    public void Dispose()
    {
        icon.Visible = false;
        icon.Dispose();
    }
}
