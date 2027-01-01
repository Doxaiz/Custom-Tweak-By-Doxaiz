using Xunit;

namespace PingForge.Tests;

/// <summary>
/// Логотип: значок файла программы, значок окна, значок в трее и значок установщика — это один и тот
/// же рисунок. Раньше значка не было вовсе: в проводнике программа выглядела белым листом, в трее
/// висел системный щит, а на заставке — векторная монограмма, нарисованная отдельно от логотипа.
///
/// Сторож держит три вещи, которые легко потерять по отдельности: связь «файл значка → сборка»,
/// связь «сборка → окно и трей» и наличие мелких размеров (16–32 px), без которых значок в панели
/// задач и в списке «Программы и компоненты» выглядит мылом.
/// </summary>
public sealed class AppIconAndLogoGuardTests
{
    private static string CheckedText(string name)
    {
        string path = Path.Combine(AppContext.BaseDirectory, "checked-" + name);
        Assert.True(File.Exists(path), $"нет копии {name} для проверки: {path} (копируется из PingForge.Tests.csproj)");
        return File.ReadAllText(path);
    }

    private static byte[] CheckedBytes(string name)
    {
        string path = Path.Combine(AppContext.BaseDirectory, "checked-" + name);
        Assert.True(File.Exists(path), $"нет копии {name} для проверки: {path} (копируется из PingForge.Tests.csproj)");
        return File.ReadAllBytes(path);
    }

    /// <summary>Размеры, вшитые в .ico: ширина и высота у значков квадратные, поэтому берём ширину.</summary>
    private static IReadOnlyList<int> IconSizes(byte[] ico)
    {
        Assert.True(ico.Length > 22, "файл значка слишком короткий — это не .ico");
        Assert.Equal(0, ico[0]);
        Assert.Equal(0, ico[1]);
        Assert.Equal(1, ico[2]); // тип 1 — значок, не курсор
        Assert.Equal(0, ico[3]);

        int count = ico[4] | (ico[5] << 8);
        Assert.True(count > 0, "в значке нет ни одного размера");

        var sizes = new List<int>(count);
        for (int i = 0; i < count; i++)
        {
            int offset = 6 + (i * 16);
            // Ширина в заголовке — один байт, и 0 там означает 256: так записано в формате .ico.
            int width = ico[offset] == 0 ? 256 : ico[offset];
            sizes.Add(width);
        }

        return sizes;
    }

    [Fact]
    public void Проект_программы_вшивает_значок_и_логотип()
    {
        string project = CheckedText("PingForge.App.csproj");

        // Значок файла: без него у exe остаётся значок по умолчанию от .NET.
        Assert.Contains("<ApplicationIcon>Assets\\app.ico</ApplicationIcon>", project);

        // Картинки — внутри сборки: переносная версия не имеет рядом папки с ресурсами.
        Assert.Contains("<Resource Include=\"Assets\\app.ico\" />", project);
        Assert.Contains("<Resource Include=\"Assets\\logo-256.png\" />", project);
    }

    [Fact]
    public void Окно_и_заставка_берут_значок_из_сборки()
    {
        string window = CheckedText("MainWindow.xaml");
        string splash = CheckedText("SplashWindow.xaml");
        string app = CheckedText("App.xaml");

        // Alt+Tab и панель задач показывают значок окна, а не файла.
        Assert.Contains("Icon=\"pack://application:,,,/Assets/app.ico\"", window);
        Assert.Contains("Icon=\"pack://application:,,,/Assets/app.ico\"", splash);

        // В шапке и на заставке — тот же логотип, а не нарисованная отдельно монограмма.
        Assert.Contains("pack://application:,,,/Assets/logo-256.png", app);
        Assert.Contains("x:Key=\"LogoImage\"", app);
        Assert.DoesNotContain("<DrawingImage x:Key=\"LogoImage\">", app);
        Assert.Contains("{StaticResource LogoImage}", window);
        Assert.Contains("{StaticResource LogoImage}", splash);
    }

    [Fact]
    public void Значок_в_трее_это_логотип_а_не_системный_щит()
    {
        string tray = CheckedText("TrayPresence.cs");

        Assert.Contains("Icon = LoadAppIcon(),", tray);
        Assert.Contains("Icon.ExtractAssociatedIcon", tray);

        // Щит остаётся только запасным вариантом: он не должен вернуться на место основного значка.
        Assert.DoesNotContain("Icon = SystemIcons.Shield", tray);

        // Заодно имя программы: раньше в подсказке у значка не хватало слова «By».
        Assert.Contains("Text = \"Custom Tweak By Doxaiz\"", tray);
    }

    [Fact]
    public void Установщик_берёт_тот_же_значок()
    {
        string nsi = CheckedText("CustomTweakByDoxaiz.nsi");

        Assert.Contains("!define MUI_ICON", nsi);
        Assert.Contains("assets\\app.ico", nsi);

        // Один рисунок в двух местах легко разъезжается: сверяем байты, а не наличие файлов.
        byte[] inApp = CheckedBytes("app.ico");
        byte[] inInstaller = CheckedBytes("installer-app.ico");
        Assert.True(inApp.AsSpan().SequenceEqual(inInstaller),
            $"значок программы и значок установщика разошлись: {inApp.Length} и {inInstaller.Length} байт");
    }

    [Fact]
    public void В_значке_есть_мелкие_и_крупные_размеры()
    {
        IReadOnlyList<int> sizes = IconSizes(CheckedBytes("app.ico"));

        // 16 и 20 — список файлов и трей, 32 — панель задач, 48 — «Программы и компоненты»,
        // 256 — крупные плитки и свойства файла.
        Assert.Contains(16, sizes);
        Assert.Contains(20, sizes);
        Assert.Contains(32, sizes);
        Assert.Contains(48, sizes);
        Assert.Contains(256, sizes);
        Assert.True(sizes.Count >= 7, $"в значке {sizes.Count} размеров — для чёткости нужно не меньше 7");
    }
}
