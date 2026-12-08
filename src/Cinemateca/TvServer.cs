using System.Diagnostics;
using System.Windows.Media.Imaging;
using Cinemateca.Core;
using Cinemateca.Core.Web;
using QRCoder;

namespace Cinemateca;

/// <summary>Liga/desliga o servidor web da TV junto com o app, conforme as configurações.</summary>
public static class TvServer
{
    public static WebServer? Server { get; private set; }
    public static event Action? StateChanged;

    const string FirewallRule = "Cinemateca (TV)";

    public static string? Url => Server is { IsRunning: true } s && WebServer.LanAddress() is { } ip ? $"http://{ip}:{s.Port}/" : null;

    public static async Task ApplySettingsAsync()
    {
        var s = App.Library.Settings;
        Server ??= new WebServer(App.Library);
        if (!s.WebServerEnabled) await Server.StopAsync();
        else if (!Server.IsRunning || Server.Port != s.WebServerPort) await Server.StartAsync(s.WebServerPort);
        StateChanged?.Invoke();
    }

    public static async Task StopAsync()
    {
        if (Server != null) await Server.StopAsync();
    }

    /// <summary>Na primeira vez que o servidor liga, explica o firewall e oferece criar a regra (só rede privada).</summary>
    public static async Task FirstRunFirewallNoticeAsync()
    {
        var s = App.Library.Settings;
        if (s.WebFirewallNoticeShown || Server is not { IsRunning: true }) return;
        s.WebFirewallNoticeShown = true;
        App.Library.SaveSettings();
        var ok = await Dialogs.Confirm("Assistir na TV",
            $"O Cinemateca agora pode ser aberto no navegador da TV, na mesma rede Wi-Fi:\n\n{Url ?? $"porta {s.WebServerPort}"}\n\n" +
            "Para a TV conseguir acessar, o Firewall do Windows precisa liberar a porta. Posso criar uma regra que vale só para redes PRIVADAS " +
            "(a sua casa), nunca para redes públicas. O Windows vai pedir permissão de administrador.\n\n" +
            "Você pode desativar o servidor em Configurações › TV.",
            "Criar regra do firewall", "Agora não");
        if (ok) AddFirewallRule(s.WebServerPort);
    }

    /// <summary>Cria (ou recria) a regra de entrada TCP na porta, apenas para o perfil de rede privada.</summary>
    public static bool AddFirewallRule(int port)
    {
        try
        {
            var args = $"/c netsh advfirewall firewall delete rule name=\"{FirewallRule}\" & " +
                       $"netsh advfirewall firewall add rule name=\"{FirewallRule}\" dir=in action=allow protocol=TCP localport={port} profile=private";
            using var p = Process.Start(new ProcessStartInfo("cmd.exe", args) { UseShellExecute = true, Verb = "runas", WindowStyle = ProcessWindowStyle.Hidden });
            p?.WaitForExit(15000);
            return p?.ExitCode == 0;
        }
        catch (Exception ex) { AppPaths.Log("Regra do firewall: " + ex.Message); return false; } // usuário recusou o UAC
    }

    public static BitmapImage? QrCode(string text)
    {
        try
        {
            using var gen = new QRCodeGenerator();
            using var data = gen.CreateQrCode(text, QRCodeGenerator.ECCLevel.M);
            var png = new PngByteQRCode(data).GetGraphic(8, new byte[] { 0, 0, 0 }, new byte[] { 255, 255, 255 });
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.StreamSource = new MemoryStream(png);
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.EndInit();
            bmp.Freeze();
            return bmp;
        }
        catch { return null; }
    }
}
