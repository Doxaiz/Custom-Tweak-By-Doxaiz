using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace PingForge.App;

/// <summary>
/// Заголовок окна рисует Windows, а не программа: при светлой теме системы над тёмным интерфейсом
/// появляется белая полоса. Просим систему нарисовать заголовок тёмным.
///
/// Атрибут <c>DWMWA_USE_IMMERSIVE_DARK_MODE</c> имеет номер 20 начиная с Windows 11 и 19 в Windows 10
/// 2004+; в более старых сборках вызов просто отвергается. Отказ — не ошибка: окно остаётся
/// системного вида, ничего не ломается.
/// </summary>
public static class WindowChrome
{
    private const int UseImmersiveDarkModeWindows11 = 20;
    private const int UseImmersiveDarkModeWindows10 = 19;

    /// <summary>Попросить тёмный заголовок. Молча ничего не делает, если система не умеет.</summary>
    public static void UseDarkTitleBar(Window window)
    {
        ArgumentNullException.ThrowIfNull(window);

        if (window.IsLoaded)
        {
            Apply(window);
            return;
        }

        window.SourceInitialized += (_, _) => Apply(window);
    }

    private static void Apply(Window window)
    {
        try
        {
            IntPtr handle = new WindowInteropHelper(window).Handle;

            if (handle == IntPtr.Zero)
            {
                return;
            }

            int on = 1;

            if (DwmSetWindowAttribute(handle, UseImmersiveDarkModeWindows11, ref on, sizeof(int)) == 0)
            {
                return;
            }

            _ = DwmSetWindowAttribute(handle, UseImmersiveDarkModeWindows10, ref on, sizeof(int));
        }
        catch (DllNotFoundException)
        {
            // Windows без dwmapi (совсем старые сборки) — заголовок остаётся системным.
        }
        catch (EntryPointNotFoundException)
        {
            // Вызова нет — то же самое: системный вид.
        }
    }

    [DllImport("dwmapi.dll", PreserveSig = true)]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);
}
