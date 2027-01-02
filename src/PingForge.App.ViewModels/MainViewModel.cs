using System.Windows.Input;
using PingForge.Analysis.Charting;
using PingForge.Core.Models;
using PingForge.Core.Statistics;
using PingForge.Orchestration;
using PingForge.Service.Protocol;

namespace PingForge.App.ViewModels;

/// <summary>Тон ответа программы: отказ, предупреждение или просто сообщение.</summary>
public enum NoticeTone
{
    /// <summary>Что-то не получилось — красный заголовок.</summary>
    Problem,

    /// <summary>Сработало, но не так, как ждали (например, версии окна и службы разошлись).</summary>
    Warning,

    /// <summary>Обычное сообщение: сделано, вот что именно.</summary>
    Info,
}

/// <summary>
/// Главный экран: большая кнопка, состояние и честный итог.
///
/// Два правила, зашитых в код и проверяемых тестами:
///   • при запуске программа ничего не делает — ни одного запроса к службе, пока пользователь не нажал;
///   • всё, что меняет систему, идёт через подтверждение и сообщается результатом, а не «кнопка мигнула».
/// </summary>
public sealed class MainViewModel : ObservableObject
{
    private readonly EngineClient _engine;
    private readonly IUserDialogs _dialogs;

    /// <summary>Перезапуск с правами — только если окно его умеет: у тестов его нет.</summary>
    private readonly IElevationRelauncher? _relauncher;
    private readonly bool _pollStatusWhileOptimizing;
    private int _pollGeneration;
    private string _statusRu = "Готово. «Оптимизировать соединение» — до этого программа ничего не меняет.";
    private string _qualityRu = "Замеров пока не было";
    private string? _gameTitleRu;
    private string? _endpoint;
    private double? _baselineRttMs;
    private double? _currentRttMs;
    private string? _liveMethodRu;
    private string? _liveBaselineMethodRu;
    private string? _liveMethodTag;
    private string? _liveBaselineMethodTag;
    private double? _improvementMs;
    private bool _gainConfirmed;
    private string? _gainVerdictRu;
    private double? _floorRttMs;
    private double? _currentJitterMs;
    private double? _currentLossPercent;
    private bool _isOptimizing;
    private bool _hasRights;
    private string? _noticeTitleRu;
    private string? _noticeRu;
    private bool _versionWarningShown;
    private bool _legacyServiceNoticeShown;

    /// <remarks>
    /// runsAsAdministrator — запущено ли окно с правами администратора. Раньше это поле начиналось с «нет»
    /// и ждало ответа службы: на снимке живой Windows выходило «Прав администратора нет» — при том, что
    /// журнал той же программы писал «есть». Права окна знает сама Windows; ответ службы их уточняет.
    /// </remarks>
    public MainViewModel(
        EngineClient engine,
        IUserDialogs dialogs,
        bool runsAsAdministrator = false,
        bool pollStatusWhileOptimizing = false,
        NetworkCheckViewModel? networkCheck = null,
        ServerPathViewModel? serverPath = null,
        AccessCheckViewModel? access = null,
        IElevationRelauncher? relauncher = null)
    {
        _engine = engine ?? throw new ArgumentNullException(nameof(engine));
        _relauncher = relauncher;
        _dialogs = dialogs ?? throw new ArgumentNullException(nameof(dialogs));
        _hasRights = runsAsAdministrator;
        _pollStatusWhileOptimizing = pollStatusWhileOptimizing;
        NetworkCheck = networkCheck ?? NetworkCheckViewModel.Unavailable();
        ServerPath = serverPath ?? ServerPathViewModel.Unavailable();
        Access = access ?? AccessCheckViewModel.Unavailable();

        OptimizeCommand = new AsyncRelayCommand(ToggleOptimizationAsync, () => true);
        ChooseFlowCommand = new AsyncRelayCommand<string>(ChooseFlowAsync);
        RefreshStatusCommand = new AsyncRelayCommand(RefreshStatusAsync, () => true);
        RepairNetworkCommand = new AsyncRelayCommand(RepairNetworkAsync, () => true);
        DismissNoticeCommand = new RelayCommand(() => ShowNotice(null, null));

        // Кнопка «Перезапустить с правами администратора»: плашка режима просмотра раньше только
        // рассказывала, что делать руками. Теперь рядом с рассказом есть чем это сделать.
        RestartElevatedCommand = new RelayCommand(RestartElevated, () => CanRestartElevated);
    }

    /// <summary>
    /// График сети (задача F): строится ТОЛЬКО из замеров живой оптимизации, которые отдаёт
    /// команда status. График не запускает собственных зондов и не отправляет пакетов —
    /// все точки приходят из уже идущих замеров оптимизации.
    /// </summary>
    public NetworkChartViewModel Chart { get; } = new();

    /// <summary>
    /// «Проверить сеть» (задача G): семь проверок чтения и замеров рядом с главной кнопкой.
    /// Собирается приложением с настоящими измерениями; по умолчанию — честное «не подключена».
    /// Ничего не меняет: рекомендации применяются обычным путём раздела «Твики».
    /// </summary>
    public NetworkCheckViewModel NetworkCheck { get; }

    /// <summary>
    /// «Блокировки и доступ»: один замер до сайта по кнопке — DNS, TCP, TLS, при отказе TLS обычный HTTP.
    /// Обхода блокировок в программе нет; здесь только диагностика и честный следующий шаг.
    /// Собирается приложением с живым замером; по умолчанию — честное «не подключена».
    /// </summary>
    public AccessCheckViewModel Access { get; }

    /// <summary>
    /// «Путь до сервера» (задача H): трасса до адреса найденного игрового сервера, только при живой
    /// сессии. Собирается приложением с настоящим ICMP-транспортом; по умолчанию — честный отказ
    /// без единого пакета. Ничего не меняет: это эхо-запросы с TTL.
    /// </summary>
    public ServerPathViewModel ServerPath { get; }

    /// <summary>
    /// Проверка обновлений (задача I) для раздела «О программе» — той же страницы, что показывает
    /// эту модель. Живёт здесь, а не собственной моделью окна: «О программе» привязана к главному
    /// экрану. Сама по себе никуда не ходит: запрос уходит только по кнопке.
    /// </summary>
    public UpdateCheckViewModel Updates { get; } = new();

    /// <summary>
    /// «Пакет для поддержки» (задача Q) для раздела «О программе». Живёт рядом с проверкой обновлений
    /// по той же причине: страница одна. Сам по себе ничего не читает и не пишет — только по нажатию,
    /// и сначала показывает список того, что попадёт в архив.
    /// </summary>
    public SupportPackageViewModel Support { get; } = new();

    public GameSelectionViewModel GameSelection { get; } = new();

    public NetworkStateMonitor? NetworkMonitor { get; private set; }

    /// <summary>Закрыть ответ программы, когда он прочитан.</summary>
    public RelayCommand DismissNoticeCommand { get; }

    /// <summary>
    /// Заголовок ответа программы. Ответ показывается прямо на экране, а не модальным окном.
    ///
    /// Почему так, а не MessageBox: на живой Windows окно сообщения с флагом
    /// MessageBoxOptions.DefaultDesktopOnly не вставало в модальный цикл окна — главное окно
    /// на всё это время становилось «(Not Responding)», и ни меню, ни кнопки не работали.
    /// Это увидел прогон «как человек»: семь одинаковых снимков и ни одного переключённого раздела.
    /// Встроенный ответ нельзя не заметить, он не блокирует окно и остаётся на экране, пока его не прочтут.
    /// </summary>
    public string? NoticeTitleRu
    {
        get => _noticeTitleRu;
        private set => Set(ref _noticeTitleRu, value);
    }

    /// <summary>Текст ответа. Пусто — ответа нет.</summary>
    public string? NoticeRu
    {
        get => _noticeRu;
        private set => Set(ref _noticeRu, value);
    }

    /// <summary>Показывать ли карточку с ответом.</summary>
    public bool IsNoticeVisible => !string.IsNullOrWhiteSpace(NoticeRu);

    /// <summary>
    /// Чем закончилось: отказ, предупреждение или просто сообщение. От этого зависит цвет заголовка
    /// в карточке ответа: раньше «Оптимизация не запустилась» рисовалась тем же циановым, что и
    /// «Починка сети прошла», и отказ читался как успех.
    /// </summary>
    public NoticeTone NoticeKind
    {
        get => _noticeTone;
        private set
        {
            if (Set(ref _noticeTone, value))
            {
                OnPropertyChanged(nameof(NoticeIsProblem), nameof(NoticeIsWarning));
            }
        }
    }

    private NoticeTone _noticeTone = NoticeTone.Problem;

    public bool NoticeIsProblem => _noticeTone == NoticeTone.Problem;

    public bool NoticeIsWarning => _noticeTone == NoticeTone.Warning;

    /// <summary>
    /// Показать ответ программы на экране. null — убрать.
    /// Публичный не для красоты: так ответ проверяет самопроверка на живой Windows — она показывает
    /// карточку и убеждается, что текст дошёл до разметки, а окно осталось живым.
    /// </summary>
    public void ShowNotice(string? titleRu, string? messageRu, NoticeTone tone = NoticeTone.Problem)
    {
        NoticeTitleRu = titleRu;
        NoticeRu = messageRu;
        NoticeKind = messageRu is null ? NoticeTone.Problem : tone;
        OnPropertyChanged(nameof(IsNoticeVisible));
    }

    /// <summary>
    /// Окно подключено каналом только для чтения: программа запущена без прав администратора.
    /// Плашка говорит это до нажатия, а не после десятого отказа службы.
    /// </summary>
    public bool IsReadOnlyMode => _engine.IsReadOnlyChannel;

    /// <summary>Что именно недоступно в режиме просмотра — одной строкой.</summary>
    public string ReadOnlyNoteRu =>
        "Замеры, проверки и просмотр работают. Изменения — только от имени администратора: " +
        "перезапустите программу кнопкой ниже.";

    /// <summary>Есть ли чем перезапустить: только в режиме просмотра и только если окно это умеет.</summary>
    public bool CanRestartElevated => IsReadOnlyMode && _relauncher is not null;

    /// <summary>Перезапуск с правами администратора по кнопке.</summary>
    public RelayCommand RestartElevatedCommand { get; }

    private void RestartElevated()
    {
        if (_relauncher is null)
        {
            StatusRu = "Перезапустить отсюда нельзя: запустите программу через «Запуск от имени администратора».";
            return;
        }

        if (_relauncher.Relaunch())
        {
            // Окно закроет сам перезапуск: вторая копия уже стартовала с правами.
            StatusRu = "Перезапускаю с правами администратора…";
            return;
        }

        StatusRu = "Перезапуск с правами администратора не удался: " +
            (_relauncher.ProblemRu ?? "запрос прав отклонён.") +
            " Можно закрыть программу и запустить её через «Запуск от имени администратора».";
    }

    public AsyncRelayCommand OptimizeCommand { get; }

    /// <summary>
    /// «Взять этот поток»: человек указывает игру, которая уже открыта, и оптимизация начинается
    /// для неё. Задача одна — назвать цель и нажать за него, а не заставлять искать кнопку заново.
    /// </summary>
    public AsyncRelayCommand<string> ChooseFlowCommand { get; }

    public AsyncRelayCommand RefreshStatusCommand { get; }

    /// <summary>Каким именем окно и служба нашли друг друга — в разделе «О программе».</summary>
    public string ChannelNoteRu => _engine.ChannelNoteRu;

    /// <summary>Имя канала как оно есть: по нему отчёт «Проверить установку» называет правду.</summary>
    public string? ChannelName => _engine.ChannelName;

    /// <summary>Говорит ли окно со службой прежней версии.</summary>
    public bool UsesLegacyChannel => _engine.UsesLegacyPipe;

    /// <summary>
    /// Отчёт «Проверить установку»: канал, след прежней службы, папки и база. Пусто, пока человек
    /// не нажал кнопку: до этого собирать нечего, а показывать выдуманное нельзя.
    /// </summary>
    public string? InstallationReportRu { get; private set; }

    /// <summary>Есть ли что показать после проверки установки.</summary>
    public bool HasInstallationReport => !string.IsNullOrWhiteSpace(InstallationReportRu);

    /// <summary>Положить готовый отчёт на экран. Текст собирает вызывающий: он один знает факты.</summary>
    public void ShowInstallationReport(string reportRu)
    {
        InstallationReportRu = reportRu;
        OnPropertyChanged(nameof(InstallationReportRu));
        OnPropertyChanged(nameof(HasInstallationReport));
    }

    public AsyncRelayCommand RepairNetworkCommand { get; }

    /// <summary>Идёт ли оптимизация прямо сейчас.</summary>
    public bool IsOptimizing
    {
        get => _isOptimizing;
        private set
        {
            if (Set(ref _isOptimizing, value))
            {
                OnPropertyChanged(nameof(ButtonTextRu), nameof(IsIdle));
                if (value)
                {
                    StartStatusPolling();
                }
            }
        }
    }

    public bool IsIdle => !IsOptimizing;

    /// <summary>
    /// Надпись на большой кнопке. Одна кнопка делает и то, и другое — так просил пользователь.
    ///
    /// В режиме просмотра кнопка называется тем, что она на самом деле делает: перезапускает окно
    /// с правами. Раньше она называлась «Оптимизировать соединение» и на нажатие отвечала отказом —
    /// человек нажимал её шестнадцать раз, а программа оставалась в режиме просмотра.
    /// </summary>
    public string ButtonTextRu => IsOptimizing
        ? "Остановить и вернуть как было"
        : IsReadOnlyMode
            ? "Запустить от имени администратора"
            : "Оптимизировать соединение";

    public string StatusRu
    {
        get => _statusRu;
        private set => Set(ref _statusRu, value);
    }

    public string QualityRu
    {
        get => _qualityRu;
        private set => Set(ref _qualityRu, value);
    }

    public string? GameTitleRu
    {
        get => _gameTitleRu;
        private set => Set(ref _gameTitleRu, value);
    }

    public string? Endpoint
    {
        get => _endpoint;
        private set => Set(ref _endpoint, value);
    }

    public double? BaselineRttMs
    {
        get => _baselineRttMs;
        private set => Set(ref _baselineRttMs, value);
    }

    public double? CurrentRttMs
    {
        get => _currentRttMs;
        private set => Set(ref _currentRttMs, value);
    }

    public double? ImprovementMs
    {
        get => _improvementMs;
        private set
        {
            if (Set(ref _improvementMs, value))
            {
                OnPropertyChanged(nameof(HeroRttIsWin));
            }
        }
    }

    /// <summary>
    /// Выигрыш подтверждён по шуму замера (нижняя граница 95% ДИ разницы медиан выше порога 0,5 мс).
    /// Пока флага нет, окно не имеет права писать «стало лучше»: цифра может быть шумом.
    /// </summary>
    public bool GainConfirmed
    {
        get => _gainConfirmed;
        private set
        {
            if (Set(ref _gainConfirmed, value))
            {
                OnPropertyChanged(nameof(HeroRttIsWin));
            }
        }
    }

    /// <summary>
    /// Красить ли главное число акцентом. Зелёная цифра — это обещание «стало лучше»; поэтому она
    /// зелёная только тогда, когда выигрыш подтверждён и он больше шума. В пределах шума число
    /// остаётся обычным текстом: человек видел зелёное и решал, что пинг упал, хотя строка рядом
    /// честно писала «разница в пределах шума». Раньше цвет был прибит к числу и не зависел от вердикта.
    /// </summary>
    public bool HeroRttIsWin => GainConfirmed && ImprovementMs is > GainVerdict.MeaningfulMs;

    /// <summary>Подробный вывод службы: сколько окон, какой интервал, что со стабильностью.</summary>
    public string? GainVerdictRu
    {
        get => _gainVerdictRu;
        private set
        {
            if (Set(ref _gainVerdictRu, value))
            {
                OnPropertyChanged(nameof(GainConditionRu));
            }
        }
    }

    /// <summary>
    /// Условие, при котором вынесен вердикт: тот же адрес, та же машина и — главное — тот же способ
    /// замера. Без названного условия число «стало лучше на N мс» проверить нечем: разница может
    /// быть сменой способа замера, а не сокращением задержки. Поэтому условие стоит рядом с выводом,
    /// а не подразумевается.
    /// </summary>
    public string? GainConditionRu
    {
        get
        {
            if (string.IsNullOrWhiteSpace(GainVerdictRu))
            {
                return null;
            }

            string server = string.IsNullOrWhiteSpace(Endpoint) ? "сервер не определён" : $"тот же сервер {Endpoint}";
            string methods = ProbeMethodTags.DescribePairRu(LiveBaselineMethodTag, LiveMethodTag);
            return $"Условие вывода: {server}, та же машина, {methods}.";
        }
    }

    /// <summary>Лучший замер сессии — «физический предел пути». null — ещё не измерено, а не ноль.</summary>
    public double? FloorRttMs
    {
        get => _floorRttMs;
        private set => Set(ref _floorRttMs, value);
    }

    public double? CurrentJitterMs
    {
        get => _currentJitterMs;
        private set => Set(ref _currentJitterMs, value);
    }

    public double? CurrentLossPercent
    {
        get => _currentLossPercent;
        private set => Set(ref _currentLossPercent, value);
    }

    /// <summary>
    /// Адрес игрового сервера для трассы «Путь до сервера»: отдаётся только при живой сессии.
    /// Оптимизация остановлена — адрес неизвестен, и трасса честно скажет «сначала запустите игру».
    /// </summary>
    public string? LiveGameEndpoint => IsOptimizing ? Endpoint : null;

    /// <summary>Есть ли права: без них кнопка оптимизации честно говорит, что будут только замеры.</summary>
    public bool HasRights
    {
        get => _hasRights;
        private set
        {
            if (Set(ref _hasRights, value))
            {
                OnPropertyChanged(nameof(RightsNoteRu));
            }
        }
    }

    public string RightsNoteRu => HasRights
        ? "Права администратора есть: можно менять настройки."
        : "Прав администратора нет: будут только замеры, менять настройки Windows программа не станет.";

    /// <summary>
    /// Правда о подписи собственного файла: читается один раз при создании модели, а не переписывается
    /// словами «мы не подписаны EV». Текст называет только то, что подтверждено документацией Microsoft
    /// (см. <see cref="AppSignature"/>). Файл читается локально, наружу ничего не уходит.
    /// </summary>
    public string SignatureNoteRu { get; } = AppSignature.DescribeRu(AppSignature.Read(Environment.ProcessPath ?? string.Empty));

    /// <summary>
    /// Строка о версиях окна и службы для раздела «О программе» (C5). Обновляется, когда служба
    /// отвечает: человек должен видеть версии ДО того, как что-то пойдёт не так.
    /// </summary>
    public string VersionsNoteRu => _engine.VersionsNoteRu;

    /// <summary>Способ, которым получено текущее число: служба называет его сама, окно не угадывает.</summary>
    public string? LiveMethodRu
    {
        get => _liveMethodRu;
        private set
        {
            if (Set(ref _liveMethodRu, value))
            {
                OnPropertyChanged(nameof(MethodLineRu));
            }
        }
    }

    /// <summary>
    /// Метка способа для машины (`live-tcp`, `live-udp`, `icmp`, `tcp-handshake`). По ней значок в трее
    /// называет тот же способ, что и окно: подпись — для человека, метка — для сверки.
    /// </summary>
    public string? LiveMethodTag
    {
        get => _liveMethodTag;
        private set
        {
            if (Set(ref _liveMethodTag, value))
            {
                OnPropertyChanged(nameof(MethodLineRu));
            }
        }
    }

    /// <summary>Метка способа, которым снято «до».</summary>
    public string? LiveBaselineMethodTag
    {
        get => _liveBaselineMethodTag;
        private set
        {
            if (Set(ref _liveBaselineMethodTag, value))
            {
                OnPropertyChanged(nameof(MethodLineRu));
            }
        }
    }

    /// <summary>Способ, которым получено число «до». Может отличаться от текущего — тогда так и сказано.</summary>
    public string? LiveBaselineMethodRu
    {
        get => _liveBaselineMethodRu;
        private set
        {
            if (Set(ref _liveBaselineMethodRu, value))
            {
                OnPropertyChanged(nameof(MethodLineRu));
            }
        }
    }

    /// <summary>
    /// Строка о способе замера. Пустая строка — когда служба способа не назвала: «способ: неизвестно»
    /// было бы выдумкой. Разные способы «до» и «после» называются оба: сравнивать числа, снятые
    /// по-разному, и молчать об этом нельзя.
    /// </summary>
    public string MethodLineRu
    {
        get
        {
            if (string.IsNullOrWhiteSpace(LiveMethodRu) && string.IsNullOrWhiteSpace(LiveBaselineMethodRu))
            {
                return string.Empty;
            }

            if (string.IsNullOrWhiteSpace(LiveBaselineMethodRu)
                || string.Equals(LiveMethodRu, LiveBaselineMethodRu, StringComparison.Ordinal))
            {
                return $"Способ замера: {LiveMethodRu ?? LiveBaselineMethodRu}.";
            }

            string now = string.IsNullOrWhiteSpace(LiveMethodRu) ? "не назван" : LiveMethodRu;
            return $"Способ замера: сейчас — {now}, до — {LiveBaselineMethodRu}.";
        }
    }

    /// <summary>
    /// «Задержка: было 120 мс, сейчас 78 мс» — или, пока замера нет, что произойдёт дальше.
    /// Раньше здесь стояло «Задержка: не измерена»: рядом с прочерком это читалось как ошибка
    /// программы, а не как «замера ещё не было». Прочерк в крупной цифре остаётся, строка говорит,
    /// что его снимет первый замер.
    /// </summary>
    public string RttLineRu => BaselineRttMs is null || CurrentRttMs is null
        ? "Задержка появится после первого замера."
        : $"Задержка: было {BaselineRttMs:0.#} мс, сейчас {CurrentRttMs:0.#} мс" +
          ImprovementPhraseRu +
          NumbersTailRu;

    /// <summary>
    /// Фраза о выигрыше. «Стало лучше» произносится только тогда, когда служба подтвердила, что
    /// разница медиан выше шума замера. Разница в 1 мс при разбросе 5 мс — это шум, и так и написано.
    /// </summary>
    private string ImprovementPhraseRu => ImprovementMs switch
    {
        null => ", заметного выигрыша нет",
        var gain when GainConfirmed && gain > GainVerdict.MeaningfulMs => $", стало лучше на {gain:0.#} мс (разница выше шума)",
        _ => ", заметного выигрыша нет: разница в пределах шума"
    };

    /// <summary>
    /// Разброс, потери и предел пути словами. Неизмеренное называется «не измерено»: подставлять
    /// ноль значило бы выдать отсутствие замера за идеальную сеть.
    /// </summary>
    private string NumbersTailRu
    {
        get
        {
            var parts = new List<string>
            {
                CurrentJitterMs is { } jitter ? $"разброс {jitter:0.#} мс" : "разброс не измерен",
                CurrentLossPercent is { } loss ? $"потери {loss:0.#} %" : "потери не измерены"
            };

            if (FloorRttMs is { } floor)
            {
                parts.Add($"лучший замер {floor:0} мс");
            }

            return " · " + string.Join(", ", parts);
        }
    }

    /// <summary>
    /// Нажатие большой кнопки. Запуск или остановка — решается по текущему состоянию,
    /// а не по тому, что «кнопка должна делать по замыслу».
    /// </summary>
    private async Task ChooseFlowAsync(string? processName)
    {
        if (string.IsNullOrWhiteSpace(processName))
        {
            return;
        }

        if (IsOptimizing)
        {
            await StopAsync().ConfigureAwait(true);
        }

        GameSelection.SelectedProcess = processName;
        StatusRu = $"Беру поток «{processName}»: это уже открытая игра, её и оптимизирую.";
        await StartAsync().ConfigureAwait(true);
    }

    public async Task ToggleOptimizationAsync()
    {
        if (IsOptimizing)
        {
            await StopAsync().ConfigureAwait(true);
            return;
        }

        await StartAsync().ConfigureAwait(true);
    }

    public async Task StartAsync()
    {
        if (IsOptimizing)
        {
            return;
        }

        // Канал только для чтения: команда всё равно вернётся отказом по правам, и человек
        // нажимал кнопку по шестнадцать раз подряд. Говорим сразу и не отправляем.
        if (IsReadOnlyMode)
        {
            // Кнопка в режиме просмотра не отказывает, а делает то, чего человек и хотел: просит
            // права. Отказ оставлен только на случай, когда перезапустить отсюда нечем.
            if (CanRestartElevated)
            {
                // Строку состояния пишет сам перезапуск: у него для этого есть и повод, и причина.
                RestartElevated();
                return;
            }

            StatusRu = "Нужны права администратора: в режиме просмотра изменения недоступны.";
            ShowNotice("Нужны права администратора", ReadOnlyNoteRu);
            return;
        }

        StatusRu = "Ищу запущенную игру и меряю задержку «до»…";
        ShowNotice(null, null);

        try
        {
            // Поток, который человек выбрал в «Найденных играх», уезжает в службу вместе с командой.
            // Без этого выбор в окне ни на что не влиял: служба брала первый по счёту поток, и
            // «взять эту уже открытую игру» было обещанием без исполнения.
            string? chosen = GameSelection.SelectedProcess;
            EngineResponse response = string.IsNullOrWhiteSpace(chosen)
                ? await _engine.SendAsync(EngineCommandKind.RealtimeStart).ConfigureAwait(true)
                : await _engine.SendAsync(EngineCommandKind.RealtimeStart, ("game", chosen)).ConfigureAwait(true);

            ApplyStateFromJson(response.DataJson);

            if (!response.Ok && !response.MessageRu.Contains("только замеры", StringComparison.Ordinal))
            {
                StatusRu = response.MessageRu;
                ShowNotice("Оптимизация не запустилась", response.MessageRu);
                return;
            }

            IsOptimizing = true;
            StatusRu = response.MessageRu;
            await RefreshStatusAsync().ConfigureAwait(true);
        }
        catch (EngineUnavailableException ex)
        {
            StatusRu = ex.Message;
            ShowNotice("Служба недоступна", ex.Message);
        }
    }

    public async Task StopAsync()
    {
        if (!IsOptimizing)
        {
            return;
        }

        StatusRu = "Останавливаюсь и снимаю свои изменения…";

        try
        {
            EngineResponse response = await _engine.SendAsync(EngineCommandKind.RealtimeStop).ConfigureAwait(true);
            ApplyStateFromJson(response.DataJson);
            IsOptimizing = false;
            StatusRu = response.MessageRu;
        }
        catch (EngineUnavailableException ex)
        {
            StatusRu = ex.Message;
            ShowNotice("Служба недоступна", ex.Message);
        }
    }

    /// <summary>Обновить состояние (то, что окно делает по таймеру раз в пару секунд — экономно).</summary>
    public async Task RefreshStatusAsync()
    {
        try
        {
            EngineResponse response = await _engine.SendAsync(EngineCommandKind.Status).ConfigureAwait(true);
            ApplyStateFromJson(response.DataJson);

            if (!response.Ok)
            {
                StatusRu = response.MessageRu;
            }
        }
        catch (EngineUnavailableException ex)
        {
            StatusRu = ex.Message;
        }
    }

    /// <summary>
    /// Редкий опрос состояния, пока оптимизация идёт (только в бою — тестам цикл не нужен).
    /// Команда status только читает: ни одного изменения системы за спиной пользователя.
    /// Останавливается сама, когда оптимизация закончилась (IsOptimizing → false).
    /// </summary>
    private void StartStatusPolling()
    {
        if (!_pollStatusWhileOptimizing)
        {
            return;
        }

        int generation = ++_pollGeneration;
        _ = PollStatusWhileOptimizingAsync(generation);
    }

    private async Task PollStatusWhileOptimizingAsync(int generation)
    {
        while (_pollGeneration == generation && IsOptimizing)
        {
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(3)).ConfigureAwait(true);
            }
            catch (OperationCanceledException)
            {
                return;
            }

            if (_pollGeneration != generation || !IsOptimizing)
            {
                return;
            }

            await RefreshStatusAsync().ConfigureAwait(true);
        }
    }

    /// <summary>«Починить сеть»: снять остатки после аварии. Всегда с подтверждением.</summary>
    public async Task RepairNetworkAsync()
    {
        bool confirmed = await _dialogs.ConfirmAsync(
            "Починить сеть",
            "Программа снимает только то, что добавляла сама: свои маршруты, свои политики QoS и незакрытые операции " +
            "из журнала. Чужие маршруты и настройки не трогает. Продолжить?",
            "Починить",
            "Отмена").ConfigureAwait(true);

        if (!confirmed)
        {
            StatusRu = "Починка отменена — ничего не менялось.";
            return;
        }

        try
        {
            EngineResponse response = await _engine.SendAsync(EngineCommandKind.RepairNetwork).ConfigureAwait(true);
            StatusRu = response.MessageRu;
            ShowNotice("Починка сети", response.MessageRu, NoticeTone.Info);
        }
        catch (EngineUnavailableException ex)
        {
            StatusRu = ex.Message;
            ShowNotice("Служба недоступна", ex.Message);
        }
    }

    /// <summary>Разобрать ответ службы. Отсутствующие поля — не ноль, а «неизвестно».</summary>
    private void ApplyStateFromJson(string? dataJson)
    {
        if (string.IsNullOrWhiteSpace(dataJson))
        {
            return;
        }

        try
        {
            using var document = System.Text.Json.JsonDocument.Parse(dataJson);
            System.Text.Json.JsonElement root = document.RootElement;

            if (root.TryGetProperty("gameTitleRu", out System.Text.Json.JsonElement game) && game.ValueKind == System.Text.Json.JsonValueKind.String)
            {
                GameTitleRu = game.GetString();
            }

            if (root.TryGetProperty("endpoint", out System.Text.Json.JsonElement endpoint) && endpoint.ValueKind == System.Text.Json.JsonValueKind.String)
            {
                Endpoint = endpoint.GetString();
            }

            BaselineRttMs = ReadNumber(root, "baselineRttMs");
            CurrentRttMs = ReadNumber(root, "currentRttMs");
            ImprovementMs = ReadNumber(root, "improvementMs");
            GainConfirmed = root.TryGetProperty("gainConfirmed", out System.Text.Json.JsonElement confirmedElement)
                && confirmedElement.ValueKind == System.Text.Json.JsonValueKind.True;
            GainVerdictRu = ReadText(root, "gainVerdictRu");
            FloorRttMs = ReadNumber(root, "floorRttMs");
            CurrentJitterMs = ReadNumber(root, "currentJitterMs");
            CurrentLossPercent = ReadNumber(root, "currentLossPercent");
            LiveMethodTag = ReadText(root, "methodTag");
            LiveBaselineMethodTag = ReadText(root, "baselineMethodTag");

            // Подпись берём у службы; если её нет, а метка есть — называем способ сами по метке.
            // Молчать, когда способ известен хотя бы меткой, значило бы скрыть от человека правду.
            LiveMethodRu = ReadText(root, "methodRu") ?? DescribeTagRu(LiveMethodTag);
            LiveBaselineMethodRu = ReadText(root, "baselineMethodRu") ?? DescribeTagRu(LiveBaselineMethodTag);
            OnPropertyChanged(nameof(GainConditionRu));

            if (root.TryGetProperty("qualityLabelRu", out System.Text.Json.JsonElement quality) && quality.ValueKind == System.Text.Json.JsonValueKind.String)
            {
                QualityRu = quality.GetString() ?? QualityRu;
            }

            if (root.TryGetProperty("isElevationAvailable", out System.Text.Json.JsonElement rights) &&
                rights.ValueKind is System.Text.Json.JsonValueKind.True or System.Text.Json.JsonValueKind.False)
            {
                HasRights = rights.GetBoolean();
            }

            if (root.TryGetProperty("realtimeState", out System.Text.Json.JsonElement state) && state.ValueKind == System.Text.Json.JsonValueKind.String)
            {
                string wire = state.GetString() ?? "idle";
                IsOptimizing = wire is "active-monitoring" or "degraded" or "applying-actions" or "choosing-route" or "measuring-baseline" or "general";
            }

            // График сети: точки приходят той же командой status — отдельного канала и зондов нет.
            if (root.TryGetProperty("chartSamples", out System.Text.Json.JsonElement samples) &&
                samples.ValueKind == System.Text.Json.JsonValueKind.Array)
            {
                Chart.ReceiveSamples(ParseChartSamples(samples));
            }

            OnPropertyChanged(nameof(RttLineRu));
            OnPropertyChanged(nameof(VersionsNoteRu));
            OnPropertyChanged(nameof(ChannelNoteRu));

            // C5: версии окна и службы разошлись — говорим один раз и не молчим. Это предупреждение,
            // а не отказ: команды работают (протокол один), но сборка неполная.
            if (_engine.VersionState == EngineVersionState.AppDiffers && !_versionWarningShown)
            {
                _versionWarningShown = true;
                ShowNotice("Версии различаются", _engine.VersionsNoteRu, NoticeTone.Warning);
            }

            // Переезд имён: служба ответила по прежнему имени канала — значит, установлена служба
            // прошлой версии. Человек обновил окно и уверен, что обновил всё; молчать здесь значит
            // оставить его с двумя версиями на одной машине и без объяснения.
            if (_engine.UsesLegacyPipe && !_legacyServiceNoticeShown && !IsNoticeVisible)
            {
                _legacyServiceNoticeShown = true;
                ShowNotice(
                    "Служба прежней версии",
                    "Окно говорит со службой по её прежнему имени: установленная служба осталась от прошлой "
                    + "версии программы. Запустите установщик заново — он снимет старую службу и перенесёт "
                    + "журнал и снапшоты сам, вручную удалять ничего не нужно.",
                    NoticeTone.Warning);
            }
        }
        catch (System.Text.Json.JsonException)
        {
            // Молча пропустить битый JSON нельзя: состояние остаётся прежним, а текст говорит правду.
            StatusRu = "Служба ответила неразборчиво: показываю прежнее состояние, а не выдуманные цифры.";
        }
    }

    /// <summary>Подпись способа из метки: одна и та же для окна и для значка в трее.</summary>
    private static string? DescribeTagRu(string? tag) =>
        string.IsNullOrWhiteSpace(tag) ? null : PingForge.Core.Models.ProbeMethodTags.Ru(tag);

    private static string? ReadText(System.Text.Json.JsonElement root, string name) =>
        root.TryGetProperty(name, out System.Text.Json.JsonElement value)
        && value.ValueKind == System.Text.Json.JsonValueKind.String
        && !string.IsNullOrWhiteSpace(value.GetString())
            ? value.GetString()
            : null;

    private static double? ReadNumber(System.Text.Json.JsonElement root, string name) =>
        root.TryGetProperty(name, out System.Text.Json.JsonElement value)
        && value.ValueKind == System.Text.Json.JsonValueKind.Number
        && value.TryGetDouble(out double number)
            ? number
            : null;

    /// <summary>
    /// Разбор точек графика из ответа status. Правило то же, что во всей программе: неизмеренное
    /// окно — точка без чисел (разрыв на графике), а не ноль. Медиана окна идёт в линию «средняя»,
    /// когда способ замера не дал среднего: это то же число, которое кнопка называет «пинг сейчас».
    /// </summary>
    private static IReadOnlyList<ChartSample> ParseChartSamples(System.Text.Json.JsonElement array)
    {
        var samples = new List<ChartSample>(array.GetArrayLength());

        foreach (System.Text.Json.JsonElement item in array.EnumerateArray())
        {
            if (item.ValueKind != System.Text.Json.JsonValueKind.Object ||
                !item.TryGetProperty("atUtc", out System.Text.Json.JsonElement atElement) ||
                atElement.ValueKind != System.Text.Json.JsonValueKind.String ||
                !DateTimeOffset.TryParse(atElement.GetString(), System.Globalization.CultureInfo.InvariantCulture,
                    System.Globalization.DateTimeStyles.AssumeUniversal | System.Globalization.DateTimeStyles.AdjustToUniversal, out DateTimeOffset at))
            {
                // Точка без времени — не точка: пропустить честнее, чем рисовать «в нуле».
                continue;
            }

            bool measured = item.TryGetProperty("measured", out System.Text.Json.JsonElement measuredElement)
                && measuredElement.ValueKind == System.Text.Json.JsonValueKind.True;

            if (!measured)
            {
                samples.Add(ChartSample.Empty(at));
                continue;
            }

            double? min = ReadNumber(item, "rttMinMs");
            double? median = ReadNumber(item, "rttMedianMs");
            double? avg = ReadNumber(item, "rttAvgMs") ?? median;
            double? p95 = ReadNumber(item, "rttP95Ms");
            double? jitter = ReadNumber(item, "jitterMadMs");
            double? loss = ReadNumber(item, "lossPercent");

            samples.Add(new ChartSample(
                at,
                RttMinMs: min,
                RttAvgMs: avg,
                RttP95Ms: p95,
                JitterMadMs: jitter,
                PacketLossPercent: loss));
        }

        return samples;
    }
}
