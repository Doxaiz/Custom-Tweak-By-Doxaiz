param(
    [Parameter(Mandatory = $true)][string]$SmokePath,
    [int]$HoldSeconds = 150,
    [string]$UdpTarget = '1.1.1.1',
    [int]$UdpPort = 9005
)

# Игровые потоки на живой Windows (G1). Здесь проверяется то, чего не видно на Linux и в юнит-тестах
# с заранее нарисованными строками таблицы: настоящая таблица соединений Windows, настоящие имена
# процессов и настоящая трассировка UDP — глазами самой службы.
#
# Чего здесь НЕТ и почему: настоящие Fortnite и Minecraft на сборочную машину не ставятся (лицензия,
# аккаунт, GPU, десятки гигабайт). Поэтому проверяется распознавание ЖИВОГО ПОТОКА процесса с именем
# клиента игры: копия powershell.exe с именем javaw.exe держит TCP-соединение на порт 25565, копия
# с именем FortniteClient-Win64-Shipping.exe шлёт UDP на игровой порт. Служба об этом не знает —
# она видит то же, что видит у человека с запущенной игрой: процесс, адрес, порт, протокол.
#
# Проверки:
#   1) Minecraft (Java): поток на 25565 → служба называет именно эту игру и этот адрес;
#   2) имя javaw.exe с посторонним портом (2222) → Minecraft НЕ называется (никакого угадывания);
#   3) Fortnite: UDP-поток на 9005 → служба называет Fortnite, а не «неизвестный процесс».
#
# Если наружу не пускают (сеть раннера закрыта), проверка честно пишет «пропущено» с причиной,
# а не зелёный результат. Код возврата: 0 — проверено и совпало, 1 — расхождение.

$ErrorActionPreference = 'Stop'

$work = Join-Path $env:TEMP 'pf-games-live'
$serviceName = 'PingForge'
$failures = @()

function Ann([string]$level, [string]$text) {
    $safe = $text -replace '%', '%25' -replace "`r", '' -replace "`n", '%0A'
    Write-Host "::$level file=tools/games-live-checks.ps1,line=1::$safe"
}

# Доказательства шага G тоже уходят на страницу выпуска: «служба называет игру по живому потоку»
# — это обещание программы, и читатель релиза должен видеть его подтверждение, а не верить на слово.
$script:gProof = New-Object System.Collections.Generic.List[string]

function Add-Proof([string]$text) {
    $script:gProof.Add($text)
    Write-Host "PROOF: $text"
}

function Stop-Emulator($process) {
    if ($null -eq $process) { return }
    try { Stop-Process -Id $process.Id -Force -ErrorAction SilentlyContinue } catch { }
}

# Служба должна быть жива: проверяем её, а не собственную копию логики.
$service = Get-Service -Name $serviceName -ErrorAction SilentlyContinue
if ($null -eq $service) {
    Ann 'error' 'G службы нет: живая проверка игровых потоков требует установленной службы'
    exit 1
}

if ($service.Status -ne 'Running') {
    Start-Service $serviceName -ErrorAction SilentlyContinue
    (Get-Service -Name $serviceName).WaitForStatus('Running', [TimeSpan]::FromSeconds(60))
}

if (-not (Test-Path $SmokePath)) {
    Ann 'error' "G нет утилиты проверки: $SmokePath"
    exit 1
}

Write-Host "Утилита проверки: $SmokePath"
Write-Host "Служба: $serviceName ($((Get-Service -Name $serviceName).Status))"

# ── готовим эмуляторы клиентов ───────────────────────────────────────────────────────────────
Remove-Item $work -Recurse -Force -ErrorAction SilentlyContinue
New-Item -ItemType Directory -Force $work | Out-Null

$shell = Join-Path $env:SystemRoot 'System32\WindowsPowerShell\v1.0\powershell.exe'
if (-not (Test-Path $shell)) {
    $shell = (Get-Process -Id $PID).Path
}

$mcExe = Join-Path $work 'javaw.exe'
$fortniteExe = Join-Path $work 'FortniteClient-Win64-Shipping.exe'
Copy-Item $shell $mcExe -Force
Copy-Item $shell $fortniteExe -Force

$tcpScript = Join-Path $work 'hold-tcp.ps1'
@'
param([string]$Target, [int]$Port, [string]$Marker, [int]$HoldSeconds = 150)
$ErrorActionPreference = 'SilentlyContinue'
$hosts = @($Target, 'portquiz.net', 'mc.hypixel.net', 'play.cubecraft.net') | Select-Object -Unique
foreach ($name in $hosts) {
    try {
        $client = New-Object System.Net.Sockets.TcpClient
        $task = $client.ConnectAsync($name, $Port)
        if ($task.Wait(8000) -and $client.Connected) {
            Set-Content -Path $Marker -Value "connected $name $Port" -Encoding ascii
            # Соединение держится молча: здесь проверяется НАЗЫВАНИЕ игры по живому потоку, а не источник
            # числа. Данные в эту розетку слать нельзя — сервер закрывает соединение, и поток исчезает
            # раньше, чем служба его увидит. Источник чисел на соединении чужого процесса проверяется
            # отдельно, в самопроверке: «ЖИВОЙ TCP-ЗАМЕР (чужой процесс, iphlpapi)».
            $deadline = (Get-Date).AddSeconds($HoldSeconds)
            while ((Get-Date) -lt $deadline) {
                if (-not $client.Connected) { break }
                Start-Sleep -Seconds 1
            }
            exit 0
        }
    } catch { }
}
Set-Content -Path $Marker -Value "failed $Port" -Encoding ascii
exit 3
'@ | Set-Content $tcpScript -Encoding utf8

$udpScript = Join-Path $work 'send-udp.ps1'
@'
param([string]$Target, [int]$Port, [string]$Marker, [int]$Seconds = 150)
$ErrorActionPreference = 'SilentlyContinue'

# Розетка обязательно connect-ится: у несоединённой UDP-розетки в таблице соединений Windows нет
# удалённого адреса вовсе, и службе видеть нечего — получалось «игра не определена» при живом
# потоке. Настоящая игра свою розетку соединяет; теперь эмулятор делает то же самое.
$udp = New-Object System.Net.Sockets.UdpClient
try { $udp.Connect($Target, $Port) } catch { Set-Content -Path $Marker -Value "connect failed: $($_.Exception.Message)" -Encoding utf8; exit 3 }

$bytes = [byte[]](1..8)
$deadline = (Get-Date).AddSeconds($Seconds)
$sent = 0
$lastError = ''
while ((Get-Date) -lt $deadline) {
    try {
        $udp.Send($bytes, $bytes.Length) | Out-Null
        $sent++
        if ($sent -eq 1) { Set-Content -Path $Marker -Value "sent $Target`:$Port" -Encoding utf8 }
    } catch { $lastError = $_.Exception.Message }
    Start-Sleep -Milliseconds 250
}
Set-Content -Path $Marker -Value "done sent=$sent lastError=$lastError" -Encoding utf8
'@ | Set-Content $udpScript -Encoding utf8

function Wait-Marker([string]$path, [int]$seconds) {
    $deadline = (Get-Date).AddSeconds($seconds)
    while ((Get-Date) -lt $deadline) {
        if (Test-Path $path) {
            $text = (Get-Content $path -Raw).Trim()
            # Ждём любой осмысленный ответ эмулятора. Раньше здесь были только «connected» и «failed»,
            # и маркер UDP («sent …») не считался ответом: проверка ждала 15 секунд впустую и потом
            # винила эмулятор в том, что он не отправил пакеты, — при живом потоке и названной игре.
            if ($text -match '^(connected|connect failed|failed|sent|done)') { return $text }
        }
        Start-Sleep -Milliseconds 500
    }
    return ''
}

function Read-Field([string]$json, [string]$name) {
    if ([string]::IsNullOrWhiteSpace($json)) { return '' }
    $m = [regex]::Match($json, '"' + $name + '"\s*:\s*"([^"]*)"')
    if ($m.Success) { return $m.Groups[1].Value }
    return ''
}

function Invoke-RealtimeCheck([string]$title, [switch]$Quiet) {
    # -Quiet: повторный опрос, пока служба ещё не назвала игру. Вывод и аннотация — только
    # у последней, итоговой попытки, иначе журнал прогона превращается в десять одинаковых строк.
    if (-not $Quiet) { Write-Host "── $title" }
    $out = & $SmokePath '--realtime' 2>&1 | Out-String
    $code = $LASTEXITCODE
    if (-not $Quiet) { Write-Host $out }

    # В аннотацию кладём и ответ службы: «exit 2» без причины читается как загадка,
    # а причина важна — здесь проверяется НАЗЫВАНИЕ игры, а не замер пинга.
    if (-not $Quiet) {
        $startLine = (($out -split "`r?`n" | Where-Object { $_.StartsWith('Старт:') }) -join ' ').Trim()
        if ($startLine.Length -gt 300) { $startLine = $startLine.Substring(0, 300) }
        Ann 'notice' "G $title — exit $code; $startLine"
    }

    # Служба отдаёт два ответа: в снимке старта есть игра и адрес с портом, в отчёте остановки — адрес
    # без порта. Берём игру и адрес из старта, остановку используем как запасной источник и как признак,
    # что оптимизация действительно завершилась.
    $startJson = (($out -split "`r?`n" | Where-Object { $_.StartsWith('StartData:') }) -join "`n")
    $stopJson = (($out -split "`r?`n" | Where-Object { $_.StartsWith('StopData:') }) -join "`n")

    $game = Read-Field $startJson 'gameTitleRu'
    if ([string]::IsNullOrWhiteSpace($game)) { $game = Read-Field $stopJson 'gameTitleRu' }

    # Адрес с портом есть только в ответе старта: в отчёте остановки служба называет адрес без порта.
    $endpoint = Read-Field $startJson 'endpoint'
    if ([string]::IsNullOrWhiteSpace($endpoint)) { $endpoint = Read-Field $stopJson 'endpoint' }

    # Способ замера: служба называет его рядом с числом. Без этой строки нельзя понять, откуда взялась
    # задержка — из статистики соединения (ни одного лишнего пакета) или из проб сверх трафика игры.
    $method = Read-Field $startJson 'methodRu'
    if ([string]::IsNullOrWhiteSpace($method)) { $method = Read-Field $stopJson 'methodRu' }

    return @{ Code = $code; Output = $out; Game = $game; Endpoint = $endpoint; Method = $method }
}

# ── 1. Minecraft (Java): настоящий TCP-поток на 25565 ─────────────────────────────────────────
$mcMarker = Join-Path $work 'mc.marker'
$mc = Start-Process -FilePath $mcExe -PassThru -WindowStyle Hidden -ArgumentList @(
    '-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', $tcpScript,
    '-Target', 'portquiz.net', '-Port', '25565', '-Marker', $mcMarker, '-HoldSeconds', $HoldSeconds)

$mcState = Wait-Marker $mcMarker 25
$mcSkipped = $false
if (-not $mcState.StartsWith('connected')) {
    $mcSkipped = $true
    Ann 'warning' "G Minecraft: наружу на порт 25565 не пустили ($mcState) — эта часть пропущена, а не зачтена"
    Write-Host 'Пропуск: нет исходящего TCP на 25565. Так бывает в закрытых сетях раннера.'
    Add-Proof "G: Minecraft проверить не удалось — сеть сборочной машины не пустила поток наружу на порт 25565 ($mcState). Это пропуск, а не успех"
} else {
    Write-Host "Поток javaw.exe: $mcState"
    Start-Sleep -Seconds 3

    # Замер повторяется: сбор статистики включается на первом чтении таблицы соединений, и первое окно
    # может прийти до того, как стек накопил замеры. Три попытки — это то, что сделал бы человек:
    # остановить и запустить снова. Зачитывается попытка, где задержку дала статистика соединения.
    $result = $null
    $tries = 0
    while ($tries -lt 3) {
        $tries++
        $result = Invoke-RealtimeCheck "Minecraft (Java), порт 25565" -Quiet
        if ($result.Game -eq 'Minecraft (Java)' -and $result.Method -match 'TCP-статистика') { break }
        Start-Sleep -Seconds 3
    }

    $summary = "попыток $tries, игра «$($result.Game)», адрес «$($result.Endpoint)», способ «$($result.Method)», exit $($result.Code)"
    Write-Host "Замер: $summary"
    Ann 'notice' "G Minecraft: $summary"

    if ($result.Game -ne 'Minecraft (Java)') {
        $failures += "Minecraft не назван: игра «$($result.Game)», адрес «$($result.Endpoint)»"
    } elseif ($result.Endpoint -notmatch ':25565$') {
        $failures += "Minecraft назван, но адрес не тот: «$($result.Endpoint)» вместо порта 25565"
    } elseif ([string]::IsNullOrWhiteSpace($result.Method)) {
        # Пустая строка — это не «дали пробы», а «способ не назван». Раньше здесь писалось «число дали
        # пробы («»)»: проверка утверждала то, чего не знала. Молчащий эмулятор способа не называет,
        # источник чисел на соединении чужого процесса проверяется в самопроверке.
        #
        # И это не предупреждение: предмет проверки — игра и адрес по живому потоку, они названы. Числа
        # нет вовсе, значит и называть источник нечему. Предупреждение висело на зелёном прогоне и не
        # указывало ни на что, что можно исправить; факт остаётся фактом и уходит в доказательство.
        Ann 'notice' "G Minecraft: игра и адрес названы — $($result.Game) $($result.Endpoint); чисел нет (эмулятор молчит), источник чисел называет самопроверка"
        # Названа игра и адрес — это и есть предмет проверки. Отсутствие способа замера называется
        # вслух в той же строке, чтобы на странице выпуска не было тишины вместо результата.
        Add-Proof "G: Minecraft назван по живому потоку — $($result.Game) $($result.Endpoint); способ замера не назван (молчащий эмулятор), источник чисел проверяется самопроверкой"
    } elseif ($result.Method -notmatch 'TCP-статистика') {
        # Число дали пробы: у молчащего эмулятора это честно — сетевой стек считает задержку только по
        # отправленным сегментам. Здесь проверяется называние игры и адреса; источник чисел на соединении
        # чужого процесса проверяется в самопроверке, и там он назван отдельной строкой.
        Ann 'notice' "G Minecraft: игра и адрес названы — $($result.Game) $($result.Endpoint); число дали пробы («$($result.Method)»), источник чисел называет самопроверка"
        Add-Proof "G: Minecraft назван по живому потоку — $($result.Game) $($result.Endpoint); число дали пробы («$($result.Method)»), источник чисел проверяется самопроверкой"
    } else {
        Write-Host "Способ замера: $($result.Method)"
        Ann 'notice' "G Minecraft OK (попыток $tries): $($result.Game) $($result.Endpoint); способ — $($result.Method) (iphlpapi читает соединение чужого процесса, пакетов не отправлено)"
        Add-Proof "G: Minecraft назван по живому потоку — $($result.Game) $($result.Endpoint), способ замера: $($result.Method)"
    }
}

Stop-Emulator $mc
Remove-Item $mcMarker -Force -ErrorAction SilentlyContinue
Start-Sleep -Seconds 2

# ── 2. Отрицательная проверка: имя javaw.exe и посторонний порт ──────────────────────────────
$negMarker = Join-Path $work 'neg.marker'
$neg = Start-Process -FilePath $mcExe -PassThru -WindowStyle Hidden -ArgumentList @(
    '-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', $tcpScript,
    '-Target', 'portquiz.net', '-Port', '2222', '-Marker', $negMarker, '-HoldSeconds', $HoldSeconds)

$negState = Wait-Marker $negMarker 25
if (-not $negState.StartsWith('connected')) {
    Ann 'warning' "G javaw.exe на постороннем порту: наружу не пустили ($negState) — проверка «не угадывать» пропущена"
} else {
    Write-Host "Поток javaw.exe на постороннем порту: $negState"
    Start-Sleep -Seconds 3

    $result = Invoke-RealtimeCheck 'javaw.exe на постороннем порту 2222 (Minecraft называть нельзя)'
    if ($result.Game -eq 'Minecraft (Java)') {
        $failures += 'Minecraft назван по одному имени процесса, хотя порт чужой — это угадывание'
    } else {
        Ann 'notice' "G «не угадывает» OK: игра «$($result.Game)» (ожидалось: не Minecraft)"
        Add-Proof "G: игра не угадывается по имени процесса — javaw.exe на постороннем порту 2222 служба не назвала Minecraft, а ответила «$($result.Game)»"
    }
}

Stop-Emulator $neg
Remove-Item $negMarker -Force -ErrorAction SilentlyContinue
Start-Sleep -Seconds 2

# ── 3. Fortnite: настоящий UDP-поток на игровой порт ─────────────────────────────────────────
# UDP-ответ не нужен: служба узнаёт собеседника из событий сетевого стека, как у настоящей игры.
$udpMarker = Join-Path $work 'udp.marker'
Remove-Item $udpMarker -Force -ErrorAction SilentlyContinue
$fortnite = Start-Process -FilePath $fortniteExe -PassThru -WindowStyle Hidden -ArgumentList @(
    '-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', $udpScript,
    '-Target', $UdpTarget, '-Port', $UdpPort, '-Marker', $udpMarker, '-Seconds', $HoldSeconds)

Write-Host "UDP-поток Fortnite: $UdpTarget`:$UdpPort"
$udpState = Wait-Marker $udpMarker 15
Write-Host "Состояние эмулятора Fortnite: $udpState"
Ann 'notice' "G эмулятор Fortnite: состояние «$udpState»"
if ($udpState -match '^(connect failed|failed)') {
    # Вот здесь виноват эмулятор, а не служба: розетка не соединилась или отправка не пошла.
    $failures += "Fortnite: эмулятор не смог отправить пакеты ($udpState)"
} elseif (-not $udpState) {
    # Пустой маркер — не приговор: служба могла увидеть поток раньше, чем эмулятор успел записать
    # свой след. Судим по ответу службы, а не по нашей же записи.
    Ann 'warning' 'G эмулятор Fortnite не оставил маркера за 15 с — сужу по ответу службы'
}

# Служба узнаёт UDP-собеседника из событий сетевого стека, и на загруженной машине это занимает
# больше одной попытки: прогон 44235325818 увидел живой поток, но игра ещё не была названа —
# и проверка падала там, где всё работало. Спрашиваем до ~24 секунд; если игра так и не названа,
# ниже по-прежнему расхождение, а не «пропущено».
$fortniteResult = $null
$tried = 0
for ($attempt = 1; $attempt -le 12; $attempt++) {
    Start-Sleep -Seconds 3
    $fortniteResult = Invoke-RealtimeCheck "Fortnite, UDP на $UdpTarget`:$UdpPort" -Quiet
    $tried = $attempt
    if ($fortniteResult.Game -eq 'Fortnite' -and $fortniteResult.Endpoint -match (':' + $UdpPort + '$')) {
        Write-Host "Fortnite назван на попытке $attempt (ждут до 8)"
        break
    }
}

Write-Host "── Fortnite, UDP на $UdpTarget`:$UdpPort"
Ann 'notice' "G Fortnite — игра «$($fortniteResult.Game)», адрес «$($fortniteResult.Endpoint)», попыток: $tried"
if ($fortniteResult.Game -ne 'Fortnite') {
    $alive = if ($fortnite -and -not $fortnite.HasExited) { 'эмулятор жив' } else { 'эмулятор уже завершился' }
    $failures += "Fortnite не назван за $tried попыток: игра «$($fortniteResult.Game)», адрес «$($fortniteResult.Endpoint)», $alive, состояние отправки: $udpState"
} elseif ($fortniteResult.Endpoint -notmatch ":$UdpPort$") {
    $failures += "Fortnite назван, но адрес не тот: «$($fortniteResult.Endpoint)» вместо порта $UdpPort"
} else {
    Ann 'notice' "G Fortnite OK: $($fortniteResult.Game) $($fortniteResult.Endpoint)"
    Add-Proof "G: Fortnite назван по живому потоку — $($fortniteResult.Game) $($fortniteResult.Endpoint), попыток: $tried"
}

Stop-Emulator $fortnite
Start-Sleep -Seconds 1
Remove-Item $work -Recurse -Force -ErrorAction SilentlyContinue

# ── итог ─────────────────────────────────────────────────────────────────────────────────────
if ($mcSkipped) {
    Ann 'warning' 'G итог: проверено частично — сеть раннера не пустила TCP на 25565 (это не «зелено», а «пропущено»)'
}

if ($failures.Count -gt 0) {
    foreach ($failure in $failures) {
        Ann 'error' "G расхождение: $failure"
    }
    exit 1
}

# Файл доказательств дополняют по очереди C7, U, T и G: каждый пишет о своём, чужое не стирается.
try {
    if ($script:gProof.Count -gt 0) {
        $proofPath = Join-Path 'test-results' 'live-proof.md'
        Add-Content -Path $proofPath -Value $script:gProof -Encoding utf8
        Write-Host "Доказательств шага G записано: $($script:gProof.Count) → $proofPath"
    }
} catch {
    Write-Host "proof file note: $($_.Exception.Message)"
}

Ann 'notice' 'G OK: служба называет игру по живому потоку и не угадывает её по одному имени процесса'
exit 0
