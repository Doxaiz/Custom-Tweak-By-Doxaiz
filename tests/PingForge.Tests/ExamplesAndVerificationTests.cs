using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using Xunit;

namespace PingForge.Tests;

/// <summary>
/// Примеры и разные способы проверки.
///
/// Повод: у проекта уже были проверки (витрина, макет, каталог), но все они жили в одном стиле
/// и с общим кодом. Если ошибка сидит в самих проверках, они подтвердят её и ничего не заметят.
/// Поэтому появились: документ с примерами на каждый твик (docs/ПРИМЕРЫ.md), его отдельная
/// проверка (tools/check_examples.js), независимая матрица методов (tools/verify_all.py) и режим
/// «проверка проверок» (--selftest), который подкладывает испорченный файл и требует, чтобы метод
/// покраснел.
///
/// Эти тесты держат три вещи: примеры покрывают весь каталог, обе реализации сверки остаются
/// независимыми, а режим самопроверки не исчезает.
/// </summary>
public sealed class ExamplesAndVerificationTests
{
    /// <summary>
    /// Корень репозитория. Искать по Directory.Build.props нельзя: в этом прогоне сборка
    /// кладётся в D:\a\_temp\art (--artifacts-path), то есть вне репозитория. Поэтому ищем
    /// по двум файлам, которые есть только в репозитории и только вместе: документ с примерами
    /// и матрица проверок.
    /// </summary>
    private static string RepoRoot()
    {
        var starts = new[]
        {
            AppContext.BaseDirectory,
            Environment.GetEnvironmentVariable("GITHUB_WORKSPACE"),
            Directory.GetCurrentDirectory(),
        };
        foreach (string? start in starts)
        {
            if (string.IsNullOrEmpty(start) || !Directory.Exists(start)) continue;
            for (string? dir = start; !string.IsNullOrEmpty(dir); dir = Path.GetDirectoryName(dir))
            {
                if (File.Exists(Path.Combine(dir, "docs", "ПРИМЕРЫ.md")) &&
                    File.Exists(Path.Combine(dir, "tools", "verify_all.py")))
                {
                    return dir;
                }
                if (Path.GetPathRoot(dir) == dir) break;
            }
        }
        throw new Xunit.Sdk.XunitException(
            $"не нашёл корень репозитория ни от {AppContext.BaseDirectory}, ни от GITHUB_WORKSPACE, ни от {Directory.GetCurrentDirectory()}");
    }

    private static (string Examples, JsonElement Catalog) Load()
    {
        string root = RepoRoot();
        string examples = Path.Combine(root, "docs", "ПРИМЕРЫ.md");
        string catalog = Path.Combine(root, "docs", "catalog.json");
        Assert.True(File.Exists(examples), $"нет документа с примерами: {examples}");
        Assert.True(File.Exists(catalog), $"нет каталога: {catalog}");
        using var doc = JsonDocument.Parse(File.ReadAllText(catalog));
        return (File.ReadAllText(examples), doc.RootElement.Clone());
    }

    [Fact]
    public void Примеры_покрывают_весь_каталог_и_называют_своё_число()
    {
        var (examples, catalog) = Load();
        var codes = catalog.GetProperty("tweaks").EnumerateArray()
            .Select(t => t.GetProperty("code").GetString()!)
            .ToList();
        int tweaks = catalog.GetProperty("tweakCount").GetInt32();
        int presets = catalog.GetProperty("presets").GetArrayLength();

        Assert.Equal(tweaks, codes.Count);
        Assert.Equal(tweaks, codes.Distinct().Count());

        var missing = codes.Where(code => !examples.Contains($"`{code}`", StringComparison.Ordinal)).ToList();
        Assert.True(missing.Count == 0, $"нет примера для: {string.Join(", ", missing.Take(5))}");

        // Нумерация разделов идёт подряд: на пример ссылаются номером в переписке и в отчётах.
        var numbers = Regex.Matches(examples, @"^### Пример (\d+)\.", RegexOptions.Multiline)
            .Select(m => int.Parse(m.Groups[1].Value))
            .ToList();
        Assert.True(numbers.Count > tweaks + presets,
            $"разделов {numbers.Count}, а твиков и пресетов вместе {tweaks + presets}");
        Assert.Equal(Enumerable.Range(1, numbers.Count), numbers);
    }

    [Fact]
    public void Сверка_примеров_читает_каталог_и_исходник_проверки()
    {
        string root = RepoRoot();
        string checker = File.ReadAllText(Path.Combine(root, "tools", "check_examples.js"));
        string renderer = File.ReadAllText(Path.Combine(root, "tools", "render_examples.py"));

        // Проверка обязана брать значения из каталога, а не из собственных констант.
        Assert.Contains("catalog.json", checker, StringComparison.Ordinal);
        Assert.Contains("recommendedRawValue", checker, StringComparison.Ordinal);
        Assert.Contains("resourceLocator", checker, StringComparison.Ordinal);

        // Числа замеров сверяются с кодом самой проверки — иначе пример живёт отдельной жизнью.
        Assert.Contains("c7-live-checks.ps1", checker, StringComparison.Ordinal);
        Assert.Contains("0.975", checker, StringComparison.Ordinal);

        // Документ собирается из каталога, а не пишется руками.
        Assert.Contains("catalog.json", renderer, StringComparison.Ordinal);
        Assert.Contains("recommendedRawValue", renderer, StringComparison.Ordinal);
    }

    [Fact]
    public void Предполётная_проверка_покрывает_все_типы_файлов()
    {
        string root = RepoRoot();
        string preflight = File.ReadAllText(Path.Combine(root, "tools", "preflight.py"));

        // Проверка «для себя»: она ловит сломанный файл до того, как его отправили на сборку.
        // Значит, она обязана знать все типы файлов, которые проект правит руками.
        Assert.Contains("def p1_python", preflight, StringComparison.Ordinal);
        Assert.Contains("node --check", preflight, StringComparison.Ordinal);
        Assert.Contains("def p3_json", preflight, StringComparison.Ordinal);
        Assert.Contains("def p4_xaml", preflight, StringComparison.Ordinal);
        Assert.Contains("def p5_csharp", preflight, StringComparison.Ordinal);
        Assert.Contains("def p6_powershell", preflight, StringComparison.Ordinal);
        Assert.Contains("def p7_workflow", preflight, StringComparison.Ordinal);
        Assert.Contains("def p8_doc_links", preflight, StringComparison.Ordinal);
        Assert.Contains("def p9_markers", preflight, StringComparison.Ordinal);

        // И обязана уметь падать на подделке: иначе это не проверка, а пожелание.
        Assert.Contains("--selftest", preflight, StringComparison.Ordinal);
        Assert.Contains("НЕ ПОЙМАЛА", preflight, StringComparison.Ordinal);
    }

    [Fact]
    public void Предполётная_ловит_имена_несовместимые_с_Windows()
    {
        string preflight = File.ReadAllText(Path.Combine(RepoRoot(), "tools", "preflight.py"));

        // Класс ошибок, который на Linux-копии не виден вообще: два файла, различающиеся только
        // регистром, лежат рядом — а на Windows один затирает другой, и сборка падает не там,
        // где причина. Проверка обязана знать обе беды: регистр и запрещённые символы.
        Assert.Contains("def windows_name_problems", preflight, StringComparison.Ordinal);
        Assert.Contains("различаются только регистром", preflight, StringComparison.Ordinal);
        Assert.Contains("WINDOWS_RESERVED", preflight, StringComparison.Ordinal);
        Assert.Contains("WINDOWS_BAD_CHARS", preflight, StringComparison.Ordinal);
        Assert.Contains("\"P10\"", preflight, StringComparison.Ordinal);
    }

    [Fact]
    public void Проверка_витрины_смотрит_на_названия_и_цвета()
    {
        // Обе проверки появились после того, как нашлось: страница с подменённым названием твика
        // и с цветом мимо темы проходила проверку витрины с результатом «89 пройдено». Ловил это
        // только независимый метод в tools/verify_all.py — то есть при поломке самой проверки
        // страницу не проверил бы никто.
        string checker = File.ReadAllText(Path.Combine(RepoRoot(), "tools", "check_app_site.js"));

        Assert.Contains("названия всех карточек взяты из каталога", checker, StringComparison.Ordinal);
        Assert.Contains("catalog.tweaks.map(t => t.titleRu)", checker, StringComparison.Ordinal);
        Assert.Contains("в разметке нет цветов мимо темы", checker, StringComparison.Ordinal);
        Assert.Contains("tokenColors", checker, StringComparison.Ordinal);
    }

    [Fact]
    public void Проверки_берут_числа_у_каталога()
    {
        // «cards.length === 47» выглядит как проверка, но это утверждение о каталоге, сделанное
        // мимо каталога: после правки каталога оно врёт или падает с чужим сообщением.
        // tools/preflight.py (P16) запрещает такие копии; здесь — независимая сверка того же.
        string root = RepoRoot();
        using var catalog = JsonDocument.Parse(File.ReadAllText(Path.Combine(root, "docs", "catalog.json")));
        var forbidden = new List<int>
        {
            catalog.RootElement.GetProperty("tweakCount").GetInt32(),
            catalog.RootElement.GetProperty("routes").GetProperty("gameCount").GetInt32(),
            catalog.RootElement.GetProperty("verdicts").GetProperty("recommendCount").GetInt32(),
        }.Where(value => value > 10).ToList();
        Assert.NotEmpty(forbidden);

        var files = Directory.GetFiles(Path.Combine(root, "tools"), "*.js")
            .Concat(Directory.GetFiles(Path.Combine(root, "tools"), "*.py"))
            .Where(path => Path.GetFileName(path).StartsWith("check_", StringComparison.Ordinal)
                           || Path.GetFileName(path).StartsWith("render_", StringComparison.Ordinal)
                           || Path.GetFileName(path).StartsWith("browser_", StringComparison.Ordinal));

        var found = new List<string>();
        foreach (string file in files)
        {
            foreach (Match match in Regex.Matches(File.ReadAllText(file), "(?:===|==|>=|<=|>|<)\\s*(\\d+)\\b"))
            {
                int value = int.Parse(match.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture);
                if (forbidden.Contains(value)) found.Add($"{Path.GetFileName(file)}: {value}");
            }
        }

        Assert.True(found.Count == 0, "числа каталога вписаны копией: " + string.Join(", ", found));
    }

    [Fact]
    public void Проверка_не_соглашается_с_пустым_файлом()
    {
        // Проверка, которая на пустом документе говорит «проблем 0», проверяет саму себя,
        // а не документ. Такую смерть не видно: шаг в сборке остаётся, зелёный, и не смотрит
        // ни на что. tools/preflight.py (P15) требует от каждой проверки отказа от пустоты.
        string preflight = File.ReadAllText(Path.Combine(RepoRoot(), "tools", "preflight.py"));

        Assert.Contains("def p15_blank_input", preflight, StringComparison.Ordinal);
        Assert.Contains("def blank_verdict", preflight, StringComparison.Ordinal);
        foreach (string checker in new[] { "check_app_site.js", "check_ui_preview.js", "check_examples.js" })
        {
            Assert.Contains(checker, preflight, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void Каждый_инструмент_кто_то_запускает()
    {
        // Инструмент, который никто не запускает, — это проверка, которой не существует.
        // Нашлось живьём: tools/browser_check_site.js — 276 строк настоящей проверки меню
        // в настоящем браузере — не вызывался ниоткуда и ничего не проверял.
        string root = RepoRoot();
        string toolsDir = Path.Combine(root, "tools");
        var tools = Directory.GetFiles(toolsDir)
            .Where(path => path.EndsWith(".py", StringComparison.Ordinal)
                           || path.EndsWith(".js", StringComparison.Ordinal))
            .OrderBy(path => path, StringComparer.Ordinal)
            .ToList();
        Assert.NotEmpty(tools);

        var automation = new List<string>
        {
            File.ReadAllText(Path.Combine(root, ".github", "workflows", "build.yml")),
        };
        automation.AddRange(Directory.GetFiles(Path.Combine(root, "scripts"), "*.ps1", SearchOption.AllDirectories)
            .Select(File.ReadAllText));
        automation.AddRange(tools
            .Where(path => Path.GetFileName(path) != "preflight.py")
            .Select(File.ReadAllText));

        var orphans = new List<string>();
        foreach (string tool in tools)
        {
            string name = Path.GetFileName(tool);
            bool used = automation.Any(text => text.Contains(name, StringComparison.Ordinal));
            bool manual = File.ReadAllText(tool).Contains("Запуск вручную", StringComparison.Ordinal);
            if (!used && !manual) orphans.Add(name);
        }

        Assert.True(orphans.Count == 0,
            "инструменты, которые никто не запускает и которые не помечены ручными: " + string.Join(", ", orphans));
    }

    [Fact]
    public void Числа_карточек_в_README_не_выдуманы()
    {
        // Число проверок страниц знает только сами проверки — их сверяет P13 в tools/preflight.py.
        // А число карточек считается прямо здесь, из каталога: README обещает «все 47 карточек»,
        // и это обязано быть правдой, а не однажды верным воспоминанием.
        string root = RepoRoot();
        string readme = File.ReadAllText(Path.Combine(root, "README.md"));
        string catalogText = File.ReadAllText(Path.Combine(root, "docs", "catalog.json"));
        using var catalog = JsonDocument.Parse(catalogText);
        int actual = catalog.RootElement.GetProperty("tweaks").GetArrayLength();

        var claimed = Regex.Matches(readme, "(\\d+)\\s+карточ")
            .Select(match => int.Parse(match.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture))
            .ToList();

        Assert.NotEmpty(claimed);
        Assert.True(claimed.All(number => number == actual),
            "README называет не то число карточек: " + string.Join(", ", claimed) + ", а в каталоге " + actual);

        string preflight = File.ReadAllText(Path.Combine(root, "tools", "preflight.py"));
        Assert.Contains("def p13_doc_numbers", preflight, StringComparison.Ordinal);
    }

    [Fact]
    public void Якоря_в_витрине_ведут_на_существующие_разделы()
    {
        string root = RepoRoot();
        string preview = File.ReadAllText(Path.Combine(root, "docs", "pingforge-ui-preview.html"));

        // Своя сверка тех же якорей, но другим кодом: витрина ссылается на себя десятки раз,
        // и переименованный раздел снаружи выглядит как «кнопка не нажимается».
        var ids = Regex.Matches(preview, "\\bid=\"([^\"]+)\"")
            .Select(match => match.Groups[1].Value)
            .ToHashSet(StringComparer.Ordinal);
        var links = Regex.Matches(preview, "href=\"#([^\"]+)\"")
            .Select(match => match.Groups[1].Value)
            .Distinct(StringComparer.Ordinal)
            .ToList();

        Assert.NotEmpty(links);
        var broken = links.Where(link => !ids.Contains(link)).ToList();
        Assert.True(broken.Count == 0, "ссылки в никуда: " + string.Join(", ", broken));
    }

    [Fact]
    public void Все_проекты_попадают_в_решение()
    {
        string root = RepoRoot();

        // Своя сверка, не через tools/preflight.py: если проверка и продукт ошибаются одинаково,
        // они подтвердят друг друга. Здесь решение читается как XML независимо.
        string solutionPath = Path.Combine(root, "PingForge.slnx");
        var document = System.Xml.Linq.XDocument.Load(solutionPath);
        var inSolution = document.Descendants("Project")
            .Select(element => (string?)element.Attribute("Path"))
            .Where(path => !string.IsNullOrWhiteSpace(path))
            .Select(path => path!.Replace('\\', '/'))
            .OrderBy(path => path, StringComparer.Ordinal)
            .ToList();

        var real = new[] { "src", "tests", "tools" }
            .SelectMany(folder => Directory.GetFiles(Path.Combine(root, folder), "*.csproj", SearchOption.AllDirectories))
            .Select(path => Path.GetRelativePath(root, path).Replace('\\', '/'))
            .Where(path => !path.Contains("/bin/", StringComparison.Ordinal)
                           && !path.Contains("/obj/", StringComparison.Ordinal))
            .OrderBy(path => path, StringComparer.Ordinal)
            .ToList();

        Assert.NotEmpty(real);
        Assert.Equal(real, inSolution);
    }

    [Fact]
    public void Самопроверка_предполётной_не_зависит_от_порядка_файлов()
    {
        string root = RepoRoot();
        string preflight = File.ReadAllText(Path.Combine(root, "tools", "preflight.py"));

        // Найдено на Windows: порядок обхода каталога там другой, «первый попавшийся .py» оказался
        // самим preflight.py — а P9 его пропускает. Порча легла в пропущенный файл, и самопроверка
        // сказала «НЕ ПОЙМАЛА». С тех пор выбор файла детерминирован и проверяется на допуск.
        int start = preflight.IndexOf("def selftest", StringComparison.Ordinal);
        int end = preflight.IndexOf("def main", StringComparison.Ordinal);
        Assert.True(start > 0 && end > start, "в предполётной проверке нет отдельной самопроверки");
        string selftest = preflight[start..end];

        Assert.DoesNotContain("iterdir", selftest, StringComparison.Ordinal);
        Assert.Contains("p9_scans(python_file)", selftest, StringComparison.Ordinal);
        Assert.Contains("return sorted(found)", preflight, StringComparison.Ordinal);
    }

    [Fact]
    public void Предполётная_проверка_идёт_до_сборки()
    {
        string root = RepoRoot();
        string workflow = File.ReadAllText(Path.Combine(root, ".github", "workflows", "build.yml"));

        int preflight = workflow.IndexOf("tools/preflight.py", StringComparison.Ordinal);
        int build = workflow.IndexOf("dotnet build PingForge.slnx", StringComparison.Ordinal);

        Assert.True(preflight > 0, "в workflow нет предполётной проверки");
        Assert.True(build > 0, "в workflow нет сборки");
        Assert.True(preflight < build,
            "предполётная проверка стоит после сборки: смысл теряется, сборка упадёт первой и непонятно почему");
    }

    /// <summary>Строки-записи внутри блока вида <c>NAME = [ … ]</c>: по одной записи на строку.</summary>
    private static System.Collections.Generic.List<string> EntriesAfter(string text, string block)
    {
        int at = text.IndexOf(block, StringComparison.Ordinal);
        Assert.True(at > 0, $"в матрице нет блока «{block}»");
        var entries = new System.Collections.Generic.List<string>();
        foreach (string raw in text.Substring(at + block.Length).Split('\n'))
        {
            string line = raw.TrimStart();
            if (line.StartsWith("]", StringComparison.Ordinal)) break;
            if (line.StartsWith("(\"", StringComparison.Ordinal)) entries.Add(line.Trim());
        }
        return entries;
    }

    [Fact]
    public void Матрица_разных_способов_проверки_не_схлопнулась()
    {
        string root = RepoRoot();
        string matrix = File.ReadAllText(Path.Combine(root, "tools", "verify_all.py"));

        var methods = EntriesAfter(matrix, "METHODS = [")
            // Номер способа может быть двузначным (M10), поэтому «одна цифра» здесь — ошибка:
            // она склеивала M1 и M10 в один способ.
            .Select(entry => Regex.Match(entry, @"M(\d+)").Groups[1].Value)
            .ToList();
        Assert.True(methods.Count >= 8, $"способов в матрице {methods.Count}, ожидалось не меньше 8");
        Assert.Equal(methods.Count, methods.Distinct().Count());

        // Вторая реализация не зовёт первую и не поднимает node: иначе это не вторая проверка,
        // а тот же код, и общая ошибка пройдёт дважды.
        Assert.DoesNotContain("node", matrix, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("свой разбор", matrix, StringComparison.Ordinal);

        // Каждый способ обязан что-то доказывать словами, а не просто числиться.
        Assert.Contains("Доказывает", matrix, StringComparison.Ordinal);
        Assert.Contains("--tests", matrix, StringComparison.Ordinal);
    }

    [Fact]
    public void Проверки_умеют_падать_на_подделке()
    {
        string root = RepoRoot();
        string matrix = File.ReadAllText(Path.Combine(root, "tools", "verify_all.py"));

        Assert.Contains("--selftest", matrix, StringComparison.Ordinal);
        Assert.Contains("НЕ ПОЙМАЛА", matrix, StringComparison.Ordinal);

        // Проверка проверок должна ломать не меньше пяти разных вещей: каталог, примеры,
        // заглушку, ссылку и карточку витрины.
        int cases = EntriesAfter(matrix, "    cases = [").Count;
        Assert.True(cases >= 5, $"подделок в самопроверке {cases}, ожидалось не меньше 5");
    }
}
