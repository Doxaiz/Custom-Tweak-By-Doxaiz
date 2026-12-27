namespace PingForge.Network;

/// <summary>
/// Заголовок главного окна процесса. Нужен там, где имя файла ничего не говорит: у Minecraft на Java
/// процесс называется <c>javaw.exe</c>, ровно как и у любой другой Java-программы, и отличить игру от
/// IDE по имени файла нельзя. Заголовок окна — то, что человек видит сам: «Minecraft 1.20.1».
/// </summary>
public interface IWindowTitleResolver
{
    /// <summary>
    /// Заголовок окна процесса либо <c>null</c>, если окна нет или прочитать не удалось.
    /// «Окна нет» — это не ошибка: у консольных Java-процессов окна не бывает.
    /// </summary>
    Task<string?> TryGetWindowTitleAsync(int processId, CancellationToken ct = default);
}

/// <summary>
/// Признаки игр в заголовке окна для процессов, чьё имя файла общее.
///
/// Правило узкое нарочно: подтверждать игру заголовком можно только тогда, когда в заголовке стоит
/// имя самой игры. «Java» в заголовке ничего не доказывает, а IDE и сборники модов пишут что угодно.
/// </summary>
public static class GameWindowMarkers
{
    /// <summary>Маркеры в заголовке окна: имя процесса → часть заголовка, которой достаточно.</summary>
    private static readonly Dictionary<string, string> ByProcess = new(StringComparer.OrdinalIgnoreCase)
    {
        ["javaw.exe"] = "minecraft",
        ["java.exe"] = "minecraft",
    };

    /// <summary>
    /// Подтверждает ли заголовок окна игру для этого процесса. Пустой заголовок не подтверждает ничего.
    /// </summary>
    public static bool ConfirmsGame(string? processName, string? windowTitle)
    {
        if (string.IsNullOrWhiteSpace(processName) || string.IsNullOrWhiteSpace(windowTitle))
        {
            return false;
        }

        string exe = GameProcessCatalog.Normalize(processName);
        return ByProcess.TryGetValue(exe, out string? marker)
            && windowTitle.Contains(marker, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Как назвать подтверждение человеку. Возвращает <c>null</c>, если подтверждения нет: выдумывать
    /// причину, которой не было, программа не должна.
    /// </summary>
    public static string? DescribeRu(string? processName, string? windowTitle) =>
        ConfirmsGame(processName, windowTitle)
            ? $"игра подтверждена заголовком окна «{windowTitle!.Trim()}»: имя {GameProcessCatalog.Normalize(processName!)} общее, "
              + "поэтому без этого признака игра не называется"
            : null;
}
