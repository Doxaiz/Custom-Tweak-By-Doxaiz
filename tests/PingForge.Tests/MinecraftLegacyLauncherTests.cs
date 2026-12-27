using PingForge.Core.Models;
using PingForge.Network;
using PingForge.Orchestration.Realtime;
using Xunit;

namespace PingForge.Tests;

/// <summary>
/// Minecraft из лаунчера (в том числе Legacy Launcher): игра — это <c>javaw.exe</c>, и такое же имя
/// носит любая Java-программа. Порт подтверждает игру только когда сервер на обычном порту; если он
/// на другом, доказательством служит то, что человек видит сам, — заголовок окна «Minecraft 1.20.1».
/// </summary>
public class MinecraftLegacyLauncherTests
{
    private static List<RawConnectionRow> Rows(int port) =>
    [
        new(ConnectionProtocol.Tcp, 6412, "192.168.1.50", 51234, "51.79.12.34", port, "Established"),
        new(ConnectionProtocol.Tcp, 6412, "192.168.1.50", 51235, "142.250.185.78", 443, "Established"),
    ];

    private static GameFlowDetectionReport Detect(int port, string? title)
    {
        var titles = new Dictionary<int, string?> { [6412] = title };

        return new GameFlowDetector().Detect(
            Rows(port),
            new Dictionary<int, string> { [6412] = "javaw.exe" },
            titles);
    }

    [Fact]
    public void Сервер_на_необычном_порту_подтверждается_заголовком_окна()
    {
        // Живой случай из лаунчера: сервер на 30000 — ни порт игры, ни диапазон 25500–25600.
        // Раньше это был «кандидат, а не игра»: заголовок окна это исправляет, и причина названа.
        GameFlowDetectionReport report = Detect(30000, "Minecraft 1.20.1 - Singleplayer");

        DetectedGameFlow flow = Assert.Single(report.Games);
        Assert.Equal("Minecraft (Java)", flow.GameTitleRu);
        Assert.Equal(30000, flow.Flow.RemotePort);
        Assert.Contains("заголовком окна", flow.ReasonRu, StringComparison.Ordinal);
        Assert.Contains("Minecraft 1.20.1", flow.ReasonRu, StringComparison.Ordinal);

        // Признак назван честно: он не «порт», и подменять одно другим нельзя.
        Assert.DoesNotContain("совпал с портом игры", flow.ReasonRu, StringComparison.Ordinal);
    }

    [Fact]
    public void Чужой_заголовок_игру_не_подтверждает()
    {
        // Под javaw.exe идёт и IDE, и сборник модов: чужой заголовок не доказательство.
        GameFlowDetectionReport report = Detect(30000, "IntelliJ IDEA 2024.3");

        Assert.Empty(report.Games);
        UnknownGameCandidate candidate = Assert.Single(report.UnknownCandidates);
        Assert.True(candidate.IsAmbiguousProcess);
        Assert.Contains("не угадываем", candidate.ReasonRu, StringComparison.Ordinal);
    }

    [Fact]
    public void Без_заголовка_поведение_прежнее()
    {
        // Заголовков может не быть вовсе (окно не прочиталось, процесс консольный): тогда решает порт.
        Assert.Empty(Detect(30000, null).Games);

        GameFlowDetectionReport byPort = Detect(25565, null);
        DetectedGameFlow flow = Assert.Single(byPort.Games);
        Assert.Contains("совпал с портом игры", flow.ReasonRu, StringComparison.Ordinal);
    }
}
