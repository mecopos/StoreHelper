using System.Windows;
using System.Windows.Controls;
using StoreHelper.Data;
using StoreHelper.Services;

namespace StoreHelper.Views;

public partial class ProductsView : UserControl, IPage
{
    private static readonly Category AllCats = new() { Code = "", Name = "Tüm kategoriler" };
    private bool _loading;

    public ProductsView()
    {
        InitializeComponent();
        AppState.DataChanged += () => { if (IsVisible) OnShown(); };
    }

    public void OnShown()
    {
        _loading = true;
        var sel = (CatBox.SelectedItem as Category)?.Code;
        var cats = new List<Category> { AllCats };
        cats.AddRange(AppState.Categories.OrderBy(c => c.Code).Select(c => new Category
        {
            Code = c.Code, Level = c.Level, Name = new string(' ', (c.Level - 1) * 3) + c.Name,
        }));
        CatBox.ItemsSource = cats;
        CatBox.SelectedItem = cats.FirstOrDefault(c => c.Code == sel) ?? AllCats;
        _loading = false;
        Apply();
    }

    private void Filter_Changed(object sender, RoutedEventArgs e)
    {
        SearchHint.Visibility = Search.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        if (!_loading) Apply();
    }

    private void Apply()
    {
        var q = Search.Text.Trim();
        var cat = (CatBox.SelectedItem as Category)?.Code ?? "";
        var since = AppState.LastLabelPrintAt;
        // Seçilen kategori ve alt kategorileri (kodlar hiyerarşik: üst kodla başlar)
        var catCodes = cat.Length == 0 ? null : AppState.Categories.Where(c => IsUnder(c, cat)).Select(c => c.Code).ToHashSet();
        var list = AppState.Products.Where(p =>
            AppState.Matches(p, q)
            && (catCodes == null || catCodes.Contains(p.CategoryCode))
            && (OnlyWeighed.IsChecked != true || p.IsWeighed)
            && (OnlyChanged.IsChecked != true || since == null || p.ChangedAt > since)).ToList();
        Grid.ItemsSource = list;
        Count.Text = $"{list.Count:N0} / {AppState.Products.Count:N0} ürün";
        Empty.Visibility = list.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        EmptyText.Text = AppState.Products.Count == 0 ? "Henüz ürün yok — sol alttan senkronize edin" : "Filtreye uyan ürün yok";
    }

    private static bool IsUnder(Category c, string root)
    {
        for (var cur = c; cur != null; cur = AppState.Categories.FirstOrDefault(x => x.Code == cur.ParentCode))
        {
            if (cur.Code == root) return true;
            if (string.IsNullOrEmpty(cur.ParentCode)) break;
        }
        return false;
    }

    private async void AutoPlu_Click(object sender, RoutedEventArgs e)
    {
        var empty = AppState.Products.Where(p => p.IsWeighed && p.EffectivePlu.Length == 0).OrderBy(p => p.Name).ToList();
        if (empty.Count == 0) { MainWindow.Instance.ShowToast("PLU'su boş tartılı ürün yok", MainWindow.ToastKind.Info); return; }
        int next = AppState.Products.Select(p => int.TryParse(p.EffectivePlu, out var n) && n < 100000 ? n : 0).DefaultIfEmpty(0).Max() + 1;
        if (!await MainWindow.Instance.Confirm("PLU ata",
                $"PLU'su ve kodu olmayan {empty.Count} tartılı ürüne ada göre sırayla PLU verilecek (ilk numara: {next}). Teraziye gönderilen dosyada bu numaralar kullanılır.",
                "Ata")) return;
        foreach (var p in empty) { p.Plu = (next++).ToString(); Db.SetPlu(p.Id, p.Plu); }
        Grid.Items.Refresh();
        MainWindow.Instance.ShowToast($"{empty.Count} ürüne PLU atandı");
    }

    private void Grid_CellEditEnding(object? sender, DataGridCellEditEndingEventArgs e)
    {
        if (e.EditAction != DataGridEditAction.Commit || e.Row.Item is not Product p || e.EditingElement is not TextBox tb) return;
        if (e.Column.SortMemberPath == nameof(Product.Origin))
        {
            var o = Product.NormalizeOrigin(tb.Text);
            if (o.Length > 0 && !o.All(char.IsAsciiLetterUpper))
            {
                e.Cancel = true;
                MainWindow.Instance.ShowToast("Menşei ülke kodu olmalı (ör. TR)", MainWindow.ToastKind.Warn);
                return;
            }
            Db.SetOrigin(p.Id, o);
            p.Origin = o;
            tb.Text = o;
            return;
        }
        var plu = tb.Text.Trim();
        if (plu.Length > 0 && !plu.All(char.IsAsciiDigit))
        {
            e.Cancel = true;
            MainWindow.Instance.ShowToast("PLU yalnızca rakamlardan oluşmalı", MainWindow.ToastKind.Warn);
            return;
        }
        var dup = plu.Length > 0 ? AppState.Products.FirstOrDefault(x => x != p && x.EffectivePlu == plu && x.IsWeighed) : null;
        Db.SetPlu(p.Id, plu);
        p.Plu = plu;
        if (dup != null) MainWindow.Instance.ShowToast($"Uyarı: {plu} PLU'su \"{dup.Name}\" ürününde de kullanılıyor", MainWindow.ToastKind.Warn);
    }
}
