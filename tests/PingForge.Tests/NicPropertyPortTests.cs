using PingForge.Core.Abstractions;
using PingForge.Core.Models;
using PingForge.Tweaks.Windows;
using Xunit;

namespace PingForge.Tests;

/// <summary>
/// Порт свойств NIC: когда свойства нет, ответ обязан сказать, что служба видела на самом деле.
///
/// Живой прогон показал, зачем это нужно: администраторское чтение видело у адаптера
/// «Interrupt Moderation» с допустимым «Disabled», а служба ответила «драйвер не сообщает свойство».
/// По прежнему тексту нельзя было понять, чей ответ верный, — и цифра готовности зависла между
/// «доказано» и «не доказано».
/// </summary>
public sealed class NicPropertyPortTests
{
    [Fact]
    public async Task Свойства_нет_ответ_перечисляет_что_служба_увидела()
    {
        var port = new PowerShellNicPropertyPort(new FakeCommandPort
        {
            Handler = (_, _) => CommandResult.Ok(
                "[{\"RegistryKeyword\":\"*Rss\",\"DisplayName\":\"Receive Side Scaling\","
                + "\"DisplayValue\":\"Enabled\",\"ValidDisplayValues\":[\"Disabled\",\"Enabled\"]}]"),
        });

        NicPropertySnapshot snapshot = await port.ReadAsync(
            new TweakTarget("NIC Ethernet", "{GUID-A}", "Ethernet 5"),
            "Interrupt Moderation");

        Assert.False(snapshot.Exists);
        Assert.Contains("Receive Side Scaling", snapshot.SupportReasonRu, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Пустой_ответ_говорит_что_свойств_не_видно_вовсе()
    {
        var port = new PowerShellNicPropertyPort(new FakeCommandPort
        {
            Handler = (_, _) => CommandResult.Ok(string.Empty),
        });

        NicPropertySnapshot snapshot = await port.ReadAsync(
            new TweakTarget("NIC Ethernet", "{GUID-A}", "Ethernet 5"),
            "Interrupt Moderation");

        Assert.False(snapshot.Exists);
        Assert.Contains("не разобрался как JSON", snapshot.SupportReasonRu, StringComparison.Ordinal);
    }
}
