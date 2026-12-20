using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;

namespace DeadlockTranslate;

// Owned by a single Bridge process. Pairing and the browser session are distinct.
internal sealed class BridgeSession(int port, string pairing, bool noShell, bool backendElevated, DiagnosticLog audit)
{
    private readonly string settingsToken = Convert.ToHexString(RandomNumberGenerator.GetBytes(24)).ToLowerInvariant();
    internal string Pairing => pairing;
    internal bool NoShell => noShell;
    internal bool BackendElevated => backendElevated;
    internal FirstSetupSession FirstSetup { get; } = new();
    internal bool ValidKey(string? key) => Same(key, pairing);
    internal bool ValidSettingsToken(string? token) => Same(token, settingsToken);

    internal string Origin(HttpContext? ctx = null) => ctx == null ? $"http://localhost:{port}" : (ctx.Request.IsHttps ? "https://" : "http://") + ctx.Request.Host.ToUriComponent();
    private static string SessionCookie(HttpContext ctx) => ctx.Request.IsHttps ? "dlt-session-tls" : "dlt-session";
    internal void SetSessionCookie(HttpContext ctx) => ctx.Response.Cookies.Append(SessionCookie(ctx), settingsToken, new CookieOptions { Secure = ctx.Request.IsHttps, HttpOnly = true, SameSite = SameSiteMode.Strict, IsEssential = true, Path = "/" });
    internal string SettingsUrl() => Origin() + "/settings/" + settingsToken;
    private static bool Same(string? a, string b) => a != null && a.Length == b.Length && CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(a), Encoding.UTF8.GetBytes(b));
    internal bool HasSettingsSession(HttpContext ctx) => Same(ctx.Request.Cookies[SessionCookie(ctx)], settingsToken);
    internal bool CanOpenDesktop() => !noShell && Environment.UserInteractive;
    internal void OpenSettings()
    {
        using var browser = Process.Start(new ProcessStartInfo(SettingsUrl()) { UseShellExecute = true });
    }
    internal bool OpenFirstSetup(string id)
    {
        var url = SettingsUrl() + "/first-setup/" + id;
        if (!CanOpenDesktop() || backendElevated) return false;
        try
        {
            using var browser = Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
            return true;
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or IOException)
        {
            audit.Record("backend", LogKind.RequestRejected, new(Stage: "first-setup-browser", FailureType: ex.GetType().Name));
            return false;
        }
    }
}
