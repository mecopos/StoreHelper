using System.Text.Json;
using StoreHelper.Data;

namespace StoreHelper.Services;

public sealed record SyncResult(int Received, int Added, int Changed, int Categories, bool Full);

/// <summary>
/// Sunucudan ürün/barkod/kategori çeker. İlk senkron tam, sonrakiler "since" ile artımlıdır (sunucunun serverTime değeri saklanır).
/// </summary>
public sealed class SyncService(ApiClient api)
{
    private const int PageSize = 2000;

    public async Task<SyncResult> SyncAsync(bool full, IProgress<string>? progress = null, CancellationToken ct = default)
    {
        var since = full ? null : Db.GetTime("last_sync_server_time");
        var now = DateTime.UtcNow;
        int received = 0, added = 0, changed = 0;
        string? serverTime = null;
        var seen = new HashSet<string>();

        for (int page = 1; ; page++)
        {
            progress?.Report(page == 1 ? "Ürünler alınıyor…" : $"Ürünler alınıyor… ({received:N0})");
            var q = $"/products/sync?limit={PageSize}&page={page}";
            if (since.HasValue) q += "&since=" + Uri.EscapeDataString(since.Value.ToString("o"));
            var res = await api.GetAsync(q, ct);
            if (page == 1) serverTime = ApiClient.Str(res, "serverTime");

            var batch = res.GetProperty("products").EnumerateArray().Select(Map).ToList();
            received += batch.Count;
            foreach (var (p, _) in batch) seen.Add(p.Id);
            var (a, c) = Db.UpsertProducts(batch, now);
            added += a; changed += c;

            if (!(res.TryGetProperty("hasMore", out var hm) && hm.ValueKind == JsonValueKind.True)) break;
        }

        if (since == null) Db.MarkMissingDeleted(seen);

        progress?.Report("Kategoriler alınıyor…");
        var cats = await api.GetAsync("/categories", ct);
        var catList = cats.EnumerateArray().Select(c => new Category
        {
            Code = ApiClient.Str(c, "code"), Name = ApiClient.Str(c, "name"), ParentCode = ApiClient.Str(c, "parentCode"),
            Level = c.TryGetProperty("level", out var l) && l.ValueKind == JsonValueKind.Number ? l.GetInt32() : 1,
        }).Where(c => c.Code.Length > 0).ToList();
        Db.ReplaceCategories(catList);

        if (!string.IsNullOrEmpty(serverTime) && DateTime.TryParse(serverTime, null, System.Globalization.DateTimeStyles.RoundtripKind, out var st))
            Db.SetTime("last_sync_server_time", st);
        Db.SetTime("last_sync_at", now);
        Db.AddHistory("sync", $"{received:N0} kayıt alındı · {added:N0} yeni · {changed:N0} değişen");
        return new SyncResult(received, added, changed, catList.Count, since == null);
    }

    private static (Product, List<string>) Map(JsonElement o)
    {
        var p = new Product
        {
            Id = ApiClient.Str(o, "id") is { Length: > 0 } id ? id : ApiClient.Str(o, "_id"),
            Code = ApiClient.Str(o, "code"),
            Barcode = ApiClient.Str(o, "barcode"),
            Name = ApiClient.Str(o, "name"),
            UnitCode = ApiClient.Str(o, "unitCode") is { Length: > 0 } u ? u : "C62",
            VatRate = Num(o, "vatRate") is var v ? (int)v : 0,
            SalePrice = Math.Round((decimal)Num(o, "salePrice"), 2),
            IsWeighed = Bool(o, "isWeighed"),
            Category = ApiClient.Str(o, "category"),
            CategoryCode = ApiClient.Str(o, "categoryCode"),
            Brand = ApiClient.Str(o, "brand"),
            IsActive = !o.TryGetProperty("isActive", out var a) || a.ValueKind != JsonValueKind.False,
            Deleted = Bool(o, "deleted"),
            UpdatedAt = DateTime.TryParse(ApiClient.Str(o, "updatedAt"), null, System.Globalization.DateTimeStyles.RoundtripKind, out var d) ? d.ToUniversalTime() : DateTime.UtcNow,
        };
        var bcs = new List<string>();
        if (p.Barcode.Length > 0) bcs.Add(p.Barcode);
        if (o.TryGetProperty("barcodes", out var arr) && arr.ValueKind == JsonValueKind.Array)
            bcs.AddRange(arr.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString()!));
        if (o.TryGetProperty("barcodeUnits", out var bu) && bu.ValueKind == JsonValueKind.Array)
            bcs.AddRange(bu.EnumerateArray().Select(x => ApiClient.Str(x, "code")));
        var list = bcs.Where(b => !string.IsNullOrWhiteSpace(b)).Select(b => b.Trim()).ToList();
        // Menşei sunucudan gelir; eski sunucu sürümü göndermiyorsa barkod kuralı uygulanır
        p.Origin = o.TryGetProperty("origin", out var og)
            ? Product.NormalizeOrigin(og.ValueKind == JsonValueKind.String ? og.GetString() : "")
            : Product.OriginFromBarcodes(list);
        return (p, list);
    }

    private static double Num(JsonElement o, string n) => o.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : 0;
    private static bool Bool(JsonElement o, string n) => o.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.True;
}
