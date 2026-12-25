using System;
using System.IO;

namespace PingForge.Core;

/// <summary>
/// Имена, которые видит человек: служба в списке служб, её каналы и папка данных.
///
/// Раньше здесь стояло техническое имя `PingForge`, оставшееся от первых версий, и его объясняли
/// словами: «наружу программа одна». Слова держались, но человек в списке служб видел чужое имя,
/// а в проводнике — чужую папку. Теперь наружные имена называются именем программы, а прежние
/// остались только для переезда: служба и папка данных переносятся, канал нового имени
/// по-прежнему понимает старый клиент.
///
/// Что переименовано и что нет:
///   • служба — <see cref="ServiceName"/> (было `PingForge`);
///   • папка данных — <see cref="DataFolderName"/> (было `PingForge`);
///   • каналы — <see cref="PipeName"/> и <see cref="ReadOnlyPipeName"/> (было `PingForge.Engine.*`);
///   • имена сборок и пространства имён (`PingForge.Core`, `PingForge.Service`, …) остались:
///     их человек не видит, а переименование — это смена всех ссылок в решении без пользы.
/// </summary>
public static class ProductIdentity
{
    /// <summary>Имя службы: по нему её находят `sc`, `Get-Service` и скрипты установки.</summary>
    public const string ServiceName = "CustomTweakByDoxaiz";

    /// <summary>Видимое имя службы — то, что человек читает в списке служб.</summary>
    public const string ServiceDisplayNameRu = "Custom Tweak By Doxaiz — служба";

    /// <summary>Имя папки данных внутри <c>%ProgramData%</c>.</summary>
    public const string DataFolderName = "CustomTweakByDoxaiz";

    /// <summary>Основной канал: команды, меняющие Windows. Версия в имени — чтобы старый клиент не спорил с новой службой.</summary>
    public const string PipeName = "CustomTweakByDoxaiz.Engine.v1";

    /// <summary>Канал только для чтения: состояние, журнал и откат своих изменений.</summary>
    public const string ReadOnlyPipeName = "CustomTweakByDoxaiz.Engine.ReadOnly.v1";

    /// <summary>Имя файла базы внутри папки данных. Осталось прежним: к данным это не относится, а лишний переезд — лишний риск.</summary>
    public const string DatabaseFileName = "pingforge.db";

    // ── Прежние имена: нужны только для переезда ────────────────────────────────────────────
    /// <summary>Как называлась служба до переименования. Её снимают при установке новой версии.</summary>
    public const string LegacyServiceName = "PingForge";

    /// <summary>Как называлась папка данных до переименования. Её содержимое переносится.</summary>
    public const string LegacyDataFolderName = "PingForge";

    /// <summary>Прежнее имя основного канала — отвечает служба, установленная до переименования.</summary>
    public const string LegacyPipeName = "PingForge.Engine.v1";

    /// <summary>Прежнее имя канала только для чтения.</summary>
    public const string LegacyReadOnlyPipeName = "PingForge.Engine.ReadOnly.v1";

    /// <summary>Каталог общих данных Windows (<c>%ProgramData%</c>).</summary>
    public static string ProgramDataDirectory =>
        Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);

    /// <summary>Папка данных программы: журнал изменений, база, настройки, снапшоты.</summary>
    public static string DataDirectory => Path.Combine(ProgramDataDirectory, DataFolderName);

    /// <summary>Прежняя папка данных. После переезда её не должно остаться; нужна, чтобы найти данные при обновлении.</summary>
    public static string LegacyDataDirectory => Path.Combine(ProgramDataDirectory, LegacyDataFolderName);

    /// <summary>
    /// Каталог данных с переездом из прежнего имени. Вызывается теми, кто первым трогает данные
    /// (служба и окно), и повторный вызов ничего не делает: каталог уже на месте.
    /// </summary>
    /// <param name="note">Куда сказать о переезде: журнал службы или окна. Молча не переезжаем — это данные человека.</param>
    public static string EnsureDataDirectory(Action<string>? note = null)
        => EnsureDataDirectory(DataDirectory, LegacyDataDirectory, note);

    /// <summary>
    /// Переезд каталога данных: прежний переименовывается на месте, а если занят (служба ещё работает
    /// или файл открыт) — копируется, и прежний остаётся как есть. Удалять чужие данные «на всякий
    /// случай» нельзя: журнал изменений и снапшоты — единственный путь к откату.
    /// </summary>
    public static string EnsureDataDirectory(string target, string legacy, Action<string>? note = null)
    {
        if (Directory.Exists(target))
        {
            return target;
        }

        if (Directory.Exists(legacy))
        {
            try
            {
                Directory.Move(legacy, target);
                note?.Invoke($"Каталог данных переименован: {legacy} → {target}");
                return target;
            }
            catch (Exception move) when (move is IOException or UnauthorizedAccessException)
            {
                CopyDirectory(legacy, target);
                note?.Invoke($"Каталог данных скопирован из {legacy}: перенести на месте не удалось ({move.Message}); прежний оставлен");
                return target;
            }
        }

        Directory.CreateDirectory(target);
        return target;
    }

    private static void CopyDirectory(string source, string target)
    {
        Directory.CreateDirectory(target);

        foreach (string file in Directory.GetFiles(source))
        {
            string destination = Path.Combine(target, Path.GetFileName(file));
            if (!File.Exists(destination))
            {
                File.Copy(file, destination);
            }
        }

        foreach (string folder in Directory.GetDirectories(source))
        {
            CopyDirectory(folder, Path.Combine(target, Path.GetFileName(folder)));
        }
    }
}
