using Xunit;

namespace PingForge.Tests;

/// <summary>
/// Сторожа живых проверок бэкендов: netsh и свойства сетевого адаптера.
///
/// Смысл: «проверено на живой Windows» — это утверждение, а не украшение. Оно держится на трёх местах:
/// шаг самопроверки читает свойство NIC на настоящей машине, сборка кладёт эту строку в аннотацию,
/// а C7-проверка применяет netsh-твик и смотрит на результат своим netsh. Пропадёт любое из трёх —
/// падает тест, а не тихо исчезает доказательство.
/// </summary>
public sealed class LiveBackendProofTests
{
    [Fact]
    public void Самопроверка_читает_свойство_адаптера_и_не_меняет_его()
    {
        string selfCheck = Read("checked-SelfCheck.cs");

        Assert.Contains("ЖИВОЕ СВОЙСТВО NIC", selfCheck, StringComparison.Ordinal);
        Assert.Contains("NIC_INTERRUPT_MODERATION", selfCheck, StringComparison.Ordinal);
        Assert.Contains("только чтение — программа его не меняла", selfCheck, StringComparison.Ordinal);
    }

    [Fact]
    public void Сборка_кладёт_чтение_свойств_NIC_в_аннотацию()
    {
        string workflow = Read("checked-build.yml");

        Assert.Contains("ЖИВОЕ СВОЙСТВО NIC", workflow, StringComparison.Ordinal);
    }

    [Fact]
    public void C7_проверка_применяет_netsh_твик_и_возвращает_значение()
    {
        string script = Read("checked-c7-live-checks.ps1");

        Assert.Contains("--tweaks=TCP_AUTOTUNING_NORMAL", script, StringComparison.Ordinal);
        Assert.Contains("autotuninglevel", script, StringComparison.Ordinal);
        // Значение перед опытом меняется вручную: иначе твик был бы «уже таким» и запись не доказана.
        Assert.Contains("autotuninglevel=$prepared", script, StringComparison.Ordinal);
        Assert.Contains("не удалось вернуть исходный autotuninglevel", script, StringComparison.Ordinal);

        // Аннотаций в прогоне не больше пятидесяти, поэтому доказательства обязаны попасть в файл,
        // который сборка и так кладёт в артефакты. Путь в build.yml без этого файла — обещание пустоты.
        Assert.Contains("c7-live-checks.log", script, StringComparison.Ordinal);
    }

    [Fact]
    public void C7_проверка_пишет_свойство_NIC_и_смотрит_своим_глазом()
    {
        string script = Read("checked-c7-live-checks.ps1");

        // Чтения свойства мало: доказательством считается запись, увиденная СВОИМ чтением системы,
        // а не ответом службы. Откат обязан вернуть прежнее значение — иначе это не откат.
        Assert.Contains("Get-NetAdapterAdvancedProperty", script, StringComparison.Ordinal);
        Assert.Contains("--tweaks=$($chosen.Code)", script, StringComparison.Ordinal);
        Assert.Contains("NIC после применения", script, StringComparison.Ordinal);
        Assert.Contains("NIC после отката", script, StringComparison.Ordinal);

        // Драйверы разные, и свойства NIC может не быть вовсе. Тогда проверка честно пропускает опыт
        // и говорит об этом словами, а не выдаёт пропуск за доказательство.
        Assert.Contains("запись не проверялась, это не провал", script, StringComparison.Ordinal);

        // «Служба сказала успех, а в системе не изменилось» — провал, и он должен называться.
        Assert.Contains("служба сказала «применено», а свойство NIC осталось", script, StringComparison.Ordinal);
    }

    [Fact]
    public void Живые_доказательства_C7_попадают_на_страницу_выпуска()
    {
        string script = Read("checked-c7-live-checks.ps1");
        string workflow = Read("checked-build.yml");

        // Аннотаций в прогоне ограниченное число, и последние строки (про свойство NIC в том числе)
        // в них не влезают. Поэтому доказательства обязаны лечь в файл, а сборка — забрать его
        // на страницу выпуска: журналы прогона живут три дня, доказательство — дольше.
        Assert.Contains("live-proof.md", script, StringComparison.Ordinal);
        Assert.Contains("live-proof.md", workflow, StringComparison.Ordinal);
        Assert.Contains("## Живые доказательства этого прогона", workflow, StringComparison.Ordinal);
    }

    [Fact]
    public void C7_выбирает_тот_же_адаптер_что_и_программа()
    {
        string script = Read("checked-c7-live-checks.ps1");

        // Один прогон уже показал цену расхождения: служба читала синтетический Hyper-V,
        // проверка — настоящую карту, и обе были «правы» по-своему. Теперь правило одно.
        Assert.Contains("$virtualMarkers", script, StringComparison.Ordinal);
        Assert.Contains("Find-NetRoute -RemoteIPAddress '1.1.1.1'", script, StringComparison.Ordinal);
        Assert.Contains("PhysicalMediaType", script, StringComparison.Ordinal);
        // Физических может не быть вовсе — тогда берём то, что есть, а не падаем.
        Assert.Contains("if ($solidAdapters.Count -eq 0) { $solidAdapters = $upAdapters }", script,
            StringComparison.Ordinal);
    }

    [Fact]
    public void Самопроверка_доказывает_что_настройки_ввода_доходят_до_сеанса()
    {
        string selfCheck = Read("checked-SelfCheck.cs");

        // Четыре опыта слоя ввода: мышь, клавиатура, FilterKeys, задержка наведения.
        // Каждый обязан читать состояние сеанса, а не только реестр.
        Assert.Contains("SystemParametersInfo(SPI_GETMOUSE)", selfCheck, StringComparison.Ordinal);
        Assert.Contains("SPI_GETKEYBOARDDELAY", selfCheck, StringComparison.Ordinal);
        Assert.Contains("FILTERKEYS:", selfCheck, StringComparison.Ordinal);
        Assert.Contains("НАВЕДЕНИЕ:", selfCheck, StringComparison.Ordinal);
        Assert.Contains("КЛАВИАТУРА:", selfCheck, StringComparison.Ordinal);
        Assert.Contains("УКАЗАТЕЛЬ:", selfCheck, StringComparison.Ordinal);
        // Прежние значения обязаны возвращаться: опыт не оставляет машину изменённой.
        Assert.Contains("вернулось", selfCheck, StringComparison.Ordinal);
    }

    [Fact]
    public void C7_соединяет_запись_службы_с_сеансом_через_тот_же_класс_что_и_окно()
    {
        string script = Read("checked-c7-live-checks.ps1");

        // Сквозной путь слоя ввода: служба применила твики, проверка довела профиль до сеанса
        // тем же системным вызовом, что и программа, и прочитала, что сеанс отдаёт.
        Assert.Contains("KEYBOARD_REPEAT_DELAY_MIN", script, StringComparison.Ordinal);
        Assert.Contains("PingForgeInput", script, StringComparison.Ordinal);      // системный вызов, как в программе
        Assert.Contains("0x0003", script, StringComparison.Ordinal);              // SPI_GETMOUSE
        Assert.Contains("0x0016", script, StringComparison.Ordinal);              // SPI_GETKEYBOARDDELAY
        Assert.Contains("сеанс ввода:", script, StringComparison.Ordinal);        // строка доказательства
    }

    [Fact]
    public void C7_проверяет_что_служба_поднимается_сама_после_падения()
    {
        string script = Read("checked-c7-live-checks.ps1");

        // Обещание «служба перезапускается сама» держится на sc failure в установщике.
        // Живая проверка обязана это доказать, а не пересказать установщик.
        Assert.Contains("Stop-Process -Id $pidBefore -Force", script, StringComparison.Ordinal);
        Assert.Contains("поднялась сама", script, StringComparison.Ordinal);
        Assert.Contains("журнал службы после падения", script, StringComparison.Ordinal);
    }

    [Fact]
    public void C7_проверяет_ротацию_журнала_службы_живьём()
    {
        string script = Read("checked-c7-live-checks.ps1");

        // Предел журнала — 5 МБ и три файла. Обещание «журнал не растёт бесконечно» надо доказать,
        // а не пересказать настройку: журнал раздувается заранее, служба его поворачивает.
        Assert.Contains("5 * 1MB", script, StringComparison.Ordinal);
        Assert.Contains("раздут до", script, StringComparison.Ordinal);
        Assert.Contains("Ротация подтверждена", script, StringComparison.Ordinal);
    }

    [Fact]
    public void Отчёт_о_падении_пишется_настоящим_обработчиком_и_проверяется_живьём()
    {
        string app = Read("checked-App.xaml.cs");
        string script = Read("checked-c7-live-checks.ps1");

        // Диагностический режим не заводит свой писатель: он зовёт тот же CrashGuard.Report,
        // что и настоящая ошибка. Иначе «отчёт появился» ничего не доказывало бы.
        Assert.Contains("--crash-report", app, StringComparison.Ordinal);
        Assert.Contains("CrashGuard.Report(", app, StringComparison.Ordinal);

        // И живая проверка обязана убедиться, что в файле есть текст проверочного исключения.
        Assert.Contains("C7: проверочное исключение", script, StringComparison.Ordinal);
        Assert.Contains("Отчёт о падении", script, StringComparison.Ordinal);
    }

    [Fact]
    public void C7_измеряет_пинг_до_и_после_и_судит_по_доверительному_интервалу()
    {
        string script = Read("checked-c7-live-checks.ps1");

        // «Реально понижает пинг» проверяется измерением, а не обещанием: свои замеры до и после,
        // бутстрэп-интервал разницы медиан, порог значимости в половину миллисекунды.
        Assert.Contains("Get-RttSamples", script, StringComparison.Ordinal);
        // ICMP на сборочных машинах часто закрыт — запасной замер TCP-рукопожатием обязателен.
        Assert.Contains("Get-TcpRttSamples", script, StringComparison.Ordinal);
        Assert.Contains("Get-MedianDifferenceCi", script, StringComparison.Ordinal);
        Assert.Contains("в пределах шума", script, StringComparison.Ordinal);
        // Состав опыта берётся из каталога. Раньше здесь стоял список из трёх кодов, вписанный руками:
        // TcpAckFrequency — вторая половина отключения задержанных подтверждений — в него не входил,
        // зато входили два твика, которые снижения задержки не заявляют. Проверка мерила не тот набор,
        // который даёт кнопка, и не тот эффект, который программа обещает.
        Assert.Contains("LowLatencyGaming", script, StringComparison.Ordinal);
        Assert.Contains("[int]$_.ping -lt 0", script, StringComparison.Ordinal);
        // И только то, что пишется реестром или netsh: свойства драйвера NIC и MTU на сборочной машине
        // отвечают «не поддерживается» и валили бы весь опыт вместо того, чтобы мерить задержку.
        Assert.Contains("$_.mechanism -eq 'NetshCommand'", script, StringComparison.Ordinal);

        // «Не поддерживается этой версией Windows» — факт о машине, а не провал проверки: так ответила
        // сама Windows (rsc на сборочном образе). Но и молчать нельзя — иначе «применено» означало бы
        // и то, и другое. Необъяснённое «не применено» по-прежнему валит прогон.
        Assert.Contains("SkippedUnsupported", script, StringComparison.Ordinal);
        Assert.Contains("Пинг: на этой машине не поддерживается", script, StringComparison.Ordinal);
        Assert.Contains("не применено без объяснения", script, StringComparison.Ordinal);
        Assert.Contains("которые сами заявляют снижение задержки", script, StringComparison.Ordinal);
        Assert.Contains("--tweaks=$($pingTweakCodes -join ',')", script, StringComparison.Ordinal);

        // Где именно задержка: до шлюза — своя сторона, остальное — путь. Без этого «пинг не
        // снизился» читается как «программа не сработала», хотя время уходит дальше роутера.
        Assert.Contains("Первый шаг: до шлюза", script, StringComparison.Ordinal);

        // Рукопожатие не показывает работу Нейгла вовсе: в SYN/SYN-ACK его нет. Поэтому появился
        // второй замер — две мелкие отправки подряд на эхо-сервер, где вторая как раз и ждёт
        // подтверждения первой. Сокет обязан остаться с настройками по умолчанию, иначе проверка
        // сама отключила бы то, что собралась мерить.
        Assert.Contains("Get-PipelinedEchoSamples", script, StringComparison.Ordinal);
        // Эхо-сервер на сборочной сети оказался закрыт (0 откликов), поэтому есть второй способ того же
        // замера: два коротких запроса подряд по одному соединению. Второй ответ приходит на круг
        // позже — это и есть Нейгл, и это видно без всякого эха.
        Assert.Contains("Get-PipelinedHttpSamples", script, StringComparison.Ordinal);
        Assert.Contains("два запроса подряд на", script, StringComparison.Ordinal);

        // И холостой опыт у этого замера тоже: без второй серии «выигрыш значим» могло бы означать
        // просто «сеть в этот момент была другой».
        Assert.Contains("Холостой опыт по мелким отправкам", script, StringComparison.Ordinal);

        // Обменов на серию больше, чем у пинга: сеть сборочной машины общая, эффект меньше, и на 15
        // обменах интервал выходил то значимым (1,03–4,67 мс), то нет (0,27–5,32). Больше обменов —
        // уже интервал, правило и порог те же.
        Assert.Contains("$exchangeCount = 31", script, StringComparison.Ordinal);

        // Куда легла запись: твик пишется в ветку конкретного интерфейса, и если это не тот интерфейс,
        // через который идёт трафик, он не делает ничего — а замер этого не покажет, потому что
        // мерить будет нечего. Проверка сверяет маршрут по умолчанию с той веткой, где стоит
        // TcpAckFrequency=1, и расхождение называет провалом, а не «наблюдением».
        Assert.Contains("Куда легла запись", script, StringComparison.Ordinal);
        Assert.Contains("TcpAckFrequency=1 стоит в", script, StringComparison.Ordinal);
        Assert.Contains("твик лёг не на тот интерфейс", script, StringComparison.Ordinal);
        Assert.Contains("две мелкие отправки подряд", script, StringComparison.Ordinal);
        Assert.Contains("TCP_NODELAY программой не выставляется", script, StringComparison.Ordinal);
        Assert.DoesNotContain("NoDelay = $true", script, StringComparison.Ordinal);

        // Условие называется вместе с выводом — как и у вердикта по пингу.
        Assert.Contains("Условие, при котором это верно", script, StringComparison.Ordinal);
        Assert.Contains("Условие, при котором выигрыш был бы виден", script, StringComparison.Ordinal);
        Assert.Contains("на вашу сторону (до шлюза", script, StringComparison.Ordinal);

        // Порог половины миллисекунды объясняется, а не просто применяется: он одно число на весь
        // опыт (раньше 0,5 было вписано трижды) и сравнивается с шумом, который метод показывает
        // на живых числах. Холостой опыт — две серии подряд без изменений между ними.
        Assert.Contains("Холостой опыт:", script, StringComparison.Ordinal);
        Assert.Contains("$thresholdMs = 0.5", script, StringComparison.Ordinal);
        Assert.Contains("где ничего не меняли", script, StringComparison.Ordinal);
    }

    [Fact]
    public void C7_включает_кнопку_живого_поиска_и_проверяет_чистый_выход()
    {
        string script = Read("checked-c7-live-checks.ps1");

        // Главная кнопка — «найти игру и следить за ней». Проверка обязана нажимать её по-настоящему
        // и принимать честный отказ, когда игры нет: иначе «оптимизировано» появлялось бы на пустом месте.
        Assert.Contains("--realtime", script, StringComparison.Ordinal);
        Assert.Contains("Run-SmokeCapture", script, StringComparison.Ordinal);
        Assert.Contains("не найдена", script, StringComparison.Ordinal);

        // И после нажатия в системе не должно остаться маршрутов: сравниваем таблицу до и после.
        Assert.Contains("Get-NetRoute", script, StringComparison.Ordinal);
        Assert.Contains("таблица маршрутов до и после", script, StringComparison.Ordinal);
    }

    [Fact]
    public void G1_соединяет_udp_розетку_и_сообщает_её_состояние()
    {
        string script = Read("checked-games-live-checks.ps1");

        // Найдено на живом прогоне: Fortnite «не назван» при живом потоке. У несоединённой
        // UDP-розетки в таблице соединений Windows нет удалённого адреса вовсе — службе видеть
        // нечего, а проверка писала «служба не назвала игру», то есть винила не того.
        Assert.Contains("$udp.Connect($Target, $Port)", script, StringComparison.Ordinal);
        Assert.Contains("эмулятор не смог отправить пакеты", script, StringComparison.Ordinal);
        Assert.Contains("не оставил маркера за 15 с", script, StringComparison.Ordinal);
        Assert.Contains("-Marker $udpMarker", script, StringComparison.Ordinal);
        Assert.Contains("состояние отправки: $udpState", script, StringComparison.Ordinal);
    }

    [Fact]
    public void C7_измеряет_пути_и_снимает_временные_маршруты()
    {
        string script = Read("checked-c7-live-checks.ps1");

        // «Ищет лучшие маршруты» — это не только формула выбора, но и сама кнопка «Измерить пути»:
        // служба добавляет временные маршруты через узлы, меряет каждый путь и снимает их.
        Assert.Contains("--route-measure", script, StringComparison.Ordinal);
        Assert.Contains("Измерение путей", script, StringComparison.Ordinal);

        // Отказ обязан быть честным, а таблица маршрутов — прежней.
        Assert.Contains("причина названа службой", script, StringComparison.Ordinal);
        Assert.Contains("временных маршрутов не осталось", script, StringComparison.Ordinal);

        // Шаг обязан сам создать себе узел — иначе на сборочной машине он навсегда упирается
        // в «в настройках нет ни одного узла» и до настоящего замера не доходит.
        Assert.Contains("проверка сама создала себе узел", script, StringComparison.Ordinal);
        Assert.Contains("настройки возвращены как были", script, StringComparison.Ordinal);
        Assert.Contains("RoutingNodes", script, StringComparison.Ordinal);

        // И живой поток игры: без него служба честно отвечает «игра не найдена», и настоящий
        // замер путей не случается ни разу. Имя процесса — настоящее имя клиента игры.
        Assert.Contains("FortniteClient-Win64-Shipping.exe", script, StringComparison.Ordinal);
        Assert.Contains("проверка подняла живой поток игры", script, StringComparison.Ordinal);
        Assert.Contains("живой поток игры остановлен", script, StringComparison.Ordinal);
    }

    [Fact]
    public void U_объясняет_себя_когда_служба_не_поднялась_или_молчит()
    {
        string script = Read("checked-u-live-checks.ps1");

        // Урок, повторявшийся трижды: проверка, которая врёт о причине, хуже отсутствующей.
        // Здесь закрыты оба места, где раньше отчёт говорил «не поднялась» и молчал о том,
        // что видел сам: ожидание статуса и поиск фраз в журнале службы.
        Assert.Contains("Get-ServiceDiagnosis", script, StringComparison.Ordinal);
        Assert.Contains("последние строки журнала", script, StringComparison.Ordinal);
        Assert.Contains("искал фразу", script, StringComparison.Ordinal);
        Assert.Contains("Get-LogMiss", script, StringComparison.Ordinal);

        // Цикл рестартов виден по событиям Windows, а не по состоянию «Running»:
        // ноль событий 7031/7034 и есть доказательство, что база не роняла службу.
        Assert.Contains("Service Control Manager", script, StringComparison.Ordinal);
        Assert.Contains("нет событий 7031/7034 о ней", script, StringComparison.Ordinal);
        Assert.Contains("Get-CrashCount $restartSince", script, StringComparison.Ordinal);
    }

    [Fact]
    public void U_отдаёт_свои_доказательства_на_страницу_выпуска()
    {
        string script = Read("checked-u-live-checks.ps1");

        // Живая проверка, о которой на странице релиза не сказано ни слова, для читателя
        // не существует. Шаг C7 пишет файл доказательств перезаписью, поэтому U дописывает —
        // иначе одно доказательство стирало бы другое.
        Assert.Contains("live-proof.md", script, StringComparison.Ordinal);
        Assert.Contains("Add-Content", script, StringComparison.Ordinal);
        Assert.Contains("0 событий 7031/7034 в журнале System", script, StringComparison.Ordinal);
        // «Событий не нашлось» — это ноль, а не отказ чтения: без этой ветки доказательство
        // «служба не падала» молча не появлялось, хотя событий действительно не было.
        Assert.Contains("Get-WinEvent -LogName 'System' -MaxEvents 1", script, StringComparison.Ordinal);
        Assert.Contains("if (-not $readable) { return -1 }", script, StringComparison.Ordinal);
        // Диагностика не имеет права уронить проверку: счёт не получился — это «не знаю»,
        // а не провал шага.
        Assert.Contains("try { $crashes = Get-CrashCount $restartSince }", script, StringComparison.Ordinal);
        Assert.Contains("копия базы снята до применения твиков", script, StringComparison.Ordinal);

        // Порядок занимаемого места — своим чтением файлов, а не ответом службы.
        Assert.Contains("хранилище программы после работы", script, StringComparison.Ordinal);
        // «Ноль байт» и «файла нет» — разные ответы: путать их значит врать читателю мелочью.
        Assert.Contains("настройки: $settingsText", script, StringComparison.Ordinal);
        Assert.Contains("'файла нет'", script, StringComparison.Ordinal);
    }

    [Fact]
    public void B_показывает_что_видел_когда_служба_молчит_или_строки_нет()
    {
        string workflow = Read("checked-build.yml");

        // «ждём истекло» и «строки [6/7] нет» — это загадки для того, кто будет разбирать прогон.
        // Отчёт обязан назвать состояние службы, её журнал и то, что реально пришло от утилиты.
        Assert.Contains("служба не перешла в Running за 90 с", workflow, StringComparison.Ordinal);
        Assert.Contains("в выводе утилиты нет строки [6/7]", workflow, StringComparison.Ordinal);
        Assert.Contains("routing-live узлы маршрутизации", workflow, StringComparison.Ordinal);
    }

    [Fact]
    public void T_отдаёт_свои_доказательства_и_провал_называет_упавший_шаг()
    {
        string workflow = Read("checked-build.yml");

        // «Удаление не оставляет следов» и «обновление сохраняет данные» — самые дорогие
        // обещания программы. Если они живут только в журнале прогона, для читателя выпуска
        // их не существует: T дописывает доказательства в тот же файл, что C7 и U.
        Assert.Contains("T: удаление без выбора вернуло отказ", workflow, StringComparison.Ordinal);
        Assert.Contains("T: установка поверх работающей службы сохранила настройки", workflow, StringComparison.Ordinal);
        Assert.Contains("T: обновление поверх подтверждённой стабильной версии", workflow, StringComparison.Ordinal);
        Assert.Contains("Доказательств шага T дописано", workflow, StringComparison.Ordinal);

        // Если прежнего стабильного релиза нет, проверять обновление поверх него не на чем —
        // и это должно быть сказано, а не скрыто молчанием.
        Assert.Contains("T: обновление поверх прежней версии проверить нечем", workflow, StringComparison.Ordinal);

        // Комментарий о провале обязан называть шаг, а не заставлять угадывать его по имени
        // файла журнала: имя читается из API прогона.
        Assert.Contains("Упавшие шаги: ", workflow, StringComparison.Ordinal);

        // И упавшие автотесты по именам: аннотации GitHub обрезаются, и однажды причину
        // пришлось вычитывать из прогона вручную. TRX лежит рядом — имя берётся оттуда.
        Assert.Contains("UnitTestResult", workflow, StringComparison.Ordinal);
        Assert.Contains("Упавших автотестов: ", workflow, StringComparison.Ordinal);
        Assert.Contains("select(.conclusion==\"failure\") | .name", workflow, StringComparison.Ordinal);
    }

    [Fact]
    public void B_и_G_отдают_доказательства_на_страницу_выпуска()
    {
        string workflow = Read("checked-build.yml");
        string script = Read("checked-games-live-checks.ps1");

        // «Служба называет игру по живому потоку» и «узлы маршрутизации» — обещания программы.
        // Пока их подтверждение живёт только в журнале прогона, для читателя выпуска их нет.
        Assert.Contains("B: узлы маршрутизации через службу — ", workflow, StringComparison.Ordinal);
        Assert.Contains("G: Minecraft назван по живому потоку", script, StringComparison.Ordinal);
        Assert.Contains("G: Fortnite назван по живому потоку", script, StringComparison.Ordinal);
        Assert.Contains("G: игра не угадывается по имени процесса", script, StringComparison.Ordinal);
        Assert.Contains("Доказательств шага G записано", script, StringComparison.Ordinal);

        // Пропуск — тоже ответ: если сеть раннера не пустила поток, это должно быть сказано,
        // а не выглядеть как молчаливое «всё хорошо».
        Assert.Contains("Это пропуск, а не успех", script, StringComparison.Ordinal);

        // Minecraft назывался, но строка доказательства появлялась только в одном из четырёх
        // исходов: на странице выпуска о нём была тишина. Теперь строка есть при любом исходе,
        // где игра и адрес названы.
        Assert.Contains("способ замера не назван (молчащий эмулятор)", script, StringComparison.Ordinal);
        Assert.Contains("число дали пробы («$($result.Method)»), источник чисел проверяется самопроверкой", script, StringComparison.Ordinal);
    }

    [Fact]
    public void Страница_выпуска_показывает_окно_и_объясняет_ограничения_сборочной_машины()
    {
        string workflow = Read("checked-build.yml");

        // Снимок сделан самой программой на сборочной Windows: это единственное место, где
        // читатель видит окно, не устанавливая ничего. Значит, он обязан доехать до релиза,
        // а ссылка на него — работать.
        Assert.Contains("releases/download/${{ github.ref_name }}/app-window.png", workflow, StringComparison.Ordinal);
        Assert.Contains("dist/app-window.png", workflow, StringComparison.Ordinal);

        // И снимки остальных разделов: внешний вид проверяется по настоящему окну, а не по макету
        // в браузере. Разделы переключаются по тем же именам, что читает экранный диктор.
        Assert.Contains("app-tweaks.png", workflow, StringComparison.Ordinal);
        Assert.Contains("Раздел Твики", workflow, StringComparison.Ordinal);
        Assert.Contains("dist/app-*.png", workflow, StringComparison.Ordinal);

        // И честность про пределы сборочной машины: ICMP и TCP наружу там закрыты, поэтому
        // в доказательствах бывают отказы. Молчать об этом значит выдавать предел машины
        // за поведение программы.
        Assert.Contains("Чего ждать от этих строк", workflow, StringComparison.Ordinal);
        // По кускам, а не одной строкой с переносом: на Windows файл приезжает с \r\n,
        // и сторож, склеенный через \n, падал бы от одной только разницы переводов строки.
        Assert.Contains("Это ограничение", workflow, StringComparison.Ordinal);
        Assert.Contains("машины, а не программы", workflow, StringComparison.Ordinal);

        // Читатель должен понимать два слова, которые встречаются в доказательствах: «пропуск»
        // (не смогли, причина рядом) и «проверить нечем» (сравнивать было не с чем). И знать,
        // что релиз один: номер тот же, содержимое новое — судить по суммам, а не по версии.
        Assert.Contains("Как читать доказательства", workflow, StringComparison.Ordinal);
        Assert.Contains("Номер версии один, содержимое — разное", workflow, StringComparison.Ordinal);

        // Три исхода опыта с пингом должны быть названы на странице: иначе «задержка выросла»
        // читается как поломка, а «в пределах шума» — как выигрыш.
        Assert.Contains("Вывод о пинге читается вместе с интервалом", workflow, StringComparison.Ordinal);
        Assert.Contains("разница в пределах шума", workflow, StringComparison.Ordinal);

        // И откуда взялся сам порог: читатель не должен верить числу «на глаз». Порог объяснён
        // по роли (интервал — шум, порог — мелочь) и проверен холостым опытом в доказательствах.
        Assert.Contains("Откуда порог половины миллисекунды", workflow, StringComparison.Ordinal);
        Assert.Contains("целочисленного ICMP-отклика", workflow, StringComparison.Ordinal);
        Assert.Contains("холостым опытом", workflow, StringComparison.Ordinal);
        Assert.Contains("две серии подряд", workflow, StringComparison.Ordinal);
        // ICMP наружу часто закрыт, и тогда шаг TCP-замера мельче — страница обязана сказать,
        // что порог остаётся нижней планкой, иначе доказательство про TCP звучало бы иначе, чем текст.
        Assert.Contains("TCP-рукопожатием", workflow, StringComparison.Ordinal);
        Assert.Contains("порог остаётся нижней планкой", workflow, StringComparison.Ordinal);
        Assert.Contains("сверяйте `SHA256SUMS.txt` из этого релиза", workflow, StringComparison.Ordinal);

        // Программа и служба — разные процессы, и без прав администратора программа только читает.
        // Это самое частое место непонимания, и оно должно быть объяснено на странице выпуска.
        Assert.Contains("Что такое служба и почему она отдельно", workflow, StringComparison.Ordinal);
        Assert.Contains("канал только для чтения", workflow, StringComparison.Ordinal);
        Assert.Contains("Отказ приходит до любых", workflow, StringComparison.Ordinal);

        // И про откат: он возвращает своё и не переписывает чужое — это обещание, которое
        // должно быть названо на странице, а не только в подсказке внутри программы.
        Assert.Contains("вернуть всё как было", workflow, StringComparison.Ordinal);
        Assert.Contains("Чужие настройки она не трогает", workflow, StringComparison.Ordinal);
    }

    [Fact]
    public void Вывод_по_пингу_совпадает_по_направлению_с_программой()
    {
        string script = Read("checked-c7-live-checks.ps1");

        // Найдено на живом прогоне: медианы 10.4 → 11.28 мс, а отчёт говорил «выигрыш значим».
        // В скрипте интервал считался «после минус до», а пороги применялись как в программе,
        // где разница — «до минус после». Направление обязано совпадать с GainVerdict.
        Assert.Contains("(Get-MedianValue $b) - (Get-MedianValue $a)", script, StringComparison.Ordinal);
        Assert.Contains("разница медиан (до − после)", script, StringComparison.Ordinal);
        Assert.Contains("задержка уменьшилась в любом случае", script, StringComparison.Ordinal);

        // Интервал обязан быть воспроизводимым: те же замеры — тот же интервал, и зерно то же,
        // что в программе. Без зерна опубликованное число нельзя перепроверить, а с разными
        // зёрнами один и тот же замер даёт два разных интервала.
        Assert.Contains("$rng = [System.Random]::new(20261116)", script, StringComparison.Ordinal);
        Assert.Contains("бутстрэпом с фиксированным зерном", script, StringComparison.Ordinal);
    }

    [Fact]
    public void Пинг_не_снизился_и_окно_говорит_почему()
    {
        string optimize = Read("checked-OptimizeView.xaml");
        string workflow = Read("checked-build.yml");

        // Обратная связь от человека, а не догадка: «проверил — снижения пинга в игре нет».
        // Ответ не оправдание, а объяснение в самом окне: путь до сервера настройки Windows
        // не сокращают, сервер выбирает матчмейкер, а высокую задержку обычно даёт канал.
        Assert.Contains("WhyNoGainCard", optimize, StringComparison.Ordinal);
        Assert.Contains("Пинг не снизился — почему", optimize, StringComparison.Ordinal);
        Assert.Contains("путь до сервера игры", optimize, StringComparison.Ordinal);
        Assert.Contains("матчмейкер", optimize, StringComparison.Ordinal);
        Assert.Contains("Проверить сеть", optimize, StringComparison.Ordinal);
        Assert.Contains("в пределах шума", optimize, StringComparison.Ordinal);

        // И на странице выпуска то же самое — до скачивания, а не после первого разочарования.
        Assert.Contains("Если пинг в игре не снизился", workflow, StringComparison.Ordinal);
        Assert.Contains("матчмейкер", workflow, StringComparison.Ordinal);
    }

    [Fact]
    public void Зелёное_число_на_главном_экране_означает_подтверждённый_выигрыш()
    {
        string optimize = Read("checked-OptimizeView.xaml");
        string viewModel = Read("checked-MainViewModel.cs");

        // Раньше Foreground у HeroRttValue был прибит к Accent: число светилось зелёным и тогда,
        // когда строка рядом честно писала «разница в пределах шума». Человек читал цвет, а не
        // строку, и решал, что пинг упал. Теперь цвет — часть вердикта: акцент только при
        // подтверждённом выигрыше больше шума, иначе обычный текст.
        Assert.Contains("HeroRttIsWin", optimize, StringComparison.Ordinal);
        Assert.Contains("DataTrigger Binding=\"{Binding HeroRttIsWin}\" Value=\"True\"", optimize, StringComparison.Ordinal);
        Assert.Contains("BasedOn=\"{StaticResource StatValue}\"", optimize, StringComparison.Ordinal);
        // Прежняя безусловная заливка акцентом не должна вернуться: она спорила с текстом вердикта.
        Assert.DoesNotContain("x:Name=\"HeroRttValue\" Style=\"{StaticResource StatValue}\"", optimize, StringComparison.Ordinal);

        Assert.Contains(
            "public bool HeroRttIsWin => GainConfirmed && ImprovementMs is > GainVerdict.MeaningfulMs;",
            viewModel,
            StringComparison.Ordinal);
        Assert.Contains("OnPropertyChanged(nameof(HeroRttIsWin));", viewModel, StringComparison.Ordinal);

        // Числа, по которым вынесен вердикт, и условие вывода — на экране, а не только в модели:
        // человек должен видеть интервал и то, при каком условии сравнение законно.
        Assert.Contains("{Binding GainVerdictRu", optimize, StringComparison.Ordinal);
        Assert.Contains("{Binding GainConditionRu", optimize, StringComparison.Ordinal);
        Assert.Contains("DataTrigger Binding=\"{Binding GainConditionRu}\" Value=\"{x:Null}\"", optimize, StringComparison.Ordinal);
        Assert.Contains("public string? GainConditionRu", viewModel, StringComparison.Ordinal);
        Assert.Contains("Условие вывода:", viewModel, StringComparison.Ordinal);
    }

    [Fact]
    public void Карточка_твика_не_превращается_в_простыню()
    {
        string tweaks = Read("checked-TweaksView.xaml");
        string rows = Read("checked-TweakRows.cs");
        string cardText = Read("checked-CardText.cs");

        // На карточке — первое предложение, продолжение — в «Подробнее» той же карточки.
        Assert.Contains("Text=\"{Binding ShortRu}\"", tweaks, StringComparison.Ordinal);
        Assert.Contains("Text=\"{Binding RestRu}\"", tweaks, StringComparison.Ordinal);
        Assert.DoesNotContain("Text=\"{Binding WhatItDoesRu}\"", tweaks, StringComparison.Ordinal);

        // Пустой остаток не рисуется пустым блоком: повторять короткое описание дважды нельзя.
        Assert.Contains(
            "Visibility=\"{Binding RestRu, Converter={StaticResource StringToVisibility}}\"",
            tweaks,
            StringComparison.Ordinal);

        Assert.Contains("public const int MaxChars = 140;", cardText, StringComparison.Ordinal);
        Assert.Contains(
            "(string shortRu, string restRu) = CardText.Split(whatItDoesRu);",
            rows,
            StringComparison.Ordinal);
    }

    [Fact]
    public void Ошибка_сборки_видна_в_аннотации_а_не_только_в_журнале()
    {
        string workflow = Read("checked-build.yml");

        // Журнал шага из API не читается (сервер файлов GitHub отвечает EOF), поэтому ошибка
        // компиляции раньше была невидима: оставалось «Process completed with exit code 1».
        Assert.Contains("Tee-Object -Variable buildOutput", workflow, StringComparison.Ordinal);
        Assert.Contains("Where-Object { $_ -match ': error ' }", workflow, StringComparison.Ordinal);
        Assert.Contains("::error title=сборка::", workflow, StringComparison.Ordinal);
    }

    [Fact]
    public void Живая_проверка_считает_интервал_по_тому_же_правилу_что_и_программа()
    {
        string script = Read("checked-c7-live-checks.ps1");
        string verdict = Read("checked-GainVerdict.cs");

        // Один и тот же замер обязан давать один и тот же интервал — иначе доказательство
        // и программа расходятся, а сверять опубликованное число не с чем. Раньше в проверке
        // стояли зерно 20260101, 400 пересборок и границы по индексу.
        Assert.Contains("private const int BootstrapSeed = 20261116;", verdict, StringComparison.Ordinal);
        Assert.Contains("private const int BootstrapResamples = 1000;", verdict, StringComparison.Ordinal);

        Assert.Contains("[int]$resamples = 1000", script, StringComparison.Ordinal);
        Assert.Contains("[System.Random]::new(20261116)", script, StringComparison.Ordinal);
        Assert.Contains("Get-PercentileValue $sorted 0.025", script, StringComparison.Ordinal);
        Assert.Contains("Get-PercentileValue $sorted 0.975", script, StringComparison.Ordinal);
        Assert.DoesNotContain("[Math]::Floor($resamples * 0.025)", script, StringComparison.Ordinal);

        // И порог сравнивается в ту же сторону: нижняя граница строго выше половины миллисекунды.
        Assert.Contains("if ($ci[0] -gt $thresholdMs)", script, StringComparison.Ordinal);
    }

    [Fact]
    public void Окно_называет_размеры_вёрстки_а_не_только_картинку()
    {
        string workflow = Read("checked-build.yml");

        // Картинку из песочницы не открыть: сервер файлов GitHub отвечает EOF. Значит, о вёрстке
        // должно говорить само окно — размерами, которые читает UI Automation. Самая полезная
        // величина — высота самого высокого текстового блока на экране «Твики»: именно из-за неё
        // одна карточка была вдвое выше соседних.
        Assert.Contains("Вёрстка «Твиков»", workflow, StringComparison.Ordinal);
        Assert.Contains("$t.Current.BoundingRectangle", workflow, StringComparison.Ordinal);
        Assert.Contains("самый высокий", workflow, StringComparison.Ordinal);
        Assert.Contains("::notice title=вёрстка::", workflow, StringComparison.Ordinal);

        // Аннотаций у прогона ограниченное число, и в прошлом прогоне эта строка в них не попала.
        // Значит, нужен канал, который не вытесняется: файл, который шаг заметок кладёт на страницу
        // выпуска, — там числа вёрстки остаются и после того, как журналы прогона истекут.
        Assert.Contains("layout-proof.md", workflow, StringComparison.Ordinal);

        // И строка пишется при любом исходе: если текстовых блоков не нашлось, об этом надо сказать
        // числом слов, а не молчанием — иначе нельзя отличить «вёрстка в порядке» от «замер не дошёл».
        Assert.Contains("числа собрать не из чего", workflow, StringComparison.Ordinal);
        Assert.Contains("элементы с подписью", workflow, StringComparison.Ordinal);

        // Невидимые элементы UI Automation отдают прямоугольник с высотой −∞, и приведение к целому
        // падает: в прогоне 49216599438 ровно это и погасило весь замер. Такие прямоугольники
        // должны пропускаться — по обоим признакам, пустому прямоугольнику и бесконечности.
        // Вывод о вёрстке называет своё условие, как и любой другой вывод в программе: «выше двух
        // строк» без порога — это оценка без основания, а медиана всех блоков искажена подписями
        // в одну строку, которых на экране большинство.
        Assert.Contains("выше двух строк (выше $twoLines px)", workflow, StringComparison.Ordinal);
        Assert.Contains("$twoLines = 2 * $median", workflow, StringComparison.Ordinal);

        Assert.Contains("$rect.IsEmpty", workflow, StringComparison.Ordinal);
        Assert.Contains("[double]::IsInfinity($h)", workflow, StringComparison.Ordinal);
        Assert.Contains("Числа вёрстки, которые назвало само окно", workflow, StringComparison.Ordinal);

        // Неудача замера — предупреждение, а не красный прогон: числа это доказательство,
        // а не условие выпуска.
        Assert.Contains("[пропуск] вёрстка «Твиков»", workflow, StringComparison.Ordinal);
    }

    [Fact]
    public void Заметки_релиза_берут_свежий_край_журнала_а_не_его_начало()
    {
        string workflow = Read("checked-build.yml");

        // Раньше в страницу выпуска попадало начало раздела, то есть самые старые записи.
        Assert.Contains("$out.GetRange($start, $out.Count - $start)", workflow, StringComparison.Ordinal);
        Assert.Contains("Ниже — последние пункты раздела", workflow, StringComparison.Ordinal);

        // И число автотестов страница выпуска называет всегда: по мере роста раздела эта строка уехала
        // за 60-строчный край, и выпуск перестал говорить, насколько он проверен.
        Assert.Contains("$section = @($out)", workflow, StringComparison.Ordinal);
        Assert.Contains("$sectionTests[$sectionTests.Count - 1]", workflow, StringComparison.Ordinal);
        Assert.Contains(@"Автотестов стало\s+\d", workflow, StringComparison.Ordinal);   // строка с числом, а не упоминание

        // И режем по границе пункта, отступая к его началу: поиск «вперёд» выбрасывал всё до
        // следующего пункта, и от последних строк оставались два — страница выпуска выглядела
        // как мелкая правка, даже когда в разделе было пять крупных пунктов.
        Assert.Contains("while ($start -gt 0 -and -not ($out[$start].StartsWith('- ')", workflow, StringComparison.Ordinal);
        Assert.DoesNotContain("for ($i = $start; $i -lt $out.Count; $i++)", workflow, StringComparison.Ordinal);
        Assert.Contains("$limit = 60", workflow, StringComparison.Ordinal);

        // Страница выпуска: содержание со ссылками, таблица «что скачать» и стенограмма под спойлером.
        // Спойлер — не способ спрятать доказательства, а способ не топить в них читателя: строки
        // доказательств в теле остаются, их видно одним щелчком.
        Assert.Contains("**Содержание:** [что нового](#что-нового-в-этом-обновлении)", workflow, StringComparison.Ordinal);
        Assert.Contains("| Файл | Что это | Когда брать |", workflow, StringComparison.Ordinal);
        Assert.Contains("<summary><b>Стенограмма целиком</b></summary>", workflow, StringComparison.Ordinal);
        Assert.Contains("${{ steps.notes.outputs.proof }}", workflow, StringComparison.Ordinal);
        Assert.Contains("Три шага, чтобы проверить самому", workflow, StringComparison.Ordinal);
        Assert.Contains("Три разных числа — и что из них ваше", workflow, StringComparison.Ordinal);

        // Сравнение «до/после» в самом окне: числа берутся из живого замера, состояние настроек —
        // из реестра на момент замера, а вывод выносит то же правило интервала, что и на раннере.
        string wiring = Read("checked-NetworkCheckWiring.cs");
        Assert.Contains("ReadNagleState", wiring, StringComparison.Ordinal);
        Assert.Contains("TcpAckFrequency=", wiring, StringComparison.Ordinal);
        Assert.Contains("GainVerdict.Evaluate(earlier.SamplesMs, samples)", wiring, StringComparison.Ordinal);
        Assert.Contains("прошлый замер", wiring, StringComparison.Ordinal);
        Assert.Contains("сейчас — с ними", wiring, StringComparison.Ordinal);
        // У каждого сетевого замера в окне есть срок: без него молчащий адрес вешает всю проверку,
        // и человек не видит ни итога, ни причины. Живая проверка поймала именно это.
        Assert.Contains("не открылось за 3 секунды", wiring, StringComparison.Ordinal);
        Assert.Contains("не уложился в 2 секунды", wiring, StringComparison.Ordinal);
        Assert.Contains("CancelAfter(TimeSpan.FromSeconds(20))", wiring, StringComparison.Ordinal);

        // Пинг до сервера игры: тот замер, о котором человек спрашивает, с названным способом.
        Assert.Contains("CheckGamePingAsync", wiring, StringComparison.Ordinal);
        Assert.Contains("MeasureIcmpEchoAsync", wiring, StringComparison.Ordinal);
        Assert.Contains("SessionBaselineStore.GamePingPath", wiring, StringComparison.Ordinal);
        Assert.Contains("EvaluateGamePing", wiring, StringComparison.Ordinal);

        // Проверка только читает: ни записи значений, ни создания ключей.
        Assert.DoesNotContain("SetValue(", wiring, StringComparison.Ordinal);
        Assert.DoesNotContain("CreateSubKey(", wiring, StringComparison.Ordinal);
    }

    private static string Read(string fileName)
    {
        string path = Path.Combine(AppContext.BaseDirectory, fileName);
        Assert.True(File.Exists(path), $"нет файла {fileName} рядом с тестами (см. PingForge.Tests.csproj)");
        return File.ReadAllText(path);
    }
}
