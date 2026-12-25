#!/usr/bin/env python3
"""Сборка сайта «как будет выглядеть готовая программа».

Отличие от docs/pingforge-ui-preview.html: это не рабочий документ проекта, а витрина
будущего интерфейса. Тексты короткие: у карточек твиков — одна строка, остальное прячется
в «Подробнее». Данные (твики, пресеты, маршруты, профили, показатели графика) по-прежнему
берутся из выгрузки каталога, а не пишутся руками.

Запуск:
    python3 tools/render_app_site.py /var/tmp/catalog.json docs/custom-tweak-by-doxaiz.html
"""

from __future__ import annotations

import json
import re
import sys
from html import escape
from pathlib import Path

# На Windows консоль по умолчанию работает в cp1252, и печать кириллицы валит скрипт с
# UnicodeEncodeError (на Linux такой беды нет). Переключаем вывод в UTF-8, чтобы инструмент
# вёл себя одинаково на обеих системах.
if hasattr(sys.stdout, "reconfigure"):
    sys.stdout.reconfigure(encoding="utf-8", errors="replace")

# Те же цвета, что в теме программы: AccentColor зелёный, Accent2Color циановый.
ACCENT = "#4ade80"
ACCENT2 = "#38bdf8"
# Линия «до» на графике: серый из темы программы (Dim, --dim). Раньше здесь стоял свой
# #64748b с подписью «тот же серый, что в теме» — но в теме Dim другой, #7b8fa8. Проверка
# «каждый цвет в разметке — токен из :root» поймала расхождение: цвет был придуман.
GRAY = "#7b8fa8"


def esc(value) -> str:
    return escape(str(value if value is not None else ""))


def trim(text: str, limit: int) -> str:
    """Обрезает текст по границе предложения или слова: лишнее не мешает читать."""
    text = " ".join((text or "").split())
    if len(text) <= limit:
        return text.strip(" ,;")
    cut = text[:limit]
    for stop in (". ", "! ", "? ", "; ", ", "):
        pos = cut.rfind(stop)
        if pos > limit * 0.5:
            return cut[: pos + 1].strip().rstrip(",;") if stop != ". " else cut[: pos + 1].strip()
    return cut.rsplit(" ", 1)[0].strip(" ,;") + "…"


# Правило карточки — то же, что в окне (CardText.Split): первое предложение в пределах 140 символов,
# остальное живёт в «Подробнее». Раньше здесь стояла обрезка по 150 символам, и карточка MMCSS
# получала оборванное на полуслове описание.
CARD_MAX_CHARS = 140


def card_line(text: str) -> str:
    clean = " ".join((text or "").split())
    if len(clean) <= CARD_MAX_CHARS:
        return clean
    for i in range(CARD_MAX_CHARS):
        if clean[i] in ".!?" and i + 1 < len(clean) and clean[i + 1].isspace():
            return clean[: i + 1].strip()
    cut = clean.rfind(" ", 0, CARD_MAX_CHARS)
    if cut <= 0:
        cut = CARD_MAX_CHARS
    return clean[:cut].rstrip(" ,;") + "…"


def focus_class(code: str) -> str:
    return {"Ping": "f-ping", "Speed": "f-speed", "Fps": "f-fps",
            "Input": "f-input", "System": "f-system"}.get(code, "f-system")


def verdict_class(badge: str) -> str:
    return {"Recommended": "v-yes", "Optional": "v-maybe",
            "Caution": "v-care", "NotRecommended": "v-no"}.get(badge, "v-maybe")


def impact(value: int, title: str) -> str:
    if value < 0:
        return f'<span class="ok">{title} лучше</span>'
    if value > 0:
        return f'<span class="ok">{title} больше</span>'
    return f'<span class="dim">{title} без изменений</span>'


# ── карточка твика ────────────────────────────────────────────────────────────────────────────
def tweak_card(t: dict) -> str:
    checked = " checked" if t.get("enabledByDefault") else ""
    value = "подберут замеры" if t.get("isComputed") else f'<code>{esc(t["recommendedRawValue"])}</code>'
    presets = []
    if t.get("inLowPingPreset"):
        presets.append("низкий пинг")
    if t.get("inMaxSpeedPreset"):
        presets.append("скорость")
    if t.get("inFpsPreset"):
        presets.append("кадры")
    preset_chip = f'<span class="chip tiny">пресет: {esc(", ".join(presets))}</span>' if presets else ""
    # пробел между классами обязателен: без него получается «in-lowin-fps» и пресеты не подсвечиваются
    preset_classes = " ".join(code for code, present in (
        ("in-low", t.get("inLowPingPreset")), ("in-speed", t.get("inMaxSpeedPreset")),
        ("in-fps", t.get("inFpsPreset"))) if present)

    return f"""<article class="tw {focus_class(t.get("focus", "System"))} {preset_classes}">
  <label class="sw" title="Включить твик">
    <input type="checkbox"{checked} aria-label="Включить: {esc(t["titleRu"])}">
    <span class="sl"></span>
  </label>
  <div class="tw-main">
    <div class="tw-head">
      <span class="tw-title">{esc(t["titleRu"])}</span>
      <span class="v {verdict_class(t["badge"])}">{esc(t.get("verdictRu", ""))}</span>
      {preset_chip}
    </div>
    <p class="tw-sub">{esc(card_line(t["whatItDoesRu"]))}</p>
    <details class="tw-more">
      <summary>Подробнее</summary>
      <p>{esc(trim(t["gamingJustificationRu"], 232))}</p>
      <p class="meta">{impact(t["ping"], "пинг")} · {impact(t["speed"], "скорость")} ·
        {impact(t["stability"], "стабильность")} · записываем: {value}</p>
      <p class="meta dim"><code>{esc(t["resourceLocator"])}</code> · {esc(trim(t["defaultValueNoteRu"], 90))}</p>
    </details>
  </div>
</article>"""


# ── график ───────────────────────────────────────────────────────────────────────────────────
PING_BEFORE = [120, 126, 118, 131, 124, 129, 143, 122, 127, 119, 135, 121, 124]
PING_AFTER = [88, 80, 78, 82, 79, 77, 86, 79, 78, 76, 81, 77, 78]


def polyline(values: list[float], top: float, width: int, height: int) -> str:
    step = width / max(1, len(values) - 1)
    scale = height / top
    return " ".join(f"{i * step:.1f},{height - min(v, top) * scale:.1f}" for i, v in enumerate(values))


def chart(title: str, unit: str, top: float, series: list[tuple[str, str, list]],
          width: int = 380, height: int = 120, gid: str = "g") -> str:
    """График «было/стало»: сетка в фоне, заливка под последней линией, точка на её конце."""
    grid = "".join(
        f'<line class="gl" x1="0" y1="{height * k / 4:.0f}" x2="{width}" y2="{height * k / 4:.0f}"/>'
        for k in range(5))
    lines, dots = [], []
    for _, color, values in series:
        pts = polyline(values, top, width, height)
        lines.append(f'<polyline fill="none" stroke="{color}" stroke-width="2.6" stroke-linejoin="round" '
                     f'stroke-linecap="round" points="{pts}"/>')
        last_y = height - min(values[-1], top) * (height / top)
        dots.append(f'<circle cx="{width}" cy="{last_y:.1f}" r="3.6" fill="{color}" '
                    f'stroke="var(--sunken)" stroke-width="1.8"/>')
    last_label, last_color, last_values = series[-1]
    area = (f'<polygon fill="url(#{gid})" points="0,{height} '
            f'{polyline(last_values, top, width, height)} {width},{height}"/>')
    legend = "".join(f'<span><i style="background:{color}"></i>{esc(label)}</span>' for label, color, _ in series)
    return f"""<figure class="chart">
  <figcaption>{esc(title)} <span class="dim">· {esc(unit)}</span></figcaption>
  <svg viewBox="-30 -8 {width + 46} {height + 26}" role="img" aria-label="{esc(title)}">
    <defs><linearGradient id="{gid}" x1="0" y1="0" x2="0" y2="1">
      <stop offset="0" stop-color="{last_color}" stop-opacity=".26"/>
      <stop offset="1" stop-color="{last_color}" stop-opacity="0"/>
    </linearGradient></defs>
    {grid}{area}{"".join(lines)}{"".join(dots)}
    <text x="0" y="{height + 16}" class="ax">0 с</text>
    <text x="{width}" y="{height + 16}" class="ax" text-anchor="end">60 с</text>
    <text x="-6" y="10" class="ax" text-anchor="end">{top:g}</text>
  </svg>
  <div class="legend">{legend}</div>
</figure>"""


def project_version() -> str:
    """Версия берётся из Directory.Build.props, а не пишется в разметку руками.

    Нашлось живьём: на витрине стояло «версия 1.0», у программы в это время было 1.0.0.
    Мелочь, которую не замечал никто именно потому, что не с чем было сверить.
    """
    props = Path(__file__).resolve().parent.parent / "Directory.Build.props"
    if not props.exists():
        raise SystemExit("нет Directory.Build.props — неоткуда взять версию")
    found = re.search(r"<Version>([^<]+)</Version>", props.read_text(encoding="utf-8"))
    if not found:
        raise SystemExit("в Directory.Build.props нет <Version>")
    return found.group(1).strip()


def build(data: dict, version: str = "") -> str:
    tweaks = data["tweaks"]
    presets = {p["preset"]: p for p in data["presets"]}
    routes = data["routes"]
    perf = data["perf"]["profiles"]
    tray = data["tray"]
    chart_data = data["chart"]
    product = data["product"]
    # Интервал непрерывного контроля берётся из каталога: вписанное «2 секунды» врёт после
    # первой же правки настроек, а здесь оно всегда совпадает с тем, что делает служба.
    monitor_interval = data["realtime"].get("monitorIntervalSeconds", 2)

    groups: list[tuple[str, str, list]] = []
    order = [("Ping", "Пинг и сеть"), ("Speed", "Скорость"), ("Fps", "ФПС и кадры"),
             ("Input", "Задержка ввода"), ("System", "Система")]
    for code, title in order:
        items = [t for t in tweaks if t.get("focus") == code]
        if items:
            groups.append((code, title, items))

    # Каждая группа — заголовок и сетка: на широком окне карточки идут в две колонки,
    # иначе список из 47 карточек превращается в ленту, которую никто не долистает.
    groups_html = "\n".join(
        f'<h2 class="grp {focus_class(code)}">{esc(title)} <span class="count">{len(items)}</span></h2>\n'
        + '<div class="tw-grid">' + "".join(tweak_card(t) for t in items) + "</div>"
        for code, title, items in groups)

    # Бесплатные и безопасные способы считаются по справочнику: вписанная цифра врёт после первой правки.
    free_paths = sum(1 for kind in routes["pathKinds"] if kind.get("isFree") and kind.get("isSafe", True))
    if free_paths == 0:
        free_paths = sum(1 for kind in routes["pathKinds"] if kind.get("isFree"))

    free_chip = " <span class='chip tiny'>free</span>"
    games_rows = "\n".join(
        f'<tr><td>{esc(g["gameRu"])}{free_chip if g.get("isFreeToPlay") else ""}</td>'
        f'<td class="dim mono">{esc(g["processName"])}</td>'
        f'<td class="dim">{esc(trim(", ".join(g.get("regionsRu") or []), 46))}</td>'
        f'<td class="dim">{esc(trim("; ".join(g.get("portsRu") or []) or "по факту соединения", 44))}</td></tr>'
        for g in routes["games"])

    dns_chips = "".join(
        f'<div class="chip card"><b>{esc(d["providerRu"].split(" (")[0])}</b>'
        f'<span class="mono">{esc(d["primary"])}</span><span class="dim">{esc(trim(d["noteRu"], 48))}</span></div>'
        for d in routes["dns"])

    free_price = "<span class='chip tiny free'>0 ₽</span>"
    path_rows = "\n".join(
        f'<tr><td>{esc(p["kindRu"])}</td><td>{free_price if p.get("isFree") else esc(p["costRu"])}</td>'
        f'<td class="dim">{esc(trim(p["safetyRu"], 60))}</td></tr>'
        for p in routes["pathKinds"])

    indicators = "".join(
        f'<div class="ind"><span class="ind-t">{esc(i["titleRu"])}</span>'
        f'<span class="ind-u">{esc(i["unitRu"])}</span></div>'
        for i in chart_data["indicators"])

    def stat(value: str, label: str, tone: str = "") -> str:
        return f'<div class="stat {tone}"><b>{esc(value)}</b><span>{esc(label)}</span></div>'

    stats = "".join([
        stat("78 мс", "пинг", "good"),
        stat("−42 мс", "было 120 мс"),
        stat("2,4 мс", "джиттер"),
        stat("0,0 %", "потери"),
        stat("92 Мбит/с", "скорость"),
        stat("360", "проб"),
    ])

    verdict_counts = {name: sum(1 for t in tweaks if t.get("badge") == name)
                      for name in ("Recommended", "Optional", "Caution", "NotRecommended")}
    verdict_chips = "".join([
        f'<span class="chip ok"><b>{verdict_counts["Recommended"]}</b> включать: да</span>',
        f'<span class="chip"><b>{verdict_counts["Optional"]}</b> по желанию</span>',
        f'<span class="chip warn"><b>{verdict_counts["Caution"]}</b> осторожно</span>',
        f'<span class="chip bad"><b>{verdict_counts["NotRecommended"]}</b> не советуем</span>',
    ])

    actions = "".join(
        f'<li><span class="act-n">{i}</span><span class="act-body"><b>{esc(a["titleRu"])}</b>'
        f'<span class="dim">{esc(trim(a["detailRu"], 96))}</span></span></li>'
        for i, a in enumerate(data["realtime"]["plannerActions"], start=1))

    profile_cards = "".join(
        f'<div class="card prof"><b>{esc(p["titleRu"])}</b>'
        f'<span class="dim">{p["monitorIntervalSeconds"]} с · {p["measurementsPerMinute"]} проб/мин</span>'
        f'<span class="dim">{"пауза на батарее" if p.get("pauseOnBattery") else "на батарее работает"}' +
        f'{" · пауза, если игра свёрнута" if p.get("pauseWhenMinimized") else ""}</span></div>'
        for p in perf)

    tray_items = "".join(
        f'<li>{esc(m["titleRu"])}</li>' for m in tray["runningMenu"]
    )

    # Пресеты — рабочие переключатели: выбор пресета подсвечивает, что в него входит.
    preset_items = [
        ("all", "Всё", len(tweaks)),
        ("low", "Низкий пинг", presets["LowLatencyGaming"]["tweakCount"]),
        ("speed", "Скорость", presets["MaxThroughput"]["tweakCount"]),
        ("fps", "Кадры", presets["FpsAndResponsiveness"]["tweakCount"]),
    ]
    preset_inputs = "".join(
        f'<input class="state" type="radio" name="ps" id="ps-{key}"{" checked" if index == 0 else ""}>'
        for index, (key, _, _) in enumerate(preset_items))
    preset_labels = "".join(
        f'<label class="seg" for="ps-{key}">{esc(title)}<span class="count">{count}</span></label>'
        for key, title, count in preset_items)
    preset_css = "\n".join([
        *[f'#ps-{key}:checked ~ .body .tw:not(.in-{key}){{opacity:.3}}' for key, _, _ in preset_items[1:]],
        *[f'#ps-{key}:checked ~ .body .tw.in-{key}{{box-shadow:0 0 0 1px var(--accent2) inset}}'
          for key, _, _ in preset_items[1:]],
        *[f'#ps-{key}:checked ~ .body label[for="ps-{key}"]{{background:var(--panel-top);color:var(--text)}}'
          for key, _, _ in preset_items],
    ])

    # Массовый выбор: три режима, которые действительно меняют вид ползунков — без скриптов.
    select_items = [("rec", "только рекомендуемое"), ("all", "включить все"), ("none", "отключить все")]
    select_inputs = "".join(
        f'<input class="state" type="radio" name="sel" id="sel-{key}"{" checked" if index == 0 else ""}>'
        for index, (key, _) in enumerate(select_items))
    select_labels = "".join(
        f'<label class="seg" for="sel-{key}">{esc(title)}</label>' for key, title in select_items)
    select_css = "\n".join([
        '#sel-all:checked ~ .body .tw .sl{background:linear-gradient(135deg,var(--accent),var(--accent2));'
        'border-color:transparent}',
        '#sel-all:checked ~ .body .tw .sl::before{transform:translateX(19px);background:var(--ink)}',
        '#sel-none:checked ~ .body .tw .sl{background:var(--sunken);border-color:var(--line2)}',
        '#sel-none:checked ~ .body .tw .sl::before{transform:none;background:var(--muted)}',
        '#sel-all:checked ~ .body .tw .sw input,#sel-none:checked ~ .body .tw .sw input{pointer-events:none}',
        *[f'#sel-{key}:checked ~ .body label[for="sel-{key}"]{{background:var(--panel-top);color:var(--text)}}'
          for key, _ in select_items],
    ])
    enabled_by_default = sum(1 for t in tweaks if t.get("enabledByDefault"))

    nav_items = [
        ("optimize", "Оптимизация"), ("tweaks", "Твики"), ("routes", "Маршрут"),
        ("journal", "Журнал"), ("tray", "Трей"), ("settings", "Настройки"), ("support", "Автор"),
    ]

    # Переключение экранов: скрытые радиокнопки и метки. Ни JavaScript, ни переходов по якорю —
    # поэтому меню работает и в предпросмотре, и в песочнице, и с выключенными скриптами.
    nav_inputs = "".join(
        f'<input class="state" type="radio" name="nav" id="nav-{anchor}"'
        f'{" checked" if index == 0 else ""}>'
        for index, (anchor, _) in enumerate(nav_items))
    # Иконки меню — простые штрихи 16×16: они задают ритм списку и не тянут внешних файлов.
    nav_icons = {
        "optimize": '<path d="M2 11l4-6 3 3 3-6 4 5"/>',
        "tweaks": '<path d="M3 5h10M3 11h10"/><circle cx="6" cy="5" r="1.6"/><circle cx="11" cy="11" r="1.6"/>',
        "routes": '<circle cx="4" cy="12" r="1.7"/><circle cx="12" cy="4" r="1.7"/><path d="M4 10.3V7a3 3 0 013-3h1.4"/>',
        "journal": '<circle cx="8" cy="8" r="5.4"/><path d="M8 5v3.4l2.3 1.3"/>',
        "tray": '<rect x="2.4" y="3.4" width="11.2" height="7.4" rx="1.4"/><path d="M5.6 13.4h4.8"/>',
        "settings": '<circle cx="8" cy="8" r="2"/><path d="M8 1.8v1.6M8 12.6v1.6M1.8 8h1.6M12.6 8h1.6'
                    'M3.6 3.6l1.1 1.1M11.3 11.3l1.1 1.1M12.4 3.6l-1.1 1.1M4.7 11.3l-1.1 1.1"/>',
        "support": '<path d="M8 13.2S2.6 10 2.6 6.4A2.8 2.8 0 018 4.9a2.8 2.8 0 015.4 1.5c0 3.6-5.4 6.8-5.4 6.8z"/>',
    }
    nav_html = "".join(
        f'<label for="nav-{anchor}"><svg class="ni" viewBox="0 0 16 16" width="16" height="16" '
        f'fill="none" stroke="currentColor" stroke-width="1.5" stroke-linecap="round" '
        f'stroke-linejoin="round">{nav_icons[anchor]}</svg>{esc(title)}</label>'
        for anchor, title in nav_items)
    nav_css = "\n".join([
        *[f'#nav-{anchor}:checked ~ .body #page-{anchor}{{display:block}}' for anchor, _ in nav_items],
        *[f'#nav-{anchor}:checked ~ .body nav label[for="nav-{anchor}"]'
          f'{{background:linear-gradient(90deg,color-mix(in srgb,var(--accent) 14%,var(--panel-top)),'
          f'var(--panel-top) 60%);color:var(--text);'
          f'box-shadow:inset 3px 0 0 var(--accent)}}'
          for anchor, _ in nav_items],
        *[f'#nav-{anchor}:focus-visible ~ .body nav label[for="nav-{anchor}"]'
          f'{{outline:2px solid var(--accent);outline-offset:1px}}' for anchor, _ in nav_items],
    ])


    return f"""<!DOCTYPE html>
<html lang="ru">
<head>
<meta charset="utf-8">
<meta name="viewport" content="width=device-width, initial-scale=1">
<title>{esc(product["name"])} — как выглядит программа</title>
<style>
{CSS}
{nav_css}
{preset_css}
{select_css}
</style>
</head>
<body>

<div class="win">
  {nav_inputs}
  {preset_inputs}
  {select_inputs}

  <header class="bar">
    <span class="dots"><i></i><i></i><i></i></span>
    <span class="brand">
      <svg width="16" height="16" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2.6" stroke-linecap="round"><path d="M3 17l5-7 4 4 4-8 5 6"/></svg>
    </span>
    <span class="name">{esc(product["name"])}</span>
    <span class="chip live"><i class="dot"></i>оптимизация работает</span>
    <span class="grow"></span>
    <span class="chip dim">Fortnite · сервер 3.4.5.6</span>
    <a class="btn small" href="{esc(product["supportUrl"])}" target="_blank" rel="noopener">{esc(product["supportTitleRu"])} ↗</a>
  </header>

  <div class="body">
    <nav class="side">
      {nav_html}
      <div class="side-foot">{esc(product["shortName"])}<br><span class="dim">версия {esc(version)}</span></div>
    </nav>

    <main class="content">

      <section class="page" id="page-optimize">
        <div class="page-head">
          <h1>Оптимизация соединения</h1>
          <span class="chip live"><i class="dot"></i>живой замер</span>
        </div>
        <div class="hero">
          <div class="hero-left">
            <span class="hero-kicker"><i></i>живой поток игры</span>
            <div class="hero-num"><b>78</b><span>мс</span><em>−42 мс · было 120 мс</em></div>
            <p class="dim small">Медиана живого потока, не лучший кадр.</p>
            <div class="hero-actions">
              <button class="pb"><span class="pb-icon">▶</span>Оптимизировать соединение</button>
            </div>
            <p class="dim small">Fortnite · 3.4.5.6:9000</p>
            <p class="dim small auto-note">Ищет запущенную игру сама и следит за задержкой всё время,
              пока игра идёт: контроль каждые {monitor_interval} с.</p>
          </div>
          <div class="hero-right">
            <div class="stats">{stats}</div>
            <div class="path-strip">
              <span class="ps-node">вы</span><i class="ps-line"></i>
              <span class="ps-node">роутер</span><i class="ps-line"></i>
              <span class="ps-node">провайдер</span><i class="ps-line hot"></i>
              <span class="ps-node end">сервер</span>
            </div>
          </div>
        </div>

        <div class="charts">
          {chart("Задержка до игрового сервера", "мс", 150, [("до", GRAY, PING_BEFORE), ("после", ACCENT, PING_AFTER)], gid="lat")}
          {chart("Джиттер", "мс", 12, [("до", GRAY, [9.8, 8.4, 7.6, 10.2, 6.9, 8.1, 7.2, 6.4, 7.8, 6.1, 7.4, 6.8, 6.2]),
                                        ("после", ACCENT2, [2.4, 2.1, 1.9, 2.6, 2.0, 1.8, 2.2, 1.7, 1.9, 2.1, 1.8, 1.6, 1.8])], gid="jit")}
        </div>
        <p class="note-row">Окно 60 секунд · 360 проб · ICMP и TCP одновременно.</p>

        <h2 class="grp">Что сделала программа</h2>
        <ul class="acts">{actions}</ul>

        <h2 class="grp">Показатели, которые всегда на графике <span class="count">{len(chart_data["indicators"])}</span></h2>
        <div class="inds">{indicators}</div>

        <div class="row">
          <button class="btn ghost">Остановить и вернуть как было</button>
          <span class="dim small">Изменения снимаются сразу после остановки.</span>
        </div>
      </section>

      <section class="page" id="page-tweaks">
        <div class="page-head">
          <h1>Твики</h1>
          <span class="chip">по умолчанию включено {enabled_by_default} из {len(tweaks)}</span>
        </div>
        <div class="row verdicts">{verdict_chips}</div>
        <div class="row toolbar">
          <span class="seg-title">Пресет</span>
          <div class="seg-group">{preset_labels}</div>
          <span class="chip">состав подсвечивается</span>
        </div>
        <div class="row toolbar">
          <span class="seg-title">Выбор</span>
          <div class="seg-group">{select_labels}</div>
        </div>
        {groups_html}
        <p class="dim small">Перед применением — снапшот и точка восстановления. Твик никогда не пишется молча.</p>
      </section>

      <section class="page" id="page-routes">
        <div class="page-head">
          <h1>Маршрут до игры</h1>
          <span class="chip">только для игры</span>
        </div>
        <div class="tiles">
          <div class="tile"><b>{len(routes["games"])}</b><span>игры</span></div>
          <div class="tile"><b>{len(routes["dns"])}</b><span>DNS</span></div>
          <div class="tile"><b>{len(routes["pathKinds"])}</b><span>способов</span></div>
          <div class="tile"><b>{free_paths}</b><span>бесплатных и безопасных</span></div>
        </div>
        <div class="row">
          <label class="pick"><input type="radio" name="mode" checked><span>Автоматически по замерам</span></label>
          <label class="pick"><input type="radio" name="mode"><span>Вручную</span></label>
          <span class="chip">время теста: 60 с</span>
          <span class="chip ok">выигрыш подтверждён: 42 мс</span>
        </div>

        <h2 class="grp">Игры <span class="count">{len(routes["games"])}</span></h2>
        <div class="tbl-wrap"><table class="tbl">
          <thead><tr><th>Игра</th><th>Процесс</th><th>Регионы</th><th>Порты</th></tr></thead>
          <tbody>{games_rows}</tbody>
        </table></div>

        <h2 class="grp">Бесплатные публичные DNS <span class="count">{len(routes["dns"])}</span></h2>
        <div class="cards">{dns_chips}</div>

        <h2 class="grp">Способы сократить путь <span class="count">{len(routes["pathKinds"])}</span></h2>
        <div class="tbl-wrap"><table class="tbl">
          <thead><tr><th>Способ</th><th>Цена</th><th>Безопасность</th></tr></thead>
          <tbody>{path_rows}</tbody>
        </table></div>
        <p class="dim small">Бесплатных и безопасных способов — четыре. Настройки роутера программа не меняет: показывает, что сделать руками.</p>
      </section>

      <section class="page" id="page-journal">
        <div class="page-head">
          <h1>Журнал и откат</h1>
          <span class="chip">снапшот и точка восстановления</span>
        </div>
        <div class="panel">
          <div class="panel-head"><b>История изменений</b><span class="dim">снапшот 14:02:09 · 6 параметров</span></div>
          <div class="row">
            <button class="btn primary">Вернуть всё как было (6)</button>
            <span class="chip ok">точка восстановления создана</span>
          </div>
        <div class="tbl-wrap"><table class="tbl">
          <thead><tr><th>Время</th><th>Что изменено</th><th>Действие</th></tr></thead>
          <tbody>
            <tr><td class="dim mono">14:02:11</td><td>Маршрут для 3.4.5.6 · QoS DSCP 46</td><td><button class="btn tiny ghost">отменить</button></td></tr>
            <tr><td class="dim mono">14:02:14</td><td>TCP: подтверждения, ускоренные подтверждения, начальный RTT</td><td><button class="btn tiny ghost">отменить</button></td></tr>
            <tr><td class="dim mono">14:02:20</td><td>Карта: энергосбережение, Green Ethernet, буферы приёма</td><td><button class="btn tiny ghost">отменить</button></td></tr>
            <tr><td class="dim mono">14:02:26</td><td>План питания «Высокая производительность»</td><td><button class="btn tiny ghost">отменить</button></td></tr>
          </tbody>
        </table></div>
        </div>
        <p class="dim small">История хранится локально. Значения возвращаются ровно те, что были до применения.</p>
      </section>

      <section class="page" id="page-tray">
        <div class="page-head">
          <h1>Трей и ресурсы</h1>
          <span class="chip">работает в фоне</span>
        </div>
        <div class="panel tray-wrap">
          <div class="tray">
            <b>{esc(product["shortName"])}</b>
            <ul>{tray_items}</ul>
          </div>
          <div class="cards">{profile_cards}</div>
        </div>
        <p class="dim small">Закрытие окна оптимизацию не выключает. Выход из трея — снимает изменения и останавливает замеры.</p>
      </section>

      <section class="page" id="page-settings">
        <div class="page-head">
          <h1>Настройки</h1>
          <span class="chip">профиль в файл</span>
        </div>
        <div class="panel settings">
          <label class="pick"><input type="checkbox" checked><span>Пауза на батарее</span></label>
          <label class="pick"><input type="checkbox" checked><span>Пауза, когда игра свёрнута</span></label>
          <label class="pick"><input type="checkbox" checked><span>Останавливать через 5 минут после выхода из игры</span></label>
          <label class="pick"><input type="checkbox" checked><span>Спрашивать точку восстановления перед применением</span></label>
          <label class="pick"><input type="checkbox" disabled><span class="dim">Телеметрия — недоступна: данные никуда не отправляются</span></label>
        </div>
        <div class="row">
          <button class="btn">Сохранить профиль в файл…</button>
          <button class="btn ghost">Загрузить профиль…</button>
        </div>
      </section>

      <section class="page" id="page-support">
        <div class="page-head">
          <h1>Поддержать автора</h1>
          <span class="chip ok">без подписок</span>
        </div>
        <div class="card support">
          <span class="emblem" aria-hidden="true">
            <svg width="22" height="22" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2.6" stroke-linecap="round"><path d="M3 17l5-7 4 4 4-8 5 6"/></svg>
          </span>
          <p>Программа бесплатная, без телеметрии и подписок.</p>
          <a class="btn primary big" href="{esc(product["supportUrl"])}" target="_blank" rel="noopener">{esc(product["supportTitleRu"])} ↗</a>
          <p class="dim small">{esc(product["supportUrl"])}</p>
        </div>
      </section>

    </main>
  </div>

  <footer class="foot">
    <span>{esc(product["name"])}</span>
    <span class="dim">Визуальный макет интерфейса. Данные — из каталога проекта.</span>
  </footer>
</div>

</body>
</html>
"""


CSS = """
:root{
  /* Цвета — из темы программы (src/PingForge.App/App.xaml), а не свои: витрина показывает
     ту же программу, и расхождение в палитре делает её «похожей», а не настоящей.
     Совпадение проверяет tools/check_app_site.js. */
  --bg:#070b14;--panel:#111a2a;--card:#111a2a;--line:#1e2a42;--line2:#24405c;
  /* Поверхности темы: PanelTop — верхняя кромка карточки, Sunken — утопленные полосы,
     Deep — подвал и колонка разделов. Раньше эти оттенки были вписаны по месту и слегка
     не совпадали друг с другом. */
  --panel-top:#152034;--sunken:#0b1220;--deep:#08101c;--line-soft:#182135;
  --text:#e9effb;--muted:#8fa1bd;--dim:#7b8fa8;--accent:#4ade80;--accent2:#38bdf8;
  --warn:#f2c94c;--bad:#f2545b;--violet:#a78bfa;--ink:#04101f;--radius:14px;
}
*{box-sizing:border-box}
body{margin:0;color:var(--text);background:
  radial-gradient(1100px 520px at 12% -12%,color-mix(in srgb,var(--accent2) 15%,var(--bg)),transparent 62%),
  radial-gradient(900px 520px at 92% 108%,color-mix(in srgb,var(--accent) 11%,var(--bg)),transparent 58%),
  var(--bg);
  font:14px/1.5 "Segoe UI",Roboto,system-ui,-apple-system,sans-serif;padding:24px}
a{color:var(--accent);text-decoration:none}
::selection{background:color-mix(in srgb,var(--accent) 34%,transparent);color:var(--text)}
*{scrollbar-width:thin;scrollbar-color:var(--line2) transparent}
*::-webkit-scrollbar{width:10px;height:10px}
*::-webkit-scrollbar-thumb{background:var(--line2);border-radius:9px;border:2px solid transparent;
  background-clip:padding-box}
*::-webkit-scrollbar-thumb:hover{background:color-mix(in srgb,var(--line2) 72%,var(--text));background-clip:padding-box}
code{font-family:"Cascadia Mono",Consolas,monospace;font-size:12px;
  color:color-mix(in srgb,var(--text) 84%,var(--accent2))}
.dim{color:var(--dim)}
p,li,td{text-wrap:pretty;overflow-wrap:break-word}
h1,h2,h3,.tile b,.stat b,.hero-num b{text-wrap:balance}
/* Якоря и заголовки: при переходе по ссылке заголовок не должен прятаться под липкой полосой. */
section[id],div.page[id],h1[id],h2[id]{scroll-margin-top:20px}
/* Навигация: это метки-переключатели, а не текст — курсор и кольцо фокуса говорят об этом прямо. */
nav label{cursor:pointer}
nav label:focus-within{outline:2px solid var(--accent);outline-offset:2px;border-radius:9px}
a:focus-visible{outline:2px solid var(--accent);outline-offset:2px;border-radius:4px}
@media print{
  body{background:#fff;color:#000}
  nav,.tabs,.toolbar{display:none}
  .tbl tr{break-inside:avoid}
}
.small{font-size:12.5px}
.mono{font-family:"Cascadia Mono",Consolas,monospace}
.grow{flex:1}

.win{max-width:1180px;margin:0 auto;background:linear-gradient(180deg,var(--panel),var(--bg));
  border:1px solid var(--line);border-radius:18px;overflow:hidden;
  box-shadow:0 30px 80px rgba(0,0,0,.5),inset 0 1px 0 rgba(255,255,255,.05)}
.bar{display:flex;align-items:center;gap:12px;padding:11px 16px;
  background:linear-gradient(180deg,var(--panel-top),var(--panel));border-bottom:1px solid var(--line)}
.dots{display:flex;gap:6px}.dots i{width:10px;height:10px;border-radius:50%;background:var(--line);display:block}
.dots i:first-child{background:var(--line2)}
.brand{width:26px;height:26px;border-radius:8px;display:grid;place-items:center;color:var(--ink);
  background:linear-gradient(135deg,var(--accent),var(--accent2))}
.name{font-weight:650;font-size:15px}

.chip{display:inline-flex;align-items:center;gap:6px;background:var(--sunken);border:1px solid var(--line);
  border-radius:999px;padding:4px 10px;font-size:12px;color:var(--muted)}
.chip.tiny{padding:1px 7px;font-size:11px}
.chip{border-color:color-mix(in srgb,var(--line) 82%,var(--text))}
.chip.ok{color:var(--accent);border-color:color-mix(in srgb,var(--accent) 32%,var(--line))}
.chip.live{color:var(--accent);border-color:color-mix(in srgb,var(--accent) 32%,var(--line))}
@keyframes pf-pulse{0%{box-shadow:0 0 0 0 color-mix(in srgb,var(--accent) 60%,transparent)}
  70%{box-shadow:0 0 0 7px transparent}100%{box-shadow:0 0 0 0 transparent}}
.chip.live .dot{animation:pf-pulse 2.6s ease-out infinite}
@media (prefers-reduced-motion:reduce){
  *,*::before,*::after{animation:none!important;transition:none!important}
  .pb:hover,.tw:hover,.card:not(.chip):hover,.stat:hover{transform:none}
}
.chip .dot{width:7px;height:7px;border-radius:50%;background:var(--accent);display:block}
.chip.free{color:var(--accent)}
.chip.warn{color:var(--warn);border-color:color-mix(in srgb,var(--warn) 30%,var(--line))}
.chip.bad{color:var(--bad);border-color:color-mix(in srgb,var(--bad) 32%,var(--line))}
.chip b{font-weight:700}
.row.verdicts{gap:8px;margin:2px 0 12px}

.body{display:grid;grid-template-columns:186px 1fr;min-height:560px}
nav.side{display:flex;flex-direction:column;gap:2px;padding:14px 10px;background:var(--deep);
  border-right:1px solid var(--line);position:sticky;top:0;align-self:start;max-height:100vh}
nav.side label{display:flex;align-items:center;gap:9px;padding:9px 11px;border-radius:10px;
  color:var(--muted);font-size:13.5px;cursor:pointer;transition:background .15s ease,color .15s ease}
nav.side label .ni{flex:0 0 16px;opacity:.72;transition:opacity .15s ease,color .15s ease}
nav.side label:hover{background:var(--panel-top);color:var(--text)}
nav.side label:hover .ni{opacity:1}
nav.side label[for]{border:1px solid transparent}
nav.side label[for]:hover{border-color:var(--line)}
.side-foot{margin-top:auto;padding:12px 10px 4px;font-size:12px;border-top:1px solid var(--line)}

.content{padding:20px 22px 26px;max-width:100%}
h1{font-size:22px;margin:0 0 14px;letter-spacing:-.01em}
h2.grp{font-size:14px;text-transform:uppercase;letter-spacing:.08em;color:var(--muted);
  margin:22px 0 10px;padding-bottom:6px;border-bottom:1px solid var(--line);display:flex;gap:8px;align-items:baseline}
h2.grp .count{font-size:12px;color:var(--dim);letter-spacing:0}
h2.grp.f-ping{border-color:color-mix(in srgb,var(--accent2) 34%,var(--line))}
h2.grp.f-speed{border-color:color-mix(in srgb,var(--accent) 30%,var(--line))}
h2.grp.f-fps{border-color:color-mix(in srgb,var(--violet) 32%,var(--line))}
h2.grp.f-input{border-color:color-mix(in srgb,var(--warn) 30%,var(--line))}

.page{display:none}
.state{position:absolute;width:1px;height:1px;opacity:0;pointer-events:none}
.state:focus-visible ~ .body{outline:none}

.page-head{display:flex;align-items:center;gap:12px;margin:0 0 16px;padding-bottom:11px;
  border-bottom:1px solid var(--line)}
.page-head h1{margin:0;position:relative;padding-left:13px}
.page-head h1::before{content:"";position:absolute;left:0;top:.2em;bottom:.2em;width:3px;border-radius:3px;
  background:linear-gradient(180deg,var(--accent),var(--accent2))}
.page-head .chip{margin-left:auto}
.panel{background:linear-gradient(180deg,var(--panel-top),var(--panel));border:1px solid var(--line);
  border-radius:16px;padding:14px 16px;margin:0 0 14px;box-shadow:inset 0 1px 0 rgba(255,255,255,.04)}
.panel > :last-child{margin-bottom:0}
.panel .row{margin:0 0 12px}
.panel-head{display:flex;align-items:baseline;gap:10px;margin:0 0 11px;flex-wrap:wrap}
.panel-head b{font-size:13px;letter-spacing:.01em}
.panel-head .dim{margin-left:auto;font-size:12px}
.tiles{display:grid;grid-template-columns:repeat(4,minmax(0,1fr));gap:10px;margin:0 0 16px}
.tile{background:var(--sunken);border:1px solid var(--line);border-radius:13px;padding:11px 13px;
  transition:border-color .15s ease,transform .15s ease}
.tile:hover{border-color:var(--line2);transform:translateY(-1px)}
.tile b{display:block;font-size:23px;line-height:1.15;letter-spacing:-.02em;font-variant-numeric:tabular-nums}
.tile span{display:block;margin-top:2px;font-size:12px;color:var(--dim)}
@media (max-width:760px){.tiles{grid-template-columns:repeat(2,minmax(0,1fr))}}
@media (max-width:640px){.page-head{flex-wrap:wrap}.page-head .chip{margin-left:0}}

/* Главный экран: крупное «сейчас», кнопка действия и полоса пути до сервера. */
.hero{position:relative;display:grid;grid-template-columns:minmax(280px,1.05fr) minmax(300px,1fr);gap:20px;
  background:linear-gradient(155deg,var(--panel-top) 0%,var(--panel) 58%,var(--sunken) 100%);
  border:1px solid var(--line2);border-radius:18px;padding:20px 22px;overflow:hidden}
.hero::after{content:"";position:absolute;inset:0;pointer-events:none;
  background:radial-gradient(70% 90% at 96% -25%,color-mix(in srgb,var(--accent) 22%,transparent),transparent 62%)}
.hero-left,.hero-right{position:relative;z-index:1}
.hero-left{display:flex;flex-direction:column;gap:10px;min-width:0}
.hero-left p{margin:0;max-width:46ch}
.hero-kicker{display:inline-flex;align-items:center;gap:8px;font-size:11px;letter-spacing:.1em;
  text-transform:uppercase;color:var(--dim)}
.hero-kicker i{width:7px;height:7px;border-radius:50%;background:var(--accent);
  box-shadow:0 0 0 4px color-mix(in srgb,var(--accent) 18%,transparent)}
.hero-num{display:flex;align-items:baseline;gap:9px;flex-wrap:wrap;margin:2px 0 0}
.hero-num b{font-size:46px;line-height:.95;letter-spacing:-.03em;font-weight:750;color:var(--accent);
  text-shadow:0 6px 24px color-mix(in srgb,var(--accent) 28%,transparent)}
.hero-num span{font-size:15px;color:var(--muted)}
.hero-num em{font-style:normal;font-size:12px;color:var(--accent);border:1px solid color-mix(in srgb,var(--accent) 32%,var(--line));
  background:color-mix(in srgb,var(--accent) 12%,transparent);border-radius:999px;padding:3px 10px}
.hero-actions{display:flex;align-items:center;gap:12px;flex-wrap:wrap;margin-top:8px}
.pb{display:inline-flex;align-items:center;gap:10px;border:0;cursor:pointer;
  font:700 15px/1 "Segoe UI",Roboto,system-ui,sans-serif;color:var(--ink);padding:15px 24px;border-radius:999px;
  background:linear-gradient(135deg,var(--accent),var(--accent2));box-shadow:0 14px 34px rgba(74,222,128,.26);
  transition:transform .15s ease,box-shadow .15s ease}
.pb:hover{transform:translateY(-1px);box-shadow:0 18px 40px rgba(74,222,128,.32)}
.pb-icon{display:grid;place-items:center;width:24px;height:24px;border-radius:50%;
  background:rgba(4,16,31,.18);font-size:10px}
.hero-right{display:flex;flex-direction:column;gap:12px;justify-content:space-between}
.stats{display:grid;grid-template-columns:repeat(3,minmax(0,1fr));gap:9px}
.stat{background:var(--sunken);border:1px solid var(--line);border-radius:12px;padding:9px 11px;
  transition:border-color .15s ease,transform .15s ease}
.stat:hover{border-color:var(--line2);transform:translateY(-1px)}
.stat b{display:block;font-size:16.5px;line-height:1.25;font-variant-numeric:tabular-nums;letter-spacing:-.01em}
.stat span{font-size:11.5px;color:var(--dim)}
.stat.good{border-color:color-mix(in srgb,var(--accent) 30%,var(--line))}
.stat.good b{color:var(--accent)}

.path-strip{display:flex;align-items:center;gap:6px;flex-wrap:wrap;
  border:1px dashed var(--line2);border-radius:12px;padding:9px 11px;background:var(--sunken)}
.ps-node{font-size:11.5px;color:var(--muted);background:var(--panel-top);border:1px solid var(--line);
  border-radius:999px;padding:2px 9px;white-space:nowrap}
.ps-node.end{color:var(--accent2);border-color:color-mix(in srgb,var(--accent2) 34%,var(--line))}
.ps-line{flex:1 1 14px;min-width:14px;height:2px;border-radius:2px;background:var(--line2)}
.ps-line.hot{background:linear-gradient(90deg,var(--accent),var(--accent2))}
.ps-note{margin:0;font-size:11.5px;color:var(--dim)}

.charts{display:grid;grid-template-columns:repeat(auto-fit,minmax(320px,1fr));gap:14px;margin:16px 0 6px}
.chart{margin:0;background:linear-gradient(180deg,var(--panel),var(--sunken));border:1px solid var(--line);
  border-radius:14px;padding:11px 13px 7px}
.chart figcaption{font-size:12.5px;color:var(--muted);margin-bottom:4px;letter-spacing:.01em}
.chart svg{width:100%;height:auto;display:block}
.gl{stroke:var(--line-soft);stroke-width:1}
.ax{fill:var(--dim);font-size:10px}
.legend{display:flex;gap:14px;font-size:11.5px;color:var(--dim);padding-top:2px}
.legend i{display:inline-block;width:12px;height:3px;border-radius:2px;margin-right:5px;vertical-align:middle}
.note-row{margin:8px 0 0;font-size:12.5px;color:var(--muted);display:flex;gap:10px;flex-wrap:wrap}
.note-row .dim{color:var(--dim)}

.acts{list-style:none;margin:0;padding:0;display:grid;gap:8px}
.acts li{display:flex;gap:11px;align-items:flex-start;background:var(--card);border:1px solid var(--line);
  border-radius:12px;padding:11px 13px;font-size:13.5px}
.acts li:hover{border-color:var(--line2)}
.act-n{flex:0 0 22px;width:22px;height:22px;border-radius:7px;display:grid;place-items:center;
  font-size:11.5px;font-weight:700;color:var(--ink);background:linear-gradient(135deg,var(--accent),var(--accent2))}
.act-body{display:block;min-width:0}
.act-body span{display:block;margin-top:2px}

.inds{display:flex;flex-wrap:wrap;gap:7px}
.ind{display:inline-flex;gap:6px;align-items:baseline;background:var(--sunken);border:1px solid var(--line);
  border-left:2px solid color-mix(in srgb,var(--accent) 34%,var(--line));border-radius:9px;padding:5px 10px;font-size:12.5px}
.ind:hover{border-color:var(--line2);border-left-color:var(--accent)}
.ind-t{font-weight:600}
.ind-u{color:var(--dim);font-size:11.5px}

@media (max-width:980px){
  .hero{grid-template-columns:1fr;padding:18px}
  .stats{grid-template-columns:repeat(2,minmax(0,1fr))}
  /* три показателя в две колонки оставляют сироту — пусть последний занимает всю строку */
  .stats .stat:nth-child(3){grid-column:1 / -1}
  .bar{flex-wrap:wrap}
  .bar .chip.dim{order:9}
}
.row.presets{gap:8px;margin-bottom:6px}

.row{display:flex;gap:10px;align-items:center;flex-wrap:wrap;margin:12px 0}
.btn{background:var(--panel-top);border:1px solid var(--line2);color:var(--text);border-radius:11px;padding:9px 14px;
  font:600 13.5px/1.2 inherit;cursor:pointer}
.btn:hover{border-color:color-mix(in srgb,var(--line2) 62%,var(--text))}
.btn:active{transform:translateY(1px)}
.btn:focus-visible,.pb:focus-visible,.pick:focus-within{
  outline:2px solid var(--accent);outline-offset:2px}
.sw input:focus-visible + .sl{outline:2px solid var(--accent);outline-offset:2px}
.tw-more summary:focus-visible{outline:2px solid var(--accent);outline-offset:2px;border-radius:6px}
.btn.ghost{background:transparent}
.btn.primary{background:linear-gradient(135deg,var(--accent),var(--accent2));border-color:transparent;color:var(--ink)}
.btn.small{padding:7px 11px;font-size:12.5px;font-weight:500}
.btn.tiny{padding:4px 9px;font-size:12px;border-radius:8px}
.btn.big{padding:12px 20px;font-size:14.5px;display:inline-block}
.seg-title{font-size:12px;color:var(--dim);letter-spacing:.06em;text-transform:uppercase}
.seg-group{display:flex;gap:6px;flex-wrap:wrap}
label.seg{display:inline-flex;gap:7px;align-items:center;background:var(--sunken);border:1px solid var(--line);
  border-radius:10px;padding:7px 11px;font-size:12.5px;color:var(--muted);cursor:pointer}
label.seg:hover{border-color:var(--line2);color:var(--text)}
label.seg .count{background:var(--deep);border-radius:7px;padding:1px 6px;font-size:11.5px;color:var(--accent)}
.toolbar{background:var(--card);border:1px solid var(--line);border-radius:13px;padding:10px 12px}
.row.toolbar{margin:0}
.row.toolbar + .row.toolbar{margin-top:-1px;border-top-color:var(--sunken);border-radius:0 0 13px 13px}
.row.verdicts + .row.toolbar{border-radius:13px 13px 0 0}
.search{background:var(--deep);border:1px solid var(--line2);border-radius:10px;color:var(--text);
  padding:9px 12px;font:13.5px inherit;min-width:220px}

.tw-grid{display:grid;gap:8px;grid-template-columns:1fr;align-items:start}
.tw{position:relative;display:flex;gap:12px;align-items:flex-start;background:var(--card);border:1px solid var(--line);
  border-radius:13px;padding:12px 14px;margin:0;border-left:3px solid var(--line2)}
@media (min-width:1120px){.tw-grid{grid-template-columns:repeat(2,minmax(0,1fr))}}
.tw.f-ping{border-left-color:var(--accent2)}.tw.f-speed{border-left-color:var(--accent)}
.tw.f-fps{border-left-color:var(--violet)}.tw.f-input{border-left-color:var(--warn)}
.tw.f-system{border-left-color:var(--dim)}
.tw-main{flex:1;min-width:0}
.tw-head{display:flex;gap:8px;align-items:baseline;flex-wrap:wrap}
.tw-title{font-weight:640;font-size:14.5px;line-height:1.3}
.tw-sub{margin:3px 0 0;color:var(--muted);font-size:13px;overflow-wrap:anywhere}
.v{font-size:11.5px;font-weight:700;margin-left:auto;white-space:nowrap;flex:0 0 auto;padding:3px 9px;
  border-radius:999px;border:1px solid currentColor;background:color-mix(in srgb,currentColor 12%,transparent)}
.v.v-yes{color:var(--accent)}.v.v-maybe{color:var(--accent2)}.v.v-care{color:var(--warn)}.v.v-no{color:var(--bad)}
.tw{transition:border-color .15s ease,transform .15s ease,box-shadow .15s ease}
.tw:hover{border-color:var(--line2);transform:translateY(-1px);box-shadow:0 12px 26px rgba(0,0,0,.22)}
.v-yes{color:var(--accent)}.v-maybe{color:var(--accent2)}.v-care{color:var(--warn)}.v-no{color:var(--bad)}
.tw-more{margin-top:6px;border-top:1px dashed var(--line);padding-top:6px}
.tw-more summary{cursor:pointer;color:var(--dim);font-size:12.5px;list-style:none;
  display:inline-flex;align-items:center;gap:6px}
.tw-more summary::-webkit-details-marker{display:none}
.tw-more summary::before{content:"";width:0;height:0;border-left:4.5px solid currentColor;
  border-top:3.6px solid transparent;border-bottom:3.6px solid transparent;transition:transform .15s ease}
.tw-more details[open] > summary::before,.tw-more[open] > summary::before{transform:rotate(90deg)}
.tw-more p{font-size:13px;color:var(--muted);margin:7px 0 0;overflow-wrap:anywhere}
.meta{font-size:12px}
.ok{color:var(--accent)}

.sw{position:relative;width:44px;height:25px;flex:0 0 44px;margin-top:2px;display:inline-block}
.sw input{position:absolute;inset:0;opacity:0;margin:0;cursor:pointer}
.sw .sl{position:absolute;inset:0;background:var(--sunken);border:1px solid var(--line2);border-radius:999px;transition:.15s}
.sw .sl::before{content:"";position:absolute;width:17px;height:17px;left:4px;top:3px;border-radius:50%;background:var(--muted);transition:.15s}
.sw input:checked + .sl{background:linear-gradient(135deg,var(--accent),var(--accent2));border-color:transparent}
.sw input:checked + .sl::before{transform:translateX(19px);background:var(--ink)}

.cards{display:grid;grid-template-columns:repeat(auto-fit,minmax(190px,1fr));gap:10px}
.card{background:linear-gradient(180deg,var(--panel-top),var(--panel));border:1px solid var(--line);border-radius:13px;
  padding:12px 14px;font-size:13px;transition:border-color .15s ease,transform .15s ease,box-shadow .15s ease}
.card:not(.chip):hover{border-color:var(--line2);transform:translateY(-1px);
  box-shadow:0 12px 26px rgba(0,0,0,.24)}
.chip.card{display:flex;flex-direction:column;align-items:flex-start;gap:3px;border-radius:12px;padding:10px 12px}
.card.prof b{display:block;margin-bottom:3px}
.card.prof span{display:block;font-size:12px}
.tbl-wrap{border:1px solid var(--line);border-radius:13px;overflow-x:auto;overflow-y:hidden;
  background:var(--sunken);box-shadow:inset 0 1px 0 rgba(255,255,255,.03);overscroll-behavior-x:contain}
.tbl-wrap .tbl{min-width:520px}
.tbl{width:100%;border-collapse:collapse;font-size:13px;font-variant-numeric:tabular-nums}
.tbl th{text-align:left;font-size:11.5px;text-transform:uppercase;letter-spacing:.06em;color:var(--dim);
  padding:9px 11px;border-bottom:1px solid var(--line2);background:var(--panel);position:sticky;top:0}
.tbl td{padding:9px 11px;border-bottom:1px solid var(--line);vertical-align:top}
.tbl tbody tr:nth-child(even){background:color-mix(in srgb,var(--panel-top) 45%,var(--sunken))}
.tbl tbody tr:hover{background:color-mix(in srgb,var(--panel-top) 80%,var(--sunken))}
.tbl tbody tr:last-child td{border-bottom:0}
.pick{display:inline-flex;gap:8px;align-items:center;background:var(--card);border:1px solid var(--line);
  border-radius:10px;padding:8px 12px;font-size:13.5px;transition:border-color .15s ease}
.pick:hover{border-color:var(--line2)}
.pick input[type="radio"],.pick input[type="checkbox"]{accent-color:var(--accent);width:15px;height:15px;margin:0}
#settings .pick{display:flex;margin:6px 0;background:transparent;border:0;padding:2px 0}
.panel.settings{display:grid;grid-template-columns:1fr;gap:2px 22px}
.panel.settings .pick{margin:0;padding:8px 0;border-bottom:1px dashed var(--line-soft)}
.panel.settings .pick:last-child{border-bottom:0}
@media (min-width:820px){
  .panel.settings{grid-template-columns:repeat(2,minmax(0,1fr))}
  .panel.settings .pick:last-child{grid-column:1 / -1}
}
.tray-wrap{display:grid;grid-template-columns:minmax(220px,260px) 1fr;gap:16px;align-items:start}
.tray{background:var(--sunken);border:1px solid var(--line2);border-radius:13px;padding:11px 13px;font-size:13px}
.tray b{font-size:12.5px;color:var(--dim);font-weight:600;text-transform:uppercase;letter-spacing:.06em}
.tray ul{list-style:none;margin:8px 0 0;padding:0}
.tray li{padding:6px 4px;border-top:1px solid var(--line);border-radius:6px;transition:background .12s ease}
.tray li:hover{background:color-mix(in srgb,var(--accent2) 10%,var(--sunken))}
.support{text-align:center;padding:24px 22px}
.emblem{width:46px;height:46px;border-radius:15px;display:grid;place-items:center;margin:0 auto 12px;color:var(--ink);
  background:linear-gradient(135deg,var(--accent),var(--accent2));
  box-shadow:0 12px 28px color-mix(in srgb,var(--accent) 30%,transparent)}
.support p{margin:0 0 12px;color:var(--muted)}
.foot{display:flex;gap:12px;flex-wrap:wrap;justify-content:space-between;align-items:center;
  padding:11px 16px;border-top:1px solid var(--line);font-size:12.5px;
  background:linear-gradient(180deg,color-mix(in srgb,var(--accent) 8%,transparent),transparent 70%),var(--deep)}
#settings .row{margin-top:14px}
@media(max-width:900px){.body{grid-template-columns:1fr}
  nav.side{flex-direction:row;flex-wrap:wrap;border-right:0;border-bottom:1px solid var(--line);
    position:static;max-height:none}.side-foot{display:none}.tray-wrap{grid-template-columns:1fr}}
@media(max-width:640px){body{padding:10px}h1{font-size:19px}.tw{flex-direction:row;gap:10px}
  .content{padding:16px 14px 22px}.hero{padding:16px}.hero-num b{font-size:38px}
  .bar{flex-wrap:wrap;gap:8px;padding:10px 12px}.grow{display:none}
  .name{font-size:14px;white-space:nowrap}.chip.dim{margin-left:auto;order:4}.chip.live{order:5}
  .bar .btn.small{order:6;flex:1 1 100%;text-align:center}}
"""


def main() -> int:
    src = Path(sys.argv[1] if len(sys.argv) > 1 else "/var/tmp/catalog.json")
    out = Path(sys.argv[2] if len(sys.argv) > 2 else "docs/custom-tweak-by-doxaiz.html")

    data = json.loads(src.read_text(encoding="utf-8"))
    html = build(data, project_version())

    out.parent.mkdir(parents=True, exist_ok=True)
    out.write_text(html, encoding="utf-8")

    words = len(html.split())
    print(f"Готово: {out} ({len(html) // 1024} КБ)")
    print(f"Твиков на странице: {data['tweakCount']} · слов разметки: {words}")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
