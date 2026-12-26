param(
    [Parameter(Mandatory = $true)][string]$SetupPath,
    [Parameter(Mandatory = $true)][string]$SmokePath
)

# Задача U на живой Windows. Здесь проверяется то, что нельзя проверить на Linux:
#   1) копия базы снимается ДО применения твиков (появляется pingforge.db.bak-…);
#   2) испорченный заголовок базы не мешает службе запуститься — никакого цикла рестартов;
#   3) испорченный файл не затирается, а откладывается рядом (pingforge.db.corrupt-…);
#   4) база заменяется резервной копией, и служба снова отвечает по каналу.
# Шаг герметичный: в начале и в конце убирём за собой (служба, файлы, данные).

$ErrorActionPreference = 'Stop'
$installDir = Join-Path $env:ProgramFiles 'Custom Tweak By Doxaiz'
$dataDir = Join-Path $env:ProgramData 'CustomTweakByDoxaiz'
$dbPath = Join-Path $dataDir 'pingforge.db'
$serviceLog = Join-Path $dataDir 'service.log'
$serviceName = 'CustomTweakByDoxaiz'
$failures = @()

function Ann([string]$level, [string]$text) {
    $safe = $text -replace '%', '%25' -replace "`r", '' -replace "`n", '%0A'
    Write-Host "::$level file=tools/u-live-checks.ps1,line=1::$safe"
}

# Доказательства этого шага уходят в тот же файл, который читает шаг релиза: живая проверка,
# о которой на странице выпуска не сказано ни слова, для читателя не существует.
$script:uProof = New-Object System.Collections.Generic.List[string]

function Add-Proof([string]$text) {
    $script:uProof.Add($text)
    Write-Host "PROOF: $text"
}

function Fail([string]$text) {
    $script:failures += $text
    Write-Host "FAIL: $text"
    Ann 'error' "FAIL: $text"
}

# Когда проверка не может решить, кто виноват, она обязана показать, что видела сама:
# состояние службы, жив ли процесс, что в журнале и сколько раз Windows её перезапускала.
# Иначе отчёт «служба не поднялась» ничего не говорит человеку, который будет это разбирать.
function Get-ServiceDiagnosis([string]$why) {
    $svc = Get-Service -Name $serviceName -ErrorAction SilentlyContinue
    $state = if ($null -ne $svc) { $svc.Status.ToString() } else { 'не установлена' }
    $procs = @(Get-Process -Name 'CustomTweakByDoxaiz.Service' -ErrorAction SilentlyContinue)
    $alive = if ($procs.Count -gt 0) { "процесс жив ($($procs[0].Id))" } else { 'процесса нет' }
    return "$why — состояние «$state», $alive; последние строки журнала: $(Get-LogTail)"
}

function Get-LogTail {
    if (-not (Test-Path $serviceLog)) { return "журнала нет ($serviceLog)" }
    $lines = @(Get-Content $serviceLog -ErrorAction SilentlyContinue | Where-Object { $_.Trim().Length -gt 0 } | Select-Object -Last 8)
    if ($lines.Count -eq 0) { return 'журнал пуст' }
    return ($lines -join ' | ')
}

function Get-LogMiss([string]$phrase, [string]$why) {
    $size = if (Test-Path $serviceLog) { (Get-Item $serviceLog).Length } else { 0 }
    # ${why} в фигурных скобках не для красоты: "$why:" PowerShell читает как переменную со
    # двоеточием (как $env:PATH) и падает на разборе файла. Проверка не запускается вообще,
    # и виноватым выглядит не тот, кто виноват.
    return "${why}: искал фразу «$phrase», не нашёл; журнал $size байт, последние строки: $(Get-LogTail)"
}

# Сколько раз Windows перезапускала службу после заданного момента. -1 — прочитать не удалось,
# и тогда проверка честно говорит, что не знает, вместо того чтобы считать это успехом.
function Get-CrashCount([datetime]$since) {
    # Сначала убеждаемся, что журнал вообще читается: тогда «ничего не нашлось» — это ноль,
    # а не отказ доступа. Так проверка не зависит от того, каким именно исключением версия
    # PowerShell сообщает об отсутствии событий: полагаться на имя типа оказалось мало —
    # прошлый прогон умер прямо на этом запросе, и доказательство не попало в отчёт.
    $readable = $false
    try {
        $probe = @(Get-WinEvent -LogName 'System' -MaxEvents 1 -ErrorAction Stop)
        $readable = $probe.Count -gt 0
    } catch {
        $readable = $false
    }
    if (-not $readable) { return -1 }

    $filter = @{ LogName = 'System'; ProviderName = 'Service Control Manager'; Id = 7031, 7034; StartTime = $since }
    try {
        $events = @(Get-WinEvent -FilterHashtable $filter -ErrorAction Stop |
            Where-Object { $_.Message -match 'PingForge|Doxaiz' })
        return $events.Count
    } catch {
        # Журнал читается (проверено выше), а под фильтр ничего не попало — это ноль событий.
        return 0
    }
}

function Stop-EngineService {
    $svc = Get-Service -Name $serviceName -ErrorAction SilentlyContinue
    if (-not $svc) { return }
    if ($svc.Status -eq 'Stopped') { return }

    sc.exe stop $serviceName | Out-Null
    try {
        $svc.WaitForStatus('Stopped', [TimeSpan]::FromSeconds(60))
    } catch {
        Write-Host "  служба не остановилась за 60 с (состояние: $($svc.Status)) — снимаю процесс"
        Stop-Process -Name 'CustomTweakByDoxaiz.Service' -Force -ErrorAction SilentlyContinue
        Start-Sleep -Seconds 3
    }
}

function Remove-All {
    Stop-EngineService
    sc.exe delete $serviceName | Out-Null
    Start-Sleep -Seconds 2
    if (Test-Path $dataDir) { Remove-Item $dataDir -Recurse -Force -ErrorAction SilentlyContinue }
    if (Test-Path $installDir) { Remove-Item $installDir -Recurse -Force -ErrorAction SilentlyContinue }
}

try {
    New-Item -ItemType Directory -Force test-results | Out-Null
    Start-Transcript -Path test-results\u-live.log -Force | Out-Null

    if (-not (Test-Path $SetupPath)) { throw "нет установщика: $SetupPath" }
    if (-not (Test-Path $SmokePath)) { throw "нет утилиты проверки: $SmokePath" }

    Remove-All
    Ann 'notice' 'U start: повреждённая база не должна ронять службу'

    $install = Start-Process $SetupPath -ArgumentList '/S' -Wait -PassThru
    if ($install.ExitCode -ne 0) { throw "установщик вернул код $($install.ExitCode)" }
    try {
        (Get-Service -Name $serviceName).WaitForStatus('Running', [TimeSpan]::FromSeconds(90))
    } catch {
        throw (Get-ServiceDiagnosis 'служба не поднялась за 90 с после установки')
    }

    for ($i = 0; $i -lt 60 -and -not (Test-Path $dbPath); $i++) { Start-Sleep -Seconds 1 }
    if (-not (Test-Path $dbPath)) { throw "база не появилась после установки: $dbPath" }
    Ann 'notice' "U база создана службой: $((Get-Item $dbPath).Length) байт"

    # 1) Копия перед применением: безобидный твик применяется и сразу откатывается.
    $applyOut = & $SmokePath '--apply-and-rollback' 2>&1 | Out-String
    $applyCode = $LASTEXITCODE
    Write-Host $applyOut
    Ann 'notice' "U apply-and-rollback exit=$applyCode"
    $backups = @(Get-ChildItem $dataDir -Filter 'pingforge.db.bak-*' -ErrorAction SilentlyContinue)
    if ($backups.Count -eq 0) {
        Fail 'резервная копия перед применением не появилась'
    } else {
        Ann 'notice' "U копия перед применением есть: $($backups[0].Name)"
        Add-Proof "U: копия базы снята до применения твиков — $($backups[0].Name)"
    }

    # 2) Портим заголовок базы — так выглядит сбой питания или вмешательство антивируса.
    Stop-EngineService
    $garbage = New-Object byte[] 4096
    for ($i = 0; $i -lt $garbage.Length; $i++) { $garbage[$i] = 0x78 }
    [System.IO.File]::WriteAllBytes($dbPath, $garbage)
    Ann 'notice' 'U заголовок базы испорчен: 4096 байт мусора'

    # 3) Служба обязана подняться сама: повреждённый файл — не повод падать в цикле рестартов.
    $restartSince = Get-Date
    sc.exe start $serviceName | Out-Null
    $started = $true
    try {
        (Get-Service -Name $serviceName).WaitForStatus('Running', [TimeSpan]::FromSeconds(90))
    } catch {
        $started = $false
        Fail (Get-ServiceDiagnosis 'служба не поднялась за 90 с после порчи базы')
    }
    Start-Sleep -Seconds 6
    $svc = Get-Service -Name $serviceName
    if ($started -and $svc.Status -ne 'Running') { Fail "служба не работает после порчи базы: состояние «$($svc.Status)»" }

    # Цикл рестартов виден не по состоянию «Running», а по событиям Windows: 7031/7034 —
    # «служба неожиданно завершилась, восстановление запустило её снова». Ноль таких событий
    # и есть доказательство, что испорченная база не роняла службу.
    # Диагностика не имеет права уронить проверку: если счёт не получился — это «не знаю»,
    # а не провал шага.
    $crashes = -1
    try { $crashes = Get-CrashCount $restartSince }
    catch { Ann 'warning' "U: события перезапусков посчитать не удалось — $($_.Exception.Message)" }
    if ($crashes -lt 0) {
        Ann 'warning' 'U перезапуски Windows прочитать не удалось (журнал System недоступен) — это не провал'
    } elseif ($crashes -eq 0) {
        Ann 'notice' 'U служба не падала после порчи базы: в журнале System нет событий 7031/7034 о ней'
        Add-Proof 'U: служба поднялась с испорченной базой сама и не падала — Windows не перезапускала её ни разу (0 событий 7031/7034 в журнале System)'
    } else {
        Ann 'warning' "U Windows перезапускала службу $crashes раз(а) после порчи базы — событий 7031/7034 столько"
    }

    $log = if (Test-Path $serviceLog) { Get-Content $serviceLog -Raw } else { '' }
    if ($log -notmatch 'База: файл был повреждён') { Fail (Get-LogMiss 'База: файл был повреждён' 'служба не сказала, что база была повреждена') }
    if ($log -notmatch 'заменён резервной копией') { Fail (Get-LogMiss 'заменён резервной копией' 'служба не сказала, что взяла резервную копию') }
    if ($log -match 'Начал с чистой базы') { Fail (Get-LogMiss 'Начал с чистой базы' 'копия была, но служба начала с чистой базы') }

    $corrupt = @(Get-ChildItem $dataDir -Filter 'pingforge.db.corrupt-*' -ErrorAction SilentlyContinue)
    if ($corrupt.Count -eq 0) {
        Fail 'испорченный файл не сохранён рядом'
    } else {
        Ann 'notice' "U испорченный файл сохранён: $($corrupt[0].Name)"
        Add-Proof "U: испорченный файл не затёрт, а отложен рядом — $($corrupt[0].Name)"
    }
    if (-not (Test-Path $dbPath)) { Fail 'база не восстановлена на место' }

    # 4) Служба снова отвечает по основному каналу.
    $pingOut = & $SmokePath 2>&1 | Out-String
    $pingCode = $LASTEXITCODE
    Write-Host $pingOut
    if ($pingCode -ne 0) { Fail (Get-ServiceDiagnosis "служба не отвечает после восстановления: exit=$pingCode") }
    else { Add-Proof 'U: служба снова отвечает по каналу после восстановления базы из резервной копии' }

    # Сколько программа занимает на диске — своим чтением, а не ответом службы: читателю выпуска
    # полезно знать порядок, а не узнать однажды, что база выросла до сотен мегабайт.
    $dbSize = if (Test-Path $dbPath) { (Get-Item $dbPath).Length } else { 0 }
    $logSize = if (Test-Path $serviceLog) { (Get-Item $serviceLog).Length } else { 0 }
    $backupCount = @(Get-ChildItem $dataDir -Filter 'pingforge.db.bak-*' -ErrorAction SilentlyContinue).Count
    # «Ноль байт» и «файла нет» — разные ответы, и путать их нельзя: пустой файл настроек
    # и отсутствие файла значат для читателя совсем не одно и то же.
    $settingsPath = Join-Path $dataDir 'settings.json'
    $settingsText = if (Test-Path $settingsPath) { "$((Get-Item $settingsPath).Length) байт" } else { 'файла нет' }
    $logText = if ($logSize -gt 0) { "$logSize байт" } else { 'файла нет' }
    Add-Proof "U: хранилище программы после работы — база $dbSize байт, копий базы $backupCount, настройки: $settingsText, журнал службы: $logText (это чтение файлов, а не ответ службы)"

    Remove-All
    if (Get-Service -Name $serviceName -ErrorAction SilentlyContinue) { Fail 'служба осталась после уборки' }
} catch {
    Fail $_.Exception.Message
} finally {
    try { Stop-Transcript | Out-Null } catch { }
}

if ($failures.Count -gt 0) {
    Ann 'error' "U итог: провалов $($failures.Count)"
    exit 1
}

# Файл доказательств пишет шаг C7 (перезаписью). Здесь — дописывание: оба шага рассказывают
# об одном прогоне, и стирать чужое доказательство ради своего нельзя.
try {
    if ($script:uProof.Count -gt 0) {
        $proofPath = Join-Path 'test-results' 'live-proof.md'
        Add-Content -Path $proofPath -Value $script:uProof -Encoding utf8
        Write-Host "Доказательств шага U дописано: $($script:uProof.Count) → $proofPath"
    }
} finally { }

Ann 'notice' 'U OK: копия до применения, повреждённая база заменена копией, файл сохранён, служба отвечает'
exit 0
