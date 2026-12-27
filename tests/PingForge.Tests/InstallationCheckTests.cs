using PingForge.App.ViewModels;
using PingForge.Core.Diagnostics;
using PingForge.Service.Protocol;
using Xunit;

namespace PingForge.Tests;

/// <summary>
/// «Проверить установку» в окне и одна строка о канале в журнале запуска. Оба говорят одно и то же
/// разными путями, поэтому проверяются словами: строка «всё как должно быть» не должна появляться,
/// когда на машине осталась служба прежнего имени, а «не удалось проверить» — не то же, что «нет».
/// </summary>
public class InstallationCheckTests
{
    private static string Temp => Path.GetTempPath().TrimEnd(Path.DirectorySeparatorChar);

    [Fact]
    public void При_порядке_отчёт_говорит_что_всё_как_должно_быть()
    {
        string report = InstallationReport.BuildRu(
            channelName: "CustomTweakByDoxaiz.Engine.v1",
            legacyPipeInUse: false,
            legacyServicePresent: false,
            dataDirectory: Temp,
            databaseExists: true,
            legacyDataDirectory: Path.Combine(Temp, "нет-такой-папки-«PingForge»"),
            legacyDataDirectoryExists: false);

        Assert.Contains("CustomTweakByDoxaiz.Engine.v1", report, StringComparison.Ordinal);
        Assert.Contains("текущее имя", report, StringComparison.Ordinal);
        Assert.Contains("нет (так и должно быть)", report, StringComparison.Ordinal);
        Assert.Contains("всё как должно быть", report, StringComparison.Ordinal);
    }

    [Fact]
    public void Остатки_прошлой_версии_называются_и_требуют_установщика()
    {
        string report = InstallationReport.BuildRu(
            channelName: "PingForge.Engine.v1",
            legacyPipeInUse: true,
            legacyServicePresent: true,
            dataDirectory: Temp,
            databaseExists: false,
            legacyDataDirectory: Path.Combine(Temp, "старая"),
            legacyDataDirectoryExists: true);

        Assert.Contains("прежнее имя", report, StringComparison.Ordinal);
        Assert.Contains("служба прежнего имени осталась", report, StringComparison.Ordinal);
        Assert.Contains("есть что поправить", report, StringComparison.Ordinal);
        Assert.DoesNotContain("всё как должно быть", report, StringComparison.Ordinal);

        // Неизвестное — словом: «не удалось проверить» не должно выглядеть как порядок.
        string unknown = InstallationReport.BuildRu(
            channelName: null,
            legacyPipeInUse: false,
            legacyServicePresent: null,
            dataDirectory: Temp,
            databaseExists: true,
            legacyDataDirectory: Path.Combine(Temp, "старая"),
            legacyDataDirectoryExists: false);

        Assert.Contains("неизвестно", unknown, StringComparison.Ordinal);
        Assert.Contains("не удалось проверить", unknown, StringComparison.Ordinal);
        Assert.Contains("всё как должно быть", unknown, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Журнал_получает_строку_о_канале_один_раз()
    {
        var notes = new List<string>();
        var channel = new FakeEngineChannel { UsesLegacyPipe = true };
        var client = new EngineClient(channel, notes.Add);

        await client.SendAsync(EngineCommandKind.Ping);
        await client.SendAsync(EngineCommandKind.Status);

        // Один раз за запуск: повторять в журнале одно и то же незачем.
        string line = Assert.Single(notes);
        Assert.StartsWith("Канал службы:", line, StringComparison.Ordinal);
        Assert.Contains("прежнему имени", line, StringComparison.Ordinal);
    }
}
