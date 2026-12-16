using System.IO;
using System.Text.Json;

namespace PingForge.App.ViewModels;

/// <summary>
/// Прошлый замер вместе с тем, что программа про него знает точно: адрес, способ замера, состояние
/// настроек стека на момент замера и сами отклики.
/// </summary>
/// <remarks>
/// Зачем хранить именно это. Сравнивать «до/после» можно только тогда, когда известно, что между
/// замерами изменилось, — иначе любые два числа будут выглядеть как выигрыш или провал, хотя за ними
/// может стоять другой час суток, другая загрузка канала или другой сервер. Поэтому рядом с числами
/// лежит состояние записи в реестре, прочитанное в момент замера: по нему программа и говорит, что
/// именно сравнивает, а не догадывается.
/// </remarks>
public sealed record SessionBaseline(
    string Host,
    int Port,
    bool NagleOff,
    DateTimeOffset MeasuredAt,
    IReadOnlyList<double> SamplesMs)
{
    /// <summary>Совпадает ли адрес: сравнивать числа с разных адресов нельзя.</summary>
    public bool SameTarget(string host, int port) =>
        string.Equals(Host, host, StringComparison.OrdinalIgnoreCase) && Port == port;
}

/// <summary>
/// Хранение прошлого замера в папке программы. Чтение и запись не бросают наружу: файл — удобство,
/// а не условие проверки, и его отсутствие или порча не должны ломать «Проверить сеть».
/// </summary>
public sealed class SessionBaselineStore(string path)
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    /// <summary>Обычное место: та же папка, где лежит журнал запуска программы.</summary>
    public static string Folder => System.IO.Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "CustomTweakByDoxaiz");

    /// <summary>База мелких отправок (стек) и база пинга до сервера игры — разные замеры, разные файлы.</summary>
    public static string SmallWritesPath => System.IO.Path.Combine(Folder, "small-writes-baseline.json");

    public static string GamePingPath => System.IO.Path.Combine(Folder, "game-ping-baseline.json");

    public string Path { get; } = path;

    public SessionBaseline? Load()
    {
        try
        {
            if (!File.Exists(Path))
            {
                return null;
            }

            Stored? stored = JsonSerializer.Deserialize<Stored>(File.ReadAllText(Path));
            if (stored?.Host is null || stored.SamplesMs is null || stored.SamplesMs.Length == 0)
            {
                return null;
            }

            return new SessionBaseline(
                stored.Host,
                stored.Port,
                stored.NagleOff,
                stored.MeasuredAt,
                stored.SamplesMs);
        }
        catch (Exception)
        {
            // Порченый файл — это не повод показывать вчерашние числа за сегодняшние.
            return null;
        }
    }

    public void Save(SessionBaseline baseline)
    {
        try
        {
            string? folder = System.IO.Path.GetDirectoryName(Path);
            if (!string.IsNullOrWhiteSpace(folder))
            {
                Directory.CreateDirectory(folder);
            }

            File.WriteAllText(Path, JsonSerializer.Serialize(
                new Stored(
                    baseline.Host,
                    baseline.Port,
                    baseline.NagleOff,
                    baseline.MeasuredAt,
                    [.. baseline.SamplesMs]),
                JsonOptions));
        }
        catch (Exception)
        {
            // Не записалось — сравнение в следующий раз просто не состоится, и пункт скажет это прямо.
        }
    }

    private sealed record Stored(string? Host, int Port, bool NagleOff, DateTimeOffset MeasuredAt, double[]? SamplesMs);
}
