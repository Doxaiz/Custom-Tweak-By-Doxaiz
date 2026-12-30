using System.ComponentModel;
using System.Diagnostics;
using PingForge.App.ViewModels;

namespace PingForge.App;

/// <summary>
/// Перезапуск окна с правами администратора: вторая копия запускается с запросом прав (UAC),
/// первая закрывается. Так человек, открывший программу обычным двойным щелчком, попадает
/// в полный режим одним нажатием, а не «закройте и найдите пункт в меню».
/// </summary>
public sealed class ElevationRelauncher : IElevationRelauncher
{
    /// <summary>Код Win32 «операция отменена пользователем» — это отказ в запросе прав, а не сбой.</summary>
    private const int ErrorCancelled = 1223;

    public string? ProblemRu { get; private set; }

    public bool Relaunch()
    {
        ProblemRu = null;

        string? exe = Environment.ProcessPath;
        if (string.IsNullOrWhiteSpace(exe))
        {
            ProblemRu = "не удалось определить, какой файл перезапускать";
            return false;
        }

        try
        {
            var start = new ProcessStartInfo(exe)
            {
                UseShellExecute = true,
                Verb = "runas",
                // System.IO.Path полным именем: в WPF-проекте короткое «Path» перехватывает
                // System.Windows.Shapes.Path, и компилятор справедливо не находит GetDirectoryName.
                WorkingDirectory = System.IO.Path.GetDirectoryName(exe) ?? Environment.CurrentDirectory,
            };

            // Вторая копия стартовала — эта больше не нужна: два окна, спорящих за трей, человеку
            // не нужны, а служба спокойно примет второе подключение.
            using Process? second = Process.Start(start);
            if (second is null)
            {
                ProblemRu = "система не запустила вторую копию";
                return false;
            }

            System.Windows.Application.Current?.Shutdown();
            return true;
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == ErrorCancelled)
        {
            ProblemRu = "в запросе прав нажато «Нет»";
            return false;
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or NotSupportedException)
        {
            ProblemRu = ex.Message;
            return false;
        }
    }
}
