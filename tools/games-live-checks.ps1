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
#   3) Fortnite: UDP-поток на 9005 → служба называет Fortnite, а не «неизвестный процесс»;
#   4) настоящий клиент Java из папки .minecraft (копия JRE с раннера) на постороннем порту 30000 →
#      Minecraft назван по ПАПКЕ ЗАПУСКА, хотя порт игры не совпал: это путь, которым служба видит
#      игру, когда окно чужой сессии ей недоступно;
#   5) тот же javaw.exe с системной Java, но запущенный как клиент Minecraft (в командной строке
#      «net.minecraft.client.main.Main») → Minecraft назван по КОМАНДНОЙ СТРОКЕ;
#   6) тот же «клиент» без признаков (ни папки, ни командной строки) на порту 30000 → НЕ Minecraft;
#   7) ВСЕ игры каталога: для каждой запускается настоящий процесс с её именем и настоящее соединение —
#      служба обязана назвать именно эту игру (список берётся у `--catalog-games`, а не из копии здесь).
#
# Если наружу не пускают (сеть раннера закрыта), проверка честно пишет «пропущено» с причиной,
# а не зелёный результат. Код возврата: 0 — проверено и совпало, 1 — расхождение.

$ErrorActionPreference = 'Stop'

$work = Join-Path $env:TEMP 'pf-games-live'
$serviceName = 'CustomTweakByDoxaiz'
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

# Копия JRE в нужную папку. Копируем не весь JDK (там jmods, include, legal — сотни мегабайт
# лишнего), а только то, без чего Java не стартует: bin, lib, conf.
function Copy-Jre([string] $Source, [string] $Destination) {
    New-Item -ItemType Directory -Force $Destination | Out-Null
    foreach ($part in @('bin', 'lib', 'conf')) {
        $from = Join-Path $Source $part
        if (Test-Path $from) {
            # 2>&1 — чтобы строка ошибки robocopy не стала исключением: у этого скрипта
            # $ErrorActionPreference = 'Stop', и stderr посторонней программы его не должно ронять.
            robocopy $from (Join-Path $Destination $part) /E /NFL /NDL /NJH /NJS /NP 2>&1 | Out-Null
        }
    }

    return (Test-Path (Join-Path $Destination 'bin\javaw.exe'))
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
        Add-Proof "G: Minecraft назван по живому потоку — $($result.Game) $($result.Endpoint); чисел нет (эмулятор молчит), источник чисел называет самопроверка"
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

# ── 2б. Настоящий клиент Java из папки .minecraft: подтверждение папкой запуска ───────────────
# Игры на сборочную машину не ставятся (лицензия, аккаунт, GPU, десятки гигабайт), но то, что видит
# служба у человека, воспроизводится честно: настоящий javaw.exe из настоящего JRE, скопированного
# в ту же папку, куда его кладёт лаунчер (`.minecraft\runtime\java-runtime-gamma`), и настоящее
# TCP-соединение на посторонний порт 30000. Порт игры не совпадает — значит, назвать игру может
# только папка запуска. Это ровно тот случай, из-за которого «Minecraft не работал»: окно чужой
# сессии службе не видно, а путь виден всегда.
$javaHome = $env:JAVA_HOME_17_X64
if ([string]::IsNullOrWhiteSpace($javaHome)) { $javaHome = $env:JAVA_HOME }
if ([string]::IsNullOrWhiteSpace($javaHome) -or -not (Test-Path (Join-Path $javaHome 'bin\javaw.exe'))) {
    Ann 'warning' 'G настоящий javaw.exe: на раннере нет JDK — проверка «папка запуска подтверждает игру» пропущена'
    Add-Proof 'G: подтверждение игры папкой запуска проверкой не покрыто — на сборочной машине нет JDK'
} else {
    Write-Host "JDK для живой проверки: $javaHome"

    # Копируем JRE в папку лаунчера: именно такой путь служба читает у человека.
    $mcRuntimeDir = Join-Path $work '.minecraft\runtime\java-runtime-gamma'
    New-Item -ItemType Directory -Force $mcRuntimeDir | Out-Null
    $jreCopy = Join-Path $mcRuntimeDir 'jre'
    $copied = Copy-Jre $javaHome $jreCopy
    if (-not $copied) {
        Ann 'warning' 'G настоящий javaw.exe: JRE не скопировался — проверка пропущена'
    } else {
        # Настоящий Java-класс: соединяется по TCP и держит поток, как клиент игры. Второй класс
        # лежит по пути настоящего клиента (net.minecraft.client.main.Main): именно такую строку
        # запуска видит служба у человека, и именно по ней игру узнают, когда файл — системная Java.
        $javaSrc = Join-Path $work 'HoldTcp.java'
        $mainSrc = Join-Path $work 'Main.java'
        @'
import java.io.*;
import java.net.*;

public class HoldTcp {
    public static void main(String[] args) throws Exception {
        String host = args[0];
        int port = Integer.parseInt(args[1]);
        String marker = args[2];
        int seconds = Integer.parseInt(args[3]);

        Socket socket = null;
        String[] hosts = new String[] { host, "portquiz.net" };
        for (String name : hosts) {
            try {
                socket = new Socket();
                socket.connect(new InetSocketAddress(name, port), 8000);
                try (Writer w = new FileWriter(marker)) {
                    w.write("connected " + name + " " + port);
                }
                break;
            } catch (Exception e) {
                socket = null;
            }
        }

        if (socket == null) {
            try (Writer w = new FileWriter(marker)) { w.write("failed " + port); }
            System.exit(3);
        }

        Thread.sleep(seconds * 1000L);
        socket.close();
    }
}
'@ | Set-Content $javaSrc -Encoding ascii

        @'
package net.minecraft.client.main;

import java.io.*;
import java.net.*;

public class Main {
    public static void main(String[] args) throws Exception {
        String host = "portquiz.net";
        int port = Integer.parseInt(System.getProperty("pingforge.port", "30000"));
        String marker = System.getProperty("pingforge.marker");

        Socket socket = new Socket();
        socket.connect(new InetSocketAddress(host, port), 8000);
        try (Writer w = new FileWriter(marker)) {
            w.write("connected " + host + " " + port);
        }

        Thread.sleep(Long.parseLong(System.getProperty("pingforge.seconds", "60")) * 1000L);
        socket.close();
    }
}
'@ | Set-Content $mainSrc -Encoding ascii

        $javac = Join-Path $jreCopy 'bin\javac.exe'
        if (-not (Test-Path $javac)) { $javac = Join-Path $javaHome 'bin\javac.exe' }

        $classes = Join-Path $work 'classes'
        New-Item -ItemType Directory -Force $classes | Out-Null
        & $javac -d $classes $javaSrc $mainSrc 2>&1 | Out-String | Write-Host

        if (-not (Test-Path (Join-Path $classes 'HoldTcp.class'))) {
            Ann 'warning' 'G настоящий javaw.exe: Java-класс не собрался — проверка пропущена'
        } else {
            $pathMarker = Join-Path $work 'path.marker'
            Remove-Item $pathMarker -Force -ErrorAction SilentlyContinue

            # Запускаем именно копию из папки лаунчера: путь процесса — .minecraft\runtime\...
            $pathJava = Join-Path $jreCopy 'bin\javaw.exe'
            $pathProc = Start-Process -FilePath $pathJava -PassThru -WindowStyle Hidden -ArgumentList @(
                '-cp', $classes, 'HoldTcp', 'portquiz.net', '30000', $pathMarker, $HoldSeconds)

            $pathState = Wait-Marker $pathMarker 30
            if (-not $pathState.StartsWith('connected')) {
                Ann 'warning' "G настоящий javaw.exe из .minecraft: наружу на 30000 не пустили ($pathState) — проверка пропущена"
                Add-Proof "G: подтверждение игры папкой запуска проверить не удалось — сеть раннера не пустила поток на порт 30000 ($pathState)"
            } else {
                Write-Host "Настоящий javaw.exe из .minecraft: $pathState"
                Start-Sleep -Seconds 3

                $pathResult = $null
                for ($try = 1; $try -le 4; $try++) {
                    $pathResult = Invoke-RealtimeCheck 'настоящий javaw.exe из .minecraft, порт 30000' -Quiet
                    if ($pathResult.Game -eq 'Minecraft (Java)') { break }
                    Start-Sleep -Seconds 3
                }

                if ($pathResult.Game -ne 'Minecraft (Java)') {
                    $failures += "Игра из папки .minecraft не названа: ответ «$($pathResult.Game)», адрес «$($pathResult.Endpoint)» — путь запуска не сработал"
                } elseif ($pathResult.Endpoint -notmatch ':30000$') {
                    $failures += "Игра из папки .minecraft названа, но адрес не тот: «$($pathResult.Endpoint)» вместо порта 30000"
                } elseif ($pathResult.Output -notmatch 'подтверждена.*папка запуска') {
                    # Служба назвала игру, но не сказала, на чём основано решение. У javaw.exe имя
                    # общее: «найдено» без доказательства человек проверить не может.
                    $failures += "Игра из папки .minecraft названа, но ответ службы не говорит, чем именно: «папка запуска» в ответе нет"
                } else {
                    Ann 'notice' "G папка запуска OK: настоящий javaw.exe из .minecraft назван Minecraft (Java) на порту 30000, ответ называет доказательство — «подтверждена: папка запуска»"
                    Add-Proof "G: Minecraft назван по ПАПКЕ ЗАПУСКА — настоящий javaw.exe из .minecraft\runtime\java-runtime-gamma, поток на порт 30000 (порт игры не совпадал): $($pathResult.Game) $($pathResult.Endpoint); в ответе службы — «подтверждена: папка запуска»"
                }
            }

            Stop-Emulator $pathProc
            Remove-Item $pathMarker -Force -ErrorAction SilentlyContinue
            Start-Sleep -Seconds 2

            # ── 2в. Системная Java: подтверждение командной строкой ──────────────────────────────
            # Клиент запущен системной Java (путь без признаков), но в командной строке стоит класс
            # запуска клиента. Так выглядит Legacy Launcher с системной Java — случай, который
            # папка не ловит.
            $cmdMarker = Join-Path $work 'cmd.marker'
            Remove-Item $cmdMarker -Force -ErrorAction SilentlyContinue

            # Копию JRE для этого случая кладём ВНЕ .minecraft: иначе игру подтвердил бы путь,
            # а проверяется именно командная строка запуска.

            $plainJre = Join-Path $work 'system-java\jre'
            if (Copy-Jre $javaHome $plainJre) {
                # Строка запуска — как у лаунчера: свойства JVM, класс запуска клиента, папка игры.
                # Класс настоящий (лежит в net/minecraft/client/main), поэтому JVM его запускает и
                # поднимает поток, а служба видит ровно ту строку, что и у человека.
                $cmdProc = Start-Process -FilePath (Join-Path $plainJre 'bin\javaw.exe') -PassThru -WindowStyle Hidden -ArgumentList @(
                    '-Xmx2G',
                    ('-Dpingforge.port=30000'),
                    ('-Dpingforge.marker=' + $cmdMarker),
                    ('-Dpingforge.seconds=' + $HoldSeconds),
                    ('-Djava.library.path=' + $work + '\.minecraft\versions\1.20.1'),
                    '-cp', $classes,
                    'net.minecraft.client.main.Main',
                    '--gameDir', ($work + '\.minecraft'),
                    '--version', '1.20.1',
                    '--username', 'PingForgeCheck')

                $cmdState = Wait-Marker $cmdMarker 30
                if (-not $cmdState.StartsWith('connected')) {
                    Ann 'warning' "G системная Java: наружу на 30000 не пустили ($cmdState) — проверка командной строки пропущена"
                } else {
                    Write-Host "Системная Java с классом клиента: $cmdState"
                    Start-Sleep -Seconds 3

                    $cmdResult = $null
                    for ($try = 1; $try -le 4; $try++) {
                        $cmdResult = Invoke-RealtimeCheck 'системная Java с командной строкой клиента, порт 30000' -Quiet
                        if ($cmdResult.Game -eq 'Minecraft (Java)') { break }
                        Start-Sleep -Seconds 3
                    }

                    if ($cmdResult.Game -ne 'Minecraft (Java)') {
                        $failures += "Игра по командной строке не названа: ответ «$($cmdResult.Game)», адрес «$($cmdResult.Endpoint)»"
                    } elseif ($cmdResult.Output -notmatch 'подтверждена.*командная строка') {
                        $failures += "Игра по командной строке названа, но ответ службы не называет доказательство: «командная строка» в ответе нет"
                    } else {
                        Ann 'notice' "G командная строка OK: клиент системной Java назван Minecraft (Java) на порту 30000, ответ называет доказательство — «подтверждена: командная строка»"
                        Add-Proof "G: Minecraft назван по КОМАНДНОЙ СТРОКЕ — javaw.exe вне .minecraft, в строке запуска net.minecraft.client.main.Main, поток на порт 30000: $($cmdResult.Game) $($cmdResult.Endpoint); в ответе службы — «подтверждена: командная строка»"
                    }
                }

                Stop-Emulator $cmdProc
                Remove-Item $cmdMarker -Force -ErrorAction SilentlyContinue
                Start-Sleep -Seconds 2
            } else {
                Ann 'warning' 'G системная Java: копию вне .minecraft сделать не удалось — проверка командной строки пропущена'
            }
        }
    }
}

# ── 2г. Все игры каталога: служба называет каждую по её собственному процессу ────────────────
# Список берётся у самой программы (`--catalog-games` печатает то, что знает детектор), а не из
# копии в этом скрипте: проверка со своей копией списка доказывает только совпадение копии.
# Для каждой игры запускается настоящий процесс с её именем и настоящее TCP-соединение. Игры,
# которым порт не обязателен, называются по имени файла — им годится любой рабочий порт; игре,
# которой нужен именно её порт (Minecraft на Java), даётся её порт, и она проверена отдельно выше.
$gamesJson = (& $SmokePath '--catalog-games' 2>&1 | Out-String)
$catalogGames = @()
try {
    $catalogGames = @($gamesJson | ConvertFrom-Json)
} catch {
    $failures += "Список игр у проверяющего инструмента не разобрался: $($_.Exception.Message)"
}

if ($catalogGames.Count -eq 0) {
    $failures += 'Список игр пуст — проверять нечего (это ошибка проверки, а не «игр нет»)'
} else {
    $neutralPort = 30000
    $gameRows = New-Object System.Collections.Generic.List[string]
    $namedCount = 0
    $skippedRu = New-Object System.Collections.Generic.List[string]
    $notNamed = New-Object System.Collections.Generic.List[string]

    foreach ($game in $catalogGames) {
        $exeName = [string]$game.processName
        $title = [string]$game.titleRu

        # Minecraft на Java проверен отдельными случаями выше: порт, папка запуска, командная строка.
        if ($exeName -eq 'javaw.exe') {
            $gameRows.Add("$title ($exeName): отдельные случаи выше — порт 25565, папка запуска, командная строка")
            continue
        }

        $port = $neutralPort
        if ($game.requiresPortMatch -and @($game.ports).Count -gt 0) {
            $port = [int]@($game.ports)[0]
        }

        $exePath = Join-Path $work ("bin\" + $exeName)
        New-Item -ItemType Directory -Force (Split-Path $exePath) | Out-Null
        if (-not (Test-Path $exePath)) {
            Copy-Item $shell $exePath -Force
        }

        $marker = Join-Path $work ('game-' + ([guid]::NewGuid().ToString('N').Substring(0, 8)) + '.marker')
        Remove-Item $marker -Force -ErrorAction SilentlyContinue

        $proc = Start-Process -FilePath $exePath -PassThru -WindowStyle Hidden -ArgumentList @(
            '-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', $tcpScript,
            '-Target', 'portquiz.net', '-Port', $port, '-Marker', $marker, '-HoldSeconds', $HoldSeconds)

        $state = Wait-Marker $marker 25
        if (-not $state.StartsWith('connected')) {
            # Порт не пустили с раннера — это пропуск с причиной, а не «игра не называется».
            $skippedRu.Add("$title ($exeName, порт $port): $state")
            $gameRows.Add("$title ($exeName, порт $port): ПРОПУСК — наружу не пустили ($state)")
            Stop-Emulator $proc
            Remove-Item $marker -Force -ErrorAction SilentlyContinue
            Start-Sleep -Seconds 1
            continue
        }

        Start-Sleep -Seconds 2
        $shown = $null
        for ($try = 1; $try -le 3; $try++) {
            $shown = Invoke-RealtimeCheck "игра «$title», процесс $exeName, порт $port" -Quiet
            if ($shown.Game -eq $title) { break }
            Start-Sleep -Seconds 2
        }

        if ($shown.Game -eq $title) {
            $namedCount++
            $gameRows.Add("$title ($exeName, порт $port): названа — $($shown.Endpoint)")
        } else {
            $notNamed.Add("$title ($exeName, порт $port) — служба ответила «$($shown.Game)», адрес «$($shown.Endpoint)»")
            $gameRows.Add("$title ($exeName, порт $port): РАСХОЖДЕНИЕ — служба ответила «$($shown.Game)»")
        }

        Stop-Emulator $proc
        Remove-Item $marker -Force -ErrorAction SilentlyContinue
        Start-Sleep -Seconds 1
    }

    Write-Host '── Все игры каталога'
    foreach ($row in $gameRows) { Write-Host "   $row" }

    if ($notNamed.Count -gt 0) {
        foreach ($miss in $notNamed) { $failures += "игра не названа: $miss" }
    }

    if ($skippedRu.Count -gt 0) {
        Ann 'warning' ("G все игры: пропущено $($skippedRu.Count) — сеть раннера не пустила поток: " + ($skippedRu -join '; '))
    }

    Ann 'notice' "G все игры каталога: названо $namedCount из $($catalogGames.Count), пропущено $($skippedRu.Count), расхождений $($notNamed.Count)"

    if ($namedCount -gt 0 -and $notNamed.Count -eq 0) {
        Add-Proof "G: служба назвала каждую игру каталога по её собственному процессу — $namedCount из $($catalogGames.Count) (остальные проверены отдельными случаями или пропущены сетью раннера)"
    } elseif ($notNamed.Count -gt 0) {
        Add-Proof ("G: не все игры названы — расхождения: " + ($notNamed -join '; '))
    }
}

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
