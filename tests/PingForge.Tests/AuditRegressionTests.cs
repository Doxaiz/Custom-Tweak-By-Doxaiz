using System.Text.RegularExpressions;
using PingForge.Network.Routes;
using Xunit;

namespace PingForge.Tests;

/// <summary>
/// Сторожа по итогам аудита установленной программы: каждый пункт здесь — найденная ошибка,
/// а не общее пожелание. Тест держит то, что нельзя увидеть на Linux и легко потерять при правке.
/// </summary>
public sealed class AuditRegressionTests
{
    private static string Checked(string name) =>
        File.ReadAllText(Path.Combine(AppContext.BaseDirectory, name));

    // ── XAML: привязка к свойству только для чтения ────────────────────────────────────────────

    [Fact]
    public void Текст_только_для_чтения_привязывается_односторонне()
    {
        // Восемнадцать отчётов о падении подряд: Run.Text по умолчанию привязывается ДВУСТОРОННЕ,
        // а ChangeLineRu вычисляется — окно падало сразу после применения твиков, ещё и на пустом
        // применении. Правило простое: у Run.Text всегда есть Mode, и это OneWay.
        string[] views =
        [
            "checked-TweaksView.xaml", "checked-SettingsView.xaml", "checked-JournalView.xaml",
            "checked-OptimizeView.xaml", "checked-AboutView.xaml", "checked-GamesView.xaml",
            "checked-OnboardingView.xaml", "checked-MainWindow.xaml"
        ];

        var problems = new List<string>();
        foreach (string view in views)
        {
            string text = Checked(view);
            foreach (Match match in Regex.Matches(text, "<Run\\s+Text=\"\\{Binding[^\"]*\"", RegexOptions.None, TimeSpan.FromSeconds(2)))
            {
                if (!match.Value.Contains("Mode=OneWay", StringComparison.Ordinal))
                {
                    problems.Add($"{view}: {match.Value}");
                }
            }
        }

        Assert.True(problems.Count == 0, "Run.Text без Mode=OneWay: " + string.Join(" | ", problems));

        // И сам виновник закрыт: строка «Было → стало» — только для чтения.
        Assert.Contains("<Run Text=\"{Binding ChangeLineRu, Mode=OneWay}\" />", Checked("checked-TweaksView.xaml"), StringComparison.Ordinal);
    }

    // ── Установка: одна папка, правильная служба, закрытые права ────────────────────────────────

    [Fact]
    public void Установка_не_создаёт_вторую_копию_в_Program_Files_x86()
    {
        // 32-разрядный установщик запускал 32-разрядный PowerShell, где $env:ProgramFiles — это
        // «C:\Program Files (x86)»: рядом появилась вторая копия на 243 МБ, и служба встала из неё,
        // пока ярлыки и запись удаления указывали в Program Files.
        string install = Checked("checked-install-service.ps1");
        Assert.Contains("$env:ProgramW6432", install, StringComparison.Ordinal);
        Assert.Contains("Win32_Service", install, StringComparison.Ordinal);
        Assert.Contains("Убрана лишняя вторая копия", install, StringComparison.Ordinal);

        // Установщик обязан звать 64-разрядный PowerShell и передавать папку явно.
        string nsis = Checked("checked-CustomTweakByDoxaiz.nsi");
        Assert.Contains("Sysnative\\WindowsPowerShell\\v1.0\\powershell.exe", nsis, StringComparison.Ordinal);
        // Папка установки передаётся явно, а скрипт запускается отдельным процессом (-File):
        // только так его код возврата доходит до установщика. Через -Command и & код терялся,
        // и снятие «проходило» с чужим кодом.
        Assert.Contains("-InstallDir \"$INSTDIR\"", nsis, StringComparison.Ordinal);
        Assert.Contains("-File \"$INSTDIR\\install-service.ps1\"", nsis, StringComparison.Ordinal);
        Assert.Contains("-TranscriptPath", nsis, StringComparison.Ordinal);
        Assert.DoesNotContain("nsExec::ExecToLog 'powershell.exe", nsis, StringComparison.Ordinal);
    }

    [Fact]
    public void Установка_закрывает_права_на_папку_данных_и_не_пугает_SQLite()
    {
        string install = Checked("checked-install-service.ps1");

        // Права: наследование снимается, пользователям остаётся чтение. Ставится это через icacls,
        // а не правкой прочитанного списка прав: унаследованную запись «Пользователи: запись» от
        // C:\ProgramData RemoveAccessRule не убирает — на сборочной Windows она и оставалась.
        Assert.Contains("/inheritance:r", install, StringComparison.Ordinal);
        Assert.Contains("/grant:r", install, StringComparison.Ordinal);
        Assert.Contains("*S-1-5-32-545:(OI)(CI)RX", install, StringComparison.Ordinal);
        Assert.Contains("icacls", install, StringComparison.Ordinal);

        // Ложное предупреждение про SQLite: у однофайловой сборки внешней библиотеки нет.
        Assert.Contains("CustomTweakByDoxaiz.deps.json", install, StringComparison.Ordinal);

        // Запущенная программа закрывается до копирования файлов.
        Assert.Contains("Закрываю запущенную программу", install, StringComparison.Ordinal);
    }

    [Fact]
    public void Снятие_говорит_что_сделано_а_не_повторяет_обещание()
    {
        // Раньше последняя строка всегда была одна: «изменения возвращены, программа удалена
        // полностью» — даже с -KeepFiles и когда служба не работала и откатывать было нечем.
        string uninstall = Checked("checked-uninstall-service.ps1");

        Assert.DoesNotContain("Изменения возвращены туда, где были до программы; программа удалена полностью", uninstall, StringComparison.Ordinal);
        Assert.Contains("Программа удалена не полностью", uninstall, StringComparison.Ordinal);
        Assert.Contains("Откат не выполнялся", uninstall, StringComparison.Ordinal);
        Assert.Contains("$env:ProgramW6432", uninstall, StringComparison.Ordinal);
    }

    // ── Настройки: null — это пустой список ───────────────────────────────────────────────────

    [Fact]
    public void Null_в_списках_настроек_не_считается_поломкой()
    {
        // Файл сохраняло окно с "CustomGames": null и "RoutingNodes": null, и служба писала
        // предупреждение на каждом старте: «вместо списка лежит не список».
        RoutingSettings nullNodes = RoutingNodesJson.Read("{\"RoutingNodes\": null}", out string? noProblem);
        Assert.Null(noProblem);
        Assert.Empty(nullNodes.Nodes);

        RoutingSettings noKey = RoutingNodesJson.Read("{}", out string? alsoNoProblem);
        Assert.Null(alsoNoProblem);
        Assert.Empty(noKey.Nodes);

        // Настоящая поломка — не список, а строка — по-прежнему называется словами.
        RoutingNodesJson.Read("{\"RoutingNodes\": \"10.8.0.1\"}", out string? problem);
        Assert.NotNull(problem);
        Assert.Contains("не список", problem!, StringComparison.Ordinal);

        // Сторона службы: null в своих играх — тоже не повод для предупреждения.
        string serviceSettings = Checked("checked-ServiceSettings.cs");
        Assert.Contains("JsonValueKind.Null", serviceSettings, StringComparison.Ordinal);
    }

    [Fact]
    public void Служба_не_печатает_девяносто_строк_справки_на_каждом_старте()
    {
        // Полный перечень команд уходил в service.log при каждом запуске. Числа остаются,
        // полная справка — по команде capabilities.
        string program = Checked("checked-ServiceProgram.cs");
        Assert.DoesNotContain("Log($\"{EngineCommandCatalog.DescribeRu()}\")", program, StringComparison.Ordinal);
        Assert.Contains("Полный перечень команд — команда capabilities", program, StringComparison.Ordinal);
    }
}
