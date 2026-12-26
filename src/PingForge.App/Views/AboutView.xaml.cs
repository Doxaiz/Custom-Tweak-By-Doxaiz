using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using PingForge.App.ViewModels;

namespace PingForge.App.Views;

/// <summary>Раздел «О программе»: что делает, чего не делает и где поддержать автора.</summary>
public partial class AboutView : UserControl
{
    public AboutView() => InitializeComponent();

    /// <summary>
    /// «Открыть папку данных»: проводник на каталоге, где журнал службы, база со снапшотами и настройки.
    /// Каталог создаётся, если его ещё нет: до первого запуска службы его может не быть, а кнопка
    /// должна открывать папку, а не сообщать «не найдено».
    /// </summary>
    private void OpenDataFolderClick(object sender, RoutedEventArgs e)
    {
        string folder = PingForge.Core.Diagnostics.SupportPackageFactory.DataDirectory;

        try
        {
            Directory.CreateDirectory(folder);
            Process.Start(new ProcessStartInfo(folder) { UseShellExecute = true });
        }
        catch (Exception)
        {
            // Проводник не открылся — молчим: полный путь к папке виден в «Настройках», и человек
            // может пройти туда руками. Модальное окно здесь мешало бы больше, чем помогало.
        }
    }

    /// <summary>
    /// «Открыть страницу релиза» (задача I): обычный браузер человека. Адрес берётся из модели —
    /// а она хранит только проверенный https://github.com/…; сама страница ничего не скачивает.
    /// Если браузер не открылся, отказ пишется в статус проверки, а не модальным окном: адрес
    /// остаётся на экране, и его можно открыть вручную.
    /// </summary>
    private void OpenReleaseClick(object sender, RoutedEventArgs e)
    {
        if (DataContext is not MainViewModel main)
        {
            return;
        }

        UpdateCheckViewModel updates = main.Updates;
        string? url = updates.ReleasePageUrl;
        if (url is null)
        {
            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        }
        catch (Exception)
        {
            updates.ReportOpenFailed(url);
        }
    }
}
