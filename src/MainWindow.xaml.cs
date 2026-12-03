using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using StoreHelper.Data;
using StoreHelper.Services;
using StoreHelper.Views;

namespace StoreHelper;

public partial class MainWindow : Window
{
    private readonly Dictionary<string, UserControl> _views = new();
    private readonly DispatcherTimer _toastTimer = new() { Interval = TimeSpan.FromSeconds(3.5) };
    private readonly DispatcherTimer _autoSync = new();
    private TaskCompletionSource<bool>? _modal;
    private bool _syncing;

    public static MainWindow Instance => (MainWindow)Application.Current.MainWindow;

    public MainWindow()
    {
        InitializeComponent();
        _toastTimer.Tick += (_, _) => { _toastTimer.Stop(); Fade(Toast, 0); };
        _autoSync.Tick += async (_, _) => await RunSync(full: false, silent: true);
        ApplyAutoSync();
        UpdateStatus();
        Loaded += async (_, _) =>
        {
            if (!Account.IsConfigured) { NavSettings.IsChecked = true; return; }
            NavHome.IsChecked = true;
            if (AppState.Products.Count == 0 || Db.Get("sync_on_start") != "0") await RunSync(full: false, silent: true);
        };
    }

    // ---------------- Gezinme ----------------

    private void Nav_Checked(object sender, RoutedEventArgs e) => Navigate((string)((RadioButton)sender).CommandParameter);

    public void Navigate(string key)
    {
        if (!_views.TryGetValue(key, out var v))
        {
            v = key switch
            {
                "products" => new ProductsView(),
                "print" => new PrintView(),
                "designer" => new DesignerView(),
                "scales" => new ScalesView(),
                "settings" => new SettingsView(),
                _ => new HomeView(),
            };
            _views[key] = v;
        }
        Host.Content = v;
        if (v is IPage p) p.OnShown();
        var nav = key switch { "products" => NavProducts, "print" => NavPrint, "designer" => NavDesigner, "scales" => NavScales, "settings" => NavSettings, _ => NavHome };
        if (nav.IsChecked != true) nav.IsChecked = true;
        v.Opacity = 0;
        v.BeginAnimation(OpacityProperty, new DoubleAnimation(1, TimeSpan.FromMilliseconds(160)));
    }

    // ---------------- Senkron ----------------

    private async void Sync_Click(object sender, RoutedEventArgs e) => await RunSync(full: false, silent: false);

    public async Task RunSync(bool full, bool silent)
    {
        if (_syncing) return;
        if (!Account.IsConfigured)
        {
            if (!silent) { ShowToast("Önce MECOPOS hesabınızla giriş yapın.", ToastKind.Warn); Navigate("settings"); }
            return;
        }
        _syncing = true;
        SyncBtn.IsEnabled = false;
        var spin = new DoubleAnimation(0, 360, TimeSpan.FromSeconds(1)) { RepeatBehavior = RepeatBehavior.Forever };
        SyncSpin.BeginAnimation(RotateTransform.AngleProperty, spin);
        try
        {
            var prog = new Progress<string>(s => SyncBtnText.Text = s.Length > 22 ? "Alınıyor…" : s);
            var r = await Task.Run(() => AppState.Sync.SyncAsync(full, prog));
            AppState.ReloadData();
            ConnDot.Fill = (Brush)FindResource("Success");
            if (!silent || r.Added + r.Changed > 0)
                ShowToast(r.Added + r.Changed == 0 ? "Senkron tamam · değişiklik yok"
                    : $"Senkron tamam · {r.Added:N0} yeni, {r.Changed:N0} değişen ürün", ToastKind.Success);
        }
        catch (Exception ex)
        {
            ConnDot.Fill = (Brush)FindResource("Danger");
            if (!silent) ShowAlert("Senkron başarısız", ex.Message, danger: true);
            else ShowToast("Senkron başarısız: " + ex.Message, ToastKind.Error);
        }
        finally
        {
            SyncSpin.BeginAnimation(RotateTransform.AngleProperty, null);
            SyncBtnText.Text = "Senkronize et";
            SyncBtn.IsEnabled = true;
            _syncing = false;
            UpdateStatus();
        }
    }

    public void ApplyAutoSync()
    {
        int min = int.TryParse(Db.Get("auto_sync_min"), out var m) ? m : 15;
        _autoSync.Stop();
        if (min > 0) { _autoSync.Interval = TimeSpan.FromMinutes(min); _autoSync.Start(); }
    }

    public void UpdateStatus()
    {
        ConnText.Text = Account.IsConfigured ? (Account.TenantName is { Length: > 0 } t ? t : Account.Username) : "Bağlı değil";
        if (!Account.IsConfigured) ConnDot.Fill = new SolidColorBrush(Color.FromRgb(0x6B, 0x72, 0x80));
        else if (ConnDot.Fill is SolidColorBrush { Color.R: 0x6B }) ConnDot.Fill = (Brush)FindResource("Success");
        SyncInfo.Text = AppState.LastSyncAt is { } d ? $"Son senkron {Ago(d)} · {AppState.Products.Count:N0} ürün" : "Henüz senkron yapılmadı";
    }

    public static string Ago(DateTime utc)
    {
        var s = DateTime.UtcNow - utc;
        if (s.TotalMinutes < 1) return "az önce";
        if (s.TotalHours < 1) return $"{(int)s.TotalMinutes} dk önce";
        if (s.TotalDays < 1) return $"{(int)s.TotalHours} sa önce";
        return utc.ToLocalTime().ToString("dd.MM.yyyy HH:mm");
    }

    // ---------------- Bildirim / onay ----------------

    public enum ToastKind { Success, Warn, Error, Info }

    public void ShowToast(string text, ToastKind kind = ToastKind.Success)
    {
        (string icon, string bg, string fg) = kind switch
        {
            ToastKind.Error => ("", "#7F1D1D", "#FCA5A5"),
            ToastKind.Warn => ("", "#78350F", "#FCD34D"),
            ToastKind.Info => ("", "#1E3A8A", "#93C5FD"),
            _ => ("", "#14532D", "#86EFAC"),
        };
        ToastIcon.Text = icon;
        ToastIconBg.Background = (Brush)new BrushConverter().ConvertFromString(bg)!;
        ToastIcon.Foreground = (Brush)new BrushConverter().ConvertFromString(fg)!;
        ToastText.Text = text;
        Toast.Visibility = Visibility.Visible;
        Fade(Toast, 1);
        _toastTimer.Stop();
        _toastTimer.Interval = TimeSpan.FromSeconds(kind == ToastKind.Error ? 6 : 3.5);
        _toastTimer.Start();
    }

    private static void Fade(UIElement el, double to)
    {
        var a = new DoubleAnimation(to, TimeSpan.FromMilliseconds(180));
        if (to == 0) a.Completed += (_, _) => el.Visibility = Visibility.Collapsed;
        el.BeginAnimation(OpacityProperty, a);
    }

    public void ShowAlert(string title, string text, bool danger = false) =>
        _ = OpenModal(title, text, "Tamam", null, danger);

    public Task<bool> Confirm(string title, string text, string ok = "Evet", bool danger = false) =>
        OpenModal(title, text, ok, "Vazgeç", danger);

    private Task<bool> OpenModal(string title, string text, string ok, string? cancel, bool danger)
    {
        _modal?.TrySetResult(false);
        _modal = new TaskCompletionSource<bool>();
        ModalTitle.Text = title;
        ModalText.Text = text;
        ModalOk.Content = ok;
        ModalOk.Background = (Brush)FindResource(danger && cancel != null ? "Danger" : "Accent");
        ModalCancel.Visibility = cancel == null ? Visibility.Collapsed : Visibility.Visible;
        ModalIconBg.Background = (Brush)new BrushConverter().ConvertFromString(danger ? "#7F1D1D" : "#1E3A8A")!;
        ModalIcon.Foreground = (Brush)new BrushConverter().ConvertFromString(danger ? "#FCA5A5" : "#93C5FD")!;
        ModalIcon.Text = danger ? "" : "";
        Modal.Visibility = Visibility.Visible;
        Modal.Opacity = 0;
        Modal.BeginAnimation(OpacityProperty, new DoubleAnimation(1, TimeSpan.FromMilliseconds(140)));
        ModalOk.Focus();
        return _modal.Task;
    }

    private void CloseModal(bool result)
    {
        Modal.Visibility = Visibility.Collapsed;
        _modal?.TrySetResult(result);
    }

    private void ModalOk_Click(object sender, RoutedEventArgs e) => CloseModal(true);
    private void ModalCancel_Click(object sender, RoutedEventArgs e) => CloseModal(false);

    protected override void OnKeyDown(System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == System.Windows.Input.Key.Escape && Modal.Visibility == Visibility.Visible) { CloseModal(false); e.Handled = true; }
        base.OnKeyDown(e);
    }

    // ---------------- Pencere ----------------

    [System.Runtime.InteropServices.DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

    // Windows 10/11 başlık çubuğunu koyu temaya al
    private void Window_SourceInitialized(object? sender, EventArgs e)
    {
        var hwnd = new System.Windows.Interop.WindowInteropHelper(this).Handle;
        int on = 1;
        DwmSetWindowAttribute(hwnd, 20, ref on, sizeof(int));          // DWMWA_USE_IMMERSIVE_DARK_MODE
        int caption = 0x0016100C;                               // COLORREF (BGR) = #0C1016
        DwmSetWindowAttribute(hwnd, 35, ref caption, sizeof(int));     // DWMWA_CAPTION_COLOR (Win11)
    }
}

/// <summary>Ekran gösterildiğinde veriyi tazelemek için.</summary>
public interface IPage
{
    void OnShown();
}
