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

/// <summary>
/// Командная строка процесса. Третье доказательство того же рода, но для случая, который не покрывает
/// путь: лаунчер запускает клиент <b>системной</b> Java — тогда файл лежит в «Program Files\Java\…»,
/// а по имени и пути игру не узнать. Зато в командной строке стоит класс запуска
/// <c>net.minecraft.client.main.Main</c> и папка игры. Читается из службы (CIM видит чужие процессы),
/// поэтому работает и там, где окна не видны.
/// </summary>
public interface IProcessCommandLineResolver
{
    /// <summary>Командная строка процесса либо <c>null</c>, если прочитать не удалось.</summary>
    Task<string?> TryGetCommandLineAsync(int processId, CancellationToken ct = default);
}

/// <summary>
/// Признаки игры в командной строке для процессов, чьё имя файла общее. Правило узкое: только класс
/// запуска клиента или его папка. Слово «java» в командной строке не доказывает ничего.
/// </summary>
public static class GameCommandLineMarkers
{
    /// <summary>Части командной строки (нижний регистр), которых достаточно, чтобы назвать процесс Minecraft.</summary>
    private static readonly string[] MinecraftMarkers =
    [
        "net.minecraft.client.main",
        "--gamedir",
        ".minecraft",
        "legacylauncher",
        "tlauncher",
        "prismlauncher",
        "multimc",
        "modrinth",
        "curseforge",
        "sklauncher",
        "atlauncher",
    ];

    /// <summary>Подтверждает ли командная строка игру для этого процесса.</summary>
    public static bool ConfirmsGame(string? processName, string? commandLine)
    {
        if (string.IsNullOrWhiteSpace(processName) || string.IsNullOrWhiteSpace(commandLine))
        {
            return false;
        }

        string exe = GameProcessCatalog.Normalize(processName);
        if (exe is not ("javaw.exe" or "java.exe"))
        {
            return false;
        }

        string line = commandLine.ToLowerInvariant();
        return MinecraftMarkers.Any(marker => line.Contains(marker, StringComparison.Ordinal));
    }

    /// <summary>Как назвать подтверждение человеку; <c>null</c> — подтверждения нет.</summary>
    public static string? DescribeRu(string? processName, string? commandLine)
    {
        if (!ConfirmsGame(processName, commandLine))
        {
            return null;
        }

        string line = commandLine!.ToLowerInvariant();
        string marker = MinecraftMarkers.First(m => line.Contains(m, StringComparison.Ordinal));
        return $"игра подтверждена командной строкой («{marker}»): имя {GameProcessCatalog.Normalize(processName!)} общее, а запуск говорит, что это клиент Minecraft";
    }
}

/// <summary>
/// Командная строка в виде, пригодном для показа человеку: без секретов и без километрового
/// classpath. Клиент Minecraft получает в строке запуска <c>--accessToken</c> — показывать его
/// в интерфейсе и журнале нельзя, даже если это свой собственный токен: он даёт доступ к аккаунту.
/// </summary>
public static class CommandLineHint
{
    /// <summary>Ключи, значение которых скрывается: доступ, сессия, токен авторизации.</summary>
    private static readonly string[] SecretFlags =
    [
        "--accessToken",
        "--sessionId",
        "--clientToken",
        "--access-token",
        "-DaccessToken",
        "-DsessionId",
    ];

    /// <summary>Строка без секретов. Всё остальное остаётся как есть: человек должен узнать свою игру.</summary>
    public static string Redact(string? commandLine)
    {
        if (string.IsNullOrWhiteSpace(commandLine))
        {
            return string.Empty;
        }

        string[] parts = commandLine.Split(' ', StringSplitOptions.RemoveEmptyEntries);

        for (int i = 0; i < parts.Length; i++)
        {
            string part = parts[i];

            // Две формы записи: «--accessToken abc» и «--accessToken=abc».
            int equals = part.IndexOf('=', StringComparison.Ordinal);
            string name = equals > 0 ? part[..equals] : part;

            if (!SecretFlags.Any(flag => name.Equals(flag, StringComparison.OrdinalIgnoreCase)))
            {
                continue;
            }

            if (equals > 0)
            {
                parts[i] = name + "=<скрыто>";
            }
            else if (i + 1 < parts.Length)
            {
                parts[i + 1] = "<скрыто>";
            }
        }

        return string.Join(' ', parts);
    }

    /// <summary>
    /// Хвост строки: у клиента полезное стоит в конце (класс запуска, папка игры), а начало занимает
    /// путь к java и длинный classpath. Слишком длинный хвост режется с начала.
    /// </summary>
    public static string TailRu(string? commandLine, int limit = 150)
    {
        string redacted = Redact(commandLine);
        if (redacted.Length <= limit)
        {
            return redacted;
        }

        return "…" + redacted[^limit..];
    }
}
