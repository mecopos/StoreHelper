using System.Windows;
using System.Windows.Controls;
using StoreHelper.Data;
using StoreHelper.Services;

namespace StoreHelper.Views;

public partial class HomeView : UserControl, IPage
{
    private sealed record HistoryRow(string Icon, string Bg, string Fg, string Message, string When);

    public HomeView()
    {
        InitializeComponent();
        AppState.DataChanged += () => { if (IsVisible) OnShown(); };
    }

    public void OnShown()
    {
        var h = DateTime.Now.Hour;
        Hello.Text = (h < 12 ? "Günaydın" : h < 18 ? "İyi günler" : "İyi akşamlar") + (Account.TenantName is { Length: > 0 } t ? ", " + t : "");

        var lastLabel = AppState.LastLabelPrintAt;
        LabelCount.Text = AppState.ChangedSince(lastLabel).Count.ToString("N0");
        LabelSince.Text = lastLabel is { } l ? $"Son etiket baskısından ({l.ToLocalTime():dd.MM.yyyy HH:mm}) bu yana" : "Henüz etiket basılmadı — tüm ürünler";

        var lastScale = AppState.LastScaleSendAt;
        var scaleItems = AppState.ChangedSince(lastScale);
        if (Scales.ScaleSettings.OnlyWeighed) scaleItems = scaleItems.Where(p => p.IsWeighed).ToList();
        ScaleCount.Text = scaleItems.Count.ToString("N0");
        ScaleCountLbl.Text = Scales.ScaleSettings.OnlyWeighed ? "tartılı ürün değişti" : "ürün değişti";
        ScaleSince.Text = lastScale is { } s ? $"Son terazi gönderiminden ({s.ToLocalTime():dd.MM.yyyy HH:mm}) bu yana" : "Henüz teraziye gönderilmedi";

        StatProducts.Text = AppState.Products.Count.ToString("N0");
        StatWeighed.Text = AppState.Products.Count(p => p.IsWeighed).ToString("N0");
        StatCats.Text = AppState.Categories.Count.ToString("N0");
        StatScales.Text = Db.LoadScales().Count.ToString("N0");

        var rows = Db.LoadHistory(60).Select(x =>
        {
            var (icon, bg, fg) = x.kind switch
            {
                "print" => ("", "#1E3A8A", "#93C5FD"),
                "scale" => ("", "#14532D", "#86EFAC"),
                "error" => ("", "#7F1D1D", "#FCA5A5"),
                _ => ("", "#334155", "#CBD5E1"),
            };
            return new HistoryRow(icon, bg, fg, x.message, MainWindow.Ago(x.at));
        }).ToList();
        History.ItemsSource = rows;
        EmptyHistory.Visibility = rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void GoPrint_Click(object sender, RoutedEventArgs e) => MainWindow.Instance.Navigate("print");
    private void GoScales_Click(object sender, RoutedEventArgs e) => MainWindow.Instance.Navigate("scales");
}
