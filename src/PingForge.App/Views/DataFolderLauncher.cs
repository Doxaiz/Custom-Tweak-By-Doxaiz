using System.Diagnostics;
using System.IO;
using PingForge.Core.Diagnostics;

namespace PingForge.App.Views;

/// <summary>
/// «Открыть папку данных» — одна и та же кнопка в «О программе» и в «Настройках», поэтому одно место.
/// Папка создаётся, если её ещё нет: до первого запуска службы её может не быть, а кнопка должна
/// открывать папку, а не сообщать «не найдено».
/// </summary>
internal static class DataFolderLauncher
{
    /// <summary>Открыть папку. Не открылось — <c>false</c>: полный путь всё равно виден в «Настройках».</summary>
    internal static bool Open()
    {
        string folder = SupportPackageFactory.DataDirectory;

        try
        {
            Directory.CreateDirectory(folder);
            Process.Start(new ProcessStartInfo(folder) { UseShellExecute = true });
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException
            or System.ComponentModel.Win32Exception)
        {
            return false;
        }
    }
}
