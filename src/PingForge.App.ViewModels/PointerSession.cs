namespace PingForge.App.ViewModels;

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
