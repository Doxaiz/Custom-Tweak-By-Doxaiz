using System.Text;

namespace PingForge.Core.Diagnostics;

/// <summary>Версии и окружение для отчёта о падении.</summary>
public sealed record CrashReportContext(
    string? AppVersionRu = null,
    string? ServiceVersionRu = null,
    string? ProtocolRu = null,
    string? WindowsRu = null,
    bool? RunsAsAdministrator = null,
    string? ProcessPathRu = null);

/// <summary>Результат записи отчёта: путь или причина отказа.</summary>
/// <param name="Written">Файл создан этим вызовом.</param>
/// <param name="PathRu">Путь к отчёту — и к прежнему, если это повтор.</param>
/// <param name="ProblemRu">Почему записать не удалось; пусто, если удалось.</param>
/// <param name="Duplicate">Такая же ошибка уже записана недавно — новый файл не создавался.</param>
/// <param name="RepeatCount">Сколько раз эта ошибка встретилась, включая этот.</param>
public sealed record CrashReportWriteResult(
    bool Written,
    string PathRu,
    string ProblemRu,
    bool Duplicate = false,
    int RepeatCount = 0)
{
    public static CrashReportWriteResult Ok(string path) => new(true, path, string.Empty, RepeatCount: 1);

    /// <summary>Повтор: файл не создан, потому что такой же отчёт уже есть.</summary>
    public static CrashReportWriteResult Repeat(string path, int repeats) =>
        new(false, path, string.Empty, Duplicate: true, RepeatCount: repeats);

    public static CrashReportWriteResult Failed(string problem) => new(false, string.Empty, problem);
}

/// <summary>Сборка текста отчёта о падении.</summary>
public static class CrashReportText
{
    public const int DefaultLogLines = 50;

    /// <summary>Собрать текст отчёта. Ошибок не бросает: отчёт о падении не должен падать сам.</summary>
    public static string Build(
        string whatRu,
        Exception? exception,
        CrashReportContext context,
        IEnumerable<string>? logLines = null,
        int maxLogLines = DefaultLogLines,
        DateTime? momentLocal = null)
    {
        ArgumentNullException.ThrowIfNull(context);

        DateTime moment = momentLocal ?? DateTime.Now;
        var text = new StringBuilder();

        text.AppendLine("Custom Tweak By Doxaiz — отчёт об ошибке");
        text.AppendLine("Этот файл лежит на вашем диске. Программа никуда его не отправляет.");
        text.AppendLine();
        text.AppendLine($"Время: {moment:yyyy-MM-dd HH:mm:ss}");
        text.AppendLine($"Что случилось: {(string.IsNullOrWhiteSpace(whatRu) ? "ошибка без описания" : whatRu.Trim())}");
        text.AppendLine();
        text.AppendLine("── Версии и окружение ──");
        text.AppendLine($"Окно: {Value(context.AppVersionRu)}");
        text.AppendLine($"Служба: {Value(context.ServiceVersionRu)}");
        text.AppendLine($"Протокол: {Value(context.ProtocolRu)}");
        text.AppendLine($"Windows: {Value(context.WindowsRu)}");
        text.AppendLine($"Права администратора: {(context.RunsAsAdministrator is null ? "неизвестно" : context.RunsAsAdministrator.Value ? "есть" : "нет")}");
        text.AppendLine($"Файл программы: {Value(context.ProcessPathRu)}");
        text.AppendLine();

        if (exception is null)
        {
            text.AppendLine("── Ошибка ──");
            text.AppendLine("Подробностей нет: исключение не передано.");
        }
        else
        {
            AppendException(text, exception, level: 0);
        }

        text.AppendLine();
        text.AppendLine($"── Журнал: последние {Math.Max(0, maxLogLines)} строк ──");

        List<string> tail = TakeTail(logLines, maxLogLines);
        if (tail.Count == 0)
        {
            text.AppendLine("Журнала нет или он пуст.");
        }
        else
        {
            foreach (string line in tail)
            {
                text.AppendLine(line);
            }
        }

        return text.ToString();
    }

    /// <summary>
    /// Последние строки журнала. Отдельным методом — его же использует «пакет для поддержки»,
    /// и обрезка должна быть одна на оба места.
    /// </summary>
    public static List<string> TakeTail(IEnumerable<string>? lines, int count)
    {
        if (lines is null || count <= 0)
        {
            return [];
        }

        var all = new List<string>();
        foreach (string? line in lines)
        {
            all.Add(line ?? string.Empty);
        }

        return all.Count <= count ? all : all.GetRange(all.Count - count, count);
    }

    private static void AppendException(StringBuilder text, Exception exception, int level)
    {
        string indent = new(' ', level * 2);
        text.AppendLine("── Ошибка ──");
        text.AppendLine($"{indent}Тип: {exception.GetType().FullName}");
        text.AppendLine($"{indent}Сообщение: {exception.Message}");
        text.AppendLine($"{indent}Стек:");

        foreach (string line in (exception.StackTrace ?? "стек недоступен").Split('\n'))
        {
            text.AppendLine($"{indent}  {line.TrimEnd('\r')}");
        }

        if (exception is AggregateException aggregate)
        {
            int number = 0;
            foreach (Exception inner in aggregate.InnerExceptions)
            {
                text.AppendLine();
                text.AppendLine($"{indent}Внутренняя ошибка №{++number}:");
                AppendException(text, inner, level + 1);
            }
        }
        else if (exception.InnerException is { } innerException)
        {
            text.AppendLine();
            text.AppendLine($"{indent}Внутренняя ошибка:");
            AppendException(text, innerException, level + 1);
        }
    }

    private static string Value(string? text) => string.IsNullOrWhiteSpace(text) ? "неизвестно" : text.Trim();
}

/// <summary>
/// Подпись ошибки — по ней видно повтор. Тип, сообщение и первая строка стека: один и тот же сбой
/// в одном и том же месте даёт одну подпись, а разные сбои — разные.
/// </summary>
public static class CrashSignature
{
    /// <summary>Подпись ошибки: короткая, устойчивая, без путей и имён пользователя.</summary>
    public static string Of(Exception exception)
    {
        ArgumentNullException.ThrowIfNull(exception);

        Exception root = exception is AggregateException aggregate && aggregate.InnerExceptions.Count > 0
            ? aggregate.InnerExceptions[0]
            : exception;

        string frame = (root.StackTrace ?? string.Empty)
            .Split('\n')
            .Select(line => line.Trim())
            .FirstOrDefault(line => line.Length > 0) ?? string.Empty;

        byte[] hash = System.Security.Cryptography.SHA256.HashData(
            System.Text.Encoding.UTF8.GetBytes($"{root.GetType().FullName}\u001f{root.Message}\u001f{frame}"));

        return Convert.ToHexString(hash)[..12].ToLowerInvariant();
    }
}

/// <summary>Запись отчёта файлом.</summary>
public static class CrashReportWriter
{
    public const string FolderName = "crash";

    /// <summary>Хвост временного файла: он лежит рядом с отчётом и не остаётся после сбоя.</summary>
    public const string TempSuffix = ".tmp";

    /// <summary>Список повторов: подпись, время последней записи, счётчик и путь к отчёту.</summary>
    public const string LedgerFileName = "crash-ledger.txt";

    /// <summary>Один и тот же сбой в этот срок не пишется вторым файлом — только счётчик.</summary>
    public static readonly TimeSpan DuplicateWindow = TimeSpan.FromSeconds(60);

    /// <summary>Сколько отчётов держим: старые уходят, чтобы папка не росла без предела.</summary>
    public const int MaxFiles = 40;

    /// <summary>Сколько подписей помним: больше — уже не «недавнее», а история.</summary>
    private const int MaxLedgerEntries = 200;

    /// <summary>Записать отчёт. Возвращает путь либо причину отказа — исключений не бросает.</summary>
    public static CrashReportWriteResult Write(
        string crashDirectory,
        string whatRu,
        Exception exception,
        CrashReportContext context,
        IEnumerable<string>? logLines = null,
        int maxLogLines = CrashReportText.DefaultLogLines,
        DateTime? momentLocal = null)
    {
        if (string.IsNullOrWhiteSpace(crashDirectory))
        {
            return CrashReportWriteResult.Failed("каталог для отчётов пуст");
        }

        DateTime moment = momentLocal ?? DateTime.Now;

        try
        {
            Directory.CreateDirectory(crashDirectory);

            // Один сбой в раскладке окна породил восемнадцать почти одинаковых файлов: падение
            // повторялось на каждой перерисовке. Поэтому сначала смотрим, не записан ли такой же
            // отчёт только что, и если да — считаем повтор, а не плодим файлы.
            string signature = CrashSignature.Of(exception);
            Dictionary<string, LedgerEntry> ledger = ReadLedger(crashDirectory);
            if (ledger.TryGetValue(signature, out LedgerEntry? previous)
                && File.Exists(previous.Path)
                && moment - previous.Moment >= TimeSpan.Zero
                && moment - previous.Moment <= DuplicateWindow)
            {
                ledger[signature] = previous with { Moment = moment, Count = previous.Count + 1 };
                WriteLedger(crashDirectory, ledger);
                return CrashReportWriteResult.Repeat(previous.Path, previous.Count + 1);
            }

            string path = Path.Combine(crashDirectory, $"crash-{moment:yyyyMMdd-HHmmss-fff}.txt");
            string text = CrashReportText.Build(whatRu, exception, context, logLines, maxLogLines, moment);

            // Метка UTF-8: отчёт открывают в Блокноте и PowerShell, и русский текст должен читаться.
            // Пишется он во временный файл рядом и подменяет целевой одним движением: если места на
            // диске не хватило, человек не получит половину отчёта, выглядящую как целый.
            string temp = path + TempSuffix;
            try
            {
                File.WriteAllText(temp, text, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));

                // overwrite: false — два падения в одну миллисекунду не съедают отчёты друг друга.
                File.Move(temp, path, overwrite: false);
            }
            catch
            {
                TryDeleteTemp(path);
                throw;
            }

            ledger[signature] = new LedgerEntry(moment, 1, path);
            WriteLedger(crashDirectory, ledger);
            Rotate(crashDirectory);

            return CrashReportWriteResult.Ok(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
        {
            return CrashReportWriteResult.Failed($"{ex.GetType().Name}: {ex.Message}");
        }
    }

    /// <summary>Одна строка списка повторов.</summary>
    private sealed record LedgerEntry(DateTime Moment, int Count, string Path);

    /// <summary>
    /// Прочитать список повторов. Файла нет, он битый или чужой — считаем, что повторов не было:
    /// список нужен для удобства, а не для отказа в записи отчёта.
    /// </summary>
    private static Dictionary<string, LedgerEntry> ReadLedger(string crashDirectory)
    {
        var entries = new Dictionary<string, LedgerEntry>(StringComparer.Ordinal);
        string path = Path.Combine(crashDirectory, LedgerFileName);

        try
        {
            if (!File.Exists(path))
            {
                return entries;
            }

            foreach (string line in File.ReadLines(path))
            {
                string[] parts = line.Split('|');
                if (parts.Length < 4 || parts[0].Trim().Length == 0)
                {
                    continue;
                }

                if (!DateTime.TryParse(parts[1], System.Globalization.CultureInfo.InvariantCulture,
                        System.Globalization.DateTimeStyles.RoundtripKind, out DateTime moment)
                    || !int.TryParse(parts[2], System.Globalization.NumberStyles.Integer,
                        System.Globalization.CultureInfo.InvariantCulture, out int count))
                {
                    continue;
                }

                entries[parts[0]] = new LedgerEntry(moment, Math.Max(1, count), parts[3]);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Не прочитали — пишем как в первый раз.
        }

        return entries;
    }

    /// <summary>Записать список повторов. Неудача записи отчёт не отменяет.</summary>
    private static void WriteLedger(string crashDirectory, Dictionary<string, LedgerEntry> entries)
    {
        try
        {
            IEnumerable<string> lines = entries
                .OrderByDescending(pair => pair.Value.Moment)
                .Take(MaxLedgerEntries)
                .Select(pair => string.Join(
                    '|',
                    pair.Key,
                    pair.Value.Moment.ToString("o", System.Globalization.CultureInfo.InvariantCulture),
                    pair.Value.Count.ToString(System.Globalization.CultureInfo.InvariantCulture),
                    pair.Value.Path));

            File.WriteAllLines(
                Path.Combine(crashDirectory, LedgerFileName),
                lines,
                new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Список повторов — удобство; без него отчёт всё равно есть.
        }
    }

    /// <summary>Оставить последние <see cref="MaxFiles"/> отчётов и убрать недописанные хвосты.</summary>
    private static void Rotate(string crashDirectory)
    {
        try
        {
            string[] files = Directory.GetFiles(crashDirectory, "crash-*.txt");
            foreach (string leftover in Directory.GetFiles(crashDirectory, "*" + TempSuffix))
            {
                TryDelete(leftover);
            }

            // Порядок — по имени, а не по времени файла: имя начинается с даты и времени до
            // миллисекунд, то есть и есть время отчёта. Время самого файла сбивается копированием
            // и переносом, а имя — нет.
            foreach (string old in files
                         .OrderByDescending(path => Path.GetFileName(path), StringComparer.Ordinal)
                         .Skip(MaxFiles))
            {
                TryDelete(old);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Уборка старых отчётов не должна мешать записи нового.
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Не убралось — не беда: папка отчётов не растёт бесконечно за счёт ротации имён.
        }
    }

    /// <summary>Убрать недописанный временный файл. Молча: его никто не ждёт, а мешать уборке нечем.</summary>
    private static void TryDeleteTemp(string path)
    {
        try
        {
            if (File.Exists(path + TempSuffix))
            {
                File.Delete(path + TempSuffix);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Не убралось — беды нет: имя с хвостом .tmp ни на что не влияет, а отчёт либо целый, либо его нет.
        }
    }
}
