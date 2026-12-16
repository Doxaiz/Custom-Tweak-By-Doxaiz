// Проверка документа с примерами (docs/ПРИМЕРЫ.md) — сверка построчно с каталогом.
//
// Смысл: примеры существуют, чтобы человек увидел, что именно изменится на его машине.
// Пример, в котором значение не совпадает с каталогом, хуже отсутствия примера: он выглядит
// как факт. Поэтому здесь пять разных способов проверки одного и того же документа:
//
//   1) структура: раздел на каждый твик каталога, ровно один;
//   2) перекрёстная сверка: путь, «было», «станет» и вердикт — дословно из catalog.json;
//   3) арифметика: счётчики в шапке и в заголовках частей совпадают с фактом;
//   4) числа из исходника: пороги замеров в разборах сверяются с кодом c7-live-checks.ps1;
//   5) гигиена: нет заглушек, относительные ссылки ведут на существующие файлы,
//      историческая стенограмма помечена номером прогона.
//
// Запуск: node tools/check_examples.js docs/ПРИМЕРЫ.md

const fs = require('fs');
const path = require('path');

const FILE = process.argv[2] || 'docs/ПРИМЕРЫ.md';
const C7 = path.join('tools', 'c7-live-checks.ps1');
const md = fs.readFileSync(FILE, 'utf8');
const dir = path.dirname(FILE);

// Каталог лежит рядом с документом — тот же файл, из которого собран документ.
const catalogPath = path.join(dir, 'catalog.json');
const catalog = JSON.parse(fs.readFileSync(catalogPath, 'utf8'));
const tweaks = catalog.tweaks;
const presets = catalog.presets;
const total = catalog.tweakCount;

let ok = 0;
const problems = [];
const check = (name, condition, detail) => {
  if (condition) ok++;
  else problems.push(name + (detail ? ` — ${detail}` : ''));
};

// Разделы: «### Пример N. `CODE` — …» для твиков и «### Пример N. Название — N твиков» для пресетов.
const sections = [...md.matchAll(/^### Пример (\d+)\. (.+)$/gm)]
  .map((m) => ({ number: Number(m[1]), head: m[2].trim(), body: '', start: m.index }));
sections.forEach((s, i) => {
  s.body = md.slice(s.start, i + 1 < sections.length ? sections[i + 1].start : md.length);
});
const tweakSections = sections.filter((s) => /^`[A-Z0-9_]+`/.test(s.head));
const sectionFor = (code) => tweakSections.find((s) => s.head.startsWith('`' + code + '`'));

// ── 1. структура ────────────────────────────────────────────────────────────────────────────
check('документ не пустой', md.length > 20000, `${md.length} символов`);
check('раздел на каждый твик каталога', tweakSections.length === total,
  `разделов ${tweakSections.length}, твиков ${total}`);

const missing = tweaks.filter((t) => !sectionFor(t.code)).map((t) => t.code);
check('нет твика без примера', missing.length === 0, missing.slice(0, 5).join(', '));

const duplicated = tweaks.filter((t) => tweakSections.filter((s) => s.head.startsWith('`' + t.code + '`')).length > 1)
  .map((t) => t.code);
check('ни один твик не показан дважды', duplicated.length === 0, duplicated.slice(0, 5).join(', '));

const unknown = tweakSections.filter((s) => !tweaks.some((t) => s.head.startsWith('`' + t.code + '`')))
  .map((s) => s.head.slice(0, 40));
check('нет примера с кодом, которого нет в каталоге', unknown.length === 0, unknown.slice(0, 3).join(' | '));

// Нумерация идёт подряд, без дыр и повторов: по номеру на пример ссылаются из переписки.
const numbers = sections.map((s) => s.number);
check('нумерация примеров подряд, без дыр',
  numbers.every((n, i) => n === i + 1),
  `всего ${numbers.length}, первый ${numbers[0]}, последний ${numbers[numbers.length - 1]}`);

// ── 2. перекрёстная сверка с каталогом ──────────────────────────────────────────────────────
const wrongLocator = [];
const wrongBefore = [];
const wrongAfter = [];
const wrongVerdict = [];
for (const t of tweaks) {
  const s = sectionFor(t.code);
  if (!s) continue;
  if (!s.body.includes('`' + t.resourceLocator + '`')) wrongLocator.push(t.code);
  if (!s.body.includes(t.defaultValueNoteRu.trim())) wrongBefore.push(t.code);
  if (t.recommendedRawValue) {
    if (!s.body.includes('станет: `' + t.recommendedRawValue + '`')) wrongAfter.push(t.code);
  } else if (!s.body.includes('считается на месте')) {
    wrongAfter.push(t.code);
  }
  if (!s.body.includes(t.verdictRu.trim())) wrongVerdict.push(t.code);
}
check('у каждого примера путь из каталога', wrongLocator.length === 0, wrongLocator.slice(0, 5).join(', '));
check('у каждого примера «было» дословно из каталога', wrongBefore.length === 0, wrongBefore.slice(0, 5).join(', '));
check('у каждого примера «станет» совпадает с рекомендованным значением',
  wrongAfter.length === 0, wrongAfter.slice(0, 5).join(', '));
check('у каждого примера вердикт из каталога', wrongVerdict.length === 0, wrongVerdict.slice(0, 5).join(', '));

// ── 3. арифметика: заявленные счётчики ──────────────────────────────────────────────────────
check('в шапке назван правильный счётчик твиков',
  md.includes(`по твикам | ${total} |`) || md.includes(`| ${total} |`), 'нет строки со счётчиком твиков');
check('часть 1 называет то же число, что каталог',
  md.includes(`Часть 1. «Было → станет»: ${total} примеров`), `ожидалось ${total}`);
check('часть 2 называет то же число пресетов',
  md.includes(`Часть 2. Пресеты: ${presets.length} примеров`), `ожидалось ${presets.length}`);

const presetSections = sections.filter((s) => !/^`[A-Z0-9_]+`/.test(s.head));
const presetWrong = [];
for (const p of presets) {
  const s = presetSections.find((x) => x.head.includes(p.titleRu));
  if (!s) { presetWrong.push('нет раздела: ' + p.titleRu); continue; }
  if (!s.head.includes(`${p.tweakCount} твиков`)) presetWrong.push(p.titleRu + ': число твиков');
  if (!s.body.includes(`счётчик пресета: ${p.tweakCount}`)) presetWrong.push(p.titleRu + ': строка счётчика');
}
check('у каждого пресета раздел с честным числом твиков', presetWrong.length === 0, presetWrong.slice(0, 4).join(' | '));

// ── 4. числа в разборах замеров есть в исходнике проверки ───────────────────────────────────
// Каждый порог ниже — не текст отчёта, а правило из кода. Если правило поменяют, а примеры
// забудут, эта проверка покраснеет первой.
const c7 = fs.readFileSync(C7, 'utf8');
// Порог значимости в проверке объявлен один раз ($thresholdMs) и берётся переменной: строки
// «0.5» и «-0.5» больше нет, и это не ослабление проверки, а её усиление — ниже отдельно
// проверяется, что объявление ровно одно и что оба вывода идут через него.
const fromSource = [
  ['$thresholdMs = 0.5', 'порог выигрыша 0,5 мс', '0,5'],
  ['(-$thresholdMs)', 'порог роста задержки', '0,5'],
  ['-lt 8', 'минимум откликов', '8'],
  ['15', 'сколько откликов собирается', '15'],
  ['$resamples = 1000', 'пересэмплов в бутстрэпе', '1000'],
  ['0.975', 'верхняя граница 95 % интервала', '95 %'],
];
const numbersWrong = fromSource
  .filter(([literal, , human]) => !c7.includes(literal) || !md.includes(human))
  .map(([, what, human]) => `${what} («${human}») отсутствует в исходнике или в примерах`);
check('каждый порог замера совпадает с кодом проверки', numbersWrong.length === 0, numbersWrong.slice(0, 3).join(' | '));

// Одно число на весь опыт: если порог снова расползётся копиями по местам, эта проверка скажет.
const thresholdDeclarations = (c7.match(/\$thresholdMs =/g) || []).length;
check('порог значимости объявлен ровно один раз', thresholdDeclarations === 1,
  `объявлений $thresholdMs: ${thresholdDeclarations}`);

const verdicts = ['нижняя граница больше', 'нижняя граница не выше порога', 'верхняя граница ниже'];
check('названы все три исхода судейства по пингу',
  verdicts.every((v) => md.includes(v)), verdicts.filter((v) => !md.includes(v)).join(', '));

// ── 5. гигиена ──────────────────────────────────────────────────────────────────────────────
const placeholders = ['TODO', 'FIXME', 'XXX', '???', 'undefined', 'NaN', 'null', '12 тестов', '⟨', '…?'];
const found = placeholders.filter((p) => md.includes(p) && !md.includes('`' + p + '`'));
check('нет заглушек и недоделанных мест', found.length === 0, found.join(', '));

const relative = [...md.matchAll(/\]\(([^)#\s]+)\)/g)]
  .map((m) => m[1])
  .filter((href) => !/^(https?:|mailto:)/.test(href));
const brokenLinks = relative.filter((href) => !fs.existsSync(path.resolve(dir, href)));
check('все относительные ссылки ведут на существующие файлы', brokenLinks.length === 0, brokenLinks.join(', '));
check('ссылки на проверки в документе есть', relative.some((h) => h.includes('check_examples.js')) &&
  relative.some((h) => h.includes('verify_all.py')));

check('историческая стенограмма помечена номером прогона', /прогон \d{6,}/.test(md),
  'без номера стенограмму нельзя сверить');
check('стенограмма называет прогон в заголовке примера',
  sections.some((s) => /^Прогон \d{6,}/.test(s.head)), 'нет раздела «Пример N. Прогон …»');
// Слово «мгновенные» здесь не ловим: это название настоящего твика («Мгновенные меню»),
// а не обещание задержки. Запрещены именно обещания результата.
check('запрещённых обещаний нет',
  !/пинг 0|нулевой пинг|гарантированн|снизит пинг на|ускорит в |100 %/i.test(md));

// Документ обязан сказать, чем он проверяется: иначе читатель не знает, верить ли числам.
check('документ называет все четыре способа проверки',
  ['check_examples.js', 'verify_all.py', 'c7-live-checks.ps1', 'render_examples.py'].every((n) => md.includes(n)));

console.log(`Файл: ${path.resolve(FILE)} (${(md.length / 1024).toFixed(0)} КБ, ${sections.length} примеров)`);
console.log(`Твиков в каталоге: ${total}; пресетов: ${presets.length}`);
console.log(`=== пройдено ${ok}, проблем ${problems.length} ===`);
problems.forEach((p) => console.log('  ✗ ' + p));
if (problems.length === 0) console.log('  все проверки пройдены');
process.exit(problems.length === 0 ? 0 : 1);
