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

    private static GameFlowDetectionReport Detect(
        int port, string? title, string? path = null, string? commandLine = null)
    {
        var titles = new Dictionary<int, string?> { [6412] = title };
        var paths = path is null ? null : new Dictionary<int, string?> { [6412] = path };
        var lines = commandLine is null ? null : new Dictionary<int, string?> { [6412] = commandLine };

        return new GameFlowDetector().Detect(
            Rows(port),
            new Dictionary<int, string> { [6412] = "javaw.exe" },
            titles,
            paths,
            lines);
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
    public void Папка_лаунчера_подтверждает_игру_без_заголовка()
    {
        // Служба работает в системной сессии и чужих окон не видит: заголовок ей недоступен, зато путь
        // файла читается всегда. Папка .minecraft говорит, чей это клиент, — и игра называется.
        GameFlowDetectionReport report = Detect(
            30000,
            null,
            @"C:\Users\Doxaiz\AppData\Roaming\.minecraft\runtime\java-runtime-gamma\bin\javaw.exe");

        DetectedGameFlow flow = Assert.Single(report.Games);
        Assert.Equal("Minecraft (Java)", flow.GameTitleRu);

        // Сервер, а не авторизация: в тех же строках есть HTTPS на 443 к Mojang, и маршрут в него
        // ушёл бы мимо игры. Выбор проверяется числом, а не намерением.
        Assert.Equal(30000, flow.Flow.RemotePort);
        Assert.Contains("папкой запуска", flow.ReasonRu, StringComparison.Ordinal);

        // Доказательство названо своим именем: «порт совпал» здесь было бы неправдой.
        Assert.DoesNotContain("совпал с портом игры", flow.ReasonRu, StringComparison.Ordinal);
    }

    [Fact]
    public void Чужая_папка_игру_не_подтверждает()
    {
        // Под javaw.exe идёт IDE: путь говорит правду и в другую сторону — игру не называем.
        GameFlowDetectionReport report = Detect(
            30000,
            null,
            @"C:\Program Files\JetBrains\IntelliJ IDEA\jbr\bin\javaw.exe");

        Assert.Empty(report.Games);
        UnknownGameCandidate candidate = Assert.Single(report.UnknownCandidates);
        Assert.True(candidate.IsAmbiguousProcess);
    }

    [Fact]
    public void Системная_Java_подтверждается_командной_строкой()
    {
        // Самая частая беда лаунчеров: клиент запускается системной Java, файл лежит в
        // «C:\Program Files\Java\…» — ни имя, ни папка игру не выдают. Правду говорит командная
        // строка: класс запуска клиента и папка игры.
        GameFlowDetectionReport report = Detect(
            30000,
            null,
            @"C:\Program Files\Java\jre1.8.0_411\bin\javaw.exe",
            "\"C:\\Program Files\\Java\\jre1.8.0_411\\bin\\javaw.exe\" -Xmx2G " +
            "-Djava.library.path=C:\\Users\\Doxaiz\\AppData\\Roaming\\.minecraft\\versions\\1.20.1 " +
            "net.minecraft.client.main.Main --gameDir C:\\Users\\Doxaiz\\AppData\\Roaming\\.minecraft");

        DetectedGameFlow flow = Assert.Single(report.Games);
        Assert.Equal("Minecraft (Java)", flow.GameTitleRu);
        Assert.Equal(30000, flow.Flow.RemotePort);
        Assert.Contains("командной строкой", flow.ReasonRu, StringComparison.Ordinal);
        Assert.DoesNotContain("совпал с портом игры", flow.ReasonRu, StringComparison.Ordinal);
    }

    [Fact]
    public void Чужая_командная_строка_игру_не_подтверждает()
    {
        // Тот же javaw.exe, но запущен как чужая программа: «java» в строке ничего не доказывает.
        GameFlowDetectionReport report = Detect(
            30000,
            null,
            @"C:\Program Files\Java\jre1.8.0_411\bin\javaw.exe",
            "javaw.exe -jar C:\\Tools\\mytool.jar --server 10.0.0.5");

        Assert.Empty(report.Games);
        UnknownGameCandidate candidate = Assert.Single(report.UnknownCandidates);
        Assert.True(candidate.IsAmbiguousProcess);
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
