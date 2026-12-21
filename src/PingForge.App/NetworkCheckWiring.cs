using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;
using PingForge.Analysis;
using PingForge.App.ViewModels;
using PingForge.Core.Abstractions;
using Microsoft.Win32;
using PingForge.Core.Models;
using PingForge.Core.Statistics;
using PingForge.Network.Windows;
using PingForge.Probing;
using PingForge.Tweaks.Windows;

namespace PingForge.App;

/// <summary>
/// Живая сборка «Проверить сеть» (задача G): те же измерения, что уже живут в проекте, —
/// DF-MTU (<see cref="DfMtuDiscoveryService"/>), бенчмарк DNS (<see cref="DnsResolverBenchmarker"/>),
/// трассировка первых хопов (<see cref="HopTracerouteEngine"/>), чтение окружения
/// (<see cref="SystemNetworkContextReader"/>) и netsh только на чтение.
///
/// Правила честности здесь:
///   • прогон идёт только по кнопке и ничего не меняет — все вызванные вещи читают и меряют;
///   • каждый пункт защищён отдельно: упал один замер — пункт честно «проверить нельзя»,
///     а не весь отчёт и не молчаливое «всё хорошо»;
///   • буферблоат нагружает канал только после согласия человека (его спрашивает модель окна);
///     здесь метод уже вызван по согласию и просто меряет.
/// </summary>
internal static class NetworkCheckWiring
{
    /// <summary>Собрать проверку сети с настоящими транспортами Windows.</summary>
    public static INetworkSelfCheck Build(
        WindowsTweakPlatform platform,
        EngineClient engine,
        Func<string?> currentEndpoint,
        bool runsAsAdministrator) =>
        new LiveNetworkSelfCheck(platform.Command, engine, currentEndpoint, runsAsAdministrator);

    private sealed class LiveNetworkSelfCheck(
        ICommandPort command,
        EngineClient engine,
        Func<string?> currentEndpoint,
        bool runsAsAdministrator) : INetworkSelfCheck
    {
        /// <summary>Публичный якорь замеров, когда игрового сервера нет: Cloudflare anycast.</summary>
        private static readonly IPAddress Anchor = IPAddress.Parse("1.1.1.1");

        public async Task<NetworkSelfCheckReport> RunAsync(CancellationToken ct = default)
        {
            NetworkContextSnapshot context = await new SystemNetworkContextReader().ReadAsync(ct).ConfigureAwait(false);
            AdapterInventoryItem? active = context.ActiveAdapterName is { } name
                ? context.Adapters.FirstOrDefault(a => string.Equals(a.Name, name, StringComparison.Ordinal))
                : null;

            var items = new List<NetworkCheckItemResult>
            {
                await GuardedAsync(NetworkCheckItemKind.Mtu, "MTU и фрагментация", () => CheckMtuAsync(context, ct), ct).ConfigureAwait(false),
                await GuardedAsync(NetworkCheckItemKind.Dns, "DNS", () => CheckDnsAsync(context, ct), ct).ConfigureAwait(false),
                await GuardedAsync(NetworkCheckItemKind.DoubleNat, "Двойной NAT", () => CheckDoubleNatAsync(active, ct), ct).ConfigureAwait(false),
                await GuardedAsync(NetworkCheckItemKind.Wifi, "Шум Wi-Fi и каналы", () => CheckWifiAsync(active, ct), ct).ConfigureAwait(false),
                await GuardedAsync(NetworkCheckItemKind.BackgroundDownloads, "Фоновые загрузки", () => CheckBackgroundAsync(active, ct), ct).ConfigureAwait(false),
                await GuardedAsync(NetworkCheckItemKind.RightsAndService, "Права и служба", () => CheckRightsAsync(ct), ct).ConfigureAwait(false),
                await GuardedAsync(NetworkCheckItemKind.SmallWrites, "Стек: мелкие отправки подряд", () => CheckSmallWritesAsync(ct), ct).ConfigureAwait(false),
                await GuardedAsync(NetworkCheckItemKind.GamePing, "Пинг до сервера игры", () => CheckGamePingAsync(ct), ct).ConfigureAwait(false),
            };

            return new NetworkSelfCheckReport(items);
        }

        public async Task<NetworkCheckItemResult> RunBufferbloatAsync(CancellationToken ct = default)
        {
            var tester = new BufferbloatLoadTester(new SystemNetIcmpProbe(), new HttpDownloadLoadSource());
            BufferbloatResult result = await tester.MeasureAsync(Anchor, ct).ConfigureAwait(false);
            return NetworkCheckEvaluators.EvaluateBufferbloat(result);
        }

        /// <summary>
        /// Две мелкие отправки подряд по одному TCP-соединению и ответ на каждую. Это единственный
        /// замер, на котором видно работу Нейгла и задержанных подтверждений: в рукопожатии их нет.
        ///
        /// Идём обычным HTTP на публичный адрес: игровой сервер эхом не отвечает, а мерить надо там,
        /// где ответ на каждую отправку вообще существует. Адрес называется в самом пункте, чтобы
        /// число нельзя было прочитать не про тот замер.
        /// </summary>
        private static async Task<NetworkCheckItemResult> CheckSmallWritesAsync(CancellationToken ct)
        {
            const string host = "example.com";
            const int port = 80;

            (List<double> samples, string? failureRu) =
                await MeasurePipelinedExchangeAsync(host, port, exchanges: 15, ct).ConfigureAwait(false);

            // Состояние записи читается в момент замера, а не берётся из настроек программы: сравнение
            // «до/после» имеет смысл только тогда, когда известно, что именно изменилось между замерами.
            (bool? nagleOff, string stateRu) = ReadNagleState();

            var store = new SessionBaselineStore(SessionBaselineStore.SmallWritesPath);
            SessionBaseline? earlier = store.Load();

            GainVerdict? gain = null;
            string? conditionRu = null;

            // Сравниваем только законную пару: тот же адрес, в прошлый раз настройки не стояли, сейчас
            // стоят, и в обоих замерах хватает откликов. Всё остальное — не сравнение, а два разных дня.
            if (nagleOff is true
                && earlier is { NagleOff: false }
                && earlier.SameTarget(host, port)
                && earlier.SamplesMs.Count >= GainVerdict.MinimumSamples
                && samples.Count >= GainVerdict.MinimumSamples)
            {
                gain = GainVerdict.Evaluate(earlier.SamplesMs, samples);
                conditionRu =
                    $"прошлый замер {earlier.MeasuredAt.ToLocalTime():dd.MM.yyyy HH:mm} шёл без этих настроек, " +
                    $"сейчас — с ними ({stateRu})";
            }

            if (nagleOff is not null && samples.Count > 0)
            {
                // Базой становится каждый состоявшийся замер: и «без настроек» (с ним потом сравнивать),
                // и «с настройками» (иначе один и тот же выигрыш считался бы при каждом запуске).
                store.Save(new SessionBaseline(host, port, nagleOff.Value, DateTimeOffset.UtcNow, samples));
            }

            return NetworkCheckEvaluators.EvaluateSmallWrites(
                samples,
                $"{host}:{port}",
                gain,
                conditionRu,
                settingsOff: nagleOff,
                settingsRu: stateRu,
                failureRu: failureRu);
        }

        /// <summary>
        /// Задержка до адреса выбранной игры — тот пинг, о котором человек и спрашивает.
        ///
        /// Способ замера называется прямо: ICMP-эхо по адресу сервера. Это не игровой поток: живой поток
        /// видит служба (у окна нет прав на статистику соединений), поэтому здесь эхо. Если сервер эхо
        /// не пускает, пункт говорит это причиной, а не показывает ноль и не зеленеет.
        /// </summary>
        private async Task<NetworkCheckItemResult> CheckGamePingAsync(CancellationToken ct)
        {
            string? endpoint = currentEndpoint();
            IPAddress? server = ParseEndpoint(endpoint);
            if (server is null)
            {
                return NetworkCheckEvaluators.EvaluateGamePing(
                    [],
                    "сервера игры",
                    failureRu: "сервер игры не выбран — сравнивать нечего.");
            }

            (List<double> samples, string? failureRu) = await MeasureIcmpEchoAsync(server, exchanges: 15, ct).ConfigureAwait(false);
            if (failureRu is not null)
            {
                return NetworkCheckEvaluators.EvaluateGamePing(samples, server.ToString(), failureRu: failureRu);
            }

            (bool? nagleOff, string stateRu) = ReadNagleState();
            var store = new SessionBaselineStore(SessionBaselineStore.GamePingPath);
            SessionBaseline? earlier = store.Load();

            int port = endpoint is not null && endpoint.Contains(':')
                ? (int.TryParse(endpoint[(endpoint.LastIndexOf(':') + 1)..], out int parsedPort) ? parsedPort : 0)
                : 0;

            GainVerdict? gain = null;
            string? conditionRu = null;
            if (nagleOff is not null
                && earlier is { NagleOff: false }
                && earlier.SameTarget(server.ToString(), port)
                && earlier.SamplesMs.Count >= GainVerdict.MinimumSamples
                && samples.Count >= GainVerdict.MinimumSamples)
            {
                gain = GainVerdict.Evaluate(earlier.SamplesMs, samples);
                conditionRu =
                    $"прошлый замер {earlier.MeasuredAt.ToLocalTime():dd.MM.yyyy HH:mm} шёл без этих настроек, " +
                    $"сейчас — с ними ({stateRu})";
            }

            if (nagleOff is not null && samples.Count > 0)
            {
                store.Save(new SessionBaseline(server.ToString(), port, nagleOff.Value, DateTimeOffset.UtcNow, samples));
            }

            return NetworkCheckEvaluators.EvaluateGamePing(
                samples, server.ToString(), gain, conditionRu, settingsOff: nagleOff, settingsRu: stateRu);
        }

        /// <summary>
        /// Столько эхо-запросов и с таким сроком, чтобы замер не тянулся дольше нескольких секунд:
        /// проверка — не инструмент нагрузочного теста. Молчание сервера различается по причине:
        /// «не отвечает вовсе» и «сеть недостижима» — разные факты.
        /// </summary>
        private static async Task<(List<double> Samples, string? FailureRu)> MeasureIcmpEchoAsync(
            IPAddress target, int exchanges, CancellationToken ct)
        {
            var samples = new List<double>();
            int timeouts = 0;
            string? hardFailure = null;

            using var ping = new Ping();
            for (int i = 0; i < exchanges; i++)
            {
                ct.ThrowIfCancellationRequested();
                try
                {
                    // Ровно тот вызов, который умеет .NET: адрес и срок ожидания. Полезная нагрузка
                    // по умолчанию — 32 байта, как у обычного ping.exe.
                    PingReply reply = await ping.SendPingAsync(target, 700).ConfigureAwait(false);

                    switch (reply.Status)
                    {
                        case IPStatus.Success:
                            samples.Add(reply.RoundtripTime);
                            break;

                        case IPStatus.TimedOut:
                            timeouts++;
                            break;

                        case IPStatus.DestinationHostUnreachable or IPStatus.DestinationNetworkUnreachable
                            or IPStatus.DestinationPortUnreachable or IPStatus.DestinationUnreachable:
                            hardFailure = "адрес сервера недостижим по сети.";
                            break;

                        default:
                            timeouts++;
                            break;
                    }
                }
                catch (Exception)
                {
                    // Своими словами: проба не выполнена. Если так каждый раз — пункт скажет это фактом.
                    hardFailure ??= "эхо-запрос отправить не удалось.";
                }

                if (hardFailure is not null)
                {
                    break;
                }
            }

            if (samples.Count == 0)
            {
                return (samples, hardFailure ?? (timeouts > 0
                    ? "сервер не ответил ни на один эхо-запрос из " + exchanges + ": ICMP до него закрыт или он отвечает только на игровой протокол."
                    : null));
            }

            return (samples, hardFailure);
        }

        /// <summary>
        /// Стоит ли сейчас на активном интерфейсе отключение Нейгла — по тем же двум значениям, что пишет
        /// набор: `TcpAckFrequency=1` и `TCPNoDelay=1`. Читаем ключ интерфейса, через который идёт маршрут
        /// по умолчанию, а не первый попавшийся: значение на чужом интерфейсе ничего не значит.
        ///
        /// Не прочиталось — возвращаем «неизвестно»: тогда пункт не сравнивает и не сохраняет базу, потому
        /// что сравнение опиралось бы на догадку о состоянии настроек.
        /// </summary>
        private static (bool? NagleOff, string StateRu) ReadNagleState()
        {
            try
            {
                NetworkInterface? active = NetworkInterface.GetAllNetworkInterfaces()
                    .FirstOrDefault(nic =>
                        nic.OperationalStatus == OperationalStatus.Up
                        && nic.NetworkInterfaceType != NetworkInterfaceType.Loopback
                        && !TweakPlatformIsVirtual(nic)
                        && nic.GetIPProperties().GatewayAddresses.Any(gateway =>
                            gateway.Address.AddressFamily == AddressFamily.InterNetwork));

                if (active is null)
                {
                    return (null, "активный интерфейс не найден");
                }

                string key = $@"SYSTEM\CurrentControlSet\Services\Tcpip\Parameters\Interfaces\{active.Id}";
                using RegistryKey? iface = Registry.LocalMachine.OpenSubKey(key);
                if (iface is null)
                {
                    return (false, $"{active.Name}: значения не выставлены");
                }

                object? ack = iface.GetValue("TcpAckFrequency");
                object? noDelay = iface.GetValue("TCPNoDelay");
                bool off = ack is int ackValue && ackValue == 1 && noDelay is int noDelayValue && noDelayValue == 1;
                return (off,
                    $"{active.Name}: TcpAckFrequency={ack?.ToString() ?? "не выставлено"}, " +
                    $"TCPNoDelay={noDelay?.ToString() ?? "не выставлено"}");
            }
            catch (Exception)
            {
                return (null, "состояние настроек стека прочитать не удалось");
            }
        }

        private static bool TweakPlatformIsVirtual(NetworkInterface nic) =>
            nic.NetworkInterfaceType is NetworkInterfaceType.Tunnel or NetworkInterfaceType.Loopback
            || nic.Description.Contains("Virtual", StringComparison.OrdinalIgnoreCase)
            || nic.Description.Contains("Hyper-V", StringComparison.OrdinalIgnoreCase);

        /// <summary>
        /// Замер: два коротких запроса подряд, затем ожидание обоих ответов. Соединение создаётся с
        /// настройками по умолчанию — TCP_NODELAY не выставляется, иначе замер сам отключил бы то,
        /// что измеряет.
        /// </summary>
        /// <summary>
        /// Замер мелких отправок с жёсткими сроками. Сроки здесь не украшение: без них пункт, у которого
        /// адрес молчит (а на сборочной машине чужие порты часто закрыты), висел бы вместе со всей
        /// проверкой, и человек не увидел бы ни итога, ни причины. Живая проверка «как человек» поймала
        /// ровно это: проверка сети не дошла до итога за 150 секунд.
        /// </summary>
        private static async Task<(List<double> Samples, string? FailureRu)> MeasurePipelinedExchangeAsync(
            string host, int port, int exchanges, CancellationToken ct)
        {
            var samples = new List<double>();
            using var client = new TcpClient();
            using var connectTimeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            connectTimeout.CancelAfter(TimeSpan.FromSeconds(3));
            try
            {
                await client.ConnectAsync(host, port, connectTimeout.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                return (samples, $"соединение с {host}:{port} не открылось за 3 секунды.");
            }
            catch (Exception ex)
            {
                return (samples, $"соединение с {host}:{port} не открылось: {ex.GetType().Name}.");
            }

            // Потолок на весь замер: пятнадцать обменов по две секунды — это уже полминуты, больше
            // проверка ждать не должна.
            using var total = CancellationTokenSource.CreateLinkedTokenSource(ct);
            total.CancelAfter(TimeSpan.FromSeconds(20));

            using NetworkStream stream = client.GetStream();
            byte[] request = Encoding.ASCII.GetBytes(
                $"GET / HTTP/1.1\r\nHost: {host}\r\nConnection: keep-alive\r\n\r\n");
            var buffer = new byte[4096];

            bool ranOutOfTime = false;
            for (int i = 0; i < exchanges; i++)
            {
                ct.ThrowIfCancellationRequested();
                if (total.IsCancellationRequested)
                {
                    ranOutOfTime = true;
                    break;
                }

                using var exchangeTimeout = CancellationTokenSource.CreateLinkedTokenSource(total.Token);
                exchangeTimeout.CancelAfter(TimeSpan.FromSeconds(2));

                var watch = Stopwatch.StartNew();
                try
                {
                    await stream.WriteAsync(request, exchangeTimeout.Token).ConfigureAwait(false);
                    await stream.WriteAsync(request, exchangeTimeout.Token).ConfigureAwait(false);
                    await stream.FlushAsync(exchangeTimeout.Token).ConfigureAwait(false);

                    string answer = string.Empty;
                    int seen = 0;
                    while (seen < 2)
                    {
                        int read = await stream.ReadAsync(buffer, exchangeTimeout.Token).ConfigureAwait(false);
                        if (read <= 0)
                        {
                            break;
                        }

                        answer += Encoding.ASCII.GetString(buffer, 0, read);
                        seen = Regex.Matches(answer, "HTTP/1\\.").Count;
                    }

                    watch.Stop();
                    if (seen >= 2)
                    {
                        samples.Add(watch.Elapsed.TotalMilliseconds);
                    }
                }
                catch (OperationCanceledException) when (!ct.IsCancellationRequested)
                {
                    watch.Stop();
                    ranOutOfTime = true;
                    break;
                }
                catch (Exception)
                {
                    watch.Stop();
                    break;
                }

                try
                {
                    await Task.Delay(100, total.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (!ct.IsCancellationRequested)
                {
                    ranOutOfTime = true;
                    break;
                }
            }

            string? failure = samples.Count > 0
                ? null
                : ranOutOfTime
                    ? $"обмен с {host}:{port} не уложился в 2 секунды — адрес на этой машине не отвечает."
                    : $"соединение с {host}:{port} закрылось, не дав двух ответов подряд.";

            return (samples, failure);
        }

        /// <summary>
        /// Одна проверка под защитой: её сбой — это «проверить нельзя» с причиной, а не падение
        /// всего отчёта. Отмену не глушим: отмена — это отмена.
        /// </summary>
        private static async Task<NetworkCheckItemResult> GuardedAsync(
            NetworkCheckItemKind kind, string titleRu, Func<Task<NetworkCheckItemResult>> check, CancellationToken ct)
        {
            try
            {
                return await check().ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                return new NetworkCheckItemResult(kind, titleRu, NetworkCheckStatus.CannotCheck,
                    NetworkCheckPriority.Info,
                    $"Замер не выполнился ({ex.GetType().Name}: {ex.Message}).",
                    "Выводов по этому пункту не делаем.");
            }
        }

        // ── MTU: DF-пробы до игрового сервера живой сессии, а без неё — до публичного якоря ──

        private async Task<NetworkCheckItemResult> CheckMtuAsync(NetworkContextSnapshot context, CancellationToken ct)
        {
            IPAddress? gameServer = ParseEndpoint(currentEndpoint());
            IPAddress target = gameServer ?? Anchor;
            string targetRu = gameServer is not null ? $"игрового сервера {gameServer}" : $"публичного узла {Anchor}";

            if (context.ActiveAdapterMtuBytes is not { } currentMtu)
            {
                return NetworkCheckEvaluators.EvaluateMtu(null, null, targetRu);
            }

            PathMtuDiscoveryResult result = await new DfMtuDiscoveryService(new SystemNetIcmpProbe())
                .DiscoverAsync(target, currentMtu, ct: ct)
                .ConfigureAwait(false);

            return NetworkCheckEvaluators.EvaluateMtu(result, currentMtu, targetRu);
        }

        private static IPAddress? ParseEndpoint(string? endpoint)
        {
            if (string.IsNullOrWhiteSpace(endpoint))
            {
                return null;
            }

            // «адрес:порт» — берём часть до последнего двоеточия; без порта — строку целиком.
            string host = endpoint.Contains(':') ? endpoint[..endpoint.LastIndexOf(':')] : endpoint;
            return IPAddress.TryParse(host, out IPAddress? parsed) ? parsed : null;
        }

        // ── DNS: бенчмарк публичных резолверов ПЛЮС сейчас настроенный — сравнивать можно только измеренное ──

        private async Task<NetworkCheckItemResult> CheckDnsAsync(NetworkContextSnapshot context, CancellationToken ct)
        {
            // Тот же список, что в «Твиках» и совете DNS: резолверы не переписываются по месту.
            var candidates = new List<(string Name, string Primary, string Secondary)>(GameRegionsViewModel.BenchmarkCandidates);

            string? current = context.ConfiguredDnsServers.FirstOrDefault();
            if (!string.IsNullOrWhiteSpace(current) && candidates.All(c => c.Primary != current))
            {
                string secondary = context.ConfiguredDnsServers.Skip(1).FirstOrDefault() ?? string.Empty;
                candidates.Add((NetworkCheckEvaluators.CurrentDnsName, current, secondary));
            }

            IReadOnlyList<DnsResolverBenchmarkResult> results = await new DnsResolverBenchmarker(new UdpDnsQueryTransport())
                .BenchmarkAsync(candidates, ct)
                .ConfigureAwait(false);

            return NetworkCheckEvaluators.EvaluateDns(results);
        }

        // ── Двойной NAT: свои адреса + первые три хопа к публичному якорю ────────────────────

        private async Task<NetworkCheckItemResult> CheckDoubleNatAsync(AdapterInventoryItem? active, CancellationToken ct)
        {
            List<string> ownIps = ReadOwnIpv4Addresses(active);
            IReadOnlyList<RouteHopMetric> hops = await new HopTracerouteEngine(new SystemNetIcmpProbe())
                .TraceAsync(Anchor, maxHops: 3, ct)
                .ConfigureAwait(false);

            return NetworkCheckEvaluators.EvaluateDoubleNat(ownIps, active?.Ipv4GatewayAddress, hops);
        }

        private static List<string> ReadOwnIpv4Addresses(AdapterInventoryItem? active)
        {
            var addresses = new List<string>();

            foreach (NetworkInterface ni in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (ni.OperationalStatus != OperationalStatus.Up
                    || ni.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel)
                {
                    continue;
                }

                if (active is not null && !string.Equals(ni.Id, active.InterfaceGuid, StringComparison.Ordinal))
                {
                    continue;
                }

                foreach (UnicastIPAddressInformation unicast in ni.GetIPProperties().UnicastAddresses)
                {
                    if (unicast.Address.AddressFamily == AddressFamily.InterNetwork)
                    {
                        addresses.Add(unicast.Address.ToString());
                    }
                }

                if (active is not null)
                {
                    break;
                }
            }

            return addresses;
        }

        // ── Wi-Fi: netsh только на чтение и только когда активное подключение беспроводное ───

        private async Task<NetworkCheckItemResult> CheckWifiAsync(AdapterInventoryItem? active, CancellationToken ct)
        {
            bool wireless = active?.IsWireless == true;
            if (!wireless)
            {
                return NetworkCheckEvaluators.EvaluateWifi(false, null, null);
            }

            CommandResult output = await command
                .RunAsync("netsh", ["wlan", "show", "networks", "mode=bssid"], ct)
                .ConfigureAwait(false);

            if (!output.Succeeded || string.IsNullOrWhiteSpace(output.StandardOutput))
            {
                string why = string.IsNullOrWhiteSpace(output.StandardError)
                    ? $"netsh не отдал список сетей (код {output.ExitCode})."
                    : $"netsh не отдал список сетей: {output.StandardError.Trim()}";
                return NetworkCheckEvaluators.EvaluateWifi(true, null, why);
            }

            return NetworkCheckEvaluators.EvaluateWifi(true, WifiNetworksParser.Parse(output.StandardOutput), null);
        }

        // ── Фон: Delivery Optimization по имени + измеренная скорость адаптера за 2 секунды ──

        private async Task<NetworkCheckItemResult> CheckBackgroundAsync(AdapterInventoryItem? active, CancellationToken ct)
        {
            bool? doDownloading = null;
            int doFiles = 0;

            try
            {
                CommandResult output = await command
                    .RunAsync("powershell", ["-NoProfile", "-NonInteractive", "-Command",
                        "Get-DeliveryOptimizationStatus | Select-Object -ExpandProperty Status"], ct)
                    .ConfigureAwait(false);

                if (output.Succeeded)
                {
                    var statuses = output.StandardOutput
                        .Split('\n')
                        .Select(line => line.Trim())
                        .Where(line => line.Length > 0)
                        .ToList();
                    doFiles = statuses.Count;
                    doDownloading = statuses.Any(line => line.Contains("Downloading", StringComparison.OrdinalIgnoreCase));
                }
            }
            catch (Exception) when (!ct.IsCancellationRequested)
            {
                // Нет PowerShell или командлета — пункт решает замер скорости ниже.
            }

            (double? down, double? up) = await SampleThroughputAsync(active, ct).ConfigureAwait(false);

            return NetworkCheckEvaluators.EvaluateBackground(doDownloading, doFiles, down, up);
        }

        private static async Task<(double? DownMbps, double? UpMbps)> SampleThroughputAsync(
            AdapterInventoryItem? active, CancellationToken ct)
        {
            NetworkInterface? ni = NetworkInterface.GetAllNetworkInterfaces().FirstOrDefault(n =>
                n.OperationalStatus == OperationalStatus.Up
                && (active is null || string.Equals(n.Id, active.InterfaceGuid, StringComparison.Ordinal)));

            if (ni is null)
            {
                return (null, null);
            }

            IPInterfaceStatistics before = ni.GetIPStatistics();
            var watch = System.Diagnostics.Stopwatch.StartNew();
            await Task.Delay(TimeSpan.FromSeconds(2), ct).ConfigureAwait(false);
            watch.Stop();
            IPInterfaceStatistics after = ni.GetIPStatistics();

            double seconds = Math.Max(0.1, watch.Elapsed.TotalSeconds);
            double down = Math.Max(0, after.BytesReceived - before.BytesReceived) * 8.0 / seconds / 1_000_000.0;
            double up = Math.Max(0, after.BytesSent - before.BytesSent) * 8.0 / seconds / 1_000_000.0;
            return (Math.Round(down, 1), Math.Round(up, 1));
        }

        // ── Права и служба: тот же разговор по каналу, что у окна всегда ─────────────────────

        private async Task<NetworkCheckItemResult> CheckRightsAsync(CancellationToken ct)
        {
            try
            {
                (bool ok, string messageRu) = await engine.PingAsync(ct).ConfigureAwait(false);
                return NetworkCheckEvaluators.EvaluateRightsAndService(runsAsAdministrator, ok, ok ? null : messageRu);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                return NetworkCheckEvaluators.EvaluateRightsAndService(runsAsAdministrator, false, ex.Message);
            }
        }
    }
}
