using PingForge.App.ViewModels;
using Xunit;

namespace PingForge.Tests;

/// <summary>
/// Служба прежнего имени: окно обновили, а службу — нет. Окно обязано сказать об этом человеку,
/// а не только записать в журнал запуска. Иначе на машине молча живут две версии, и «установщик
/// ничего не сделал» выглядит как поломка.
/// </summary>
public class LegacyServiceNoticeTests
{
    [Fact]
    public async Task Окно_говорит_что_служба_осталась_от_прошлой_версии()
    {
        var channel = new FakeEngineChannel { UsesLegacyPipe = true };
        var main = new MainViewModel(new EngineClient(channel), new FakeDialogs());

        await main.RefreshStatusCommand.ExecuteAsync();

        Assert.True(main.IsNoticeVisible, "служба прошлой версии — повод сказать, а не промолчать");
        Assert.Equal("Служба прежней версии", main.NoticeTitleRu);
        Assert.Contains("установщик", main.NoticeRu, StringComparison.OrdinalIgnoreCase);
        Assert.True(main.NoticeIsWarning, "это предупреждение, а не отказ: команды работают");

        // Один раз за запуск: закрыл — и окно больше не дёргает.
        main.DismissNoticeCommand.Execute(null);
        await main.RefreshStatusCommand.ExecuteAsync();
        Assert.False(main.IsNoticeVisible);
    }

    [Fact]
    public async Task Когда_служба_новая_окно_молчит()
    {
        var channel = new FakeEngineChannel();
        var main = new MainViewModel(new EngineClient(channel), new FakeDialogs());

        await main.RefreshStatusCommand.ExecuteAsync();

        Assert.False(main.IsNoticeVisible, "о переходе на прежнее имя говорят только когда он был");
    }
}
