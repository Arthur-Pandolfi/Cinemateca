using System.Windows;
using WinForms = System.Windows.Forms;

namespace Cinemateca;

/// <summary>Ícone na bandeja do sistema + notificações do Windows.</summary>
public sealed class TrayIcon : IDisposable
{
    readonly WinForms.NotifyIcon _icon;

    public TrayIcon()
    {
        var s = Application.GetResourceStream(new Uri("pack://application:,,,/Assets/app.ico"))?.Stream;
        _icon = new WinForms.NotifyIcon
        {
            Icon = s != null ? new System.Drawing.Icon(s) : System.Drawing.SystemIcons.Application,
            Text = "Cinemateca",
            Visible = true
        };
        var menu = new WinForms.ContextMenuStrip();
        menu.Items.Add("Abrir Cinemateca", null, (_, _) => App.Shell.ShowFromTray());
        menu.Items.Add("Downloads", null, (_, _) => { App.Shell.ShowFromTray(); App.Shell.ShowDownloads(); });
        menu.Items.Add(new WinForms.ToolStripSeparator());
        menu.Items.Add("Sair", null, (_, _) => App.ExitApp());
        _icon.ContextMenuStrip = menu;
        _icon.DoubleClick += (_, _) => App.Shell.ShowFromTray();
        _icon.BalloonTipClicked += (_, _) => App.Shell.ShowFromTray();
    }

    public void Notify(string title, string text, bool error = false)
    {
        Application.Current?.Dispatcher.BeginInvoke(() =>
        {
            try { _icon.ShowBalloonTip(6000, title, text, error ? WinForms.ToolTipIcon.Warning : WinForms.ToolTipIcon.Info); } catch { }
        });
    }

    public void Dispose() { _icon.Visible = false; _icon.Dispose(); }
}
