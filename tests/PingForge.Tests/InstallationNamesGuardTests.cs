using Xunit;

namespace PingForge.Tests;

/// <summary>
/// Самопроверка на живой Windows называет канал и отвечает, осталась ли на машине служба прежнего
/// имени. Проверки в сборке читают эти строки из журнала — и их легко потерять при правке: убрали
/// строку в самопроверке, а требование осталось, и шаг краснеет без объяснения.
///
/// Поэтому сторож держит обе стороны: самопроверка обязана эти строки писать, а сборка — требовать.
/// </summary>
public sealed class InstallationNamesGuardTests
{
    private static string SelfCheck => File.ReadAllText(
        Path.Combine(AppContext.BaseDirectory, "checked-SelfCheck.cs"));

    private static string Workflow => File.ReadAllText(
        Path.Combine(AppContext.BaseDirectory, "checked-build.yml"));

    [Fact]
    public void Самопроверка_называет_канал_и_след_прошлой_службы_а_сборка_этого_требует()
    {
        // Сторона программы: строки пишутся, и прежнее имя берётся из одного места, а не вписано.
        Assert.Contains("КАНАЛ: {channel.PipeName}", SelfCheck, StringComparison.Ordinal);
        Assert.Contains("СЛУЖБА ПРЕЖНЕГО ИМЕНИ:", SelfCheck, StringComparison.Ordinal);
        Assert.Contains("ProductIdentity.LegacyServiceName", SelfCheck, StringComparison.Ordinal);

        // Сторона сборки: требование есть, и это требование — про отсутствие, а не про наличие.
        Assert.Contains("КАНАЛ: CustomTweakByDoxaiz.Engine", Workflow, StringComparison.Ordinal);
        Assert.Contains("СЛУЖБА ПРЕЖНЕГО ИМЕНИ: не найдена", Workflow, StringComparison.Ordinal);

        // И проверка не может молча согласиться на «не удалось проверить»: такое сообщение отличается
        // от «не найдена», поэтому требование не выполнится само собой.
        Assert.Contains("не удалось проверить", SelfCheck, StringComparison.Ordinal);
    }
}
