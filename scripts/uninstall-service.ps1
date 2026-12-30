#Requires -RunAsAdministrator
<#
    Снятие службы Custom Tweak By Doxaiz — с заботой о следах (задача T).

    Что делает:
      0) спрашивает у службы, что программа меняла (журнал, незакрытые операции, снапшоты);
      1) если есть применённые изменения — предлагает вернуть настройки Windows как было ИЛИ
         явно оставить их; по умолчанию «вернуть». Откат не удался — удаление останавливается;
      2) останавливает и удаляет службу CustomTweakByDoxaiz (и службу прежнего имени, если осталась);
      3) по желанию удаляет папку установки и данные программы.

    По умолчанию данные (%ProgramData%\CustomTweakByDoxaiz) сохраняются: там журнал изменений и снапшоты,
    по которым можно вернуть прежние настройки даже после этого скрипта.

    Правила, за которые отвечает C# (PingForge.Service.UninstallGuard), здесь только исполняются:
      - RemoveData без снятых изменений работает лишь с явным -Force;
      - вариант «оставить изменения» требует -KeepChangesAndRemove -ConfirmKeepChanges — двух
        отдельных флагов, чтобы он не выбрался случайно;
      - без флага и без терминала скрипт НИЧЕГО не удаляет: выходит с кодом 2 и объяснением.

    Примеры:
        .\uninstall-service.ps1
        .\uninstall-service.ps1 -RemoveData
        .\uninstall-service.ps1 -RollbackAndRemove -RemoveData
        .\uninstall-service.ps1 -KeepChangesAndRemove -ConfirmKeepChanges
#>
[CmdletBinding()]
param(
    # ProgramW6432, а не ProgramFiles: из 32-разрядного окружения ProgramFiles — это (x86),
    # и снятие искало бы программу не там, где она стоит.
    [string]$InstallDir = $(if ($env:ProgramW6432) { Join-Path $env:ProgramW6432 'Custom Tweak By Doxaiz' } else { Join-Path $env:ProgramFiles 'Custom Tweak By Doxaiz' }),
    [string]$ServiceName = 'CustomTweakByDoxaiz',
    [switch]$RemoveData,
    [switch]$KeepFiles,
    [switch]$RollbackAndRemove,
    [switch]$KeepChangesAndRemove,
    [switch]$ConfirmKeepChanges,
    [switch]$Force,
    [switch]$NonInteractive,
    # Журнал рядом с программой: в тихом режиме окна нет, а причина нужна.
    [string]$TranscriptPath
)

$ErrorActionPreference = 'Stop'

if ($TranscriptPath) {
    try { Start-Transcript -Path $TranscriptPath -Force | Out-Null } catch { }
}

$MainPipe = 'CustomTweakByDoxaiz.Engine.v1'
$ReadOnlyPipe = 'CustomTweakByDoxaiz.Engine.ReadOnly.v1'
# Прежние имена: у тех, кто ещё не обновил службу, она называется так и слушает прежний канал.
$LegacyServiceName = 'PingForge'
$LegacyMainPipe = 'PingForge.Engine.v1'
$LegacyReadOnlyPipe = 'PingForge.Engine.ReadOnly.v1'
$FrameLimit = 1048576

function Say([string]$text) { Write-Host $text }
function Ok([string]$text) { Write-Host "  [готово] $text" -ForegroundColor Green }
function Warn([string]$text) { Write-Host "  [внимание] $text" -ForegroundColor Yellow }
function Fail([string]$text, [int]$code) { Write-Host "  [стоп] $text" -ForegroundColor Red; exit $code }

# Один разговор со службой по общему каналу: кадр = 4 байта длины (little-endian) + UTF-8 JSON.
# Тот же протокол, что у окна и у тестов — отдельного «секретного» способа скрипт не имеет.
function Invoke-EngineCommand {
    param(
        [string]$PipeName,
        [string]$Command,
        [hashtable]$CmdArgs,
        [int]$ConnectTimeoutMs = 5000,
        [int]$ReadTimeoutSec = 300
    )

    $pipe = New-Object System.IO.Pipes.NamedPipeClientStream('.', $PipeName, [System.IO.Pipes.PipeDirection]::InOut)
    try {
        $pipe.Connect($ConnectTimeoutMs)
    } catch {
        $pipe.Dispose()
        return $null
    }

    try {
        $request = [ordered]@{ id = [Guid]::NewGuid().ToString('N'); command = $Command }
        if ($CmdArgs) { $request['args'] = $CmdArgs }
        $payload = [Text.Encoding]::UTF8.GetBytes((ConvertTo-Json $request -Compress))
        $pipe.Write([BitConverter]::GetBytes([int32]$payload.Length), 0, 4)
        $pipe.Write($payload, 0, $payload.Length)
        $pipe.Flush()

        $header = New-Object byte[] 4
        if (-not (Read-Exact $pipe $header 4)) { return [pscustomobject]@{ ok = $false; messageRu = 'служба оборвала ответ' } }
        $length = [BitConverter]::ToInt32($header, 0)
        if ($length -le 0 -or $length -gt $FrameLimit) {
            return [pscustomobject]@{ ok = $false; messageRu = "некорректная длина кадра: $length" }
        }

        $body = New-Object byte[] $length
        if (-not (Read-Exact $pipe $body $length)) { return [pscustomobject]@{ ok = $false; messageRu = 'ответ оборвался' } }
        return [Text.Encoding]::UTF8.GetString($body) | ConvertFrom-Json
    } catch {
        return [pscustomobject]@{ ok = $false; messageRu = $_.Exception.Message }
    } finally {
        $pipe.Dispose()
    }
}

function Read-Exact([System.IO.Stream]$Stream, [byte[]]$Buffer, [int]$Count) {
    $offset = 0
    while ($offset -lt $Count) {
        $read = $Stream.Read($Buffer, $offset, $Count - $offset)
        if ($read -le 0) { return $false }
        $offset += $read
    }
    return $true
}

$dataDir = Join-Path $env:ProgramData 'CustomTweakByDoxaiz'
$legacyDataDir = Join-Path $env:ProgramData 'PingForge'

Say ''
Say 'Custom Tweak By Doxaiz — снятие'
Say ''

$isAdmin = ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole(
    [Security.Principal.WindowsBuiltInRole]::Administrator)
if (-not $isAdmin) {
    Fail 'Нужны права администратора. Перезапустите PowerShell от имени администратора.' 1
}

if ($RollbackAndRemove -and $KeepChangesAndRemove) {
    Fail 'Нельзя одновременно «вернуть как было» и «оставить изменения» — выберите что-то одно.' 1
}

# ── 0. Что программа оставляла в системе ──────────────────────────────────────────────────────

Say 'Шаг 0. Спрашиваю у службы, есть ли применённые изменения.'
$service = Get-Service -Name $ServiceName -ErrorAction SilentlyContinue
$serviceRunning = $null -ne $service -and $service.Status -eq 'Running'
$legacyService = Get-Service -Name $LegacyServiceName -ErrorAction SilentlyContinue
$legacyRunning = $null -ne $legacyService -and $legacyService.Status -eq 'Running'

$applied = 0; $open = 0; $snapshots = 0; $running = $false
$tracesUnknown = $true
if (-not $serviceRunning -and $legacyRunning) {
    Warn 'Служба называется прежним именем (PingForge) — это версия до переименования. Спрашиваю её по прежнему каналу.'
}
if ($serviceRunning -or $legacyRunning) {
    $askPipe = if ($serviceRunning) { $ReadOnlyPipe } else { $LegacyReadOnlyPipe }
    $check = Invoke-EngineCommand -PipeName $askPipe -Command 'uninstall-check' -ReadTimeoutSec 20
    if ($check -and $check.ok) {
        $data = $null
        if ($check.dataJson) { $data = $check.dataJson | ConvertFrom-Json }
        if ($null -ne $data) {
            $applied = [int]$data.appliedChanges
            $open = [int]$data.openOperations
            $snapshots = [int]$data.snapshots
            $running = [bool]$data.optimizationRunning
            $tracesUnknown = $false
        }
        Say "  Служба отвечает: $($check.messageRu)"
    } else {
        $reason = if ($check) { $check.messageRu } else { 'служба не ответила (старая версия?)' }
        Warn "Точного ответа нет: $reason. Считаю это применёнными изменениями — молча удалять не буду."
    }
} else {
    Warn 'Служба не запущена — спросить не у кого. Если в системе что-то менялось, вернуть это скрипт не сможет.'
}

$mustAsk = $tracesUnknown -or $applied -gt 0 -or $open -gt 0 -or $running

# ── 1. Выбор человека (три варианта, первый по умолчанию) ────────────────────────────────────

$nothingToRevert = $false
$choice = $null
if ($RollbackAndRemove) {
    $choice = 'RollbackThenRemove'
} elseif ($KeepChangesAndRemove) {
    if (-not $ConfirmKeepChanges) {
        Fail ('Внимание: настройки Windows останутся изменёнными, а откатывать их будет нечем — программа ' +
            'удалится вместе со снапшотами. Это выбор, а не случайность: добавьте -ConfirmKeepChanges.') 2
    }
    $choice = 'KeepChangesAndRemove'
} elseif ($mustAsk) {
    $question = "Программа оставляла след: применённых изменений $applied, незакрытых операций $open, снапшотов $snapshots" +
        $(if ($running) { ', оптимизация идёт' } else { '' }) + '.'
    $questionLines = @(
        '  1) Вернуть настройки Windows как было и удалить программу (по умолчанию)',
        '  2) Удалить программу, оставив изменения — откатывать будет нечем',
        '  3) Отмена'
    )
    if ($NonInteractive -or -not [Environment]::UserInteractive) {
        Fail ($question + ' Запуск без терминала, а выбор нужен. Явно: -RollbackAndRemove (вернуть как было), ' +
            '-KeepChangesAndRemove -ConfirmKeepChanges (оставить) — или отмена. Ничего не удалено.') 2
    }
    Say $question
    $questionLines | ForEach-Object { Say $_ }
    $answer = (Read-Host 'Ваш выбор [1]').Trim()
    switch ($answer) {
        '1' { $choice = 'RollbackThenRemove' }
        '2' { $choice = 'KeepChangesAndRemove' }
        '3' { $choice = 'Cancel' }
        ''  { $choice = 'RollbackThenRemove' }
        default { $choice = 'Cancel' }
    }
} else {
    Say 'Применённых изменений нет — спрашивать не о чём.'
    $choice = 'RollbackThenRemove'   # откатывать нечего, путь тот же: ничего не делаем
    $nothingToRevert = $true
}

if ($choice -eq 'Cancel') {
    Say 'Удаление отменено. Файлы, служба и данные не тронуты.'
    exit 5
}

if ($choice -eq 'KeepChangesAndRemove') {
    Warn 'Выбран вариант «оставить изменения». Настройки Windows останутся такими, как их поставила программа.'
}

# ── 2. Откат: остановить → снять QoS и маршруты → вернуть снапшоты → проверить остатки ──────

# «Данные можно удалять без -Force» — только когда снимать нечего ИЛИ откат действительно прошёл.
# Выбор «оставить изменения» сохранных прав на -RemoveData не даёт: изменения остались, снапшоты — нет.
$rollbackDone = $nothingToRevert
if ($choice -eq 'RollbackThenRemove' -and ($mustAsk -or $applied -gt 0 -or $open -gt 0)) {
    if (-not ($serviceRunning -or $legacyRunning)) {
        Warn 'Служба не запущена — откатить изменения нечем. Снимаю только службу и файлы, -RemoveData без -Force после этого откажу.'
    } else {
        Say 'Шаг 1. Возвращаю настройки Windows как было.'
        # Порядок шагов — как в UninstallGuard.RollbackSequenceWireNames: остановить, снять свои
        # маршруты и QoS, вернуть последний снапшот, проверить остатки. Снапшотов нет — шаг возврата
        # пропускаем честно (снимать нечего), а не «падает и ладно».
        $steps = @('realtime-stop', 'repair-network')
        if ($tracesUnknown -or $snapshots -gt 0) { $steps += 'rollback' }
        $steps += 'status'
        $failedStep = $null
        $commandPipe = if ($serviceRunning) { $MainPipe } else { $LegacyMainPipe }
        foreach ($name in $steps) {
            $result = Invoke-EngineCommand -PipeName $commandPipe -Command $name
            if (-not $result -or -not $result.ok) { $failedStep = $name }
            if ($failedStep) { break }
            Say "  [шаг] $($name): $($result.messageRu)"
        }

        if ($failedStep) {
            Fail ("Откат не выполнен до конца: шаг «$failedStep» не прошёл. Удаление остановлено — " +
                'файлы, служба и данные на месте. Почините шаг (смотрите журнал в окне программы) и повторите.') 3
        }
        Ok 'Настройки возвращены, остатков нет.'
        $rollbackDone = $true
        $mustAsk = $false
    }
}

# ── 3. Программа в трее ───────────────────────────────────────────────────────────────────────

Say ''
Say 'Закрываю программу, если она запущена.'
Get-Process -Name 'CustomTweakByDoxaiz' -ErrorAction SilentlyContinue |
    ForEach-Object {
        $_.CloseMainWindow() | Out-Null
        Start-Sleep -Milliseconds 500
        if (-not $_.HasExited) { Stop-Process -Id $_.Id -Force }
    }
Ok 'Программа закрыта (если была запущена).'

# ── 4. Служба ─────────────────────────────────────────────────────────────────────────────────

Say ''
Say 'Останавливаю и удаляю службу.'
foreach ($name in @($ServiceName, $LegacyServiceName)) {
    $found = Get-Service -Name $name -ErrorAction SilentlyContinue
    if ($found) {
        Stop-Service -Name $name -Force -ErrorAction SilentlyContinue
        Start-Sleep -Seconds 2
        sc.exe delete $name | Out-Null
        Start-Sleep -Seconds 2
        Ok "Служба «$name» удалена."
    } else {
        Warn "Служба «$name» не найдена — пропускаю."
    }
}

# ── 5. Файлы ──────────────────────────────────────────────────────────────────────────────────

Say ''
if ($KeepFiles) {
    Warn 'Ключ -KeepFiles: файлы программы остаются на месте.'
} else {
    Say 'Удаляю файлы программы.'

    # Чистим и ошибочную вторую копию: если прежняя установка шла из 32-разрядного окружения,
    # рядом в Program Files (x86) лежит вторая такая же папка — иначе она осталась бы навсегда.
    $folders = @($InstallDir)
    if ($env:ProgramW6432 -and ($env:ProgramFiles -ine $env:ProgramW6432)) {
        $folders += (Join-Path $env:ProgramFiles 'Custom Tweak By Doxaiz')
    }

    $removedFolders = 0
    foreach ($folder in ($folders | Select-Object -Unique)) {
        # Скобки вокруг каждого Test-Path обязательны: без них «-or» читается как его параметр,
        # и снятие падало на «A parameter cannot be found that matches parameter name 'or'».
        if ((Test-Path (Join-Path $folder 'CustomTweakByDoxaiz.exe')) -or
            (Test-Path (Join-Path $folder 'CustomTweakByDoxaiz.Service.exe'))) {
            Remove-Item -Path $folder -Recurse -Force
            Ok "Папка удалена: $folder"
            $removedFolders++
        }
    }

    if ($removedFolders -eq 0) {
        Warn "Папка не найдена: $InstallDir"
    }

    $shortcut = Join-Path $env:ProgramData 'Microsoft\Windows\Start Menu\Programs\Custom Tweak By Doxaiz.lnk'
    if (Test-Path $shortcut) {
        Remove-Item -Path $shortcut -Force
        Ok 'Ярлык из меню «Пуск» удалён.'
    }
}

# ── 6. Данные: журнал, снапшоты, настройки ────────────────────────────────────────────────────

Say ''
if ($RemoveData) {
    Say 'Удаляю данные программы (журнал, снапшоты, настройки).'
    $hasDb = (Test-Path (Join-Path $dataDir 'pingforge.db')) -or (Test-Path (Join-Path $legacyDataDir 'pingforge.db'))
    # Снапшоты нужны только тогда, когда есть что возвращать и откат не прошёл. Пустой журнал
    # изменений — не повод отказывать: удалять нечего, терять нечего.
    $needsSnapshots = $applied -gt 0 -or $tracesUnknown
    if ($hasDb -and $needsSnapshots -and -not $rollbackDone -and -not $Force) {
        Fail ('Удалять данные нельзя: изменения не сняты, а вместе с данными исчезнут снапшоты, которыми ' +
            'их можно вернуть. Сделайте откат (-RollbackAndRemove) или удалите с -Force, понимая, что ' +
            'откатывать будет нечем.') 4
    }
    $removed = 0
    foreach ($dir in @($dataDir, $legacyDataDir)) {
        if (Test-Path $dir) {
            Remove-Item -Path $dir -Recurse -Force
            Ok "Данные удалены: $dir"
            $removed++
        }
    }
    if ($removed -eq 0) {
        Warn "Данных нет: $dataDir"
    } elseif ($tracesUnknown -or $applied -gt 0) {
        Warn 'ВМЕСТЕ С ДАННЫМИ УДАЛЕНЫ СНАПШОТЫ. Вернуть прежние настройки средствами программы больше нельзя.'
    }
} else {
    Say 'Данные оставлены на месте.'
    Ok "Журнал, снапшоты и настройки: $dataDir"
    Say '     Если они больше не нужны — запустите с ключом -RemoveData (со снапшотами он потребует снятых изменений или -Force).'
}

Say ''
Say 'Снятие завершено. Что именно сделано:'

# Итог перечисляет сделанное, а не повторяет обещание. Раньше здесь всегда стояло «изменения
# возвращены, программа удалена полностью» — даже с -KeepFiles, со оставленными изменениями
# и когда служба не работала и откатывать было нечем.
if ($rollbackDone) {
    Ok 'Настройки Windows возвращены туда, где были до программы.'
} elseif ($choice -eq 'KeepChangesAndRemove') {
    Warn 'Изменения Windows оставлены как есть — вы выбрали именно это.'
} else {
    Warn 'Откат не выполнялся (служба не работала или снимать было нечего): изменения Windows не возвращались.'
}

if ($KeepFiles) {
    Warn "Программа удалена не полностью — файлы остались на месте (ключ -KeepFiles): $InstallDir"
} else {
    Ok 'Программа удалена полностью: службы, файлов и ярлыков не осталось.'
}

if (-not $RemoveData) {
    Warn "Данные оставлены: $dataDir (журнал, снапшоты, настройки). Удалить их: запустите с -RemoveData."
} else {
    Ok 'Данные программы удалены.'
}

Say ''
exit 0
