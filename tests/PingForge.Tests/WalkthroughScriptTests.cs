using Xunit;

namespace PingForge.Tests;

/// <summary>
/// Ручная проверка «как человек» видна только на живой Windows, и её ошибки возвращаются молча.
/// Так и случилось в круге 57: скрипт «нажимал» подпись внутри пункта меню, раздел не менялся, а
/// прогон падал с «process completed with exit code 1». Поэтому правила проверки держим тестами:
///   • пункт меню — только тот элемент, который умеет нажиматься;
///   • каждый отказ называет себя латинской меткой, иначе в аннотации прогона нет диагноза;
///   • «раздел открыт» подтверждает сама программа записью в своём журнале;
///   • если подтверждение пришло самопроверкой, а не кликом, это прямо сказано в выводе шага.
/// </summary>
public sealed class WalkthroughScriptTests
{
    private static readonly string[] MenuSections =
        ["Игры", "Твики", "Журнал", "Настройки", "О программе", "Оптимизация"];

    private static string Script => File.ReadAllText(
        Path.Combine(AppContext.BaseDirectory, "checked-ui-walkthrough.ps1"));

    private static string Workflow => File.ReadAllText(
        Path.Combine(AppContext.BaseDirectory, "checked-ui-walkthrough-workflow.yml"));

    [Fact]
    public void Пункты_меню_ищутся_только_нажимаемыми_элементами()
    {
        string[] lines = Script.Split('\n');
        foreach (string line in lines)
        {
            if (!line.Contains("Find-ByName $mainWindow", StringComparison.Ordinal))
            {
                continue;
            }

            foreach (string section in MenuSections)
            {
                bool byCaption = line.Contains($"'{section}'", StringComparison.Ordinal);
                Assert.False(
                    byCaption,
                    $"Пункт меню ищется по подписи: «{line.Trim()}». Та же подпись есть у текста внутри пункта, и нажатие уходит в пустоту — нужен Find-Nav.");
            }
        }

        Assert.Contains("function Find-Nav", Script, StringComparison.Ordinal);
        Assert.Contains("InvokePattern", Script, StringComparison.Ordinal);
    }

    [Fact]
    public void Каждый_отказ_называет_себя_меткой()
    {
        string[] lines = Script.Split('\n');
        var silent = new List<string>();
        for (int i = 0; i < lines.Length; i++)
        {
            if (!lines[i].TrimStart().StartsWith("throw ", StringComparison.Ordinal) &&
                !lines[i].TrimStart().StartsWith("throw\"", StringComparison.Ordinal))
            {
                continue;
            }

            bool labelled = false;
            for (int back = Math.Max(0, i - 6); back < i; back++)
            {
                if (lines[back].Contains("::error title=", StringComparison.Ordinal))
                {
                    labelled = true;
                    break;
                }
            }

            if (!labelled)
            {
                silent.Add($"строка {i + 1}: {lines[i].Trim()}");
            }
        }

        Assert.True(
            silent.Count == 0,
            "Отказы без метки (в аннотации прогона не будет диагноза):\n" + string.Join('\n', silent));
    }

    [Fact]
    public void Раздел_считается_открытым_по_записи_самой_программы()
    {
        Assert.Contains("Get-ShownSectionFromLog", Script, StringComparison.Ordinal);
        Assert.Contains("Wait-ShownSection", Script, StringComparison.Ordinal);
        Assert.Contains("показан раздел", Script, StringComparison.Ordinal);

        // Запись в журнале — не то же самое, что видимый раздел: если запись есть, а признака на
        // экране нет, отказ так и называется, а не «не открылся» и не «всё хорошо».
        Assert.Contains("nav_applied_but_content_missing", Script, StringComparison.Ordinal);
    }

    [Fact]
    public void Подтверждение_самопроверкой_названо_своим_именем()
    {
        Assert.Contains("--self-check", Script, StringComparison.Ordinal);
        Assert.Contains("подтвердила самопроверка программы", Script, StringComparison.Ordinal);
        Assert.Contains("UI Automation", Script, StringComparison.Ordinal);
    }

    [Fact]
    public void Живые_проверки_не_красят_зелёный_прогон_красным()
    {
        // Три красные аннотации висели на зелёном прогоне: «--route-measure exit=2», «--realtime exit=2»,
        // «--apply-hold exit=2». Проверки эти коды приняли и записали доказательство, а стенограмма
        // успела покрасить их раньше. Красить вправе только Note-Failure — он ставит вердикт.
        string live = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "checked-c7-live-checks.ps1"));
        foreach (string name in new[] { "function Run-Smoke(", "function Run-SmokeCapture(" })
        {
            int start = live.IndexOf(name, StringComparison.Ordinal);
            Assert.True(start >= 0, $"{name} не найден — сторож ослеп");
            int end = live.IndexOf("\n}", start, StringComparison.Ordinal);
            Assert.True(end > start, $"Тело {name} не закрылось — сторож ослеп");
            string body = live[start..end];

            Assert.DoesNotContain("'error'", body, StringComparison.Ordinal);
            Assert.Contains("Ann 'notice'", body, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void Наблюдение_не_становится_предупреждением()
    {
        // Предупреждение на зелёном прогоне — шум, если оно не называет, что исправить. Так висело
        // «Minecraft: игра и адрес названы, но способ замера не назван вовсе»: предмет проверки был
        // назван, чисел не было вовсе, и называть источник было нечему. Вердикт ставит список $failures,
        // а наблюдение остаётся наблюдением — иначе зелёный прогон выглядит подозрительным без причины.
        //
        // Законные предупреждения остаются: «наружу не пустили — эта часть пропущена, а не зачтена» это
        // и есть предупреждение, потому что прогон неполный.
        string games = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "checked-games-live-checks.ps1"));

        Assert.DoesNotContain("способ замера не назван", games, StringComparison.Ordinal);
        Assert.Contains("чисел нет (эмулятор молчит)", games, StringComparison.Ordinal);
        Assert.Contains("число дали пробы", games, StringComparison.Ordinal);
        Assert.Contains("наружу на порт 25565 не пустили", games, StringComparison.Ordinal);
    }

    [Fact]
    public void Поиск_по_окну_идёт_по_шагам_а_не_одним_запросом()
    {
        // FindFirst и FindAll по всему поддереву имеют бюджет и кончаются молча: на живой странице
        // «Журнал» они возвращали 34 элемента вместо 1423 — без строк, без кнопок и без вкладок.
        // Отсюда были «раздел не подтвердился снаружи» и «строк 0» при живых данных. Поиск обязан
        // идти по одному шагу (TreeWalker), тогда бюджет не при чём.
        Assert.Contains("function Find-Node(", Script, StringComparison.Ordinal);
        Assert.Contains("TreeWalker]::ControlViewWalker", Script, StringComparison.Ordinal);
        Assert.DoesNotContain("TreeWalker]::RawViewWalker", Script, StringComparison.Ordinal);
        Assert.DoesNotContain("FindFirst([System.Windows.Automation.TreeScope]::Descendants", Script, StringComparison.Ordinal);
    }

    [Fact]
    public void Вкладка_сессий_признаёт_и_пустую_историю_и_записи()
    {
        // Честных ответов три: история пуста, служба не отвечает, записи есть и названы числом.
        // Признавались только первые два — и вкладка с настоящими записями объявлялась «молчащей»
        // ровно потому, что она работала.
        Assert.Contains("История сессий пуста", Script, StringComparison.Ordinal);
        Assert.Contains("$sessionsHasRows", Script, StringComparison.Ordinal);
        Assert.Contains("сессий\\D{0,6}[1-9]", Script, StringComparison.Ordinal);
    }

    [Fact]
    public void Разделители_в_скрипте_остаются_комментариями()
    {
        // Так уже случилось дважды: правка по якорю разрезала строку-комментарий «# ── Н. Шаг ────»
        // и оставляла огрызок без решётки. Скрипт падал целиком ещё до первого шага, а снаружи
        // это выглядело как «аннотация unknown» — то есть без диагноза и через семнадцать минут.
        var broken = new List<string>();
        string[] lines = Script.Split('\n');
        for (int i = 0; i < lines.Length; i++)
        {
            int dash = lines[i].IndexOf('─', StringComparison.Ordinal);
            if (dash < 0)
            {
                continue;
            }

            // Разделитель законен в двух местах: в комментарии (# перед ним) и в строке («Say '── Шаг'»).
            // Всё остальное — огрызок разрезанной строки, и скрипт не разберётся целиком.
            string before = lines[i][..dash];
            bool commented = before.Contains('#', StringComparison.Ordinal);
            bool inText = before.Contains('\'', StringComparison.Ordinal) ||
                          before.Contains('"', StringComparison.Ordinal);
            if (!commented && !inText)
            {
                broken.Add($"строка {i + 1}: {lines[i].Trim()}");
            }
        }

        Assert.True(
            broken.Count == 0,
            "Строка с разделителем не является комментарием — скрипт не разберётся:\n" + string.Join('\n', broken));
    }

    [Fact]
    public void Хвосты_журналов_не_красят_зелёный_прогон_красным()
    {
        // Цвет аннотации — обещание. Пока хвосты журналов печатались уровнем error, зелёный прогон
        // висел с красными строками, и красный перестал что-либо значить.
        string build = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "checked-build.yml"));
        int tail = build.IndexOf("function Show-Tail", StringComparison.Ordinal);
        Assert.True(tail > 0, "в сборке нет Show-Tail — проверь, не переименовали ли диагностику");

        int tailEnd = build.IndexOf("$state = @()", tail, StringComparison.Ordinal);
        Assert.True(tailEnd > tail, "не нашёл конец функции Show-Tail");

        string function = build[tail..tailEnd];
        Assert.Contains("::notice", function, StringComparison.Ordinal);
        Assert.DoesNotContain("::error", function, StringComparison.Ordinal);
        Assert.DoesNotContain("::warning", function, StringComparison.Ordinal);
    }

    [Fact]
    public void Ручная_проверка_запускается_не_только_руками()
    {
        // Проверка, которую запускают только по кнопке, стареет молча: расхождение с окном живёт,
        // пока кто-нибудь не вспомнит. Расписание в неделю — это и есть «не забыли».
        Assert.Contains("workflow_dispatch", Workflow, StringComparison.Ordinal);
        Assert.Contains("schedule:", Workflow, StringComparison.Ordinal);
        Assert.Contains("cron:", Workflow, StringComparison.Ordinal);
    }

    [Fact]
    public void Карта_экрана_уходит_в_pull_request()
    {
        // Картинку из песочницы не открыть, а «посмотри, как выглядит окно» — требование человека.
        // Поэтому сборка пересказывает окно текстом: карта яркости и элементы с координатами.
        // Тест держит три вещи, без которых канала не станет: карту собирают, кладут в файл
        // и отправляют комментарием именно в pull request.
        string workflow = File.ReadAllText(
            Path.Combine(AppContext.BaseDirectory, "checked-build.yml"));

        Assert.Contains("Add-ScreenMap", workflow, StringComparison.Ordinal);
        Assert.Contains("test-results/layout-map.md", workflow, StringComparison.Ordinal);
        Assert.Contains("<!-- layout-map -->", workflow, StringComparison.Ordinal);
        Assert.Contains("github.event_name == 'pull_request'", workflow, StringComparison.Ordinal);

        // Начало координат окна лежит в своих переменных. Во втором прогоне карта брала $rect,
        // который к тому времени переписал замер вёрстки, и четыре раздела уехали на (26, 672) —
        // в подвал окна. Карта это и показала: Y у всех элементов отрицательные.
        Assert.Contains("$winLeft", workflow, StringComparison.Ordinal);
        Assert.Contains("Add-ScreenMap $file $section[0] $root $winLeft $winTop", workflow, StringComparison.Ordinal);
        Assert.DoesNotContain("$rect = $t.Current.BoundingRectangle", workflow, StringComparison.Ordinal);
        Assert.Contains("Координаты не от окна", workflow, StringComparison.Ordinal);
    }

    [Fact]
    public void Мастер_первого_запуска_закрывается_до_снимка()
    {
        // Первый прогон карты показал шесть одинаковых картинок: поверх окна стоял мастер
        // «Добро пожаловать», и каждый снимок был им, а не разделом. Снимок обязан снимать
        // программу, а не приветствие, — поэтому мастер закрывается кнопкой «Позже» до съёмки.
        string workflow = File.ReadAllText(
            Path.Combine(AppContext.BaseDirectory, "checked-build.yml"));

        Assert.Contains("мастер первого запуска", workflow, StringComparison.Ordinal);
        Assert.Contains("Позже", workflow, StringComparison.Ordinal);
        Assert.Contains("Снимки совпали байт в байт", workflow, StringComparison.Ordinal);

        int wizard = workflow.IndexOf("мастер первого запуска", StringComparison.Ordinal);
        int firstShot = workflow.IndexOf("Add-ScreenMap $shot", StringComparison.Ordinal);
        Assert.True(wizard < firstShot, "мастер закрывается раньше первого снимка");
    }

    [Fact]
    public void Заголовок_окна_тёмный_как_и_интерфейс()
    {
        // Заголовок рисует Windows, и в светлой теме он выходил белой полосой над тёмным окном.
        // Просим систему нарисовать его тёмным; отказ системы ничего не ломает.
        string chrome = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "checked-WindowChrome.cs"));
        Assert.Contains("DwmSetWindowAttribute", chrome, StringComparison.Ordinal);
        Assert.Contains("dwmapi.dll", chrome, StringComparison.Ordinal);

        string window = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "checked-MainWindow.xaml.cs"));
        Assert.Contains("WindowChrome.UseDarkTitleBar(this)", window, StringComparison.Ordinal);
    }
}
