using System.Runtime.InteropServices;
using Microsoft.Win32;
using PingForge.App.ViewModels;

namespace PingForge.App;

/// <summary>
/// Настройки указателя через SystemParametersInfo — тот же путь, которым пользуется панель
/// управления Windows. Реестр говорит, что записано; этот вызов говорит, что сеанс применяет.
///
/// Флаги SPIF_UPDATEINIFILE | SPIF_SENDCHANGE означают «запиши в профиль и разошли сообщение
/// WM_SETTINGCHANGE»: без второго флага настройка ждёт следующего входа в сеанс.
/// </summary>
internal sealed class WindowsPointerSession : IPointerSessionRefresher
{
    private const uint SpiGetMouse = 0x0003;
    private const uint SpiSetMouse = 0x0004;
    private const uint SpiGetMouseSpeed = 0x0070;
    private const uint SpiSetMouseSpeed = 0x0071;

    private const uint SpifUpdateIniFile = 0x01;
    private const uint SpifSendChange = 0x02;
    private const uint SpifBoth = SpifUpdateIniFile | SpifSendChange;

    private const string MouseKey = @"Control Panel\Mouse";

    /// <summary>Что сеанс отдаёт сейчас; null — система не ответила (или это не Windows).</summary>
    public PointerSessionState? Read()
    {
        if (!OperatingSystem.IsWindows())
        {
            return null;
        }

        var triple = new int[3];
        if (!GetMouseTriple(SpiGetMouse, 0, triple, 0))
        {
            return null;
        }

        int speed = 0;
        if (!GetMouseSpeed(SpiGetMouseSpeed, 0, ref speed, 0))
        {
            return null;
        }

        return new PointerSessionState(triple[0], triple[1], triple[2], speed);
    }

    /// <summary>
    /// Записать в сеанс пороги, ускорение и скорость. Значения клампятся к тому, что Windows
    /// вообще принимает: пороги — пиксели (0 и больше), ускорение 0–2, скорость 1–20.
    /// </summary>
    public bool Apply(int threshold1, int threshold2, int acceleration, int sensitivity)
    {
        if (!OperatingSystem.IsWindows())
        {
            return false;
        }

        int[] triple = [Math.Max(0, threshold1), Math.Max(0, threshold2), Math.Clamp(acceleration, 0, 2)];
        bool tripleOk = SetMouseTriple(SpiSetMouse, 0, triple, SpifBoth);
        bool speedOk = SetMouseSpeed(SpiSetMouseSpeed, 0, Math.Clamp(sensitivity, 1, 20), SpifBoth);
        return tripleOk && speedOk;
    }

    /// <summary>
    /// Взять значения из ветки пользователя (их туда записала служба) и применить в этом сеансе.
    /// Если в профиле чего-то нет — берутся умолчания Windows: пороги 6 и 10, ускорение 1, скорость 10.
    /// </summary>
    public PointerSessionState? RefreshFromRegistry()
    {
        if (!OperatingSystem.IsWindows())
        {
            return null;
        }

        (int threshold1, int threshold2, int acceleration, int sensitivity) = ReadProfile();
        return Apply(threshold1, threshold2, acceleration, sensitivity) ? Read() : null;
    }

    private static (int Threshold1, int Threshold2, int Acceleration, int Sensitivity) ReadProfile()
    {
        try
        {
            using RegistryKey? key = Registry.CurrentUser.OpenSubKey(MouseKey, writable: false);
            return (
                ReadInt(key, "MouseThreshold1", 6),
                ReadInt(key, "MouseThreshold2", 10),
                Math.Clamp(ReadInt(key, "MouseSpeed", 1), 0, 2),
                Math.Clamp(ReadInt(key, "MouseSensitivity", 10), 1, 20));
        }
        catch (Exception ex) when (ex is SystemException or UnauthorizedAccessException)
        {
            // Профиль недоступен — работаем по умолчаниям Windows, а не выдумываем свои числа.
            return (6, 10, 1, 10);
        }
    }

    private static int ReadInt(RegistryKey? key, string name, int fallback) =>
        key?.GetValue(name) is string text && int.TryParse(text, out int value) ? value : fallback;

    [DllImport("user32.dll", EntryPoint = "SystemParametersInfoW", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetMouseTriple(uint action, uint param, int[] triple, uint winIni);

    [DllImport("user32.dll", EntryPoint = "SystemParametersInfoW", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetMouseTriple(uint action, uint param, int[] triple, uint winIni);

    [DllImport("user32.dll", EntryPoint = "SystemParametersInfoW", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetMouseSpeed(uint action, uint param, ref int speed, uint winIni);

    [DllImport("user32.dll", EntryPoint = "SystemParametersInfoW", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetMouseSpeed(uint action, uint param, int speed, uint winIni);
}
