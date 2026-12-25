#!/usr/bin/env python3
"""Предполётная проверка — та, что можно запустить ДО отправки правок.

Зачем отдельно от всего остального. Остальные проверки отвечают на вопрос «правильный ли
продукт», а эта — «не сломан ли файл». Разница важна: синтаксическая ошибка в скрипте проверок
или в .xaml не видна глазом, и узнаёшь о ней через двадцать минут, когда прогон покраснел.
Такие вещи ловятся за секунду, и ловить их надо до сборки.

Что проверяется (и почему именно это):

  P1  Python: каждый tools/*.py компилируется. Ловит опечатку, незакрытую скобку, потерянный `:`.
  P2  JavaScript: каждый tools/*.js проходит `node --check`. Ловит то же в проверках витрины.
  P3  JSON: каждый .json читается. Ловит потерянную запятую в каталоге и в сценариях.
  P4  XAML: каждый .xaml — правильно построенный XML. Ловит незакрытый тег в окне программы.
  P5  C#: баланс скобок и скобок вызовов вне строк и комментариев; повтор имени метода в одном
      файле (это ошибка компиляции, а не стиль).
  P6  PowerShell: баланс скобок вне строк, here-строк и комментариев; незакрытая кавычка в строке.
  P7  Workflow: без табов, имена шагов не повторяются, отступы кратны двум, каждый упомянутый
      путь в репозитории существует.
  P8  Ссылки в документах и журнале: упомянутые пути репозитория существуют.
  P9  Маркеры незавершённой правки: конфликтные `<<<<<<<` и подобное.

Режим --selftest подкладывает заведомо испорченные файлы и требует, чтобы проверка покраснела:
иначе она подтверждает всё, что ей дадут.

Запуск:
    python3 tools/preflight.py
    python3 tools/preflight.py --selftest
"""

import json
import re
import subprocess
import sys
import tempfile
import xml.etree.ElementTree as ElementTree
from pathlib import Path

if hasattr(sys.stdout, "reconfigure"):
    sys.stdout.reconfigure(encoding="utf-8", errors="replace")

ROOT = Path(__file__).resolve().parent.parent
TOOLS = ROOT / "tools"
SRC = ROOT / "src"
TESTS = ROOT / "tests"
DOCS = ROOT / "docs"
WORKFLOW = ROOT / ".github" / "workflows" / "build.yml"

# Подмена содержимого файла для самопроверки: путь → что «лежит» в файле.
# Проверки читают файлы только через read(), поэтому подделка работает без копий репозитория.
OVERLAY: dict[Path, str] = {}

SKIP_DIRS = {"node_modules", ".git", "bin", "obj", "dist", "art", "test-results"}


class Fail(Exception):
    pass


def read(path: Path) -> str:
    key = path.resolve()
    if key in OVERLAY:
        return OVERLAY[key]
    return path.read_text(encoding="utf-8", errors="replace")


def walk(folder: Path, suffix: str) -> list[Path]:
    if not folder.exists():
        return []
    found = []
    for path in folder.rglob(f"*{suffix}"):
        if any(part in SKIP_DIRS for part in path.parts):
            continue
        found.append(path)
    return sorted(found)


def strip_powershell(text: str) -> str:
    """Убрать комментарии, кавычки и here-строки PowerShell — сканером, а не регулярками.

    Регулярки здесь не годятся: строка вида `Say "#4ade80"` (решётка внутри кавычек) обрывала
    комментарий посреди строки, и проверка «находила» непарную скобку в рабочем скрипте.
    """
    out: list[str] = []
    index = 0
    size = len(text)

    while index < size:
        char = text[index]

        if text.startswith("<#", index):
            index += 2
            while index + 1 < size and not text.startswith("#>", index):
                index += 1
            index += 2
            continue

        if char == "#":
            while index < size and text[index] != "\n":
                index += 1
            continue

        if char == "@" and index + 1 < size and text[index + 1] in "'\"":
            quote = text[index + 1]
            index += 2
            while index + 1 < size and not text.startswith(quote + "@", index):
                index += 1
            index += 2
            out.append('""' if quote == '"' else "''")
            continue

        if char in "\"'":
            quote = char
            index += 1
            while index < size:
                if text[index] == "`":
                    index += 2
                    continue
                if text[index] == quote:
                    if index + 1 < size and text[index + 1] == quote:
                        index += 2
                        continue
                    break
                index += 1
            index += 1
            out.append('""' if quote == '"' else "''")
            continue

        out.append(char)
        index += 1

    return "".join(out)


def strip_csharp(text: str) -> str:
    """Убрать комментарии и строки C#, включая дыры интерполяции.

    Здесь именно сканер с контекстами, а не регулярные выражения. Причина конкретная: в файле
    точки восстановления стоит `$"… {description.Replace("'", "''")} …"` — строка внутри дыры
    интерполяции. Регулярки обрывают её на первой внутренней кавычке и «находят» незакрытую
    скобку в рабочем коде.
    """
    out: list[str] = []
    index = 0
    size = len(text)
    stack: list[dict] = [{"kind": "code", "hole": 0, "interp": False, "verbatim": False}]

    while index < size:
        top = stack[-1]
        char = text[index]

        if top["kind"] == "code":
            if text.startswith("//", index):
                while index < size and text[index] != "\n":
                    index += 1
                continue
            if text.startswith("/*", index):
                index += 2
                while index + 1 < size and not text.startswith("*/", index):
                    index += 1
                index += 2
                continue
            if text.startswith('"""', index):
                index += 3
                while index + 2 < size and not text.startswith('"""', index):
                    index += 1
                index += 3
                out.append('""')
                continue
            if char in "@$" and index + 1 < size and text[index + 1] == '"':
                interp = False
                verbatim = False
                while index < size and text[index] in "@$":
                    if text[index] == "$":
                        interp = True
                    else:
                        verbatim = True
                    index += 1
                index += 1  # открывающая кавычка
                stack.append({"kind": "string", "hole": 0, "interp": interp, "verbatim": verbatim})
                out.append('""')
                continue
            if char == '"':
                index += 1
                stack.append({"kind": "string", "hole": 0, "interp": False, "verbatim": False})
                out.append('""')
                continue
            if char == "\'":
                index += 1
                while index < size:
                    if text[index] == "\\":
                        index += 2
                        continue
                    if text[index] == "\'":
                        break
                    index += 1
                index += 1
                out.append("''")
                continue
            if top["hole"] > 0 and char in "{}":
                if char == "{":
                    top["hole"] += 1
                    out.append(char)
                else:
                    top["hole"] -= 1
                    if top["hole"] == 0:
                        stack.pop()
                    else:
                        out.append(char)
                index += 1
                continue
            out.append(char)
            index += 1
            continue

        # контекст строки
        if top["verbatim"]:
            if text.startswith('""', index):
                index += 2
                continue
            if char == '"':
                stack.pop()
                index += 1
                continue
        else:
            if char == "\\":
                index += 2
                continue
            if char == '"':
                stack.pop()
                index += 1
                continue

        if top["interp"]:
            if text.startswith("{{", index) or text.startswith("}}", index):
                index += 2
                continue
            if char == "{":
                stack.append({"kind": "code", "hole": 1, "interp": False, "verbatim": False})
                index += 1
                continue
        index += 1

    return "".join(out)


def balance(text: str, where: str) -> None:
    pairs = {"{": "}", "(": ")", "[": "]"}
    stack: list[str] = []
    for char in text:
        if char in pairs:
            stack.append(char)
        elif char in pairs.values():
            if not stack or pairs[stack.pop()] != char:
                raise Fail(f"{where}: лишняя закрывающая скобка «{char}»")
    if stack:
        raise Fail(f"{where}: не закрыто {len(stack)} скобок (последняя «{stack[-1]}»)")


# ── P1..P9 ─────────────────────────────────────────────────────────────────────────────────
def p1_python() -> str:
    files = [p for p in TOOLS.iterdir() if p.suffix == ".py"]
    for path in files:
        try:
            compile(read(path), str(path), "exec")
        except SyntaxError as error:
            raise Fail(f"{path.name}:{error.lineno}: {error.msg}") from None
    return f"{len(files)} скриптов компилируются"


def p2_javascript() -> str:
    files = [p for p in TOOLS.iterdir() if p.suffix == ".js"]
    try:
        subprocess.run(["node", "--version"], capture_output=True, check=True)
    except (OSError, subprocess.CalledProcessError):
        return "node не найден — синтаксис JS не проверялся"

    with tempfile.TemporaryDirectory() as tmpdir:
        for path in files:
            copy = Path(tmpdir) / path.name
            copy.write_text(read(path), encoding="utf-8")
            done = subprocess.run(["node", "--check", str(copy)], capture_output=True, text=True,
                                  encoding="utf-8", errors="replace")
            if done.returncode != 0:
                message = (done.stderr or done.stdout).strip().splitlines()
                raise Fail(f"{path.name}: " + (message[1] if len(message) > 1 else message[0]))
    return f"{len(files)} скриптов проходят node --check"


def p3_json() -> str:
    files = [p for p in ROOT.rglob("*.json")
             if not any(part in SKIP_DIRS for part in p.parts) and p.name != "package-lock.json"]
    for path in files:
        try:
            json.loads(read(path))
        except json.JSONDecodeError as error:
            raise Fail(f"{path.relative_to(ROOT)}:{error.lineno}: {error.msg}") from None
    return f"{len(files)} файлов JSON читаются"


def p4_xaml() -> str:
    files = walk(SRC, ".xaml")
    for path in files:
        try:
            ElementTree.fromstring(read(path))
        except ElementTree.ParseError as error:
            raise Fail(f"{path.name}: {error}") from None
    return f"{len(files)} XAML — правильный XML"


def class_spans(code: str) -> list[tuple[str, int, int]]:
    """Границы тел классов: по ним видно, что два метода с одним именем — в одном классе."""
    spans = []
    for match in re.finditer(r"\b(?:class|record|struct)\s+([A-Za-zА-Яа-я_][\w]*)", code):
        brace = code.find("{", match.end())
        if brace < 0:
            continue
        depth = 0
        for index in range(brace, len(code)):
            if code[index] == "{":
                depth += 1
            elif code[index] == "}":
                depth -= 1
                if depth == 0:
                    spans.append((match.group(1), brace, index))
                    break
    return spans


def p5_csharp() -> str:
    files = walk(SRC, ".cs") + walk(TESTS, ".cs")
    problems = []
    for path in files:
        code = strip_csharp(read(path))
        balance(code, path.name)

        spans = class_spans(code)
        for name, start, end in spans:
            body = code[start:end]
            # Вложенный класс живёт в чужом теле, но методы у него свои: его содержимое вырезаем,
            # иначе одноимённый метод вложенного класса выглядел бы дублем внешнего.
            for inner, inner_start, inner_end in spans:
                if inner_start > start and inner_end < end:
                    offset = inner_start - start
                    body = body[:offset] + " " * (inner_end - inner_start + 1) + body[inner_end - start + 1:]
            methods = re.findall(r"public\s+(?:async\s+)?(?:void|Task|Task<[^>]+>)\s+([A-Za-zА-Яа-я_][\w]*)\s*\(([^)]*)\)", body)
            duplicates = {m for m in methods if methods.count(m) > 1}
            if duplicates:
                names = ", ".join(sorted({d[0] for d in duplicates}))
                problems.append(f"{path.name}, класс {name}: {names}")
    if problems:
        raise Fail("повтор метода с теми же параметрами в одном классе: " + "; ".join(problems[:3]))
    return f"{len(files)} файлов C#: скобки сходятся, имена уникальны в своих классах"


# PowerShell читает "$why:" как переменную со двоеточием (как $env:PATH) и падает на разборе
# файла — скрипт не запускается вообще, а виноватым выглядит не тот, кто виноват. Ровно это
# случилось с шагом U: проверка не дошла даже до своего журнала. Правильные области действия
# (env, script, global, using, local, private) написаны так же, поэтому их пропускаем.
PS_SCOPES = {"env", "script", "global", "using", "local", "private"}


def p6_powershell(files=None) -> str:
    if files is None:
        files = walk(TOOLS, ".ps1") + walk(ROOT / "scripts", ".ps1")
    else:
        # Самопроверка подаёт пары «имя — текст»: портить настоящий скрипт нельзя, он нужен целым.
        files = [(name, text) for name, text in files]
    for path in files:
        if isinstance(path, tuple):
            # Самопроверка подаёт пары «имя — текст»: метки у текста в памяти нет и быть не может.
            name, text = path
        else:
            name, text = path.name, read(path)
            # Windows PowerShell 5.1 читает .ps1 без метки как cp1252 и ломает русские строки.
            # В сборке это отдельный шаг до неё; здесь та же проверка — чтобы провал был виден
            # сразу и локально, а не через десять минут в чужом шаге.
            raw = path.read_bytes()
            if not raw.startswith(b"\xef\xbb\xbf"):
                raise Fail(f"{name}: нет метки UTF-8 (BOM) — Windows PowerShell прочитает файл как cp1252")
            if raw.startswith(b"\xef\xbb\xbf\xef\xbb\xbf"):
                raise Fail(f"{name}: двойная метка UTF-8 (BOM)")
        balance(strip_powershell(text), name)
        for number, line in enumerate(text.splitlines(), start=1):
            if line.count("'") % 2 == 1 and "@'" not in line and "'@" not in line:
                raise Fail(f"{name}:{number}: незакрытая одинарная кавычка")
            stripped = line.strip()
            if stripped.startswith("#"):
                continue
            for match in re.finditer(r"\$([A-Za-z_][A-Za-z0-9_]*):", line):
                if match.group(1).lower() in PS_SCOPES:
                    continue
                raise Fail(
                    f"{name}:{number}: «${match.group(1)}:» — PowerShell прочтёт это как "
                    f"переменную со двоеточием и не разберёт файл; напишите ${{match.group(1)}}: или "
                    "разделите знаком, который не двоеточие")
    return (f"{len(files)} скриптов PowerShell: скобки, кавычки, метка UTF-8 и переменные "
            "с двоеточием в порядке")


def p7_workflow() -> str:
    text = read(WORKFLOW)
    if "\t" in text:
        raise Fail("в workflow есть табуляция — YAML её не прощает")

    lines = text.splitlines()
    names = [line.strip() for line in lines if line.strip().startswith("- name:")]
    repeats = {name for name in names if names.count(name) > 1}
    if repeats:
        raise Fail("повторяющиеся имена шагов: " + ", ".join(sorted(repeats)[:3]))

    # Внутри `run: |` лежит обычный скрипт: там отступы какие угодно, и проверять их как YAML нельзя.
    bad_indent = []
    block_indent = None
    for number, line in enumerate(lines, start=1):
        if not line.strip():
            continue
        indent = len(line) - len(line.lstrip(" "))
        if block_indent is not None:
            if indent > block_indent:
                continue
            block_indent = None
        if re.search(r":\s*[|>][-+0-9]*\s*$", line):
            block_indent = indent
            continue
        if indent % 2 == 1 and not line.lstrip().startswith("#"):
            bad_indent.append(number)
    if bad_indent:
        raise Fail(f"отступ не кратен двум в строках {bad_indent[:5]}")

    missing = []
    for match in re.findall(r"(?<![\w/.-])((?:tools|scripts|docs|src|tests|installer)/[A-Za-zА-Яа-я0-9_./-]+)", text):
        candidate = match.rstrip(".,)")
        if candidate.endswith("/") or "*" in candidate:
            continue
        if not (ROOT / candidate).exists():
            missing.append(candidate)
    if missing:
        raise Fail("workflow ссылается на несуществующие пути: " + ", ".join(sorted(set(missing))[:5]))
    return f"{len(names)} шагов, пути существуют, отступы и имена в порядке"


def p8_doc_links() -> str:
    """Ссылки на существующие файлы в README и документах.

    CHANGELOG.md сюда не входит: это история, и упоминания удалённых файлов в ней законны.
    """
    sources = [ROOT / "README.md"] + sorted(DOCS.glob("*.md"))
    missing = []
    for path in sources:
        if not path.exists():
            continue
        for match in re.findall(r"(?<![\w/.-])((?:tools|scripts|docs|src|tests)/[A-Za-zА-Яа-я0-9_./-]+)",
                                read(path)):
            candidate = match.rstrip(".,);:")
            if not (ROOT / candidate).exists():
                missing.append(f"{path.name} → {candidate}")
    if missing:
        raise Fail("упомянутые пути не существуют: " + "; ".join(sorted(set(missing))[:5]))
    return f"{len(sources)} документов ссылаются только на существующие пути"


def p9_scans(path: Path) -> bool:
    """Смотрит ли P9 на файл: он сам себя пропускает — в нём объявлен список маркеров."""
    if path.name == "preflight.py" or path.suffix not in {".py", ".js", ".md", ".cs"}:
        return False
    return any(folder in path.parents for folder in (TOOLS, DOCS, SRC))


def p9_markers() -> str:
    markers = ["<<<<<<<", ">>>>>>>", "=======\n", "ПРОВЕРИТЬ ПОЗЖЕ", "СТАВИМ ЗАГЛУШКУ"]
    found = []
    for path in walk(TOOLS, ".py") + walk(TOOLS, ".js") + walk(DOCS, ".md") + walk(SRC, ".cs"):
        if path.name == "preflight.py":  # сам объявляет список — на себе не проверяем
            continue
        text = read(path)
        for marker in markers:
            if marker in text:
                found.append(f"{path.name}: «{marker.strip()}»")
    if found:
        raise Fail("маркеры незавершённой правки: " + "; ".join(found[:3]))
    return "конфликтных маркеров и заготовок не осталось"


WINDOWS_BAD_CHARS = set('<>:"|?*')
WINDOWS_RESERVED = ({"CON", "PRN", "AUX", "NUL"}
                    | {f"COM{index}" for index in range(1, 10)}
                    | {f"LPT{index}" for index in range(1, 10)})


def repo_files() -> list[Path]:
    found = []
    for path in ROOT.rglob("*"):
        if any(part in SKIP_DIRS for part in path.parts) or not path.is_file():
            continue
        found.append(path)
    return sorted(found)


def windows_name_problems(relative_names: list[str]) -> list[str]:
    """Имена, которые Linux переживает, а Windows — нет.

    Разница видна только на чужой машине: файлы `README.md` и `readme.md` спокойно лежат рядом
    в Linux-копии, а при получении кода на Windows один затирает другой — и падает сборка, причина
    которой в другом месте. Проверять это надо до отправки, а не после.
    """
    problems = []
    seen: dict[str, str] = {}
    for name in relative_names:
        key = name.lower()
        if key in seen and seen[key] != name:
            problems.append(f"«{seen[key]}» и «{name}» различаются только регистром")
        else:
            seen.setdefault(key, name)

        for part in name.split("/"):
            if any(char in WINDOWS_BAD_CHARS for char in part):
                problems.append(f"«{name}»: в имени символ, запрещённый Windows")
                break
            if part.endswith((" ", ".")):
                problems.append(f"«{name}»: имя заканчивается точкой или пробелом — Windows его обрежет")
                break
            if part.split(".")[0].upper() in WINDOWS_RESERVED:
                problems.append(f"«{name}»: зарезервированное имя устройства Windows")
                break

        if len(name) > 220:
            problems.append(f"«{name}»: путь {len(name)} символов — на Windows предел 260")
    return problems


def p10_windows_names(names: list[str] | None = None) -> str:
    if names is None:
        names = [path.relative_to(ROOT).as_posix() for path in repo_files()]
    problems = windows_name_problems(names)
    if problems:
        raise Fail("; ".join(problems[:3]))
    return f"{len(names)} файлов: имена переносятся на Windows без потерь"


def project_problems(in_solution: list[str], real: list[str]) -> list[str]:
    problems = []
    missing = sorted(set(real) - set(in_solution))
    if missing:
        problems.append("проект есть, но в решение не попал: " + ", ".join(missing[:3]))
    phantom = sorted(set(in_solution) - set(real))
    if phantom:
        problems.append("решение ссылается на несуществующий проект: " + ", ".join(phantom[:3]))
    return problems


def p11_projects() -> str:
    """Новый проект, не добавленный в решение, просто не собирается — и молча."""
    solution_path = ROOT / "PingForge.slnx"
    try:
        document = ElementTree.fromstring(read(solution_path))
    except ElementTree.ParseError as error:
        raise Fail(f"решение не читается как XML: {error}") from error

    in_solution = [(element.get("Path") or "").replace("\\", "/")
                   for element in document.iter("Project") if element.get("Path")]
    real = [path.relative_to(ROOT).as_posix()
            for folder in (SRC, TESTS, TOOLS) for path in walk(folder, ".csproj")]
    problems = project_problems(in_solution, real)
    if problems:
        raise Fail("; ".join(problems))
    return f"{len(real)} проектов: каждый в решении, лишних ссылок нет"


def html_link_problems(pages: list[tuple[str, str]]) -> list[str]:
    """Ссылки внутри витрин: якорь обязан вести на существующий id, файл — существовать.

    Повод конкретный: витрина макета сама на себя ссылается 68 раз («#настройки», «#маршруты»).
    Переименовали раздел — ссылка молча перестаёт работать, а снаружи это выглядит как «кнопка
    не нажимается». Проверка ловит это до отправки.
    """
    problems = []
    for name, text in pages:
        ids = set(re.findall(r'\bid="([^"]+)"', text))
        for link in re.findall(r'href="#([^"]+)"', text):
            if link not in ids:
                problems.append(f"{name}: ссылка «#{link}» ведёт в никуда — раздела с таким id нет")
        for link in re.findall(r'href="([^"#][^"]*)"', text):
            # Внешние адреса не проверяем: их существование — не наше дело, а сеть в проверке
            # сделала бы её медленной и непостоянной. Смотрим только свои файлы.
            if "://" in link or link.startswith(("//", "data:", "mailto:", "javascript:")):
                continue
            target = link.split("?")[0].split("#")[0]
            if not target:
                continue
            if not (DOCS / target).exists():
                problems.append(f"{name}: ссылка «{link}» ведёт на несуществующий файл")
    # Одна и та же битая ссылка встречается в витрине трижды; человеку нужна одна строка, а не три.
    return list(dict.fromkeys(problems))


def p12_html_links(pages: list[tuple[str, str]] | None = None) -> str:
    if pages is None:
        pages = [(path.name, read(path)) for path in walk(DOCS, ".html")]
    problems = html_link_problems(pages)
    if problems:
        raise Fail("; ".join(problems[:3]))
    anchors = sum(len(re.findall(r'href="#', text)) for _, text in pages)
    return f"{len(pages)} витрин, {anchors} внутренних ссылок: все ведут туда, куда обещают"


# Числа, которые в текстах звучат как «сколько проверено». Каждая пара: что за число и как
# оно написано в документе. Настоящее значение берётся у того, кто его знает: у проверок страниц
# и у каталога, — а не у самих документов.
NUMBER_CLAIMS = [
    ("макет", r"(\d+)\s+провер\w*\s+(?:подробного\s+)?макета"),
    ("витрина", r"(\d+)\s+провер\w*\s+витрины"),
    ("карточки", r"(\d+)\s+карточ\w*"),
]


def checker_count(script: str, page: Path) -> int | None:
    """Сколько проверок прошло — из ответа самой проверки, а не из документов."""
    try:
        done = subprocess.run(["node", str(TOOLS / script), str(page)], cwd=ROOT,
                              capture_output=True, text=True, encoding="utf-8", errors="replace")
    except FileNotFoundError:
        return None
    if done.returncode != 0:
        return None
    found = re.search(r"пройдено (\d+)", done.stdout)
    return int(found.group(1)) if found else None


def actual_numbers() -> dict[str, int | None]:
    cards = None
    catalog_path = DOCS / "catalog.json"
    if catalog_path.exists():
        try:
            cards = len(json.loads(read(catalog_path))["tweaks"])
        except (KeyError, ValueError):
            cards = None
    return {
        "макет": checker_count("check_ui_preview.js", DOCS / "pingforge-ui-preview.html"),
        "витрина": checker_count("check_app_site.js", DOCS / "custom-tweak-by-doxaiz.html"),
        "карточки": cards,
    }


def doc_numbers(documents: list[tuple[str, str]]) -> list[tuple[str, str, int]]:
    claims = []
    for name, text in documents:
        for kind, pattern in NUMBER_CLAIMS:
            for match in re.finditer(pattern, text):
                claims.append((kind, name, int(match.group(1))))
    return claims


def number_problems(claims: list[tuple[str, str, int]], actual: dict[str, int | None]) -> list[str]:
    problems = []
    for kind, name, claimed in claims:
        real = actual.get(kind)
        if real is None:  # сверить не с чем — молчим, но и не подтверждаем
            continue
        if claimed != real:
            problems.append(f"{name}: «{claimed}» — на самом деле {real} ({kind})")
    return problems


def p13_doc_numbers(claims: list[tuple[str, str, int]] | None = None,
                    actual: dict[str, int | None] | None = None) -> str:
    """Числа в текстах: «125 проверок подробного макета» и «все 47 карточек».

    Найдено на живом месте: README обещал «123 проверки подробного макета и 77 проверок витрины»
    и «все 47 карточек», а проверки страниц уже давали 125 и 89. Числа в прозе не обновлял никто,
    потому что их никто не сверял; читатель видел выдуманное число, и это ровно тот случай,
    которого быть не должно.
    """
    if claims is None:
        documents = [(path.name, read(path)) for path in walk(DOCS, ".md")]
        readme = ROOT / "README.md"
        if readme.exists():
            documents.append((readme.name, read(readme)))
        claims = doc_numbers(documents)
    if actual is None:
        actual = actual_numbers()

    problems = number_problems(claims, actual)
    if problems:
        raise Fail("числа в документах разошлись с настоящими: " + "; ".join(problems[:3]))

    verified = sum(1 for kind, _, _ in claims if actual.get(kind) is not None)
    skipped = len(claims) - verified
    detail = f"проверено чисел в текстах: {verified} — все совпали с настоящими"
    if skipped:
        detail += f"; не сверено: {skipped} (нет node или jsdom — эти числа не подтверждены)"
    return detail


def automation_texts() -> list[tuple[str, str]]:
    """Всё, что запускает что-то само: прогон, скрипты, тесты и другие инструменты."""
    texts = []
    if WORKFLOW.exists():
        texts.append((WORKFLOW.name, read(WORKFLOW)))
    for folder in (ROOT / "scripts", ROOT / "installer"):
        for path in walk(folder, ".ps1"):
            texts.append((path.name, read(path)))
    # Тесты и сама предполётная проверка в свидетели не годятся: упоминание имени в комментарии
    # или в тексте теста ничего не запускает. Свидетелем может быть только тот, кто действительно
    # запускает: прогон, скрипт установки, другой инструмент.
    for suffix in (".py", ".js"):
        for path in walk(TOOLS, suffix):
            if path.name == "preflight.py":
                continue
            texts.append((path.name, read(path)))
    return texts


def tool_orphans(tools: list[tuple[str, str]], texts: list[tuple[str, str]]) -> tuple[list[str], list[str]]:
    """Кто запускает каждый инструмент: сборка, другой инструмент — или человек вручную."""
    orphans, manual = [], []
    for name, text in tools:
        used = any(name in blob for other, blob in texts if other != name)
        if used:
            continue
        if "Запуск вручную" in text:
            manual.append(name)
        else:
            orphans.append(name)
    return orphans, manual


def p14_tool_owners() -> str:
    """Инструмент, который никто не запускает, — это проверка, которой не существует.

    Найдено на живом месте: `tools/browser_check_site.js` — 276 строк настоящей проверки меню
    в настоящем браузере — не запускался ни из сборки, ни из другого инструмента, ни из тестов.
    Он выглядел как часть проекта и не проверял ничего. Теперь такие инструменты либо
    запускаются автоматически, либо прямо помечены «Запуск вручную» — и это видно в отчёте.
    """
    tools = [(path.name, read(path)) for path in walk(TOOLS, ".py") + walk(TOOLS, ".js")]
    orphans, manual = tool_orphans(tools, automation_texts())
    if orphans:
        raise Fail("инструмент никто не запускает и он не помечен ручным: " + ", ".join(orphans[:3]))
    detail = f"{len(tools)} инструментов: автоматических {len(tools) - len(manual)}"
    if manual:
        detail += f", ручных {len(manual)} ({', '.join(manual)})"
    return detail


# Проверки страниц и примеров: каждая обязана отказаться от пустого входа.
CHECKERS = [
    ("check_app_site.js", ".html", "витрина"),
    ("check_ui_preview.js", ".html", "макет"),
    ("check_examples.js", ".md", "примеры"),
]


def blank_verdict(name: str, returncode: int, output: str) -> str:
    """Проверка на пустом файле обязана не согласиться.

    Если она говорит «проблем 0» на пустом документе, значит её условия выполняются сами
    собой — и на настоящем файле она тоже ничего не проверяет. Это и есть тихая смерть
    проверки: она остаётся в сборке, зеленеет и не смотрит ни на что.
    """
    if returncode != 0 and "проблем 0" not in output:
        return "не проглотила"
    raise Fail(f"{name}: на пустом файле сказала «всё хорошо» — такая проверка ничего не проверяет")


def p15_blank_input() -> str:
    try:
        subprocess.run(["node", "--version"], capture_output=True, check=True)
    except (FileNotFoundError, subprocess.CalledProcessError):
        return "пропущено: node нет — пустой вход проверить нечем"

    # Хвосты прошлых прогонов убираем: файл-проба в docs/ не должен пережить проверку.
    for stale in DOCS.glob("_предполётная-проба-*"):
        stale.unlink(missing_ok=True)

    judged, crashed = [], []
    for script, suffix, what in CHECKERS:
        probe = DOCS / f"_предполётная-проба-{script.replace('.', '-')}{suffix}"
        probe.write_text("", encoding="utf-8")
        try:
            done = subprocess.run(["node", str(TOOLS / script), str(probe)], cwd=ROOT,
                                  capture_output=True, text=True, encoding="utf-8", errors="replace")
        finally:
            probe.unlink(missing_ok=True)
        blank_verdict(script, done.returncode, done.stdout)
        if "проблем" in done.stdout:
            judged.append(what)
        else:
            crashed.append(what)

    detail = f"{len(CHECKERS)} проверки отказались от пустого входа"
    if judged:
        detail += f" (осудили: {', '.join(judged)})"
    if crashed:
        detail += f" (упали, но не согласились: {', '.join(crashed)})"
    return detail


def catalog_counts() -> dict[str, int]:
    """Числа, которые знает каталог: их проверки обязаны брать у него, а не вписывать копией."""
    path = DOCS / "catalog.json"
    if not path.exists():
        return {}
    try:
        data = json.loads(read(path))
    except ValueError:
        return {}
    counts: dict[str, int] = {}
    candidates = {
        "твиков": data.get("tweakCount"),
        "игр": (data.get("routes") or {}).get("gameCount"),
        "рекомендованных": (data.get("verdicts") or {}).get("recommendCount"),
    }
    for name, value in candidates.items():
        if isinstance(value, int):
            counts[name] = value
    return counts


def copied_count_problems(sources: list[tuple[str, str]], counts: dict[str, int]) -> list[str]:
    """Поиск чисел каталога, вписанных в проверки копией.

    Смысл: `cards.length === 47` выглядит как проверка, а на самом деле это утверждение о каталоге,
    сделанное мимо каталога. После правки каталога такая проверка либо врёт, либо падает с чужим
    сообщением. Порог «больше десяти» отсекает мелкие структурные размеры (пять пунктов трея,
    четыре пресета) — это факты страницы, а не каталога, и они законно живут в проверке.
    """
    forbidden = {value for value in counts.values() if value > 10}
    problems = []
    for name, text in sources:
        for match in re.finditer(r"(?:===|==|>=|<=|>|<)\s*(\d+)\b", text):
            if int(match.group(1)) not in forbidden:
                continue
            line = text.count("\n", 0, match.start()) + 1
            problems.append(f"{name}:{line} — сравнение с числом {match.group(1)} вписано копией каталога")
    return problems


def p16_copied_counts(sources: list[tuple[str, str]] | None = None) -> str:
    counts = catalog_counts()
    if not counts:
        raise Fail("нет docs/catalog.json — сверить числа не с чем")
    if sources is None:
        names = [path for path in walk(TOOLS, ".js") + walk(TOOLS, ".py")
                 if path.name.startswith(("check_", "render_", "browser_"))]
        sources = [(path.name, read(path)) for path in names]

    problems = copied_count_problems(sources, counts)
    if problems:
        raise Fail("; ".join(problems[:3]))
    values = ", ".join(f"{name}: {value}" for name, value in sorted(counts.items()))
    return f"{len(sources)} проверок и генераторов берут числа у каталога ({values}) — вписанных копий нет"


def docs_index_problems(index_text: str, names: list[str]) -> list[str]:
    """Документы, которых нет в оглавлении: их никто не найдёт."""
    return [name for name in names if name != "README.md" and name not in index_text]


def p17_docs_index(index_text: str | None = None, names: list[str] | None = None) -> str:
    """Каждый документ в docs/ назван на странице-оглавлении.

    Найдено на живом месте: документы добавлялись, а оглавление оставалось прежним — человек
    открывал папку и не знал, что из этого читать. Теперь непорядок виден до отправки правок.
    """
    if index_text is None:
        index = DOCS / "README.md"
        if not index.exists():
            raise Fail("нет docs/README.md — оглавления документации")
        index_text = read(index)
    if names is None:
        names = [path.name for path in walk(DOCS, ".md")]
    missing = docs_index_problems(index_text, names)
    if missing:
        raise Fail("документы не названы в оглавлении docs/README.md: " + "; ".join(sorted(missing)[:5]))
    return f"оглавление называет все документы: {len(names) - 1}"


READINESS_ROW = re.compile(
    r"^\|\s*(?P<area>[^|]+?)\s*\|\s*\*{0,2}(?P<weight>\d+)\*{0,2}\s*\|\s*\*{0,2}(?P<ready>\d+)\*{0,2}\s*\|",
    re.MULTILINE)


def readiness_rows(text: str) -> list[tuple[str, int, int]]:
    """Строки таблицы готовности: область, вес, сколько готово."""
    return [(match.group("area"), int(match.group("weight")), int(match.group("ready")))
            for match in READINESS_ROW.finditer(text)]


def readiness_problems(rows: list[tuple[str, int, int]], total: int = 100) -> list[str]:
    """Арифметика готовности: веса дают 100, итог равен сумме, готового не больше веса."""
    def named(area: str) -> str:
        return area.replace("*", "").strip()

    problems = []
    areas = [row for row in rows if named(row[0]) != "Итого"]
    weights = sum(weight for _, weight, _ in areas)
    ready = sum(done for _, _, done in areas)
    for area, weight, done in areas:
        if done > weight:
            problems.append(f"«{named(area)}»: готово {done} из {weight} — больше веса")
    if weights != total:
        problems.append(f"веса дают {weights}, а должны {total}")
    for area, weight, done in rows:
        if named(area) == "Итого":
            if weight != weights:
                problems.append(f"в итоге вес {weight}, а по областям {weights}")
            if done != ready:
                problems.append(f"в итоге готово {done}, а по областям {ready}")
    return problems


def p18_status_numbers(text: str | None = None) -> str:
    """Числа готовности в docs/СОСТОЯНИЕ.md сходятся между собой.

    Оценка готовности — решение человека, и подделать её проверка не может. Зато может поймать
    арифметику: вес больше ста, итог не равен сумме, «готово» больше веса. Ровно такие числа
    человек и читает как обещание.
    """
    if text is None:
        path = DOCS / "СОСТОЯНИЕ.md"
        if not path.exists():
            raise Fail("нет docs/СОСТОЯНИЕ.md — страницы состояния")
        text = read(path)
    rows = readiness_rows(text)
    if not rows:
        raise Fail("в docs/СОСТОЯНИЕ.md нет таблицы готовности")
    problems = readiness_problems(rows)
    if problems:
        raise Fail("; ".join(problems[:3]))
    ready = sum(done for area, _, done in rows if area.replace("*", "").strip() != "Итого")
    return f"готовность {ready} из 100: веса и итог сходятся"


def selftest_unindexed_doc() -> str:
    """Подделка для P17: документ есть, а в оглавлении его нет."""
    missing = docs_index_problems("| [`АРХИТЕКТУРА.md`](АРХИТЕКТУРА.md) |", ["АРХИТЕКТУРА.md", "ЗАДЕРЖКА.md"])
    if missing:
        raise Fail("документ не назван в оглавлении: " + ", ".join(missing))
    return "оглавление полное"


def selftest_readiness_total() -> str:
    """Подделка для P18: готового больше веса, а итог не сходится с областями."""
    problems = readiness_problems([("Функции", 40, 45), ("Оформление", 10, 9), ("Итого", 100, 94)])
    if problems:
        raise Fail("арифметика готовности: " + "; ".join(problems))
    return "арифметика сходится"


CHECKS = [
    ("P1", "Python компилируется", p1_python),
    ("P2", "JavaScript проходит node --check", p2_javascript),
    ("P3", "JSON читается", p3_json),
    ("P4", "XAML — правильный XML", p4_xaml),
    ("P5", "C#: скобки и имена методов", p5_csharp),
    ("P6", "PowerShell: скобки и кавычки", p6_powershell),
    ("P7", "workflow: отступы, имена, пути", p7_workflow),
    ("P8", "ссылки в документах", p8_doc_links),
    ("P9", "маркеры незавершённой правки", p9_markers),
    ("P10", "имена переносятся на Windows", p10_windows_names),
    ("P11", "все проекты в решении", p11_projects),
    ("P12", "якоря в витринах", p12_html_links),
    ("P13", "числа в текстах", p13_doc_numbers),
    ("P14", "у каждого инструмента есть хозяин", p14_tool_owners),
    ("P15", "проверки не глотают пустоту", p15_blank_input),
    ("P16", "числа берутся у каталога", p16_copied_counts),
    ("P17", "оглавление документации", p17_docs_index),
    ("P18", "арифметика готовности", p18_status_numbers),
]


def selftest_orphan_tool() -> str:
    """Подделка для P14: инструмент, которого нет ни в прогоне, ни в скриптах, ни у других."""
    orphans, _ = tool_orphans([("забытый.py", "print(1)")], [("build.yml", "ничего про инструменты")])
    if orphans:
        raise Fail("инструмент никто не запускает и он не помечен ручным: " + ", ".join(orphans))
    return "инструмент на месте"


def selftest() -> int:
    """Подложить заведомо испорченные файлы и убедиться, что проверка их поймает."""
    # Выбор файла — только среди тех, которые проверка действительно читает. На Windows порядок
    # обхода каталога другой, и «первый попавшийся .py» оказался самим preflight.py, который P9
    # пропускает: порча легла в пропущенный файл, и самопроверка честно сказала «НЕ ПОЙМАЛА».
    python_file = next(p for p in walk(TOOLS, ".py") if p.name != "preflight.py")
    js_file = next(iter(walk(TOOLS, ".js")), None)
    xaml_file = next(p for p in walk(SRC, ".xaml") if "</Grid>" in read(p))
    cs_file = walk(TESTS, ".cs")[0]
    json_file = DOCS / "catalog.json"
    if not p9_scans(python_file):
        raise Fail("самопроверка P9 подкладывает порчу в файл, который P9 не читает")

    cases = [
        ("P1", "в Python потеряна скобка", python_file, read(python_file) + "\nprint((1\n", p1_python),
        ("P3", "в JSON потеряна запятая", json_file, read(json_file).replace(",", " ", 1), p3_json),
        ("P4", "в XAML не закрыт тег", xaml_file, read(xaml_file).replace("</Grid>", "", 1), p4_xaml),
        ("P5", "в C# лишняя скобка", cs_file, read(cs_file) + "\n}\n", p5_csharp),
        ("P9", "в скрипт попал конфликтный маркер", python_file, "<<<<<<< HEAD\n" + read(python_file), p9_markers),
    ]
    if js_file is not None:
        cases.insert(1, ("P2", "в JavaScript не закрыта скобка", js_file,
                         read(js_file) + "\nfunction broken( {\n", p2_javascript))

    # Эти две проверки судят не о содержимом файла, а о наборе имён, поэтому порчу подкладываем
    # не в файл, а прямо в список — проверяется то же самое рассуждение, что и на настоящем дереве.
    cases.append(("P10", "два файла различаются только регистром", None, None,
                  lambda: p10_windows_names(["docs/ПРИМЕРЫ.md", "docs/примеры.md"])))
    cases.append(("P10", "в имя попал символ, запрещённый Windows", None, None,
                  lambda: p10_windows_names(["docs/что?то.md"])))
    solution = read(ROOT / "PingForge.slnx")
    cases.append(("P14", "инструмент никто не запускает", None, None, selftest_orphan_tool))
    cases.append(("P16", "в проверку вписали число каталога копией", None, None,
                  lambda: p16_copied_counts([("проба.js", f"if (cards.length === {catalog_counts()['твиков']}) {{}}")])))
    cases.append(("P15", "проверка согласилась с пустым файлом", None, None,
                  lambda: blank_verdict("проба.js", 0, "=== пройдено 12, проблем 0 ===")))
    cases.append(("P13", "в README обещано чужое число проверок", None, None,
                  lambda: p13_doc_numbers([("макет", "README.md", 123)], {"макет": 125, "витрина": 89, "карточки": 47})))
    cases.append(("P12", "якорь ведёт в никуда", None, None,
                  lambda: p12_html_links([("проба.html", '<a href="#нет-такого">x</a>')])))
    # P6 теперь ловит и «$имя:» внутри строки: PowerShell прочтёт это как переменную со двоеточием
    # и не разберёт файл целиком. Ровно на этом упал шаг U — проверка не запустилась вообще.
    cases.append(("P6", "в PowerShell «$имя:» вместо «${имя}:»", None, None,
                  lambda: p6_powershell([("проба.ps1", 'return "$why: искал фразу"\n')])))
    cases.append(("P12", "ссылка ведёт на несуществующий файл", None, None,
                  lambda: p12_html_links([("проба.html", '<a href="нет-такого.md">x</a>')])))
    cases.append(("P17", "документ не назван в оглавлении", None, None, selftest_unindexed_doc))
    cases.append(("P18", "готового больше веса", None, None, selftest_readiness_total))
    cases.append(("P11", "в решении проект, которого нет", ROOT / "PingForge.slnx",
                  solution.replace("</Solution>", '  <Project Path="src/Ghost/Ghost.csproj" />\n</Solution>'),
                  p11_projects))

    caught = 0
    print("Самопроверка: подкладываю заведомо испорченные файлы")
    for code, what, path, broken, check in cases:
        OVERLAY.clear()
        if path is not None:
            OVERLAY[path.resolve()] = broken
        try:
            check()
            verdict = "НЕ ПОЙМАЛА — проверка бесполезна"
        except Fail:
            verdict = "поймала"
            caught += 1
        except Exception as error:
            verdict = f"упала не по делу: {type(error).__name__}"
        OVERLAY.clear()
        print(f"  {code}  {what.ljust(38)}  {verdict}")

    print()
    print(f"=== поймано {caught} из {len(cases)} подделок ===")
    return 0 if caught == len(cases) else 1


def main(argv: list[str]) -> int:
    if "--selftest" in argv:
        return selftest()

    failures = 0
    rows = []
    for code, title, check in CHECKS:
        try:
            rows.append((code, title, "ок", check()))
        except Fail as error:
            failures += 1
            rows.append((code, title, "ПРОВАЛ", str(error)))
        except Exception as error:
            failures += 1
            rows.append((code, title, "ПРОВАЛ", f"{type(error).__name__}: {error}"))

    width = max(len(title) for _, title, _, _ in rows)
    for code, title, verdict, detail in rows:
        print(f"  {code}  {title.ljust(width)}  {verdict} — {detail}")
    print()
    print(f"=== проверок {len(CHECKS)}, провалов {failures} ===")
    if failures == 0:
        print("  предполётная проверка пройдена: файлы целы")
    return 0 if failures == 0 else 1


if __name__ == "__main__":
    raise SystemExit(main(sys.argv[1:]))
