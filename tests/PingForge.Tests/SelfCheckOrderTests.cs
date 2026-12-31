using System;
using System.IO;
using Xunit;

namespace PingForge.Tests;

/// <summary>
/// Порядок шагов самопроверки — контракт, а не вкус. На настоящей Windows живая проверка увидела,
/// что журнал показывает ответ службы через 52236 мс после запуска: служба открывает канал за треть
/// секунды, а до неё в очереди стояли сетевые зонды, которые на машине без интернета висят десятками
/// секунд. Человек читает такую строку как «программа подключается полминуты» — и он прав, потому что
/// окно действительно всё это время не знает, жива ли служба.
/// </summary>
public sealed class SelfCheckOrderTests
{
    private static string SelfCheck()
    {
        string path = Path.Combine(AppContext.BaseDirectory, "checked-SelfCheck.cs");
        Assert.True(File.Exists(path), $"нет копии SelfCheck.cs для проверки: {path}");
        return File.ReadAllText(path);
    }

    private static void Раньше(string earlier, string later)
    {
        string source = SelfCheck();
        int first = source.IndexOf(earlier, StringComparison.Ordinal);
        int second = source.IndexOf(later, StringComparison.Ordinal);
        Assert.True(first >= 0, $"в самопроверке нет шага «{earlier}»");
        Assert.True(second >= 0, $"в самопроверке нет шага «{later}»");
        Assert.True(first < second,
            $"«{earlier}» стоит после «{later}»: связь со службой ждёт чужих зондов и выглядит как полминуты");
    }

    [Fact]
    public void Связь_со_службой_спрашивается_первой()
    {
        Раньше("CheckService(problems);", "CheckCatalog(app, problems);");
    }

    [Fact]
    public void Связь_со_службой_не_ждёт_сетевых_зондов()
    {
        Раньше("CheckService(problems);", "CheckNetworkSelfCheck(app, problems);");
        Раньше("CheckService(problems);", "CheckLiveNetwork(problems);");
        Раньше("CheckService(problems);", "CheckLiveTcpEstats(problems);");
        Раньше("CheckService(problems);", "CheckNicBackend(app, problems);");
        Раньше("CheckService(problems);", "CheckGameRegionsAndDns(app, problems);");
    }

    [Fact]
    public void Связь_со_службой_не_повторяется_второй_раз_в_конце()
    {
        string source = SelfCheck();
        int first = source.IndexOf("CheckService(problems);", StringComparison.Ordinal);
        int second = source.IndexOf("CheckService(problems);", first + 1, StringComparison.Ordinal);
        Assert.True(second < 0, "CheckService вызывается дважды: второй вызов спрячет первый замер и порядок снова поедет");
    }
}
