using System.Text.RegularExpressions;
using Xunit;

namespace PingForge.Tests;

/// <summary>
/// Оформление как система: один ряд скруглений на всё окно, тень только у главной карточки,
/// ни одной «рамки в рамке».
/// </summary>
/// <remarks>
/// Повод — взгляд на окно: плашки-капсулы стояли у статусов, у фильтров, у вкладок журнала и у
/// навигации, а рядом лежали прямоугольные карточки. На широкой плашке скругление «в половину
/// высоты» читается как овал: рамка спорит с сеткой карточек, и окно выглядит собранным из разных
/// интерфейсов. То же с логотипом: картинка со своей плиткой стояла внутри плашки с другим радиусом —
/// две рамки вплотную.
///
/// Сторож держит решение в числах, а не в памяти: капсула разрешена ровно одна и только у
/// переключателя (это дорожка, по ней едет кружок), скругления берутся из одного ряда, тени нет
/// у каждой карточки.
/// </remarks>
public sealed class DesignSystemTests
{
    /// <summary>Ряд скруглений. Каждое число здесь — ступень, а не случайность.</summary>
    private static readonly int[] AllowedRadii = [2, 3, 5, 6, 8, 10, 14, 16, 18, 999];

    private static readonly string[] Views =
    [
        "App.xaml", "MainWindow.xaml", "SplashWindow.xaml",
        "OptimizeView.xaml", "GamesView.xaml", "TweaksView.xaml",
        "JournalView.xaml", "SettingsView.xaml", "AboutView.xaml", "OnboardingView.xaml",
    ];

    private static string ReadChecked(string name)
    {
        string path = Path.Combine(AppContext.BaseDirectory, "checked-" + name);
        Assert.True(File.Exists(path), $"нет копии {name} для проверки: {path} (копируется из PingForge.Tests.csproj)");
        return File.ReadAllText(path);
    }

    /// <summary>Текст одного стиля темы: от объявления до закрывающего <c>&lt;/Style&gt;</c>.</summary>
    /// <param name="marker">Чем стиль опознаётся: <c>x:Key="Pill"</c> или <c>TargetType="TabItem"</c>.</param>
    private static string Style(string theme, string marker)
    {
        int start = theme.IndexOf(marker, StringComparison.Ordinal);
        Assert.True(start > 0, $"в теме нет стиля по метке {marker} — сторож ослеп");
        int end = theme.IndexOf("</Style>", start, StringComparison.Ordinal);
        Assert.True(end > start, $"у стиля {marker} не нашёлся конец");
        return theme[start..end];
    }

    private static string Keyed(string theme, string key) => Style(theme, $"x:Key=\"{key}\"");
    private static string Typed(string theme, string type) => Style(theme, $"<Style TargetType=\"{type}\">");

    /// <summary>
    /// Скругление внутри стиля: у плашки это <c>&lt;Setter Property="CornerRadius" Value="8" /&gt;</c>,
    /// у чипа — атрибут рамки в шаблоне. Обе формы означают одно и то же, и обе считаются.
    /// </summary>
    private static int RadiusOf(string block)
    {
        Match inline = Regex.Match(block, "CornerRadius=\"([0-9]+)\"");
        if (inline.Success)
        {
            return int.Parse(inline.Groups[1].Value);
        }

        Match setter = Regex.Match(block, "<Setter Property=\"CornerRadius\" Value=\"([0-9]+)\"");
        Assert.True(setter.Success, "в стиле нет скругления — сторожу нечего проверять");
        return int.Parse(setter.Groups[1].Value);
    }

    [Fact]
    public void Капсула_осталась_только_у_переключателя()
    {
        string theme = ReadChecked("App.xaml");

        // Капсула — это 999: скругление в половину высоты. Такое имеет смысл только у дорожки
        // переключателя, где по ней едет кружок.
        MatchCollection capsules = Regex.Matches(theme, "CornerRadius=\"999\"");
        Assert.True(capsules.Count == 1, $"капсул в теме {capsules.Count}, а разрешена одна — у переключателя");

        string toggle = Keyed(theme, "ToggleSwitch");
        Assert.Contains("CornerRadius=\"999\"", toggle, StringComparison.Ordinal);
    }

    [Fact]
    public void Скругления_берутся_из_одного_ряда()
    {
        var wrong = new List<string>();

        foreach (string view in Views)
        {
            string xaml = ReadChecked(view);
            foreach (Match match in Regex.Matches(xaml, "CornerRadius=\"([0-9]+)\""))
            {
                int radius = int.Parse(match.Groups[1].Value);
                if (!AllowedRadii.Contains(radius))
                {
                    wrong.Add($"{view}: {radius}");
                }
            }
        }

        Assert.True(
            wrong.Count == 0,
            "скругление вне ряда — добавьте ступень в App.xaml (и в этот список) или возьмите соседнюю: " +
            string.Join(", ", wrong));
    }

    [Fact]
    public void Логотип_без_второй_рамки()
    {
        // У картинки логотипа своя плитка со скруглением и градиентной кромкой. Плашка вокруг давала
        // «рамку в рамке»: два разных радиуса вплотную друг к другу.
        string window = ReadChecked("MainWindow.xaml");
        string splash = ReadChecked("SplashWindow.xaml");

        Assert.Contains("Source=\"{StaticResource LogoImage}\"", window, StringComparison.Ordinal);
        Assert.Contains("Source=\"{StaticResource LogoImage}\"", splash, StringComparison.Ordinal);

        Assert.DoesNotContain("Background=\"{StaticResource Badge}\"", window, StringComparison.Ordinal);
        Assert.DoesNotContain("Background=\"#0A1626\"", splash, StringComparison.Ordinal);
    }

    [Fact]
    public void Тень_только_у_главной_карточки()
    {
        string theme = ReadChecked("App.xaml");

        // Восемь размытых теней подряд на экране дают мутные края и лишнюю работу видеокарте.
        // Разрешены две: тень главной карточки и подсветка главной кнопки при наведении.
        Assert.Equal(2, Regex.Matches(theme, "DropShadowEffect").Count);

        string card = Keyed(theme, "Card");
        Assert.DoesNotContain("Effect", card, StringComparison.Ordinal);
        Assert.Contains("Effect", Keyed(theme, "HeroCard"), StringComparison.Ordinal);
    }

    [Fact]
    public void Фильтры_вкладки_и_плашки_одного_скругления()
    {
        // Раньше это были капсулы — каждая по отдельности «красивая», вместе — овалы вперемешку
        // с прямоугольными карточками. Теперь у всех ступень 8: одна форма на весь интерфейс.
        string theme = ReadChecked("App.xaml");

        foreach (string key in new[] { "Pill", "Chip", "ChipToggle", "TabPill" })
        {
            Assert.Equal(8, RadiusOf(Keyed(theme, key)));
        }

        // У вкладки стиль без ключа — она ищется по типу. Форма у неё та же, что у пилюли журнала.
        Assert.Equal(8, RadiusOf(Typed(theme, "TabItem")));
    }
}
