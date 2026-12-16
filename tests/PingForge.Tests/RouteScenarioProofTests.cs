using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using PingForge.Core.Models;
using PingForge.Routing;
using Xunit;

namespace PingForge.Tests;

/// <summary>
/// Выбор маршрута: настоящий код против независимого расчёта.
///
/// Сценарии лежат в docs/route-scenarios.json, ожидания в них посчитаны заново написанной
/// реализацией формулы на Python (tools/route_oracle.py). Здесь тот же набор прогоняется через
/// настоящие RouteScorer и RouteSelector. Совпало — значит, программа действительно выбирает
/// тот маршрут, который обещает документация; разошлось — это находка, а не мелочь, потому что
/// от выбора маршрута зависит, станет ли пинг меньше.
///
/// Почему не «проверить формулу той же формулой»: ошибка в ней подтвердила бы себя.
/// </summary>
public sealed class RouteScenarioProofTests
{
    private static string RepoRoot()
    {
        var starts = new[]
        {
            AppContext.BaseDirectory,
            System.Environment.GetEnvironmentVariable("GITHUB_WORKSPACE"),
            Directory.GetCurrentDirectory(),
        };
        foreach (string? start in starts)
        {
            if (string.IsNullOrEmpty(start) || !Directory.Exists(start)) continue;
            for (string? dir = start; !string.IsNullOrEmpty(dir); dir = Path.GetDirectoryName(dir))
            {
                if (File.Exists(Path.Combine(dir, "docs", "route-scenarios.json")) &&
                    File.Exists(Path.Combine(dir, "tools", "route_oracle.py")))
                {
                    return dir;
                }
                if (Path.GetPathRoot(dir) == dir) break;
            }
        }
        throw new Xunit.Sdk.XunitException(
            $"не нашёл корень репозитория со сценариями маршрутов, начав с {AppContext.BaseDirectory}");
    }

    private static (JsonElement Root, string Examples) Load()
    {
        string root = RepoRoot();
        string path = Path.Combine(root, "docs", "route-scenarios.json");
        string examplesPath = Path.Combine(root, "docs", "ПРИМЕРЫ-МАРШРУТОВ.md");
        using var document = JsonDocument.Parse(File.ReadAllText(path));
        string examples = File.Exists(examplesPath) ? File.ReadAllText(examplesPath) : string.Empty;
        return (document.RootElement.Clone(), examples);
    }

    private static RouteCandidate Candidate(JsonElement candidate)
    {
        bool measurable = !candidate.TryGetProperty("measurable", out JsonElement measured) || measured.GetBoolean();
        ProbeStatistics probe = measurable
            ? ProbeFactory.Measurable(
                rttAvg: candidate.GetProperty("rttMs").GetDouble(),
                jitter: candidate.TryGetProperty("jitterMs", out JsonElement jitter) ? jitter.GetDouble() : (double?)null,
                loss: candidate.TryGetProperty("lossPercent", out JsonElement loss) ? loss.GetDouble() : (double?)null,
                hopCount: candidate.TryGetProperty("hops", out JsonElement hops) ? hops.GetInt32() : 1)
            : ProbeFactory.Unmeasurable();

        bool isRelay = candidate.TryGetProperty("relay", out JsonElement relay) && relay.GetBoolean();
        return new RouteCandidate(
            candidate.GetProperty("pathId").GetString()!,
            candidate.GetProperty("nameRu").GetString()!,
            isRelay,
            candidate.TryGetProperty("relayNodeId", out JsonElement nodeId) ? nodeId.GetString() : null,
            probe);
    }

    private static (RouteSelectionResult Result, List<RouteCandidate> Candidates, Dictionary<string, RelayNodeHealth> Health)
        Run(JsonElement scenario)
    {
        var candidates = new List<RouteCandidate>();
        var health = new Dictionary<string, RelayNodeHealth>(StringComparer.Ordinal);

        foreach (JsonElement raw in scenario.GetProperty("candidates").EnumerateArray())
        {
            RouteCandidate candidate = Candidate(raw);
            candidates.Add(candidate);
            if (candidate.IsRelay && candidate.RelayNodeId is not null)
            {
                health[candidate.RelayNodeId] = new RelayNodeHealth(
                    raw.GetProperty("rttMs").GetDouble(),
                    raw.TryGetProperty("jitterMs", out JsonElement jitter) ? jitter.GetDouble() : 0,
                    raw.TryGetProperty("lossPercent", out JsonElement loss) ? loss.GetDouble() : 0,
                    raw.TryGetProperty("loadPercent", out JsonElement load) ? load.GetDouble() : 0);
            }
        }

        var mode = System.Enum.Parse<RoutingMode>(scenario.GetProperty("mode").GetString()!);
        double maxExtra = scenario.TryGetProperty("maxAcceptedExtraTrafficPercent", out JsonElement extra)
            ? extra.GetDouble()
            : 0;

        var input = new RouteSelectionInput(candidates, mode, maxExtra);
        return (new RouteSelector().Select(input, health), candidates, health);
    }

    [Fact]
    public void Каждый_сценарий_маршрута_совпадает_с_независимым_расчётом()
    {
        (JsonElement root, _) = Load();
        var scenarios = root.GetProperty("scenarios").EnumerateArray().ToList();
        Assert.True(scenarios.Count >= 10, $"сценариев {scenarios.Count}, ожидалось не меньше 10");

        var problems = new List<string>();
        foreach (JsonElement scenario in scenarios)
        {
            string id = scenario.GetProperty("id").GetString()!;
            JsonElement expected = scenario.GetProperty("expected");
            (RouteSelectionResult result, _, _) = Run(scenario);

            bool expectedHasRoute = expected.GetProperty("hasRoute").GetBoolean();
            if (result.HasUsableRoute != expectedHasRoute)
            {
                problems.Add($"{id}: hasRoute {expectedHasRoute} ≠ {result.HasUsableRoute}");
            }

            string? expectedSelected = expected.GetProperty("selectedPathId").ValueKind == JsonValueKind.Null
                ? null
                : expected.GetProperty("selectedPathId").GetString();
            if (!string.Equals(expectedSelected, result.SelectedPathId, StringComparison.Ordinal))
            {
                problems.Add($"{id}: выбран {expectedSelected ?? "нет маршрута"}, а код даёт {result.SelectedPathId ?? "нет маршрута"}");
            }

            foreach (JsonProperty score in expected.GetProperty("scores").EnumerateObject())
            {
                RouteScoreResult actual = result.Scores.Single(s => s.PathId == score.Name);
                if (score.Value.ValueKind == JsonValueKind.Null)
                {
                    if (actual.IsEligible)
                    {
                        problems.Add($"{id}/{score.Name}: расчёт считает маршрут непригодным, а код допустил его к сравнению");
                    }
                    continue;
                }

                if (!actual.IsEligible)
                {
                    problems.Add($"{id}/{score.Name}: код отбросил маршрут, который расчёт считает пригодным");
                    continue;
                }

                if (Math.Abs(actual.Score - score.Value.GetDouble()) > 0.01)
                {
                    problems.Add($"{id}/{score.Name}: балл {actual.Score} против расчётного {score.Value.GetDouble()}");
                }
            }
        }

        Assert.True(problems.Count == 0, "расхождения с независимым расчётом: " + string.Join("; ", problems));
    }

    [Fact]
    public void У_каждого_сценария_есть_объяснение_и_пример_в_документе()
    {
        (JsonElement root, string examples) = Load();
        var problems = new List<string>();

        foreach (JsonElement scenario in root.GetProperty("scenarios").EnumerateArray())
        {
            string id = scenario.GetProperty("id").GetString()!;
            JsonElement expected = scenario.GetProperty("expected");

            if (string.IsNullOrWhiteSpace(expected.GetProperty("whyRu").GetString()))
                problems.Add($"{id}: нет объяснения, почему маршрут выбран");
            if (string.IsNullOrWhiteSpace(scenario.GetProperty("whyRu").GetString()))
                problems.Add($"{id}: нет описания, зачем этот сценарий нужен");

            string title = scenario.GetProperty("titleRu").GetString()!;
            if (!examples.Contains(title, StringComparison.Ordinal))
                problems.Add($"{id}: сценария нет в docs/ПРИМЕРЫ-МАРШРУТОВ.md");

            string? selected = expected.GetProperty("selectedPathId").ValueKind == JsonValueKind.Null
                ? null
                : expected.GetProperty("selectedPathId").GetString();
            string shown = selected ?? "нет маршрута";
            if (!examples.Contains(shown, StringComparison.Ordinal))
                problems.Add($"{id}: в примерах не назван выбранный маршрут {shown}");
        }

        Assert.True(problems.Count == 0, string.Join("; ", problems));
    }

    [Fact]
    public void Веса_и_пороги_в_коде_совпадают_с_каталогом()
    {
        string root = RepoRoot();
        using var document = JsonDocument.Parse(File.ReadAllText(Path.Combine(root, "docs", "catalog.json")));
        JsonElement routing = document.RootElement.GetProperty("routing");
        JsonElement weights = routing.GetProperty("weights");
        JsonElement thresholds = routing.GetProperty("thresholds");

        RouteScoreWeights actualWeights = RouteScoreWeights.Default;
        var actualThresholds = new RouteEligibilityThresholds();

        // Веса в каталоге — те, что видит пользователь в настройках. Если код посчитает иначе,
        // объяснение балла разойдётся с тем, что человек прочитал в документации.
        Assert.Equal(weights.GetProperty("perRttMs").GetDouble(), actualWeights.PerRttMs, 6);
        Assert.Equal(weights.GetProperty("perJitterMs").GetDouble(), actualWeights.PerJitterMs, 6);
        Assert.Equal(weights.GetProperty("perLossPercentSquared").GetDouble(), actualWeights.PerLossPercentSquared, 6);
        Assert.Equal(weights.GetProperty("perHop").GetDouble(), actualWeights.PerHop, 6);
        Assert.Equal(weights.GetProperty("perNodeLoadOver50").GetDouble(), actualWeights.PerNodeLoadPercentOver50, 6);
        Assert.Equal(weights.GetProperty("perExtraTrafficPercent").GetDouble(), actualWeights.PerExtraTrafficPercent, 6);

        Assert.Equal(thresholds.GetProperty("maxRttMs").GetDouble(), actualThresholds.MaxRttMs, 6);
        Assert.Equal(thresholds.GetProperty("maxJitterMs").GetDouble(), actualThresholds.MaxJitterMs, 6);
        Assert.Equal(thresholds.GetProperty("maxLossPercent").GetDouble(), actualThresholds.MaxLossPercent, 6);
    }
}
