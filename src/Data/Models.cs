namespace StoreHelper.Data;

public sealed class Product
{
    public string Id { get; set; } = "";
    public string Code { get; set; } = "";
    public string Barcode { get; set; } = "";
    public string Name { get; set; } = "";
    public string UnitCode { get; set; } = "C62";
    public int VatRate { get; set; }
    public decimal SalePrice { get; set; }
    /// <summary>Bir önceki satış fiyatı (fiyat değişince dolar; etiketlerde "eski fiyat" için).</summary>
    public decimal? OldPrice { get; set; }
    public bool IsWeighed { get; set; }
    public string Category { get; set; } = "";
    public string CategoryCode { get; set; } = "";
    public string Brand { get; set; } = "";
    public bool IsActive { get; set; } = true;
    public bool Deleted { get; set; }
    public DateTime UpdatedAt { get; set; }
    /// <summary>Etiket/teraziyi ilgilendiren alanlardan biri (ad, fiyat, barkod, birim) yerelde en son ne zaman değişti.</summary>
    public DateTime ChangedAt { get; set; }
    /// <summary>Terazi PLU numarası (yerel; boşsa ürün kodu kullanılır).</summary>
    public string Plu { get; set; } = "";
    /// <summary>Menşei (ISO-2 ülke kodu, ör. "TR"); boş = bilinmiyor.</summary>
    public string Origin { get; set; } = "";

    /// <summary>Varsayılan menşei kuralı: barkodlardan biri 869/868 ile başlıyorsa "TR", yoksa boş.</summary>
    public static string OriginFromBarcodes(IEnumerable<string> barcodes) =>
        barcodes.Any(b => b.StartsWith("869") || b.StartsWith("868")) ? "TR" : "";
    public static string NormalizeOrigin(string? s)
    {
        var o = (s ?? "").Trim().ToUpperInvariant();
        return o.Length > 3 ? o[..3] : o;
    }

    public string UnitText => UnitCode switch
    {
        "KGM" => "KG", "GRM" => "GR", "LTR" => "LT", "MTR" => "MT", "MLT" => "ML", "PA" => "PAKET", "BX" => "KUTU", _ => "ADET",
    };
    public DateTime? ChangedLocal => ChangedAt == DateTime.MinValue ? null : ChangedAt.ToLocalTime();
    public string EffectivePlu => !string.IsNullOrWhiteSpace(Plu) ? Plu.Trim() : Code.Trim();
    public bool PriceChanged => OldPrice.HasValue && OldPrice.Value != SalePrice;
}

public sealed class Category
{
    public string Code { get; set; } = "";
    public string Name { get; set; } = "";
    public string ParentCode { get; set; } = "";
    public int Level { get; set; }
    public override string ToString() => Name;
}

public enum ScaleBrand { Cas, Bizerba, Dibal, Generic }

public sealed class ScaleDef
{
    public long Id { get; set; }
    public string Name { get; set; } = "Terazi";
    public string Ip { get; set; } = "";
    public int Port { get; set; } = 20304;
    public ScaleBrand Brand { get; set; } = ScaleBrand.Cas;
    public string Department { get; set; } = "1";
    public bool Enabled { get; set; } = true;
    /// <summary>Dışa aktarımdan sonra çalıştırılacak komut (.vbs/.bat/.exe). Boşsa genel komut kullanılır.</summary>
    public string Command { get; set; } = "";
    public DateTime? LastSentAt { get; set; }

    public string BrandText => Brand switch
    {
        ScaleBrand.Cas => "CAS", ScaleBrand.Bizerba => "Bizerba", ScaleBrand.Dibal => "Dibal", _ => "Genel CSV",
    };
    public string LastSentText => LastSentAt?.ToLocalTime().ToString("dd.MM.yyyy HH:mm") ?? "—";
}
