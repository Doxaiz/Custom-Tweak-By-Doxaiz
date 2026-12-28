using PingForge.Network;
using Xunit;

namespace PingForge.Tests;

/// <summary>
/// Кэш «что мы прочитали про процесс» держится на паре «PID + время запуска», а не на одном PID.
/// Windows переиспользует номера процессов, а служба живёт днями: без времени запуска путь прежнего
/// <c>javaw.exe</c> (или его «прочитать не удалось») достаётся новому клиенту Minecraft с тем же
/// номером — и игра перестаёт находиться без всякой причины.
/// </summary>
public class ProcessFactCacheTests
{
    [Fact]
    public void Новый_процесс_с_тем_же_номером_не_получает_чужой_путь()
    {
        var cache = new ProcessFactCache<string>();
        cache.Set(6412, started: 100, @"C:\Tools\javaw.exe");

        Assert.True(cache.TryGet(6412, 100, out string? same));
        Assert.Equal(@"C:\Tools\javaw.exe", same);

        // Тот же номер, но процесс запущен позже: запомненное принадлежит прежнему процессу.
        Assert.False(cache.TryGet(6412, 200, out string? stale));
        Assert.Null(stale);
    }

    [Fact]
    public void Без_времени_запуска_кэш_не_запоминает_ничего()
    {
        // Время прочитать не удалось — «не знаю» честнее запомненного чужого. Ни чтения, ни записи.
        var cache = new ProcessFactCache<string>();
        cache.Set(1234, started: 0, "что-то");

        Assert.False(cache.TryGet(1234, 0, out string? value));
        Assert.Null(value);
        Assert.Equal(0, cache.Count);
    }
}
