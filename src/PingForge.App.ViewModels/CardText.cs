namespace PingForge.App.ViewModels;

/// <summary>
/// Текст карточки твика: в карточке — первое предложение, остальное — в «Подробнее».
///
/// Зачем правило, а не «как получится»: карточка шириной 420 держит две-три строки. Описание
/// в 45 слов (так написано у MMCSS-ограничения) делало одну карточку вдвое выше соседних, и
/// список из 47 карточек превращался в простыню — ровно то, на что человек жаловался словами
/// «слишком много лишнего текста». Текст при этом не теряется: остаток показывается в
/// «Подробнее» той же карточки, а не выбрасывается.
/// </summary>
public static class CardText
{
    /// <summary>Сколько символов карточка показывает максимум. 420 px ≈ три строки.</summary>
    public const int MaxChars = 140;

    /// <summary>
    /// Делит описание на «то, что видно в карточке», и «то, что уходит в Подробнее».
    /// Второй элемент назван Remainder, а не Rest: имя Rest уже занято полем ValueTuple и компилятор
    /// такое имя элемента запрещает (CS8126) — ошибка нашлась на сборке, а не в тестах.
    /// Короткое описание остаётся целиком: прятать нечего — значит, и раскрывать нечего.
    /// </summary>
    public static (string Short, string Remainder) Split(string? whatItDoesRu)
    {
        string clean = (whatItDoesRu ?? string.Empty).Trim();
        if (clean.Length == 0)
        {
            return (string.Empty, string.Empty);
        }

        if (clean.Length <= MaxChars)
        {
            return (clean, string.Empty);
        }

        // Граница предложения лучше обрыва на полуслове: карточка показывает законченную мысль,
        // а не «принимает не больше 10 пакетов за миллисекунду для…».
        for (int i = 0; i < MaxChars; i++)
        {
            bool sentenceEnd = clean[i] is '.' or '!' or '?';
            if (sentenceEnd && i + 1 < clean.Length && char.IsWhiteSpace(clean[i + 1]))
            {
                return (clean[..(i + 1)], clean[(i + 1)..].TrimStart());
            }
        }

        // Предложения в пределах лимита нет — режем по слову и честно ставим многоточие:
        // оборванный текст без знака читался бы как законченный.
        int cut = clean.LastIndexOf(' ', MaxChars - 1);
        if (cut <= 0)
        {
            cut = MaxChars;
        }

        return (clean[..cut].TrimEnd() + "…", clean[cut..].TrimStart());
    }
}
