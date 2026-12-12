#!/usr/bin/env python3
"""Примеры выбора маршрута: двенадцать разборов «почему выбран именно этот путь».

Документ собирается из docs/route-scenarios.json, а числа в нём считает независимый оракул
(tools/route_oracle.py) — своя реализация формулы, написанная заново. Настоящий код на C#
проверяется теми же сценариями (RouteScenarioProofTests): если C# разойдётся с оракулом,
тест покраснеет, а не «подтвердит» ошибку.

Запуск:
    python3 tools/render_route_examples.py docs/route-scenarios.json docs/ПРИМЕРЫ-МАРШРУТОВ.md
"""

import json
import sys
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent))
from route_oracle import choose, weights_and_thresholds  # noqa: E402  (нужен для расчёта)

if hasattr(sys.stdout, "reconfigure"):
    sys.stdout.reconfigure(encoding="utf-8", errors="replace")

MODE_RU = {
    "DirectOnly": "только напрямую",
    "SingleBestPop": "один лучший узел",
    "MultipathRedundantFec": "дублирование пакетов",
    "AutoFailover": "автопереключение",
}


def num(value) -> str:
    return "—" if value is None else f"{value:.2f}".rstrip("0").rstrip(".")


def build(document: dict) -> str:
    weights, thresholds = weights_and_thresholds()
    scenarios = document["scenarios"]
    results = [choose(scenario, weights, thresholds) for scenario in scenarios]

    out: list[str] = []
    out.append("# Примеры: какой маршрут выберет программа и почему")
    out.append("")
    out.append(
        "Двенадцать разборов на настоящих правилах: задержка, разброс (MAD), потери, число хопов, "
        "загрузка узла и дополнительный трафик. Числа считает независимая реализация формулы "
        "([route_oracle.py](../tools/route_oracle.py)), а настоящий код на C# проверяется теми же "
        "сценариями тестом `RouteScenarioProofTests`."
    )
    out.append("")
    out.append(
        "Программа не обещает выигрыша: если релей проигрывает, она так и говорит — «остаёмся на прямом "
        "пути», а если ни один путь не прошёл пороги — «маршрута нет»."
    )
    out.append("")
    out.append("Источник весов и порогов: " + document.get("weightNoteRu", "").strip())
    out.append("")
    out.append(
        "| Вес | Значение |\n|---|---:|\n"
        f"| задержка, за мс | {num(weights['perRttMs'])} |\n"
        f"| разброс, за мс | {num(weights['perJitterMs'])} |\n"
        f"| потери, за %² | {num(weights['perLossPercentSquared'])} |\n"
        f"| лишний хоп | {num(weights['perHop'])} |\n"
        f"| загрузка узла свыше 50 %, за % | {num(weights['perNodeLoadOver50'])} |\n"
        f"| дополнительный трафик, за % | {num(weights['perExtraTrafficPercent'])} |"
    )
    out.append("")
    out.append(
        f"Пороги пригодности: задержка до {num(thresholds['maxRttMs'])} мс, разброс до "
        f"{num(thresholds['maxJitterMs'])} мс, потери до {num(thresholds['maxLossPercent'])} %. "
        "Маршрут, который их не прошёл, до сравнения баллов не допускается."
    )
    out.append("")
    out.append("## Все двенадцать разборов сразу")
    out.append("")
    out.append("| № | Сценарий | Выбран | Балл |")
    out.append("|---:|---|---|---:|")
    for index, (scenario, result) in enumerate(zip(scenarios, results), start=1):
        chosen = result["selectedPathId"] or "нет маршрута"
        best = result["scores"].get(chosen)
        out.append(f"| {index} | {scenario['titleRu']} | `{chosen}` | {num(best)} |")
    out.append("")

    out.append("## Разборы")
    out.append("")
    for index, (scenario, result) in enumerate(zip(scenarios, results), start=1):
        out.append(f"### Пример {index}. {scenario['titleRu']}")
        out.append("")
        out.append(f"- режим: {MODE_RU.get(scenario['mode'], scenario['mode'])}; "
                   f"предел дополнительного трафика: {num(scenario.get('maxAcceptedExtraTrafficPercent', 0))} %")
        out.append(f"- зачем этот пример: {scenario['whyRu']}")
        out.append("")
        out.append("| Кандидат | Тип | Задержка, мс | Разброс, мс | Потери, % | Хопы | Загрузка, % | Балл |")
        out.append("|---|---|---:|---:|---:|---:|---:|---:|")
        for candidate in scenario["candidates"]:
            score = result["scores"].get(candidate["pathId"])
            out.append(
                f"| {candidate['nameRu']} | "
                + ("релей" if candidate.get("relay") else "прямой") + " | "
                + f"{num(candidate.get('rttMs'))} | {num(candidate.get('jitterMs'))} | "
                + f"{num(candidate.get('lossPercent'))} | {candidate.get('hops', 1)} | "
                + f"{num(candidate.get('loadPercent')) if candidate.get('relay') else '—'} | "
                + f"{num(score) if score is not None else 'не допущен'} |"
            )
        out.append("")
        chosen = result["selectedPathId"] or "нет маршрута"
        out.append(f"- итог: `{chosen}` — {result['whyRu']}.")
        for path_id, reason in (result.get("ineligible") or {}).items():
            out.append(f"- отброшен `{path_id}`: {reason}.")
        out.append("")

    out.append("## Чем эти примеры проверяются")
    out.append("")
    out.append("| Способ | Что доказывает | Где |")
    out.append("|---|---|---|")
    out.append("| Независимый расчёт | формула, написанная заново на Python, даёт те же числа | [route_oracle.py](../tools/route_oracle.py) |")
    out.append("| Настоящий код | C# на тех же сценариях выбирает тот же маршрут и те же баллы | `tests/PingForge.Tests/RouteScenarioProofTests.cs` |")
    out.append("| Веса | веса из каталога совпадают с весами в коде | `RouteScoreWeights.Default` |")
    out.append("| Перерисовка | документ собирается заново и совпадает байт в байт | [render_route_examples.py](../tools/render_route_examples.py) |")
    out.append("| Матрица проверок | те же числа сверяет общий прогон | [verify_all.py](../tools/verify_all.py) (способ M10) |")
    out.append("")
    return "\n".join(out)


def main(argv: list[str]) -> int:
    if len(argv) < 3:
        print("Использование: python3 tools/render_route_examples.py docs/route-scenarios.json docs/ПРИМЕРЫ-МАРШРУТОВ.md")
        return 2
    source = Path(argv[1])
    target = Path(argv[2])
    document = json.loads(source.read_text(encoding="utf-8"))
    text = build(document)
    target.write_text(text, encoding="utf-8", newline="\n")
    print(f"Готово: {target} ({len(text.splitlines())} строк, {len(document['scenarios'])} разборов)")
    return 0


if __name__ == "__main__":
    raise SystemExit(main(sys.argv))
