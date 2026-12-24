using Xunit;

namespace PingForge.Tests;

/// <summary>
/// Правило разметки: то, что человек листает по одной записи, должно быть списком, а не россыпью подписей.
/// </summary>
/// <remarks>
/// У <c>ItemsControl</c> нет элемента автоматизации (`OnCreateAutomationPeer` возвращает null), поэтому
/// его строки для диктора не существуют: он читает подписи внутри, но не знает, что это элементы списка,
/// сколько их и на каком месте человек находится. Человек с программой чтения с экрана ровно так и описал
/// беду: на странице «Журнал» он видит не всё дерево — а снаружи видно 34 элемента и <b>ноль строк</b>
/// при живых данных.
///
/// Разметка поэтому переведена на <c>ListBox</c> с пустым видом строки: у него есть элементы списка,
/// у каждой строки — своё имя (текст записи), а вид строки по-прежнему задаёт карточка внутри.
/// </remarks>
public sealed class JournalListTests
{
    private static string Journal => File.ReadAllText(
        Path.Combine(AppContext.BaseDirectory, "checked-JournalView.xaml"));

    private static string Theme => File.ReadAllText(
        Path.Combine(AppContext.BaseDirectory, "checked-App.xaml"));

    [Fact]
    public void Строки_журнала_это_список_а_не_россыпь_подписей()
    {
        string xaml = Journal;

        Assert.DoesNotContain("ItemsControl ItemsSource=\"{Binding DisplayedRows}\"", xaml, StringComparison.Ordinal);
        Assert.DoesNotContain("ItemsControl ItemsSource=\"{Binding Rows}\"", xaml, StringComparison.Ordinal);
        Assert.Contains("AutomationProperties.Name=\"Записи журнала\"", xaml, StringComparison.Ordinal);
        Assert.Contains("AutomationProperties.Name=\"История сессий\"", xaml, StringComparison.Ordinal);
    }

    [Fact]
    public void Имя_строки_берётся_из_её_же_текста()
    {
        // Диктор читает имя элемента списка, а не набор подписей внутри. Имя строки — сама запись.
        string xaml = Journal;

        Assert.Contains("Property=\"AutomationProperties.Name\" Value=\"{Binding LineRu}\"", xaml, StringComparison.Ordinal);
        Assert.Contains("Property=\"AutomationProperties.Name\" Value=\"{Binding TitleRu}\"", xaml, StringComparison.Ordinal);
    }

    [Fact]
    public void У_списка_есть_своя_тема_без_ключа()
    {
        // Список — системный элемент: без своего шаблона Windows нарисует светлую рамку и полосу
        // прокрутки внутри страницы, которая уже в прокрутке. Сторож UiThemeTests ловит это по всей
        // разметке, а этот тест объясняет, почему тема появилась именно у списка.
        string theme = Theme;

        Assert.Contains("<Style TargetType=\"ListBox\">", theme, StringComparison.Ordinal);
        Assert.Contains("<ItemsPresenter />", theme, StringComparison.Ordinal);
    }

    [Fact]
    public void Строка_списка_не_несёт_рамки_и_подсветки()
    {
        // Строки журнала не выбирают — их читают. Значит у элемента списка не должно быть ни рамки
        // выделения, ни фокуса: иначе клавиша Tab ходит по сорока строкам вместо органов управления.
        int start = Theme.IndexOf("x:Key=\"PlainRow\"", StringComparison.Ordinal);
        Assert.True(start > 0, "стиль строки списка не найден — сторож ослеп");
        int end = Theme.IndexOf("</Style>", start, StringComparison.Ordinal);
        Assert.True(end > start, "стиль строки списка не закрылся — сторож ослеп");
        string style = Theme[start..end];

        Assert.Contains("Property=\"Focusable\" Value=\"False\"", style, StringComparison.Ordinal);
        Assert.Contains("<ContentPresenter />", style, StringComparison.Ordinal);
        Assert.DoesNotContain("IsSelected", style, StringComparison.Ordinal);
    }
}
