using PingForge.Core.Abstractions;
using PingForge.Core.Models;
using PingForge.Orchestration.Realtime;
using PingForge.Service;
using PingForge.Service.Protocol;
using Xunit;

namespace PingForge.Tests;

/// <summary>
/// Оптимизация без игры: человек нажал «Оптимизировать соединение», игры не нашлось — и сеть всё равно
/// становится лучше для всего интернета.
///
/// Правила, которые держатся этими тестами:
///   • отказ «игра не найдена» больше не тупик: включается общий набор сетевых настроек;
///   • набор меняется только по кнопке и всегда со снапшотом — «Остановить» возвращает как было;
///   • маршрут и приоритет пакетов не применяются: они ставятся на адрес сервера игры, а его нет;
///   • если настроек нет вовсе — честный отказ, а не «включено».
/// </summary>
public class GeneralNetworkModeTests
{
    [Fact]
    public async Task Без_игры_включается_общий_набор_для_всей_сети()
    {
        var coordinator = new RecordingCoordinator();
        LiveEngineOperations operations = Build(coordinator);

        EngineOperationResult started = await operations.SetRealtimeAsync(true);

        Assert.True(started.Ok);
        Assert.Contains("всей сети", started.MessageRu, StringComparison.Ordinal);
        Assert.Contains("Остановить", started.MessageRu, StringComparison.Ordinal);

        // Набор именно тот, что применяется кнопкой в «Твиках», и без точки восстановления:
        // кнопка уже нажата человеком, а снапшот всё равно создаётся.
        CoordinatorCall call = Assert.Single(coordinator.Calls);
        Assert.Equal(TweakProfilePreset.LowLatencyGaming, call.Preset);
        Assert.False(call.RestorePoint);
        Assert.Equal(2, call.Codes.Count);
    }

    [Fact]
    public async Task Общий_режим_виден_окну_и_снимается_кнопкой()
    {
        var coordinator = new RecordingCoordinator();
        var snapshots = new SnapshotStore();
        LiveEngineOperations operations = Build(coordinator, snapshots);

        await operations.SetRealtimeAsync(true);

        // Опрос состояния не должен «останавливать» общий режим: окно спрашивает его каждые пару секунд.
        EngineOperationResult status = await operations.StatusAsync();
        Assert.Contains("general", status.DataJson ?? string.Empty, StringComparison.Ordinal);

        EngineOperationResult stopped = await operations.SetRealtimeAsync(false);

        Assert.True(stopped.Ok);
        Assert.Contains("Общий режим остановлен", stopped.MessageRu, StringComparison.Ordinal);
        Assert.Equal("снапшот-общий", snapshots.LastRollbackId);

        // После остановки состояние снова обычное: окно не должно думать, что режим ещё идёт.
        EngineOperationResult after = await operations.StatusAsync();
        Assert.DoesNotContain("\"realtimeState\":\"general\"", after.DataJson ?? string.Empty, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Пустой_каталог_даёт_честный_отказ_а_не_включено()
    {
        LiveEngineOperations operations = Build(new RecordingCoordinator(), tweakCount: 0);

        EngineOperationResult started = await operations.SetRealtimeAsync(true);

        Assert.False(started.Ok);
        Assert.Contains("общий набор пуст", started.MessageRu, StringComparison.Ordinal);
        Assert.Contains("ошибка каталога", started.MessageRu, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Что_не_применилось_названо_с_причиной()
    {
        // На машине с другим драйвером часть набора не применяется: netsh отклоняет команду,
        // свойство сетевой карты не поддерживается. Раньше окно говорило только «изменено N»,
        // и человек не знал, что два пункта из семнадцати не встали. Число и причины обязаны
        // быть в ответе, а не только в журнале службы.
        LiveEngineOperations operations = Build(new RecordingCoordinator(failSecond: true));

        EngineOperationResult started = await operations.SetRealtimeAsync(true);

        Assert.True(started.Ok);
        Assert.Contains("изменено настроек 1", started.MessageRu, StringComparison.Ordinal);
        Assert.Contains("Не применилось: 1", started.MessageRu, StringComparison.Ordinal);
        Assert.Contains("T1: драйвер не сообщает свойство", started.MessageRu, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Уже_стоявшая_настройка_не_считается_неприменившейся()
    {
        // «Уже был таким» — не отказ: пугать человека числом «не применилось» там, где всё и так
        // в порядке, значит обесценить это слово. В счёт идут только отказы и неподдержанное.
        LiveEngineOperations operations = Build(new RecordingCoordinator(noOpSecond: true));

        EngineOperationResult started = await operations.SetRealtimeAsync(true);

        Assert.True(started.Ok);
        Assert.DoesNotContain("Не применилось", started.MessageRu, StringComparison.Ordinal);
    }

    // ── сборка службы с двойниками ──────────────────────────────────────────────────────────────

    private static LiveEngineOperations Build(
        ITweakCoordinator coordinator,
        SnapshotStore? snapshots = null,
        int tweakCount = 2)
    {
        var tweaks = Enumerable.Range(0, tweakCount).Select(i => new FakeTweak($"T{i}")).Cast<ITweak>().ToList();
        var catalog = new FakeTweakCatalog(tweaks);

        // Настоящий движок оптимизации: игры нет — значит, он честно не находит потоков, и слово
        // «общий режим» получает служба, а не тест.
        var optimizer = new RealtimeOptimizer(
            new EmptyWatcher(),
            new SilentMeasurement(),
            new QuietActions());

        return new LiveEngineOperations(
            catalog,
            snapshots ?? new SnapshotStore(),
            coordinator,
            isElevationAvailable: true,
            realtime: optimizer);
    }

    private sealed record CoordinatorCall(string Title, TweakProfilePreset Preset, List<string> Codes, bool RestorePoint);

    private sealed class RecordingCoordinator : ITweakCoordinator
    {
        private readonly bool _failSecond;
        private readonly bool _noOpSecond;

        /// <param name="failSecond">Вторая настройка не применилась: так отвечает драйвер, которому свойство незнакомо.</param>
        /// <param name="noOpSecond">Вторая настройка уже стояла такой: это не отказ и в «не применилось» не идёт.</param>
        public RecordingCoordinator(bool failSecond = false, bool noOpSecond = false)
        {
            _failSecond = failSecond;
            _noOpSecond = noOpSecond;
        }

        public List<CoordinatorCall> Calls { get; } = [];

        public Task<TweakBatchReport> ExecuteBatchAsync(
            string batchTitle,
            TweakProfilePreset preset,
            IReadOnlyList<ITweak> selectedTweaks,
            bool requestWindowsRestorePoint,
            CancellationToken ct = default)
        {
            Calls.Add(new CoordinatorCall(batchTitle, preset, selectedTweaks.Select(t => t.Id).ToList(), requestWindowsRestorePoint));

            List<TweakOperationResult> results = selectedTweaks
                .Select((tweak, index) =>
                {
                    TweakOutcome outcome = (index, _failSecond, _noOpSecond) switch
                    {
                        (1, true, _) => TweakOutcome.Failed,
                        (1, _, true) => TweakOutcome.SkippedNoOp,
                        _ => TweakOutcome.VerifiedEffective,
                    };

                    string? reasonRu = outcome == TweakOutcome.Failed ? "драйвер не сообщает свойство" : null;

                    return new TweakOperationResult(
                        tweak.Id,
                        tweak.Descriptor.TitleRu,
                        tweak.Descriptor.ResourceLocator,
                        outcome,
                        "0",
                        "1",
                        "1",
                        reasonRu,
                        false,
                        DateTime.UtcNow);
                })
                .ToList();

            var snapshot = new SystemSnapshot(
                "снапшот-общий",
                DateTime.UtcNow,
                batchTitle,
                preset,
                OsRestorePointCreated: false,
                PayloadSha256: "00",
                WasRolledBack: false,
                RolledBackUtc: null,
                Entries: []);

            return Task.FromResult(new TweakBatchReport(
                snapshot,
                RestorePointResultKind.NotRequested,
                "Точка восстановления не запрашивалась.",
                results,
                AppliedCount: results.Count(result => result.CountsAsApplied),
                NoOpCount: results.Count(result => result.Outcome == TweakOutcome.SkippedNoOp),
                SkippedCount: results.Count(result => result.IsNoChange && result.Outcome != TweakOutcome.SkippedNoOp),
                FailedCount: results.Count(result => result.Outcome == TweakOutcome.Failed),
                RebootRequired: false));
        }

        public Task<int> RecoverInterruptedOperationsAsync(CancellationToken ct = default) => Task.FromResult(0);
    }

    private sealed class SnapshotStore : ISnapshotService
    {
        public string? LastRollbackId { get; private set; }

        public Task<(SystemSnapshot Snapshot, RestorePointResultKind RestorePointStatus, string RestorePointMessageRu)> CreateSnapshotAsync(
            string label, TweakProfilePreset preset, IReadOnlyList<ITweak> tweaks, bool requestWindowsRestorePoint, CancellationToken ct = default) =>
            throw new NotSupportedException("Снапшот создаёт координатор, а не служба снимков.");

        public Task<SnapshotRollbackReport> RollbackSnapshotAsync(string snapshotId, CancellationToken ct = default)
        {
            LastRollbackId = snapshotId;
            return Task.FromResult(new SnapshotRollbackReport(
                snapshotId,
                SnapshotRollbackStatus.FullyRolledBack,
                [],
                [],
                "Прежние настройки возвращены."));
        }

        public Task<IReadOnlyList<SystemSnapshot>> GetAllSnapshotsAsync(CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<SystemSnapshot>>(
            [
                new SystemSnapshot(
                    "снапшот-общий",
                    DateTime.UtcNow,
                    "Общая оптимизация сети (игра не запущена)",
                    TweakProfilePreset.LowLatencyGaming,
                    OsRestorePointCreated: false,
                    PayloadSha256: "00",
                    WasRolledBack: false,
                    RolledBackUtc: null,
                    Entries: []),
            ]);
    }

    private sealed class EmptyWatcher : IGameFlowReporter
    {
        public Task<IReadOnlyList<GameFlowInfo>> FindActiveGameFlowsAsync(CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<GameFlowInfo>>([]);

        public Task<(IReadOnlyList<GameFlowInfo> Flows, string? NoGameReasonRu)> FindGameFlowsWithReasonAsync(
            CancellationToken ct = default) =>
            Task.FromResult<(IReadOnlyList<GameFlowInfo>, string?)>(([], null));
    }

    private sealed class SilentMeasurement : IRealtimeMeasurementSource
    {
        public Task<PathMeasurement> MeasurePathAsync(string endpoint, int port, CancellationToken ct = default) =>
            Task.FromResult(PathMeasurement.Unmeasurable("Замера нет: игры нет."));
    }

    private sealed class QuietActions : IOptimizationActionRunner
    {
        public Task<OptimizationActionOutcome> ApplyAsync(OptimizationActionDescriptor action, CancellationToken ct = default) =>
            Task.FromResult(OptimizationActionOutcome.Ok("применено"));

        public Task<OptimizationActionOutcome> RevertAsync(OptimizationActionDescriptor action, CancellationToken ct = default) =>
            Task.FromResult(OptimizationActionOutcome.Ok("снято"));
    }
}
