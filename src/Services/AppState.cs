using StoreHelper.Data;
using StoreHelper.Labels;

namespace StoreHelper.Services;

/// <summary>Ekranların paylaştığı bellek içi veri (SQLite'tan yüklenir, senkron sonrası yenilenir).</summary>
public static class AppState
{
    public static readonly ApiClient Api = new();
    public static readonly SyncService Sync = new(Api);

    public static List<Product> Products { get; private set; } = [];
    public static Dictionary<string, Product> ById { get; private set; } = [];
    public static Dictionary<string, string> Barcodes { get; private set; } = [];
    public static List<Category> Categories { get; private set; } = [];
    public static List<LabelTemplate> Templates { get; private set; } = [];

    /// <summary>Ürün/kategori verisi yenilendi.</summary>
    public static event Action? DataChanged;
    /// <summary>Şablon listesi değişti.</summary>
    public static event Action? TemplatesChanged;

    public static DateTime? LastLabelPrintAt { get => Db.GetTime("last_label_print_at"); set => Db.SetTime("last_label_print_at", value); }
    public static DateTime? LastScaleSendAt { get => Db.GetTime("last_scale_send_at"); set => Db.SetTime("last_scale_send_at", value); }
    public static DateTime? LastSyncAt => Db.GetTime("last_sync_at");

    public static void LoadAll()
    {
        ReloadData(raise: false);
        ReloadTemplates(raise: false);
    }

    public static void ReloadData(bool raise = true)
    {
        Products = Db.LoadProducts();
        ById = Products.ToDictionary(p => p.Id);
        Barcodes = Db.BarcodeIndex();
        Categories = Db.LoadCategories();
        if (raise) DataChanged?.Invoke();
    }

    public static void ReloadTemplates(bool raise = true)
    {
        var rows = Db.LoadTemplates();
        if (rows.Count == 0 && Db.Get("templates_seeded") == null)
        {
            int i = 0;
            foreach (var t in LabelTemplate.Defaults()) Db.SaveTemplate(t.Id, t.ToJson(), i++);
            Db.Set("templates_seeded", "1");
            rows = Db.LoadTemplates();
        }
        Templates = rows.Select(r => { try { return LabelTemplate.FromJson(r.json); } catch { return null; } })
            .Where(t => t != null).Cast<LabelTemplate>().ToList();
        if (Db.Get("templates_origin_badge") == null)
        {
            // Bir kerelik: daha önce kaydedilmiş hazır şablonlara "Yerli Üretim" logosu eklenir
            for (int i = 0; i < Templates.Count; i++)
            {
                var t = Templates[i];
                if (LabelTemplate.DefaultBadge(t.Id) is not { } b || t.Elements.Any(e => e.Field == LabelField.OriginBadge)) continue;
                t.Elements.Add(b);
                Db.SaveTemplate(t.Id, t.ToJson(), i);
            }
            Db.Set("templates_origin_badge", "1");
        }
        if (raise) TemplatesChanged?.Invoke();
    }

    public static void SaveTemplate(LabelTemplate t)
    {
        int idx = Templates.FindIndex(x => x.Id == t.Id);
        Db.SaveTemplate(t.Id, t.ToJson(), idx >= 0 ? idx : Templates.Count);
        ReloadTemplates();
    }

    /// <summary>Okutulan barkod/kod/PLU ile ürün bulur.</summary>
    public static Product? Find(string code)
    {
        code = code.Trim();
        if (code.Length == 0) return null;
        if (Barcodes.TryGetValue(code, out var id) && ById.TryGetValue(id, out var p)) return p;
        return Products.FirstOrDefault(x => x.Code == code) ?? Products.FirstOrDefault(x => x.EffectivePlu == code);
    }

    /// <summary>Verilen zamandan sonra değişen ürünler (zaman yoksa hepsi).</summary>
    public static List<Product> ChangedSince(DateTime? since) =>
        since == null ? Products.Where(p => p.IsActive).ToList() : Products.Where(p => p.IsActive && p.ChangedAt > since.Value).ToList();

    public static bool Matches(Product p, string q)
    {
        if (q.Length == 0) return true;
        return p.Name.Contains(q, StringComparison.CurrentCultureIgnoreCase) || p.Barcode.Contains(q) || p.Code.Contains(q, StringComparison.OrdinalIgnoreCase)
               || p.EffectivePlu == q || (Barcodes.TryGetValue(q, out var id) && id == p.Id);
    }
}
