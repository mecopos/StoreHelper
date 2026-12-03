using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using StoreHelper.Data;
using StoreHelper.Services;

namespace StoreHelper.Views;

public partial class SettingsView : UserControl, IPage
{
    private bool _loading;

    public SettingsView()
    {
        InitializeComponent();
        AppState.DataChanged += () => { if (IsVisible) OnShown(); };
        DbPath.Text = Db.FilePath;
        var v = typeof(SettingsView).Assembly.GetName().Version;
        About.Text = $"MECOPOS Store Helper v{v?.ToString(3)}";
    }

    public void OnShown()
    {
        _loading = true;
        Url.Text = Account.ServerUrl;
        User.Text = Account.Username;
        if (Account.IsConfigured && Pass.Password.Length == 0) Pass.Password = Account.Password;
        var min = Db.Get("auto_sync_min") ?? "15";
        AutoSync.SelectedItem = AutoSync.Items.Cast<ComboBoxItem>().FirstOrDefault(i => (string)i.Tag == min) ?? AutoSync.Items[2];
        SyncOnStart.IsChecked = Db.Get("sync_on_start") != "0";
        _loading = false;
        UpdateStatus();
    }

    private void UpdateStatus()
    {
        bool on = Account.IsConfigured;
        StatusDot.Fill = on ? (Brush)FindResource("Success") : new SolidColorBrush(Color.FromRgb(0x6B, 0x72, 0x80));
        StatusText.Text = on ? $"{Account.UserDisplay} · {Account.TenantName}".Trim(' ', '·') : "Bağlı değil";
        StatusPill.Background = new SolidColorBrush(on ? Color.FromRgb(0x12, 0x2B, 0x1C) : Color.FromRgb(0x1F, 0x29, 0x37));
        LogoutBtn.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
        LoginText.Text = on ? "Kaydet ve yeniden bağlan" : "Bağlan ve senkronize et";
        var last = AppState.LastSyncAt;
        SyncStats.Text = $"Yerelde {AppState.Products.Count:N0} ürün, {AppState.Barcodes.Count:N0} barkod, {AppState.Categories.Count:N0} kategori. "
                         + (last is { } d ? $"Son senkron: {d.ToLocalTime():dd.MM.yyyy HH:mm}" : "Henüz senkron yapılmadı.");
    }

    private void Pass_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) Login_Click(sender, e);
    }

    private async void Login_Click(object sender, RoutedEventArgs e)
    {
        var url = Url.Text.Trim();
        if (!url.StartsWith("http", StringComparison.OrdinalIgnoreCase)) url = "https://" + url;
        if (User.Text.Trim().Length == 0 || Pass.Password.Length == 0) { ShowError("Kullanıcı adı ve şifre gerekli"); return; }

        LoginError.Visibility = Visibility.Collapsed;
        LoginBtn.IsEnabled = false;
        LoginText.Text = "Bağlanılıyor…";
        bool serverChanged = !string.Equals(url.TrimEnd('/'), Account.ServerUrl, StringComparison.OrdinalIgnoreCase)
                             || !string.Equals(User.Text.Trim(), Account.Username, StringComparison.OrdinalIgnoreCase);
        var prevTenant = Account.TenantName;
        try
        {
            await AppState.Api.LoginAsync(url, User.Text.Trim(), Pass.Password);
            // Farklı firmaya bağlanıldıysa eski firmanın ürünleri karışmasın
            if (serverChanged && prevTenant.Length > 0 && prevTenant != Account.TenantName)
            {
                Db.ClearProducts();
                Db.SetTime("last_sync_server_time", null);
                AppState.ReloadData();
            }
            Url.Text = Account.ServerUrl;
            MainWindow.Instance.UpdateStatus();
            UpdateStatus();
            MainWindow.Instance.ShowToast($"Bağlandı: {Account.TenantName}");
            await MainWindow.Instance.RunSync(full: AppState.Products.Count == 0, silent: false);
            UpdateStatus();
        }
        catch (Exception ex) { ShowError(ex.Message); }
        finally
        {
            LoginBtn.IsEnabled = true;
            UpdateStatus();
        }
    }

    private void ShowError(string msg)
    {
        LoginError.Text = msg;
        LoginError.Visibility = Visibility.Visible;
    }

    private async void Logout_Click(object sender, RoutedEventArgs e)
    {
        if (!await MainWindow.Instance.Confirm("Bağlantıyı kes", "Kayıtlı şifre silinecek. Yerel ürün verisi, şablonlar ve teraziler korunur.", "Bağlantıyı kes")) return;
        Account.Password = "";
        Account.Token = null;
        Pass.Clear();
        MainWindow.Instance.UpdateStatus();
        UpdateStatus();
    }

    private void AutoSync_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || AutoSync.SelectedItem is not ComboBoxItem i) return;
        Db.Set("auto_sync_min", (string)i.Tag);
        MainWindow.Instance.ApplyAutoSync();
    }

    private void SyncOnStart_Click(object sender, RoutedEventArgs e) => Db.Set("sync_on_start", SyncOnStart.IsChecked == true ? "1" : "0");

    private async void FullSync_Click(object sender, RoutedEventArgs e)
    {
        await MainWindow.Instance.RunSync(full: true, silent: false);
        UpdateStatus();
    }

    private async void ResetMarks_Click(object sender, RoutedEventArgs e)
    {
        if (!await MainWindow.Instance.Confirm("Tarihleri sıfırla",
                "Son etiket baskısı ve son terazi gönderimi tarihleri silinecek. Bir sonraki işlemde tüm ürünler \"değişmiş\" sayılır.", "Sıfırla")) return;
        AppState.LastLabelPrintAt = null;
        AppState.LastScaleSendAt = null;
        AppState.ReloadData();
        MainWindow.Instance.ShowToast("Tarihler sıfırlandı");
    }

    private void OpenDbFolder_Click(object sender, RoutedEventArgs e) =>
        Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{Db.FilePath}\"") { UseShellExecute = true });

    private async void ClearData_Click(object sender, RoutedEventArgs e)
    {
        if (!await MainWindow.Instance.Confirm("Ürün verisini temizle",
                "Yerel ürün, barkod ve kategori verisi silinecek; sonra sunucudan tamamı yeniden alınabilir. PLU düzenlemeleri de silinir. Şablonlar ve teraziler korunur.",
                "Temizle", danger: true)) return;
        Db.ClearProducts();
        Db.SetTime("last_sync_server_time", null);
        Db.SetTime("last_sync_at", null);
        AppState.ReloadData();
        MainWindow.Instance.UpdateStatus();
        UpdateStatus();
    }
}
