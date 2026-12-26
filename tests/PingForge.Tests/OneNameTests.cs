using System.Text.RegularExpressions;
using Xunit;

namespace PingForge.Tests;

/// <summary>
/// Одна программа, одно имя наружу: служба, её каналы и папка данных называются именем программы.
/// </summary>
/// <remarks>
/// Раньше наружные имена несли техническое `PingForge`, и это объясняли словами «переименование даёт
/// человеку ноль пользы». Слова были верны только наполовину: в списке служб и в проводнике человек
/// видел чужое имя. Имена переименованы, данные при обновлении переносятся, а `PingForge` остался
/// ровно там, где его не видно: имена сборок и пространства имён.
///
/// Эти тесты держат три вещи: наружу одно имя, переезд с прежних имён описан и не теряет данные,
/// и в разметке окна чужого имени нет.
/// </remarks>
public sealed class OneNameTests
{
    private const string ProductName = "Custom Tweak By Doxaiz";

    [Fact]
    public void README_называет_имена_программы()
    {
        string readme = Read("checked-README.md");

        Assert.Contains($"Программа одна — **{ProductName}**", readme, StringComparison.Ordinal);
        Assert.Contains(@"%ProgramData%\CustomTweakByDoxaiz", readme, StringComparison.Ordinal);
        Assert.Contains(@"\\.\pipe\CustomTweakByDoxaiz.Engine.v1", readme, StringComparison.Ordinal);
        Assert.Contains($"{ProductName} — служба", readme, StringComparison.Ordinal);

        // Переезд назван словами, а не подразумевается: иначе обновление выглядит как потеря данных.
        Assert.Contains("Переезд с прежних имён", readme, StringComparison.Ordinal);
        Assert.Contains("переносят", readme, StringComparison.Ordinal);

        // Прежнее объяснение («имя осталось техническим») больше не правда — и не должно вернуться.
        Assert.DoesNotContain($"Имя **PingForge** осталось техническим", readme, StringComparison.Ordinal);
        Assert.DoesNotContain("отложено осознанно", readme, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("checked-README.md")]
    [InlineData("checked-architecture.md")]
    public void В_документах_нет_второй_программы(string file)
    {
        string text = Read(file);

        foreach (string claim in new[] { "PingForge Lite", "PingForge Pro" })
        {
            Assert.DoesNotContain(claim, text, StringComparison.Ordinal);
        }

        Assert.Contains(ProductName, text, StringComparison.Ordinal);
    }

    [Fact]
    public void Архитектура_объясняет_переезд_имён()
    {
        string architecture = Read("checked-architecture.md");

        Assert.Contains("### Одно имя", architecture, StringComparison.Ordinal);
        Assert.Contains("ProductIdentity", architecture, StringComparison.Ordinal);
        Assert.Contains("переносится", architecture, StringComparison.Ordinal);
        Assert.Contains("`PingForge.Core`", architecture, StringComparison.Ordinal);
    }

    [Fact]
    public void Справка_службы_называет_себя_частью_программы()
    {
        string service = Read("checked-ServiceProgram.cs");

        Assert.Contains($"{ProductName} — служба программы.", service, StringComparison.Ordinal);
        Assert.Contains("Отдельной программы нет", service, StringComparison.Ordinal);
        Assert.Contains("Прежнее имя PingForge осталось только для переезда", service, StringComparison.Ordinal);
        Assert.DoesNotContain("служба PingForge", service, StringComparison.Ordinal);
    }

    [Fact]
    public void Видимое_имя_службы_это_имя_программы()
    {
        string installer = Read("checked-install-service.ps1");

        Assert.Contains($"$displayName = '{ProductName} — служба'", installer, StringComparison.Ordinal);
        Assert.Contains("[string]$ServiceName = 'CustomTweakByDoxaiz'", installer, StringComparison.Ordinal);
        Assert.DoesNotContain("[string]$ServiceName = 'PingForge'", installer, StringComparison.Ordinal);

        // Служба прежнего имени обязана сниматься при установке: иначе в списке служб будет две.
        Assert.Contains("$legacyName = 'PingForge'", installer, StringComparison.Ordinal);
        Assert.Contains("Stop-Service -Name $legacyName", installer, StringComparison.Ordinal);
    }

    [Fact]
    public void В_окне_нет_второго_имени()
    {
        string[] windows = Directory.GetFiles(AppContext.BaseDirectory, "checked-*.xaml");
        Assert.NotEmpty(windows);

        foreach (string path in windows)
        {
            // Комментарии в разметке человек не видит: `PingForge.Analysis` в пояснении — это имя слоя,
            // а не надпись в окне. Правило — про видимый текст, поэтому комментарии вырезаются заранее,
            // а переводы строк внутри них остаются: иначе номер строки в сообщении уедет.
            string text = Regex.Replace(
                File.ReadAllText(path),
                "<!--.*?-->",
                match => new string('\n', match.Value.Count(c => c == '\n')),
                RegexOptions.Singleline);
            string[] lines = text.Split('\n');
            for (int i = 0; i < lines.Length; i++)
            {
                if (!lines[i].Contains("PingForge", StringComparison.Ordinal))
                {
                    continue;
                }

                // В разметке «PingForge» живёт только в имени класса: заголовок, подписи и тексты — не его.
                bool isClassName = lines[i].Contains("x:Class", StringComparison.Ordinal)
                    || lines[i].Contains("clr-namespace", StringComparison.Ordinal);
                Assert.True(isClassName, $"{Path.GetFileName(path)}:{i + 1}: имя программы просочилось в разметку: {lines[i].Trim()}");
            }

            Assert.DoesNotMatch(new Regex(@"\bLite\b"), string.Join('\n', lines));
        }
    }

    private static string Read(string name)
    {
        string path = Path.Combine(AppContext.BaseDirectory, name);
        Assert.True(File.Exists(path), $"нет копии {name} для проверки: {path}");
        return File.ReadAllText(path);
    }
}
