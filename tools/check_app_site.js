// Проверка сайта «как выглядит готовая программа» (docs/custom-tweak-by-doxaiz.html).
//
// Навигация здесь проверяется по частям, потому что вся она держится на трёх вещах:
//   1) метка в меню связана с радиокнопкой (for → id) — проверяем и кликаем в jsdom;
//   2) радиокнопка стоит ВЫШЕ блока .body — иначе CSS-селектор `~` не сработал бы;
//   3) в стилях есть правило `#nav-X:checked ~ .body #page-X{display:block}`.
// Если все три условия выполнены, переключение обязано работать в любом браузере — без JavaScript.
//
// Отдельный блок проверок — против лишнего текста: сайт показывает программу, а не рассказывает о процессе.
//
// Запуск: NODE_PATH=/var/tmp/domtest/node_modules node tools/check_app_site.js docs/custom-tweak-by-doxaiz.html

const fs = require('fs');
const path = require('path');
const { JSDOM } = require('jsdom');

const FILE = process.argv[2] || 'docs/custom-tweak-by-doxaiz.html';
const html = fs.readFileSync(FILE, 'utf8');

// Числа пресетов берутся из catalog.json, который лежит рядом со страницей: вписанная цифра
// («19 / 5 / 23») врёт после первой же правки каталога — на этом уже обжигались.
const catalog = JSON.parse(fs.readFileSync(path.join(path.dirname(FILE), 'catalog.json'), 'utf8'));
const presetSize = (name) => (catalog.presets.find((p) => p.preset === name) || { tweakCount: -1 }).tweakCount;
const lowSize = presetSize('LowLatencyGaming');
const speedSize = presetSize('MaxThroughput');
const fpsSize = presetSize('FpsAndResponsiveness');
const unionSize = new Set(['LowLatencyGaming', 'MaxThroughput', 'FpsAndResponsiveness']
  .flatMap((name) => (catalog.presets.find((p) => p.preset === name) || { tweakCodes: [] }).tweakCodes)).size;

// Версия на витрине обязана совпадать с проектной, а не жить своей жизнью: здесь уже стояло
// «версия 1.0», когда у программы было 1.0.0. Берётся из того же файла, что и у сборки.
const propsPath = path.join(path.dirname(FILE), '..', 'Directory.Build.props');
const projectVersion = fs.existsSync(propsPath)
  ? (fs.readFileSync(propsPath, 'utf8').match(/<Version>([^<]+)<\/Version>/) || [null, ''])[1].trim()
  : '';

let ok = 0;
const problems = [];
const check = (name, condition, detail) => {
  if (condition) ok++;
  else problems.push(name + (detail ? ` — ${detail}` : ''));
};

const dom = new JSDOM(html);
const w = dom.window;
const d = w.document;
const text = (el) => (el ? el.textContent.replace(/\s+/g, ' ').trim() : '');
const css = html.slice(html.indexOf('<style>') + 7, html.indexOf('</style>'));

// ── единый вид экранов ───────────────────────────────────────────────────────────────────────
// Заголовок — не украшение, по нему экран узнаётся. Однажды четыре экрана из семи остались
// с голым <h1> без линии и плашки — и окно выглядело собранным из двух разных программ.
const pageHeads = [...d.querySelectorAll('section.page')].map((page) => ({
  id: page.id,
  head: page.querySelector('.page-head'),
  h1: page.querySelector('.page-head > h1'),
}));
check('у всех семи экранов одинаковый заголовок .page-head с h1 внутри',
  pageHeads.length === 7 && pageHeads.every((p) => p.head && p.h1),
  pageHeads.filter((p) => !p.head || !p.h1).map((p) => p.id).join(', '));
check('у каждого заголовка есть плашка справа',
  pageHeads.every((p) => p.head && p.head.querySelector('.chip')),
  pageHeads.filter((p) => !(p.head && p.head.querySelector('.chip'))).map((p) => p.id).join(', '));

// ── палитра ──────────────────────────────────────────────────────────────────────────────────
// Страница — макет программы, поэтому цвета берутся из темы (App.xaml), а не выбираются по вкусу.
// Раньше витрина жила в своей палитре: акцент был циановым, тогда как в программе он зелёный, —
// и рядом с настоящим окном страница выглядела «похожей», а не той же самой.
const appXaml = fs.readFileSync(path.join(path.dirname(FILE), '..', 'src', 'PingForge.App', 'App.xaml'), 'utf8');
const themeColor = (key) => {
  const m = appXaml.match(new RegExp(`<Color x:Key="${key}">(#[0-9A-Fa-f]{6})</Color>`));
  return m ? m[1].toLowerCase() : null;
};
const cssVar = (name) => {
  const m = css.match(new RegExp(`--${name}:\\s*(#[0-9a-fA-F]{6})`));
  return m ? m[1].toLowerCase() : null;
};
const palettePairs = [['bg', 'BgColor'], ['panel', 'PanelColor'], ['card', 'PanelColor'], ['line', 'LineColor'],
  ['text', 'TextColor'], ['muted', 'MutedColor'], ['dim', 'DimColor'], ['accent', 'AccentColor'],
  ['accent2', 'Accent2Color'], ['warn', 'WarnColor'], ['bad', 'DangerColor']];
const paletteMismatch = palettePairs.filter(([variable, key]) => cssVar(variable) !== themeColor(key))
  .map(([variable, key]) => `--${variable}=${cssVar(variable)} ≠ ${key}=${themeColor(key)}`);
check('цвета витрины совпадают с темой программы (App.xaml)', paletteMismatch.length === 0,
  paletteMismatch.join('; '));

// ── цвета по месту ───────────────────────────────────────────────────────────────────────────
// В теме программы есть правило: цвет живёт в одном месте, иначе в окне оказывается пять почти
// одинаковых тёмных. Здесь то же самое: после блока :root в стилях не остаётся ни одного #RRGGBB.
const rootEnd = css.indexOf('}', css.indexOf(':root'));
const strayColors = [...new Set((css.slice(rootEnd + 1).match(/#[0-9a-fA-F]{6}\b/g) || []))];
check('в стилях нет цветов по месту — только токены темы', strayColors.length === 0, strayColors.join(', '));

// То же самое, но для разметки: цвет можно вписать прямо в атрибут style, и тогда правило для
// стилей его не увидит. Найдено живьём: страница с «style=\"color:#123456\"» проходила проверку
// с результатом «89 проверок пройдено».
//
// В графиках цвет стоит презентационным атрибутом (`stroke="#4ade80"`): там var() не работает,
// это не CSS. Поэтому правило мягче и честнее: в разметке разрешены только те цвета, которые
// объявлены токенами в :root. Чужой цвет — ошибка, тот же токен — не выдумка.
const tokenColors = new Set(((css.slice(css.indexOf(':root'), rootEnd).match(/#[0-9a-fA-F]{6}\b/g)) || [])
  .map((v) => v.toLowerCase()));
const markupOnly = html.replace(/<style[\s\S]*?<\/style>/gi, '');
const markupColors = [...new Set((markupOnly.match(/#[0-9a-fA-F]{6}\b/g) || []))];
const foreignColors = markupColors.filter((v) => !tokenColors.has(v.toLowerCase()));
check('в разметке нет цветов мимо темы: каждый цвет — токен из :root',
  foreignColors.length === 0, foreignColors.join(', '));

// ── контраст ─────────────────────────────────────────────────────────────────────────────────
// «Читаемо» — это число, а не впечатление. Считаем по WCAG 2.1 ровно для тех пар, которые
// человек видит постоянно: основной текст, подписи и тёмные буквы на цветных кнопках.
const channel = (v) => {
  const c = v / 255;
  return c <= 0.03928 ? c / 12.92 : Math.pow((c + 0.055) / 1.055, 2.4);
};
const luminance = (hex) => {
  const n = parseInt(hex.slice(1), 16);
  return 0.2126 * channel((n >> 16) & 255) + 0.7152 * channel((n >> 8) & 255) + 0.0722 * channel(n & 255);
};
const contrast = (a, b) => {
  const x = luminance(a), y = luminance(b);
  return (Math.max(x, y) + 0.05) / (Math.min(x, y) + 0.05);
};
// Буквы на цветных кнопках берутся из токена --ink: искать их в разметке кнопки больше не нужно.
const ink = cssVar('ink');
const contrastPairs = [
  ['основной текст на фоне', cssVar('text'), cssVar('bg')],
  ['текст на панели', cssVar('text'), cssVar('panel')],
  ['подписи на панели', cssVar('muted'), cssVar('panel')],
  ['приглушённый текст на панели', cssVar('dim'), cssVar('panel')],
  ['тёмные буквы на зелёной кнопке', ink, cssVar('accent')],
  ['тёмные буквы на голубой кнопке', ink, cssVar('accent2')],
];
const weakPairs = contrastPairs
  .filter(([, fg, bg]) => !fg || !bg || contrast(fg, bg) < 4.5)
  .map(([name, fg, bg]) => `${name}: ${fg && bg ? contrast(fg, bg).toFixed(2) : '?'}:1`);
check('контраст текста и подписей не ниже 4,5:1 (WCAG 2.1)', weakPairs.length === 0, weakPairs.join('; '));

// ── шапка окна ────────────────────────────────────────────────────────────────────────────────
check('заголовок страницы — название программы', /Custom Tweak By Doxaiz/.test(d.title), d.title);
check('в шапке стоит название программы', text(d.querySelector('.name')) === 'Custom Tweak By Doxaiz',
  text(d.querySelector('.name')));
check('в шапке есть состояние живой оптимизации', /оптимизация работает/.test(text(d.querySelector('.bar'))));
check('показан текущий сервер, а не абстрактный текст', /3\.4\.5\.6/.test(text(d.querySelector('.bar'))));

// ── навигация: метка → радиокнопка → экран ───────────────────────────────────────────────────
const labels = [...d.querySelectorAll('nav.side label')];
const navRadios = [...d.querySelectorAll('input[name="nav"]')];
const pages = [...d.querySelectorAll('section.page')];

check('в боковом меню семь пунктов', labels.length === 7, `${labels.length}`);
check('названия пунктов меню — одно-два слова',
  labels.every(l => text(l).split(' ').length <= 2), labels.map(text).join(' | '));
check('у каждого пункта меню есть своя радиокнопка',
  labels.every(l => l.getAttribute('for') && d.getElementById(l.getAttribute('for'))),
  labels.filter(l => !d.getElementById(l.getAttribute('for') || '')).map(text).join(','));
check('радиокнопок меню ровно семь и все с одним именем группы',
  navRadios.length === 7 && new Set(navRadios.map(r => r.name)).size === 1, `${navRadios.length}`);
check('по умолчанию выбрана одна радиокнопка — главный экран',
  navRadios.filter(r => r.checked).length === 1 && d.getElementById('nav-optimize').checked);
check('экранов программы семь', pages.length === 7, `${pages.length}`);
check('у каждой радиокнопки есть экран с тем же суффиксом',
  navRadios.every(r => d.getElementById('page-' + r.id.replace('nav-', ''))),
  navRadios.filter(r => !d.getElementById('page-' + r.id.replace('nav-', ''))).map(r => r.id).join(','));

// условие 2: радиокнопки обязаны быть выше .body, иначе селектор ~ не дойдёт до экранов
const body = d.querySelector('.body');
const allBeforeBody = navRadios.every(r =>
  (r.compareDocumentPosition(body) & w.Node.DOCUMENT_POSITION_FOLLOWING) !== 0);
check('все радиокнопки переключения стоят выше блока с экранами (иначе CSS не сработает)', allBeforeBody);

// условие 3: правила в стилях, по одному на каждый экран
const showRules = navRadios.filter(r => {
  const anchor = r.id.replace('nav-', '');
  return new RegExp(`#nav-${anchor}:checked\\s*~\\s*\\.body\\s+#page-${anchor}\\{display:block\\}`).test(css);
});
check('для каждого экрана есть правило показа по выбранной радиокнопке',
  showRules.length === 7, `${showRules.length} из 7`);
check('экраны скрыты по умолчанию, показывается только выбранный',
  /\.page\{display:none\}/.test(css) && !/\.page\{display:block/.test(css));
check('переключение не зависит от :target и :has (работает и в песочнице, и в старых браузерах)',
  !/:has\(/.test(css) && !/:target/.test(css));
check('JavaScript на странице нет вообще', !/<script/i.test(html));
check('внешних ресурсов нет: только инлайновые стили и SVG',
  !/<link[^>]+href="http/i.test(html) && !/<img[^>]+src="http/i.test(html));

// условие 1: клик по метке действительно переключает радиокнопку (jsdom это делает как браузер)
check('клик по «Твики» включает нужную радиокнопку (как в браузере)', (() => {
  const label = labels.find(l => text(l) === 'Твики');
  label.click();
  return d.getElementById('nav-tweaks').checked && !d.getElementById('nav-optimize').checked;
})(), d.getElementById('nav-tweaks').checked ? '' : 'радиокнопка не переключилась');
check('клик по «Автор» тоже переключает', (() => {
  labels.find(l => text(l) === 'Автор').click();
  return d.getElementById('nav-support').checked;
})());
check('возврат на главный экран работает', (() => {
  labels.find(l => text(l) === 'Оптимизация').click();
  return d.getElementById('nav-optimize').checked;
})());
check('подсветка активного пункта меню описана в стилях',
  /#nav-optimize:checked ~ \.body nav label\[for="nav-optimize"\]/.test(css));

// ── главный экран ─────────────────────────────────────────────────────────────────────────────
const hero = d.getElementById('page-optimize');
check('на главном экране есть большая кнопка оптимизации',
  /Оптимизировать соединение/.test(text(hero.querySelector('.pb'))));
check('показан результат «до/после» числами: 78 мс и было 120 мс',
  /78 мс/.test(text(hero)) && /120/.test(text(hero)));
check('рядом подписаны джиттер, потери и число проб',
  /2,4 мс/.test(text(hero)) && /0,0 %/.test(text(hero)) && /360/.test(text(hero)));
check('подписано окно наблюдения', /Окно 60 секунд/.test(text(hero)));
check('сказано, что изменения снимаются при остановке', /Изменения снимаются/.test(text(hero)));

const charts = [...hero.querySelectorAll('.chart')];
check('на главном экране два графика: задержка и джиттер', charts.length === 2, `${charts.length}`);
check('в каждом графике две линии (было и стало) и подписи',
  charts.every(c => c.querySelectorAll('polyline').length === 2 && /до/.test(text(c)) && /после/.test(text(c))));
check('графики подписаны единицами измерения',
  charts.every(c => /мс/.test(text(c.querySelector('figcaption')))));
check('перечислены 11 обязательных показателей', hero.querySelectorAll('.ind').length === 11,
  `${hero.querySelectorAll('.ind').length}`);
check('у каждого показателя есть единица измерения',
  [...hero.querySelectorAll('.ind')].every(i => text(i.querySelector('.ind-u')).length > 0));
check('сказано, что именно сделала программа, а не «оптимизировано»',
  /Что сделала программа/.test(text(hero)) && hero.querySelectorAll('.acts li').length === 2);

// ── твики ─────────────────────────────────────────────────────────────────────────────────────
const tweaks = d.getElementById('page-tweaks');
const cards = [...tweaks.querySelectorAll('.tw')];
check(`карточек твиков ${catalog.tweakCount}`,
  cards.length === catalog.tweakCount, `${cards.length}`);
check('у каждой карточки живой ползунок включения', cards.every(c => c.querySelector('.sw input')));
check(`по умолчанию включено ${catalog.verdicts.recommendCount} (только рекомендованные)`,
  cards.filter(c => c.querySelector('.sw input').checked).length === catalog.verdicts.recommendCount,
  `${cards.filter(c => c.querySelector('.sw input').checked).length}`);
check('у каждой карточки есть вердикт словами',
  cards.every(c => /включать|по желанию|осторожно|не советуем/.test(text(c.querySelector('.v')))));
// Названия карточек сверяются с каталогом: страница рисуется из него, и придуманного названия
// в ней быть не может. Раньше это ловил только независимый метод в tools/verify_all.py —
// то есть при поломке этой проверки страницу не проверял никто.
const cardTitles = cards.map(c => text(c.querySelector('.tw-title')));
const catalogTitles = catalog.tweaks.map(t => t.titleRu);
const strangers = cardTitles.filter(t => !catalogTitles.includes(t));
const missing = catalogTitles.filter(t => !cardTitles.includes(t));
check('названия всех карточек взяты из каталога, придуманных нет',
  strangers.length === 0 && missing.length === 0,
  `лишние: ${strangers.join(', ') || '—'}; пропали: ${missing.join(', ') || '—'}`);

check('подкатегории подписаны',
  ['Пинг и сеть', 'Скорость', 'ФПС и кадры', 'Задержка ввода', 'Система']
    .every(t => text(tweaks).includes(t)));

// пресеты: выбор действительно подсвечивает состав
const presetLabels = [...tweaks.querySelectorAll('label.seg')].filter(l => /^(Всё|Низкий пинг|Скорость|Кадры)\b/.test(text(l)));
check('пресетов четыре, и в каждом подписано число твиков',
  presetLabels.length === 4 && presetLabels.every(l => /\d/.test(text(l.querySelector('.count')))),
  presetLabels.map(text).join(' | '));
check(`числа в пресетах совпадают с каталогом: ${catalog.tweakCount} / ${lowSize} / ${speedSize} / ${fpsSize}`,
  [String(catalog.tweakCount), String(lowSize), String(speedSize), String(fpsSize)]
    .every((n, i) => text(presetLabels[i].querySelector('.count')) === n),
  presetLabels.map(l => text(l.querySelector('.count'))).join('/'));
check('у каждого пресета есть радиокнопка, и по умолчанию выбран показ всего',
  presetLabels.every(l => d.getElementById(l.getAttribute('for'))) && d.getElementById('ps-all').checked);
check('выбор пресета в стилях приглушает то, что в него не входит',
  /#ps-low:checked ~ \.body \.tw:not\(\.in-low\)\{opacity/.test(css) &&
  /#ps-speed:checked ~ \.body \.tw:not\(\.in-speed\)/.test(css) &&
  /#ps-fps:checked ~ \.body \.tw:not\(\.in-fps\)/.test(css));
// Ловушка, на которой чекер однажды уже промахнулся: если классы карточек собрать конкатенацией
// без пробела, получается «in-lowin-fps» — класс выглядит как «есть in», а подсветка пресета молча не работает.
// Поэтому проверяем не наличие подстроки, а разбор классов на токены.
const presetTokens = (card) => (card.className || '').split(/\s+/).filter(t => /^in-(low|speed|fps)$/.test(t));
const countWith = (token) => cards.filter(c => presetTokens(c).includes(token)).length;
const gluedCards = cards.filter(c => presetTokens(c).length === 0 && /in-[a-z]*in-/.test(c.className || ''));
check('классы пресетов на карточках не склеены («in-lowin-fps» — ошибка)', gluedCards.length === 0,
  `склеено ${gluedCards.length}`);
check(`состав пресетов считается по токенам классов: ${lowSize} / ${speedSize} / ${fpsSize}`,
  countWith('in-low') === lowSize && countWith('in-speed') === speedSize && countWith('in-fps') === fpsSize,
  `low ${countWith('in-low')}, speed ${countWith('in-speed')}, fps ${countWith('in-fps')}`);

check(`карточки помечены составом пресетов (${unionSize} твиков входят хотя бы в один)`,
  cards.filter(c => /in-low|in-speed|in-fps/.test(c.className)).length === unionSize,
  `${cards.filter(c => /in-low|in-speed|in-fps/.test(c.className)).length}`);
check('клик по пресету «Низкий пинг» переключает режим показа', (() => {
  presetLabels.find(l => /Низкий пинг/.test(text(l))).click();
  return d.getElementById('ps-low').checked;
})());
check('возврат к показу всего работает', (() => {
  presetLabels.find(l => /^Всё/.test(text(l))).click();
  return d.getElementById('ps-all').checked;
})());

// массовый выбор: три режима, меняющие вид ползунков
const selLabels = [...tweaks.querySelectorAll('label.seg')]
  .filter(l => /только рекомендуемое|включить все|отключить все/.test(text(l)));
check('три кнопки массового выбора на месте', selLabels.length === 3, selLabels.map(text).join(' | '));
check('«включить все» и «отключить все» действительно меняют вид ползунков в стилях',
  /#sel-all:checked ~ \.body \.tw \.sl\{/.test(css) && /#sel-none:checked ~ \.body \.tw \.sl\{/.test(css));
check('в режимах «все» и «ничего» ползунки не притворяются кликабельными',
  /#sel-all:checked ~ \.body \.tw \.sw input,#sel-none:checked ~ \.body \.tw \.sw input\{pointer-events:none\}/.test(css));
check('клик по «включить все» переключает режим', (() => {
  selLabels.find(l => /включить все/.test(text(l))).click();
  return d.getElementById('sel-all').checked;
})());
check('клик по «отключить все» переключает режим', (() => {
  selLabels.find(l => /отключить все/.test(text(l))).click();
  return d.getElementById('sel-none').checked;
})());
check('возврат к «только рекомендуемое» работает', (() => {
  selLabels.find(l => /только рекомендуемое/.test(text(l))).click();
  return d.getElementById('sel-rec').checked;
})());
check('честно сказано, сколько включено по умолчанию в программе',
  /по умолчанию включено 23 из 47/.test(text(tweaks)));
check('длинные описания спрятаны в «Подробнее»',
  cards.every(c => c.querySelector('details.tw-more')));
// Правило окна: на карточке — первое предложение, остальное в «Подробнее». Абзац в карточке
// делал её вдвое выше соседних, и список из 47 карточек читался как простыня.
const cardLines = cards.map(c => text(c.querySelector('.tw-sub')));
check('карточка показывает первое предложение, а не абзац',
  cardLines.every(line => line.length <= 141),
  `самая длинная — ${Math.max(...cardLines.map(line => line.length))} символов`);
check('описание заканчивается законченной мыслью, а не висит на полуслове',
  cardLines.every(line => /[.!?…]$/.test(line)),
  cardLines.find(line => !/[.!?…]$/.test(line)) || '');
check('сказано, что твик не пишется молча',
  /снапшот и точка восстановления/.test(text(tweaks)));

// ── маршрут, журнал, трей, настройки, автор ───────────────────────────────────────────────────
const routes = d.getElementById('page-routes');
// Числа берутся из каталога, а не вписываются копией: вписанное число врёт после первой правки
// каталога, а сообщение проверки при этом выглядит как правда.
check(`в справочнике ${catalog.routes.gameCount} игры`,
  routes.querySelectorAll('.tbl tbody tr').length >= catalog.routes.gameCount,
  `${routes.querySelectorAll('.tbl tbody tr').length}`);
check(`в справочнике ${catalog.routes.dns.length} DNS-чипов`,
  routes.querySelectorAll('.cards .chip.card').length === catalog.routes.dns.length,
  `${routes.querySelectorAll('.cards .chip.card').length}`);
check('честно сказано, что бесплатных способов четыре',
  /Бесплатных и безопасных способов — четыре/.test(text(routes)));
check('сказано, что роутер программа не настраивает',
  /Настройки роутера программа не меняет/.test(text(routes)));

// Плитки считаются из справочника, а не вписаны руками: вписанная цифра врёт после первой правки.
const routeTiles = [...routes.querySelectorAll('.tile')];
const tileValue = (i) => (routeTiles[i] ? text(routeTiles[i].querySelector('b')) : '');
const freePaths = catalog.routes.pathKinds.filter((k) => k.isFree).length;
check(`плитки маршрута считаются по справочнику: ${catalog.routes.games.length} / ${catalog.routes.dns.length} / `
  + `${catalog.routes.pathKinds.length} / ${freePaths}`,
  routeTiles.length === 4 &&
    tileValue(0) === String(catalog.routes.games.length) &&
    tileValue(1) === String(catalog.routes.dns.length) &&
    tileValue(2) === String(catalog.routes.pathKinds.length) &&
    tileValue(3) === String(freePaths),
  routeTiles.map((t) => text(t.querySelector('b'))).join('/'));

// Оформление, которое легко потерять при правках: перенос заголовков, отступ якоря,
// видимое кольцо фокуса и печатная версия — без них страница читается хуже, а с клавиатуры ездить нельзя.
const styleText = [...d.querySelectorAll('style')].map((el) => el.textContent).join('\n');
check('заголовки переносятся по-человечески (text-wrap: balance)', /h1,\s*h2,\s*h3[^{]*\{[^}]*text-wrap:\s*balance/.test(styleText));
check('якорь не прячется под липкой полосой (scroll-margin-top)', /scroll-margin-top:\s*\d+px/.test(styleText));
check('с клавиатуры видно, где фокус (focus-visible на ссылках и метках)', /a:focus-visible/.test(styleText) && /nav label:focus-within/.test(styleText));
check('есть печатная версия без меню', /@media print\s*\{/.test(styleText));

// Одна версия на всю программу: на витрине, в установщике и в файлах выпуска.
check(`версия на витрине совпадает с проектной (${projectVersion})`,
  projectVersion !== '' && html.includes(`версия ${projectVersion}`),
  (html.match(/версия [0-9][0-9.]*/) || ['не найдена'])[0]);

const journal = d.getElementById('page-journal');
check('в журнале есть большая кнопка возврата всех изменений',
  /Вернуть всё как было \(6\)/.test(text(journal)));
check('в журнале видно, что именно менялось, а не «настройки»',
  /Маршрут для 3\.4\.5\.6/.test(text(journal)) && /TCP/.test(text(journal)));
check('сказано, что значения возвращаются те, что были',
  /ровно те, что были/.test(text(journal)));

const tray = d.getElementById('page-tray');
check('в трее показана панель меню', /Custom Tweak/.test(text(tray.querySelector('.tray'))));
check('в меню трея пять пунктов: остановка, возврат, окно, настройки, выход',
  tray.querySelectorAll('.tray li').length === 5 && /Остановить оптимизацию/.test(text(tray)) &&
  /Выход/.test(text(tray)), `${tray.querySelectorAll('.tray li').length}`);
check('показаны три профиля потребления с интервалом и числом проб',
  tray.querySelectorAll('.prof').length === 3 && /проб\/мин/.test(text(tray)));
check('сказано, что закрытие окна не выключает оптимизацию',
  /Закрытие окна оптимизацию не выключает/.test(text(tray)));

const settings = d.getElementById('page-settings');
check('в настройках есть паузы и точка восстановления',
  /Пауза на батарее/.test(text(settings)) && /точку восстановления/.test(text(settings)));
check('телеметрия показана выключенной и недоступной', (() => {
  const box = [...settings.querySelectorAll('input[type=checkbox]')].pop();
  return box && box.disabled && /недоступна/.test(text(settings));
})());

const support = d.getElementById('page-support');
const supportLinks = [...d.querySelectorAll('a[href="https://dalink.to/doxaiz"]')];
check('кнопка поддержки ведёт на ссылку автора и открывается в новой вкладке',
  supportLinks.length === 2 && supportLinks.every(a => a.getAttribute('target') === '_blank' &&
    /noopener/.test(a.getAttribute('rel') || '')), `${supportLinks.length}`);
check('на экране автора написано, что программа бесплатная и без телеметрии',
  /бесплатная, без телеметрии/.test(text(support)));

// ── против лишнего текста ─────────────────────────────────────────────────────────────────────
check('внизу одна честная строка про макет',
  /Визуальный макет интерфейса/.test(text(d.querySelector('.foot'))) &&
  text(d.querySelector('.foot')).split('.').length <= 4);

const paragraphs = [...d.querySelectorAll('p, li, td, .tw-more p')].map(text).filter(t => t.length > 0);
const longParagraphs = paragraphs.filter(t => t.length > 320);
check('нет ни одного абзаца длиннее 320 символов', longParagraphs.length === 0,
  longParagraphs.slice(0, 2).map(t => t.slice(0, 60) + '…').join(' || '));

const allText = text(d.body);
const metaWords = ['раздел 1 из', 'готовность pingforge', 'сумма весов', 'рендерер',
  'check_ui_preview', 'сборка succeeded', 'тестов пройдено', 'docs/', 'README', 'это макет',
  'демонстрационные', 'каталог проекта: 47 твиков'];
const foundMeta = metaWords.filter(word => allText.toLowerCase().includes(word.toLowerCase()));
check('нет текста из рабочих документов проекта', foundMeta.length === 0, foundMeta.join(', '));
check('про макет сказано один раз и мелко, в подвале',
  (allText.match(/макет интерфейса/gi) || []).length === 1 &&
  /макет интерфейса/i.test(text(d.querySelector('.foot'))));
check('запрещённых обещаний нет',
  !/пинг 0|нулевой пинг|мгновенный пинг|мгновенный отклик|гарантированн|обходит блокировк/i.test(allText));

// Главная кнопка — не «запустить оптимизацию вообще», а «найти игру и следить за ней».
// Это обещание должно стоять рядом с кнопкой: иначе человек думает, что игру надо указывать вручную.
const heroNote = text(d.querySelector('.hero .auto-note'));
check('под кнопкой сказано, что игру программа находит сама и следит за ней',
  /ищет запущенную игру сама/i.test(heroNote) && /следит/i.test(heroNote), heroNote.slice(0, 80));
check('интервал контроля назван числом из каталога',
  new RegExp(`каждые ${catalog.realtime.monitorIntervalSeconds} с`).test(heroNote), heroNote.slice(0, 80));

const words = allText.split(/\s+/).length;
check('страница остаётся компактной: не больше 4000 слов текста', words <= 4000, `${words} слов`);
check('нет мёртвых элементов: ни одной кнопки без действия и без подписи',
  [...d.querySelectorAll('button')].every(b => text(b).length > 0));

console.log(`Файл: ${path.resolve(FILE)} (${(html.length / 1024).toFixed(0)} КБ, ${words} слов)`);
console.log(`=== пройдено ${ok}, проблем ${problems.length} ===`);
problems.forEach(p => console.log('  ✗ ' + p));
if (problems.length === 0) console.log('  все проверки пройдены');
process.exit(problems.length === 0 ? 0 : 1);
