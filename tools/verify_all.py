#!/usr/bin/env python3
"""Разные способы проверки — одной матрицей.

Зачем это отдельно от check_app_site.js / check_ui_preview.js / check_examples.js.

Те проверки хороши, но у них общий недостаток: если в них самих ошибка, они «подтвердят»
ошибку и ничего не заметят. Поэтому здесь собраны методы, которые **не делят код** с теми
проверками и проверяют те же факты с другой стороны:

  M1  Перерисовка витрины во временную папку и сравнение с файлом в репозитории.
      Доказывает, что страница в docs/ — результат генератора, а не правка руками.
  M2  То же для подробного макета интерфейса.
  M3  Инварианты каталога: коды уникальны, пресеты ссылаются только на существующие
      твики, счётчики сходятся, веса фокусов дают ровно каталог.
  M4  Примеры ↔ каталог: свой разбор docs/ПРИМЕРЫ.md, без общего кода с check_examples.js.
  M5  Заглушки: TODO/XXX/«???»/undefined/NaN и подобное в документах и инструментах.
  M6  Относительные ссылки во всех docs/*.md ведут на существующие файлы.
  M7  Витрина ↔ каталог: карточек столько же, сколько твиков; у каждой своё название
      и свой путь; придуманных карточек нет.
  M8  Число автотестов на страницах совпадает с фактическим (если оно передано).
  M9  Перерисовка документа с примерами: он тоже продукт генератора, а не рукопись.
  M10 Примеры маршрутов: независимый расчёт, документ и перерисовка совпадают.
  M11 Предполётная проверка (tools/preflight.py) как отдельный способ: она судит не продукт,
      а сами файлы — синтаксис, имена, якоря, решения, — и потому не делит код ни с одним
      из методов выше. Её провал означает «файл сломан», а не «факт не сошёлся».

  --selftest    Проверка самих проверок: во временную копию подкладывается заведомо
                испорченный файл (повторяющийся код, чужое значение, битая ссылка,
                пропавшая карточка), и метод обязан это поймать. Если проверка не
                краснеет на подделке — она ничего не проверяет.

Запуск:
    python3 tools/verify_all.py                 # все методы, кроме M8
    python3 tools/verify_all.py --tests 1408    # плюс сверка числа автотестов
    python3 tools/verify_all.py --selftest      # доказать, что проверки ловят подделку
"""

import html as html_lib
import json
import re
import subprocess
import sys
import tempfile
from pathlib import Path

if hasattr(sys.stdout, "reconfigure"):
    sys.stdout.reconfigure(encoding="utf-8", errors="replace")

ROOT = Path(__file__).resolve().parent.parent
DOCS = ROOT / "docs"
TOOLS = ROOT / "tools"
SITE = DOCS / "custom-tweak-by-doxaiz.html"
PREVIEW = DOCS / "pingforge-ui-preview.html"
CATALOG = DOCS / "catalog.json"
CHANGELOG_FILE = ROOT / "CHANGELOG.md"
EXAMPLES = DOCS / "ПРИМЕРЫ.md"

# В документах заглушкой считается и «undefined»/«NaN» (число не посчиталось), а в коде
# эти слова — обычные имена значений, поэтому для инструментов список короче.
DOC_PLACEHOLDERS = ["TODO", "FIXME", "XXX", "???", "undefined", "NaN", "⟨", "lorem ipsum"]
CODE_PLACEHOLDERS = ["TODO", "FIXME", "XXX", "???", "⟨", "lorem ipsum"]

# Файлы, которые сами объявляют список заглушек, не проверяют на заглушки: иначе проверка
# находила бы собственный список и падала на себе же.
SELF_DECLARING = {"verify_all.py", "check_examples.js"}


class Fail(Exception):
    pass


def read(path: Path) -> str:
    return path.read_text(encoding="utf-8", errors="replace")


def catalog() -> dict:
    return json.loads(read(CATALOG))


def render(script: str, out: Path, extra: list[str], source: Path | None = None) -> Path:
    """Перерисовать страницу во временную папку. Ошибка скрипта — это провал метода."""
    cmd = [sys.executable, str(TOOLS / script), str(source or CATALOG), str(out)] + extra
    done = subprocess.run(cmd, capture_output=True, text=True, encoding="utf-8", errors="replace")
    if done.returncode != 0:
        raise Fail(f"{script} завершился с кодом {done.returncode}: {(done.stderr or done.stdout)[-300:]}")
    if not out.exists():
        raise Fail(f"{script} не создал {out.name}")
    return out


def diff_with(docs_file: Path, rendered: Path) -> None:
    """Файл в репозитории должен совпадать с перерисовкой символ в символ."""
    committed = read(docs_file)
    fresh = read(rendered)
    if committed == fresh:
        return
    limit = min(len(committed), len(fresh))
    at = next((i for i in range(limit) if committed[i] != fresh[i]), limit)
    line = committed.count("\n", 0, at) + 1
    raise Fail(
        f"{docs_file.name} расходится с перерисовкой около строки {line}: "
        f"в репозитории «{committed[at:at + 60].strip()[:60]}», в перерисовке «{fresh[at:at + 60].strip()[:60]}»"
    )


# ── M1, M2: перерисовка ─────────────────────────────────────────────────────────────────────
def m1_site_redraw(tmp: Path, tests: int) -> str:
    diff_with(SITE, render("render_app_site.py", tmp / "site.html", []))
    return "витрина совпала с перерисовкой"


def m2_preview_redraw(tmp: Path, tests: int) -> str:
    """Макет собран с числом автотестов из журнала прогона. Если число не передали, берём его
    из самого файла — иначе перерисовка честно разошлась бы с репозиторием не по делу."""
    count = tests
    note = ""
    if count <= 0:
        match = re.search(r'data-tests="(\d+)"', read(PREVIEW))
        if match:
            count = int(match.group(1))
            note = f" (число тестов {count} взято из самого макета)"
    extra = ["--tests", str(count)] if count > 0 else []
    diff_with(PREVIEW, render("render_ui_preview.py", tmp / "preview.html", extra))
    return "макет совпал с перерисовкой" + note


# ── M3: инварианты каталога ────────────────────────────────────────────────────────────────
def m3_catalog_invariants(tmp: Path, tests: int) -> str:
    data = catalog()
    tweaks = data["tweaks"]
    codes = [t["code"] for t in tweaks]

    duplicates = sorted({c for c in codes if codes.count(c) > 1})
    if duplicates:
        raise Fail("повторяющиеся коды: " + ", ".join(duplicates))
    if data["tweakCount"] != len(tweaks):
        raise Fail(f"tweakCount={data['tweakCount']}, а твиков {len(tweaks)}")

    known = set(codes)
    for preset in data["presets"]:
        listed = preset.get("tweakCodes") or []
        unknown = [c for c in listed if c not in known]
        if unknown:
            raise Fail(f"пресет {preset['preset']} ссылается на несуществующие твики: {unknown[:3]}")
        if listed and preset.get("tweakCount") != len(listed):
            raise Fail(f"пресет {preset['preset']}: tweakCount={preset.get('tweakCount')}, кодов {len(listed)}")

    focus_sum = sum(f["count"] for f in data.get("focusCounts") or [])
    if focus_sum != len(tweaks):
        raise Fail(f"сумма фокусов {focus_sum} ≠ числа твиков {len(tweaks)}")

    for t in tweaks:
        for field in ("resourceLocator", "defaultValueNoteRu", "verdictRu", "whatItDoesRu"):
            if not str(t.get(field) or "").strip():
                raise Fail(f"{t['code']}: пустое поле {field}")

    if data["catalogProblems"] or data["safetyProblems"]:
        raise Fail("в каталоге есть проблемы: " + str(data["catalogProblems"] + data["safetyProblems"]))
    return f"{len(tweaks)} твиков, {len(data['presets'])} пресетов, коды уникальны"


# ── M4: примеры ↔ каталог, свой разбор ─────────────────────────────────────────────────────
def m4_examples(tmp: Path, tests: int) -> str:
    if not EXAMPLES.exists():
        raise Fail("нет docs/ПРИМЕРЫ.md — примеры не собраны")
    text = read(EXAMPLES)
    data = catalog()

    # Свой разбор: режем документ по заголовкам «### Пример N.» и ищем в каждом блоке
    # значения каталога. Никакого общего кода с check_examples.js здесь нет.
    blocks: dict[str, str] = {}
    parts = re.split(r"^### Пример \d+\. ", text, flags=re.MULTILINE)[1:]
    for part in parts:
        head, _, body = part.partition("\n")
        match = re.search(r"`([A-Z0-9_]{3,})`", head)
        if match:
            blocks.setdefault(match.group(1), head + "\n" + body)

    missing = [t["code"] for t in data["tweaks"] if t["code"] not in blocks]
    if missing:
        raise Fail(f"нет примера для {len(missing)} твиков: {', '.join(missing[:5])}")

    for t in data["tweaks"]:
        block = blocks[t["code"]]
        if t["resourceLocator"] not in block:
            raise Fail(f"{t['code']}: в примере другой путь, чем в каталоге")
        if t["defaultValueNoteRu"].strip() not in block:
            raise Fail(f"{t['code']}: «было» в примере расходится с каталогом")
        raw = t.get("recommendedRawValue")
        if raw and f"`{raw}`" not in block:
            raise Fail(f"{t['code']}: в примере нет рекомендованного значения {raw}")
    return f"{len(blocks)} примеров сверены с каталогом (свой разбор)"


# ── M5: заглушки ───────────────────────────────────────────────────────────────────────────
def m5_placeholders(tmp: Path, tests: int) -> str:
    docs = sorted(DOCS.glob("*.md"))
    code = [p for p in TOOLS.iterdir()
            if p.suffix in (".py", ".js") and p.name not in SELF_DECLARING]
    found = []
    for path, words in [(p, DOC_PLACEHOLDERS) for p in docs] + [(p, CODE_PLACEHOLDERS) for p in code]:
        text = read(path)
        for word in words:
            if word in text:
                found.append(f"{path.name}: «{word}»")
    if found:
        raise Fail("заглушки в файлах: " + "; ".join(found[:5]))
    return f"{len(docs) + len(code)} файлов без заглушек"


# ── M6: относительные ссылки в документах ──────────────────────────────────────────────────
def m6_links(tmp: Path, tests: int) -> str:
    broken = []
    checked = 0
    for path in sorted(DOCS.glob("*.md")):
        for href in re.findall(r"\]\(([^)\s]+)\)", read(path)):
            if re.match(r"^(https?:|mailto:|#)", href):
                continue
            target = href.split("#")[0]
            if not target:
                continue
            checked += 1
            if not (DOCS / target).exists():
                broken.append(f"{path.name} → {href}")
    if broken:
        raise Fail("битые ссылки: " + "; ".join(broken[:5]))
    return f"{checked} ссылок ведут на существующие файлы"


# ── M7: витрина ↔ каталог ─────────────────────────────────────────────────────────────────
def m7_site_cards(tmp: Path, tests: int) -> str:
    """Витрина собрана из каталога: карточек столько же, и в каждой — своё название и свой путь."""
    html = read(SITE)
    data = catalog()
    cards = html.count('<article class="tw')
    if cards != data["tweakCount"]:
        raise Fail(f"карточек на витрине {cards}, твиков в каталоге {data['tweakCount']}")

    for t in data["tweaks"]:
        if f'class="tw-title">{t["titleRu"]}<' not in html:
            raise Fail(f"{t['code']}: карточки с названием «{t['titleRu']}» на витрине нет")
        locator = t["resourceLocator"]
        if locator not in html and html_lib.escape(locator) not in html:
            raise Fail(f"{t['code']}: путь «{t['resourceLocator']}» на витрину не попал")

    # Обратная сторона: название в карточке, которого нет в каталоге, — придуманный твик.
    known = {t["titleRu"] for t in data["tweaks"]}
    shown = set(re.findall(r'class="tw-title">([^<]+)<', html))
    strangers = sorted(t for t in shown if t not in known)
    if strangers:
        raise Fail(f"на витрине карточки, которых нет в каталоге: {strangers[:3]}")
    return f"{cards} карточек, у каждой своё название и свой путь из каталога"


# ── M8: число автотестов ──────────────────────────────────────────────────────────────────
def m8_test_count(tmp: Path, tests: int) -> str:
    """Число автотестов берётся из журнала прогона, а не вписывается руками.

    Проверяются два места, где это число обещают человеку: страница макета и верхний раздел
    журнала изменений — он же тело релиза. Второе нашлось на живой ошибке: в теле релиза
    стояло 1 424, когда прогон давал 1 425, и заметить это было нечем.
    """
    if tests <= 0:
        return "пропущено: число тестов не передано"
    preview = read(PREVIEW)
    if str(tests) not in preview:
        raise Fail(f"в макете нет фактического числа автотестов ({tests})")
    if "12 тестов" in preview:
        raise Fail("в макете осталось устаревшее «12 тестов»")

    changelog = read(ROOT / "CHANGELOG.md")
    sections = re.split(r"^## \[", changelog, flags=re.MULTILINE)
    if len(sections) < 2:
        raise Fail("в CHANGELOG.md нет разделов версий")

    # Берётся только верхний раздел: ниже история, и её числа обязаны оставаться прежними.
    current = sections[1]
    claimed = re.findall(r"Автотестов стало ([\d\s\u00a0]+)", current)
    if not claimed:
        raise Fail("в текущем разделе CHANGELOG.md нет строки «Автотестов стало N»")
    # Верхний раздел копится кругами: в нём есть и прошлые числа («стало 1 412»), и они —
    # история того круга. Текущее число называет последняя такая строка раздела.
    latest = int(re.sub(r"\D", "", claimed[-1]))
    if latest != tests:
        raise Fail(f"тело релиза называет {latest} автотестов, а в прогоне {tests}")
    return f"макет и тело релиза называют {tests} автотестов — столько же, сколько в журнале прогона"


# ── проверка самих проверок ───────────────────────────────────────────────────────────────
# Каждая пара — «испортить файл так» → «метод обязан упасть». Проверка, которая не краснеет
# на подделке, бесполезна: она подтверждает всё, что ей покажут.
def selftest() -> int:
    global CATALOG, EXAMPLES, SITE, PREVIEW
    data = catalog()

    broken_catalog = json.loads(read(CATALOG))
    broken_catalog["tweaks"][1]["code"] = broken_catalog["tweaks"][0]["code"]
    catalog_text = json.dumps(broken_catalog, ensure_ascii=False)

    examples_text = read(EXAMPLES)
    first = data["tweaks"][0]
    examples_text = examples_text.replace(
        f"- станет: `{first['recommendedRawValue']}`", "- станет: `999`", 1)

    doc_text = read(DOCS / "АРХИТЕКТУРА.md") + "\nTODO: дописать\n"

    link_text = "# Заголовок\n\nСсылка на несуществующий файл: [нет](НЕТ-ТАКОГО.md)\n"

    # M11 судит файлы, поэтому портить надо настоящий файл: испорченный Python сломал бы саму
    # матрицу, а конфликтный маркер в проверке витрины ловится предполётной проверкой и ничем
    # больше — ни одна проверка продукта на него не смотрит.
    markers_file = TOOLS / "check_examples.js"

    # M8 проверяет число автотестов в теле релиза: подделка — заведомо чужое число в верхнем разделе.
    changelog_text = re.sub(r"Автотестов стало [\d\s\u00a0]+", "Автотестов стало 987654 ", read(CHANGELOG_FILE), count=1)

    site_text = read(SITE)
    gone = data["tweaks"][5]["titleRu"]
    site_text = site_text.replace(f'class="tw-title">{gone}<', 'class="tw-title">Удалено<', 1)

    cases = [
        ("M3", "в каталоге два одинаковых кода", lambda tmp: patch(CATALOG, catalog_text), m3_catalog_invariants),
        ("M4", "в примере чужое значение", lambda tmp: patch(EXAMPLES, examples_text), m4_examples),
        ("M5", "в документ дописали TODO", lambda tmp: patch(DOCS / "АРХИТЕКТУРА.md", doc_text), m5_placeholders),
        ("M6", "ссылка ведёт в никуда", lambda tmp: patch(DOCS / "АРХИТЕКТУРА.md", link_text), m6_links),
        ("M7", "с витрины пропала карточка", lambda tmp: patch(SITE, site_text), m7_site_cards),
        # Маркер собирается по частям: если написать его целиком, предполётная проверка найдёт
        # его в этом файле и покраснеет на самом деле — правильное поведение, но не тот случай.
        ("M8", "в теле релиза чужое число тестов",
         lambda tmp: patch(CHANGELOG_FILE, changelog_text), lambda tmp, tests: m8_test_count(tmp, 987654)),
        ("M11", "в скрипт попал конфликтный маркер",
         lambda tmp: patch(markers_file, read(markers_file) + "\n// " + "<" * 7 + " HEAD\n"), m11_preflight),
    ]

    originals = {path: read(path) for path in
                 {CATALOG, EXAMPLES, SITE, DOCS / "АРХИТЕКТУРА.md", markers_file, CHANGELOG_FILE}}
    caught = 0
    print("Проверка проверок: подкладываю заведомо испорченные файлы")
    with tempfile.TemporaryDirectory() as tmpdir:
        for code, what, break_it, method in cases:
            break_it(Path(tmpdir))
            try:
                method(Path(tmpdir), 0)
                verdict = "НЕ ПОЙМАЛА — проверка бесполезна"
            except Fail:
                verdict = "поймала"
                caught += 1
            except Exception as error:  # упасть по другой причине — тоже не считается
                verdict = f"упала не по делу: {type(error).__name__}"
            print(f"  {code}  {what.ljust(34)}  {verdict}")
            restore(originals)

    print()
    print(f"=== поймано {caught} из {len(cases)} подделок ===")
    return 0 if caught == len(cases) else 1


def patch(path: Path, text: str) -> None:
    path.write_text(text, encoding="utf-8", newline="\n")


def restore(originals: dict) -> None:
    for path, text in originals.items():
        path.write_text(text, encoding="utf-8", newline="\n")


# ── M9: перерисовка примеров ───────────────────────────────────────────────────────────────
def m9_examples_redraw(tmp: Path, tests: int) -> str:
    """Примеры собираются из каталога: значит, документ обязан совпасть с перерисовкой."""
    diff_with(EXAMPLES, render("render_examples.py", tmp / "examples.md", []))
    return "примеры совпали с перерисовкой"


# ── M10: примеры маршрутов ────────────────────────────────────────────────────────────────
def m10_route_examples(tmp: Path, tests: int) -> str:
    """Маршрут выбирает код на C#; здесь тот же выбор считается заново на Python, и документ
    обязан совпасть с этим расчётом. Плюс перерисовка: документ — продукт генератора."""
    sys.path.insert(0, str(TOOLS))
    import route_oracle  # noqa: PLC0415 — импорт внутри: матрица работает и без маршрутов

    scenarios_path = DOCS / "route-scenarios.json"
    doc_path = DOCS / "ПРИМЕРЫ-МАРШРУТОВ.md"
    if not scenarios_path.exists() or not doc_path.exists():
        raise Fail("нет docs/route-scenarios.json или docs/ПРИМЕРЫ-МАРШРУТОВ.md")

    document = json.loads(read(scenarios_path))
    results = route_oracle.solve(document)
    doc = read(doc_path)

    def shown(value: float) -> set[str]:
        return {f"{value:.2f}", f"{value:.2f}".rstrip("0").rstrip("."), str(round(value, 2))}

    # Разборы идут разделами «### Пример N. <название>»; сводная таблица сверху в проверку не входит,
    # иначе балл из чужого разбора мог бы «подтвердить» неверный.
    parts = re.split(r"^### Пример \d+\. ", doc, flags=re.MULTILINE)[1:]
    sections = {part.split("\n", 1)[0].strip(): part for part in parts}

    problems = []
    for scenario, result in zip(document["scenarios"], results):
        title = scenario["titleRu"]
        if title not in sections:
            problems.append(f"{scenario['id']}: разбора нет в документе")
            continue
        section = sections[title]

        chosen = result["selectedPathId"] or "нет маршрута"
        if chosen not in section:
            problems.append(f"{scenario['id']}: в примере не назван выбранный маршрут {chosen}")
        for path_id, value in result["scores"].items():
            if value is not None and not any(text in section for text in shown(value)):
                problems.append(f"{scenario['id']}/{path_id}: балла {value} нет в примере")

    if problems:
        raise Fail("; ".join(problems[:5]))

    diff_with(doc_path, render("render_route_examples.py", tmp / "routes.md", [], source=scenarios_path))
    return f"{len(results)} разборов совпали с независимым расчётом и с перерисовкой"


# ── M11: предполётная проверка ────────────────────────────────────────────────────────────
def m11_preflight(tmp: Path, tests: int) -> str:
    """Предполётная проверка отдельным способом.

    Она смотрит на другое, чем M1–M10: те сверяют факты о продукте, а эта — целы ли сами файлы
    (синтаксис, имена для Windows, якоря, проекты в решении). Общего кода с методами выше у неё
    нет, поэтому её «ок» добавляет к картине что-то новое, а не повторяет уже сказанное.
    """
    script = TOOLS / "preflight.py"
    if not script.exists():
        raise Fail("нет tools/preflight.py — предполётной проверки не существует")
    done = subprocess.run([sys.executable, str(script)], capture_output=True, text=True,
                          encoding="utf-8", errors="replace")
    if done.returncode != 0:
        broken = [line.strip() for line in done.stdout.splitlines() if "ПРОВАЛ" in line]
        raise Fail("предполётная проверка нашла поломку: " + ("; ".join(broken[:3]) or done.stdout[-200:]))
    count = re.search(r"=== проверок (\d+)", done.stdout)
    if not count:
        raise Fail("предполётная проверка не сказала, сколько проверок сделала")
    return f"{count.group(1)} проверок файлов, провалов 0"


METHODS = [
    ("M1", "перерисовка витрины", m1_site_redraw),
    ("M2", "перерисовка макета", m2_preview_redraw),
    ("M3", "инварианты каталога", m3_catalog_invariants),
    ("M4", "примеры ↔ каталог (свой разбор)", m4_examples),
    ("M5", "заглушки в документах и инструментах", m5_placeholders),
    ("M6", "относительные ссылки в документах", m6_links),
    ("M7", "карточки витрины ↔ каталог", m7_site_cards),
    ("M8", "число автотестов на страницах", m8_test_count),
    ("M9", "перерисовка примеров", m9_examples_redraw),
    # Номер способа двузначный — это нормально: список растёт, а не переписывается.
    ("M10", "примеры маршрутов ↔ независимый расчёт", m10_route_examples),
    ("M11", "предполётная проверка файлов", m11_preflight),
]


def main(argv: list[str]) -> int:
    if "--selftest" in argv:
        return selftest()

    tests = 0
    if "--tests" in argv:
        index = argv.index("--tests")
        if index + 1 < len(argv):
            try:
                tests = int(argv[index + 1])
            except ValueError:
                print("--tests ждёт число")
                return 2

    failures = 0
    rows: list[tuple[str, str, str, str]] = []
    with tempfile.TemporaryDirectory() as tmpdir:
        tmp = Path(tmpdir)
        for code, title, method in METHODS:
            try:
                detail = method(tmp, tests)
                rows.append((code, title, "ок", detail))
            except Fail as error:
                failures += 1
                rows.append((code, title, "ПРОВАЛ", str(error)))
            except Exception as error:  # сломанный метод не должен прятать остальные
                failures += 1
                rows.append((code, title, "ПРОВАЛ", f"{type(error).__name__}: {error}"))

    width = max(len(title) for _, title, _, _ in rows)
    print("Способ  Что проверяет" + " " * (width - len("Что проверяет") + 2) + "Итог")
    for code, title, verdict, detail in rows:
        print(f"  {code}  {title.ljust(width)}  {verdict} — {detail}")
    print()
    print(f"=== способов проверки {len(METHODS)}, провалов {failures} ===")
    if failures == 0:
        print("  все способы сошлись: разные методы подтверждают одно и то же")
    return 0 if failures == 0 else 1


if __name__ == "__main__":
    raise SystemExit(main(sys.argv[1:]))
