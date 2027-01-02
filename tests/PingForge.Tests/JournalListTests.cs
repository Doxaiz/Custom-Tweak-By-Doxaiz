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
    public void Вкладки_журнала_это_переключатели_а_не_TabControl()
    {
        // У TabControl содержимое выбранной вкладки показывает его шаблон (ContentSource="SelectedContent"),
        // и для программы чтения с экрана это содержимое оказывается вне вкладок: дерево обрывается на
        // заголовке «Журнал и возврат» и названиях вкладок. Живой замер подтвердил: 35 элементов, 1 кнопка,
        // 0 строк — при том что на экране кнопки и записи есть. Поэтому содержимое лежит в обычных панелях
        // страницы, а переключатели только показывают нужную.
        string xaml = Journal;

        Assert.DoesNotContain("<TabControl", xaml, StringComparison.Ordinal);
        Assert.DoesNotContain("<TabItem", xaml, StringComparison.Ordinal);
        Assert.Contains("GroupName=\"JournalTabs\"", xaml, StringComparison.Ordinal);
        Assert.Contains("ElementName=TabChanges", xaml, StringComparison.Ordinal);
        Assert.Contains("ElementName=TabSessions", xaml, StringComparison.Ordinal);
    }

    [Fact]
    public void Самопроверка_идёт_тем_же_путём_что_и_человек()
    {
        // Разметка и самопроверка обязаны меняться вместе: иначе проверка ищет TabControl, которого
        // больше нет, и объявляет «нет вкладок» там, где всё на месте. Так уже случилось — сборка
        // покраснела на живой проверке ровно после переделки вкладок.
        string check = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "checked-SelfCheck.cs"));

        Assert.DoesNotContain("FindNamed<TabControl>", check, StringComparison.Ordinal);
        Assert.Contains("FindNamed<RadioButton>(root, \"TabSessions\")", check, StringComparison.Ordinal);
        Assert.Contains("\"SessionsPanel\"", check, StringComparison.Ordinal);
        Assert.DoesNotContain("IsVisible: true", check, StringComparison.Ordinal);
    }

    [Fact]
    public void Пилюля_переключателя_выглядит_как_вкладка()
    {
        // Переключатель обязан выглядеть как соседняя вкладка: иначе «исправление доступности» окажется
        // сменой оформления. Тот же скруглённый контур, тот же триггер выбора.
        //
        // Скругление было «капсулой» (999). Вкладки и фильтры перевели на общую ступень 8: на широкой
        // плашке капсула читалась как овал рядом с прямоугольными карточками. Смысл сторожа от этого
        // не изменился — пилюля и вкладка по-прежнему одной формы, и это проверяется сравнением.
        static string StyleOf(string theme, string marker)
        {
            int start = theme.IndexOf(marker, StringComparison.Ordinal);
            Assert.True(start > 0, $"стиль {marker} не найден — сторож ослеп");
            int end = theme.IndexOf("</Style>", start, StringComparison.Ordinal);
            return theme[start..end];
        }

        string style = StyleOf(Theme, "x:Key=\"TabPill\"");

        Assert.Contains("CornerRadius=\"8\"", style, StringComparison.Ordinal);
        // У вкладки стиль без ключа: ищем по типу.
        Assert.Contains("CornerRadius=\"8\"", StyleOf(Theme, "<Style TargetType=\"TabItem\">"), StringComparison.Ordinal);
        Assert.Contains("Property=\"IsChecked\" Value=\"True\"", style, StringComparison.Ordinal);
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
