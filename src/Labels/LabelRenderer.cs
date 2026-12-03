using System.Globalization;
using System.Printing;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using StoreHelper.Data;

namespace StoreHelper.Labels;

/// <summary>Şablon + ürün → WPF görseli (ekranda önizleme, tasarımcı ve yazdırma aynı çizimi kullanır).</summary>
public static class LabelRenderer
{
    public const double Dpmm = 96 / 25.4;       // 1 mm = 3.7795 DIP
    private const double PtToDip = 96.0 / 72.0;
    private static readonly CultureInfo Tr = CultureInfo.GetCultureInfo("tr-TR");

    public static Product SampleProduct { get; } = new()
    {
        Id = "sample", Code = "100245", Barcode = "8690000012343", Name = "Örnek Ürün Süzme Bal Cam Kavanoz 850 g",
        UnitCode = "C62", VatRate = 1, SalePrice = 189.90m, OldPrice = 214.50m, Category = "Kahvaltılık", Brand = "MECO", Plu = "245", Origin = "TR",
    };

    private static readonly Lazy<ImageSource> YerliUretim = new(() =>
    {
        var bmp = new BitmapImage();
        bmp.BeginInit();
        bmp.UriSource = new Uri("pack://application:,,,/MecoposStoreHelper;component/Assets/yerli-uretim.jpg");
        bmp.CacheOption = BitmapCacheOption.OnLoad;
        bmp.EndInit();
        bmp.Freeze();
        return bmp;
    });

    public static string Money(decimal v) => v.ToString("N2", Tr);

    /// <summary>Tek etiket çizer. design=true ise eski fiyat gibi koşullu öğeler de gösterilir.</summary>
    public static Canvas Render(LabelTemplate t, Product p, bool design = false)
    {
        var c = new Canvas
        {
            Width = t.WidthMm * Dpmm, Height = t.HeightMm * Dpmm, Background = Brushes.White, ClipToBounds = true,
            SnapsToDevicePixels = true,
        };
        TextOptions.SetTextFormattingMode(c, TextFormattingMode.Ideal);
        foreach (var e in t.Elements)
        {
            var fe = RenderElement(e, p, design);
            if (fe == null) continue;
            fe.Tag = e;
            Canvas.SetLeft(fe, e.X * Dpmm);
            Canvas.SetTop(fe, e.Y * Dpmm);
            c.Children.Add(fe);
        }
        if (t.Border)
            c.Children.Add(new Rectangle { Width = c.Width, Height = c.Height, Stroke = Brushes.Black, StrokeThickness = 0.6, IsHitTestVisible = false });
        return c;
    }

    public static FrameworkElement? RenderElement(LabelElement e, Product p, bool design)
    {
        double w = Math.Max(0.5, e.W) * Dpmm, h = Math.Max(0.3, e.H) * Dpmm;
        var fg = ParseBrush(e.Color) ?? Brushes.Black;
        var bg = ParseBrush(e.Background);
        switch (e.Field)
        {
            case LabelField.Box:
                return new Border
                {
                    Width = w, Height = h, Background = bg ?? Brushes.Transparent,
                    BorderBrush = fg, BorderThickness = new Thickness(e.Stroke * Dpmm),
                };
            case LabelField.OriginBadge:
                if (!design && p.Origin != "TR") return null;
                return new Border
                {
                    Width = w, Height = h, Background = bg ?? Brushes.Transparent,
                    Child = new Image { Source = YerliUretim.Value, Stretch = Stretch.Uniform },
                };
            case LabelField.Barcode:
                return BarcodeVisual(p.Barcode, w, h, e.ShowDigits, fg);
            case LabelField.Price:
                return PriceVisual(e, p.SalePrice, w, h, fg, bg);
            case LabelField.OldPrice:
                if (!design && !p.PriceChanged) return null;
                var old = p.OldPrice ?? p.SalePrice;
                var tb0 = TextVisual(e, (e.Currency ? "₺" : "") + Money(old), w, h, fg, bg);
                ((TextBlock)tb0.Child).TextDecorations = TextDecorations.Strikethrough;
                return tb0;
            default:
                return TextVisual(e, e.Text + FieldText(e.Field, p), w, h, fg, bg);
        }
    }

    private static string FieldText(LabelField f, Product p) => f switch
    {
        LabelField.Name => p.Name,
        LabelField.BarcodeText => p.Barcode,
        LabelField.Unit => p.UnitText,
        LabelField.Code => p.Code,
        LabelField.Plu => p.EffectivePlu,
        LabelField.Category => p.Category,
        LabelField.Brand => p.Brand,
        LabelField.Vat => "%" + p.VatRate,
        LabelField.Origin => p.Origin,
        LabelField.Date => DateTime.Now.ToString("dd.MM.yyyy", Tr),
        _ => "",
    };

    private static Border TextVisual(LabelElement e, string text, double w, double h, Brush fg, Brush? bg)
    {
        var tb = new TextBlock
        {
            Text = text, FontFamily = new FontFamily("Segoe UI"), FontSize = Math.Max(3, e.FontSize) * PtToDip,
            FontWeight = e.Bold ? FontWeights.Bold : FontWeights.Normal, Foreground = fg,
            TextAlignment = e.Align switch { TextAlign.Center => TextAlignment.Center, TextAlign.Right => TextAlignment.Right, _ => TextAlignment.Left },
            TextWrapping = e.MaxLines > 1 ? TextWrapping.Wrap : TextWrapping.NoWrap,
            TextTrimming = TextTrimming.CharacterEllipsis, LineStackingStrategy = LineStackingStrategy.BlockLineHeight,
        };
        tb.LineHeight = tb.FontSize * 1.12;
        tb.MaxHeight = tb.LineHeight * Math.Max(1, e.MaxLines) + 0.5;
        return new Border { Width = w, Height = h, Background = bg ?? Brushes.Transparent, Child = tb, ClipToBounds = true };
    }

    /// <summary>Fiyat: tam kısım büyük, kuruş küçük ve üstte; kutuya sığmazsa küçülür.</summary>
    private static FrameworkElement PriceVisual(LabelElement e, decimal price, double w, double h, Brush fg, Brush? bg)
    {
        var size = Math.Max(4, e.FontSize) * PtToDip;
        var s = Money(price);
        int comma = s.LastIndexOf(',');
        var tb = new TextBlock { FontFamily = new FontFamily("Segoe UI"), Foreground = fg, FontWeight = e.Bold ? FontWeights.Bold : FontWeights.SemiBold };
        if (e.Currency) tb.Inlines.Add(new Run("₺") { FontSize = size * 0.5, BaselineAlignment = BaselineAlignment.TextTop });
        if (e.SmallDecimals && comma > 0)
        {
            tb.Inlines.Add(new Run(s[..comma]) { FontSize = size });
            tb.Inlines.Add(new Run(s[comma..]) { FontSize = size * 0.5, BaselineAlignment = BaselineAlignment.TextTop });
        }
        else tb.Inlines.Add(new Run(s) { FontSize = size });

        var vb = new Viewbox
        {
            Child = tb, Stretch = Stretch.Uniform, StretchDirection = StretchDirection.DownOnly,
            HorizontalAlignment = e.Align switch { TextAlign.Center => HorizontalAlignment.Center, TextAlign.Right => HorizontalAlignment.Right, _ => HorizontalAlignment.Left },
            VerticalAlignment = VerticalAlignment.Center,
        };
        return new Border { Width = w, Height = h, Background = bg ?? Brushes.Transparent, Child = vb };
    }

    private static FrameworkElement BarcodeVisual(string code, double w, double h, bool digits, Brush fg)
    {
        var host = new Canvas { Width = w, Height = h, Background = Brushes.Transparent };
        var pat = Barcode.Encode(code);
        if (pat == null)
        {
            host.Children.Add(new TextBlock { Text = "barkod yok", Foreground = Brushes.Gray, FontSize = 8, Width = w, TextAlignment = TextAlignment.Center });
            return host;
        }
        double textH = digits ? Math.Min(h * 0.26, 4.2 * Dpmm) : 0;
        double barsH = h - textH;
        double mod = w / pat.TotalModules;
        var geo = new GeometryGroup();
        var isEan = pat.GuardBars.Count > 0;
        for (int i = 0; i < pat.Bars.Count; i++)
        {
            var (st, wd) = pat.Bars[i];
            double bh = isEan && pat.GuardBars.Contains(i) ? barsH + textH * 0.55 : barsH;
            geo.Children.Add(new RectangleGeometry(new Rect(st * mod, 0, wd * mod, bh)));
        }
        geo.Freeze();
        host.Children.Add(new Path { Data = geo, Fill = fg, SnapsToDevicePixels = true });
        if (digits)
        {
            var t = new TextBlock
            {
                Text = pat.Text, FontFamily = new FontFamily("Consolas"), Foreground = fg, FontSize = Math.Max(4, textH * 0.95),
                Width = w, TextAlignment = TextAlignment.Center,
            };
            var vb = new Viewbox { Child = t, Width = w, Height = textH, Stretch = Stretch.Uniform, StretchDirection = StretchDirection.DownOnly };
            Canvas.SetTop(vb, barsH);
            host.Children.Add(vb);
        }
        return host;
    }

    public static Brush? ParseBrush(string? hex)
    {
        if (string.IsNullOrWhiteSpace(hex)) return null;
        try { var b = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex)); b.Freeze(); return b; }
        catch { return null; }
    }

    // ---------------- Yazdırma ----------------

    /// <summary>
    /// Yazdırılacak belgeyi kurar. Rulo: her etiket ayrı sayfa (sayfa boyu = etiket boyu).
    /// Yaprak: A4 üzerine ızgara; skip ile yarım kullanılmış yaprağın ilk N etiketi atlanır.
    /// </summary>
    public static FixedDocument BuildDocument(LabelTemplate t, IReadOnlyList<Product> labels, int skip = 0)
    {
        var doc = new FixedDocument();
        if (t.Kind == LabelKind.Roll)
        {
            var size = new Size(t.WidthMm * Dpmm, t.HeightMm * Dpmm);
            doc.DocumentPaginator.PageSize = size;
            foreach (var p in labels)
            {
                var page = new FixedPage { Width = size.Width, Height = size.Height, Background = Brushes.White };
                page.Children.Add(Render(t, p));
                doc.Pages.Add(new PageContent { Child = page });
            }
            return doc;
        }

        var pageSize = new Size(t.PageWidthMm * Dpmm, t.PageHeightMm * Dpmm);
        doc.DocumentPaginator.PageSize = pageSize;
        int perPage = Math.Max(1, t.Columns * t.Rows);
        var slots = Enumerable.Repeat<Product?>(null, Math.Clamp(skip, 0, perPage - 1)).Concat(labels).ToList();
        for (int start = 0; start < slots.Count; start += perPage)
        {
            var page = new FixedPage { Width = pageSize.Width, Height = pageSize.Height, Background = Brushes.White };
            for (int i = 0; i < perPage && start + i < slots.Count; i++)
            {
                if (slots[start + i] is not { } p) continue;
                int col = i % t.Columns, row = i / t.Columns;
                var lbl = Render(t, p);
                FixedPage.SetLeft(lbl, (t.MarginLeftMm + col * (t.WidthMm + t.GapXMm)) * Dpmm);
                FixedPage.SetTop(lbl, (t.MarginTopMm + row * (t.HeightMm + t.GapYMm)) * Dpmm);
                page.Children.Add(lbl);
            }
            doc.Pages.Add(new PageContent { Child = page });
        }
        return doc;
    }

    public static IEnumerable<string> Printers()
    {
        try
        {
            using var server = new LocalPrintServer();
            return server.GetPrintQueues([EnumeratedPrintQueueTypes.Local, EnumeratedPrintQueueTypes.Connections])
                .Select(q => q.FullName).OrderBy(n => n).ToList();
        }
        catch { return []; }
    }

    public static string? DefaultPrinter()
    {
        try { return LocalPrintServer.GetDefaultPrintQueue().FullName; } catch { return null; }
    }

    public static void Print(LabelTemplate t, IReadOnlyList<Product> labels, string printerName, int skip = 0)
    {
        var doc = BuildDocument(t, labels, skip);
        using var server = new LocalPrintServer();
        var queue = server.GetPrintQueues([EnumeratedPrintQueueTypes.Local, EnumeratedPrintQueueTypes.Connections])
            .FirstOrDefault(q => q.FullName == printerName) ?? throw new InvalidOperationException("Yazıcı bulunamadı: " + printerName);
        var ticket = queue.DefaultPrintTicket ?? new PrintTicket();
        var w = (t.Kind == LabelKind.Roll ? t.WidthMm : t.PageWidthMm) * Dpmm;
        var h = (t.Kind == LabelKind.Roll ? t.HeightMm : t.PageHeightMm) * Dpmm;
        ticket.PageMediaSize = t.Kind == LabelKind.Sheet ? new PageMediaSize(PageMediaSizeName.ISOA4, w, h) : new PageMediaSize(w, h);
        ticket.PageOrientation = PageOrientation.Portrait;
        var writer = PrintQueue.CreateXpsDocumentWriter(queue);
        writer.Write(doc.DocumentPaginator, ticket);
    }
}
