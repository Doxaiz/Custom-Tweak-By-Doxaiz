namespace PingForge.Core.Statistics;

/// <summary>Чем кончилось сравнение «до» и «после».</summary>
public enum GainOutcome
{
    /// <summary>Замеров слишком мало, чтобы что-то утверждать. Так и говорим.</summary>
    NotMeasured,

    /// <summary>Разница больше шума: выигрыш измерен.</summary>
    Confirmed,

    /// <summary>Разница внутри шума: выигрышем это не считаем.</summary>
    WithinNoise,

    /// <summary>Разница больше шума, но в худшую сторону.</summary>
    Worse,
}

/// <summary>
/// Выигрыш засчитывается только тогда, когда он выше шума.
///
/// Раньше программа сравнивала две медианы и при разнице больше 0,5 мс писала «стало лучше на N мс».
/// При разбросе замера в ±3 мс это значит засчитывать шум как результат — та же зелёная галочка, только
/// в цифрах. Здесь разница медиан получает 95-процентный доверительный интервал (бутстрэп), и вывод
/// делается по интервалу: если нижняя граница не выше порога 0,5 мс — это шум, и программа так и говорит.
///
/// Разброс (джиттер) сравнивается тем же способом: «стабильнее» — это тоже утверждение, и оно тоже
/// требует, чтобы интервал разницы не накрывал ноль.
///
/// Никакой магии и никаких внешних библиотек: медиана, бутстрэп с фиксированным зерном (вывод не зависит
/// от запуска к запуску) и процентили. Всё проверяется тестами без сети.
/// </summary>
public sealed record GainVerdict(
    GainOutcome Outcome,
    int BeforeSamples,
    int AfterSamples,
    double? MedianBeforeMs,
    double? MedianAfterMs,
    double? GainMs,
    double? CiLowMs,
    double? CiHighMs,
    double? JitterBeforeMs,
    double? JitterAfterMs,
    double? JitterCiLowMs,
    double? JitterCiHighMs,
    string SummaryRu,
    string StabilityRu)
{
    /// <summary>Меньше этого числа окон — вывод не делаем: «два замера» не статистика.</summary>
    public const int MinimumSamples = 8;

    /// <summary>
    /// Меньше половины миллисекунды разницы не считаем выигрышем даже при узком интервале.
    ///
    /// Порог и интервал отвечают на разные вопросы, и подменять один другим нельзя. Интервал —
    /// «это изменение или шум»: он считается по самим замерам и отсекает случайную разницу.
    /// Порог — «стоит ли называть это выигрышем»: он от замера не зависит и равен половине шага
    /// целочисленного ICMP-отклика (Windows отдаёт время ответа целыми миллисекундами), то есть
    /// различия меньше него замер не различает вовсе — обещать по ним нечего.
    ///
    /// Почему не больше: порог не должен прятать настоящий выигрыш. Разницу в несколько миллисекунд
    /// интервал подтверждает, и она называется выигрышем — это проверено тестами
    /// (40 мс подтверждаются, 1 мс при разбросе 6 мс — шум).
    ///
    /// Почему не меньше: две группы замеров с одинаковыми условиями обязаны давать «в пределах шума».
    /// Это проверяет холостой опыт — <see cref="NullRun"/> в самопроверке (строка «ШУМ:») и в живой
    /// проверке на сборочной машине: там, где условий не меняли, выигрыш не заявляется.
    /// </summary>
    public const double MeaningfulMs = 0.5;

    /// <summary>Зерно бутстрэпа: один и тот же набор данных даёт один и тот же интервал.</summary>
    private const int BootstrapSeed = 20261116;

    private const int BootstrapResamples = 1000;

    /// <summary>
    /// Порог словами — всегда с запятой. Тексты программы русские, а форматирование числа зависит
    /// от локали машины: на английской выходило «порога 0.5 мс», и это читается как опечатка.
    /// </summary>
    private static string ThresholdRu =>
        MeaningfulMs.ToString("0.#", System.Globalization.CultureInfo.InvariantCulture).Replace('.', ',');

    public bool IsMeasured => Outcome != GainOutcome.NotMeasured;

    public bool IsConfirmedGain => Outcome == GainOutcome.Confirmed;

    /// <summary>
    /// Сравнить два набора окон. <paramref name="jitterBefore"/> и <paramref name="jitterAfter"/> —
    /// разброс в тех же окнах; без них вывод о стабильности честно говорит «не сравнить.
    /// </summary>
    public static GainVerdict Evaluate(
        IReadOnlyList<double> before,
        IReadOnlyList<double> after,
        IReadOnlyList<double>? jitterBefore = null,
        IReadOnlyList<double>? jitterAfter = null)
    {
        ArgumentNullException.ThrowIfNull(before);
        ArgumentNullException.ThrowIfNull(after);

        List<double> cleanBefore = Clean(before);
        List<double> cleanAfter = Clean(after);

        string stability = DescribeStability(jitterBefore, jitterAfter);

        if (cleanBefore.Count < MinimumSamples || cleanAfter.Count < MinimumSamples)
        {
            string why = $"Выигрыш не заявлен: для вывода нужно не меньше {MinimumSamples} окон «до» и «после», " +
                $"а есть {cleanBefore.Count} и {cleanAfter.Count}. Двух-трёх замеров для такого утверждения мало.";
            return new GainVerdict(
                GainOutcome.NotMeasured,
                cleanBefore.Count,
                cleanAfter.Count,
                cleanBefore.Count > 0 ? Median(cleanBefore) : null,
                cleanAfter.Count > 0 ? Median(cleanAfter) : null,
                null, null, null,
                null, null, null, null,
                why,
                stability);
        }

        double medianBefore = Median(cleanBefore);
        double medianAfter = Median(cleanAfter);
        double gain = medianBefore - medianAfter;
        (double low, double high) = MedianDifferenceCi(cleanBefore, cleanAfter);

        GainOutcome outcome;
        string summary;
        if (low > MeaningfulMs)
        {
            outcome = GainOutcome.Confirmed;
            summary = $"Выигрыш подтверждён: медиана {medianBefore:0.#} → {medianAfter:0.#} мс, разница {gain:+0.#;-0.#;0} мс, " +
                $"95% ДИ [{low:+0.#;-0.#;0}; {high:+0.#;-0.#;0}]: нижняя граница выше порога {ThresholdRu} мс.";
        }
        else if (high < -MeaningfulMs)
        {
            outcome = GainOutcome.Worse;
            summary = $"Стало хуже: медиана {medianBefore:0.#} → {medianAfter:0.#} мс, разница {gain:+0.#;-0.#;0} мс, " +
                $"95% ДИ [{low:+0.#;-0.#;0}; {high:+0.#;-0.#;0}]: верхняя граница ниже −{ThresholdRu} мс.";
        }
        else
        {
            outcome = GainOutcome.WithinNoise;
            // Про «накрывает ноль» здесь больше не пишем: правило — «нижняя граница не выше порога»,
            // и интервал [0,2; 0,4] его тоже не проходит, хотя нуля не накрывает. Текст обязан
            // называть то же условие, по которому вынесен вывод, иначе его нельзя перепроверить.
            summary = $"Разница в пределах шума: медиана {medianBefore:0.#} → {medianAfter:0.#} мс, " +
                $"разница {gain:+0.#;-0.#;0} мс, 95% ДИ [{low:+0.#;-0.#;0}; {high:+0.#;-0.#;0}]: " +
                $"нижняя граница не выше порога {ThresholdRu} мс — выигрышем это не считаем.";
        }

        return new GainVerdict(
            outcome,
            cleanBefore.Count,
            cleanAfter.Count,
            medianBefore,
            medianAfter,
            gain,
            low,
            high,
            null, null, null, null,
            summary,
            stability);
    }

    /// <summary>
    /// Холостой опыт: одна серия замеров делится на две группы через одну и сравнивается сама с собой.
    /// Между группами ничего не меняли, поэтому честный вывод — «в пределах шума».
    ///
    /// Зачем это нужно. Порог в половину миллисекунды и интервал — утверждения о методе, а не о сети,
    /// и их можно проверить на живых числах: если метод засчитывает выигрыш там, где условий не меняли,
    /// он засчитает шум и в настоящей сессии, и фраза «стало лучше на N мс» будет ложью.
    ///
    /// Почему группы через одну, а не «первая половина против второй»: пробы идут вперемешку, поэтому
    /// дрейф сети за время замера попадает в обе группы одинаково и не превращается в «изменение после».
    /// </summary>
    public static GainVerdict NullRun(IReadOnlyList<double> series)
    {
        ArgumentNullException.ThrowIfNull(series);

        List<double> first = series.Where((_, index) => index % 2 == 0).ToList();
        List<double> second = series.Where((_, index) => index % 2 == 1).ToList();
        return Evaluate(first, second);
    }

    /// <summary>Текст для человека: одна строка, без обещаний, с числами и интервалом.</summary>
    public string DescribeRu() => StabilityRu.Length == 0 ? SummaryRu : SummaryRu + " " + StabilityRu;

    private static string DescribeStability(IReadOnlyList<double>? before, IReadOnlyList<double>? after)
    {
        if (before is null || after is null)
        {
            return "Стабильность не сравнить: разброс «до» или «после» не измерялся.";
        }

        List<double> cleanBefore = Clean(before);
        List<double> cleanAfter = Clean(after);
        if (cleanBefore.Count < MinimumSamples || cleanAfter.Count < MinimumSamples)
        {
            return $"Стабильность не сравнить: нужно не меньше {MinimumSamples} окон с измеренным разбросом, " +
                $"а есть {cleanBefore.Count} и {cleanAfter.Count}.";
        }

        double jitterBefore = Median(cleanBefore);
        double jitterAfter = Median(cleanAfter);
        (double low, double high) = MedianDifferenceCi(cleanBefore, cleanAfter);

        if (low > MeaningfulMs)
        {
            return $"Стабильность лучше: разброс {jitterBefore:0.#} → {jitterAfter:0.#} мс, " +
                $"95% ДИ разницы [{low:0.#}; {high:0.#}]: нижняя граница выше порога {ThresholdRu} мс. " +
                "Меньше разброс — ровнее пинг.";
        }

        if (high < -MeaningfulMs)
        {
            return $"Стабильность хуже: разброс {jitterBefore:0.#} → {jitterAfter:0.#} мс, " +
                $"95% ДИ разницы [{low:0.#}; {high:0.#}]: верхняя граница ниже −{ThresholdRu} мс.";
        }

        return $"Стабильность: разброс {jitterBefore:0.#} → {jitterAfter:0.#} мс — изменение в пределах шума: " +
            $"нижняя граница 95% ДИ [{low:0.#}; {high:0.#}] не выше порога {ThresholdRu} мс, " +
            "за улучшение не считаем.";
    }

    private static List<double> Clean(IReadOnlyList<double> values) =>
        values.Where(v => !double.IsNaN(v) && !double.IsInfinity(v) && v >= 0).ToList();

    /// <summary>Медиана выборки (для чётного числа — среднее двух центральных).</summary>
    public static double Median(IReadOnlyList<double> values)
    {
        ArgumentNullException.ThrowIfNull(values);
        if (values.Count == 0)
        {
            throw new ArgumentException("медиана пустого набора не определена", nameof(values));
        }

        double[] sorted = values.OrderBy(v => v).ToArray();
        int middle = sorted.Length / 2;
        return sorted.Length % 2 == 1
            ? sorted[middle]
            : (sorted[middle - 1] + sorted[middle]) / 2.0;
    }

    /// <summary>
    /// 95-процентный интервал разницы медиан: бутстрэп с фиксированным зерном.
    /// Возвращает (низ, верх) в миллисекундах; знак — как у «до минус после».
    /// </summary>
    public static (double Low, double High) MedianDifferenceCi(IReadOnlyList<double> before, IReadOnlyList<double> after)
    {
        ArgumentNullException.ThrowIfNull(before);
        ArgumentNullException.ThrowIfNull(after);

        double[] b = before.ToArray();
        double[] a = after.ToArray();
        var random = new Random(BootstrapSeed);
        var differences = new double[BootstrapResamples];

        for (int i = 0; i < BootstrapResamples; i++)
        {
            differences[i] = MedianResample(b, random) - MedianResample(a, random);
        }

        Array.Sort(differences);
        return (Percentile(differences, 0.025), Percentile(differences, 0.975));
    }

    private static double MedianResample(double[] source, Random random)
    {
        var sample = new double[source.Length];
        for (int i = 0; i < sample.Length; i++)
        {
            sample[i] = source[random.Next(source.Length)];
        }

        return Median(sample);
    }

    private static double Percentile(double[] sorted, double fraction)
    {
        if (sorted.Length == 0)
        {
            return 0;
        }

        double position = fraction * (sorted.Length - 1);
        int index = (int)Math.Floor(position);
        if (index >= sorted.Length - 1)
        {
            return sorted[^1];
        }

        double weight = position - index;
        return sorted[index] * (1 - weight) + sorted[index + 1] * weight;
    }
}
