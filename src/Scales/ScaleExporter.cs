using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using StoreHelper.Data;

namespace StoreHelper.Scales;

public enum PriceFormat { Comma, Dot, Kurus }

/// <summary>Terazi aktarımının genel ayarları (SQLite settings).</summary>
public static class ScaleSettings
{
    public static string ExportFolder
    {
        get => Db.Get("scale_folder") is { Length: > 0 } f ? f : Path.Combine(Db.FolderPath, "terazi");
        set => Db.Set("scale_folder", value.Trim());
    }
    public static string GlobalCommand { get => Db.Get("scale_command") ?? ""; set => Db.Set("scale_command", value.Trim()); }
    public static PriceFormat PriceFormat { get => Enum.TryParse<PriceFormat>(Db.Get("scale_price_fmt"), out var f) ? f : PriceFormat.Comma; set => Db.Set("scale_price_fmt", value.ToString()); }
    public static string Delimiter { get => Db.Get("scale_delim") is { Length: > 0 } d ? d : ";"; set => Db.Set("scale_delim", value); }
    /// <summary>true: Windows-1254 (çoğu terazi programı), false: UTF-8.</summary>
    public static bool Ansi { get => Db.Get("scale_ansi") != "0"; set => Db.Set("scale_ansi", value ? "1" : "0"); }
    public static bool OnlyWeighed { get => Db.Get("scale_only_weighed") != "0"; set => Db.Set("scale_only_weighed", value ? "1" : "0"); }
    public static bool WaitCommand { get => Db.Get("scale_wait") != "0"; set => Db.Set("scale_wait", value ? "1" : "0"); }
}

/// <summary>Terazi programlarının içe aktaracağı CSV dosyalarını üretir ve isteğe bağlı script/exe çalıştırır.</summary>
public static class ScaleExporter
{
    static ScaleExporter() => Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

    public static string[] Header(ScaleBrand b) => b switch
    {
        ScaleBrand.Cas => ["PLU_NO", "ITEM_CODE", "NAME", "UNIT_PRICE", "WEIGHT_UNIT", "DEPARTMENT", "BARCODE"],
        ScaleBrand.Bizerba => ["PLU", "ARTNR", "BEZEICHNUNG", "GRUNDPREIS", "PREISEINHEIT", "ABTEILUNG", "EAN"],
        ScaleBrand.Dibal => ["CODE", "NAME", "PRICE", "TYPE", "SECTION", "BARCODE"],
        _ => ["PLU", "BARKOD", "KOD", "AD", "FIYAT", "BIRIM", "KDV", "KATEGORI", "DEPARTMAN"],
    };

    private static string[] Row(ScaleBrand b, Product p, ScaleDef s)
    {
        var price = FormatPrice(p.SalePrice);
        var name = Clean(p.Name);
        return b switch
        {
            // CAS: 0 = ağırlık (kg), 1 = adet
            ScaleBrand.Cas => [p.EffectivePlu, p.Code, name, price, p.IsWeighed ? "0" : "1", s.Department, p.Barcode],
            ScaleBrand.Bizerba => [p.EffectivePlu, p.Code, name, price, p.IsWeighed ? "kg" : "St", s.Department, p.Barcode],
            // Dibal: W = tartılı, U = adetli
            ScaleBrand.Dibal => [p.EffectivePlu, name, price, p.IsWeighed ? "W" : "U", s.Department, p.Barcode],
            _ => [p.EffectivePlu, p.Barcode, p.Code, name, price, p.UnitText, p.VatRate.ToString(), Clean(p.Category), s.Department],
        };
    }

    public static string FormatPrice(decimal v) => ScaleSettings.PriceFormat switch
    {
        PriceFormat.Dot => v.ToString("0.00", CultureInfo.InvariantCulture),
        PriceFormat.Kurus => ((long)Math.Round(v * 100)).ToString(CultureInfo.InvariantCulture),
        _ => v.ToString("0.00", CultureInfo.GetCultureInfo("tr-TR")),
    };

    private static string Clean(string s) => s.Replace('\r', ' ').Replace('\n', ' ').Replace(ScaleSettings.Delimiter, " ").Trim();

    public static string FilePath(ScaleDef s)
    {
        var safe = string.Concat(s.Name.Select(ch => Path.GetInvalidFileNameChars().Contains(ch) || ch == ' ' ? '_' : ch));
        return Path.Combine(ScaleSettings.ExportFolder, $"terazi{s.Id}_{safe}.csv");
    }

    /// <summary>Ürünleri teraziye özel CSV'ye yazar (sabit adlı dosya + arşiv kopyası). Yazılan dosyanın yolunu döner.</summary>
    public static string Export(ScaleDef s, IReadOnlyList<Product> products)
    {
        Directory.CreateDirectory(ScaleSettings.ExportFolder);
        var d = ScaleSettings.Delimiter;
        var sb = new StringBuilder();
        sb.AppendLine(string.Join(d, Header(s.Brand)));
        foreach (var p in products) sb.AppendLine(string.Join(d, Row(s.Brand, p, s)));
        var enc = ScaleSettings.Ansi ? Encoding.GetEncoding(1254) : new UTF8Encoding(false);
        var path = FilePath(s);
        File.WriteAllText(path, sb.ToString(), enc);

        var archive = Path.Combine(ScaleSettings.ExportFolder, "arsiv");
        Directory.CreateDirectory(archive);
        File.Copy(path, Path.Combine(archive, $"{Path.GetFileNameWithoutExtension(path)}_{DateTime.Now:yyyyMMdd_HHmmss}.csv"), true);
        return path;
    }

    /// <summary>{file} {ip} {port} {name} {dept} {folder} yer tutucularını doldurur.</summary>
    public static string ExpandCommand(string cmd, ScaleDef s, string file) => cmd
        .Replace("{file}", file).Replace("{ip}", s.Ip).Replace("{port}", s.Port.ToString())
        .Replace("{name}", s.Name).Replace("{dept}", s.Department).Replace("{folder}", ScaleSettings.ExportFolder);

    /// <summary>Komutu cmd.exe üzerinden çalıştırır (.vbs, .bat, .exe hepsi olur). Bekleniyorsa çıkış kodunu döner.</summary>
    public static async Task<int?> RunCommandAsync(string command, bool wait, CancellationToken ct = default)
    {
        var psi = new ProcessStartInfo("cmd.exe", "/c \"" + command + "\"")
        {
            UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = ScaleSettings.ExportFolder,
        };
        using var proc = Process.Start(psi) ?? throw new InvalidOperationException("Komut başlatılamadı");
        if (!wait) return null;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromMinutes(10));
        await proc.WaitForExitAsync(timeout.Token);
        return proc.ExitCode;
    }

    /// <summary>Teraziye erişimi dener: önce TCP portu, olmazsa ping.</summary>
    public static async Task<(bool ok, string message)> TestAsync(ScaleDef s)
    {
        if (string.IsNullOrWhiteSpace(s.Ip)) return (false, "IP adresi girilmemiş");
        if (s.Port > 0)
        {
            try
            {
                using var tcp = new TcpClient();
                using var cts = new CancellationTokenSource(2000);
                await tcp.ConnectAsync(s.Ip.Trim(), s.Port, cts.Token);
                return (true, $"Port {s.Port} açık");
            }
            catch { /* ping'e düş */ }
        }
        try
        {
            using var ping = new Ping();
            var r = await ping.SendPingAsync(s.Ip.Trim(), 1500);
            return r.Status == IPStatus.Success
                ? (true, $"Ping yanıtı {r.RoundtripTime} ms" + (s.Port > 0 ? $" (port {s.Port} kapalı)" : ""))
                : (false, "Yanıt yok: " + r.Status);
        }
        catch (Exception ex) { return (false, ex.InnerException?.Message ?? ex.Message); }
    }

    /// <summary>Örnek VBScript: terazi programını açar, dosyayı içe aktarma için tuş gönderir. Firma programına göre düzenlenir.</summary>
    public static string WriteSampleScript()
    {
        var dir = Path.Combine(Db.FolderPath, "scripts");
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, "terazi_gonder.vbs");
        if (!File.Exists(path))
            File.WriteAllText(path, """""
                ' MECOPOS Store Helper - örnek terazi aktarım scripti
                ' Kullanım (Store Helper komut alanı):
                '   wscript "C:\...\scripts\terazi_gonder.vbs" "{file}" "{ip}" "{name}"
                ' Terazinin kendi programını açar ve tuş göndererek dosyayı içe aktarır.
                ' Program yolu, pencere başlığı ve tuş sırası kullandığınız terazi yazılımına göre düzenlenmelidir.

                Option Explicit
                Dim sh, dosya, ip, ad
                Set sh = CreateObject("WScript.Shell")
                dosya = WScript.Arguments(0)
                ip = WScript.Arguments(1)
                ad = WScript.Arguments(2)

                Const PROGRAM = "C:\Program Files (x86)\CAS\CL-Works Pro\CL-Works.exe"
                Const PENCERE = "CL-Works"

                sh.Run """" & PROGRAM & """", 1, False
                WScript.Sleep 4000
                If Not sh.AppActivate(PENCERE) Then
                    WScript.Echo "Terazi programı penceresi bulunamadı: " & PENCERE
                    WScript.Quit 1
                End If

                ' Örnek akış: Dosya > İçe aktar > dosya yolu > Enter > Teraziye gönder
                sh.SendKeys "%d"            ' Alt+D (Dosya menüsü)
                WScript.Sleep 500
                sh.SendKeys "i"             ' İçe aktar
                WScript.Sleep 1000
                sh.SendKeys dosya
                sh.SendKeys "{ENTER}"
                WScript.Sleep 3000
                sh.SendKeys "{F5}"          ' Gönder (programa göre değişir)
                WScript.Sleep 5000

                WScript.Quit 0
                """"", Encoding.GetEncoding(1254)); // VBScript dosyayı ANSI okur
        return path;
    }
}
