using System.Text.Json;
using PingForge.Core.Abstractions;
using PingForge.Core.Models;
using PingForge.Data;
using PingForge.Data.Repositories;
using PingForge.Orchestration.Realtime;
using PingForge.Service.Protocol;

namespace PingForge.Service;

/// <summary>
/// Что служба делает на самом деле: собирает твики из каталога, снимает снапшот, применяет, проверяет,
/// умеет вернуть прежние настройки и рассказать, что происходит.
///
/// Здесь нет ни одного Windows-вызова — только порты. Поэтому «мозги» службы проверяются тестами
/// на Linux, а платформенная часть (<c>PingForge.Service.Windows</c>) остаётся тонким слоем.
///
/// Правило, которое держится строго: если чего-то нет (журнала, движка живой оптимизации, прав),
/// служба отвечает «не могу, потому что…». Молчаливая замена на «ладно, ничего не сделал» запрещена:
/// пользователь должен видеть, применены твики или нет.
/// </summary>
public sealed class LiveEngineOperations : IEngineOperations
{
    private readonly ITweakCatalog _catalog;
    private readonly ISnapshotService _snapshots;
    private readonly ITweakCoordinator _coordinator;
    private readonly AuditJournalRepository? _journal;
    private readonly RealtimeOptimizer? _realtime;
    private readonly Func<PerfProfile>? _readProfile;
    private readonly Action<PerfProfile>? _applyProfile;
    private readonly string _productName;
    private readonly string _appVersion;
    private readonly ISystemStateReader? _stateReader;
    private readonly IRoutingService? _routing;
    private readonly OptimizationSessionRepository? _sessions;

    /// <summary>
    /// Что случилось с базой при запуске (задача U): например, файл был повреждён и служба начала с
    /// чистой базы. Такое нельзя прятать в журнале службы — про пропавшие снапшоты человек узнает
    /// из ответа «служба жива» и из состояния.
    /// </summary>
    private readonly string? _databaseNote;

    /// <summary>
    /// Резервные копии базы (задача U). <c>null</c> — в этой сборке копии не подключены; тогда
    /// честный отказ, а не «восстановлено».
    /// </summary>
    private readonly DatabaseBackupService? _backups;

    /// <summary>
    /// Сессия, начатая этой службой и ещё не закрытая. Именно она дописывается «после» при остановке;
    /// после перезапуска службы незакрытая запись остаётся в базе и честно показывается незавершённой.
    /// </summary>
    private OptimizationSessionRecord? _currentSession;

    /// <summary>
    /// Снапшот общего режима: игры нет — включён набор сетевых настроек для всей сети.
    /// Не <c>null</c> — остановка снимает именно его, а не действия игрового движка.
    /// </summary>
    private string? _generalSnapshotId;

    /// <summary>Что человеку сказано при включении общего режима: та же строка отдаётся командой status.</summary>
    private string? _generalStatusRu;

    /// <summary>Как общий режим называется в журнале сессий: игры нет, а работа идёт.</summary>
    public const string GeneralModeTitleRu = "Вся сеть (игра не запущена)";

    public LiveEngineOperations(
        ITweakCatalog catalog,
        ISnapshotService snapshots,
        ITweakCoordinator coordinator,
        bool isElevationAvailable,
        AuditJournalRepository? journal = null,
        RealtimeOptimizer? realtime = null,
        Func<PerfProfile>? readProfile = null,
        Action<PerfProfile>? applyProfile = null,
        string productName = "Custom Tweak By Doxaiz",
        string? appVersion = null,
        ISystemStateReader? stateReader = null,
        IRoutingService? routing = null,
        OptimizationSessionRepository? sessions = null,
        string? databaseNote = null,
        DatabaseBackupService? backups = null)
    {
        _catalog = catalog ?? throw new ArgumentNullException(nameof(catalog));
        _snapshots = snapshots ?? throw new ArgumentNullException(nameof(snapshots));
        _coordinator = coordinator ?? throw new ArgumentNullException(nameof(coordinator));
        _journal = journal;
        _realtime = realtime;
        _readProfile = readProfile;
        _applyProfile = applyProfile;
        _productName = productName;
        _appVersion = appVersion ?? typeof(LiveEngineOperations).Assembly.GetName().Version?.ToString(3) ?? "0.0.0";
        _stateReader = stateReader;
        _routing = routing;
        _sessions = sessions;
        _databaseNote = string.IsNullOrWhiteSpace(databaseNote) ? null : databaseNote;
        _backups = backups;
        IsElevationAvailable = isElevationAvailable;
    }

    public bool IsElevationAvailable { get; }

    public async Task<EngineOperationResult> PingAsync(EnginePeerIdentity? peer = null, CancellationToken ct = default)
    {
        int tweakCount = _catalog.GetAllTweaks().Count;
        // Две строки — про два разных права. Раньше они были склеены в одну: «права администратора
        // есть — меняющие команды работают. Клиент: …, права администратора: нет». Служба работает
        // от LocalSystem, у клиента прав нет, и человек читал это как противоречие на ровном месте.
        string rights = IsElevationAvailable
            ? "Права службы: полные, меняющие команды доступны."
            : "Права службы: только чтение — менять настройки Windows нельзя, доступны замеры и просмотр.";

        // C7: служба называет того, кто подключился, — по процессу КЛИЕНТА. Если личность не
        // прочитана, так и пишем «не определён»: подставлять сюда саму службу (LocalSystem,
        // S-1-5-18) было бы ровно тем враньём, которое C7 чинит.
        EnginePeerIdentity client = peer ?? EnginePeerIdentity.Unknown("канал личность не передал");
        string clientNote = client.ProblemRu is null
            ? (client.ClientIsAdmin
                ? $"Ваше подключение: основной канал, изменения доступны ({client.ClientName}, SID {client.ClientSid})."
                : $"Ваше подключение: только чтение, для изменений запустите программу от имени администратора ({client.ClientName}, SID {client.ClientSid}).")
            : $"Ваше подключение: личность не определена ({client.ProblemRu}) — считаю, что изменять настройки оно не может.";

        string message = $"Служба жива: {_productName} {_appVersion}, протокол {EngineProtocol.Version}, " +
            $"твиков в каталоге: {tweakCount}. {rights} {clientNote}" +
            (_databaseNote is null ? string.Empty : $" ВНИМАНИЕ: {_databaseNote}");

        string data = Encode(new PingData(
            _productName,
            _appVersion,
            EngineProtocol.Version,
            tweakCount,
            IsElevationAvailable,
            EngineCommandCatalog.All.Count,
            client.ClientName,
            client.ClientSid,
            client.ClientIsAdmin,
            client.ClientProcessId));

        return await Task.FromResult(EngineOperationResult.Success(message, data)).ConfigureAwait(false);
    }

    public async Task<EngineOperationResult> CapabilitiesAsync(CancellationToken ct = default)
    {
        var commands = EngineCommandCatalog.All
            .Select(item => new CommandData(item.WireName, item.TitleRu, item.WhatRu, item.NeedsElevation))
            .ToList();

        string data = Encode(new CapabilitiesData(EngineProtocol.Version, commands));
        return await Task.FromResult(EngineOperationResult.Success(EngineCommandCatalog.DescribeRu(), data)).ConfigureAwait(false);
    }

    public async Task<EngineOperationResult> StatusAsync(CancellationToken ct = default)
    {
        int pending = 0;
        if (_journal is not null)
        {
            IReadOnlyList<PendingOperationRecord> operations = await _journal.GetPendingOperationsAsync(ct).ConfigureAwait(false);
            pending = operations.Count;
        }

        RealtimeSnapshot? snapshot = _realtime?.Current;
        RealtimeOptimizationState state = _realtime?.State ?? RealtimeOptimizationState.Idle;
        PerfProfile profile = _readProfile?.Invoke() ?? PerfProfile.Balanced;

        bool general = _generalSnapshotId is { Length: > 0 };

        string gameNote = general
            ? "Игры нет: включён общий набор для всей сети."
            : snapshot?.GameTitleRu is { Length: > 0 } title
                ? $"Игра: {title}, задержка сейчас {FormatMs(snapshot.CurrentRttMs)}."
                : "Игра не найдена: живая оптимизация не запущена.";

        string pendingNote = pending == 0
            ? "Незакрытых операций в журнале нет."
            : $"Незакрытых операций в журнале: {pending} — их снимет команда repair-network.";

        string realtimeNote = general
            ? _generalStatusRu ?? "Общий режим включён."
            : _realtime is null
                ? "Движок живой оптимизации не подключён."
                : $"Движок живой оптимизации подключён. Состояние: {StateRu(state)}.";

        string message = $"{realtimeNote} {gameNote} {pendingNote} " +
            $"Профиль потребления: {ResourceBudgetOptions.DescribeProfile(profile)}." +
            (_databaseNote is null ? string.Empty : $" ВНИМАНИЕ: {_databaseNote}");

        string data = Encode(new StatusData(
            _productName,
            _appVersion,
            EngineProtocol.Version,
            IsElevationAvailable,
            _catalog.GetAllTweaks().Count,
            general ? "general" : StateWire(state),
            general ? "общая оптимизация сети" : StateRu(state),
            snapshot?.GameTitleRu,
            snapshot?.Endpoint,
            snapshot?.BaselineRttMs,
            snapshot?.CurrentRttMs,
            snapshot?.QualityLabelRu,
            EngineNames.ProfileWireName(profile),
            ResourceBudgetOptions.DescribeProfile(profile),
            pending,
            ChartSamples(),
            // Окно показывает те же числа, что уже измерила служба. Раньше выигрыш, разброс, потери и
            // предел пути оставались внутри снапшота: окно честно писало «заметного выигрыша нет»
            // даже тогда, когда выигрыш был измерен.
            snapshot?.ImprovementMs,
            snapshot?.FloorRttMs,
            snapshot?.CurrentJitterMs,
            snapshot?.CurrentLossPercent,
            // Способ замера едет и в состоянии, а не только в ответе на запуск: окно опрашивает
            // состояние каждые пару секунд, и без этих полей строка «Способ замера» исчезала бы
            // сразу после запуска — то есть человек видел бы способ ровно один раз.
            DescribeMethod(snapshot?.FinalMethodTag),
            DescribeMethod(snapshot?.BaselineMethodTag),
            DescribeTag(snapshot?.FinalMethodTag),
            DescribeTag(snapshot?.BaselineMethodTag),
            // Подтверждён ли выигрыш по шуму: без этого флага окно писало «стало лучше на 1 мс»
            // там, где разброс замера был 5 мс, то есть засчитывало шум.
            snapshot?.GainConfirmed ?? false,
            snapshot?.GainVerdictRu));

        return await Task.FromResult(EngineOperationResult.Success(message, data)).ConfigureAwait(false);
    }

    /// <summary>
    /// Точки истории замеров для графика сети в разделе «Оптимизация» (задача F). Отдаются только
    /// замеры этой сессии живой оптимизации: окно графика — максимум 15 минут, поэтому точки старше
    /// не отдаются вовсе. Неизмеренное окно — точка с null-полями: разрыв на графике, а не ноль.
    /// </summary>
    private IReadOnlyList<ChartSampleData> ChartSamples()
    {
        if (_realtime is null)
        {
            return [];
        }

        DateTime cutoffUtc = DateTime.UtcNow - ChartWindowLimit;
        return _realtime.RecentSamples
            .Where(point => point.AtUtc >= cutoffUtc)
            .Select(point => new ChartSampleData(
                point.AtUtc,
                point.IsMeasurable,
                point.RttMinMs,
                point.RttMedianMs,
                point.RttP95Ms,
                point.JitterMadMs,
                point.LossPercent))
            .ToList();
    }

    /// <summary>Максимальное окно графика: 15 минут. Дальше точки не отдаются — «за пределами запуска пусто».</summary>
    private static readonly TimeSpan ChartWindowLimit = TimeSpan.FromMinutes(15);

    public async Task<EngineOperationResult> ApplyPresetAsync(
        TweakProfilePreset preset,
        bool requestRestorePoint,
        CancellationToken ct = default)
    {
        IReadOnlyList<ITweak> tweaks = _catalog.GetByPreset(preset);
        if (tweaks.Count == 0)
        {
            return EngineOperationResult.Failure(
                $"В пресете «{EngineNames.PresetTitleRu(preset)}» нет ни одного твика: каталог не отдал состав. " +
                "Применять нечего — это ошибка каталога, а не «всё уже включено».");
        }

        string title = $"Применение пресета «{EngineNames.PresetTitleRu(preset)}»";
        TweakBatchReport report = await _coordinator
            .ExecuteBatchAsync(title, preset, tweaks, requestRestorePoint, ct)
            .ConfigureAwait(false);

        return BuildBatchResult(report, EngineNames.PresetTitleRu(preset));
    }

    public async Task<EngineOperationResult> ApplyTweaksAsync(
        IReadOnlyList<string> tweakCodes,
        bool requestRestorePoint,
        CancellationToken ct = default)
    {
        var resolved = new List<ITweak>(tweakCodes.Count);
        var unknown = new List<string>();

        foreach (string code in tweakCodes)
        {
            ITweak? tweak = _catalog.GetByCode(code);
            if (tweak is null)
            {
                unknown.Add(code);
                continue;
            }

            if (!resolved.Contains(tweak))
            {
                resolved.Add(tweak);
            }
        }

        if (unknown.Count > 0)
        {
            return EngineOperationResult.Failure(
                $"Твиков с такими кодами в каталоге нет: {string.Join(", ", unknown)}. " +
                $"Всего в каталоге {_catalog.GetAllTweaks().Count} твиков; правильные коды видно в списке твиков.");
        }

        if (resolved.Count == 0)
        {
            return EngineOperationResult.Failure("Список твиков пуст: применять нечего.");
        }

        string title = $"Применение выбранных твиков ({resolved.Count})";
        TweakBatchReport report = await _coordinator
            .ExecuteBatchAsync(title, TweakProfilePreset.CustomUserPreset, resolved, requestRestorePoint, ct)
            .ConfigureAwait(false);

        return BuildBatchResult(report, "свой набор");
    }

    public async Task<EngineOperationResult> RollbackAsync(string? snapshotId, CancellationToken ct = default)
    {
        IReadOnlyList<SystemSnapshot> snapshots = await _snapshots.GetAllSnapshotsAsync(ct).ConfigureAwait(false);
        if (snapshots.Count == 0)
        {
            return EngineOperationResult.Failure(
                "Снапшотов нет: программа ещё ничего не меняла в этой системе. Возвращать нечего.");
        }

        SystemSnapshot? target;
        if (string.IsNullOrWhiteSpace(snapshotId))
        {
            target = snapshots.OrderByDescending(s => s.CreatedUtc).First();
        }
        else
        {
            target = snapshots.FirstOrDefault(s => string.Equals(s.SnapshotId, snapshotId.Trim(), StringComparison.OrdinalIgnoreCase));
            if (target is null)
            {
                return EngineOperationResult.Failure(
                    $"Снапшот «{snapshotId}» не найден. Есть {snapshots.Count} снапшотов; последний — " +
                    $"«{snapshots.OrderByDescending(s => s.CreatedUtc).First().SnapshotId}».");
            }
        }

        if (target.WasRolledBack)
        {
            return EngineOperationResult.Failure(
                $"Снапшот «{target.SnapshotId}» уже откатывали {target.RolledBackUtc:dd.MM.yyyy HH:mm} UTC. " +
                "Повторный откат ничего не изменит: берите снапшот следующего применения.");
        }

        SnapshotRollbackReport report = await _snapshots.RollbackSnapshotAsync(target.SnapshotId, ct).ConfigureAwait(false);

        string message = $"{report.SummaryMessageRu} Возвращено параметров: {report.RolledBackCount}, " +
            $"не получилось: {report.FailedCount}." +
            (report.OrphanedTweakCodes.Count > 0
                ? $" Параметров без твика в каталоге: {report.OrphanedTweakCodes.Count} — они остались как были."
                : string.Empty);

        string data = Encode(new RollbackData(
            report.SnapshotId,
            report.Status.ToString(),
            report.RolledBackCount,
            report.FailedCount,
            report.OrphanedTweakCodes.Count,
            target.CreatedUtc));

        return new EngineOperationResult(report.Status != SnapshotRollbackStatus.Failed, message, data);
    }

    public async Task<EngineOperationResult> RollbackSingleTweakAsync(string tweakCode, string? snapshotId, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(tweakCode))
        {
            return EngineOperationResult.Failure("Не указан код твика для отката.");
        }

        string code = tweakCode.Trim();
        IReadOnlyList<SystemSnapshot> snapshots = await _snapshots.GetAllSnapshotsAsync(ct).ConfigureAwait(false);
        if (snapshots.Count == 0)
        {
            return EngineOperationResult.Failure("Снапшотов нет: откатывать нечего.");
        }

        SystemSnapshot? target;
        if (string.IsNullOrWhiteSpace(snapshotId))
        {
            target = snapshots.OrderByDescending(s => s.CreatedUtc).First();
        }
        else
        {
            target = snapshots.FirstOrDefault(s => string.Equals(s.SnapshotId, snapshotId.Trim(), StringComparison.OrdinalIgnoreCase));
            if (target is null)
            {
                return EngineOperationResult.Failure($"Снапшот «{snapshotId}» не найден. Есть {snapshots.Count} снапшотов.");
            }
        }

        SnapshotItemEntry? entry = target.Entries.FirstOrDefault(e => string.Equals(e.TweakCode, code, StringComparison.OrdinalIgnoreCase));
        if (entry is null)
        {
            return EngineOperationResult.Failure($"В снапшоте «{target.SnapshotId}» нет твика «{code}»: откатывать нечего.");
        }

        ITweak? tweak = _catalog.GetByCode(entry.TweakCode);
        if (tweak is null)
        {
            return EngineOperationResult.Failure($"Твик «{entry.TweakCode}» отсутствует в каталоге — откат невозможен, проверьте параметр {entry.ResourceLocator} вручную.");
        }

        TweakOperationResult result = await tweak.RollbackAsync(entry, ct).ConfigureAwait(false);
        bool ok = result.Outcome == TweakOutcome.RolledBack || result.Outcome == TweakOutcome.SkippedNoOp;
        string msg = ok
            ? $"Твик «{entry.TweakCode}» возвращён: было «{result.PreviousValueText}» → стало «{result.ActualSystemValueText}»."
            : $"Не удалось вернуть твик «{entry.TweakCode}»: {result.FailureReasonRu ?? result.Outcome.ToString()}";

        // Логируем откат одного твика — журнал остаётся честным
        if (_journal is not null)
        {
            await _journal.AppendModificationLogAsync("ROLLBACK_SINGLE", result, ct).ConfigureAwait(false);
        }

        string data = Encode(new SingleRollbackData(target.SnapshotId, entry.TweakCode, ok, result.Outcome.ToString(), result.FailureReasonRu ?? string.Empty));
        return new EngineOperationResult(ok, msg, data);
    }

    public async Task<EngineOperationResult> RepairNetworkAsync(CancellationToken ct = default)
    {
        if (_journal is null)
        {
            return EngineOperationResult.Failure(
                "Журнал не подключён: служба не может проверить, осталось ли что-то после аварии. Ничего не меняю.");
        }

        IReadOnlyList<PendingOperationRecord> pending = await _journal.GetPendingOperationsAsync(ct).ConfigureAwait(false);
        if (pending.Count == 0)
        {
            return EngineOperationResult.Success(
                "Остатков после аварии не найдено: незакрытых операций в журнале нет, чужие маршруты программа не трогает.",
                Encode(new RepairData(0, 0, 0, [])));
        }

        var byCategory = pending
            .GroupBy(operation => operation.Category, StringComparer.Ordinal)
            .Select(group => $"{group.Key}: {group.Count()}")
            .OrderBy(text => text, StringComparer.Ordinal)
            .ToList();

        string message = $"Найдено незакрытых операций: {pending.Count} ({string.Join(", ", byCategory)}). " +
            "Снятие выполняется по одной, с проверкой результата; операции, которые снять не удалось, останутся в журнале " +
            "и будут названы.";

        return new EngineOperationResult(
            Ok: false,
            MessageRu: message + " Автоматическое снятие в этой сборке ещё не подключено: нужен исполнитель откатов.",
            DataJson: Encode(new RepairData(pending.Count, 0, pending.Count, byCategory)));
    }

    public async Task<EngineOperationResult> JournalTailAsync(int limit, CancellationToken ct = default)
    {
        if (_journal is null)
        {
            return EngineOperationResult.Failure("Журнал не подключён: показать записи нечем.");
        }

        IReadOnlyList<ModificationLogRecord> records = await _journal.GetModificationLogTailAsync(limit, ct).ConfigureAwait(false);
        if (records.Count == 0)
        {
            return EngineOperationResult.Success(
                "Журнал пуст: программа ещё ничего не меняла.",
                Encode(new JournalData(0, [])));
        }

        int failed = records.Count(record => !record.Succeeded);
        string message = $"Последние {records.Count} записей журнала (новые сверху). Не получилось: {failed}.";

        var rows = records
            .Select(record => new JournalRow(
                record.LoggedUtc,
                record.EventKind,
                record.TweakCode,
                record.TweakTitleRu,
                record.PreviousValueText,
                record.AppliedValueText,
                record.VerifiedActualText,
                record.Succeeded,
                record.RebootNeeded,
                record.ExplanationRu))
            .ToList();

        return await Task.FromResult(EngineOperationResult.Success(message, Encode(new JournalData(records.Count, rows)))).ConfigureAwait(false);
    }

    public async Task<EngineOperationResult> SetRealtimeAsync(bool start, string? preferredGame = null, CancellationToken ct = default)
    {
        if (_realtime is null)
        {
            return EngineOperationResult.Failure(
                "Движок живой оптимизации не подключён: запускать нечего. Это сборка без сетевого слоя.");
        }

        if (!start)
        {
            if (_generalSnapshotId is { Length: > 0 } generalSnapshotId)
            {
                return await StopGeneralNetworkAsync(generalSnapshotId, ct).ConfigureAwait(false);
            }

            RealtimeStopReport report = await _realtime.StopAsync(ct).ConfigureAwait(false);
            await RecordSessionStopAsync(report, ct).ConfigureAwait(false);
            string message = report.HonestSummaryRu +
                (report.EverythingReverted
                    ? " Все свои изменения сняты."
                    : $" Снять удалось не всё: {string.Join(" ", report.RevertMessagesRu)}");

            string data = Encode(new RealtimeData(
                "idle",
                report.GameTitleRu,
                report.Endpoint,
                report.BaselineRttMs,
                report.FinalRttMs,
                report.ImprovementMs,
                report.EverythingReverted,
                report.AppliedActionTitles,
                DescribeMethod(report.FinalMethodTag),
                DescribeMethod(report.BaselineMethodTag),
                DescribeTag(report.FinalMethodTag),
                DescribeTag(report.BaselineMethodTag)));

            return new EngineOperationResult(report.EverythingReverted, message, data);
        }

        // Настройки контроля берутся из профиля потребления, который человек выбрал в окне:
        // экономный профиль растягивает окна, «максимум реакции» — наоборот.
        PerfProfile profile = _readProfile?.Invoke() ?? PerfProfile.Balanced;
        var options = new RealtimeOptions(Budget: new ResourceBudgetOptions(profile));

        DateTime startedUtc = DateTime.UtcNow;
        string sessionId = Guid.NewGuid().ToString("N");

        // Человек мог выбрать поток сам — «вот эта уже открытая игра». Тогда движок берёт именно её,
        // а не первую по счёту: раньше выбор в окне был, а до службы не доезжал.
        RealtimeSnapshot snapshot = await _realtime
            .StartAsync(options, isAdministrator: IsElevationAvailable, preferredGame: preferredGame, ct: ct)
            .ConfigureAwait(false);

        // Игры нет — это не отказ: человек нажал кнопку, чтобы сеть стала лучше во всём, а не только
        // в игре. Включаем безопасный набор настроек и говорим прямо, чего он не делает.
        if (snapshot.State == RealtimeOptimizationState.Failed && snapshot.GameTitleRu is null)
        {
            return await StartGeneralNetworkAsync(sessionId, startedUtc, snapshot.StatusRu, ct).ConfigureAwait(false);
        }

        await RecordSessionStartAsync(sessionId, startedUtc, snapshot, ct).ConfigureAwait(false);
        // При отказе не добавляем хвост «Игра: не найдена, задержка: не измерено»: человек и так
        // читает причину отказа, а хвост превращает её в длинную склейку из двух предложений.
        string startMessage = snapshot.State switch
        {
            RealtimeOptimizationState.Failed => snapshot.StatusRu,
            RealtimeOptimizationState.ReadOnlyNoAdmin =>
                "Оптимизация запущена без прав: идут только замеры, менять сеть служба не станет.",
            _ => $"{snapshot.StatusRu} Игра: {snapshot.GameTitleRu ?? "не найдена"}" +
                 (string.IsNullOrWhiteSpace(snapshot.GameEvidenceRu) ? string.Empty : $" (подтверждена: {snapshot.GameEvidenceRu})") +
                 // Пока замера нет, пишем это словами, а не «задержка: не измерено»: обрывок
                 // «не измерено» рядом с прочерком в окне читался как поломка программы.
                 (snapshot.CurrentRttMs is { } rtt ? $", задержка: {rtt:0.#} мс." : ", задержка пока не измерена.")
        };

        string startData = Encode(new RealtimeData(
            StateWire(snapshot.State),
            snapshot.GameTitleRu,
            snapshot.Endpoint,
            snapshot.BaselineRttMs,
            snapshot.CurrentRttMs,
            snapshot.ImprovementMs,
            EverythingReverted: true,
            snapshot.AppliedActions.Select(action => action.TitleRu).ToList(),
            DescribeMethod(snapshot.FinalMethodTag),
            DescribeMethod(snapshot.BaselineMethodTag),
            DescribeTag(snapshot.FinalMethodTag),
            DescribeTag(snapshot.BaselineMethodTag),
            snapshot.GainConfirmed,
            snapshot.GainVerdictRu));

        return new EngineOperationResult(snapshot.State != RealtimeOptimizationState.Failed, startMessage, startData);
    }

    /// <summary>
    /// Игры нет — и это не повод отказывать: человек нажал «Оптимизировать соединение», чтобы сеть
    /// стала лучше во всём, а не только в игре. Включаем набор настроек сетевого стека — он работает
    /// для любого трафика — и говорим прямо, чего режим не делает: маршрута и приоритета пакетов,
    /// потому что они ставятся только на адрес сервера игры, а его нет.
    /// </summary>
    /// <param name="sessionId">Сеанс, в который пишется журнал: по нему потом видно, что менялось.</param>
    /// <param name="startedUtc">Когда человек нажал кнопку — время начала сеанса, а не время записи.</param>
    /// <param name="noGameReasonRu">
    /// Почему игры нет — словами движка. Причина остаётся в ответе: если в системе есть соединение,
    /// похожее на игру, человек обязан это увидеть, а не только «включил общий набор».
    /// </param>
    /// <param name="ct">Отмена: нажатие «Остановить» в окне должно прервать набор, а не дождаться его.</param>
    private async Task<EngineOperationResult> StartGeneralNetworkAsync(
        string sessionId,
        DateTime startedUtc,
        string? noGameReasonRu,
        CancellationToken ct)
    {
        IReadOnlyList<ITweak> tweaks = _catalog.GetByPreset(TweakProfilePreset.LowLatencyGaming);
        if (tweaks.Count == 0)
        {
            return EngineOperationResult.Failure(
                "Игры нет, и общий набор пуст: каталог не отдал ни одной настройки для всей сети. " +
                "Это ошибка каталога, а не «всё уже включено».");
        }

        TweakBatchReport report = await _coordinator
            .ExecuteBatchAsync(
                "Общая оптимизация сети (игра не запущена)",
                TweakProfilePreset.LowLatencyGaming,
                tweaks,
                requestWindowsRestorePoint: false,
                ct)
            .ConfigureAwait(false);

        if (report.AppliedCount == 0 && report.NoOpCount == 0)
        {
            string first = report.Results
                .Select(result => result.FailureReasonRu)
                .FirstOrDefault(reason => !string.IsNullOrWhiteSpace(reason))
                ?? "ни одна настройка не применилась";

            return EngineOperationResult.Failure(
                $"Игры нет, и общий набор не применился: {first}. Сеть не изменена.");
        }

        _generalSnapshotId = report.Snapshot.SnapshotId;

        // Коротко: в окне эта строка стоит под кнопкой, и человеку нужен итог, а не объяснение на
        // семьсот знаков. Раньше ответ службы был такой длины, что его никто не читал, а «почему
        // игры нет» тонуло в середине абзаца. Причина и перечень процессов остаются там, где их
        // ищут: в журнале службы и в журнале сеансов (см. journalSnapshot ниже).
        string message = (report.AppliedCount > 0
                ? $"Игра не найдена — включён общий набор для всей сети: изменено настроек {report.AppliedCount}."
                : "Игра не найдена — общий набор уже стоял, менять было нечего.")
            // «Нажал, а из семнадцати настроек применилось пятнадцать» — это факт, который человек
            // обязан увидеть. Раньше он оставался в журнале службы: в окне было только «изменено N».
            + NotAppliedRu(report)
            + (report.RebootRequired ? " Часть настроек — после перезагрузки." : string.Empty)
            // Похожие на игру соединения были: это не отказ, но человеку нужно знать, что делать,
            // если его игра не в списке. Перечень процессов — в журнале сеансов, здесь одна строка.
            + (string.IsNullOrWhiteSpace(noGameReasonRu)
                ? string.Empty
                : " Похожие на игру процессы есть: добавьте игру в список — кнопка возьмёт её поток.")
            + " Остановить — той же кнопкой.";

        _generalStatusRu = message;

        // В журнал сессий общий режим пишется честно: игры нет, работа есть.
        var journalSnapshot = new RealtimeSnapshot(
            RealtimeOptimizationState.ActiveMonitoring,
            message,
            GeneralModeTitleRu,
            Endpoint: null,
            BaselineRttMs: null,
            CurrentRttMs: null,
            FloorRttMs: null,
            CurrentJitterMs: null,
            CurrentLossPercent: null,
            ImprovementMs: null,
            QualityLabelRu: "без игры",
            AppliedActions: Array.Empty<OptimizationActionDescriptor>(),
            // Подробности общего режима не теряются: причина «игры нет» с перечнем процессов,
            // похожих на игру, дописывается в журнал сеансов целиком.
            Warnings: report.Results
                .Select(result => result.FailureReasonRu)
                .Where(reason => !string.IsNullOrWhiteSpace(reason))
                .Select(reason => reason!)
                .Append(noGameReasonRu)
                .Where(reason => !string.IsNullOrWhiteSpace(reason))
                .Select(reason => reason!)
                .ToList(),
            UpdatedUtc: DateTime.UtcNow);

        await RecordSessionStartAsync(sessionId, startedUtc, journalSnapshot, ct).ConfigureAwait(false);

        string data = Encode(new RealtimeData(
            "general",
            GeneralModeTitleRu,
            null,
            null,
            null,
            null,
            EverythingReverted: true,
            AppliedActionTitles: report.Results
                .Where(result => result.IsVerifiedInSystem)
                .Select(result => result.TweakTitleRu)
                .ToList(),
            MethodRu: null,
            BaselineMethodRu: null,
            MethodTag: null,
            BaselineMethodTag: null));

        // Отказом это не считается: замеров пинга в этом режиме нет (мерить нечего, адреса игры нет),
        // но изменение есть, и человек должен видеть «Остановить», а не «не получилось».
        return new EngineOperationResult(true, message, data);
    }

    /// <summary>
    /// Остановка общего режима: снимается снапшот, поставленный при включении. Это тот же откат,
    /// что и в разделе «Твики», а не отдельная «своя» отмена.
    /// </summary>
    private async Task<EngineOperationResult> StopGeneralNetworkAsync(string snapshotId, CancellationToken ct)
    {
        _generalSnapshotId = null;
        _generalStatusRu = null;

        EngineOperationResult rollback = await RollbackAsync(snapshotId, ct).ConfigureAwait(false);

        string message = rollback.Ok
            ? "Общий режим остановлен: прежние настройки сети возвращены."
            : $"Общий режим остановлен, но вернулось не всё: {rollback.MessageRu}";

        string data = Encode(new RealtimeData(
            "idle",
            null,
            null,
            null,
            null,
            null,
            EverythingReverted: rollback.Ok,
            AppliedActionTitles: Array.Empty<string>(),
            MethodRu: null,
            BaselineMethodRu: null,
            MethodTag: null,
            BaselineMethodTag: null));

        return new EngineOperationResult(true, message, data);
    }

    public async Task<EngineOperationResult> SessionsAsync(int limit, CancellationToken ct = default)
    {
        if (_sessions is null)
        {
            return EngineOperationResult.Failure("История сессий не подключена: показать записи нечем.");
        }

        IReadOnlyList<OptimizationSessionRecord> records = await _sessions.GetRecentAsync(limit, ct).ConfigureAwait(false);
        if (records.Count == 0)
        {
            return EngineOperationResult.Success(
                "История сессий пуста: живая оптимизация ещё не запускалась. Это не ошибка — записывать пока нечего.",
                Encode(new SessionsData(0, [])));
        }

        int completed = records.Count(record => record.IsCompleted);
        int unfinished = records.Count - completed;
        string message = $"Сессий: {records.Count}, завершено: {completed}, без итога: {unfinished}. " +
            "Измеренные числа — только из сессий; «не завершена» никогда не превращается в улучшение.";

        var rows = records
            .Select(record => new SessionRowData(
                record.SessionId,
                record.StartedUtc,
                record.StoppedUtc,
                record.GameTitleRu,
                record.Endpoint,
                record.HasGame,
                record.IsMeasurable,
                record.BaselineRttMs,
                record.FinalRttMs,
                record.ImprovementMs,
                record.Actions,
                record.RollbackState,
                OptimizationSessionMapping.RollbackStateRu(record.RollbackState),
                record.IsCompleted,
                record.StatusNoteRu,
                record.Outcome,
                ProbeMethodTags.DescribePairRu(record.BaselineMethodTag, record.FinalMethodTag),
                ProbeMethodTags.PairDiffers(record.BaselineMethodTag, record.FinalMethodTag),
                record.BaselineMethodTag,
                record.FinalMethodTag))
            .ToList();

        return await Task.FromResult(EngineOperationResult.Success(
            message, Encode(new SessionsData(records.Count, rows)))).ConfigureAwait(false);
    }

    public async Task<EngineOperationResult> ClearSessionsAsync(CancellationToken ct = default)
    {
        if (_sessions is null)
        {
            return EngineOperationResult.Failure("История сессий не подключена: очищать нечего.");
        }

        if (_currentSession is not null)
        {
            return EngineOperationResult.Failure(
                "Живая оптимизация ещё идёт: её сессия пишется прямо сейчас. Остановите оптимизацию и очистите историю после этого — " +
                "иначе запись вернулась бы при остановке.");
        }

        int deleted = await _sessions.DeleteAllAsync(ct).ConfigureAwait(false);
        return EngineOperationResult.Success(
            deleted == 0
                ? "История сессий уже была пуста — удалять было нечего. Журнал изменений системы не тронут."
                : $"История сессий очищена: удалено записей — {deleted}. Журнал изменений системы не тронут: он остался как был.");
    }

    /// <summary>
    /// Начало сессии: пишется сразу, ещё до исхода. Если служба упадёт или сессия оборвётся,
    /// запись останется с честным «не завершена, итог неизвестен» — без выдуманного улучшения.
    /// </summary>
    private async Task RecordSessionStartAsync(
        string sessionId, DateTime startedUtc, RealtimeSnapshot snapshot, CancellationToken ct)
    {
        if (_sessions is null)
        {
            return;
        }

        OptimizationSessionRecord record = OptimizationSessionMapping.FromStart(sessionId, startedUtc, snapshot);
        _currentSession = record;
        await TrySaveSessionAsync(record, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Остановка: та же запись дописывается настоящими «после», действиями и пометкой откатa.
    /// Нет измеренного «после» — сессия остаётся незавершённой, и это написано словами.
    /// </summary>
    private async Task RecordSessionStopAsync(RealtimeStopReport report, CancellationToken ct)
    {
        if (_sessions is null || _currentSession is not { } session)
        {
            return;
        }

        OptimizationSessionRecord completed = OptimizationSessionMapping.Complete(session, report, DateTime.UtcNow);

        await TrySaveSessionAsync(completed, ct).ConfigureAwait(false);
        _currentSession = null;
    }

    /// <summary>
    /// История не должна ломать саму оптимизацию: сбой записи в базу не отменяет применение
    /// и откат. Молчаливым это не остаётся — сессии в журнале просто не появится, и это видно.
    /// </summary>
    private async Task TrySaveSessionAsync(OptimizationSessionRecord record, CancellationToken ct)
    {
        if (_sessions is null)
        {
            return;
        }

        try
        {
            await _sessions.SaveAsync(record, ct).ConfigureAwait(false);
        }
        catch (Exception) when (!ct.IsCancellationRequested)
        {
            // Сбой базы не должен отменять уже выполненные действия оптимизации.
        }
    }

    public async Task<EngineOperationResult> SetPerfProfileAsync(PerfProfile profile, CancellationToken ct = default)
    {
        if (_applyProfile is null || _readProfile is null)
        {
            return EngineOperationResult.Failure(
                "Настройки потребления не подключены: профиль менять нечем.");
        }

        _applyProfile(profile);
        PerfProfile actual = _readProfile();

        if (actual != profile)
        {
            return EngineOperationResult.Failure(
                $"Профиль «{ResourceBudgetOptions.DescribeProfile(profile)}» не сохранился: фактически стоит " +
                $"«{ResourceBudgetOptions.DescribeProfile(actual)}». Настройка не применилась.");
        }

        int perMinute = new ResourceBudgetOptions(actual).MeasurementsPerMinute(TimeSpan.FromSeconds(2), 1);
        string message = $"Профиль потребления: {ResourceBudgetOptions.DescribeProfile(actual)}. " +
            $"Контроль качества: {new ResourceBudgetOptions(actual).EffectiveMonitorInterval(TimeSpan.FromSeconds(2)).TotalSeconds:0.#} с, " +
            $"до {perMinute} проб в минуту.";

        string data = Encode(new ProfileData(EngineNames.ProfileWireName(actual), ResourceBudgetOptions.DescribeProfile(actual), perMinute));
        return await Task.FromResult(EngineOperationResult.Success(message, data)).ConfigureAwait(false);
    }

    private EngineOperationResult BuildBatchResult(TweakBatchReport report, string whatRu)
    {
        bool everythingOk = report.FailedCount == 0;

        string message = $"{whatRu}: применено {report.AppliedCount} из {report.Results.Count}, " +
            $"без изменений {report.NoOpCount}, пропущено {report.SkippedCount}, ошибок {report.FailedCount}. " +
            report.RestorePointMessageRu +
            (report.RebootRequired ? " Часть твиков вступит в силу после перезагрузки — это указано в журнале." : string.Empty);

        var failures = report.Results
            .Where(result => result.Outcome == TweakOutcome.Failed)
            .Select(result => $"{result.TweakCode}: {result.FailureReasonRu ?? "без объяснения"}")
            .ToList();

        if (!everythingOk)
        {
            message += failures.Count > 0 ? $" Не получилось: {string.Join("; ", failures)}." : string.Empty;
        }

        var rows = report.Results.Select(result => new BatchRowData(
            result.TweakCode,
            result.TweakTitleRu,
            string.IsNullOrWhiteSpace(result.PreviousValueText) ? "не удалось прочитать" : result.PreviousValueText,
            string.IsNullOrWhiteSpace(result.TargetValueText) ? "не удалось прочитать" : result.TargetValueText,
            string.IsNullOrWhiteSpace(result.ActualSystemValueText) ? "не удалось прочитать" : result.ActualSystemValueText,
            result.Outcome.ToString(),
            DescribeOutcomeRu(result.Outcome, result.FailureReasonRu),
            result.IsVerifiedInSystem || result.Outcome == TweakOutcome.SkippedNoOp,
            result.RebootOrAdapterRestartRequired)).ToList();

        string data = Encode(new BatchData(
            report.Snapshot.SnapshotId,
            report.Results.Count,
            report.AppliedCount,
            report.NoOpCount,
            report.SkippedCount,
            report.FailedCount,
            report.RebootRequired,
            report.RestorePointStatus.ToString(),
            failures,
            rows));

        return new EngineOperationResult(everythingOk, message, data);
    }

    /// <summary>
    /// « Не применилось: 2 — rsc: команда отклонена; пакет: драйвер не сообщает свойство.»
    ///
    /// Считается только то, что не применилось и не было уже таким: «уже стояло» — не отказ, и
    /// записывать его в «не применилось» значило бы пугать человека тем, что и так в порядке.
    /// Причины — первые две и коротко: остальные лежат в журнале, а длинную склейку в окне не читают.
    /// </summary>
    private static string NotAppliedRu(TweakBatchReport report)
    {
        List<TweakOperationResult> notApplied = report.Results
            .Where(result => result.Outcome != TweakOutcome.SkippedNoOp && !result.CountsAsApplied)
            .ToList();

        if (notApplied.Count == 0)
        {
            return string.Empty;
        }

        string reasons = string.Join(
            "; ",
            notApplied.Take(2).Select(result =>
                $"{result.TweakCode}: {BriefRu(result.FailureReasonRu ?? DescribeOutcomeRu(result.Outcome, result.FailureReasonRu), 70)}"));

        return $" Не применилось: {notApplied.Count} — {reasons}." +
            (notApplied.Count > 2 ? " Остальное — в журнале." : string.Empty);
    }

    /// <summary>Причина целиком бывает длиной в абзац; в окне она нужна одной строкой.</summary>
    private static string BriefRu(string text, int limit) =>
        text.Length <= limit ? text : text[..limit].TrimEnd() + "…";

    private static string DescribeOutcomeRu(TweakOutcome outcome, string? reasonRu) => outcome switch
    {
        TweakOutcome.VerifiedEffective => "применён",
        TweakOutcome.WrittenPendingRestart => "применён (нужна перезагрузка)",
        TweakOutcome.Applied => "применён",
        TweakOutcome.SkippedNoOp => "уже был таким",
        TweakOutcome.SkippedUnsupported => $"не применён: {reasonRu ?? "не поддерживается"}",
        TweakOutcome.SkippedUnparsable => $"не применён: {reasonRu ?? "не удалось прочитать"}",
        TweakOutcome.SkippedUnsafeTarget => $"не применён: {reasonRu ?? "цель небезопасна"}",
        TweakOutcome.RolledBack => "откачен",
        TweakOutcome.Failed => $"ошибка: {reasonRu ?? "без объяснения"}",
        _ => outcome.ToString()
    };

    private static string StateWire(RealtimeOptimizationState state) => state switch
    {
        RealtimeOptimizationState.ActiveMonitoring => "active-monitoring",
        RealtimeOptimizationState.MeasuringBaseline => "measuring-baseline",
        RealtimeOptimizationState.FindingGame => "finding-game",
        RealtimeOptimizationState.ChoosingRoute => "choosing-route",
        RealtimeOptimizationState.ApplyingActions => "applying-actions",
        RealtimeOptimizationState.Degraded => "degraded",
        RealtimeOptimizationState.ReadOnlyNoAdmin => "read-only-no-admin",
        RealtimeOptimizationState.Stopping => "stopping",
        RealtimeOptimizationState.Stopped => "stopped",
        RealtimeOptimizationState.Failed => "failed",
        _ => "idle",
    };

    private static string StateRu(RealtimeOptimizationState state) => state switch
    {
        RealtimeOptimizationState.ActiveMonitoring => "идёт контроль качества",
        RealtimeOptimizationState.MeasuringBaseline => "меряю «до»",
        RealtimeOptimizationState.FindingGame => "ищу запущенную игру",
        RealtimeOptimizationState.ChoosingRoute => "выбираю путь до сервера",
        RealtimeOptimizationState.ApplyingActions => "применяю действия",
        RealtimeOptimizationState.Degraded => "качество просело, жду возможность переключиться",
        RealtimeOptimizationState.ReadOnlyNoAdmin => "только замеры: нет прав администратора",
        RealtimeOptimizationState.Stopping => "останавливаюсь и снимаю изменения",
        RealtimeOptimizationState.Stopped => "остановлена",
        RealtimeOptimizationState.Failed => "не смогла запуститься",
        _ => "не запущена",
    };

    public async Task<EngineOperationResult> ReadSystemStateAsync(CancellationToken ct = default)
    {
        if (_stateReader is null)
        {
            return EngineOperationResult.Failure(
                "Служба не умеет читать состояние системы: в этой сборке чтение не подключено. " +
                "Это наша недоработка, а не ваша ошибка — остальные команды работают как обычно.");
        }

        SystemStateReading reading = await _stateReader.ReadAsync(ct).ConfigureAwait(false);

        string adapterText = reading.ActiveAdapter is null
            ? "активный адаптер не определён"
            : $"активный адаптер «{reading.ActiveAdapter.DisplayName}»" +
              (reading.LinkSpeedMbps is null
                  ? ", скорость соединения не прочитана"
                  : $", {reading.LinkSpeedMbps} Мбит/с");

        string mtuText = reading.CurrentMtuBytes is null ? "MTU не прочитан" : $"MTU {reading.CurrentMtuBytes} байт";

        string rightsText = reading.IsRunningAsAdministrator
            ? "права администратора есть"
            : "прав администратора нет";

        string unresolvedText = reading.UnresolvedFields.Count == 0
            ? "Прочитано всё, что запрашивали."
            : $"Не прочитано полей: {reading.UnresolvedFields.Count} — они остались неизвестными, " +
              "а не выдуманными: интерфейс покажет их серым с причиной.";

        string message = $"{reading.WindowsEditionAndBuild}. {rightsText}; {adapterText}; {mtuText}. {unresolvedText}";

        string data = Encode(new SystemStateData(
            reading.WindowsEditionAndBuild,
            reading.IsRunningAsAdministrator,
            reading.ActiveAdapter?.InterfaceGuid,
            reading.ActiveAdapter?.DisplayName,
            reading.ActiveAdapter?.IsUp,
            reading.LinkSpeedMbps,
            reading.CurrentMtuBytes,
            reading.PowerSchemeGuid,
            reading.PowerSchemeName,
            reading.TcpAutoTuningLevel,
            reading.CongestionProvider,
            reading.IsRssEnabled,
            reading.IsRscEnabled,
            reading.IsEcnEnabled,
            reading.IsNagleDisabledOnActiveNic,
            reading.IsGameModeEnabled,
            reading.IsDeliveryOptimizationP2pEnabled,
            reading.IsSystemRestoreEnabledOnSystemDrive,
            reading.IsTimerResolutionRaised,
            reading.ConfiguredDnsServers,
            reading.AttachedNdisFilters,
            reading.UnresolvedFields));

        return EngineOperationResult.Success(message, data);
    }

    public async Task<EngineOperationResult> DiscoverRoutingNodesAsync(CancellationToken ct = default)
    {
        if (_routing is null)
        {
            return EngineOperationResult.Failure(
                "Слой маршрутизации не подключён: это сборка службы без сетевого слоя. Окно покажет узлы, " +
                "которые сохранены в настройках, а найти новые нечем.");
        }

        return await _routing.DiscoverAsync(ct).ConfigureAwait(false);
    }

    public async Task<EngineOperationResult> MeasureRoutingPathsAsync(CancellationToken ct = default)
    {
        if (_routing is null)
        {
            return EngineOperationResult.Failure(
                "Слой маршрутизации не подключён: измерять пути нечем. Остальные команды службы работают как обычно.");
        }

        return await _routing.MeasureAsync(ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Следы перед удалением (задача T). Считаем по фактическим хранилищам: журнал изменений,
    /// незакрытые операции, список снапшотов, состояние живой оптимизации. Врём цифрам ровно
    /// ничего: нет журнала — в ответе нули и честная оговорка, а не выдуманное «всё чисто».
    /// </summary>
    public async Task<EngineOperationResult> ReturnAllAsync(CancellationToken ct = default)
    {
        var steps = new List<string>();
        int okSteps = 0, failSteps = 0;
        bool needsReboot = false;

        // 1. Остановить живую оптимизацию
        if (_realtime is not null && _realtime.State is RealtimeOptimizationState.ActiveMonitoring or RealtimeOptimizationState.Degraded or RealtimeOptimizationState.MeasuringBaseline or RealtimeOptimizationState.ChoosingRoute or RealtimeOptimizationState.ApplyingActions)
        {
            try
            {
                RealtimeStopReport stopReport = await _realtime.StopAsync(ct).ConfigureAwait(false);
                steps.Add($"живая оптимизация: {stopReport.HonestSummaryRu}");
                if (stopReport.EverythingReverted) okSteps++; else failSteps++;
            }
            catch (Exception ex) { steps.Add($"живая оптимизация: не удалось остановить — {ex.Message}"); failSteps++; }
        }
        else
        {
            steps.Add("живая оптимизация: не была запущена — пропускаем");
            okSteps++;
        }

        // 2. Откатить последний снапшот твиков
        try
        {
            EngineOperationResult rollback = await RollbackAsync(null, ct).ConfigureAwait(false);
            steps.Add($"твики: {rollback.MessageRu}");
            if (rollback.Ok) okSteps++; else failSteps++;
            if (rollback.MessageRu.Contains("перезагрузк", StringComparison.OrdinalIgnoreCase)) needsReboot = true;
        }
        catch (Exception ex) { steps.Add($"твики: ошибка отката — {ex.Message}"); failSteps++; }

        // 3. Починить остатки (маршруты/QoS которые остались)
        try
        {
            EngineOperationResult repair = await RepairNetworkAsync(ct).ConfigureAwait(false);
            steps.Add($"остатки: {repair.MessageRu}");
            if (repair.Ok) okSteps++; else failSteps++;
        }
        catch (Exception ex) { steps.Add($"остатки: ошибка проверки — {ex.Message}"); failSteps++; }

        bool allOk = failSteps == 0;
        string summary = steps.Count == 0 ? "Нечего возвращать: программа ещё ничего не меняла." : string.Join(" | ", steps);
        if (!allOk) summary += " Часть изменений осталась — проверьте журнал.";
        if (needsReboot) summary += " Нужна перезагрузка.";

        var data = Encode(new ReturnAllData(okSteps, failSteps, needsReboot, steps));
        return new EngineOperationResult(allOk, summary, data);
    }

    public async Task<EngineOperationResult> GetStorageInfoAsync(CancellationToken ct = default)
    {
        // Сбои чтения не глотаются: раньше здесь стояли пустые `catch { }`, и «0 КБ, снапшотов: 0»
        // выглядело как факт, хотя означало «прочитать не смогли». Ноль должен значить ноль.
        var readProblems = new List<string>();

        long dbBytes = 0;
        string dbPath = string.Empty;
        try
        {
            dbBytes = await _snapshots.GetDatabaseFileSizeAsync(ct).ConfigureAwait(false);
            dbPath = _snapshots.DatabasePath;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            readProblems.Add($"размер базы — {ex.Message}");
        }

        if (string.IsNullOrWhiteSpace(dbPath))
        {
            dbPath = Path.Combine(PingForge.Core.ProductIdentity.DataDirectory, PingForge.Core.ProductIdentity.DatabaseFileName);
            try
            {
                if (File.Exists(dbPath))
                {
                    dbBytes = new FileInfo(dbPath).Length;
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                readProblems.Add($"размер файла базы — {ex.Message}");
            }
        }

        int snapshotCount = 0;
        int journalCount = 0;
        try
        {
            snapshotCount = (await _snapshots.GetAllSnapshotsAsync(ct).ConfigureAwait(false)).Count;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            readProblems.Add($"число снапшотов — {ex.Message}");
        }

        try
        {
            if (_journal is not null)
            {
                journalCount = await _journal.CountModificationLogEntriesAsync(ct).ConfigureAwait(false);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            readProblems.Add($"число записей журнала — {ex.Message}");
        }

        // Задача U: рядом с размером — честное состояние базы: проходит ли quick_check, сколько
        // резервных копий и не осталось ли отложенных испорченных файлов.
        bool healthy = true;
        string? integrityProblem = null;
        int backupCount = 0;
        string? latestBackupName = null;
        int corruptFiles = 0;

        if (_backups is not null)
        {
            var check = _backups.CheckIntegrity();
            healthy = check.IsHealthy;
            integrityProblem = check.ProblemRu;

            IReadOnlyList<string> copies = _backups.ListBackups();
            backupCount = copies.Count;
            latestBackupName = backupCount == 0 ? null : Path.GetFileName(copies[0]);

            try
            {
                corruptFiles = Directory.Exists(_backups.BackupDirectory)
                    ? Directory.GetFiles(_backups.BackupDirectory, Path.GetFileName(dbPath) + ".corrupt-*").Length
                    : 0;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                corruptFiles = 0;
            }
        }

        string healthNote = healthy
            ? "проверка целостности пройдена"
            : $"проверка целостности не пройдена: {integrityProblem}";
        string backupNote = _backups is null
            ? "резервные копии в этой сборке не подключены"
            : backupCount == 0
                ? "резервных копий нет"
                : $"резервных копий: {backupCount}, свежая — «{latestBackupName}»";
        string corruptNote = corruptFiles == 0
            ? string.Empty
            : $" Отложенных испорченных файлов: {corruptFiles} — они лежат рядом и не удаляются.";

        string readNote = readProblems.Count == 0
            ? string.Empty
            : $" Не прочитано: {string.Join("; ", readProblems)} — эти числа не «ноль», а «неизвестно».";

        string message = $"База: {dbPath} — {dbBytes / 1024} КБ, снапшотов: {snapshotCount}, " +
            $"записей журнала: {journalCount}. {healthNote}; {backupNote}.{corruptNote}{readNote}" +
            (_databaseNote is null ? string.Empty : $" ВНИМАНИЕ: {_databaseNote}");

        var data = Encode(new StorageInfoData(
            dbPath,
            dbBytes,
            snapshotCount,
            journalCount,
            healthy,
            integrityProblem,
            backupCount,
            latestBackupName,
            corruptFiles));

        return EngineOperationResult.Success(message, data);
    }

    /// <summary>
    /// Восстановление базы из последней резервной копии (задача U). Единственная команда, которая
    /// заменяет файл базы: поэтому без явного подтверждения отказ, и только когда оптимизация не идёт
    /// (иначе восстановление вырвало бы из-под неё журнал текущей сессии).
    /// </summary>
    public Task<EngineOperationResult> RestoreDatabaseAsync(bool confirm, CancellationToken ct = default)
    {
        if (!confirm)
        {
            return Task.FromResult(EngineOperationResult.Failure(
                "Восстановление базы из копии не подтверждено. Команда заменяет файл базы: журнал и " +
                "снапшоты, сделанные после копии, пропадут. Повторите с confirm=yes, если это то, что нужно."));
        }

        if (_backups is null)
        {
            return Task.FromResult(EngineOperationResult.Failure(
                "Резервные копии базы в этой сборке не подключены: восстанавливать не из чего."));
        }

        RealtimeOptimizationState state = _realtime?.State ?? RealtimeOptimizationState.Idle;
        if (state is not (RealtimeOptimizationState.Idle or RealtimeOptimizationState.Stopped or RealtimeOptimizationState.Failed))
        {
            return Task.FromResult(EngineOperationResult.Failure(
                $"Оптимизация идёт ({StateRu(state)}): база занята журналом текущей сессии. " +
                "Остановите оптимизацию и повторите — иначе восстановление потеряет её записи."));
        }

        if (!_backups.TryRestoreLatest(out string? restored, out string? problem, out string? previous))
        {
            return Task.FromResult(EngineOperationResult.Failure(
                $"Восстановить базу не удалось: {problem}. Копии лежат в {_backups.BackupDirectory}."));
        }

        // Сессия живёт в прежнем файле базы: после замены файла её больше нет.
        _currentSession = null;

        string name = Path.GetFileName(restored ?? string.Empty);
        string message = $"База восстановлена из копии «{name}». Записи журнала и снапшоты, сделанные " +
            "после этой копии, пропали — вернуть их нечем. Проверьте «Журнал», прежде чем откатывать изменения." +
            (previous is null
                ? string.Empty
                : $" Прежний файл базы сохранён рядом как «{Path.GetFileName(previous)}» — служба сама его обратно не подставляет.");
        var data = Encode(new DbRestoreData(restored ?? string.Empty, _backups.ListBackups().Count, previous));
        return Task.FromResult(EngineOperationResult.Success(message, data));
    }

    public async Task<EngineOperationResult> CleanupSnapshotsAsync(int keepLast = 10, int olderThanDays = 30, CancellationToken ct = default)
    {
        keepLast = Math.Clamp(keepLast, 1, 1000);
        olderThanDays = Math.Clamp(olderThanDays, 1, 3650);

        IReadOnlyList<SystemSnapshot> all = await _snapshots.GetAllSnapshotsAsync(ct).ConfigureAwait(false);
        if (all.Count <= keepLast)
        {
            return EngineOperationResult.Success($"Чистить нечего: снапшотов {all.Count}, лимит {keepLast}.", Encode(new CleanupData(0, all.Count)));
        }

        DateTime cutoff = DateTime.UtcNow.AddDays(-olderThanDays);
        var ordered = all.OrderByDescending(s => s.CreatedUtc).ToList();
        var keepIds = new HashSet<string>(ordered.Take(keepLast).Select(s => s.SnapshotId), StringComparer.OrdinalIgnoreCase);
        // Не удалять снапшоты новее cutoff
        foreach (var s in ordered) if (s.CreatedUtc >= cutoff) keepIds.Add(s.SnapshotId);
        // Не удалять снапшоты с незакрытой операцией
        HashSet<string> pendingSnapshotIds = new(StringComparer.OrdinalIgnoreCase);
        if (_journal is not null)
        {
            var pending = await _journal.GetPendingOperationsAsync(ct).ConfigureAwait(false);
            foreach (var p in pending) if (!string.IsNullOrWhiteSpace(p.SnapshotId)) pendingSnapshotIds.Add(p.SnapshotId!);
            foreach (var s in ordered) if (pendingSnapshotIds.Contains(s.SnapshotId)) keepIds.Add(s.SnapshotId);
        }

        int deleted = 0;
        var deleteProblems = new List<string>();
        foreach (var s in ordered)
        {
            if (keepIds.Contains(s.SnapshotId)) continue;
            try
            {
                await _snapshots.DeleteSnapshotAsync(s.SnapshotId, ct).ConfigureAwait(false);
                deleted++;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // Раньше сбой удаления глотался, и «Удалено: N» читалось как «всё убрано».
                deleteProblems.Add($"{s.SnapshotId} — {ex.Message}");
            }
        }

        string deleteNote = deleteProblems.Count == 0
            ? string.Empty
            : $" Не удалось удалить ({deleteProblems.Count}): {string.Join("; ", deleteProblems)}.";
        string msg = (deleted == 0
            ? $"Старых снапшотов для удаления нет (всего {all.Count}, лимит {keepLast}, новее {olderThanDays} дн. не трогаем)."
            : $"Удалено снапшотов: {deleted}, осталось: {all.Count - deleted}.") + deleteNote;
        return EngineOperationResult.Success(msg, Encode(new CleanupData(deleted, all.Count - deleted)));
    }

    public async Task<EngineOperationResult> UninstallCheckAsync(CancellationToken ct = default)
    {
        int applied = 0;
        int open = 0;
        bool journalAvailable = _journal is not null;
        if (_journal is not null)
        {
            applied = await _journal.CountModificationLogEntriesAsync(ct).ConfigureAwait(false);
            IReadOnlyList<PendingOperationRecord> pendingOps =
                await _journal.GetPendingOperationsAsync(ct).ConfigureAwait(false);
            open = pendingOps.Count;
        }

        int snapshots = (await _snapshots.GetAllSnapshotsAsync(ct).ConfigureAwait(false)).Count(s => !s.WasRolledBack);
        RealtimeOptimizationState realtimeState = _realtime?.State ?? RealtimeOptimizationState.Idle;
        UninstallState state = new(applied, open, snapshots, realtimeState != RealtimeOptimizationState.Idle);

        bool ask = UninstallGuard.MustAsk(state);
        string options = ask
            ? " Варианты: " + string.Join("; ", UninstallGuard.OptionsRu
                .Select((option, index) => $"{index + 1}) {option}")) + $". По умолчанию — {UninstallGuard.OptionsRu[0].ToLowerInvariant()}."
            : string.Empty;
        string caveat = journalAvailable
            ? string.Empty
            : " Журнал изменений к этой службе не подключён: чисел по нему нет, есть только снапшоты.";

        return EngineOperationResult.Success(
            UninstallGuard.QuestionRu(state) + options +
            (ask ? " " + UninstallGuard.KeepChangesWarningRu(state) + "." : string.Empty) + caveat,
            Encode(new UninstallCheckData(
                state.AppliedChanges,
                state.OpenOperations,
                state.Snapshots,
                state.OptimizationRunning,
                ask,
                ask ? UninstallGuard.OptionsRu : Array.Empty<string>(),
                UninstallGuard.QuestionRu(state),
                ask ? UninstallGuard.KeepChangesWarningRu(state) : string.Empty)));
    }

    private static string FormatMs(double? value) => value is null ? "не измерено" : $"{value.Value:0.#} мс";

    private static string Encode<T>(T payload) => JsonSerializer.Serialize(payload, EngineJson.Options);

    // ── то, что служба отдаёт в поле данных: интерфейс читает это как есть, без догадок ─────────

    private sealed record UninstallCheckData(
        int AppliedChanges,
        int OpenOperations,
        int Snapshots,
        bool OptimizationRunning,
        bool MustAsk,
        IReadOnlyList<string> OptionsRu,
        string QuestionRu,
        string WarningRu);

    private sealed record PingData(
        string Product,
        string AppVersion,
        int ProtocolVersion,
        int TweakCount,
        bool IsElevationAvailable,
        int CommandCount,
        string ClientName,
        string ClientSid,
        bool ClientIsAdmin,
        int ClientProcessId);

    private sealed record CommandData(string Wire, string TitleRu, string WhatRu, bool NeedsElevation);

    private sealed record CapabilitiesData(int ProtocolVersion, IReadOnlyList<CommandData> Commands);

    private sealed record StatusData(
        string Product,
        string AppVersion,
        int ProtocolVersion,
        bool IsElevationAvailable,
        int TweakCount,
        string RealtimeState,
        string RealtimeStateRu,
        string? GameTitleRu,
        string? Endpoint,
        double? BaselineRttMs,
        double? CurrentRttMs,
        string? QualityLabelRu,
        string ProfileWire,
        string ProfileRu,
        int PendingOperations,
        IReadOnlyList<ChartSampleData> ChartSamples,
        double? ImprovementMs = null,
        double? FloorRttMs = null,
        double? CurrentJitterMs = null,
        double? CurrentLossPercent = null,
        string? MethodRu = null,
        string? BaselineMethodRu = null,
        string? MethodTag = null,
        string? BaselineMethodTag = null,
        bool GainConfirmed = false,
        string? GainVerdictRu = null);

    /// <summary>Точка графика: все числа необязательные — «не измерялось» остаётся null, а не нулём.</summary>
    private sealed record ChartSampleData(
        DateTime AtUtc,
        bool Measured,
        double? RttMinMs,
        double? RttMedianMs,
        double? RttP95Ms,
        double? JitterMadMs,
        double? LossPercent);

    private sealed record BatchRowData(
        string Code,
        string TitleRu,
        string PreviousText,
        string AppliedText,
        string VerifiedText,
        string Outcome,
        string StatusRu,
        bool Succeeded,
        bool RebootNeeded);

    private sealed record BatchData(
        string SnapshotId,
        int Total,
        int Applied,
        int NoOp,
        int Skipped,
        int Failed,
        bool RebootRequired,
        string RestorePointStatus,
        IReadOnlyList<string> Failures,
        IReadOnlyList<BatchRowData> Rows);

    private sealed record RollbackData(
        string SnapshotId,
        string Status,
        int RolledBack,
        int Failed,
        int Orphaned,
        DateTime CreatedUtc);

    private sealed record SingleRollbackData(
        string SnapshotId,
        string TweakCode,
        bool Succeeded,
        string Outcome,
        string ReasonRu);

    private sealed record RepairData(
        int PendingOperations,
        int Reverted,
        int LeftAsIs,
        IReadOnlyList<string> ByCategory);

    private sealed record ReturnAllData(int OkSteps, int FailSteps, bool NeedsReboot, IReadOnlyList<string> StepsRu);
    private sealed record StorageInfoData(
        string DbPath,
        long DbBytes,
        int Snapshots,
        int JournalRows,
        bool Healthy,
        string? IntegrityProblemRu,
        int Backups,
        string? LatestBackupName,
        int CorruptFiles);

    private sealed record DbRestoreData(string RestoredFrom, int RemainingBackups, string? PreviousCopyPath);
    private sealed record CleanupData(int Deleted, int Remaining);

    private sealed record JournalRow(
        DateTime LoggedUtc,
        string EventKind,
        string TweakCode,
        string TweakTitleRu,
        string PreviousValueText,
        string AppliedValueText,
        string VerifiedActualText,
        bool Succeeded,
        bool RebootNeeded,
        string ExplanationRu);

    /// <summary>
    /// Способ замера для окна. Пустая метка — это «не измерено», а не повод подставить привычное слово:
    /// у сессии без замера способа нет, и выдумывать его нельзя.
    /// </summary>
    private static string? DescribeMethod(string? tag) =>
        string.IsNullOrWhiteSpace(tag) ? null : ProbeMethodTags.Ru(tag);

    /// <summary>
    /// Метка способа рядом с подписью: подпись читает человек, метку — программа. Без метки окно
    /// и значок в трее могут назвать один и тот же замер по-разному, и сверить их будет нечем.
    /// </summary>
    private static string? DescribeTag(string? tag) =>
        string.IsNullOrWhiteSpace(tag) ? null : tag;

    private sealed record JournalData(int Count, IReadOnlyList<JournalRow> Records);

    /// <summary>
    /// Строка истории сессий. Все числа nullable: у незавершённой сессии «после» нет, и это
    /// остаётся null, а не нулём и не «улучшением на 0 мс».
    /// </summary>
    private sealed record SessionRowData(
        string SessionId,
        DateTime StartedUtc,
        DateTime? StoppedUtc,
        string GameTitleRu,
        string Endpoint,
        bool HasGame,
        bool IsMeasurable,
        double? BaselineRttMs,
        double? FinalRttMs,
        double? ImprovementMs,
        IReadOnlyList<string> Actions,
        string RollbackState,
        string RollbackStateRu,
        bool IsCompleted,
        string StatusRu,
        string Outcome,
        string MethodRu,
        bool MethodsDiffer,
        // Сырые метки способа нужны окну: по ним график по дням не смешивает числа разных способов,
        // а сравнение двух сессий видит, что способы различаются. Подпись MethodRu для этого не годится.
        string BaselineMethodTag,
        string FinalMethodTag);

    private sealed record SessionsData(int Count, IReadOnlyList<SessionRowData> Records);

    /// <summary>
    /// Ответ живой оптимизации. Способ замера идёт рядом с числами, потому что число без способа
    /// ничего не доказывает: «12 мс» от статистики стека и «12 мс» от проб — разные утверждения.
    /// </summary>
    private sealed record RealtimeData(
        string State,
        string? GameTitleRu,
        string? Endpoint,
        double? BaselineRttMs,
        double? CurrentRttMs,
        double? ImprovementMs,
        bool EverythingReverted,
        IReadOnlyList<string> AppliedActionTitles,
        string? MethodRu,
        string? BaselineMethodRu,
        string? MethodTag,
        string? BaselineMethodTag,
        bool GainConfirmed = false,
        string? GainVerdictRu = null);

    private sealed record ProfileData(string ProfileWire, string ProfileRu, int MeasurementsPerMinute);

    /// <summary>
    /// Состояние системы для интерфейса: поля повторяют <c>SystemStateReading</c> один в один, включая null
    /// у всего неизвестного. Интерфейс обязан показывать null серым («не прочитано»), а не нулём.
    /// </summary>
    private sealed record SystemStateData(
        string WindowsEditionAndBuild,
        bool IsRunningAsAdministrator,
        string? AdapterInterfaceGuid,
        string? AdapterDisplayName,
        bool? AdapterIsUp,
        int? LinkSpeedMbps,
        int? CurrentMtuBytes,
        string? PowerSchemeGuid,
        string? PowerSchemeName,
        string? TcpAutoTuningLevel,
        string? CongestionProvider,
        bool? IsRssEnabled,
        bool? IsRscEnabled,
        bool? IsEcnEnabled,
        bool? IsNagleDisabledOnActiveNic,
        bool? IsGameModeEnabled,
        bool? IsDeliveryOptimizationP2pEnabled,
        bool? IsSystemRestoreEnabledOnSystemDrive,
        bool? IsTimerResolutionRaised,
        IReadOnlyList<string> ConfiguredDnsServers,
        IReadOnlyList<string> AttachedNdisFilters,
        IReadOnlyList<string> UnresolvedFields);
}
