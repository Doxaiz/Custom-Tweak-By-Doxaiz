using System.Runtime.InteropServices;
using Microsoft.Win32;
using PingForge.Core.Abstractions;

namespace PingForge.Tweaks.Windows;

/// <summary>
/// Настройки указателя через SystemParametersInfo — тот же путь, которым пользуется панель
/// управления Windows. Реестр говорит, что записано; этот вызов говорит, что сеанс применяет.
///
/// Флаги SPIF_UPDATEINIFILE | SPIF_SENDCHANGE означают «запиши в профиль и разошли сообщение
/// WM_SETTINGCHANGE»: без второго флага настройка ждёт следующего входа в сеанс.
/// </summary>
public sealed class WindowsInputSession : IPointerSessionRefresher, IKeyboardSessionRefresher
{
    private const uint SpiGetMouse = 0x0003;
    private const uint SpiSetMouse = 0x0004;
    private const uint SpiGetMouseSpeed = 0x0070;
    private const uint SpiSetMouseSpeed = 0x0071;

    private const uint SpifUpdateIniFile = 0x01;
    private const uint SpifSendChange = 0x02;
    private const uint SpifBoth = SpifUpdateIniFile | SpifSendChange;

    private const string MouseKey = @"Control Panel\Mouse";

    private const string KeyboardKey = @"Control Panel\Keyboard";

    private const uint SpiGetKeyboardSpeed = 0x000A;
    private const uint SpiSetKeyboardSpeed = 0x000B;
    private const uint SpiGetKeyboardDelay = 0x0016;
    private const uint SpiGetFilterKeys = 0x0032;
    private const uint SpiSetFilterKeys = 0x0033;
    private const uint SpiGetMouseHoverTime = 0x0066;
    private const uint SpiSetMouseHoverTime = 0x0067;

    /// <summary>FKF_FILTERKEYSON — «фильтр ввода» включён.</summary>
    public const uint FilterKeysOnFlag = 0x00000001;
    private const uint SpiSetKeyboardDelay = 0x0017;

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

    /// <summary>Что сеанс отдаёт по клавиатуре сейчас; null — система не ответила.</summary>
    public KeyboardSessionState? ReadKeyboard()
    {
        if (!OperatingSystem.IsWindows())
        {
            return null;
        }

        int delay = 0;
        if (!GetIntValue(SpiGetKeyboardDelay, 0, ref delay, 0))
        {
            return null;
        }

        int speed = 0;
        if (!GetIntValue(SpiGetKeyboardSpeed, 0, ref speed, 0))
        {
            return null;
        }

        return new KeyboardSessionState(delay, speed);
    }

    /// <summary>
    /// Записать в сеанс задержку (0–3) и скорость повтора (0–31) из профиля пользователя.
    /// Диапазоны клампятся: Windows молча подрезает значения сама, лучше сказать об этом кодом.
    /// </summary>
    public bool ApplyKeyboard(int delay, int speed)
    {
        if (!OperatingSystem.IsWindows())
        {
            return false;
        }

        bool delayOk = SetIntValue(SpiSetKeyboardDelay, (uint)Math.Clamp(delay, 0, 3), 0, SpifBoth);
        bool speedOk = SetIntValue(SpiSetKeyboardSpeed, (uint)Math.Clamp(speed, 0, 31), 0, SpifBoth);
        return delayOk && speedOk;
    }

    /// <summary>Взять KeyboardDelay и KeyboardSpeed из ветки пользователя и применить в сеансе.</summary>
    public KeyboardSessionState? RefreshKeyboardFromRegistry()
    {
        if (!OperatingSystem.IsWindows())
        {
            return null;
        }

        (int delay, int speed) = ReadKeyboardProfile();
        return ApplyKeyboard(delay, speed) ? ReadKeyboard() : null;
    }

    /// <summary>Состояние FilterKeys в сеансе; null — система не отдала структуру.</summary>
    public FilterKeysSessionState? ReadFilterKeys()
    {
        if (!OperatingSystem.IsWindows())
        {
            return null;
        }

        var data = new FilterKeysData { CbSize = (uint)Marshal.SizeOf<FilterKeysData>() };
        if (!GetFilterKeys(SpiGetFilterKeys, data.CbSize, ref data, 0))
        {
            return null;
        }

        return new FilterKeysSessionState(data.DwFlags, (data.DwFlags & FilterKeysOnFlag) != 0);
    }

    /// <summary>Записать в сеанс флаги FilterKeys, сохранив тайминги.</summary>
    public bool ApplyFilterKeys(uint flags)
    {
        if (!OperatingSystem.IsWindows())
        {
            return false;
        }

        var data = new FilterKeysData { CbSize = (uint)Marshal.SizeOf<FilterKeysData>() };
        if (!GetFilterKeys(SpiGetFilterKeys, data.CbSize, ref data, 0))
        {
            return false;
        }

        data.DwFlags = flags;
        return SetFilterKeys(SpiSetFilterKeys, data.CbSize, ref data, SpifBoth);
    }

    /// <summary>Задержка наведения указателя в сеансе; null — система не ответила.</summary>
    public HoverSessionState? ReadHover()
    {
        if (!OperatingSystem.IsWindows())
        {
            return null;
        }

        uint hover = 0;
        return GetUIntValue(SpiGetMouseHoverTime, 0, ref hover, 0) ? new HoverSessionState((int)hover) : null;
    }

    /// <summary>Записать задержку наведения в сеанс (миллисекунды).</summary>
    public bool ApplyHover(int milliseconds)
    {
        if (!OperatingSystem.IsWindows())
        {
            return false;
        }

        return SetIntValue(SpiSetMouseHoverTime, (uint)Math.Max(0, milliseconds), 0, SpifBoth);
    }

    private static (int Delay, int Speed) ReadKeyboardProfile()
    {
        try
        {
            using RegistryKey? key = Registry.CurrentUser.OpenSubKey(KeyboardKey, writable: false);
            return (
                Math.Clamp(ReadInt(key, "KeyboardDelay", 1), 0, 3),
                Math.Clamp(ReadInt(key, "KeyboardSpeed", 31), 0, 31));
        }
        catch (Exception ex) when (ex is SystemException or UnauthorizedAccessException)
        {
            return (1, 31);
        }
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

    // Клавиатура: у GET значение приходит указателем, у SET — в uiParam.
    [DllImport("user32.dll", EntryPoint = "SystemParametersInfoW", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetIntValue(uint action, uint param, ref int value, uint winIni);

    [DllImport("user32.dll", EntryPoint = "SystemParametersInfoW", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetIntValue(uint action, uint value, uint param, uint winIni);

    [DllImport("user32.dll", EntryPoint = "SystemParametersInfoW", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetUIntValue(uint action, uint param, ref uint value, uint winIni);

    [DllImport("user32.dll", EntryPoint = "SystemParametersInfoW", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetFilterKeys(uint action, uint param, ref FilterKeysData data, uint winIni);

    [DllImport("user32.dll", EntryPoint = "SystemParametersInfoW", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetFilterKeys(uint action, uint param, ref FilterKeysData data, uint winIni);

    /// <summary>
    /// FILTERKEYS из winuser.h: размер, флаги и четыре тайминга. Поля в том же порядке и размере,
    /// что и в заголовке Windows, иначе система откажется принимать структуру.
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct FilterKeysData
    {
        public uint CbSize;
        public uint DwFlags;
        public uint WaitMs;
        public uint DelayMs;
        public uint RepeatMs;
        public uint BounceMs;
    }

    [DllImport("user32.dll", EntryPoint = "SystemParametersInfoW", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetMouseSpeed(uint action, uint param, int speed, uint winIni);
}
