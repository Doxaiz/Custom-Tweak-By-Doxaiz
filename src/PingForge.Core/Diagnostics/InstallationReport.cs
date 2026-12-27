using System.Text;

namespace PingForge.Core.Diagnostics;

/// <summary>
/// Что известно о собственной установке, одной страницей текста: каким именем окно нашло службу,
/// осталась ли служба прежнего имени, где данные и есть ли база.
///
/// Живёт в Core и ничего не читает с диска: факты собирает вызывающий, а сборка текста проверяется
/// тестами. Иначе «проверить установку» можно было бы проверить только глазами на живой Windows.
/// </summary>
public static class InstallationReport
{
    /// <summary>
    /// Собрать отчёт. <paramref name="legacyServicePresent"/> — <c>null</c>, когда посмотреть не удалось
    /// (нет доступа к реестру): «неизвестно» пишется словом, а не выдаётся за порядок.
    /// </summary>
    public static string BuildRu(
        string? channelName,
        bool legacyPipeInUse,
        bool? legacyServicePresent,
        string dataDirectory,
        bool databaseExists,
        string legacyDataDirectory,
        bool legacyDataDirectoryExists)
    {
        var text = new StringBuilder();
        var problems = new List<string>();

        string channel = string.IsNullOrWhiteSpace(channelName) ? "неизвестно" : channelName;
        text.AppendLine($"Канал: {channel}"
            + (legacyPipeInUse ? " — прежнее имя, служба от прошлой версии" : " — текущее имя"));
        if (legacyPipeInUse)
        {
            problems.Add("служба отвечает по прежнему имени — запустите установщик заново");
        }

        string legacyService = legacyServicePresent switch
        {
            true => "ещё есть",
            false => "нет (так и должно быть)",
            null => "не удалось проверить",
        };
        text.AppendLine($"Служба прежнего имени: {legacyService}");
        if (legacyServicePresent is true)
        {
            problems.Add("служба прежнего имени осталась — установщик снимет её сам");
        }

        text.AppendLine($"Папка данных: {dataDirectory} — {(System.IO.Directory.Exists(dataDirectory) ? "есть" : "нет")}");
        text.AppendLine($"Файл базы: {(databaseExists ? "есть" : "нет")}");
        text.AppendLine($"Прежняя папка данных: {legacyDataDirectory} — "
            + $"{(legacyDataDirectoryExists ? "ещё есть, перенос не удался или не запускался" : "нет")}");

        text.AppendLine();
        text.AppendLine(problems.Count == 0
            ? "Итог: всё как должно быть — служба одна, называет себя именем программы, данные на месте."
            : "Итог: есть что поправить — " + string.Join("; ", problems) + ".");

        return text.ToString();
    }
}
