using System.Windows;
using Forms = System.Windows.Forms;

namespace HWBench.App;

/// <summary>Ícone ao lado do relógio, com as opções Abrir e Sair.</summary>
public sealed class TrayIcon : IDisposable
{
    private readonly Forms.NotifyIcon _icon;

    public TrayIcon(string title, Action open, Action quit)
    {
        var menu = new Forms.ContextMenuStrip();
        menu.Items.Add("Abrir o HWBench", null, (_, _) => open()).Font = new System.Drawing.Font(menu.Font, System.Drawing.FontStyle.Bold);
        menu.Items.Add(new Forms.ToolStripSeparator());
        menu.Items.Add("Sair", null, (_, _) => quit());

        using var stream = Application.GetResourceStream(new Uri("pack://application:,,,/app.ico"))!.Stream;
        _icon = new Forms.NotifyIcon { Icon = new System.Drawing.Icon(stream, Forms.SystemInformation.SmallIconSize), Text = title, ContextMenuStrip = menu };
        _icon.MouseClick += (_, e) => { if (e.Button == Forms.MouseButtons.Left) open(); };
        _icon.BalloonTipClicked += (_, _) => open();
    }

    public bool Visible { set => _icon.Visible = value; }

    public void Notify(string title, string text) => _icon.ShowBalloonTip(5000, title, text, Forms.ToolTipIcon.None);

    public void Dispose()
    {
        _icon.Visible = false; // sem isto o ícone fica na tela até o mouse passar por cima
        _icon.Dispose();
    }
}
