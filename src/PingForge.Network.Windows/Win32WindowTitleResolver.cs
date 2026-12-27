using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;
using PingForge.Network;

namespace PingForge.Network.Windows;

/// <summary>
/// Заголовок видимого окна процесса через <c>EnumWindows</c>. Это то, что человек видит сам, и этого
/// достаточно, чтобы отличить Minecraft от IDE: у обоих файл называется javaw.exe, а окно — разное.
///
/// Читаются только заголовки видимых окон: у свёрнутого окна заголовок тот же, а у консольного
/// Java-процесса окна нет вовсе — тогда возвращается null, и детектор считает игру неподтверждённой.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class Win32WindowTitleResolver : IWindowTitleResolver
{
    private const int MaxTitleChars = 512;

    private readonly Dictionary<int, string?> _cache = new();

    public Task<string?> TryGetWindowTitleAsync(int processId, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();

        if (processId <= 4)
        {
            return Task.FromResult<string?>(null);
        }

        lock (_cache)
        {
            if (_cache.TryGetValue(processId, out string? cached))
            {
                return Task.FromResult(cached);
            }
        }

        string? title = Query(processId);

        lock (_cache)
        {
            _cache[processId] = title;
        }

        return Task.FromResult(title);
    }

    private static string? Query(int processId)
    {
        string? found = null;

        // Делегат держим в переменной до конца перебора: собранный сборщиком мусора делегат
        // уронил бы вызов посреди списка окон.
        EnumWindowsProc callback = (IntPtr window, IntPtr _) =>
        {
            GetWindowThreadProcessId(window, out uint owner);

            if (owner != (uint)processId || !IsWindowVisible(window))
            {
                return true;
            }

            var text = new StringBuilder(MaxTitleChars);
            int length = GetWindowText(window, text, text.Capacity);

            if (length <= 0)
            {
                return true;
            }

            string title = text.ToString(0, length).Trim();

            if (title.Length == 0)
            {
                return true;
            }

            found = title;
            return false;
        };

        EnumWindows(callback, IntPtr.Zero);
        return found;
    }

    private delegate bool EnumWindowsProc(IntPtr window, IntPtr parameter);

    [DllImport("user32.dll")]
    private static extern bool EnumWindows(EnumWindowsProc callback, IntPtr parameter);

    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(IntPtr window);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr window, out uint processId);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowText(IntPtr window, StringBuilder text, int maxCount);
}
