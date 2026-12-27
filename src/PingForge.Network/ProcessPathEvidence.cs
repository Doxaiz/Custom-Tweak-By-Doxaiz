namespace PingForge.Network;

/// <summary>
/// Полный путь файла процесса. Нужен там, где имя файла ничего не говорит: у Minecraft на Java
/// процесс называется <c>javaw.exe</c>, ровно как у любой другой Java-программы, зато папка запуска
/// говорит правду — клиент лаунчера живёт в <c>…\.minecraft\…</c>, а IDE — в своей папке.
///
/// Путь читается из службы, а значит, работает и тогда, когда окно игры принадлежит другой сессии:
/// команда в системной сессии не видит чужих окон, и полагаться на заголовок в такой сборке нельзя.
/// </summary>
public interface IProcessPathResolver
{
    /// <summary>
    /// Полный путь файла процесса либо <c>null</c>, если прочитать не удалось (закрылся, нет прав).
    /// </summary>
    Task<string?> TryGetProcessPathAsync(int processId, CancellationToken ct = default);
}

/// <summary>
/// Признаки игры в пути запуска для процессов, чьё имя файла общее.
///
/// Правило узкое нарочно: подтверждать игру можно только по папке самого клиента или лаунчера,
/// а не по слову «java» в пути. Папка сборки модов рядом с игрой — тоже доказательство: клиент
/// запускается из неё.
/// </summary>
public static class GamePathMarkers
{
    /// <summary>Части пути (нижний регистр), которых достаточно, чтобы назвать процесс Minecraft.</summary>
    private static readonly string[] MinecraftPaths =
    [
        "minecraft",
        "legacylauncher",
        "tlauncher",
        "prismlauncher",
        "multimc",
        "modrinth",
        "curseforge",
        "sklauncher",
        "atlauncher",
        "gdlauncher",
        "technic",
    ];

    /// <summary>
    /// Подтверждает ли путь запуска игру для этого процесса. Пустой путь не подтверждает ничего.
    /// </summary>
    public static bool ConfirmsGame(string? processName, string? processPath)
    {
        if (string.IsNullOrWhiteSpace(processName) || string.IsNullOrWhiteSpace(processPath))
        {
            return false;
        }

        string exe = GameProcessCatalog.Normalize(processName);
        if (exe is not ("javaw.exe" or "java.exe"))
        {
            return false;
        }

        string path = processPath.ToLowerInvariant();
        return MinecraftPaths.Any(marker => path.Contains(marker, StringComparison.Ordinal));
    }

    /// <summary>
    /// Как назвать подтверждение человеку. <c>null</c> — подтверждения нет: придумывать причину,
    /// которой не было, программа не должна.
    /// </summary>
    public static string? DescribeRu(string? processName, string? processPath) =>
        ConfirmsGame(processName, processPath)
            ? $"игра подтверждена папкой запуска «{Shorten(processPath!)}»: имя {GameProcessCatalog.Normalize(processName!)} общее, а папка говорит, чей это клиент"
            : null;

    /// <summary>
    /// Путь в причине показывается хвостом: человеку важно «…\.minecraft\runtime…», а не весь диск.
    /// Слишком длинный хвост режется с начала, чтобы фраза не превращалась в абзац.
    /// </summary>
    private static string Shorten(string path)
    {
        const int limit = 64;
        string trimmed = path.Trim();
        return trimmed.Length <= limit ? trimmed : "…" + trimmed[^limit..];
    }
}
