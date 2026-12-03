using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using StoreHelper.Data;
using StoreHelper.Labels;
using StoreHelper.Services;

namespace StoreHelper.Views;

public sealed class PrintRow(Product p) : INotifyPropertyChanged
{
    public Product P { get; set; } = p;
    private bool _selected;
    private int _copies = 1;
    public bool Selected { get => _selected; set { if (_selected != value) { _selected = value; On(); } } }
    public int Copies { get => _copies; set { var v = Math.Clamp(value, 1, 999); if (_copies != v) { _copies = v; On(); } } }
    public event PropertyChangedEventHandler? PropertyChanged;
    private void On([CallerMemberName] string? n = null) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(n));
}

public partial class PrintView : UserControl, IPage
{
    private readonly Dictionary<string, PrintRow> _rows = new();
    private HashSet<string> _seenChanged = new();
    private bool _loading;

    public PrintView()
    {
        InitializeComponent();
        AppState.DataChanged += () => { if (IsVisible) OnShown(); };
        AppState.TemplatesChanged += LoadTemplates;
        LoadPrinters();
        LoadTemplates();
        SkipBox.TextChanged += (_, _) => UpdateSummary();
    }

    public void OnShown()
    {
        // Ürün nesneleri senkronla yenilenir; satırlar yeni nesnelere bağlanır, seçimler korunur
        foreach (var id in _rows.Keys.ToList())
            if (AppState.ById.TryGetValue(id, out var p)) _rows[id].P = p; else _rows.Remove(id);

        // Yeni değişen ürünler otomatik seçilir
        var changed = AppState.ChangedSince(AppState.LastLabelPrintAt);
        foreach (var p in changed.Where(p => !_seenChanged.Contains(p.Id))) Row(p).Selected = true;
        _seenChanged = changed.Select(p => p.Id).ToHashSet();

        var last = AppState.LastLabelPrintAt;
        Sub.Text = last is { } l ? $"Son etiket baskısı: {l.ToLocalTime():dd.MM.yyyy HH:mm} · bu tarihten sonra değişen {changed.Count:N0} ürün"
                                 : "Henüz etiket basılmadı — tüm ürünler değişmiş sayılır";
        LastPrint.Text = last is { } l2 ? "Son baskı: " + l2.ToLocalTime().ToString("dd.MM.yyyy HH:mm") : "Henüz baskı yapılmadı";
        Apply();
        Scan.Focus();
    }

    private PrintRow Row(Product p)
    {
        if (!_rows.TryGetValue(p.Id, out var r)) _rows[p.Id] = r = new PrintRow(p);
        return r;
    }

    // ---------------- Liste ----------------

    private void Mode_Checked(object sender, RoutedEventArgs e) { if (IsLoaded) Apply(); }

    private void Search_Changed(object sender, TextChangedEventArgs e)
    {
        SearchHint.Visibility = Search.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        Apply();
    }

    private void Apply()
    {
        var q = Search.Text.Trim();
        IEnumerable<Product> src = ModeAll.IsChecked == true ? AppState.Products
            : ModeQueue.IsChecked == true ? _rows.Values.Where(r => r.Selected).Select(r => r.P).OrderBy(p => p.Name)
            : AppState.ChangedSince(AppState.LastLabelPrintAt);
        var list = src.Where(p => AppState.Matches(p, q)).Select(Row).ToList();
        Grid.ItemsSource = list;
        Empty.Visibility = list.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        EmptyText.Text = ModeChanged.IsChecked == true && q.Length == 0
            ? "Son baskıdan sonra değişen ürün yok.\nBarkod okutarak veya \"Tüm ürünler\"den ekleyebilirsiniz."
            : ModeQueue.IsChecked == true ? "Seçili ürün yok" : "Ürün bulunamadı";
        Count.Text = $"{list.Count:N0} ürün listeleniyor";
        if (Grid.SelectedItem == null && list.Count > 0) Grid.SelectedIndex = 0;
        UpdateSummary();
    }

    private void Grid_SelectionChanged(object sender, SelectionChangedEventArgs e) => UpdatePreview();

    private void RowCheck_Click(object sender, RoutedEventArgs e) => UpdateSummary();

    private void Plus_Click(object sender, RoutedEventArgs e) => Bump(sender, +1);
    private void Minus_Click(object sender, RoutedEventArgs e) => Bump(sender, -1);
    private void Bump(object sender, int d)
    {
        if (((FrameworkElement)sender).DataContext is not PrintRow r) return;
        r.Copies += d;
        r.Selected = true;
        UpdateSummary();
    }

    private void SelectAll_Click(object sender, RoutedEventArgs e)
    {
        foreach (var r in (IEnumerable<PrintRow>)Grid.ItemsSource) r.Selected = true;
        UpdateSummary();
    }

    private void SelectNone_Click(object sender, RoutedEventArgs e)
    {
        foreach (var r in _rows.Values) r.Selected = false;
        if (ModeQueue.IsChecked == true) Apply(); else UpdateSummary();
    }

    // ---------------- Barkod okutma ----------------

    private void Scan_TextChanged(object sender, TextChangedEventArgs e) =>
        ScanHint.Visibility = Scan.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;

    private void Scan_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        var code = Scan.Text.Trim();
        Scan.Clear();
        if (code.Length == 0) return;
        var p = AppState.Find(code);
        if (p == null)
        {
            MainWindow.Instance.ShowToast($"Bulunamadı: {code}", MainWindow.ToastKind.Error);
            System.Media.SystemSounds.Hand.Play();
            return;
        }
        var r = Row(p);
        if (r.Selected) r.Copies++; else r.Selected = true;
        // Okutulanı görünür kıl: listede yoksa "Seçilenler"e geç
        if (Grid.ItemsSource is IEnumerable<PrintRow> cur && !cur.Contains(r)) ModeQueue.IsChecked = true;
        Grid.SelectedItem = r;
        Grid.ScrollIntoView(r);
        UpdateSummary();
        MainWindow.Instance.ShowToast($"{p.Name} · {r.Copies} adet", MainWindow.ToastKind.Info);
    }

    // ---------------- Şablon / yazıcı ----------------

    private LabelTemplate? Tpl => TemplateBox.SelectedItem as LabelTemplate;

    private void LoadTemplates()
    {
        _loading = true;
        var selId = Tpl?.Id ?? Db.Get("print_template");
        TemplateBox.ItemsSource = AppState.Templates;
        TemplateBox.SelectedItem = AppState.Templates.FirstOrDefault(t => t.Id == selId) ?? AppState.Templates.FirstOrDefault();
        _loading = false;
        Template_Changed(this, null!);
    }

    private void LoadPrinters()
    {
        var list = LabelRenderer.Printers().ToList();
        PrinterBox.ItemsSource = list;
        if (list.Count == 0) PrinterBox.ItemsSource = new[] { "(yazıcı bulunamadı)" };
    }

    private void Template_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || Tpl is not { } t) return;
        Db.Set("print_template", t.Id);
        TemplateInfo.Text = t.SizeText;
        SkipPanel.Visibility = t.Kind == LabelKind.Sheet ? Visibility.Visible : Visibility.Collapsed;
        // Her şablon kendi yazıcısını hatırlar (termal şablon → etiket yazıcısı, A4 → lazer)
        var saved = Db.Get("printer_" + t.Id) ?? LabelRenderer.DefaultPrinter();
        if (PrinterBox.ItemsSource is IEnumerable<string> names && names.Contains(saved)) PrinterBox.SelectedItem = saved;
        else if (PrinterBox.SelectedIndex < 0) PrinterBox.SelectedIndex = 0;
        UpdatePreview();
        UpdateSummary();
    }

    private void Printer_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (!_loading && Tpl is { } t && PrinterBox.SelectedItem is string s) Db.Set("printer_" + t.Id, s);
    }

    private void UpdatePreview()
    {
        if (Tpl is not { } t) { PreviewHost.Child = null; return; }
        var p = (Grid.SelectedItem as PrintRow)?.P ?? LabelRenderer.SampleProduct;
        PreviewName.Text = p == LabelRenderer.SampleProduct ? "örnek ürün" : p.Name;
        PreviewHost.Child = LabelRenderer.Render(t, p);
    }

    private List<Product> Labels() =>
        _rows.Values.Where(r => r.Selected).OrderBy(r => r.P.Name).SelectMany(r => Enumerable.Repeat(r.P, r.Copies)).ToList();

    private void UpdateSummary()
    {
        var selected = _rows.Values.Count(r => r.Selected);
        var labels = _rows.Values.Where(r => r.Selected).Sum(r => r.Copies);
        Summary.Text = $"{labels:N0} etiket";
        var sub = $"{selected:N0} ürün";
        if (Tpl is { Kind: LabelKind.Sheet } t)
        {
            int per = Math.Max(1, t.Columns * t.Rows);
            sub += $" · {(labels + Skip() + per - 1) / per:N0} A4 sayfa";
        }
        SummarySub.Text = sub;
        PrintBtn.IsEnabled = labels > 0 && Tpl != null;
        PrintBtnText.Text = labels > 0 ? $"{labels:N0} etiket yazdır" : "Yazdır";
    }

    private int Skip() => int.TryParse(SkipBox.Text, out var n) ? Math.Max(0, n) : 0;

    // ---------------- Yazdır ----------------

    private void Print_Click(object sender, RoutedEventArgs e)
    {
        if (Tpl is not { } t) return;
        if (PrinterBox.SelectedItem is not string printer || printer.StartsWith('('))
        {
            MainWindow.Instance.ShowAlert("Yazıcı yok", "Bu bilgisayarda yüklü yazıcı bulunamadı. Etiket yazıcınızın sürücüsünü kurup tekrar deneyin.", danger: true);
            return;
        }
        var labels = Labels();
        try
        {
            Mouse.OverrideCursor = Cursors.Wait;
            LabelRenderer.Print(t, labels, printer, t.Kind == LabelKind.Sheet ? Skip() : 0);
        }
        catch (Exception ex)
        {
            Db.AddHistory("error", "Etiket baskısı başarısız: " + ex.Message);
            MainWindow.Instance.ShowAlert("Yazdırılamadı", ex.Message, danger: true);
            return;
        }
        finally { Mouse.OverrideCursor = null; }

        var products = _rows.Values.Count(r => r.Selected);
        Db.AddHistory("print", $"{labels.Count:N0} etiket basıldı ({products:N0} ürün) · {t.Name} → {printer}");
        if (MarkPrinted.IsChecked == true)
        {
            AppState.LastLabelPrintAt = DateTime.UtcNow;
            _seenChanged.Clear();
        }
        foreach (var r in _rows.Values) { r.Selected = false; r.Copies = 1; }
        SkipBox.Text = "0";
        MainWindow.Instance.ShowToast($"{labels.Count:N0} etiket yazıcıya gönderildi");
        OnShown();
    }

    private void PagePreview_Click(object sender, RoutedEventArgs e)
    {
        if (Tpl is not { } t) return;
        var labels = Labels();
        if (labels.Count == 0) labels = [(Grid.SelectedItem as PrintRow)?.P ?? LabelRenderer.SampleProduct];
        var doc = LabelRenderer.BuildDocument(t, labels, t.Kind == LabelKind.Sheet ? Skip() : 0);
        var w = new Window
        {
            Title = $"Sayfa önizleme · {t.Name}", Width = 900, Height = 820, Owner = Window.GetWindow(this),
            WindowStartupLocation = WindowStartupLocation.CenterOwner, Background = (Brush)FindResource("Bg"),
            Content = new DocumentViewer { Document = doc, Background = (Brush)FindResource("Bg") },
        };
        w.Show();
    }
}
