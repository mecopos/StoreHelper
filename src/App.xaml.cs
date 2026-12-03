using System.IO;
using System.Windows;
using System.Windows.Threading;
using StoreHelper.Data;
using StoreHelper.Services;

namespace StoreHelper;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        DispatcherUnhandledException += OnUnhandled;
        try
        {
            Db.Init();
            AppState.LoadAll();
        }
        catch (Exception ex)
        {
            // Pencere yokken başka çare yok: veritabanı açılamazsa uygulama çalışamaz
            MessageBox.Show("Veritabanı açılamadı:\n" + Db.FilePath + "\n\n" + ex.Message, "MECOPOS Store Helper",
                MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown(1);
            return;
        }
        base.OnStartup(e);
    }

    private void OnUnhandled(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        e.Handled = true;
        try { File.AppendAllText(Path.Combine(Db.FolderPath, "storehelper-hata.log"), $"{DateTime.Now:s} {e.Exception}\n\n"); } catch { }
        if (MainWindow is MainWindow w) w.ShowAlert("Beklenmeyen hata", e.Exception.Message, danger: true);
    }
}
