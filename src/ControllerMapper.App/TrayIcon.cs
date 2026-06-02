using System.Drawing;
using System.IO;
using WinForms = System.Windows.Forms;

namespace ControllerMapper.App;

/// <summary>
/// Icone na bandeja do sistema. E o que mantem o app util em segundo plano: ao
/// fechar a janela o processo continua vivo (remap rodando) e so a bandeja fica.
/// Menu: Abrir / Ativar-Pausar / Sair, alem de duplo-clique pra abrir. Usa o
/// <c>NotifyIcon</c> do WinForms (interop com a WPF) — caminho direto pra tray.
/// </summary>
internal sealed class TrayIcon : IDisposable
{
    private readonly WinForms.NotifyIcon _icon;
    private readonly WinForms.ToolStripMenuItem _toggleItem;
    private readonly Icon? _glyph;

    public event Action? OpenRequested;
    public event Action? ToggleRequested;
    public event Action? ExitRequested;

    public TrayIcon()
    {
        string icoPath = Path.Combine(AppContext.BaseDirectory, "glyph.ico");
        try { if (File.Exists(icoPath)) _glyph = new Icon(icoPath); } catch { /* segue sem icone custom */ }

        var menu = new WinForms.ContextMenuStrip();

        var open = new WinForms.ToolStripMenuItem("Abrir o Glyph");
        open.Font = new Font(open.Font, FontStyle.Bold);   // acao padrao em negrito
        open.Click += (_, _) => OpenRequested?.Invoke();

        _toggleItem = new WinForms.ToolStripMenuItem("Ativar remap");
        _toggleItem.Click += (_, _) => ToggleRequested?.Invoke();

        var exit = new WinForms.ToolStripMenuItem("Sair");
        exit.Click += (_, _) => ExitRequested?.Invoke();

        menu.Items.Add(open);
        menu.Items.Add(_toggleItem);
        menu.Items.Add(new WinForms.ToolStripSeparator());
        menu.Items.Add(exit);

        _icon = new WinForms.NotifyIcon
        {
            Text = "Glyph",
            Visible = true,
            ContextMenuStrip = menu,
        };
        if (_glyph != null) _icon.Icon = _glyph;
        _icon.DoubleClick += (_, _) => OpenRequested?.Invoke();
    }

    /// <summary>Atualiza o rotulo do menu e a dica (tooltip) conforme o remap esta ativo.</summary>
    public void SetRunning(bool running)
    {
        _toggleItem.Text = running ? "Pausar remap" : "Ativar remap";
        _icon.Text = running ? "Glyph — remap ativo" : "Glyph — pausado";   // limite de 63 chars
    }

    /// <summary>Balao informativo da bandeja (ex.: na 1a vez que esconde pra tray).</summary>
    public void ShowBalloon(string title, string text)
    {
        _icon.BalloonTipTitle = title;
        _icon.BalloonTipText = text;
        _icon.ShowBalloonTip(4000);
    }

    public void Dispose()
    {
        _icon.Visible = false;
        _icon.Dispose();
        _glyph?.Dispose();
    }
}
