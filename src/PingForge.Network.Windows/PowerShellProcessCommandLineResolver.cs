using System.Runtime.Versioning;
using PingForge.Core.Abstractions;
using PingForge.Network;

namespace PingForge.Network.Windows;

/// <summary>
/// Командная строка процесса через CIM (<c>Win32_Process</c>). Нужна для случая, который не покрывает
/// путь: лаунчер запускает клиент <b>системной</b> Java, файл лежит в «Program Files\Java\…», и по имени
/// с путём игру не узнать. Зато в командной строке стоит класс запуска <c>net.minecraft.client.main.Main</c>.
///
/// Почему через CIM, а не чтением PEB: служба — 64-битный процесс, а клиент часто 32-битный; чтение
/// памяти чужой разрядности требует отдельной возни и прав. CIM видит процессы всех сессий и отдаёт
/// строку без вмешательства в чужой процесс — это чтение, а не инъекция.
///
/// Чтение дорогое (запуск powershell), поэтому: кэш по PID и вызов только там, где другие признаки
/// молчат. Не прочиталось — возвращается null: «не знаю» честнее выдумки.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class PowerShellProcessCommandLineResolver : IProcessCommandLineResolver
{
    private readonly ICommandPort _command;

    // Кэш по паре «PID + время запуска»: PID переиспользуется, и строка чужого процесса не должна
    // достаться новому. Время берётся из самого процесса — оно бесплатно.
    private readonly Dictionary<(int Pid, long Started), string?> _cache = new();

    public PowerShellProcessCommandLineResolver(ICommandPort command) =>
        _command = command ?? throw new ArgumentNullException(nameof(command));

    public async Task<string?> TryGetCommandLineAsync(int processId, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();

        if (processId <= 4)
        {
            return null;
        }

        long started = StartTimeTicks(processId);

        lock (_cache)
        {
            if (started != 0 && _cache.TryGetValue((processId, started), out string? cached))
            {
                return cached;
            }
        }

        string script =
            $"(Get-CimInstance Win32_Process -Filter 'ProcessId={processId}' -ErrorAction SilentlyContinue).CommandLine";

        string? line = null;

        try
        {
            CommandResult result = await _command
                .RunAsync("powershell", ["-NoProfile", "-NonInteractive", "-Command", script], ct)
                .ConfigureAwait(false);

            if (result.Succeeded && !string.IsNullOrWhiteSpace(result.StandardOutput))
            {
                line = result.StandardOutput.Trim();
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Процесс закрылся, CIM отказал, прав не хватило — это «неизвестно», а не «не игра».
            line = null;
        }

        if (started != 0)
        {
            lock (_cache)
            {
                _cache[(processId, started)] = line;
            }
        }

        return line;
    }

    private static long StartTimeTicks(int processId)
    {
        try
        {
            using System.Diagnostics.Process process = System.Diagnostics.Process.GetProcessById(processId);
            return process.StartTime.ToUniversalTime().Ticks;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return 0;
        }
    }
}
