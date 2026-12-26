using PingForge.App.ViewModels;
using PingForge.Core.Diagnostics;
using Xunit;

namespace PingForge.Tests;

/// <summary>
/// Строка «каким именем окно и служба нашли друг друга». Её читают первой, когда «программа не видит
/// службу», поэтому проверяются слова: имя названо, прежний случай назван прямо и с лекарством,
/// а выдумывать имя вместо неизвестного программа не должна.
/// </summary>
public class ChannelNoteTests
{
    [Fact]
    public void Прежнее_имя_канала_называется_вместе_с_лекарством()
    {
        string legacy = ChannelNote.BuildRu("PingForge.Engine.v1", legacyPipe: true);

        Assert.Contains("прежнему имени", legacy, StringComparison.Ordinal);
        Assert.Contains("PingForge.Engine.v1", legacy, StringComparison.Ordinal);
        Assert.Contains("установщик", legacy, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("прошлой версии", legacy, StringComparison.Ordinal);
    }

    [Fact]
    public void Текущее_имя_канала_называется_без_тревоги()
    {
        string current = ChannelNote.BuildRu("CustomTweakByDoxaiz.Engine.v1", legacyPipe: false);

        Assert.Contains("CustomTweakByDoxaiz.Engine.v1", current, StringComparison.Ordinal);
        Assert.DoesNotContain("прежнему имени", current, StringComparison.Ordinal);
        Assert.DoesNotContain("установщик", current, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Неизвестное_имя_не_выдумывается_и_пакет_поддержки_его_называет()
    {
        // Имени нет — значит и называть нечего: «неизвестно» честнее правдоподобной выдумки.
        Assert.Contains("неизвестно", ChannelNote.BuildRu(null, legacyPipe: false), StringComparison.Ordinal);
        Assert.Contains("неизвестно", ChannelNote.BuildRu("   ", legacyPipe: true), StringComparison.Ordinal);

        // Пакет поддержки отвечает на тот же вопрос файлом «Имена и пути»: человеку не нужно искать
        // в списке служб, как называется его служба.
        string identity = SupportPackageFactory.DescribeIdentity();
        Assert.Contains(PingForge.Core.ProductIdentity.ServiceName, identity, StringComparison.Ordinal);
        Assert.Contains(PingForge.Core.ProductIdentity.PipeName, identity, StringComparison.Ordinal);
        Assert.Contains(PingForge.Core.ProductIdentity.LegacyServiceName, identity, StringComparison.Ordinal);
        Assert.Contains(SupportPackageFactory.DataDirectory, identity, StringComparison.Ordinal);

        // И честно говорит про прежнюю папку: «ещё есть» — это подсказка, а не приговор.
        Assert.Contains("Прежняя папка данных", identity, StringComparison.Ordinal);
        bool legacyFolderExists = System.IO.Directory.Exists(PingForge.Core.ProductIdentity.LegacyDataDirectory);
        Assert.Contains(legacyFolderExists ? "ещё есть" : "уже нет", identity, StringComparison.Ordinal);
    }
}
