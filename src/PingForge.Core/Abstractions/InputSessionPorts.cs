namespace PingForge.Core.Abstractions;

/// <summary>
/// Что сеанс Windows прямо сейчас применяет к указателю: ускорение, два порога и положение
/// ползунка скорости (1–20). Это то, что отдаёт сама система через SystemParametersInfo
/// (SPI_GETMOUSE и SPI_GETMOUSESPEED), а не то, что написано в реестре.
/// </summary>
public sealed record PointerSessionState(int Threshold1, int Threshold2, int Acceleration, int Sensitivity)
{
    /// <summary>Короткая фраза для строки состояния: без обещаний и без выдуманных чисел.</summary>
    public string DescribeRu() => Acceleration == 0
        ? $"ускорения нет, пороги {Threshold1}/{Threshold2}, скорость {Sensitivity} из 20"
        : $"ускорение включено ({Acceleration}), пороги {Threshold1}/{Threshold2}, скорость {Sensitivity} из 20";
}

/// <summary>
/// Подтянуть записанные в ветку пользователя настройки указателя в живой сеанс.
///
/// Зачем это нужно. Windows читает MouseSpeed, MouseThreshold1/2 и MouseSensitivity из
/// HKCU\Control Panel\Mouse при входе в сеанс. Запись в реестр сама по себе поведение не меняет:
/// человек нажимает «применить», видит «готово», а мышь продолжает ускоряться до выхода из сеанса.
/// Панель управления на этом же месте вызывает SystemParametersInfo с SPIF_UPDATEINIFILE |
/// SPIF_SENDCHANGE — и настройка вступает в силу сразу. Программа делает то же самое
/// и говорит, что получилось, а не делает вид, что всё уже работает.
/// </summary>
public interface IPointerSessionRefresher
{
    /// <summary>
    /// Привести сеанс к значениям из ветки пользователя и вернуть то, что сеанс отдаёт после этого.
    /// null — обновить не удалось (не Windows, вызов отклонён); вызывающая сторона скажет об этом честно.
    /// </summary>
    PointerSessionState? RefreshFromRegistry();
}

/// <summary>
/// Что сеанс применяет к клавиатуре: задержка повтора (0 — самая короткая, 3 — самая длинная)
/// и скорость повтора (0–31, чем больше, тем чаще повтор). Диапазоны — из описания
/// SPI_GETKEYBOARDDELAY и SPI_GETKEYBOARDSPEED.
/// </summary>
public sealed record KeyboardSessionState(int Delay, int Speed)
{
    public string DescribeRu() => $"задержка повтора {Delay} из 3, скорость повтора {Speed} из 31";
}

/// <summary>
/// То же, что <see cref="IPointerSessionRefresher"/>, но для клавиатуры: KeyboardDelay и
/// KeyboardSpeed Windows тоже читает при входе в сеанс, поэтому после клавиатурного твика
/// сеанс нужно догнать — иначе настройка заработает только после выхода и входа.
/// </summary>
public interface IKeyboardSessionRefresher
{
    /// <summary>Привести клавиатуру сеанса к значениям профиля и вернуть то, что сеанс отдаёт.</summary>
    KeyboardSessionState? RefreshKeyboardFromRegistry();
}

/// <summary>
/// Состояние FilterKeys — «фильтра ввода» Windows. Бит FKF_FILTERKEYSON (0x1) означает, что система
/// игнорирует короткие и повторные нажатия: для игры это пропавшие нажатия и поздние срабатывания.
/// </summary>
public sealed record FilterKeysSessionState(uint Flags, bool Enabled)
{
    public string DescribeRu() => Enabled
        ? $"FilterKeys включён (Flags = {Flags})"
        : $"FilterKeys выключен (Flags = {Flags})";
}

/// <summary>Задержка наведения указателя в миллисекундах — то, что отдаёт SPI_GETMOUSEHOVERTIME.</summary>
public sealed record HoverSessionState(int HoverMs)
{
    public string DescribeRu() => $"{HoverMs} мс";
}
