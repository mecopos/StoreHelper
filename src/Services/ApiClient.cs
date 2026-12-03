using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using StoreHelper.Data;

namespace StoreHelper.Services;

/// <summary>MECOPOS sunucu ayarları (SQLite settings tablosunda; şifre DPAPI ile şifreli).</summary>
public static class Account
{
    public const string DefaultUrl = "https://kernel.mecopos.com";

    public static string ServerUrl { get => Db.Get("server_url") ?? DefaultUrl; set => Db.Set("server_url", value.Trim().TrimEnd('/')); }
    public static string Username { get => Db.Get("username") ?? ""; set => Db.Set("username", value.Trim()); }
    public static string? Token { get => Db.Get("token"); set => Db.Set("token", value); }
    public static string TenantName { get => Db.Get("tenant_name") ?? ""; set => Db.Set("tenant_name", value); }
    public static string UserDisplay { get => Db.Get("user_display") ?? ""; set => Db.Set("user_display", value); }

    public static string Password
    {
        get
        {
            var enc = Db.Get("password");
            if (string.IsNullOrEmpty(enc)) return "";
            try { return Encoding.UTF8.GetString(ProtectedData.Unprotect(Convert.FromBase64String(enc), null, DataProtectionScope.CurrentUser)); }
            catch { return ""; }
        }
        set => Db.Set("password", string.IsNullOrEmpty(value) ? null
            : Convert.ToBase64String(ProtectedData.Protect(Encoding.UTF8.GetBytes(value), null, DataProtectionScope.CurrentUser)));
    }

    public static bool IsConfigured => !string.IsNullOrWhiteSpace(Username) && !string.IsNullOrEmpty(Password);
}

public sealed class ApiException(string message, HttpStatusCode? status = null) : Exception(message)
{
    public HttpStatusCode? Status { get; } = status;
}

/// <summary>kernel.mecopos.com API'si: /api/auth/login, /api/products/sync, /api/categories.</summary>
public sealed class ApiClient
{
    private static readonly HttpClient Http = new(new SocketsHttpHandler { PooledConnectionLifetime = TimeSpan.FromMinutes(5) })
    {
        Timeout = TimeSpan.FromSeconds(60),
    };

    private string Base => Account.ServerUrl + "/api";

    public async Task<JsonElement> LoginAsync(string server, string username, string password, CancellationToken ct = default)
    {
        HttpResponseMessage res;
        try
        {
            res = await Http.PostAsJsonAsync(server.Trim().TrimEnd('/') + "/api/auth/login", new { username, password }, ct);
        }
        catch (HttpRequestException ex) { throw new ApiException("Sunucuya ulaşılamadı: " + ex.Message); }
        catch (TaskCanceledException) when (!ct.IsCancellationRequested) { throw new ApiException("Sunucu yanıt vermedi (zaman aşımı)"); }
        var body = await ReadJson(res, ct);
        if (!body.TryGetProperty("token", out var tok)) throw new ApiException("Beklenmeyen sunucu yanıtı");
        var user = body.GetProperty("user");
        if (user.TryGetProperty("tenantId", out var t) && t.ValueKind == JsonValueKind.Null)
            throw new ApiException("Bu kullanıcı bir firmaya bağlı değil. Firma kullanıcısıyla giriş yapın.");
        Account.ServerUrl = server;
        Account.Username = username;
        Account.Password = password;
        Account.Token = tok.GetString();
        Account.TenantName = Str(user, "tenantName");
        Account.UserDisplay = Str(user, "name") is { Length: > 0 } n ? n : username;
        return user;
    }

    /// <summary>Token ile GET; 401 gelirse kayıtlı şifreyle yeniden giriş yapıp bir kez tekrar dener.</summary>
    public async Task<JsonElement> GetAsync(string path, CancellationToken ct = default)
    {
        if (string.IsNullOrEmpty(Account.Token)) await Relogin(ct);
        var res = await Send(path, ct);
        if (res.StatusCode == HttpStatusCode.Unauthorized)
        {
            await Relogin(ct);
            res = await Send(path, ct);
        }
        return await ReadJson(res, ct);
    }

    private async Task<HttpResponseMessage> Send(string path, CancellationToken ct)
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, Base + path);
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", Account.Token);
        try { return await Http.SendAsync(req, ct); }
        catch (HttpRequestException ex) { throw new ApiException("Sunucuya ulaşılamadı: " + ex.Message); }
        catch (TaskCanceledException) when (!ct.IsCancellationRequested) { throw new ApiException("Sunucu yanıt vermedi (zaman aşımı)"); }
    }

    private async Task Relogin(CancellationToken ct)
    {
        if (!Account.IsConfigured) throw new ApiException("Önce Ayarlar bölümünden MECOPOS hesabınızla giriş yapın.");
        await LoginAsync(Account.ServerUrl, Account.Username, Account.Password, ct);
    }

    private static async Task<JsonElement> ReadJson(HttpResponseMessage res, CancellationToken ct)
    {
        var text = await res.Content.ReadAsStringAsync(ct);
        JsonElement json = default;
        try { if (text.Length > 0) json = JsonDocument.Parse(text).RootElement; } catch { /* HTML vb. */ }
        if (!res.IsSuccessStatusCode)
        {
            var msg = json.ValueKind == JsonValueKind.Object && json.TryGetProperty("error", out var e) ? e.GetString() : null;
            throw new ApiException(msg ?? $"Sunucu hatası ({(int)res.StatusCode})", res.StatusCode);
        }
        if (json.ValueKind == JsonValueKind.Undefined) throw new ApiException("Sunucu yanıtı okunamadı. Sunucu adresini kontrol edin.");
        return json;
    }

    public static string Str(JsonElement o, string name) =>
        o.ValueKind == JsonValueKind.Object && o.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
}
