using PingForge.App.ViewModels;
using PingForge.Service.Protocol;

namespace PingForge.Tests;

/// <summary>
/// Двойник канала службы. Помнит состояние — как настоящая служба: после успешного запуска оптимизации
/// команда «статус» отвечает, что оптимизация идёт. Без этого тест проверял бы ошибку, которой нет.
/// Служит и «исправной службой», и «службой, которой нет» — второе важнее: интерфейс обязан
/// вести себя внятно, когда связи нет.
/// </summary>
public sealed class FakeEngineChannel : IEngineChannel
{
    private readonly Func<EngineRequest, EngineResponse>? _responder;

    public FakeEngineChannel(Func<EngineRequest, EngineResponse>? responder = null) => _responder = responder;

    public List<EngineRequest> Requests { get; } = [];

    /// <summary>Служба прежнего имени: двойник может притвориться, и окно обязано это заметить.</summary>
    public bool UsesLegacyPipe { get; set; }

    /// <summary>Идёт ли оптимизация прямо сейчас.</summary>
    public bool RealtimeRunning { get; set; }

    /// <summary>Есть ли права администратора.</summary>
    public bool IsElevationAvailable { get; set; } = true;

    /// <summary>Числа задержки, которые «служба» называет. null — «измерить не удалось», а не ноль.</summary>
    public double? BaselineRttMs { get; set; } = 120;

    public double? CurrentRttMs { get; set; } = 78;

    public double? ImprovementMs { get; set; } = 42;

    /// <summary>
    /// Подтверждён ли выигрыш по шуму. Двойник по умолчанию говорит «да»: сценарии про измеренный
    /// выигрыш должны получать ту же фразу, что и настоящая служба. Сценарий «разница в пределах шума»
    /// ставит false — и окно обязано перестать хвастаться.
    /// </summary>
    public bool GainConfirmed { get; set; } = true;

    /// <summary>Вывод службы о значимости: null — служба его не присылала.</summary>
    public string? GainVerdictRu { get; set; }

    /// <summary>Лучший замер сессии: null — «ещё не измерено», а не ноль.</summary>
    public double? FloorRttMs { get; set; }

    /// <summary>Разброс и потери: null — способ замера их не измеряет, а не «идеальная сеть».</summary>
    public double? CurrentJitterMs { get; set; }

    public double? CurrentLossPercent { get; set; }

    /// <summary>Способ замера: null — служба его не назвала, и окно не должно придумывать своё.</summary>
    public string? MethodRu { get; set; }

    /// <summary>Способ, которым снято «до».</summary>
    public string? BaselineMethodRu { get; set; }

    /// <summary>Метка способа для машины: по ней значок в трее называет тот же способ, что и окно.</summary>
    public string? MethodTag { get; set; }

    /// <summary>Метка способа, которым снято «до».</summary>
    public string? BaselineMethodTag { get; set; }

    /// <summary>Название игры: null — «игра не найдена».</summary>
    public string? GameTitleRu { get; set; } = "Fortnite";

    /// <summary>Если задано — канал «не отвечает» и бросает это исключение.</summary>
    public Exception? ThrowOnSend { get; set; }

    /// <summary>Подменить номер в ответе: так проверяется защита от чужого ответа.</summary>
    public bool AnswerWithWrongId { get; set; }

    /// <summary>Сколько ждал клиент в каждом запросе: так проверяется, что долгие команды не обрываются.</summary>
    public List<(EngineRequest Request, TimeSpan Timeout)> Calls { get; } = [];

    public Task<EngineResponse> SendAsync(EngineRequest request, TimeSpan timeout, CancellationToken ct = default)
    {
        Requests.Add(request);
        Calls.Add((request, timeout));

        if (ThrowOnSend is not null)
        {
            return Task.FromException<EngineResponse>(ThrowOnSend);
        }

        string id = AnswerWithWrongId ? "чужой-номер" : request.Id;

        EngineResponse response = _responder is not null
            ? _responder(request) with { Id = id }
            : DefaultAnswer(request);
        response = response with { Id = id };

        return Task.FromResult(response);
    }

    public void Dispose()
    {
    }

    /// <summary>Ответы исправной службы: состояние, запуск, откат, журнал.</summary>
    public EngineResponse DefaultAnswer(EngineRequest request) => request.Command switch
    {
        // Версия «здоровой» службы — та же, что у окна: двойник играет исправную установку,
        // а не старую службу. Для проверки расхождений есть отдельные двойники в VersionCheckTests.
        EngineCommandKind.Ping => EngineResponse.Success(
            request.Id,
            "Служба жива.",
            $$"""{"product":"Custom Tweak By Doxaiz","appVersion":"{{EngineClient.SelfAppVersion}}","protocolVersion":{{EngineClient.SelfProtocolVersion}},"tweakCount":47,"isElevationAvailable":true,"commandCount":11}"""),

        EngineCommandKind.Capabilities => EngineResponse.Success(request.Id, "Список команд.", """{"commands":[]}"""),

        EngineCommandKind.Status => StatusAnswer(request),

        EngineCommandKind.RealtimeStart => StartAnswer(request),

        EngineCommandKind.RealtimeStop => StopAnswer(request),

        EngineCommandKind.ApplyPreset => EngineResponse.Success(
            request.Id,
            "Низкий пинг: применено 19 из 19, без изменений 0, пропущено 0, ошибок 0.",
            """{"snapshotId":"snap-apply-preset-001","total":19,"applied":19,"noOp":0,"skipped":0,"failed":0,"rebootRequired":false,"restorePointStatus":"NotNeeded","failures":[],"rows":[{"code":"TCP_NO_DELAY","titleRu":"Отключение алгоритма Нейгла","previousText":"0","appliedText":"1","verifiedText":"1","outcome":"VerifiedEffective","statusRu":"применён","succeeded":true,"rebootNeeded":false}]}"""),

        EngineCommandKind.ApplyTweaks => EngineResponse.Success(
            request.Id,
            "свой набор: применено 3 из 3, без изменений 0, пропущено 0, ошибок 0.",
            """{"snapshotId":"snap-apply-tweaks-001","total":3,"applied":3,"noOp":0,"skipped":0,"failed":0,"rebootRequired":false,"restorePointStatus":"NotNeeded","failures":[],"rows":[{"code":"TCP_NO_DELAY","titleRu":"Отключение алгоритма Нейгла","previousText":"0","appliedText":"1","verifiedText":"1","outcome":"VerifiedEffective","statusRu":"применён","succeeded":true,"rebootNeeded":false}]}"""),

        EngineCommandKind.RollbackSingleTweak => EngineResponse.Success(
            request.Id,
            "Твик «TCP_NO_DELAY» возвращён: было «1» → стало «0».",
            """{"snapshotId":"snap-apply-preset-001","tweakCode":"TCP_NO_DELAY","succeeded":true,"outcome":"RolledBack","reasonRu":""}"""),

        EngineCommandKind.RollbackSnapshot => EngineResponse.Success(request.Id, "Прежние настройки возвращены."),

        EngineCommandKind.RepairNetwork => EngineResponse.Success(request.Id, "Остатков после аварии не найдено."),

        EngineCommandKind.PerfProfile => EngineResponse.Success(request.Id, "Профиль потребления: экономно."),

        EngineCommandKind.JournalTail => EngineResponse.Success(
            request.Id,
            "Последние 2 записей журнала (новые сверху). Не получилось: 1.",
            """
            {"count":2,"records":[
            {"loggedUtc":"2026-10-16T12:10:00Z","eventKind":"TWEAK_APPLY","tweakCode":"TCP_NO_DELAY","tweakTitleRu":"Отключение алгоритма Нейгла","previousValueText":"0","appliedValueText":"1","verifiedActualText":"1","succeeded":true,"rebootNeeded":false,"explanationRu":"VerifiedEffective"},
            {"loggedUtc":"2026-10-16T12:09:00Z","eventKind":"TWEAK_APPLY","tweakCode":"NIC_JUMBO_FRAMES_NOT_RECOMMENDED","tweakTitleRu":"Jumbo frames","previousValueText":"0","appliedValueText":"9014","verifiedActualText":"0","succeeded":false,"rebootNeeded":false,"explanationRu":"политика запретила запись"}
            ]}
            """),

        _ => EngineResponse.Failure(request.Id, $"Команда «{request.Command}» не поддержана двойником."),
    };

    private EngineResponse StatusAnswer(EngineRequest request)
    {
        if (!RealtimeRunning)
        {
            return EngineResponse.Success(
                request.Id,
                "Оптимизация не запущена.",
                $$"""{"realtimeState":"idle","realtimeStateRu":"не запущена","isElevationAvailable":{{Bool(IsElevationAvailable)}},"tweakCount":47,"pendingOperations":0,"chartSamples":[]}""");
        }

        return EngineResponse.Success(
            request.Id,
            "Идёт контроль качества.",
            $$"""
            {"realtimeState":"active-monitoring","realtimeStateRu":"идёт контроль качества","isElevationAvailable":{{Bool(IsElevationAvailable)}},"tweakCount":47,"pendingOperations":0,
             "gameTitleRu":{{Text(GameTitleRu)}},"endpoint":"3.4.5.6","baselineRttMs":{{Number(BaselineRttMs)}},"currentRttMs":{{Number(CurrentRttMs)}},"improvementMs":{{Number(ImprovementMs)}},"gainConfirmed":{{Bool(GainConfirmed)}},"gainVerdictRu":{{Text(GainVerdictRu)}},"qualityLabelRu":"хорошо",
             "floorRttMs":{{Number(FloorRttMs)}},"currentJitterMs":{{Number(CurrentJitterMs)}},"currentLossPercent":{{Number(CurrentLossPercent)}},
             "methodRu":{{Text(MethodRu)}},"baselineMethodRu":{{Text(BaselineMethodRu)}},
             "methodTag":{{Text(MethodTag)}},"baselineMethodTag":{{Text(BaselineMethodTag)}},
             "chartSamples":[
               {"atUtc":"2026-10-18T12:00:00.0000000Z","measured":true,"rttMinMs":38,"rttMedianMs":40,"rttP95Ms":44,"jitterMadMs":1.5,"lossPercent":0},
               {"atUtc":"2026-10-18T12:00:02.0000000Z","measured":false},
               {"atUtc":"2026-10-18T12:00:04.0000000Z","measured":true,"rttMedianMs":41,"jitterMadMs":2,"lossPercent":0}
             ]}
            """);
    }

    private static string Bool(bool value) => value ? "true" : "false";

    /// <summary>Отсутствующее число пишется как null: «не измерено» — это не ноль.</summary>
    private static string Number(double? value) =>
        value is null ? "null" : value.Value.ToString(System.Globalization.CultureInfo.InvariantCulture);

    private static string Text(string? value) =>
        value is null ? "null" : "\"" + value + "\"";

    private EngineResponse StartAnswer(EngineRequest request)
    {
        if (!IsElevationAvailable)
        {
            RealtimeRunning = true;
            return EngineResponse.Success(
                request.Id,
                "Оптимизация запущена без прав: идут только замеры, менять сеть служба не станет.",
                """{"state":"read-only-no-admin","realtimeState":"read-only-no-admin","isElevationAvailable":false}""");
        }

        RealtimeRunning = true;
        string what = GameTitleRu is null
            ? "Игра не найдена: живая оптимизация ничего не меняет."
            : $"Игра найдена: {GameTitleRu}, задержка {Number(CurrentRttMs)} мс.";

        return EngineResponse.Success(
            request.Id,
            what,
            $$"""
            {"state":"active-monitoring","realtimeState":"active-monitoring","gameTitleRu":{{Text(GameTitleRu)}},"endpoint":"3.4.5.6",
             "baselineRttMs":{{Number(BaselineRttMs)}},"currentRttMs":{{Number(CurrentRttMs)}},"improvementMs":{{Number(ImprovementMs)}},"gainConfirmed":{{Bool(GainConfirmed)}},"gainVerdictRu":{{Text(GainVerdictRu)}},
             "floorRttMs":{{Number(FloorRttMs)}},"currentJitterMs":{{Number(CurrentJitterMs)}},"currentLossPercent":{{Number(CurrentLossPercent)}},
             "methodRu":{{Text(MethodRu)}},"baselineMethodRu":{{Text(BaselineMethodRu)}},
             "methodTag":{{Text(MethodTag)}},"baselineMethodTag":{{Text(BaselineMethodTag)}},
             "everythingReverted":true,"appliedActionTitles":["Маршрут для игрового сервера"]}
            """);
    }

    private EngineResponse StopAnswer(EngineRequest request)
    {
        RealtimeRunning = false;
        return EngineResponse.Success(
            request.Id,
            "Оптимизация остановлена, свои изменения сняты.",
            $$"""
            {"state":"idle","realtimeState":"idle","baselineRttMs":{{Number(BaselineRttMs)}},"currentRttMs":{{Number(CurrentRttMs)}},
             "improvementMs":{{Number(ImprovementMs)}},"gainConfirmed":{{Bool(GainConfirmed)}},"everythingReverted":true,"appliedActionTitles":[]}
            """);
    }
}

/// <summary>
/// Двойник диалогов. По умолчанию пользователь соглашается и просит точку восстановления —
/// тогда тест проверяет основной путь. Отказ задаётся явно.
/// </summary>
public sealed class FakeDialogs : IUserDialogs
{
    public bool ConfirmAnswer { get; set; } = true;

    public bool RestorePointAnswer { get; set; } = true;

    public List<(string Title, string Message, string ConfirmLabel, string CancelLabel)> Confirmations { get; } = [];

    public List<(string Title, string Message)> Information { get; } = [];

    public List<(int TweakCount, string PresetTitle)> RestorePointOffers { get; } = [];

    public Task<bool> ConfirmAsync(string titleRu, string messageRu, string confirmLabelRu, string cancelLabelRu)
    {
        Confirmations.Add((titleRu, messageRu, confirmLabelRu, cancelLabelRu));
        return Task.FromResult(ConfirmAnswer);
    }

    public Task InformAsync(string titleRu, string messageRu)
    {
        Information.Add((titleRu, messageRu));
        return Task.CompletedTask;
    }

    public Task<bool> OfferRestorePointAsync(int tweakCount, string presetTitleRu)
    {
        RestorePointOffers.Add((tweakCount, presetTitleRu));
        return Task.FromResult(RestorePointAnswer);
    }
}
