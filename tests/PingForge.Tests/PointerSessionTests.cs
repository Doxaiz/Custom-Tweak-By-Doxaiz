using PingForge.App.ViewModels;
using PingForge.Core.Abstractions;
using PingForge.Core.Models;
using PingForge.Tweaks;
using Xunit;

namespace PingForge.Tests;

/// <summary>
/// Настройки указателя: запись в ветку пользователя ещё не значит «мышь уже без ускорения».
///
/// Windows читает MouseSpeed, MouseThreshold1/2 и MouseSensitivity при входе в сеанс. Панель
/// управления на этом месте вызывает SystemParametersInfo с SPIF_SENDCHANGE, и настройка
/// начинает действовать сразу. Программа делает то же самое после мышиного или клавиатурного
/// твика — и называет то, что сеанс реально отдаёт, вместо «готово».
/// </summary>
public sealed class PointerSessionTests
{
    private sealed class FakePointerSession : IPointerSessionRefresher
    {
        public PointerSessionState? Answer { get; set; } = new(0, 0, 0, 10);

        public int Calls { get; private set; }

        public PointerSessionState? RefreshFromRegistry()
        {
            Calls++;
            return Answer;
        }
    }

    private sealed class FakeKeyboardSession : IKeyboardSessionRefresher
    {
        public KeyboardSessionState? Answer { get; set; } = new(0, 31);

        public int Calls { get; private set; }

        public KeyboardSessionState? RefreshKeyboardFromRegistry()
        {
            Calls++;
            return Answer;
        }
    }

    private static TweakRowViewModel Row(string code) =>
        new(
            code,
            $"Твик {code}",
            "Что делает твик.",
            TweakVerdict.ShortRu(GameRecommendationBadge.Recommended),
            "почему так",
            isRecommended: true,
            enabledByDefault: true,
            isInLowPingPreset: false,
            isInMaxSpeedPreset: false,
            isInFpsPreset: false,
            focusRu: "Ввод",
            isDangerous: false);

    private static async Task<(TweaksViewModel Tweaks, FakePointerSession Pointer)> ApplyAsync(
        string code, PointerSessionState? answer)
    {
        (TweaksViewModel tweaks, FakePointerSession pointer, FakeKeyboardSession _) =
            await ApplyBothAsync([code], answer, new KeyboardSessionState(0, 31));
        return (tweaks, pointer);
    }

    private static async Task<(TweaksViewModel Tweaks, FakePointerSession Pointer, FakeKeyboardSession Keyboard)>
        ApplyBothAsync(string[] codes, PointerSessionState? pointerAnswer, KeyboardSessionState? keyboardAnswer)
    {
        var pointer = new FakePointerSession { Answer = pointerAnswer };
        var keyboard = new FakeKeyboardSession { Answer = keyboardAnswer };
        var tweaks = new TweaksViewModel(
            new EngineClient(new FakeEngineChannel()),
            new FakeDialogs(),
            [.. codes.Select(Row)],
            [],
            pointerSession: pointer,
            keyboardSession: keyboard);

        tweaks.SelectAll();
        await tweaks.ApplyCheckedAsync();
        return (tweaks, pointer, keyboard);
    }

    [Fact]
    public async Task Мышиный_твик_сразу_подтягивается_в_сеанс_и_это_видно_в_строке_состояния()
    {
        (TweaksViewModel tweaks, FakePointerSession pointer) = await ApplyAsync("MOUSE_ACCEL_SPEED", new(0, 0, 0, 10));

        Assert.Equal(1, pointer.Calls);
        Assert.Contains("Указатель в этом сеансе уже с новыми значениями", tweaks.StatusRu);
        Assert.Contains("ускорения нет", tweaks.StatusRu);
        // Отчёт службы не подменяется: он остаётся началом строки состояния.
        Assert.StartsWith("свой набор", tweaks.StatusRu);
    }

    [Fact]
    public async Task Если_сеанс_не_подхватил_строка_говорит_когда_настройка_заработает()
    {
        (TweaksViewModel tweaks, FakePointerSession pointer) = await ApplyAsync("MOUSE_ACCEL_SPEED", null);

        Assert.Equal(1, pointer.Calls);
        Assert.Contains("заработают после выхода из сеанса", tweaks.StatusRu);
        Assert.DoesNotContain("уже с новыми значениями", tweaks.StatusRu);
    }

    [Fact]
    public async Task Твик_без_указателя_сеанс_не_трогает()
    {
        (TweaksViewModel tweaks, FakePointerSession pointer) = await ApplyAsync("TCP_NO_DELAY", new(0, 0, 0, 10));

        Assert.Equal(0, pointer.Calls);
        Assert.DoesNotContain("Указатель", tweaks.StatusRu);
    }

    [Fact]
    public void Без_окна_указателя_строка_состояния_не_обещает_ничего_лишнего()
    {
        var tweaks = new TweaksViewModel(
            new EngineClient(new FakeEngineChannel()),
            new FakeDialogs(),
            [Row("MOUSE_ACCEL_SPEED")],
            []);

        Assert.DoesNotContain("Указатель", tweaks.StatusRu);
    }

    [Fact]
    public void Состояние_сеанса_описывается_словами_а_не_голыми_числами()
    {
        Assert.Equal(
            "ускорения нет, пороги 0/0, скорость 10 из 20",
            new PointerSessionState(0, 0, 0, 10).DescribeRu());
        Assert.Equal(
            "ускорение включено (1), пороги 6/10, скорость 10 из 20",
            new PointerSessionState(6, 10, 1, 10).DescribeRu());
    }

    [Fact]
    public async Task Клавиатурный_твик_тоже_подтягивается_в_сеанс()
    {
        (TweaksViewModel tweaks, FakePointerSession pointer, FakeKeyboardSession keyboard) =
            await ApplyBothAsync(["KEYBOARD_REPEAT_DELAY_MIN"], new(0, 0, 0, 10), new(0, 31));

        Assert.Equal(1, keyboard.Calls);
        Assert.Equal(0, pointer.Calls);
        Assert.Contains("Клавиатура в этом сеансе уже с новыми значениями", tweaks.StatusRu);
        Assert.Contains("задержка повтора 0 из 3", tweaks.StatusRu);
        Assert.DoesNotContain("Указатель", tweaks.StatusRu);
    }

    [Fact]
    public async Task Если_клавиатуру_не_подхватили_строка_говорит_когда_заработает()
    {
        (TweaksViewModel tweaks, _, _) =
            await ApplyBothAsync(["KEYBOARD_REPEAT_DELAY_MIN"], new(0, 0, 0, 10), null);

        Assert.Contains("клавиатурные настройки не подхватил", tweaks.StatusRu);
        Assert.Contains("после выхода из сеанса", tweaks.StatusRu);
    }

    [Fact]
    public async Task Мышь_и_клавиатура_в_одном_наборе_называются_обе()
    {
        (TweaksViewModel tweaks, FakePointerSession pointer, FakeKeyboardSession keyboard) =
            await ApplyBothAsync(["MOUSE_ACCEL_SPEED", "KEYBOARD_REPEAT_DELAY_MIN"], new(0, 0, 0, 10), new(0, 31));

        Assert.Equal(1, pointer.Calls);
        Assert.Equal(1, keyboard.Calls);
        Assert.Contains("Указатель в этом сеансе уже с новыми значениями", tweaks.StatusRu);
        Assert.Contains("Клавиатура в этом сеансе уже с новыми значениями", tweaks.StatusRu);
        Assert.True(
            tweaks.StatusRu.IndexOf("Указатель", StringComparison.Ordinal) <
            tweaks.StatusRu.IndexOf("Клавиатура", StringComparison.Ordinal),
            "мышь называется раньше клавиатуры — как и в каталоге");
    }

    [Fact]
    public void Состояние_клавиатуры_описывается_словами()
    {
        Assert.Equal("задержка повтора 0 из 3, скорость повтора 31 из 31", new KeyboardSessionState(0, 31).DescribeRu());
    }

    [Fact]
    public void FilterKeys_описывается_словами_и_по_флагу_видно_состояние()
    {
        Assert.Equal("FilterKeys включён (Flags = 127)", new FilterKeysSessionState(127, true).DescribeRu());
        Assert.Equal("FilterKeys выключен (Flags = 126)", new FilterKeysSessionState(126, false).DescribeRu());
        // Бит 0x1 — единственный, что значит «фильтр включён»: 126 без него, 127 с ним.
        // Значение берётся из строки, а не из класса: класс живёт в оконной сборке, тесты её не тянут.
        Assert.Equal(0u, 126u & 0x1u);
        Assert.Equal(1u, 127u & 0x1u);
    }

    [Fact]
    public void Задержка_наведения_называется_в_миллисекундах()
    {
        Assert.Equal("10 мс", new HoverSessionState(10).DescribeRu());
        Assert.Equal("400 мс", new HoverSessionState(400).DescribeRu());
    }
}
