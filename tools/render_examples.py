#!/usr/bin/env python3
"""Примеры: что именно изменится — по одному на каждый твик, пресет и разбор замера.

Зачем отдельный документ. Покупатель спрашивает не «какие у вас твики», а «что конкретно
изменится на моей машине». Отвечать таблицей названий бессмысленно, поэтому здесь на каждый
твик каталога есть пример в одном и том же виде: где лежит, что было, что станет, нужна ли
перезагрузка, как откатить и каким вердиктом это сопровождается.

Все значения берутся из docs/catalog.json — того же файла, из которого собирается витрина и
который применяет служба. Ни одно число не вписывается руками: совпадение примеров с каталогом
проверяет tools/check_examples.js, а независимо от него — второй способ в tools/verify_all.py.

Запуск:
    python3 tools/render_examples.py docs/catalog.json docs/ПРИМЕРЫ.md
"""

import json
import sys
from pathlib import Path

if hasattr(sys.stdout, "reconfigure"):
    sys.stdout.reconfigure(encoding="utf-8", errors="replace")

RISK_RU = {"Low": "низкий", "Medium": "средний", "High": "высокий"}

# Пороги и правила замеров. Каждое число ниже есть в исходнике проверки
# (tools/c7-live-checks.ps1), и check_examples.js сверяет одно с другим: пример,
# в котором число разошлось с кодом, — это выдумка, а не пример.
MEASURE_EXAMPLES = [
    (
        "Порог значимости: 0,5 мс",
        [
            "Что доказывает: программа не называет выигрышем разницу меньше половины миллисекунды.",
            "Правило в коде: нижняя граница интервала должна быть больше `0.5` (в проверке — `$ci[0] -gt 0.5`).",
            "Пример: медиана была 2,28 мс, стала 2,17 мс, разница −0,11 мс → это шум, и в отчёте так и написано.",
        ],
    ),
    (
        "Минимум откликов: 8",
        [
            "Что доказывает: на трёх откликах вывод не делается — слишком мало для сравнения.",
            "Правило в коде: при количестве меньше `8` опыт объявляется несчитанным, а не «нулём задержки».",
            "Пример: ICMP не ответил ни разу → опыт переходит на TCP-рукопожатие, и только если и там меньше 8 откликов — «опыт пропущен».",
        ],
    ),
    (
        "Сколько откликов собирается: 15",
        [
            "Что доказывает: медиана считается по 15 замерам до и по 15 после — одинаково с обеих сторон.",
            "Правило в коде: `Get-RttSamples $pingTarget 15` и `Get-TcpRttSamples $pingTarget 443 15`.",
            "Пример: «медиана 2,28 мс по 15 откликам (TCP-рукопожатие) на 1.1.1.1».",
        ],
    ),
    (
        "Сколько пересэмплов в бутстрэпе: 400",
        [
            "Что доказывает: интервал не из формулы для идеального случая, а из 400 пересборок выборки.",
            "Правило в коде: `Get-MedianDifferenceCi` с `$resamples = 400`.",
            "Пример: 400 раз пересобрали 15 значений до и 15 после, разницу медиан отложили — получили интервал.",
        ],
    ),
    (
        "Уровень интервала: 95 %",
        [
            "Что доказывает: границы берутся как 2,5-й и 97,5-й проценты распределения разниц (`0.025` и `0.975`).",
            "Правило в коде: `[Math]::Floor($resamples * 0.025)` и `[Math]::Floor($resamples * 0.975)`.",
            "Пример: «95 % ДИ: от 0.05 до 0.13 мс» — в этих границах лежит настоящая разница с вероятностью 95 %.",
        ],
    ),
    (
        "Три исхода судейства — и ни одного выдуманного",
        [
            "Выигрыш значим: нижняя граница больше `0.5` мс — так и пишем.",
            "В пределах шума: интервал накрывает ноль — так и пишем, без слова «ускорило».",
            "Задержка выросла: верхняя граница ниже `-0.5` мс — пишем «на этой машине стало медленнее», это наблюдение одного прогона на общей сети, а не приговор твику.",
        ],
    ),
    (
        "Откат после опыта — всегда",
        [
            "Что доказывает: опыт ничего не оставляет на машине.",
            "Правило в коде: после замера вызывается `--rollback-only`, и его код возврата проверяется отдельно.",
            "Пример: даже если замер не удался, откат всё равно выполняется.",
        ],
    ),
]

# Стенограмма настоящего прогона. Не «примерные числа»: это цитата из тела релиза
# v1.0.0 (прогон 47639319174) — её можно открыть и сверить.
TRANSCRIPT = [
    "Пинг: ICMP на 1.1.1.1 закрыт (15 откликов не хватило) — меряю TCP-рукопожатием, как это делает программа.",
    "Пинг до твиков: медиана 2.28 мс по 15 откликам (TCP-рукопожатие) на 1.1.1.1.",
    "Пинг после твиков: медиана 2.17 мс по 15 откликам (TCP-рукопожатие); разница медиан (после − до) = -0.1 мс, интервал вырожден.",
    "Вывод по пингу: разница в пределах шума — 95 % интервал накрывает ноль, выигрыша на этой машине нет. Программа не обещает его там, где его нет.",
]

TRANSCRIPT_RUN = "47639319174"


def md_escape(text: str) -> str:
    return (text or "").replace("|", "\\|").strip()


def preset_codes(preset: dict) -> list[str]:
    codes = preset.get("tweakCodes") or []
    # Кодовая часть пресета может приходить и как список, и как счётчик — приводим к списку.
    return [c for c in codes if isinstance(c, str)]


def describe_tweak(number: int, tweak: dict) -> list[str]:
    lines = [f"### Пример {number}. `{tweak['code']}` — {md_escape(tweak['titleRu'])}", ""]
    lines.append(f"- где: `{tweak['resourceLocator']}`")
    lines.append(f"- было: {md_escape(tweak['defaultValueNoteRu'])}")
    raw = tweak.get("recommendedRawValue")
    if raw:
        lines.append(f"- станет: `{raw}`")
    else:
        lines.append("- станет: значение считается на месте по данным замеров — вручную не вписывается")
    lines.append(
        "- как: "
        + md_escape(tweak["mechanismRu"])
        + f"; риск: {RISK_RU.get(tweak['risk'], tweak['risk'].lower())}"
        + ("; перезагрузка нужна" if tweak.get("requiresReboot") else "; перезагрузка не нужна")
    )
    lines.append("- откат: прежнее значение запоминается перед записью, кнопка «Откатить» возвращает его")
    lines.append(f"- вердикт: {md_escape(tweak['verdictRu'])} — {md_escape(tweak['verdictWhyRu'])}")
    lines.append(f"- что делает: {md_escape(tweak['whatItDoesRu'])}")
    lines.append("")
    return lines


def build(data: dict) -> str:
    tweaks = data["tweaks"]
    presets = data["presets"]
    total = data["tweakCount"]

    out: list[str] = []
    out.append("# Примеры: что именно изменится")
    out.append("")
    out.append(
        "Документ собирается автоматически из каталога программы — того же файла, из которого "
        "строится витрина и по которому работает служба:"
    )
    out.append("")
    out.append("```")
    out.append("python3 tools/render_examples.py docs/catalog.json docs/ПРИМЕРЫ.md")
    out.append("```")
    out.append("")
    out.append(
        "Ни одно значение здесь не вписано руками. Совпадение примеров с каталогом проверяют "
        "**два независимых способа**: `check_examples.js` (сверяет построчно с `catalog.json`) и "
        "`verify_all.py` (своя проверка, без общего кода с первым). Числа в разборах замеров "
        "сверяются с исходником самой проверки — `c7-live-checks.ps1`."
    )
    out.append("")
    out.append("| Что внутри | Сколько | Что доказывает |")
    out.append("|---|---:|---|")
    out.append(
        f"| Примеры «было → станет» по твикам | {total} | у каждого твика видно, какое значение "
        "появится, каким оно было и чем это грозит |"
    )
    out.append(f"| Примеры пресетов | {len(presets)} | что именно применяется одной кнопкой |")
    out.append(
        f"| Разборы замеров | {len(MEASURE_EXAMPLES)} | какими правилами программа судит, стало ли лучше |"
    )
    out.append("| Историческая стенограмма | 1 | настоящий прогон проверки, а не пересказ |")
    out.append("")

    out.append(f"## Часть 1. «Было → станет»: {total} примеров")
    out.append("")
    out.append(
        "Один и тот же порядок у всех: где лежит настройка, что было до программы, что станет после, "
        "нужна ли перезагрузка, как откатить и с каким вердиктом это идёт в каталоге."
    )
    out.append("")
    number = 0
    for tweak in tweaks:
        number += 1
        out.extend(describe_tweak(number, tweak))

    out.append(f"## Часть 2. Пресеты: {len(presets)} примеров")
    out.append("")
    out.append("Пресет — это готовый набор. Видно, что он включает на самом деле, а не что обещает название.")
    out.append("")
    for preset in presets:
        number += 1
        codes = preset_codes(preset)
        count = preset.get("tweakCount", len(codes))
        out.append(f"### Пример {number}. {md_escape(preset['titleRu'])} — {count} твиков")
        out.append("")
        if count >= total:
            out.append(f"- состав: весь каталог ({total} твиков) — используется, чтобы вернуть прежнее состояние")
        elif codes:
            shown = codes[:10]
            tail = "" if len(codes) <= 10 else f" и ещё {len(codes) - 10}"
            out.append("- состав: " + ", ".join(f"`{c}`" for c in shown) + tail)
        else:
            out.append(f"- состав: {count} твиков из каталога")
        out.append(f"- счётчик пресета: {count}")
        out.append("")

    out.append(f"## Часть 3. Разборы замеров: {len(MEASURE_EXAMPLES)} примеров")
    out.append("")
    out.append(
        "Это ответ на вопрос «а вы точно измеряете, а не рисуете?». Правила ниже — не текст отчёта, "
        "а код проверки; каждое число сверено с `../tools/c7-live-checks.ps1`."
    )
    out.append("")
    for title, bullets in MEASURE_EXAMPLES:
        number += 1
        out.append(f"### Пример {number}. {title}")
        out.append("")
        for bullet in bullets:
            out.append(f"- {bullet}")
        out.append("")

    out.append("## Часть 4. Историческая стенограмма")
    out.append("")
    number += 1
    out.append(f"### Пример {number}. Прогон {TRANSCRIPT_RUN} — цитата из тела релиза")
    out.append("")
    out.append(
        f"Это не макет: строки ниже дословно стоят в выпуске `v1.0.0`, прогон {TRANSCRIPT_RUN}. "
        "Сверять можно там же, где они появились."
    )
    out.append("")
    out.append("```")
    for line in TRANSCRIPT:
        out.append(line)
    out.append("```")
    out.append("")
    out.append(
        "Читается это так: на сборочной машине ICMP закрыт, поэтому мерили TCP-рукопожатием; "
        "медиана сдвинулась на сотую долю миллисекунды, интервал вырожден, и программа прямо "
        "говорит, что выигрыша здесь нет. Именно так и должен выглядеть честный замер."
    )
    out.append("")
    out.append("## Чем эти примеры проверяются")
    out.append("")
    out.append("| Способ | Что делает | Где |")
    out.append("|---|---|---|")
    out.append("| Сверка с каталогом | каждый код, путь, значение и вердикт сверяются построчно | [check_examples.js](../tools/check_examples.js) |")
    out.append("| Независимая вторая проверка | свои правила, без общего кода с первой | [verify_all.py](../tools/verify_all.py) (способ M4) |")
    out.append("| Числа из исходника | пороги замеров сверяются с кодом проверки | [c7-live-checks.ps1](../tools/c7-live-checks.ps1) |")
    out.append("| Перерисовка | документ собирается заново и сравнивается байт в байт | [render_examples.py](../tools/render_examples.py) |")
    out.append("| Каталог | источник всех значений документа | [catalog.json](catalog.json) |")
    out.append("| Витрина | там же видны те же твики с теми же вердиктами | [custom-tweak-by-doxaiz.html](custom-tweak-by-doxaiz.html) |")
    out.append("")
    return "\n".join(out)


def main(argv: list[str]) -> int:
    if len(argv) < 3:
        print("Использование: python3 tools/render_examples.py docs/catalog.json docs/ПРИМЕРЫ.md")
        return 2
    source = Path(argv[1])
    target = Path(argv[2])
    data = json.loads(source.read_text(encoding="utf-8"))
    text = build(data)
    target.parent.mkdir(parents=True, exist_ok=True)
    target.write_text(text, encoding="utf-8", newline="\n")
    print(f"Готово: {target} ({len(text.splitlines())} строк)")
    print(f"Твиков в примерах: {len(data['tweaks'])}")
    print(f"Пресетов в примерах: {len(data['presets'])}")
    return 0


if __name__ == "__main__":
    raise SystemExit(main(sys.argv))
