using System.Diagnostics;
using System.IO;
using System.Net;
using System.Windows;
using System.Windows.Controls;
using StoreHelper.Data;
using StoreHelper.Scales;
using StoreHelper.Services;

namespace StoreHelper.Views;

public partial class ScalesView : UserControl, IPage
{
    private List<ScaleDef> _scales = [];
    private ScaleDef? _edit;
    private bool _busy;

    public ScalesView()
    {
        InitializeComponent();
        AppState.DataChanged += () => { if (IsVisible) UpdateCount(); };
        LoadGlobal();
    }

    public void OnShown()
    {
        LoadScales(_edit?.Id);
        UpdateCount();
    }

    // ---------------- Teraziler ----------------

    private void LoadScales(long? selectId)
    {
        _scales = Db.LoadScales();
        ScaleList.ItemsSource = _scales;
        NoScales.Visibility = _scales.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        var sel = _scales.FirstOrDefault(s => s.Id == selectId) ?? _scales.FirstOrDefault();
        ScaleList.SelectedItem = sel;
        Edit(sel ?? (_edit is { Id: 0 } ? _edit : null));
    }

    private void ScaleList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (ScaleList.SelectedItem is ScaleDef s) Edit(s);
    }

    private void Edit(ScaleDef? s)
    {
        _edit = s;
        EditCard.Visibility = s == null ? Visibility.Collapsed : Visibility.Visible;
        TestResult.Visibility = Visibility.Collapsed;
        if (s == null) return;
        EditTitle.Text = s.Id == 0 ? "Yeni terazi" : s.Name;
        SName.Text = s.Name;
        SIp.Text = s.Ip;
        SPort.Text = s.Port > 0 ? s.Port.ToString() : "";
        SBrand.SelectedIndex = (int)s.Brand;
        SDept.Text = s.Department;
        SCmd.Text = s.Command;
        SEnabled.IsChecked = s.Enabled;
    }

    private void Add_Click(object sender, RoutedEventArgs e)
    {
        ScaleList.SelectedItem = null;
        Edit(new ScaleDef { Name = $"Terazi {_scales.Count + 1}" });
        SIp.Focus();
    }

    private ScaleDef? ReadForm()
    {
        if (_edit == null) return null;
        var ip = SIp.Text.Trim();
        if (string.IsNullOrWhiteSpace(SName.Text)) { MainWindow.Instance.ShowToast("Terazi adı gerekli", MainWindow.ToastKind.Warn); return null; }
        if (!IPAddress.TryParse(ip, out _) && Uri.CheckHostName(ip) == UriHostNameType.Unknown)
        {
            MainWindow.Instance.ShowToast("Geçerli bir IP adresi girin (ör. 192.168.1.50)", MainWindow.ToastKind.Warn);
            return null;
        }
        return new ScaleDef
        {
            Id = _edit.Id, Name = SName.Text.Trim(), Ip = ip, Port = int.TryParse(SPort.Text, out var p) ? p : 0,
            Brand = (ScaleBrand)Math.Max(0, SBrand.SelectedIndex), Department = SDept.Text.Trim() is { Length: > 0 } d ? d : "1",
            Command = SCmd.Text.Trim(), Enabled = SEnabled.IsChecked == true, LastSentAt = _edit.LastSentAt,
        };
    }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        if (ReadForm() is not { } s) return;
        Db.SaveScale(s);
        _edit = s;
        LoadScales(s.Id);
        MainWindow.Instance.ShowToast("Terazi kaydedildi");
    }

    private async void Delete_Click(object sender, RoutedEventArgs e)
    {
        if (_edit == null) return;
        if (_edit.Id == 0) { Edit(null); LoadScales(null); return; }
        if (!await MainWindow.Instance.Confirm("Teraziyi sil", $"\"{_edit.Name}\" ({_edit.Ip}) silinsin mi?", "Sil", danger: true)) return;
        Db.DeleteScale(_edit.Id);
        _edit = null;
        LoadScales(null);
    }

    private async void Test_Click(object sender, RoutedEventArgs e)
    {
        if (ReadForm() is not { } s) return;
        TestResult.Visibility = Visibility.Visible;
        TestResult.Foreground = (System.Windows.Media.Brush)FindResource("Muted");
        TestResult.Text = $"{s.Ip} deneniyor…";
        var (ok, msg) = await ScaleExporter.TestAsync(s);
        TestResult.Foreground = (System.Windows.Media.Brush)FindResource(ok ? "Success" : "Danger");
        TestResult.Text = (ok ? "✓ Erişilebilir · " : "✕ Erişilemiyor · ") + msg;
    }

    // ---------------- Gönderim ----------------

    private void Mode_Checked(object sender, RoutedEventArgs e) { if (IsLoaded) UpdateCount(); }

    private void OnlyWeighed_Click(object sender, RoutedEventArgs e)
    {
        ScaleSettings.OnlyWeighed = OnlyWeighed.IsChecked == true;
        UpdateCount();
    }

    private List<Product> Items()
    {
        var src = ModeAll.IsChecked == true ? AppState.Products.Where(p => p.IsActive) : AppState.ChangedSince(AppState.LastScaleSendAt);
        if (ScaleSettings.OnlyWeighed) src = src.Where(p => p.IsWeighed);
        return src.OrderBy(p => p.EffectivePlu.PadLeft(10, '0')).ToList();
    }

    private void UpdateCount()
    {
        OnlyWeighed.IsChecked = ScaleSettings.OnlyWeighed;
        var n = Items().Count;
        SendCount.Text = n.ToString("N0");
        SendCountLbl.Text = ScaleSettings.OnlyWeighed ? "tartılı ürün gönderilecek" : "ürün gönderilecek";
        SendSince.Text = ModeAll.IsChecked == true ? "Tüm aktif ürünler"
            : AppState.LastScaleSendAt is { } d ? $"Son gönderim {d.ToLocalTime():dd.MM.yyyy HH:mm} sonrası değişenler" : "Henüz gönderim yapılmadı — tüm ürünler";
        SendBtn.IsEnabled = FileOnlyBtn.IsEnabled = !_busy;
    }

    private void FileOnly_Click(object sender, RoutedEventArgs e) => _ = Send(runCommands: false);
    private void Send_Click(object sender, RoutedEventArgs e) => _ = Send(runCommands: true);

    private async Task Send(bool runCommands)
    {
        var targets = _scales.Where(s => s.Enabled).ToList();
        if (targets.Count == 0)
        {
            MainWindow.Instance.ShowAlert("Terazi yok", "Gönderime dahil edilmiş terazi bulunmuyor. Önce \"Terazi ekle\" ile terazilerinizin IP adreslerini tanımlayın.");
            return;
        }
        var items = Items();
        if (items.Count == 0)
        {
            MainWindow.Instance.ShowToast("Gönderilecek ürün yok", MainWindow.ToastKind.Info);
            return;
        }
        var noPlu = items.Count(p => string.IsNullOrWhiteSpace(p.EffectivePlu));
        if (noPlu > 0 && !await MainWindow.Instance.Confirm("PLU eksik",
                $"{noPlu} ürünün PLU numarası (ve ürün kodu) yok; bu ürünler terazide eşleşmeyebilir. Ürünler ekranından PLU girebilirsiniz.\n\nYine de devam edilsin mi?", "Devam et"))
            return;

        _busy = true;
        SendBtn.IsEnabled = FileOnlyBtn.IsEnabled = false;
        SendBtnText.Text = "Gönderiliyor…";
        int ok = 0, fail = 0;
        var now = DateTime.UtcNow;
        try
        {
            foreach (var s in targets)
            {
                try
                {
                    var file = await Task.Run(() => ScaleExporter.Export(s, items));
                    Log($"{s.Name} ({s.Ip}): {items.Count} ürün → {Path.GetFileName(file)}");
                    var cmd = s.Command.Length > 0 ? s.Command : ScaleSettings.GlobalCommand;
                    if (runCommands && cmd.Length > 0)
                    {
                        var full = ScaleExporter.ExpandCommand(cmd, s, file);
                        Log($"  ▶ {full}");
                        var code = await ScaleExporter.RunCommandAsync(full, ScaleSettings.WaitCommand);
                        if (code is { } c && c != 0) throw new InvalidOperationException($"komut {c} koduyla bitti");
                        Log(code == null ? "  komut başlatıldı" : "  komut tamamlandı");
                    }
                    else if (runCommands) Log("  komut tanımlı değil — yalnızca dosya oluşturuldu");
                    s.LastSentAt = now;
                    Db.SaveScale(s);
                    ok++;
                }
                catch (Exception ex)
                {
                    fail++;
                    Log($"  ✕ {s.Name}: {ex.Message}");
                    Db.AddHistory("error", $"{s.Name} terazisine gönderilemedi: {ex.Message}");
                }
            }
        }
        finally
        {
            _busy = false;
            SendBtnText.Text = "Terazilere gönder";
        }

        // Bir sonraki "değişenler" listesi ancak tüm teraziler başarılıysa sıfırlanır
        if (fail == 0 && ModeChanged.IsChecked == true) AppState.LastScaleSendAt = now;
        Db.AddHistory("scale", $"{items.Count:N0} ürün {ok} teraziye {(runCommands ? "gönderildi" : "dosya olarak hazırlandı")}" + (fail > 0 ? $" · {fail} hata" : ""));
        LoadScales(_edit?.Id);
        UpdateCount();
        if (fail == 0) MainWindow.Instance.ShowToast($"{items.Count:N0} ürün {ok} teraziye {(runCommands ? "gönderildi" : "hazırlandı")}");
        else MainWindow.Instance.ShowAlert("Bazı teraziler başarısız", $"{ok} terazi başarılı, {fail} terazi başarısız. Ayrıntılar günlükte.\n\nDeğişen ürün listesi sıfırlanmadı; sorunu giderip tekrar gönderebilirsiniz.", danger: true);
    }

    private void Log(string msg)
    {
        LogBox.AppendText($"{DateTime.Now:HH:mm:ss}  {msg}\n");
        LogBox.ScrollToEnd();
    }

    private void OpenFolder_Click(object sender, RoutedEventArgs e)
    {
        Directory.CreateDirectory(ScaleSettings.ExportFolder);
        Process.Start(new ProcessStartInfo("explorer.exe", ScaleSettings.ExportFolder) { UseShellExecute = true });
    }

    // ---------------- Genel ayarlar ----------------

    private void LoadGlobal()
    {
        GFolder.Text = ScaleSettings.ExportFolder;
        GPrice.SelectedIndex = (int)ScaleSettings.PriceFormat;
        GDelim.SelectedIndex = ScaleSettings.Delimiter switch { "," => 1, "\t" => 2, _ => 0 };
        GEnc.SelectedIndex = ScaleSettings.Ansi ? 0 : 1;
        GCmd.Text = ScaleSettings.GlobalCommand;
        GWait.IsChecked = ScaleSettings.WaitCommand;
        OnlyWeighed.IsChecked = ScaleSettings.OnlyWeighed;
    }

    private void SaveGlobal_Click(object sender, RoutedEventArgs e)
    {
        var folder = GFolder.Text.Trim();
        try { Directory.CreateDirectory(folder); }
        catch (Exception ex) { MainWindow.Instance.ShowAlert("Klasör oluşturulamadı", ex.Message, danger: true); return; }
        ScaleSettings.ExportFolder = folder;
        ScaleSettings.PriceFormat = (PriceFormat)Math.Max(0, GPrice.SelectedIndex);
        ScaleSettings.Delimiter = GDelim.SelectedIndex switch { 1 => ",", 2 => "\t", _ => ";" };
        ScaleSettings.Ansi = GEnc.SelectedIndex != 1;
        ScaleSettings.GlobalCommand = GCmd.Text;
        ScaleSettings.WaitCommand = GWait.IsChecked == true;
        MainWindow.Instance.ShowToast("Aktarım ayarları kaydedildi");
    }

    private void SampleVbs_Click(object sender, RoutedEventArgs e)
    {
        var path = ScaleExporter.WriteSampleScript();
        if (GCmd.Text.Trim().Length == 0) GCmd.Text = $"wscript \"{path}\" \"{{file}}\" \"{{ip}}\" \"{{name}}\"";
        Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{path}\"") { UseShellExecute = true });
        MainWindow.Instance.ShowToast("Örnek script oluşturuldu. Terazi programınıza göre düzenleyip Kaydet'e basın.", MainWindow.ToastKind.Info);
    }
}
