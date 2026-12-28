using PingForge.Core.Models;
using PingForge.Network;
using PingForge.Orchestration.Realtime;
using Xunit;

namespace PingForge.Tests;

/// <summary>
/// Все игры каталога, а не только Minecraft: у каждой игры есть процесс, по которому её узнают.
/// Проверка дешёвая и потому частая: новую игру добавили, а имя процесса написали так, что оно
/// не совпадает с тем, что приходит из системы, — здесь это видно сразу, а не через месяц
/// в жалобе «игра не находится».
///
/// Живая проверка на Windows гоняет то же самое настоящими процессами; этот тест держит перечень
/// в порядке между прогонами и работает на любой машине.
/// </summary>
public class CatalogGamesDetectedTests
{
    [Fact]
    public void Каждая_игра_каталога_называется_по_своему_процессу()
    {
        var misses = new List<string>();
        int games = 0;

        foreach (KnownGame game in GameProcessCatalog.DefaultGames)
        {
            games++;

            // Игре, которой нужен именно её порт (Minecraft на Java), даём её порт: иначе она честно
            // не называется. Остальным хватает любого рабочего порта — их узнают по имени процесса.
            int port = game.RequiresPortMatch && game.PortHints is { Count: > 0 } hints
                ? hints[0]
                : 30000;

            var rows = new List<RawConnectionRow>
            {
                new(ConnectionProtocol.Tcp, 4242, "192.168.1.50", 50000, "51.79.12.34", port, "Established"),
            };

            GameFlowDetectionReport report = new GameFlowDetector().Detect(
                rows,
                new Dictionary<int, string> { [4242] = game.ProcessName });

            if (!report.Games.Any(found => found.GameTitleRu == game.TitleRu))
            {
                misses.Add($"{game.TitleRu} ({game.ProcessName}, порт {port}): названо игр {report.Games.Count}, " +
                    $"кандидатов {report.UnknownCandidates.Count}");
            }
        }

        Assert.True(games >= 20, $"в каталоге всего {games} игр — похоже, перечень сломан");
        Assert.True(misses.Count == 0, "Не названы по своему процессу: " + string.Join("; ", misses));
    }
}
