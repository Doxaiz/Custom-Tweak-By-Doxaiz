namespace PingForge.Network;

/// <summary>
/// Небольшой кэш «что мы уже прочитали про процесс». Ключ — не только номер процесса: Windows
/// переиспользует PID сразу после завершения прежнего процесса, а служба живёт днями. Кэш по одному
/// PID означал, что путь первого <c>javaw.exe</c> (или его «прочитать не удалось») достаётся новому
/// клиенту Minecraft с тем же номером — и игра честно не находится, хотя папка запуска у неё правильная.
/// Поэтому в ключ входит время запуска процесса: оно у нового процесса другое.
///
/// Если время запуска прочитать не удалось (процесс системный, закрылся), запись не кэшируется:
/// «не знаю» лучше, чем запомнить чужое.
/// </summary>
/// <typeparam name="TValue">Что кэшируем: путь, имя, командную строку.</typeparam>
public sealed class ProcessFactCache<TValue>
{
    /// <summary>Предел записей: служба работает днями, и кэш не должен расти бесконечно.</summary>
    private const int MaxEntries = 512;

    private readonly Dictionary<(int ProcessId, long Started), TValue?> _entries = new();

    /// <summary>Сколько записей сейчас в кэше — для проверок и диагностики.</summary>
    public int Count
    {
        get
        {
            lock (_entries)
            {
                return _entries.Count;
            }
        }
    }

    /// <summary>
    /// Прочитать из кэша. <paramref name="started"/> = 0 значит «время запуска неизвестно» —
    /// тогда кэш не используется вовсе.
    /// </summary>
    public bool TryGet(int processId, long started, out TValue? value)
    {
        value = default;

        if (started == 0)
        {
            return false;
        }

        lock (_entries)
        {
            return _entries.TryGetValue((processId, started), out value);
        }
    }

    /// <summary>Запомнить прочитанное. Неизвестное время запуска — не запоминаем.</summary>
    public void Set(int processId, long started, TValue? value)
    {
        if (started == 0)
        {
            return;
        }

        lock (_entries)
        {
            if (_entries.Count >= MaxEntries)
            {
                // Простейшая уборка: кэш — подсказка, а не архив. Дороже память, чем повторное чтение.
                _entries.Clear();
            }

            _entries[(processId, started)] = value;
        }
    }
}
