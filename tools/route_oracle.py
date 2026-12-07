#!/usr/bin/env python3
"""Независимый расчёт выбора маршрута — оракул для настоящего кода.

Зачем. В программе маршрут выбирает C# (RouteScorer + RouteSelector). Проверять его тем же
кодом бессмысленно: ошибка в формуле подтвердит себя. Поэтому здесь формула написана заново,
на Python, по описанию в документации и по весам из каталога. Дальше два независимых расчёта
сверяются:

  * тест `RouteScenarioProofTests` гоняет настоящий C# по сценариям и сравнивает с `expected`;
  * `tools/render_route_examples.py` печатает те же числа в человеческих примерах.

Совпали — значит, код делает то, что обещает документация. Разошлись — настоящая находка.

Запуск:
    python3 tools/route_oracle.py --emit docs/route-scenarios.json     # пересчитать ожидания
    python3 tools/route_oracle.py --check docs/route-scenarios.json    # сверить и показать таблицу
"""

import json
import sys
from pathlib import Path

if hasattr(sys.stdout, "reconfigure"):
    sys.stdout.reconfigure(encoding="utf-8", errors="replace")

ROOT = Path(__file__).resolve().parent.parent
CATALOG = ROOT / "docs" / "catalog.json"
REL_TRAFFIC_FEC_PERCENT = 100.0      # дублирование пакетов примерно удваивает трафик
RELAY_WORTHWHILE_POINTS = 1.0        # порог «выигрыш не в пределах погрешности»


def weights_and_thresholds() -> tuple[dict, dict]:
    """Веса берём из каталога: там их видит пользователь, и там же их правит настройка."""
    data = json.loads(CATALOG.read_text(encoding="utf-8"))
    return data["routing"]["weights"], data["routing"]["thresholds"]


def score(candidate: dict, weights: dict, thresholds: dict, extra_traffic: float) -> dict:
    """Балл маршрута по той же формуле, что в RouteScorer. Меньше — лучше."""
    if not candidate.get("measurable", True):
        return {"eligible": False, "score": None, "whyRu": "измерить задержку не удалось"}

    rtt = candidate["rttMs"]
    jitter = candidate.get("jitterMs")
    loss = candidate.get("lossPercent")
    hops = candidate.get("hops", 1)

    if loss is not None and loss > thresholds["maxLossPercent"]:
        return {"eligible": False, "score": None,
                "whyRu": f"потери {loss:g} % выше порога {thresholds['maxLossPercent']:g} %"}
    if jitter is not None and jitter > thresholds["maxJitterMs"]:
        return {"eligible": False, "score": None,
                "whyRu": f"разброс {jitter:g} мс выше порога {thresholds['maxJitterMs']:g} мс"}
    if rtt > thresholds["maxRttMs"]:
        return {"eligible": False, "score": None,
                "whyRu": f"задержка {rtt:g} мс выше порога {thresholds['maxRttMs']:g} мс"}

    total = rtt * weights["perRttMs"]
    if jitter is not None:
        total += jitter * weights["perJitterMs"]
    if loss is not None:
        total += loss * loss * weights["perLossPercentSquared"]
    total += max(0, hops - 1) * weights["perHop"]

    if candidate.get("relay"):
        load = candidate.get("loadPercent", 0.0)
        total += max(0.0, load - 50.0) * weights["perNodeLoadOver50"]
        total += max(0.0, extra_traffic) * weights["perExtraTrafficPercent"]

    return {"eligible": True, "score": round(total, 2), "whyRu": ""}


def choose(scenario: dict, weights: dict, thresholds: dict) -> dict:
    """Выбор маршрута по той же логике, что в RouteSelector, включая порог выигрыша релея."""
    candidates = scenario["candidates"]
    mode = scenario["mode"]

    extra_traffic = REL_TRAFFIC_FEC_PERCENT if mode == "MultipathRedundantFec" else 0.0
    if extra_traffic > scenario.get("maxAcceptedExtraTrafficPercent", 0):
        extra_traffic = 0.0

    scores: dict[str, dict] = {}
    for candidate in candidates:
        per_candidate_traffic = extra_traffic if candidate.get("relay") else 0.0
        scores[candidate["pathId"]] = score(candidate, weights, thresholds, per_candidate_traffic)

    def eligible_scores() -> list[tuple[str, float]]:
        return [(pid, s["score"]) for pid, s in scores.items() if s["eligible"]]

    direct_id = next((c["pathId"] for c in candidates if not c.get("relay")), None)
    direct_score = scores.get(direct_id) if direct_id else None

    def pack(selected: str | None, reason: str, why: str) -> dict:
        return {
            "hasRoute": selected is not None,
            "selectedPathId": selected,
            "reason": reason,
            "whyRu": why,
            "scores": {pid: s["score"] for pid, s in scores.items()},
            "ineligible": {pid: s["whyRu"] for pid, s in scores.items() if not s["eligible"]},
        }

    if not candidates:
        return pack(None, "none", "кандидатов нет")

    if mode == "DirectOnly":
        if direct_score is not None and direct_score["eligible"]:
            return pack(direct_id, "direct", "режим «только напрямую»: используется прямое подключение")
        return pack(None, "none", "прямой путь непригоден, а релей запрещён режимом «только напрямую»")

    eligible = sorted(eligible_scores(), key=lambda item: item[1])
    if not eligible:
        return pack(None, "none", "ни один маршрут не прошёл проверку пригодности")

    best_id, best_score = eligible[0]
    best_candidate = next(c for c in candidates if c["pathId"] == best_id)

    if not best_candidate.get("relay"):
        return pack(best_id, "direct", "прямое подключение оказалось лучшим")

    if direct_score is not None and direct_score["eligible"]:
        improvement = round(direct_score["score"] - best_score, 2)
        if improvement < RELAY_WORTHWHILE_POINTS:
            return pack(direct_id, "relay-not-worthwhile",
                        f"релей выигрывает {improvement:.2f} балла — меньше порога "
                        f"{RELAY_WORTHWHILE_POINTS:.2f}, остаёмся на прямом пути")
        return pack(best_id, "relay",
                    f"релей выигрывает {improvement:.2f} балла относительно прямого пути")

    return pack(best_id, "relay", "прямой путь непригоден, выбран релей")


def solve(document: dict) -> list[dict]:
    weights, thresholds = weights_and_thresholds()
    rows = []
    for scenario in document["scenarios"]:
        result = choose(scenario, weights, thresholds)
        result["id"] = scenario["id"]
        result["titleRu"] = scenario["titleRu"]
        rows.append(result)
    return rows


def main(argv: list[str]) -> int:
    if len(argv) < 3 or argv[1] not in ("--emit", "--check"):
        print(__doc__)
        return 2

    path = Path(argv[2])
    document = json.loads(path.read_text(encoding="utf-8"))
    rows = solve(document)

    if argv[1] == "--emit":
        for scenario, row in zip(document["scenarios"], rows):
            scenario["expected"] = {
                "hasRoute": row["hasRoute"],
                "selectedPathId": row["selectedPathId"],
                "reason": row["reason"],
                "whyRu": row["whyRu"],
                "scores": row["scores"],
            }
        path.write_text(json.dumps(document, ensure_ascii=False, indent=2) + "\n",
                        encoding="utf-8", newline="\n")
        print(f"Пересчитано ожиданий: {len(rows)} → {path}")

    problems = []
    print(f"{'№':>2}  {'сценарий':38} {'выбран':16} баллы")
    for index, (scenario, row) in enumerate(zip(document["scenarios"], rows), start=1):
        expected = scenario.get("expected") or {}
        chosen = row["selectedPathId"] or "нет маршрута"
        print(f"{index:>2}  {scenario['titleRu'][:38]:38} {chosen:16} "
              + ", ".join(f"{pid}={value}" for pid, value in row["scores"].items()))

        if argv[1] == "--check":
            if not expected:
                problems.append(f"{scenario['id']}: нет блока expected — запустите --emit")
                continue
            if expected.get("hasRoute") != row["hasRoute"]:
                problems.append(f"{scenario['id']}: hasRoute {expected.get('hasRoute')} ≠ {row['hasRoute']}")
            if expected.get("selectedPathId") != row["selectedPathId"]:
                problems.append(f"{scenario['id']}: выбран {expected.get('selectedPathId')}, "
                                f"а расчёт даёт {row['selectedPathId']}")
            for path_id, value in row["scores"].items():
                if expected.get("scores", {}).get(path_id) != value:
                    problems.append(f"{scenario['id']}/{path_id}: балл {expected.get('scores', {}).get(path_id)} ≠ {value}")

    if argv[1] == "--check":
        print()
        print(f"=== сценариев {len(rows)}, расхождений {len(problems)} ===")
        for problem in problems:
            print("  ✗ " + problem)
        if not problems:
            print("  все ожидания совпали с независимым расчётом")
        return 0 if not problems else 1

    return 0


if __name__ == "__main__":
    raise SystemExit(main(sys.argv))
