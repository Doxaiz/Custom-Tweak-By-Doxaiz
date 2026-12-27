using System.IO;

namespace PingForge.App;

/// <summary>
/// Факты о собственной установке, которые знает только Windows: есть ли служба прежнего имени и что
/// лежит на диске. Реестр читается напрямую — так видно и остановленную службу, и её отсутствие,
/// и не нужна лишняя зависимость. Ничего не меняет: только читает.
/// </summary>
internal static class InstallationFactsReader
{
    /// <summary>
    /// Установлена ли служба прежнего имени. <c>null</c> — посмотреть не удалось (нет прав на реестр):
    /// «неизвестно» нельзя выдавать за «нет», иначе проверка врёт в удобную сторону.
    /// </summary>
    internal static bool? LegacyServicePresent()
    {
        string legacy = PingForge.Core.ProductIdentity.LegacyServiceName;

        try
        {
            using Microsoft.Win32.RegistryKey? key = Microsoft.Win32.Registry.LocalMachine
                .OpenSubKey($@"SYSTEM\CurrentControlSet\Services\{legacy}");

            return key is not null;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException
            or System.IO.IOException or PlatformNotSupportedException)
        {
            return null;
        }
    }

    /// <summary>
    /// Отчёт «Проверить установку» целиком: факты с этой машины плюс сборка текста из Core.
    /// Одна функция, потому что оба раздела окна показывают одно и то же.
    /// </summary>
    internal static string BuildReport(string? channelName, bool legacyPipeInUse) =>
        PingForge.Core.Diagnostics.InstallationReport.BuildRu(
            channelName,
            legacyPipeInUse,
            LegacyServicePresent(),
            PingForge.Core.Diagnostics.SupportPackageFactory.DataDirectory,
            DatabaseExists(),
            PingForge.Core.ProductIdentity.LegacyDataDirectory,
            LegacyDataFolderExists());

    /// <summary>Есть ли файл базы в папке данных.</summary>
    internal static bool DatabaseExists()
    {
        string path = Path.Combine(
            PingForge.Core.Diagnostics.SupportPackageFactory.DataDirectory,
            PingForge.Core.ProductIdentity.DatabaseFileName);

        try
        {
            return File.Exists(path);
        }
        catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>Осталась ли папка данных прежнего имени — след версий до переименования.</summary>
    internal static bool LegacyDataFolderExists()
    {
        try
        {
            return Directory.Exists(PingForge.Core.ProductIdentity.LegacyDataDirectory);
        }
        catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}
