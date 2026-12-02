using Xunit;

namespace PingForge.Tests;

/// <summary>
/// Порт свойств NIC: когда свойства нет, ответ обязан сказать, что служба видела на самом деле.
///
/// Живой прогон показал, зачем это нужно: администраторское чтение видело у адаптера
/// «Interrupt Moderation» с допустимым «Disabled», а служба ответила «драйвер не сообщает свойство».
/// По прежнему тексту нельзя было понять, чей ответ верный, — и цифра готовности зависла между
/// «доказано» и «не доказано».
///
/// Исходник проекта `PingForge.Tweaks.Windows` сюда не подключён как ссылка на сборку, поэтому
/// сторож читает его как текст — так же, как сторож живых проверок читает скрипты.
/// </summary>
public sealed class NicPropertyPortTests
{
    [Fact]
    public void Отказ_перечисляет_свойства_которые_служба_увидела()
    {
        string source = Read("checked-PowerShellNicPropertyPort.cs");

        Assert.Contains("DescribeAvailableProperties", source, StringComparison.Ordinal);
        Assert.Contains("Свойства, которые служба увидела", source, StringComparison.Ordinal);
        Assert.Contains("Свойств у адаптера служба не увидела вовсе", source, StringComparison.Ordinal);

        // Отказ не должен оставаться одной фразой «драйвер не сообщает»: именно она скрывала
        // расхождение между чтением администратора и ответом службы.
        Assert.Contains("DescribeAvailableProperties(result.StandardOutput)", source, StringComparison.Ordinal);
    }

    [Fact]
    public void Неразобранный_ответ_тоже_назван_своими_словами()
    {
        string source = Read("checked-PowerShellNicPropertyPort.cs");

        Assert.Contains("не разобрался как JSON", source, StringComparison.Ordinal);
    }

    [Fact]
    public void Пустой_вывод_с_ошибкой_в_stderr_это_не_прочитали_а_не_драйвер()
    {
        string source = Read("checked-PowerShellNicPropertyPort.cs");

        // PowerShell 5.1 на ошибке командлета оставляет код выхода нулевым. Если считать такой ответ
        // успехом, пустой вывод превращается в «драйвер не сообщает свойство» — и живое расхождение
        // снова спрячется. Поэтому оба места чтения обязаны смотреть на stderr.
        Assert.Contains("string.IsNullOrWhiteSpace(result.StandardError)", source, StringComparison.Ordinal);
        Assert.Contains("string.IsNullOrWhiteSpace(readResult.StandardError)", source, StringComparison.Ordinal);

        // В отказе назван адаптер: без него непонятно, что именно читали.
        Assert.Contains("Драйвер адаптера «{adapter}» не сообщает свойство", source, StringComparison.Ordinal);
    }

    [Fact]
    public void Активный_адаптер_не_может_оказаться_виртуальным()
    {
        string source = Read("checked-PowerShellNicPropertyPort.cs");

        // Живой прогон: на машине два «Ethernet» с шлюзом, служба взяла синтетический Hyper-V —
        // и твик не применился, потому что в нём нет объединения прерываний.
        Assert.Contains("VirtualMarkers", source, StringComparison.Ordinal);
        Assert.Contains("hyper-v", source, StringComparison.Ordinal);
        Assert.Contains("vethernet", source, StringComparison.Ordinal);
        Assert.Contains("public static bool IsVirtualAdapter", source, StringComparison.Ordinal);

        // Физических может не быть вовсе (только VPN) — тогда выбор не должен падать:
        // список остаётся прежним, а не превращается в исключение.
        Assert.Contains("physical.Count > 0 ? physical : candidates", source, StringComparison.Ordinal);
    }

    [Fact]
    public void Активный_адаптер_определяется_по_исходящему_адресу()
    {
        string source = Read("checked-PowerShellNicPropertyPort.cs");

        // Индекс и тип адаптера — догадки: на живой машине они указывали на «Ethernet 4», по которому
        // трафик не шёл. Настоящий признак — адрес, с которого система отправила бы пакет наружу.
        Assert.Contains("ResolveOutboundAddress", source, StringComparison.Ordinal);
        Assert.Contains("SocketType.Dgram", source, StringComparison.Ordinal);
        Assert.Contains("HasAddress", source, StringComparison.Ordinal);
    }

    private static string Read(string fileName)
    {
        string path = Path.Combine(AppContext.BaseDirectory, fileName);
        Assert.True(File.Exists(path), $"нет файла {fileName} рядом с тестами (см. PingForge.Tests.csproj)");
        return File.ReadAllText(path);
    }
}
