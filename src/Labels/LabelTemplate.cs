using System.Text.Json;
using System.Text.Json.Serialization;

namespace StoreHelper.Labels;

public enum LabelKind { Roll, Sheet }

public enum LabelField
{
    Name, Price, OldPrice, Barcode, BarcodeText, Unit, Code, Plu, Category, Brand, Vat, Date, Text, Box,
    /// <summary>Menşei metni (ör. "TR").</summary>
    Origin,
    /// <summary>"Yerli Üretim" logosu; yalnızca menşei TR olan üründe basılır.</summary>
    OriginBadge,
}

public enum TextAlign { Left, Center, Right }

/// <summary>Etiket üzerindeki tek bir öğe. Konum ve boyutlar milimetre cinsindendir.</summary>
public sealed class LabelElement
{
    public LabelField Field { get; set; }
    public double X { get; set; }
    public double Y { get; set; }
    public double W { get; set; } = 20;
    public double H { get; set; } = 6;
    public double FontSize { get; set; } = 10;
    public bool Bold { get; set; }
    public TextAlign Align { get; set; }
    public string Color { get; set; } = "#000000";
    /// <summary>Box için dolgu; metinler için arka plan (boş = saydam).</summary>
    public string Background { get; set; } = "";
    /// <summary>Text öğesinin içeriği; diğer alanlar için önek (ör. "Kod: ").</summary>
    public string Text { get; set; } = "";
    /// <summary>Fiyat: kuruş kısmı küçük ve üstte yazılır.</summary>
    public bool SmallDecimals { get; set; } = true;
    /// <summary>Fiyat: "₺" simgesi.</summary>
    public bool Currency { get; set; } = true;
    /// <summary>Barkod: altında rakamlar.</summary>
    public bool ShowDigits { get; set; } = true;
    public int MaxLines { get; set; } = 2;
    /// <summary>Box: kenarlık kalınlığı (mm).</summary>
    public double Stroke { get; set; }

    public LabelElement Clone() => (LabelElement)MemberwiseClone();

    [JsonIgnore]
    public string DisplayName => Field switch
    {
        LabelField.Name => "Ürün adı", LabelField.Price => "Fiyat", LabelField.OldPrice => "Eski fiyat",
        LabelField.Barcode => "Barkod", LabelField.BarcodeText => "Barkod numarası", LabelField.Unit => "Birim",
        LabelField.Code => "Ürün kodu", LabelField.Plu => "PLU", LabelField.Category => "Kategori", LabelField.Brand => "Marka",
        LabelField.Vat => "KDV", LabelField.Date => "Tarih", LabelField.Text => "Sabit metin: " + Text, LabelField.Box => "Kutu / çizgi",
        LabelField.Origin => "Menşei", LabelField.OriginBadge => "Yerli Üretim logosu",
        _ => Field.ToString(),
    };
}

/// <summary>Etiket şablonu. Rulo (termal / ribbonlu yazıcı, her sayfa = 1 etiket) veya yaprak (A4 üzerinde ızgara).</summary>
public sealed class LabelTemplate
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "Yeni şablon";
    public LabelKind Kind { get; set; }
    public double WidthMm { get; set; } = 58;
    public double HeightMm { get; set; } = 40;
    public bool Border { get; set; }

    // Yaprak (A4) düzeni
    public double PageWidthMm { get; set; } = 210;
    public double PageHeightMm { get; set; } = 297;
    public int Columns { get; set; } = 3;
    public int Rows { get; set; } = 8;
    public double MarginLeftMm { get; set; }
    public double MarginTopMm { get; set; }
    public double GapXMm { get; set; }
    public double GapYMm { get; set; }

    public List<LabelElement> Elements { get; set; } = [];

    [JsonIgnore]
    public string SizeText => Kind == LabelKind.Sheet
        ? $"A4 · {Columns}×{Rows} · {WidthMm:0.#}×{HeightMm:0.#} mm"
        : $"Rulo · {WidthMm:0.#}×{HeightMm:0.#} mm";

    private static readonly JsonSerializerOptions Json = new() { Converters = { new JsonStringEnumConverter() } };
    public string ToJson() => JsonSerializer.Serialize(this, Json);
    public static LabelTemplate FromJson(string s) => JsonSerializer.Deserialize<LabelTemplate>(s, Json)!;
    public LabelTemplate Clone() => FromJson(ToJson());
    public override string ToString() => Name;

    /// <summary>"Yerli Üretim" logosunun en/boy oranı (900×387).</summary>
    public const double BadgeRatio = 900.0 / 387.0;

    /// <summary>Hazır şablonlarda "Yerli Üretim" logosunun yeri (fiyat/ad/barkodla çakışmayan boş alan).</summary>
    public static LabelElement? DefaultBadge(string templateId) => templateId switch
    {
        // Eski fiyatın altı, barkodun üstü
        "thermal-58x40" => new() { Field = LabelField.OriginBadge, X = 2, Y = 18.4, W = 14, H = 14 / BadgeRatio },
        // Barkodun sağı, eski fiyat satırının solu
        "ribbon-100x50" => new() { Field = LabelField.OriginBadge, X = 47, Y = 22.4, W = 13, H = 13 / BadgeRatio },
        // Fiyatın altı, birim/tarih satırlarının solu
        "a4-70x37" => new() { Field = LabelField.OriginBadge, X = 33, Y = 27, W = 16, H = 16 / BadgeRatio },
        _ => null,
    };

    /// <summary>İlk açılışta yüklenen hazır şablonlar.</summary>
    public static List<LabelTemplate> Defaults()
    {
        var list = BaseDefaults();
        foreach (var t in list) if (DefaultBadge(t.Id) is { } b) t.Elements.Add(b);
        return list;
    }

    private static List<LabelTemplate> BaseDefaults() =>
    [
        new()
        {
            Id = "thermal-58x40", Name = "Raf Etiketi 58×40 · Termal", Kind = LabelKind.Roll, WidthMm = 58, HeightMm = 40,
            Elements =
            [
                new() { Field = LabelField.Name, X = 2, Y = 1.5, W = 54, H = 9, FontSize = 9, Bold = true, MaxLines = 2 },
                new() { Field = LabelField.Box, X = 2, Y = 11, W = 54, H = 0.3, Background = "#000000" },
                new() { Field = LabelField.Price, X = 22, Y = 12.5, W = 34, H = 15, FontSize = 30, Bold = true, Align = TextAlign.Right },
                new() { Field = LabelField.Unit, X = 22, Y = 27, W = 34, H = 4, FontSize = 7, Align = TextAlign.Right, Text = "/ " },
                new() { Field = LabelField.OldPrice, X = 2, Y = 13, W = 20, H = 5, FontSize = 8, Align = TextAlign.Left },
                new() { Field = LabelField.Barcode, X = 2, Y = 25, W = 30, H = 13, ShowDigits = true },
                new() { Field = LabelField.Date, X = 34, Y = 34.5, W = 22, H = 4, FontSize = 6, Align = TextAlign.Right, Color = "#444444" },
            ],
        },
        new()
        {
            Id = "ribbon-100x50", Name = "Raf Etiketi 100×50 · Ribbon", Kind = LabelKind.Roll, WidthMm = 100, HeightMm = 50, Border = false,
            Elements =
            [
                new() { Field = LabelField.Box, X = 0, Y = 0, W = 100, H = 8, Background = "#000000" },
                new() { Field = LabelField.Category, X = 3, Y = 1.2, W = 60, H = 6, FontSize = 9, Bold = true, Color = "#FFFFFF" },
                new() { Field = LabelField.Code, X = 60, Y = 1.4, W = 37, H = 6, FontSize = 8, Color = "#FFFFFF", Align = TextAlign.Right, Text = "Kod: " },
                new() { Field = LabelField.Name, X = 3, Y = 10, W = 94, H = 12, FontSize = 14, Bold = true, MaxLines = 2 },
                new() { Field = LabelField.Barcode, X = 3, Y = 26, W = 40, H = 20, ShowDigits = true },
                new() { Field = LabelField.OldPrice, X = 46, Y = 23, W = 51, H = 6, FontSize = 11, Align = TextAlign.Right },
                new() { Field = LabelField.Price, X = 46, Y = 28, W = 51, H = 17, FontSize = 44, Bold = true, Align = TextAlign.Right },
                new() { Field = LabelField.Unit, X = 46, Y = 44.5, W = 51, H = 4, FontSize = 7, Align = TextAlign.Right, Text = "Birim: " },
                new() { Field = LabelField.Date, X = 3, Y = 46, W = 40, H = 3.5, FontSize = 6, Color = "#555555" },
            ],
        },
        new()
        {
            Id = "a4-70x37", Name = "A4 Raf Etiketi 70×37 (3×8)", Kind = LabelKind.Sheet, WidthMm = 70, HeightMm = 37, Border = true,
            Columns = 3, Rows = 8, MarginLeftMm = 0, MarginTopMm = 0.5, GapXMm = 0, GapYMm = 0,
            Elements =
            [
                new() { Field = LabelField.Name, X = 3, Y = 2.5, W = 64, H = 9, FontSize = 10, Bold = true, MaxLines = 2 },
                new() { Field = LabelField.Price, X = 30, Y = 12, W = 37, H = 14, FontSize = 30, Bold = true, Align = TextAlign.Right },
                new() { Field = LabelField.OldPrice, X = 3, Y = 12, W = 26, H = 5, FontSize = 8 },
                new() { Field = LabelField.Barcode, X = 3, Y = 19, W = 28, H = 15, ShowDigits = true },
                new() { Field = LabelField.Unit, X = 33, Y = 26.5, W = 34, H = 4, FontSize = 7, Align = TextAlign.Right, Text = "/ " },
                new() { Field = LabelField.Date, X = 33, Y = 31, W = 34, H = 3.5, FontSize = 6, Align = TextAlign.Right, Color = "#555555" },
            ],
        },
    ];
}
