using System;
using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;
using Xunit;

namespace PingForge.Tests;

/// <summary>
/// Краткость как проверяемый контракт. Человек открыл окно и сказал: «слишком много лишнего текста,
/// сделай кратко и понятно». Вкус проверить нельзя, а вот длину видимой строки — можно: всё, что длиннее
/// двух строк на экране, обязано жить в подсказке (<c>ToolTip</c>), а не в лицо человеку.
///
/// Проверка нарочно считает только <c>Text="литерал"</c>: привязки и подсказки не считаются — у них своя
/// работа. Текст никуда не удаляется, он просто переезжает в подсказку, и это тоже проверяется: если
/// подробности исчезли совсем, сторож краснеет.
/// </summary>
public sealed class TextBrevityTests
{
    /// <summary>Предел видимой строки. Две строки по 60 знаков — это уже три строки на экране 1180.</summary>
    private const int Limit = 118;

    private static readonly Regex VisibleText = new("\\bText=\"([^\"{][^\"]*)\"", RegexOptions.Compiled);

    private static string ReadChecked(string name)
    {
        string path = Path.Combine(AppContext.BaseDirectory, name);
        Assert.True(File.Exists(path), $"нет копии {name} для проверки: {path}");
        return File.ReadAllText(path);
    }

    private static void Проверить(string fileName)
    {
        string source = ReadChecked(fileName);
        var longOnes = new List<string>();
        foreach (Match match in VisibleText.Matches(source))
        {
            string text = match.Groups[1].Value;
            if (text.Length > Limit)
            {
                longOnes.Add($"{text.Length} знаков: {text}");
            }
        }

        Assert.True(longOnes.Count == 0,
            $"{fileName}: длинный текст в лицо человеку ({longOnes.Count}). Такой текст живёт в ToolTip:\n"
            + string.Join("\n", longOnes));
    }

    /// <summary>
    /// Все страницы, которые видит человек. «Везде» в просьбе значило именно это: длинные абзацы
    /// были не только на главном экране — в «О программе» их набиралось восемь, и страница
    /// выглядела как справка, а не как ответ на вопрос «что это за программа».
    /// </summary>
    public static TheoryData<string> Страницы => new()
    {
        "checked-MainWindow.xaml",
        "checked-OptimizeView.xaml",
        "checked-TweaksView.xaml",
        "checked-GamesView.xaml",
        "checked-JournalView.xaml",
        "checked-SettingsView.xaml",
        "checked-AboutView.xaml",
        "checked-OnboardingView.xaml",
    };

    [Theory]
    [MemberData(nameof(Страницы))]
    public void Видимые_строки_короткие_на_каждой_странице(string fileName)
    {
        Проверить(fileName);
    }

    [Fact]
    public void Подробности_не_удалены_а_переехали_в_подсказку()
    {
        string source = ReadChecked("checked-OptimizeView.xaml");
        Assert.Contains("матчмейкер", source, StringComparison.Ordinal);
        Assert.Contains("bufferbloat", source, StringComparison.Ordinal);
        Assert.Contains("Из 47 твиков", source, StringComparison.Ordinal);
        Assert.Contains("ToolTip=", source, StringComparison.Ordinal);
    }

    [Fact]
    public void Почему_пинг_не_снизился_остался_заголовком()
    {
        // Заголовок карточки — не украшение: он отвечает на самый частый вопрос после нажатия кнопки.
        Assert.Contains("Пинг не снизился — почему", ReadChecked("checked-OptimizeView.xaml"), StringComparison.Ordinal);
    }
}
