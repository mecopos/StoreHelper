using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using StoreHelper.Data;
using StoreHelper.Labels;
using StoreHelper.Services;

namespace StoreHelper.Views;

public sealed record FieldOption(LabelField Field, string Name)
{
    public override string ToString() => Name;
}

public partial class DesignerView : UserControl, IPage
{
    private const double Snap = 0.5;   // mm
    private const double HandleMm = 1.6;

    private LabelTemplate? _t;          // düzenlenen kopya
    private LabelElement? _sel;
    private Product _sample = LabelRenderer.SampleProduct;
    private bool _dirty, _syncing, _switching;

    // Sürükleme
    private enum DragMode { None, Move, Resize }
    private DragMode _drag;
    private Point _dragStart;
    private (double x, double y, double w, double h) _orig;

    private readonly List<(TextBox box, Func<double> get, Action<double> set)> _nums = [];

    public DesignerView()
    {
        InitializeComponent();
        AddField.ItemsSource = Enum.GetValues<LabelField>()
            .Select(f => new FieldOption(f, f == LabelField.Text ? "Sabit metin" : new LabelElement { Field = f }.DisplayName)).ToList();
        AddField.SelectedIndex = 0;

        // Şablon alanları
        Num(TW, () => _t!.WidthMm, v => _t!.WidthMm = Math.Clamp(v, 10, 300));
        Num(TH, () => _t!.HeightMm, v => _t!.HeightMm = Math.Clamp(v, 5, 300));
        Num(TCols, () => _t!.Columns, v => _t!.Columns = Math.Clamp((int)v, 1, 20));
        Num(TRows, () => _t!.Rows, v => _t!.Rows = Math.Clamp((int)v, 1, 40));
        Num(TML, () => _t!.MarginLeftMm, v => _t!.MarginLeftMm = Math.Max(0, v));
        Num(TMT, () => _t!.MarginTopMm, v => _t!.MarginTopMm = Math.Max(0, v));
        Num(TGX, () => _t!.GapXMm, v => _t!.GapXMm = Math.Max(0, v));
        Num(TGY, () => _t!.GapYMm, v => _t!.GapYMm = Math.Max(0, v));
        TName.TextChanged += (_, _) => Change(() => _t!.Name = TName.Text, rerender: false);
        TBorder.Click += (_, _) => Change(() => _t!.Border = TBorder.IsChecked == true);

        // Öğe alanları
        Num(EX, () => _sel!.X, v => _sel!.X = v);
        Num(EY, () => _sel!.Y, v => _sel!.Y = v);
        Num(EW, () => _sel!.W, v => _sel!.W = Math.Max(0.2, v));
        Num(EH, () => _sel!.H, v => _sel!.H = Math.Max(0.2, v));
        Num(EFont, () => _sel!.FontSize, v => _sel!.FontSize = Math.Clamp(v, 3, 200));
        Num(ELines, () => _sel!.MaxLines, v => _sel!.MaxLines = Math.Clamp((int)v, 1, 6));
        Num(EStroke, () => _sel!.Stroke, v => _sel!.Stroke = Math.Clamp(v, 0, 10));
        EText.TextChanged += (_, _) => Change(() => _sel!.Text = EText.Text);
        EColor.TextChanged += (_, _) => { if (LabelRenderer.ParseBrush(EColor.Text) != null) Change(() => _sel!.Color = EColor.Text.Trim()); };
        EBg.TextChanged += (_, _) => { if (EBg.Text.Trim().Length == 0 || LabelRenderer.ParseBrush(EBg.Text) != null) Change(() => _sel!.Background = EBg.Text.Trim()); };
        EBold.Click += (_, _) => Change(() => _sel!.Bold = EBold.IsChecked == true);
        ESmallDec.Click += (_, _) => Change(() => _sel!.SmallDecimals = ESmallDec.IsChecked == true);
        ECurrency.Click += (_, _) => Change(() => _sel!.Currency = ECurrency.IsChecked == true);
        EDigits.Click += (_, _) => Change(() => _sel!.ShowDigits = EDigits.IsChecked == true);

        AppState.TemplatesChanged += () => { if (!_dirty) LoadList(_t?.Id); };
        Zoom_ValueChanged(this, null!);
        LoadList(null);
    }

    public void OnShown() => Dispatcher.BeginInvoke(FitZoom, System.Windows.Threading.DispatcherPriority.Loaded);

    // ---------------- Alan bağlama yardımcıları ----------------

    private void Num(TextBox tb, Func<double> get, Action<double> set)
    {
        _nums.Add((tb, get, set));
        tb.TextChanged += (_, _) =>
        {
            var s = tb.Text.Trim().Replace(',', '.');
            if (double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var v)) Change(() => set(v));
        };
    }

    private void Change(Action apply, bool rerender = true)
    {
        if (_syncing || _t == null) return;
        apply();
        MarkDirty();
        if (rerender) Render();
    }

    private bool IsElementBox(TextBox b) => b == EX || b == EY || b == EW || b == EH || b == EFont || b == ELines || b == EStroke;

    private static string F(double v) => v.ToString("0.##", CultureInfo.InvariantCulture);

    /// <summary>Panel alanlarını modelden doldurur (olay döngüsü olmadan).</summary>
    private void SyncFields()
    {
        if (_t == null) return;
        _syncing = true;
        foreach (var (box, get, _) in _nums)
        {
            if (box.IsKeyboardFocusWithin) continue; // kullanıcı yazarken üzerine yazma
            if (IsElementBox(box) && _sel == null) continue;
            box.Text = F(get());
        }
        if (!TName.IsKeyboardFocusWithin) TName.Text = _t.Name;
        TBorder.IsChecked = _t.Border;
        KindRoll.IsChecked = _t.Kind == LabelKind.Roll;
        KindSheet.IsChecked = _t.Kind == LabelKind.Sheet;
        SheetPanel.Visibility = _t.Kind == LabelKind.Sheet ? Visibility.Visible : Visibility.Collapsed;
        UpdateSheetFit();

        NoSel.Visibility = _sel == null ? Visibility.Visible : Visibility.Collapsed;
        ElPanel.Visibility = DelElBtn.Visibility = _sel == null ? Visibility.Collapsed : Visibility.Visible;
        if (_sel != null)
        {
            ElName.Text = _sel.DisplayName;
            bool isText = _sel.Field is not (LabelField.Barcode or LabelField.Box or LabelField.OriginBadge);
            TextProps.Visibility = isText ? Visibility.Visible : Visibility.Collapsed;
            PriceProps.Visibility = _sel.Field is LabelField.Price or LabelField.OldPrice ? Visibility.Visible : Visibility.Collapsed;
            EDigits.Visibility = _sel.Field == LabelField.Barcode ? Visibility.Visible : Visibility.Collapsed;
            BoxProps.Visibility = _sel.Field == LabelField.Box ? Visibility.Visible : Visibility.Collapsed;
            ETextLbl.Text = _sel.Field == LabelField.Text ? "METİN" : "ÖNEK (ör. \"Kod: \")";
            if (!EText.IsKeyboardFocusWithin) EText.Text = _sel.Text;
            if (!EColor.IsKeyboardFocusWithin) EColor.Text = _sel.Color;
            if (!EBg.IsKeyboardFocusWithin) EBg.Text = _sel.Background;
            EBold.IsChecked = _sel.Bold;
            ESmallDec.IsChecked = _sel.SmallDecimals;
            ECurrency.IsChecked = _sel.Currency;
            EDigits.IsChecked = _sel.ShowDigits;
            AlL.IsChecked = _sel.Align == TextAlign.Left;
            AlC.IsChecked = _sel.Align == TextAlign.Center;
            AlR.IsChecked = _sel.Align == TextAlign.Right;
        }
        _syncing = false;
    }

    private void UpdateSheetFit()
    {
        if (_t is not { Kind: LabelKind.Sheet } t) return;
        double usedW = t.MarginLeftMm + t.Columns * t.WidthMm + (t.Columns - 1) * t.GapXMm;
        double usedH = t.MarginTopMm + t.Rows * t.HeightMm + (t.Rows - 1) * t.GapYMm;
        bool ok = usedW <= t.PageWidthMm + 0.01 && usedH <= t.PageHeightMm + 0.01;
        SheetFit.Text = $"Kullanılan alan {usedW:0.#} × {usedH:0.#} mm (A4: 210 × 297)" + (ok ? "" : " — sayfaya sığmıyor!");
        SheetFit.Foreground = ok ? (Brush)FindResource("Muted") : (Brush)FindResource("Danger");
    }

    private void MarkDirty()
    {
        _dirty = true;
        SaveText.Text = "Kaydet •";
    }

    // ---------------- Şablon listesi ----------------

    private void LoadList(string? selectId)
    {
        _switching = true;
        TemplateList.ItemsSource = null;
        TemplateList.ItemsSource = AppState.Templates;
        _switching = false;
        TemplateList.SelectedItem = AppState.Templates.FirstOrDefault(t => t.Id == selectId) ?? AppState.Templates.FirstOrDefault();
        if (AppState.Templates.Count == 0) { _t = null; StageHost.Child = null; }
    }

    private async void TemplateList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_switching || TemplateList.SelectedItem is not LabelTemplate t || t.Id == _t?.Id) return;
        if (_dirty && _t != null)
        {
            var prev = _t.Id;
            if (!await MainWindow.Instance.Confirm("Kaydedilmemiş değişiklik", $"\"{_t.Name}\" şablonundaki değişiklikler kaybolacak. Devam edilsin mi?", "Kaydetmeden geç", danger: true))
            {
                _switching = true;
                TemplateList.SelectedItem = AppState.Templates.FirstOrDefault(x => x.Id == prev);
                _switching = false;
                return;
            }
        }
        Open(t);
    }

    private void Open(LabelTemplate t)
    {
        _t = t.Clone();
        _sel = null;
        _dirty = false;
        SaveText.Text = "Kaydet";
        FitZoom();
        Render();
        SyncFields();
    }

    /// <summary>Etiketi tuval alanına sığacak şekilde yakınlaştırır.</summary>
    private void FitZoom()
    {
        if (_t == null) return;
        double aw = CanvasScroll.ActualWidth > 0 ? CanvasScroll.ActualWidth : 560, ah = CanvasScroll.ActualHeight > 0 ? CanvasScroll.ActualHeight : 520;
        double fit = Math.Min((aw - 90) / (_t.WidthMm * LabelRenderer.Dpmm), (ah - 90) / (_t.HeightMm * LabelRenderer.Dpmm));
        Zoom.Value = Math.Clamp(Math.Floor(fit * 4) / 4, Zoom.Minimum, Zoom.Maximum);
    }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        if (_t == null) return;
        if (string.IsNullOrWhiteSpace(_t.Name)) { MainWindow.Instance.ShowToast("Şablon adı boş olamaz", MainWindow.ToastKind.Warn); return; }
        _dirty = false;
        SaveText.Text = "Kaydet";
        AppState.SaveTemplate(_t.Clone());
        MainWindow.Instance.ShowToast("Şablon kaydedildi");
    }

    private void New_Click(object sender, RoutedEventArgs e)
    {
        var t = new LabelTemplate
        {
            Name = "Yeni şablon", Kind = LabelKind.Roll, WidthMm = 58, HeightMm = 40,
            Elements =
            [
                new() { Field = LabelField.Name, X = 2, Y = 2, W = 54, H = 9, FontSize = 9, Bold = true },
                new() { Field = LabelField.Price, X = 20, Y = 14, W = 36, H = 14, FontSize = 28, Bold = true, Align = TextAlign.Right },
                new() { Field = LabelField.Barcode, X = 2, Y = 26, W = 30, H = 12 },
            ],
        };
        AddTemplate(t);
    }

    private void Copy_Click(object sender, RoutedEventArgs e)
    {
        if (_t == null) return;
        var c = _t.Clone();
        c.Id = Guid.NewGuid().ToString("N");
        c.Name = _t.Name + " (kopya)";
        AddTemplate(c);
    }

    private void AddTemplate(LabelTemplate t)
    {
        _dirty = false;
        AppState.SaveTemplate(t);
        LoadList(t.Id);
    }

    private async void DeleteTemplate_Click(object sender, RoutedEventArgs e)
    {
        if (_t == null) return;
        if (!await MainWindow.Instance.Confirm("Şablonu sil", $"\"{_t.Name}\" şablonu silinsin mi? Bu işlem geri alınamaz.", "Sil", danger: true)) return;
        Db.DeleteTemplate(_t.Id);
        _dirty = false;
        _t = null;
        AppState.ReloadTemplates();
        LoadList(null);
    }

    private void RestoreDefaults_Click(object sender, RoutedEventArgs e)
    {
        int added = 0;
        foreach (var d in LabelTemplate.Defaults())
        {
            if (AppState.Templates.Any(t => t.Id == d.Id)) continue;
            Db.SaveTemplate(d.Id, d.ToJson(), AppState.Templates.Count + added++);
        }
        AppState.ReloadTemplates();
        MainWindow.Instance.ShowToast(added == 0 ? "Hazır şablonların hepsi zaten listede" : $"{added} hazır şablon eklendi",
            added == 0 ? MainWindow.ToastKind.Info : MainWindow.ToastKind.Success);
    }

    private void Kind_Checked(object sender, RoutedEventArgs e)
    {
        if (_syncing || _t == null) return;
        var k = KindSheet.IsChecked == true ? LabelKind.Sheet : LabelKind.Roll;
        if (k == _t.Kind) return;
        _t.Kind = k;
        MarkDirty();
        Render();
        SyncFields();
    }

    // ---------------- Öğeler ----------------

    private void AddElement_Click(object sender, RoutedEventArgs e)
    {
        if (_t == null || AddField.SelectedItem is not FieldOption kv) return;
        var el = kv.Field switch
        {
            LabelField.Barcode => new LabelElement { Field = kv.Field, W = Math.Min(30, _t.WidthMm - 4), H = Math.Min(12, _t.HeightMm - 4) },
            LabelField.Price => new LabelElement { Field = kv.Field, W = Math.Min(30, _t.WidthMm - 4), H = 12, FontSize = 24, Bold = true, Align = TextAlign.Right },
            LabelField.Box => new LabelElement { Field = kv.Field, W = Math.Min(30, _t.WidthMm - 4), H = 0.4, Background = "#000000" },
            LabelField.Text => new LabelElement { Field = kv.Field, Text = "Metin", W = 25, H = 5, FontSize = 9 },
            LabelField.OriginBadge => new LabelElement { Field = kv.Field, W = 14, H = 14 / LabelTemplate.BadgeRatio },
            _ => new LabelElement { Field = kv.Field, W = Math.Min(30, _t.WidthMm - 4), H = 5, FontSize = 9, MaxLines = 1 },
        };
        el.X = 2; el.Y = 2;
        _t.Elements.Add(el);
        _sel = el;
        MarkDirty();
        Render();
        SyncFields();
        StageHost.Focus();
    }

    private void DeleteElement_Click(object sender, RoutedEventArgs e) => DeleteSelected();

    private void DeleteSelected()
    {
        if (_t == null || _sel == null) return;
        _t.Elements.Remove(_sel);
        _sel = null;
        MarkDirty();
        Render();
        SyncFields();
    }

    private void Front_Click(object sender, RoutedEventArgs e) => Reorder(toFront: true);
    private void Back_Click(object sender, RoutedEventArgs e) => Reorder(toFront: false);

    private void Reorder(bool toFront)
    {
        if (_t == null || _sel == null) return;
        _t.Elements.Remove(_sel);
        if (toFront) _t.Elements.Add(_sel); else _t.Elements.Insert(0, _sel);
        MarkDirty();
        Render();
    }

    private void Align_Checked(object sender, RoutedEventArgs e)
    {
        var a = AlC.IsChecked == true ? TextAlign.Center : AlR.IsChecked == true ? TextAlign.Right : TextAlign.Left;
        Change(() => _sel!.Align = a);
    }

    // ---------------- Tuval ----------------

    private void Render()
    {
        if (_t == null) { StageHost.Child = null; return; }
        var c = LabelRenderer.Render(_t, _sample, design: true);
        c.ClipToBounds = false;
        if (_sel != null && _t.Elements.Contains(_sel))
        {
            var d = LabelRenderer.Dpmm;
            var accent = (Brush)FindResource("Accent");
            var sw = 1.2 / StageScale.ScaleX;
            var rect = new Rectangle
            {
                Width = Math.Max(0.5, _sel.W) * d, Height = Math.Max(0.3, _sel.H) * d, Stroke = accent, StrokeThickness = sw,
                StrokeDashArray = [4, 2], Fill = new SolidColorBrush(Color.FromArgb(0x18, 0x3B, 0x82, 0xF6)), IsHitTestVisible = false,
            };
            Canvas.SetLeft(rect, _sel.X * d); Canvas.SetTop(rect, _sel.Y * d);
            c.Children.Add(rect);
            var hs = HandleMm * d;
            var handle = new Rectangle { Width = hs, Height = hs, Fill = accent, Stroke = Brushes.White, StrokeThickness = sw, IsHitTestVisible = false };
            Canvas.SetLeft(handle, (_sel.X + _sel.W) * d - hs / 2); Canvas.SetTop(handle, (_sel.Y + _sel.H) * d - hs / 2);
            c.Children.Add(handle);
        }
        StageHost.Child = c;
    }

    private Point PosMm(MouseEventArgs e)
    {
        var p = e.GetPosition(StageHost);
        return new Point(p.X / LabelRenderer.Dpmm, p.Y / LabelRenderer.Dpmm);
    }

    private void Stage_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if (_t == null) return;
        StageHost.Focus();
        var p = PosMm(e);
        // Önce seçili öğenin boyut tutamacı
        if (_sel != null && Math.Abs(p.X - (_sel.X + _sel.W)) <= HandleMm && Math.Abs(p.Y - (_sel.Y + _sel.H)) <= HandleMm)
            _drag = DragMode.Resize;
        else
        {
            // Üstteki öğe önce; ince çizgiler için 0,8 mm tolerans
            const double tol = 0.8;
            _sel = _t.Elements.AsEnumerable().Reverse().FirstOrDefault(el =>
                p.X >= el.X - tol && p.X <= el.X + el.W + tol && p.Y >= el.Y - tol && p.Y <= el.Y + el.H + tol);
            _drag = _sel == null ? DragMode.None : DragMode.Move;
        }
        if (_sel != null)
        {
            _dragStart = p;
            _orig = (_sel.X, _sel.Y, _sel.W, _sel.H);
            StageHost.CaptureMouse();
        }
        Render();
        SyncFields();
        e.Handled = true;
    }

    private void Stage_MouseMove(object sender, MouseEventArgs e)
    {
        if (_t == null) return;
        var p = PosMm(e);
        if (_drag == DragMode.None || _sel == null)
        {
            bool overHandle = _sel != null && Math.Abs(p.X - (_sel.X + _sel.W)) <= HandleMm && Math.Abs(p.Y - (_sel.Y + _sel.H)) <= HandleMm;
            StageHost.Cursor = overHandle ? Cursors.SizeNWSE : Cursors.Arrow;
            return;
        }
        double dx = p.X - _dragStart.X, dy = p.Y - _dragStart.Y;
        if (_drag == DragMode.Move)
        {
            _sel.X = Math.Clamp(Round(_orig.x + dx), -_sel.W + 1, _t.WidthMm - 1);
            _sel.Y = Math.Clamp(Round(_orig.y + dy), -_sel.H + 0.3, _t.HeightMm - 0.3);
        }
        else
        {
            _sel.W = Math.Max(0.5, Round(_orig.w + dx));
            _sel.H = Math.Max(_sel.Field == LabelField.Box ? 0.2 : 1, Round(_orig.h + dy));
        }
        MarkDirty();
        Render();
        SyncFields();
    }

    private static double Round(double v) => Math.Round(v / Snap) * Snap;

    private void Stage_MouseUp(object sender, MouseButtonEventArgs e)
    {
        _drag = DragMode.None;
        StageHost.ReleaseMouseCapture();
    }

    private void Stage_KeyDown(object sender, KeyEventArgs e)
    {
        if (_sel == null) return;
        double step = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) ? 2 : Snap;
        switch (e.Key)
        {
            case Key.Left: _sel.X -= step; break;
            case Key.Right: _sel.X += step; break;
            case Key.Up: _sel.Y -= step; break;
            case Key.Down: _sel.Y += step; break;
            case Key.Delete: DeleteSelected(); e.Handled = true; return;
            case Key.Escape: _sel = null; Render(); SyncFields(); e.Handled = true; return;
            default: return;
        }
        e.Handled = true;
        MarkDirty();
        Render();
        SyncFields();
    }

    private void Zoom_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (StageScale == null) return;
        StageScale.ScaleX = StageScale.ScaleY = Zoom.Value;
        ZoomText.Text = $"{Zoom.Value * 100:0}%";
        Render();
    }

    private void SampleBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        var q = SampleBox.Text.Trim();
        var p = q.Length == 0 ? null : AppState.Find(q) ?? AppState.Products.FirstOrDefault(x => x.Name.Contains(q, StringComparison.CurrentCultureIgnoreCase));
        _sample = p ?? LabelRenderer.SampleProduct;
        SampleName.Text = p?.Name ?? (q.Length == 0 ? "" : "bulunamadı — örnek ürün");
        Render();
    }
}
