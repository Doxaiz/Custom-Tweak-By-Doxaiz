param(
    [Parameter(Mandatory = $true)][string]$SetupPath,
    [Parameter(Mandatory = $true)][string]$SmokePath
)

$ErrorActionPreference = 'Stop'

# Стенограмма в test-results: аннотаций в прогоне не больше пятидесяти, и доказательства (значения
# до/после/после отката, ответы netsh) в них не всегда помещаются. Файл уходит в артефакты прогона.
$transcriptDir = Join-Path (Get-Location) 'test-results'
New-Item -ItemType Directory -Force $transcriptDir | Out-Null
try {
    Start-Transcript -Path (Join-Path $transcriptDir 'c7-live-checks.log') -Force | Out-Null
} catch {
    Write-Host "transcript note: $($_.Exception.Message)"
}

$installDir = Join-Path $env:ProgramFiles 'Custom Tweak By Doxaiz'
$serviceLog = Join-Path $env:ProgramData 'CustomTweakByDoxaiz\service.log'
$failures = @()
$pfUser = 'pfcheck'
$pfCreated = $false
$pfPassword = $null

# Живые доказательства собираются в файл и уходят в артефакты и на страницу релиза: аннотаций
# в прогоне ограниченное число, и последние строки (например, про свойство NIC) в них не влезают.
$script:proof = @()

function Add-Proof([string]$text) {
    $script:proof += $text
    Write-Host "PROOF: $text"
}

function Note-Failure([string]$text) {
    $script:failures += $text
    Write-Host "FAIL: $text"
    Ann 'error' "FAIL: $text"
}

function Ann([string]$level, [string]$text) {
    $safe = $text -replace '%', '%25' -replace "`r", '' -replace "`n", '%0A'
    Write-Host "::$level file=tools/c7-live-checks.ps1,line=1::$safe"
}

function Run-Smoke([string[]]$arguments, [string]$title) {
    Write-Host "-- $title"
    $tmp = [System.IO.Path]::GetTempFileName()
    & $SmokePath @arguments > $tmp 2>&1
    $code = $LASTEXITCODE
    $out = Get-Content $tmp -Raw
    Remove-Item $tmp -ErrorAction SilentlyContinue
    Write-Host $out
    # Это стенограмма, а не приговор: код возврата здесь ещё не значит провал. Проверка ниже сама
    # решает, что делать с ненулевым кодом, — и если ответ объяснён («игра не найдена», «нечего
    # измерять»), она запишет доказательство. Красная аннотация остаётся за Note-Failure, иначе
    # зелёный прогон носит красные метки за то, что проверка уже приняла.
    Ann 'notice' "$title exit=$code : $out"
    Write-Host "   exit: $code"
    return $code
}

# То же, что Run-Smoke, но ответ службы возвращается целиком: когда служба отказывает,
# причина отказа — это и есть самое ценное, что можно узнать из опыта.
function Run-SmokeCapture([string[]]$arguments, [string]$title) {
    Write-Host "-- $title"
    $tmp = [System.IO.Path]::GetTempFileName()
    & $SmokePath @arguments > $tmp 2>&1
    $code = $LASTEXITCODE
    $out = Get-Content $tmp -Raw
    Remove-Item $tmp -ErrorAction SilentlyContinue
    Write-Host $out
    # Это стенограмма, а не приговор: код возврата здесь ещё не значит провал. Проверка ниже сама
    # решает, что делать с ненулевым кодом, — и если ответ объяснён («игра не найдена», «нечего
    # измерять»), она запишет доказательство. Красная аннотация остаётся за Note-Failure, иначе
    # зелёный прогон носит красные метки за то, что проверка уже приняла.
    Ann 'notice' "$title exit=$code : $out"
    Write-Host "   exit: $code"
    return @{ Code = $code; Output = "$out" }
}

# Мелкие отправки подряд — то, чем обменивается игра: два коротких пакета и ответ на каждый.
# С включённым алгоритмом Нейгла вторая отправка ждёт подтверждения первой, и это лишний круг до
# сервера; с отключённым обе уходят сразу. Рукопожатие этого не показывает вовсе — в SYN/SYN-ACK
# Нейгл не участвует, — поэтому нужен эхо-сервер, который возвращает каждый присланный байт.
# Сокет создаётся с настройками по умолчанию: TCP_NODELAY программой не выставляется, иначе
# проверка сама отключила бы то, что собралась мерить.
function Get-PipelinedEchoSamples([string]$address, [int]$port, [int]$count) {
    $samples = @()
    $client = $null
    try {
        $client = [System.Net.Sockets.TcpClient]::new()
        $connect = $client.ConnectAsync($address, $port)
        if (-not ($connect.Wait(3000) -and $client.Connected)) { return $samples }
        $stream = $client.GetStream()
        $stream.ReadTimeout = 1500
        for ($i = 0; $i -lt $count; $i++) {
            $watch = [Diagnostics.Stopwatch]::StartNew()
            try {
                $stream.WriteByte(65)
                $stream.WriteByte(66)
                $stream.Flush()
                $first = $stream.ReadByte()
                $second = $stream.ReadByte()
                $watch.Stop()
                if ($first -ge 0 -and $second -ge 0) { $samples += [double]$watch.Elapsed.TotalMilliseconds }
            } catch {
                $watch.Stop()
                break
            }
            Start-Sleep -Milliseconds 100
        }
    } catch { } finally { if ($client) { $client.Dispose() } }
    return $samples
}

# Если эхо-сервера нет (на сборочной сети порт 4242 закрыт), тот же эффект виден на обычных
# запросах: два коротких запроса подряд по одному соединению. С Нейглом второй ждёт подтверждения
# первого и уходит на круг позже, значит и второй ответ приходит на круг позже. Считается время до
# получения обоих ответов — так замер не зависит от того, как сервер обрабатывает запросы по одному.
function Get-PipelinedHttpSamples([string]$hostName, [int]$port, [int]$count) {
    $samples = @()
    $client = $null
    try {
        $client = [System.Net.Sockets.TcpClient]::new()
        $connect = $client.ConnectAsync($hostName, $port)
        if (-not ($connect.Wait(3000) -and $client.Connected)) { return $samples }
        $stream = $client.GetStream()
        $stream.ReadTimeout = 1500
        $request = [Text.Encoding]::ASCII.GetBytes("GET / HTTP/1.1`r`nHost: $hostName`r`nConnection: keep-alive`r`n`r`n")
        $buffer = New-Object byte[] 4096
        for ($i = 0; $i -lt $count; $i++) {
            $watch = [Diagnostics.Stopwatch]::StartNew()
            try {
                $stream.Write($request, 0, $request.Length)
                $stream.Flush()
                $stream.Write($request, 0, $request.Length)
                $stream.Flush()
                $answer = ''
                $seen = 0
                while ($seen -lt 2) {
                    $read = $stream.Read($buffer, 0, $buffer.Length)
                    if ($read -le 0) { break }
                    $answer += [Text.Encoding]::ASCII.GetString($buffer, 0, $read)
                    $seen = ([regex]::Matches($answer, 'HTTP/1\.')).Count
                }
                $watch.Stop()
                if ($seen -ge 2) { $samples += [double]$watch.Elapsed.TotalMilliseconds }
            } catch {
                $watch.Stop()
                break
            }
            Start-Sleep -Milliseconds 100
        }
    } catch { } finally { if ($client) { $client.Dispose() } }
    return $samples
}

function Run-AsUser([string]$exe, [string[]]$arguments, [string]$user, [string]$password) {
    $info = New-Object System.Diagnostics.ProcessStartInfo
    $info.FileName = $exe
    $info.Arguments = ($arguments -join ' ')
    $info.UseShellExecute = $false
    $info.RedirectStandardOutput = $true
    $info.RedirectStandardError = $true
    $info.CreateNoWindow = $true
    $info.WorkingDirectory = Split-Path $exe
    $info.UserName = $user
    $info.Domain = $env:COMPUTERNAME
    $secure = ConvertTo-SecureString $password -AsPlainText -Force
    $info.Password = $secure
    $process = [System.Diagnostics.Process]::Start($info)
    $out = $process.StandardOutput.ReadToEnd()
    $err = $process.StandardError.ReadToEnd()
    $process.WaitForExit()
    Write-Host $out
    if ($err) { Write-Host $err }
    return @{ Code = $process.ExitCode; Output = $out + $err }
}

# Значения, которые проверяются «своими глазами»: ветка пользователя (её видит человек) и одна машинная настройка.
$menuDesktopKey = 'HKCU:\Control Panel\Desktop'
$mouseControlKey = 'HKCU:\Control Panel\Mouse'
$multimediaKey = 'HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion\Multimedia\SystemProfile'

function Get-TweakValues {
    return @{
        MenuShowDelay = (Get-ItemProperty -Path $menuDesktopKey -Name MenuShowDelay -ErrorAction SilentlyContinue).MenuShowDelay
        MouseSpeed    = (Get-ItemProperty -Path $mouseControlKey -Name MouseSpeed -ErrorAction SilentlyContinue).MouseSpeed
        Throttling    = (Get-ItemProperty -Path $multimediaKey -Name NetworkThrottlingIndex -ErrorAction SilentlyContinue).NetworkThrottlingIndex
    }
}

# Чтение глобального параметра TCP своим процессом: так его увидел бы человек в netsh.
function Get-TcpAutoTuning {
    $out = & netsh interface tcp show global 2>&1 | Out-String
    # Подпись строки в netsh разная: «Receive Window Auto-Tuning Level» по-английски и
    # «Уровень автонастройки…» по-русски, поэтому ищем подпись в любом месте строки, а не сначала.
    $m = [regex]::Match($out, '(?im)^[^:]*?(?:Auto-?[Tt]uning [Ll]evel|Уровень автонастройки)[^:]*:\s*(\S+)')
    if ($m.Success) { return $m.Groups[1].Value.Trim().ToLowerInvariant() }
    return ''
}

# Замер задержки своим пингом: не «сколько показала программа», а сколько на самом деле
# ходит пакет до публичного адреса. Неудачный ответ не превращается в ноль — он пропускается.
function Get-RttSamples([string]$target, [int]$count) {
    $samples = @()
    $pinger = [System.Net.NetworkInformation.Ping]::new()
    try {
        for ($i = 0; $i -lt $count; $i++) {
            try {
                $reply = $pinger.Send($target, 1200)
                if ($reply -and $reply.Status -eq [System.Net.NetworkInformation.IPStatus]::Success) {
                    $samples += [double]$reply.RoundtripTime
                }
            } catch { }
            Start-Sleep -Milliseconds 120
        }
    } finally {
        $pinger.Dispose()
    }
    return $samples
}

# ICMP на сборочных машинах часто закрыт. Программа в этом случае меряет TCP-рукопожатием —
# проверка делает то же самое, иначе «пинг не измерить» превращалось бы в отказ от проверки.
function Get-TcpRttSamples([string]$address, [int]$port, [int]$count) {
    $samples = @()
    for ($i = 0; $i -lt $count; $i++) {
        $watch = [Diagnostics.Stopwatch]::StartNew()
        $client = $null
        try {
            $client = [System.Net.Sockets.TcpClient]::new()
            $connect = $client.ConnectAsync($address, $port)
            if ($connect.Wait(1500) -and $client.Connected) {
                $watch.Stop()
                $samples += [double]$watch.Elapsed.TotalMilliseconds
            } else {
                $watch.Stop()
            }
        } catch {
            $watch.Stop()
        } finally {
            if ($client) { $client.Dispose() }
        }
        Start-Sleep -Milliseconds 120
    }
    return $samples
}

function Get-MedianValue([double[]]$values) {
    if (-not $values -or $values.Count -eq 0) { return $null }
    $sorted = @($values | Sort-Object)
    $middle = [int][Math]::Floor($sorted.Count / 2)
    if ($sorted.Count % 2 -eq 1) { return $sorted[$middle] }
    return ($sorted[$middle - 1] + $sorted[$middle]) / 2
}

# 95 % доверительный интервал разницы медиан (бутстрэп). Нужен, чтобы не называть
# случайную разницу выигрышем: «стало меньше на 0,3 мс» — это шум, а не результат.
#
# Направление — «до минус после», как в самой программе (GainVerdict.MedianDifferenceCi):
# плюс значит «стало быстрее». Здесь это было наоборот, и выводы по пингу шли вверх ногами:
# на прогоне с медианами 10.4 → 11.28 мс отчёт говорил «выигрыш значим», хотя задержка выросла.
function Get-MedianDifferenceCi([double[]]$before, [double[]]$after, [int]$resamples = 1000) {
    # Зерно, число пересборок и способ взятия границ — те же, что в самой программе
    # (GainVerdict: BootstrapSeed = 20261116, BootstrapResamples = 1000, Percentile с линейной
    # интерполяцией). Раньше здесь стояло зерно 20260101, 400 пересборок и границы по индексу:
    # правило было «похожим», и один и тот же замер давал два разных интервала. Доказательство
    # и программа обязаны считать одинаково, иначе сверять нечего.
    $rng = [System.Random]::new(20261116)
    $diffs = New-Object System.Collections.Generic.List[double]
    for ($r = 0; $r -lt $resamples; $r++) {
        $b = New-Object 'double[]' $before.Count
        for ($i = 0; $i -lt $before.Count; $i++) { $b[$i] = $before[$rng.Next($before.Count)] }
        $a = New-Object 'double[]' $after.Count
        for ($i = 0; $i -lt $after.Count; $i++) { $a[$i] = $after[$rng.Next($after.Count)] }
        $diffs.Add((Get-MedianValue $b) - (Get-MedianValue $a))
    }
    $sorted = @($diffs | Sort-Object)
    return @((Get-PercentileValue $sorted 0.025), (Get-PercentileValue $sorted 0.975))
}

# Процентиль с линейной интерполяцией — как Percentile в GainVerdict: позиция fraction * (n - 1),
# между соседними пересэмплами берётся взвешенное среднее. Взять элемент по Floor(resamples * 0.025)
# проще, но тогда граница «прыгает» на шаг выборки, и интервал расходится с программным.
function Get-PercentileValue([double[]]$sorted, [double]$fraction) {
    if (-not $sorted -or $sorted.Count -eq 0) { return 0 }
    $position = $fraction * ($sorted.Count - 1)
    $index = [int][Math]::Floor($position)
    if ($index -ge $sorted.Count - 1) { return $sorted[$sorted.Count - 1] }
    $weight = $position - $index
    return $sorted[$index] * (1 - $weight) + $sorted[$index + 1] * $weight
}

function Format-TweakValues($values) {
    if ($null -eq $values) { return 'нет данных' }
    return "MenuShowDelay=$($values.MenuShowDelay); MouseSpeed=$($values.MouseSpeed); NetworkThrottlingIndex=$($values.Throttling)"
}

try {
    Write-Host '-- Silent install'
    $install = Start-Process $SetupPath -ArgumentList '/S' -Wait -PassThru
    if ($install.ExitCode -ne 0) { throw "Setup exit $($install.ExitCode)" }
    (Get-Service -Name CustomTweakByDoxaiz).WaitForStatus('Running', [TimeSpan]::FromSeconds(90))
    Write-Host 'Service: Running'

    # 1) Administrator identity: service must name THIS process, not SYSTEM.
    if ((Run-Smoke @('--expect-identity') 'Admin --expect-identity') -ne 0) {
        Note-Failure 'admin --expect-identity'
    }

    # 2) Temporary non-admin user pfcheck (password is generated, never printed).
    $pfPassword = [Guid]::NewGuid().ToString('N') + 'Aa1!'
    try {
        $securePf = ConvertTo-SecureString $pfPassword -AsPlainText -Force
        New-LocalUser -Name $pfUser -Password $securePf -Description 'C7 live check (temporary)' | Out-Null
    } catch {
        Ann 'error' "New-LocalUser failed: $($_.Exception.Message); trying net user"
        $netOut = & net user $pfUser $pfPassword /add 2>&1 | Out-String
        Ann 'error' "net user exit=$LASTEXITCODE : $netOut"
        if ($LASTEXITCODE -ne 0) { throw 'user pfcheck was not created' }
    }
    if (-not (Get-LocalUser -Name $pfUser -ErrorAction SilentlyContinue)) { throw 'user pfcheck was not created' }
    $pfCreated = $true
    Ann 'notice' 'pfcheck user created'

    $publicSmokeDir = Join-Path $env:PUBLIC 'CustomTweakByDoxaizSmoke'
    New-Item -ItemType Directory -Force $publicSmokeDir | Out-Null
    Copy-Item (Join-Path (Split-Path $SmokePath) '*') $publicSmokeDir -Force
    $publicSmoke = Join-Path $publicSmokeDir (Split-Path $SmokePath -Leaf)
    Ann 'notice' "smoke copied to $publicSmoke"

    $who = Run-AsUser (Join-Path $env:SystemRoot 'System32\whoami.exe') @('/user', '/groups') $pfUser $pfPassword
    Ann 'notice' "pfcheck whoami exit=$($who.Code) : $($who.Output)"

    $asUser = Run-AsUser $publicSmoke @('--expect-identity') $pfUser $pfPassword
    Write-Host "-- pfcheck --expect-identity exit: $($asUser.Code)"
    Ann $(if ($asUser.Code -eq 0) { 'notice' } else { 'error' }) "pfcheck --expect-identity exit=$($asUser.Code) : $($asUser.Output)"
    if ($asUser.Code -ne 0) { Note-Failure 'pfcheck --expect-identity' }
    if ($asUser.Output -match 'clientIsAdmin=True') { Note-Failure 'pfcheck reported clientIsAdmin=True' }

    $sidMatch = [regex]::Match($asUser.Output, 'S-1-5-21-[0-9-]+')
    if (-not $sidMatch.Success) {
        Note-Failure 'pfcheck SID not found in smoke output'
        $pfSid = $null
    } else {
        $pfSid = $sidMatch.Value
        Write-Host "pfcheck SID: $pfSid"
    }

    # 3) pfcheck tries to apply: denial must come BEFORE any tweak lookup/application.
    $tryApply = Run-AsUser $publicSmoke @('--try-apply') $pfUser $pfPassword
    Write-Host "-- pfcheck --try-apply exit: $($tryApply.Code)"
    Ann $(if ($tryApply.Code -eq 0) { 'notice' } else { 'error' }) "pfcheck --try-apply exit=$($tryApply.Code) : $($tryApply.Output)"
    if ($tryApply.Code -ne 0) { Note-Failure 'pfcheck --try-apply (denial before apply expected)' }

    # Same attempt against the MAIN pipe: ACL refusal is also a valid C2-layer proof.
    $tryMain = Run-AsUser $publicSmoke @('CustomTweakByDoxaiz.Engine.v1', '--try-apply') $pfUser $pfPassword
    Write-Host "-- pfcheck main-pipe --try-apply exit: $($tryMain.Code) (0 = dispatcher denial, 1 = ACL/unavailable)"
    Ann 'notice' "pfcheck main-pipe --try-apply exit=$($tryMain.Code) : $($tryMain.Output)"

    # The denial must be written to service.log with pfcheck SID, not SYSTEM.
    Start-Sleep -Seconds 1
    if ($pfSid) {
        if (-not (Test-Path $serviceLog)) {
            Note-Failure "service log not found: $serviceLog"
        } elseif (-not (Select-String -Path $serviceLog -SimpleMatch $pfSid -Quiet)) {
            Note-Failure "pfcheck SID not found in service.log"
        } else {
            Write-Host 'service.log contains pfcheck SID'
            Ann 'notice' "service.log contains pfcheck SID $pfSid"
        }
    }

    # 4) Administrator really can apply harmless tweaks and roll them back — с проверкой значений.
    #    Смоук печатает по каждому твику «было / стало / что увидела система» и после отката
    #    применяет набор заново: прежние значения обязаны совпасть, иначе откат только на словах.
    if ((Run-Smoke @('--apply-and-rollback') 'Admin --apply-and-rollback (значения до/после/откат)') -ne 0) {
        Note-Failure 'admin --apply-and-rollback'
    }

    # 5) Настройка пользователя обязана оказаться в ветке ЕГО профиля, а не в профиле службы.
    #    Служба идёт от LocalSystem: её HKCU — это профиль системы. Поэтому проверяем не ответом
    #    службы, а собственным чтением из своей учётной записи — так же, как это увидел бы человек.
    $userBefore = Get-TweakValues
    Ann 'notice' "до применения: $(Format-TweakValues $userBefore)"

    if ((Run-Smoke @('--apply-hold') 'Admin --apply-hold (настройки пользователя и системы)') -ne 0) {
        Note-Failure 'admin --apply-hold'
    }

    $userApplied = Get-TweakValues
    Ann 'notice' "после применения: $(Format-TweakValues $userApplied)"
    if ("$($userApplied.MenuShowDelay)" -ne '0') {
        Note-Failure "MenuShowDelay в ветке пользователя = «$($userApplied.MenuShowDelay)», ожидалось 0 (запись ушла не в тот профиль?)"
    }
    if ("$($userApplied.MouseSpeed)" -ne '0') {
        Note-Failure "MouseSpeed в ветке пользователя = «$($userApplied.MouseSpeed)», ожидалось 0"
    }
    if (@('4294967295', '-1') -notcontains "$($userApplied.Throttling)") {
        Note-Failure "NetworkThrottlingIndex = «$($userApplied.Throttling)», ожидалось 4294967295"
    }

    if ((Run-Smoke @('--rollback-only') 'Admin --rollback-only (после настроек пользователя)') -ne 0) {
        Note-Failure 'admin --rollback-only'
    }

    $userAfter = Get-TweakValues
    Ann 'notice' "после отката: $(Format-TweakValues $userAfter)"
    foreach ($name in @('MenuShowDelay', 'MouseSpeed', 'Throttling')) {
        if ("$($userAfter[$name])" -ne "$($userBefore[$name])") {
            Note-Failure "после отката $name = «$($userAfter[$name])», а было «$($userBefore[$name])»"
        }
    }

    # 5б) Сквозной путь слоя ввода. Было два куска по отдельности: служба пишет MouseSpeed и
    #     KeyboardDelay в профиль пользователя, а самопроверка доказывает, что сеанс подхватывает
    #     настройку через SystemParametersInfo. Здесь они соединяются: служба применяет твики,
    #     а проверка доводит профиль до сеанса тем же системным вызовом, что и программа,
    #     и читает обратно то, что сеанс отдаёт. Совпало — «применено» правда, а не запись в реестр.
    if (-not ('PingForgeInput' -as [type])) {
        Add-Type -TypeDefinition @'
using System.Runtime.InteropServices;
public static class PingForgeInput
{
    [DllImport("user32.dll", EntryPoint = "SystemParametersInfoW", SetLastError = true)]
    public static extern bool GetMouse(uint action, uint param, int[] triple, uint winIni);
    [DllImport("user32.dll", EntryPoint = "SystemParametersInfoW", SetLastError = true)]
    public static extern bool SetMouse(uint action, uint param, int[] triple, uint winIni);
    [DllImport("user32.dll", EntryPoint = "SystemParametersInfoW", SetLastError = true)]
    public static extern bool GetInt(uint action, uint param, ref int value, uint winIni);
    [DllImport("user32.dll", EntryPoint = "SystemParametersInfoW", SetLastError = true)]
    public static extern bool SetInt(uint action, uint value, uint param, uint winIni);
}
'@
    }

    if ((Run-Smoke @('--apply-hold', '--tweaks=MOUSE_ACCEL_SPEED,KEYBOARD_REPEAT_DELAY_MIN') 'Admin --apply-hold (ввод: мышь и клавиатура)') -ne 0) {
        Note-Failure 'admin --apply-hold (ввод: мышь и клавиатура)'
    } else {
        # Что записала служба — читаем своим глазом из профиля пользователя.
        $mouseKey = Get-ItemProperty -Path $mouseControlKey -ErrorAction SilentlyContinue
        $kbdKey = Get-ItemProperty -Path 'HKCU:\Control Panel\Keyboard' -ErrorAction SilentlyContinue
        $profileThr1 = [int]$mouseKey.MouseThreshold1; $profileThr2 = [int]$mouseKey.MouseThreshold2
        $profileAccel = [int]$mouseKey.MouseSpeed; $profileDelay = [int]$kbdKey.KeyboardDelay
        Add-Proof "ввод после применения (профиль): ускорение=$profileAccel, пороги=$profileThr1/$profileThr2, задержка повтора=$profileDelay"

        # Доводим профиль до сеанса системным вызовом и читаем то, что сеанс отдаёт.
        $triple = [int[]]::new(3)
        $null = [PingForgeInput]::GetMouse(0x0003, 0, $triple, 0)
        $sessionSpeed = 0; $null = [PingForgeInput]::GetInt(0x0070, 0, [ref]$sessionSpeed, 0)

        $triple[0] = [Math]::Max(0, $profileThr1)
        $triple[1] = [Math]::Max(0, $profileThr2)
        $triple[2] = [Math]::Max(0, [Math]::Min(2, $profileAccel))
        $null = [PingForgeInput]::SetMouse(0x0004, 0, $triple, 3)                                  # SPIF_UPDATEINIFILE | SPIF_SENDCHANGE
        $null = [PingForgeInput]::SetInt(0x0017, [uint32][Math]::Max(0, [Math]::Min(3, $profileDelay)), 0, 3)

        $session = [int[]]::new(3)
        $sessionOk = [PingForgeInput]::GetMouse(0x0003, 0, $session, 0)
        $sessionDelay = 0; $null = [PingForgeInput]::GetInt(0x0016, 0, [ref]$sessionDelay, 0)
        Add-Proof "сеанс ввода: ускорение=$($session[2]), пороги=$($session[0])/$($session[1]), задержка повтора=$sessionDelay"

        if (-not $sessionOk) {
            Note-Failure 'сеанс не отдал настройки указателя (SPI_GETMOUSE)'
        } else {
            if ("$($session[2])" -ne "$profileAccel") {
                Note-Failure "сеанс не подхватил ускорение: в сеансе «$($session[2])», в профиле «$profileAccel»"
            }
            if ("$sessionDelay" -ne "$profileDelay") {
                Note-Failure "сеанс не подхватил задержку повтора: в сеансе «$sessionDelay», в профиле «$profileDelay»"
            }
        }
    }
    if ((Run-Smoke @('--rollback-only') 'Admin --rollback-only (после опыта с вводом)') -ne 0) {
        Note-Failure 'admin --rollback-only (после опыта с вводом)'
    }

    # 6) netsh-бэкенд: служба обязана уметь менять глобальный параметр TCP и возвращать его откатом.
    #    Значение перед опытом меняем сами: на чистой машине твик оказался бы «уже был таким»,
    #    и запись через netsh осталась бы недоказанной. Смотрим на результат своим netsh, не ответом службы.
    $tuningBefore = Get-TcpAutoTuning
    Ann 'notice' "autotuninglevel до опыта: «$tuningBefore»"
    if (-not $tuningBefore) {
        # Сырой вывод netsh — в аннотацию: без него непонятно, подпись не нашлась или параметра нет вовсе.
        $raw = (& netsh interface tcp show global 2>&1 | Out-String) -replace "`r", '' -replace "`n", ' | '
        Ann 'notice' "netsh interface tcp show global: $raw"
        Note-Failure 'netsh не назвал autotuninglevel — проверку netsh-бэкенда провести нельзя'
    } else {
        $prepared = if ($tuningBefore -eq 'normal') { 'restricted' } else { 'normal' }
        & netsh interface tcp set global "autotuninglevel=$prepared" | Out-Host
        $afterPrepare = Get-TcpAutoTuning
        if ($afterPrepare -ne $prepared) {
            Note-Failure "подготовка autotuninglevel=«$prepared» не удалась (сейчас «$afterPrepare»)"
        } else {
            if ((Run-Smoke @('--apply-hold', '--tweaks=TCP_AUTOTUNING_NORMAL') 'Admin --apply-hold TCP_AUTOTUNING_NORMAL') -ne 0) {
                Note-Failure 'admin --apply-hold TCP_AUTOTUNING_NORMAL'
            }

            $tuningApplied = Get-TcpAutoTuning
            Ann 'notice' "применение TCP_AUTOTUNING_NORMAL: autotuninglevel=«$tuningApplied» (ожидалось normal)"
            if ($tuningApplied -ne 'normal') {
                Note-Failure "netsh не увидел применения: autotuninglevel=«$tuningApplied», ожидалось normal"
            }

            if ((Run-Smoke @('--rollback-only') 'Admin --rollback-only (после netsh-твика)') -ne 0) {
                Note-Failure 'admin --rollback-only (после netsh-твика)'
            }

            $tuningRolledBack = Get-TcpAutoTuning
            Ann 'notice' "после отката: autotuninglevel=«$tuningRolledBack» (ожидалось «$prepared»)"
            if ($tuningRolledBack -ne $prepared) {
                Note-Failure "откат вернул autotuninglevel=«$tuningRolledBack», а было «$prepared»"
            }
        }

        # Возвращаем то, что было до опыта, даже если проверка выше не прошла.
        & netsh interface tcp set global "autotuninglevel=$tuningBefore" | Out-Host
        $tuningRestored = Get-TcpAutoTuning
        Ann 'notice' "autotuninglevel после опыта: «$tuningRestored» (до опыта «$tuningBefore»)"
        if ($tuningRestored -ne $tuningBefore) {
            Note-Failure "не удалось вернуть исходный autotuninglevel=«$tuningBefore» (сейчас «$tuningRestored»)"
        }
    }

    # 7) Бэкенд свойств сетевого адаптера: служба обязана уметь не только прочитать свойство NIC,
    #    но и записать его. Смотрим своим глазом (Get-NetAdapterAdvancedProperty), а не ответом службы.
    #    Набор свойств зависит от драйвера: если подходящего нет — это не провал, но и «доказано»
    #    мы не пишем. А вот «служба сказала успех, а в системе не изменилось» — провал.
    $nicCandidates = @(
        @{ Code = 'NIC_ENERGY_EFFICIENT_ETHERNET'; Names = @('Energy-Efficient Ethernet', 'Energy Efficient Ethernet', 'EEE') },
        @{ Code = 'NIC_GREEN_ETHERNET_OFF'; Names = @('Green Ethernet') },
        @{ Code = 'NIC_POWER_SAVING_MODE_OFF'; Names = @('Power Saving Mode') },
        @{ Code = 'NIC_INTERRUPT_MODERATION'; Names = @('Interrupt Moderation') },
        @{ Code = 'NIC_FLOW_CONTROL'; Names = @('Flow Control') }
    )

    # Адаптер выбирается по тому же правилу, что в программе: физический и не виртуальный,
    # сначала проводной, затем тот, через который реально идёт трафик (маршрут по умолчанию),
    # затем меньший ifIndex. Иначе проверка и служба смотрят разные адаптеры: на этом уже обжигались —
    # служба читала синтетический Hyper-V, а проверка настоящую карту, и обе были «правы».
    $virtualMarkers = @('hyper-v', 'vethernet', 'virtual', 'tap-windows', 'tap adapter', 'vmware',
        'virtualbox', 'loopback', 'pseudo-interface', 'wan miniport', 'bluetooth')
    # Главный признак — не порядок маршрутов, а ответ системы на вопрос «через какой интерфейс
    # пойдёт трафик к внешнему адресу». Это ровно то, что делает служба (пробное UDP-подключение),
    # поэтому проверка и служба смотрят один и тот же адаптер.
    $trafficIndex = 0
    try {
        $trafficRoute = Find-NetRoute -RemoteIPAddress '1.1.1.1' -ErrorAction Stop |
            Where-Object { $_.InterfaceIndex } | Select-Object -First 1
        if ($trafficRoute) { $trafficIndex = [int]$trafficRoute.InterfaceIndex }
    }
    catch {
        Ann 'notice' "интерфейс до внешнего адреса не определился: $($_.Exception.Message)"
    }
    Ann 'notice' "трафик наружу идёт через интерфейс: $trafficIndex"

    $activeAdapter = $null
    try {
        $upAdapters = @(Get-NetAdapter -Physical -ErrorAction Stop | Where-Object { $_.Status -eq 'Up' })
        $solidAdapters = @($upAdapters | Where-Object {
            $label = "$($_.InterfaceDescription) $($_.Name)".ToLowerInvariant()
            -not ($virtualMarkers | Where-Object { $label.Contains($_) })
        })
        if ($solidAdapters.Count -eq 0) { $solidAdapters = $upAdapters }
        $activeAdapter = $solidAdapters |
            Sort-Object @{ Expression = { if ($trafficIndex -gt 0 -and $_.ifIndex -ne $trafficIndex) { 1 } else { 0 } } },
                        @{ Expression = { if ("$($_.PhysicalMediaType)".Contains('802.3')) { 0 } else { 1 } } },
                        ifIndex |
            Select-Object -First 1
    }
    catch {
        Ann 'notice' "адаптеры прочитать не удалось: $($_.Exception.Message)"
    }

    if (-not $activeAdapter) {
        Ann 'notice' 'активного физического адаптера нет — запись в свойство NIC проверить нечем (это не провал)'
    }
    else {
        $nicProps = @()
        try { $nicProps = @(Get-NetAdapterAdvancedProperty -Name $activeAdapter.Name -ErrorAction Stop) }
        catch { Ann 'notice' "дополнительные свойства «$($activeAdapter.Name)» прочитать не удалось: $($_.Exception.Message)" }

        $chosen = $null
        $entry = $null
        foreach ($candidate in $nicCandidates) {
            foreach ($prop in $nicProps) {
                $display = "$($prop.DisplayName)"
                $matchesName = @($candidate.Names | Where-Object { $display -eq $_ -or $display -like "*$_*" }).Count -gt 0
                $canDisable = @($prop.ValidDisplayValues | Where-Object { "$_" -eq 'Disabled' }).Count -gt 0
                if ($matchesName -and $canDisable -and "$($prop.DisplayValue)" -ne 'Disabled') {
                    $chosen = $candidate
                    $entry = $prop
                    break
                }
            }
            if ($chosen) { break }
        }

        if (-not $chosen) {
            $names = ($nicProps | ForEach-Object { $_.DisplayName } | Select-Object -Unique) -join ', '
            Ann 'notice' "подходящего свойства NIC нет (нужно «Disabled» в допустимых значениях): у «$($activeAdapter.Name)» есть: $names — запись не проверялась, это не провал"
            Add-Proof "Свойства NIC с «Disabled» у «$($activeAdapter.Name)» нет — запись не проверялась (драйвер не даёт такого свойства). Это не провал."
        }
        else {
            $before = "$($entry.DisplayValue)"
            Write-Host "-- свойство NIC: $($entry.DisplayName) на «$($activeAdapter.Name)», было «$before»"
            Ann 'notice' "NIC до опыта: $($entry.DisplayName) = «$before» (ключ $($entry.RegistryKeyword), адаптер «$($activeAdapter.Name)»)"
            $validList = (@($entry.ValidDisplayValues) | Where-Object { $_ }) -join ', '
            Add-Proof "Свойство NIC «$($entry.DisplayName)» на «$($activeAdapter.Name)»: было «$before», переключение в «Disabled» драйвер разрешает (допустимые значения: $validList)."
            $mineNames = (@($nicProps | ForEach-Object { if ($_.DisplayName) { $_.DisplayName } else { $_.RegistryKeyword } }) | Select-Object -First 6) -join ', '
            Add-Proof "Моё чтение того же адаптера: свойств $($nicProps.Count) (например: $mineNames) — с этим списком сравнивается ответ службы."

            $apply = Run-SmokeCapture @('--apply-hold', "--tweaks=$($chosen.Code)") "Admin --apply-hold $($chosen.Code)"
            $applyCode = $apply.Code

            $after = @(Get-NetAdapterAdvancedProperty -Name $activeAdapter.Name -ErrorAction SilentlyContinue |
                Where-Object { $_.DisplayName -eq $entry.DisplayName })
            $afterValue = if ($after.Count -gt 0) { "$($after[0].DisplayValue)" } else { '<свойства нет>' }

            if ($applyCode -ne 0) {
                # Отказ службы — это не провал проверки: свойство мог не принять драйвер. Но доказательством
                # записи такой прогон не считается, и в отчёте сказано именно это.
                Ann 'warning' "запись свойства NIC не подтверждена: служба ответила отказом на $($chosen.Code), в системе «$afterValue» — доказательством не считаем"
                Add-Proof "Свойство NIC «$($entry.DisplayName)»: запись не подтверждена — служба ответила отказом (в системе «$afterValue»). Доказательством не считаем."
                $reason = ((($apply.Output -split "`r?`n") | Where-Object { $_.Trim() } | Select-Object -Last 3) -join ' / ')
                if ($reason) { Add-Proof "Ответ службы на $($chosen.Code): $reason" }
            }
            else {
                Ann 'notice' "NIC после применения: $($entry.DisplayName) = «$afterValue» (ожидалось Disabled)"
                Add-Proof "Свойство NIC «$($entry.DisplayName)» на «$($activeAdapter.Name)»: было «$before», служба применила $($chosen.Code), своим Get-NetAdapterAdvancedProperty видно «$afterValue»."
                if ($afterValue -ne 'Disabled') {
                    Note-Failure "служба сказала «применено», а свойство NIC осталось «$afterValue» (ожидалось Disabled)"
                }

                if ((Run-Smoke @('--rollback-only') 'Admin --rollback-only (после свойства NIC)') -ne 0) {
                    Note-Failure 'admin --rollback-only (после свойства NIC)'
                }

                $restored = @(Get-NetAdapterAdvancedProperty -Name $activeAdapter.Name -ErrorAction SilentlyContinue |
                    Where-Object { $_.DisplayName -eq $entry.DisplayName })
                $restoredValue = if ($restored.Count -gt 0) { "$($restored[0].DisplayValue)" } else { '<свойства нет>' }
                Ann 'notice' "NIC после отката: $($entry.DisplayName) = «$restoredValue» (было «$before»)"
                Add-Proof "Откат свойства NIC: «$($entry.DisplayName)» вернулось к «$restoredValue» (до опыта «$before»)."
                if ($restoredValue -ne $before) {
                    Note-Failure "откат не вернул свойство NIC: «$restoredValue», а было «$before»"
                }
            }
        }
    }
    # 8) Устойчивость службы. Установщик прописывает восстановление (sc failure … restart/60000),
    #    и это надо доказать, а не пообещать: убиваем процесс службы и ждём, поднимет ли Windows
    #    её сама. Затем проверяем, что канал снова отвечает и журнал продолжает писаться.
    $svc = Get-Service -Name CustomTweakByDoxaiz -ErrorAction SilentlyContinue
    if (-not $svc) {
        Note-Failure 'служба CustomTweakByDoxaiz не найдена перед опытом с падением'
    } else {
        $serviceProcess = Get-Process -Name 'CustomTweakByDoxaiz.Service' -ErrorAction SilentlyContinue | Select-Object -First 1
        $logBefore = if (Test-Path $serviceLog) { (Get-Item $serviceLog).Length } else { -1 }
        if (-not $serviceProcess) {
            Note-Failure 'процесс службы не найден — падение не сыграть'
        } else {
            $pidBefore = $serviceProcess.Id
            Stop-Process -Id $pidBefore -Force -ErrorAction SilentlyContinue
            Add-Proof "Служба: процесс $pidBefore убит принудительно — смотрю, поднимет ли Windows её сама."

            $restartWatch = [Diagnostics.Stopwatch]::StartNew()
            $restarted = $null
            while ($restartWatch.Elapsed.TotalSeconds -lt 150) {
                Start-Sleep -Seconds 5
                $svc.Refresh()
                if ($svc.Status -eq 'Running') {
                    $newProcess = Get-Process -Name 'CustomTweakByDoxaiz.Service' -ErrorAction SilentlyContinue |
                        Where-Object { $_.Id -ne $pidBefore } | Select-Object -First 1
                    if ($newProcess) { $restarted = $newProcess; break }
                }
            }
            $restartWatch.Stop()

            if (-not $restarted) {
                Add-Proof 'Служба: после принудительного падения сама не поднялась — восстановление не сработало.'
                Note-Failure 'служба не поднялась сама после падения (sc failure restart/60000 не сработал)'
            } else {
                $seconds = [math]::Round($restartWatch.Elapsed.TotalSeconds)
                Add-Proof "Служба: после принудительного падения поднялась сама через ~$seconds с (новый процесс $($restarted.Id)), статус Running."
            }

            if ((Run-Smoke @('--expect-identity') 'Admin --expect-identity (после падения службы)') -ne 0) {
                Note-Failure 'канал не ответил после автоподъёма службы'
            } else {
                Add-Proof 'Служба: после автоподъёма канал отвечает тем же разговором, что и до падения.'
            }

            if ($logBefore -ge 0 -and (Test-Path $serviceLog)) {
                $logAfter = (Get-Item $serviceLog).Length
                Add-Proof "Служба: журнал службы после падения $logBefore → $logAfter байт."
            }
        }
    }

    # 9) Ротация журнала: предел 5 МБ, держим три файла. Ждать, пока служба сама напишет пять
    #    мегабайт, в CI бессмысленно, поэтому журнал раздувается заранее, а служба при первой же
    #    записи обязана его повернуть — это и есть проверяемое поведение.
    if (Test-Path $serviceLog) {
        $limitBytes = 5 * 1MB
        $copiesBefore = @(Get-ChildItem "$serviceLog.*" -ErrorAction SilentlyContinue).Count

        Stop-Service -Name CustomTweakByDoxaiz -Force -ErrorAction SilentlyContinue
        (Get-Service -Name CustomTweakByDoxaiz).WaitForStatus('Stopped', [TimeSpan]::FromSeconds(30))

        $filler = [Text.Encoding]::UTF8.GetBytes(('C7 проверка ротации журнала — строка заполнитель' + "`r`n") * 2048)
        $written = (Get-Item $serviceLog).Length
        $stream = [IO.File]::Open($serviceLog, 'Append', 'Write', 'ReadWrite')
        try {
            while ($written -lt ($limitBytes + 200KB)) {
                $stream.Write($filler, 0, $filler.Length)
                $written += $filler.Length
            }
        } finally {
            $stream.Dispose()
        }
        $sizeFull = (Get-Item $serviceLog).Length
        Add-Proof "Журнал службы раздут до $sizeFull байт при пределе $limitBytes — служба при следующей записи обязана его повернуть."

        Start-Service -Name CustomTweakByDoxaiz
        (Get-Service -Name CustomTweakByDoxaiz).WaitForStatus('Running', [TimeSpan]::FromSeconds(90))
        if ((Run-Smoke @('--expect-identity') 'Admin --expect-identity (после раздувания журнала)') -ne 0) {
            Note-Failure 'после раздувания журнала канал не ответил'
        }
        Start-Sleep -Seconds 2

        $copies = @(Get-ChildItem "$serviceLog.*" -ErrorAction SilentlyContinue | Sort-Object Name)
        $sizeAfter = (Get-Item $serviceLog).Length
        $copyNames = ($copies | ForEach-Object { "$($_.Name)=$($_.Length)" }) -join ', '
        Add-Proof "Журнал службы после первой записи: service.log=$sizeAfter байт; копии: $(if ($copyNames) { $copyNames } else { 'нет' })."

        if ($copies.Count -eq 0) {
            Note-Failure 'журнал не повернулся: файлов service.log.N нет'
        } elseif ($sizeAfter -gt $limitBytes) {
            Note-Failure "журнал после поворота всё ещё больше предела: $sizeAfter байт"
        } else {
            Add-Proof "Ротация подтверждена: копий было $copiesBefore, стало $($copies.Count); текущий журнал снова меньше предела."
        }
    }

    # 10) Отчёт о падении. Отчёты окна лежат в папке пользователя (%LOCALAPPDATA%), а не в общей папке
    #     службы: писать в ProgramData обычному пользователю больше нельзя — установщик закрыл ту папку
    #     (система и администраторы полные, пользователи только чтение). Проверяется на установленной
    #     программе: она запускается в диагностическом режиме и пишет отчёт тем же кодом, что и
    #     настоящая ошибка, — отличается только исключение.
    $crashDir = Join-Path $env:LOCALAPPDATA 'CustomTweakByDoxaiz\crash'
    $appExe = Join-Path $installDir 'CustomTweakByDoxaiz.exe'
    if (-not (Test-Path $appExe)) {
        Note-Failure "программа не найдена для опыта с отчётом о падении: $appExe"
    } else {
        # Только отчёты: рядом лежит repeats.tsv — список повторов, он не отчёт и не «свежий файл».
        $crashBefore = @(Get-ChildItem $crashDir -File -Filter 'crash-*.txt' -ErrorAction SilentlyContinue | ForEach-Object { $_.Name })
        $appRun = Start-Process $appExe -ArgumentList '--crash-report' -Wait -PassThru
        Write-Host "-- программа --crash-report exit: $($appRun.ExitCode)"
        Start-Sleep -Seconds 1

        $crashFiles = @(Get-ChildItem $crashDir -File -Filter 'crash-*.txt' -ErrorAction SilentlyContinue | Sort-Object LastWriteTime -Descending)
        $fresh = $crashFiles | Where-Object { $crashBefore -notcontains $_.Name } | Select-Object -First 1
        if (-not $fresh) {
            Note-Failure "после опыта в $crashDir не появилось нового отчёта"
            Add-Proof "Отчёт о падении: нового файла в $crashDir не появилось."
        } else {
            $head = (Get-Content $fresh.FullName -TotalCount 3 -ErrorAction SilentlyContinue) -join ' / '
            $hasMarker = Select-String -Path $fresh.FullName -SimpleMatch 'C7: проверочное исключение' -Quiet
            Add-Proof "Отчёт о падении: появился файл $($fresh.Name) ($($fresh.Length) байт) в $crashDir; первая строка «$head»."
            if (-not $hasMarker) {
                Note-Failure "в отчёте $($fresh.Name) нет текста проверочного исключения — файл не тот"
            } else {
                Add-Proof 'Отчёт о падении: в файле есть текст исключения, значит писал его настоящий обработчик, а не заглушка.'
            }
        }
    }

    # 11) Пинг: реально ли набор понижает задержку. Это главный вопрос покупателя, и отвечать
    #     на него словами нельзя. Меряем сами до и после применения набора «низкий пинг» и судим
    #     по 95 % доверительному интервалу разницы медиан: выигрыш меньше половины миллисекунды
    #     считается шумом, и в отчёте так и написано.
    # Порог значимости — одно число на весь опыт: им же сравниваем, его же и называем в тексте.
    # Раньше 0,5 было вписано трижды, и правка одного места оставляла остальные врать.
    $thresholdMs = 0.5
    $thresholdText = $thresholdMs.ToString([System.Globalization.CultureInfo]::InvariantCulture).Replace('.', ',')
    $pingTarget = '1.1.1.1'
    $probeName = 'ICMP'
    $pingBefore = @(Get-RttSamples $pingTarget 15)
    if ($pingBefore.Count -lt 8) {
        # ICMP закрыт — переходим на TCP-рукопожатие, как это делает сама программа.
        $probeName = 'TCP-рукопожатие'
        $pingBefore = @(Get-TcpRttSamples $pingTarget 443 15)
        Add-Proof "Пинг: ICMP на $pingTarget закрыт ($($pingBefore.Count) откликов не хватило) — меряю TCP-рукопожатием, как это делает программа."
    }
    if ($pingBefore.Count -lt 8) {
        Add-Proof "Пинг: до опыта получено $($pingBefore.Count) откликов ($probeName) на $pingTarget — для честного сравнения мало, опыт пропущен."
    } else {
        # Где именно задержка: до шлюза — это часть, которая остаётся на вашей стороне (кабель,
        # Wi-Fi, роутер). Всё сверх неё задаёт провайдер и маршрут, и настройки Windows её не
        # сокращают. Без этого числа «пинг не снизился» читается как «программа не сработала»,
        # хотя чаще означает «время уходит дальше вашего роутера».
        $gateway = ''
        try {
            $defaultRoute = @(Get-NetRoute -AddressFamily IPv4 -DestinationPrefix '0.0.0.0/0' -ErrorAction Stop |
                Sort-Object RouteMetric | Select-Object -First 1)
            if ($defaultRoute.Count -gt 0) { $gateway = [string]$defaultRoute[0].NextHop }
        } catch { $gateway = '' }
        $firstHopMs = $null
        if ($gateway) {
            $hopSamples = @(Get-RttSamples $gateway 15)
            if ($hopSamples.Count -ge 8) {
                $firstHopMs = Get-MedianValue $hopSamples
                Add-Proof "Первый шаг: до шлюза $gateway медиана $([Math]::Round($firstHopMs, 2)) мс по $($hopSamples.Count) откликам ICMP — это часть пути на вашей стороне; всё сверх неё задаёт провайдер и маршрут, и настройки Windows её не сокращают."
            } else {
                Add-Proof "Первый шаг: шлюз $gateway не ответил на ICMP ($($hopSamples.Count) откликов) — разделить задержку на «свою» и «путь» нечем, и выдумывать её мы не будем."
            }
        } else {
            Add-Proof 'Первый шаг: шлюз по умолчанию не найден — разделить задержку на «свою» и «путь» нечем.'
        }
        $beforeMedian = Get-MedianValue $pingBefore
        Add-Proof "Пинг до твиков: медиана $([Math]::Round($beforeMedian, 2)) мс по $($pingBefore.Count) откликам ($probeName) на $pingTarget."

        # Холостой опыт: вторая серия подряд, между сериями ничего не меняли. Это проверка самого
        # метода на живой сети — там, где условий не меняли, выигрыш заявляться не должен, — и заодно
        # шум этой машины: интервал, который метод показывает сам себе.
        $pingQuiet = if ($probeName -eq 'ICMP') { @(Get-RttSamples $pingTarget 15) } else { @(Get-TcpRttSamples $pingTarget 443 15) }
        if ($pingQuiet.Count -lt 8) {
            Add-Proof "Холостой опыт: вторая серия дала $($pingQuiet.Count) откликов ($probeName) — для сравнения мало, холостой опыт не засчитан."
        } else {
            $quietMedian = Get-MedianValue $pingQuiet
            $quietCi = Get-MedianDifferenceCi $pingBefore $pingQuiet
            $quietLow = [Math]::Round($quietCi[0], 2)
            $quietHigh = [Math]::Round($quietCi[1], 2)
            # Правило то же, что и в опыте с твиками: сначала интервал, потом порог. Краснеть из-за
            # этого прогон не должен — на общей сети между двумя сериями мог измениться фон, и это
            # наблюдение, а не поломка метода. Обещать выигрыш там, где ничего не меняли, — вот что
            # было бы поломкой, и её мы называем прямо.
            if ($quietCi[0] -gt $thresholdMs) {
                $quietVerdict = 'метод заявил выигрыш там, где ничего не меняли — значит фон на машине изменился между сериями, и опыт с твиками на таком фоне ничего не докажет'
            } elseif ($quietCi[1] -lt (-$thresholdMs)) {
                $quietVerdict = 'метод заявил рост задержки там, где ничего не меняли — значит фон на машине изменился между сериями'
            } else {
                $quietVerdict = 'выигрыш не заявлен — так и должно быть: условий не меняли'
            }
            # Откуда взялся порог: у ICMP-отклика шаг — целая миллисекунда, и меньше половины шага
            # замер не различает. У TCP-замера шаг мельче, но порог всё равно нужен: интервал
            # отсекает шум, а порог — мелочь, с которой нечего делать.
            $thresholdWhy = if ($probeName -eq 'ICMP') {
                "Порог $thresholdText мс — половина шага целочисленного ICMP-отклика: различия меньше него замер не различает. Он не подменяет интервал, а отсекает мелочь."
            } else {
                "Порог $thresholdText мс — нижняя планка: интервал отсекает шум, а порог не даёт назвать выигрышем разницу, с которой нечего делать."
            }
            Add-Proof "Холостой опыт: две серии подряд ($($pingBefore.Count) и $($pingQuiet.Count) откликов, $probeName) без изменений между ними — медианы $([Math]::Round($beforeMedian, 2)) и $([Math]::Round($quietMedian, 2)) мс, разница медиан (до − после) = $([Math]::Round($beforeMedian - $quietMedian, 2)) мс, 95 % ДИ: от $quietLow до $quietHigh мс; $quietVerdict. $thresholdWhy"
        }

        # Состав опыта берётся из каталога, а не вписывается руками. Раньше здесь стояли три кода,
        # выбранные проверкой: TcpAckFrequency (вторая половина отключения задержанных подтверждений)
        # в них не было вовсе, зато были MMCSS_NETWORK_THROTTLING и TCP_AUTOTUNING_NORMAL, которые
        # снижения задержки не заявляют. То есть опубликованное доказательство мерило не тот набор,
        # который человек получает кнопкой, и не тот эффект, который программа обещает.
        # Теперь берутся твики набора «низкий пинг», которые сами заявляют снижение задержки
        # (направление влияния на пинг — −1) и пишутся реестром или netsh. Свойства драйвера NIC и
        # MTU подынтерфейса зависят от машины и драйвера — их проверяют отдельные опыты, а в замер
        # задержки они попадали бы «не поддерживается» и валили весь опыт.
        $pingTweakCodes = @()
        $catalogPath = Join-Path (Get-Location) 'docs/catalog.json'
        if (Test-Path $catalogPath) {
            try {
                $catalogJson = Get-Content $catalogPath -Raw -Encoding utf8 | ConvertFrom-Json
                $lowPingPreset = @($catalogJson.presets | Where-Object { $_.preset -eq 'LowLatencyGaming' }) | Select-Object -First 1
                if ($lowPingPreset) {
                    $presetCodes = @($lowPingPreset.tweakCodes)
                    $pingTweakCodes = @($catalogJson.tweaks |
                        Where-Object {
                            ($presetCodes -contains $_.code) -and
                            ($null -ne $_.ping) -and ([int]$_.ping -lt 0) -and
                            (($_.mechanism -eq 'Registry') -or ($_.mechanism -eq 'NetshCommand'))
                        } |
                        ForEach-Object { [string]$_.code })
                    $idleCount = $presetCodes.Count - $pingTweakCodes.Count
                    Add-Proof "Пинг: опыт применяет $($pingTweakCodes.Count) твика набора «низкий пинг», которые сами заявляют снижение задержки и пишутся реестром или netsh ($($pingTweakCodes -join ', ')); остальные $idleCount твиков набора либо задержку не обещают, либо зависят от драйвера — их в замер не берём."
                }
            } catch { Write-Host "catalog note: $($_.Exception.Message)" }
        }
        if ($pingTweakCodes.Count -eq 0) {
            Add-Proof 'Пинг: состав набора «низкий пинг» не прочитан из каталога — опыт с твиками пропущен, чтобы не проверять набор, придуманный проверкой.'
        } else {
            # Обмены мелкими пакетами: единственный замер, на котором видно работу Нейгла.
            # Обменов на серию вдвое больше, чем у пинга: сеть сборочной машины общая и шумит, а эффект
            # здесь меньше — на 15 обменах интервал выходил то значимым (1,03–4,67 мс), то нет (0,27–5,32).
            # Больше обменов — уже интервал; выдумывать от этого ничего не начинаем, правило то же.
            $exchangeCount = 31
            # Сначала эхо-сервер — он возвращает каждый байт, и это самый чистый случай. На сборочной
            # сети порт 4242 закрыт (опыт это показал: 0 откликов), поэтому есть второй способ —
            # два коротких запроса подряд по одному соединению: с Нейглом второй ждёт подтверждения
            # первого, и второй ответ приходит на круг позже. Рукопожатие выше этого не показывает.
            $exchangeKind = ''
            $exchangeTarget = ''
            $exchangeHost = ''
            $exchangeBefore = @(Get-PipelinedEchoSamples 'tcpbin.com' 4242 $exchangeCount)
            if ($exchangeBefore.Count -ge 8) {
                $exchangeKind = 'echo'
                $exchangeTarget = 'эхо-сервер tcpbin.com:4242'
            } else {
                foreach ($httpHost in @('example.com', 'github.com')) {
                    $httpTry = @(Get-PipelinedHttpSamples $httpHost 80 $exchangeCount)
                    if ($httpTry.Count -ge 8) {
                        $exchangeKind = 'http'
                        $exchangeHost = $httpHost
                        $exchangeTarget = "два запроса подряд на ${httpHost}:80"
                        $exchangeBefore = $httpTry
                        break
                    }
                }
            }
            if ($exchangeBefore.Count -lt 8) {
                Add-Proof "Обмен мелкими пакетами: ни эхо-сервер, ни два запроса подряд не дали откликов ($($exchangeBefore.Count)) — этот замер пропущен. Рукопожатие выше меряется отдельно, и Нейгла в нём нет."
            } else {
                $exchangeBeforeMedian = Get-MedianValue $exchangeBefore
                Add-Proof "Обмен мелкими пакетами до твиков ($exchangeTarget): медиана $([Math]::Round($exchangeBeforeMedian, 2)) мс по $($exchangeBefore.Count) обменам «две мелкие отправки подряд, затем ответ на каждую». Здесь Нейгл и участвует: с ним вторая отправка ждёт подтверждения, и это лишний круг до сервера."

                # Холостой опыт и здесь: вторая серия подряд тем же способом, между сериями ничего не
                # меняли. Без него «выигрыш значим» могло бы означать просто «сеть в этот момент была
                # другой» — и проверка заявляла бы выигрыш там, где ничего не меняли.
                $exchangeQuiet = if ($exchangeKind -eq 'echo') {
                    @(Get-PipelinedEchoSamples 'tcpbin.com' 4242 $exchangeCount)
                } else {
                    @(Get-PipelinedHttpSamples $exchangeHost 80 $exchangeCount)
                }
                if ($exchangeQuiet.Count -lt 8) {
                    Add-Proof "Холостой опыт по мелким отправкам: вторая серия дала $($exchangeQuiet.Count) откликов — сравнить нечего, холостой опыт не засчитан."
                } else {
                    $exchangeQuietCi = Get-MedianDifferenceCi $exchangeBefore $exchangeQuiet
                    $exchangeQuietLow = [Math]::Round($exchangeQuietCi[0], 2)
                    $exchangeQuietHigh = [Math]::Round($exchangeQuietCi[1], 2)
                    $exchangeQuietVerdict = if ($exchangeQuietCi[0] -gt $thresholdMs) {
                        'метод заявил выигрыш там, где ничего не меняли — значит фон на машине изменился между сериями, и опыт с твиками на таком фоне ничего не докажет'
                    } elseif ($exchangeQuietCi[1] -lt (-$thresholdMs)) {
                        'метод заявил рост задержки там, где ничего не меняли — значит фон на машине изменился между сериями'
                    } else {
                        'выигрыш не заявлен — так и должно быть: условий не меняли'
                    }
                    Add-Proof "Холостой опыт по мелким отправкам: две серии подряд без изменений между ними ($($exchangeBefore.Count) и $($exchangeQuiet.Count) обменов) — медианы $([Math]::Round($exchangeBeforeMedian, 2)) и $([Math]::Round((Get-MedianValue $exchangeQuiet), 2)) мс, 95 % ДИ: от $exchangeQuietLow до $exchangeQuietHigh мс; $exchangeQuietVerdict."
                }
            }
            $applyResult = Run-SmokeCapture @('--apply-hold', "--tweaks=$($pingTweakCodes -join ',')") "Admin --apply-hold (низкий пинг: $($pingTweakCodes.Count) твиков из каталога)"
            $applyText = [string]$applyResult.Output
            # «Не поддерживается этой версией Windows» — не провал проверки, а факт о машине: так
            # ответила сама система. Но и молчать нельзя — иначе «применено» означало бы и то, и другое.
            $skippedCodes = @([regex]::Matches($applyText, '(?m)^твик\s+(\S+):.*SkippedUnsupported') | ForEach-Object { $_.Groups[1].Value })
            $hardCodes = @([regex]::Matches($applyText, '(?m)^ПРОВАЛ: твик\s+(\S+)') | ForEach-Object { $_.Groups[1].Value } |
                Where-Object { $skippedCodes -notcontains $_ })
            $unexplained = ($applyResult.Code -ne 0) -and ($hardCodes.Count -eq 0) -and ($skippedCodes.Count -eq 0)
            if ($unexplained -or $hardCodes.Count -gt 0) {
                Note-Failure "admin --apply-hold (низкий пинг) exit=$($applyResult.Code): не применено без объяснения — $($hardCodes -join ', ')"
            } else {
                if ($skippedCodes.Count -gt 0) {
                    Add-Proof "Пинг: на этой машине не поддерживается — $($skippedCodes -join ', ') (так ответила сама Windows); остальные твики набора применены и подтверждены, замер продолжается."
                } else {
                    Add-Proof "Пинг: применены и подтверждены системой все $($pingTweakCodes.Count) твика набора, которые заявляют снижение задержки."
                }
            }
            # Куда легла запись. Твик пишется в ветку конкретного интерфейса: если это не тот
            # интерфейс, через который идёт трафик, он не делает ничего — и никакой замер этого не
            # покажет, потому что мерить будет нечего. Проверяем по факту: маршрут по умолчанию даёт
            # индекс интерфейса, реестр — какие ветки получили TcpAckFrequency=1, Get-NetAdapter
            # связывает одно с другим.
            try {
                $defaultRoutes = @(Get-NetRoute -AddressFamily IPv4 -DestinationPrefix '0.0.0.0/0' -ErrorAction Stop |
                    Sort-Object RouteMetric | Select-Object -First 1)
                $trafficIfIndex = if ($defaultRoutes.Count -gt 0) { [int]$defaultRoutes[0].InterfaceIndex } else { -1 }
                $interfacesRoot = 'HKLM:\SYSTEM\CurrentControlSet\Services\Tcpip\Parameters\Interfaces'
                $adapters = @(Get-NetAdapter -ErrorAction SilentlyContinue)
                $writtenTo = @()
                foreach ($key in @(Get-ChildItem $interfacesRoot -ErrorAction SilentlyContinue)) {
                    $props = Get-ItemProperty -Path $key.PSPath -ErrorAction SilentlyContinue
                    if ($null -eq $props -or $null -eq $props.TcpAckFrequency) { continue }
                    if ([int]$props.TcpAckFrequency -ne 1) { continue }
                    $guid = [string]$key.PSChildName
                    $nic = @($adapters | Where-Object { [string]$_.InterfaceGuid -eq $guid })
                    $writtenTo += [pscustomobject]@{
                        Text  = if ($nic.Count -gt 0) { "$($nic[0].Name) (индекс $($nic[0].ifIndex))" } else { "$guid (адаптер не найден)" }
                        Index = if ($nic.Count -gt 0) { [int]$nic[0].ifIndex } else { -1 }
                    }
                }
                $onTraffic = @($writtenTo | Where-Object { $_.Index -eq $trafficIfIndex })
                if ($writtenTo.Count -eq 0) {
                    Add-Proof "Куда легла запись: ни в одной ветке интерфейсов нет TcpAckFrequency=1 — сверять нечего, и делать вид, что твик лёг, мы не будем."
                } elseif ($onTraffic.Count -gt 0) {
                    Add-Proof "Куда легла запись: TcpAckFrequency=1 стоит в $($onTraffic[0].Text) — это тот же интерфейс, что у маршрута по умолчанию (индекс $trafficIfIndex). Значит твик правит канал, по которому действительно идёт трафик, а не соседний."
                } else {
                    Add-Proof "Куда легла запись: TcpAckFrequency=1 стоит в $($writtenTo[0].Text), а маршрут по умолчанию идёт через индекс $trafficIfIndex — это разные интерфейсы, и на канал твик не попал."
                    Note-Failure "твик лёг не на тот интерфейс: записан в $($writtenTo[0].Text), трафик идёт через индекс $trafficIfIndex"
                }
            } catch {
                Add-Proof "Куда легла запись: сверить не удалось — $($_.Exception.Message)"
            }
            if ($exchangeBefore.Count -ge 8) {
                $exchangeAfter = if ($exchangeKind -eq 'echo') {
                    @(Get-PipelinedEchoSamples 'tcpbin.com' 4242 $exchangeCount)
                } else {
                    @(Get-PipelinedHttpSamples $exchangeHost 80 $exchangeCount)
                }
                if ($exchangeAfter.Count -lt 8) {
                    Add-Proof "Обмен мелкими пакетами: после твиков пришло $($exchangeAfter.Count) откликов — сравнение невозможно, этот замер не засчитан."
                } else {
                    $exchangeAfterMedian = Get-MedianValue $exchangeAfter
                    $exchangeCi = Get-MedianDifferenceCi $exchangeBefore $exchangeAfter
                    $exchangeLow = [Math]::Round($exchangeCi[0], 2)
                    $exchangeHigh = [Math]::Round($exchangeCi[1], 2)
                    Add-Proof "Обмен мелкими пакетами после твиков ($exchangeTarget): медиана $([Math]::Round($exchangeAfterMedian, 2)) мс по $($exchangeAfter.Count) обменам; разница медиан (до − после) = $([Math]::Round($exchangeBeforeMedian - $exchangeAfterMedian, 2)) мс, 95 % ДИ: от $exchangeLow до $exchangeHigh мс. Правило то же, что у пинга: тот же бутстрэп, то же зерно, тот же порог $thresholdText мс."
                    if ($exchangeCi[0] -gt $thresholdMs) {
                        Add-Proof "Вывод по мелким отправкам: выигрыш значим — нижняя граница интервала выше порога $thresholdText мс. Условие, при котором это верно: две мелкие отправки подряд по одному TCP-соединению, вторая больше не ждёт подтверждения первой."
                    } elseif ($exchangeCi[1] -lt (-$thresholdMs)) {
                        Add-Proof "Вывод по мелким отправкам: на этой машине стало медленнее (верхняя граница интервала ниже −$thresholdText мс). Это наблюдение одного прогона на общей сети, а не приговор твику."
                    } else {
                        Add-Proof "Вывод по мелким отправкам: разница в пределах шума — нижняя граница интервала не выше порога $thresholdText мс. Условие, при котором выигрыш был бы виден: две мелкие отправки подряд, вторая ждёт подтверждения первой; здесь она этого не показала."
                    }
                }
            }
            $pingAfter = if ($probeName -eq 'ICMP') { @(Get-RttSamples $pingTarget 15) } else { @(Get-TcpRttSamples $pingTarget 443 15) }
            if ($pingAfter.Count -lt 8) {
                Add-Proof "Пинг: после твиков получено $($pingAfter.Count) откликов — сравнение невозможно, опыт не засчитан."
                Note-Failure 'после применения набора слишком мало откликов ICMP для сравнения'
            } else {
                $afterMedian = Get-MedianValue $pingAfter
                $ci = Get-MedianDifferenceCi $pingBefore $pingAfter
                # Два знака после запятой: при одном «от 0,1 до 0,1 мс» выглядит как ошибка,
                # хотя это настоящий узкий интервал вокруг +0,08 мс.
                $low = [Math]::Round($ci[0], 2)
                $high = [Math]::Round($ci[1], 2)
                # Если все пересэмплы дали одну и ту же разницу, интервал вырождается в точку.
                # Это не поломка расчёта, а следствие того, что задержка почти не менялась;
                # так и говорим, иначе «от −0,07 до −0,07» читается как ошибка.
                $ciText = if ($low -eq $high) {
                    "интервал вырожден (все пересэмплы дали одну и ту же разницу) — точность ограничена шагом замера"
                } else {
                    "95 % ДИ: от $low до $high мс"
                }
                Add-Proof "Пинг после твиков: медиана $([Math]::Round($afterMedian, 2)) мс по $($pingAfter.Count) откликам ($probeName); разница медиан (до − после) = $([Math]::Round($beforeMedian - $afterMedian, 2)) мс, $ciText. Интервал считается бутстрэпом с фиксированным зерном — те же замеры дают тот же интервал."

                if ($ci[0] -gt $thresholdMs) {
                    Add-Proof "Вывод по пингу: выигрыш значим — даже нижняя граница интервала больше половины миллисекунды, то есть задержка уменьшилась в любом случае, это не шум."
                } elseif ($ci[1] -lt (-$thresholdMs)) {
                    # Это наблюдение, а не приговор: на сборочной машине сеть общая, и рост на полмиллисекунды
                    # чаще объясняется нагрузкой раннера, чем твиком. Прогон из-за этого краснеть не должен —
                    # иначе случайный шум начнёт «доказывать» вред программы.
                    Add-Proof "Вывод по пингу: на этой машине задержка выросла (верхняя граница интервала ниже −$thresholdText мс). Это наблюдение одного прогона на общей сети, а не приговор твику — но и не выигрыш: так и пишем."
                } else {
                    $splitText = if ($null -ne $firstHopMs) {
                        " Из $([Math]::Round($afterMedian, 2)) мс до $pingTarget на вашу сторону (до шлюза $gateway) приходится $([Math]::Round($firstHopMs, 2)) мс; остальное — путь до цели, и его не сократить настройками Windows."
                    } else { '' }
                    Add-Proof "Вывод по пингу: разница в пределах шума — нижняя граница интервала не выше порога $thresholdText мс, выигрыша на этой машине нет. Программа не обещает его там, где его нет.$splitText"
                }
            }
        }
        if ((Run-Smoke @('--rollback-only') 'Admin --rollback-only (после опыта с пингом)') -ne 0) {
            Note-Failure 'admin --rollback-only (после опыта с пингом)'
        }
    }

    # 12) Главная кнопка: «найти игру и следить за ней всё время, пока игра идёт». На сборочной
    #     машине игр нет, поэтому честный исход — отказ до любых изменений. Проверяем именно
    #     честность: кнопка не выдаёт пустоту за оптимизацию и ничего не оставляет в системе.
    $routesBefore = @(Get-NetRoute -AddressFamily IPv4 -ErrorAction SilentlyContinue |
        ForEach-Object { "$($_.DestinationPrefix)|$($_.NextHop)|$($_.InterfaceIndex)" } | Sort-Object)
    $live = Run-SmokeCapture @('--realtime') 'Admin --realtime (кнопка живого поиска)'
    $liveText = [string]$live.Output
    $foundHonest = $liveText -match '(?i)не найдена|не нашл|Ничего не изменено|отказ'
    if ($live.Code -eq 0) {
        Add-Proof 'Живой поиск: игра найдена, оптимизация запущена и остановлена этим же опытом — следов не осталось.'
    } elseif ($foundHonest) {
        # Причину не додумываем: цитируем то, что назвала служба. В прошлый раз в тексте стояло
        # «игры нет», а отказ был по другой причине — доказательство не должно утверждать больше,
        # чем видно в ответе.
        $line = ($liveText -split "`n" | Where-Object { $_ -match 'Старт:|ОТКАЗ' } | Select-Object -First 1)
        if (-not $line) { $line = ($liveText -split "`n" | Where-Object { $_.Trim() } | Select-Object -First 2) -join ' / ' }
        Add-Proof "Живой поиск: кнопка отказалась до любых изменений — причина названа службой: $line"
    } else {
        Note-Failure "живой поиск завершился непонятно (exit=$($live.Code)): $liveText"
    }

    $routesAfter = @(Get-NetRoute -AddressFamily IPv4 -ErrorAction SilentlyContinue |
        ForEach-Object { "$($_.DestinationPrefix)|$($_.NextHop)|$($_.InterfaceIndex)" } | Sort-Object)
    if (($routesBefore -join ';') -eq ($routesAfter -join ';')) {
        Add-Proof "Живой поиск: таблица маршрутов до и после одинаковая ($($routesAfter.Count) записей) — кнопка ничего не оставила."
    } else {
        Note-Failure 'после живого поиска таблица маршрутов изменилась — остались следы'
    }

    # 13) Кнопка «Измерить пути» — это и есть поиск лучших маршрутов: служба находит игру, добавляет
    #     временные маршруты через найденные узлы, меряет каждый путь двумя сериями вперемешку и
    #     снимает их. Сначала узел создаёт себе сама проверка (13а), потом шаг повторяется без узла:
    #     так видно и работу с настоящим шлюзом, и честный отказ, когда узлов нет вовсе.
    $measureBefore = @(Get-NetRoute -AddressFamily IPv4 -ErrorAction SilentlyContinue |
        ForEach-Object { "$($_.DestinationPrefix)|$($_.NextHop)|$($_.InterfaceIndex)" } | Sort-Object)
    # 13а) Своими руками создаём то, чего на сборочной машине нет: узел маршрутизации.
    #      До этого шаг упирался в честный отказ «в настройках нет ни одного узла» и до самого
    #      замера не доходил. Узел берётся настоящий — шлюз по умолчанию из таблицы маршрутов,
    #      а не выдуманный адрес; настройки возвращаются побайтно, что бы ни случилось.
    $settingsPath = Join-Path $env:ProgramData 'CustomTweakByDoxaiz\settings.json'
    $settingsDir = Split-Path -Parent $settingsPath
    $settingsExisted = Test-Path -LiteralPath $settingsPath
    $settingsBytes = if ($settingsExisted) { [System.IO.File]::ReadAllBytes($settingsPath) } else { $null }
    $gateway = $null
    try {
        $defaultRoute = Get-NetRoute -DestinationPrefix '0.0.0.0/0' -ErrorAction SilentlyContinue |
            Where-Object { $_.NextHop -and $_.NextHop -ne '0.0.0.0' } |
            Sort-Object RouteMetric | Select-Object -First 1
        if ($defaultRoute) { $gateway = [string]$defaultRoute.NextHop }
    } catch { Write-Host "шлюз не прочитался: $($_.Exception.Message)" }

    if ($gateway) {
        try {
            if (-not (Test-Path -LiteralPath $settingsDir)) { New-Item -ItemType Directory -Force -Path $settingsDir | Out-Null }
            $settings = $null
            if ($settingsExisted) {
                try { $settings = [System.IO.File]::ReadAllText($settingsPath) | ConvertFrom-Json } catch { $settings = $null }
            }
            if ($null -eq $settings) { $settings = [pscustomobject]@{} }
            $node = [pscustomobject]@{ Address = $gateway; Name = 'Шлюз проверки'; SourceRu = 'проверка C7: настоящий шлюз системы по умолчанию' }
            $settings | Add-Member -NotePropertyName 'RoutingNodes' -NotePropertyValue @($node) -Force
            $settings | Add-Member -NotePropertyName 'RoutingDefaultNode' -NotePropertyValue $gateway -Force
            $json = $settings | ConvertTo-Json -Depth 12
            [System.IO.File]::WriteAllText($settingsPath, $json, (New-Object System.Text.UTF8Encoding($false)))

            # Проверяем собственный файл до замера: если «RoutingNodes» уйдёт объектом вместо
            # списка, служба честно скажет «нет ни одного узла» — и в доказательствах окажется
            # ложь «узел создан». Это ловим здесь, а не по кривому отказу службы.
            $written = $null
            try { $written = [System.IO.File]::ReadAllText($settingsPath) | ConvertFrom-Json } catch { $written = $null }
            if ($null -eq $written -or -not $written.RoutingNodes -or @($written.RoutingNodes).Count -lt 1) {
                Note-Failure 'узел записан, но списка RoutingNodes в файле нет — замер не состоится'
            }
            Add-Proof "Измерение путей: проверка сама создала себе узел — настоящий шлюз системы $gateway (взят из таблицы маршрутов, не выдуман)."

            # 13а-2) Второе, чего на сборочной машине нет: живой поток игры. Служба ищет игру
            #        по таблице соединений при каждом запросе, поэтому перезапуск не нужен —
            #        достаточно процесса с именем клиента игры и соединённой UDP-розетки на
            #        публичный адрес. Так же, как в живой проверке G1.
            $gameDir = Join-Path $env:TEMP 'pf-c7-game'
            $game = $null
            try {
                Remove-Item $gameDir -Recurse -Force -ErrorAction SilentlyContinue
                New-Item -ItemType Directory -Force $gameDir | Out-Null
                $shellPath = Join-Path $env:SystemRoot 'System32\WindowsPowerShell\v1.0\powershell.exe'
                if (-not (Test-Path $shellPath)) { $shellPath = (Get-Process -Id $PID).Path }
                $gameExe = Join-Path $gameDir 'FortniteClient-Win64-Shipping.exe'
                Copy-Item $shellPath $gameExe -Force

                $gameScript = Join-Path $gameDir 'send-udp.ps1'
                @'
param([string]$Target, [int]$Port, [int]$Seconds = 240)
$ErrorActionPreference = 'SilentlyContinue'
# Розетка соединяется: у несоединённой UDP-розетки в таблице соединений нет удалённого адреса,
# и службе видеть нечего (это уже стоило одного ложного падения в G1).
$udp = New-Object System.Net.Sockets.UdpClient
try { $udp.Connect($Target, $Port) } catch { exit 3 }
$bytes = [byte[]](1..8)
$deadline = (Get-Date).AddSeconds($Seconds)
while ((Get-Date) -lt $deadline) {
    try { $udp.Send($bytes, $bytes.Length) | Out-Null } catch { }
    Start-Sleep -Milliseconds 250
}
'@ | Set-Content $gameScript -Encoding utf8

                $game = Start-Process -FilePath $gameExe -PassThru -WindowStyle Hidden -ArgumentList @(
                    '-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', $gameScript,
                    '-Target', '1.1.1.1', '-Port', '9005', '-Seconds', '240')
                Start-Sleep -Seconds 5
                $gameAlive = $game -and -not $game.HasExited
                Add-Proof ("Измерение путей: проверка подняла живой поток игры — процесс " +
                    "«FortniteClient-Win64-Shipping.exe», соединённая UDP-розетка на 1.1.1.1:9005, " +
                    "процесс жив: $gameAlive.")
            } catch {
                Note-Failure "живой поток игры поднять не удалось: $($_.Exception.Message)"
            }

            $own = Run-SmokeCapture @('--route-measure') 'Admin --route-measure (с узлом, созданным проверкой)'
            $ownText = [string]$own.Output
            $ownLine = ($ownText -split "`n" | Where-Object { $_ -match 'Замер путей|ОТКАЗ' } | Select-Object -First 1)
            if (-not $ownLine) { $ownLine = ($ownText -split "`n" | Where-Object { $_.Trim() } | Select-Object -Last 1) }
            if ($own.Code -eq 0) {
                # Не «замерила успешно», а «выполнила замер и вернула таблицу»: прямой путь до
                # 1.1.1.1 на сборочной машине не измеряется (ICMP и TCP закрыты), и приписывать
                # себе успешный замер было бы неправдой. Ответ службы цитируется дословно.
                Add-Proof "Измерение путей с узлом и живым потоком: служба выполнила замер и вернула таблицу маршрутов — её ответ дословно: $ownLine"
            } elseif ($ownText -match '(?i)нет ни одного узла') {
                Note-Failure "узел есть в файле, но служба его не увидела: $ownLine"
            } elseif ($ownText -match '(?i)игра не найдена|нечего измерять|не нашл|отказ') {
                Add-Proof "Измерение путей с узлом и живым потоком: служба отказалась до любых изменений — причина названа службой: $ownLine"
            } else {
                Note-Failure "измерение путей с узлом завершилось непонятно (exit=$($own.Code)): $ownText"
            }
        } catch {
            Note-Failure "узел для замера создать не удалось: $($_.Exception.Message)"
        } finally {
            # Эмулятор игры останавливаем всегда: после замера он не нужен, а живой процесс
            # с именем игры в системе — это след, которого быть не должно.
            if ($null -ne $game) {
                try { Stop-Process -Id $game.Id -Force -ErrorAction SilentlyContinue } catch { }
                Add-Proof 'Измерение путей: живой поток игры остановлен, процесса от него не осталось.'
            }
            Remove-Item (Join-Path $env:TEMP 'pf-c7-game') -Recurse -Force -ErrorAction SilentlyContinue

            # Возврат побайтно: настройки — чужие данные, и «почти как было» здесь не годится.
            try {
                if ($settingsExisted) {
                    [System.IO.File]::WriteAllBytes($settingsPath, $settingsBytes)
                } elseif (Test-Path -LiteralPath $settingsPath) {
                    Remove-Item -LiteralPath $settingsPath -Force
                }
                $left = if (Test-Path -LiteralPath $settingsPath) {
                    Select-String -LiteralPath $settingsPath -Pattern $gateway -SimpleMatch -ErrorAction SilentlyContinue
                } else { $null }
                if ($left) {
                    Note-Failure 'настройки не вернулись: в файле остался узел, созданный проверкой'
                } else {
                    Add-Proof "Измерение путей: настройки возвращены как были — узла, созданного проверкой, в файле нет."
                }
            } catch {
                Note-Failure "настройки вернуть не удалось: $($_.Exception.Message)"
            }
        }
    } else {
        Note-Failure 'шлюз по умолчанию не найден — узел для замера создать не из чего'
    }

    $measure = Run-SmokeCapture @('--route-measure') 'Admin --route-measure (измерение путей)'
    $measureText = [string]$measure.Output
    if ($measure.Code -eq 0) {
        $summary = ($measureText -split "`n" | Where-Object { $_ -match 'Замер путей' } | Select-Object -First 1)
        Add-Proof "Измерение путей: служба замерила пути и сняла временные маршруты — $summary"
    } elseif ($measureText -match '(?i)игра не найдена|нечего измерять|не нашл|отказ') {
        $line = ($measureText -split "`n" | Where-Object { $_ -match 'Замер путей|ОТКАЗ' } | Select-Object -First 1)
        Add-Proof "Измерение путей: служба отказалась до любых изменений — причина названа службой: $line"
    } else {
        Note-Failure "измерение путей завершилось непонятно (exit=$($measure.Code)): $measureText"
    }

    $measureAfter = @(Get-NetRoute -AddressFamily IPv4 -ErrorAction SilentlyContinue |
        ForEach-Object { "$($_.DestinationPrefix)|$($_.NextHop)|$($_.InterfaceIndex)" } | Sort-Object)
    if (($measureBefore -join ';') -eq ($measureAfter -join ';')) {
        Add-Proof "Измерение путей: таблица маршрутов до и после одинаковая ($($measureAfter.Count) записей) — временных маршрутов не осталось."
    } else {
        Note-Failure 'после измерения путей таблица маршрутов изменилась — остались временные маршруты'
    }

}
catch {
    Ann 'error' "catch at line $($_.InvocationInfo.ScriptLineNumber): $($_.Exception.GetType().Name): $($_.Exception.Message)"
    Note-Failure $_.Exception.Message
}
finally {
    try { Stop-Transcript | Out-Null } catch { Write-Host "transcript stop note: $($_.Exception.Message)" }

    # Safety rollback and account cleanup always run.
    try {
        if (Test-Path $SmokePath) {
            & $SmokePath --rollback-only
            Write-Host "safety --rollback-only exit: $LASTEXITCODE (non-zero is expected when the snapshot is already rolled back)"
        }
    } catch { Write-Host "safety rollback note: $($_.Exception.Message)" }

    if ($pfCreated) {
        & net user $pfUser /delete | Out-Host
        Write-Host 'pfcheck deleted'
    }

    try {
        $uninstaller = Join-Path $installDir 'Uninstall.exe'
        if (Test-Path $uninstaller) {
            $remove = Start-Process $uninstaller -ArgumentList '/S' -Wait -PassThru
            Write-Host "uninstall exit: $($remove.ExitCode)"
        }
    } catch { Write-Host "uninstall note: $($_.Exception.Message)" }
}

# Файл доказательств: его читает шаг релиза и кладёт на страницу выпуска — так живые проверки
# видит не только тот, у кого есть доступ к журналам прогона.
try {
    $proofPath = Join-Path $transcriptDir 'live-proof.md'
    if ($script:proof.Count -gt 0) {
        $script:proof | Set-Content -Path $proofPath -Encoding utf8
        Write-Host "Живых доказательств записано: $($script:proof.Count) → $proofPath"
    }
    else {
        'Живые доказательства в этом прогоне не собраны: проверки не дошли до записи.' | Set-Content -Path $proofPath -Encoding utf8
    }
}
catch {
    Write-Host "proof file note: $($_.Exception.Message)"
}

if ($failures.Count -gt 0) {
    throw ("C7 live checks failed: " + ($failures -join '; '))
}

Write-Host 'C7 live checks: all passed.'
