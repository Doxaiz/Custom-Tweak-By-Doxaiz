#Requires -RunAsAdministrator
<#
    Установка службы Custom Tweak By Doxaiz.

    Что делает этот скрипт — и только это:
      1) копирует файлы программы и службы в папку установки;
      2) снимает службу прежнего имени (если была) и регистрирует службу CustomTweakByDoxaiz;
      3) настраивает перезапуск при сбое (3 попытки);
      4) добавляет ярлык программы в меню «Пуск».

    Чего скрипт не делает: не меняет настройки сети, не трогает реестр Windows, не отключает
    Защитник и брандмауэр, не создаёт маршрутов. Всё, что меняет систему, делает сама программа —
    после нажатия кнопки в окне и с вашего подтверждения.

    Примеры запуска:
        .\install-service.ps1
        .\install-service.ps1 -InstallDir "D:\Games Utils\CustomTweak" -NoShortcut
        .\install-service.ps1 -SkipService          # только файлы, без службы (для проверки)
#>
[CmdletBinding()]
param(
    # Запуск из 32-разрядного окружения (установщик NSIS, SysWOW64-PowerShell) разворачивает
    # $env:ProgramFiles в «C:\Program Files (x86)» — так и появилась вторая копия программы,
    # а служба оказалась не в той папке, что ярлыки и запись удаления. ProgramW6432 всегда
    # указывает на настоящую 64-разрядную папку.
    [string]$InstallDir = $(if ($env:ProgramW6432) { Join-Path $env:ProgramW6432 'Custom Tweak By Doxaiz' } else { Join-Path $env:ProgramFiles 'Custom Tweak By Doxaiz' }),
    [string]$ServiceName = 'CustomTweakByDoxaiz',
    [switch]$SkipService,
    [switch]$NoShortcut,
    [switch]$Force,
    # Путь к журналу: установщик зовёт скрипт отдельным процессом (так его код возврата
    # доходит до NSIS), а объяснить человеку, что случилось, всё равно надо — в файл.
    [string]$TranscriptPath
)

$ErrorActionPreference = 'Stop'
$scriptDir = Split-Path -Parent $MyInvocation.MyCommand.Path

if ($TranscriptPath) {
    try { Start-Transcript -Path $TranscriptPath -Force | Out-Null } catch { }
}

function Say([string]$text) { Write-Host $text }
function Ok([string]$text) { Write-Host "  [готово] $text" -ForegroundColor Green }
function Warn([string]$text) { Write-Host "  [внимание] $text" -ForegroundColor Yellow }
function Fail([string]$text) { Write-Host "  [ошибка] $text" -ForegroundColor Red }

Say ''
Say 'Custom Tweak By Doxaiz — установка'
Say "Папка установки: $InstallDir"
Say ''

# ── 1. Проверки перед началом ───────────────────────────────────────────────────────────────────

$appSource = Join-Path $scriptDir 'CustomTweakByDoxaiz.exe'
$serviceSource = Join-Path $scriptDir 'CustomTweakByDoxaiz.Service.exe'

if (-not (Test-Path $appSource)) {
    Fail "Не найден файл программы: $appSource"
    Fail 'Распакуйте архив целиком и запустите скрипт из той же папки.'
    exit 1
}

$isAdmin = ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole(
    [Security.Principal.WindowsBuiltInRole]::Administrator)
if (-not $isAdmin) {
    Fail 'Нужны права администратора: без них службу не зарегистрировать.'
    Fail 'Щёлкните правой кнопкой по PowerShell → «Запуск от имени администратора» и повторите.'
    exit 1
}

$existing = Get-Service -Name $ServiceName -ErrorAction SilentlyContinue
if ($existing -and -not $Force) {
    Warn "Служба «$ServiceName» уже установлена (состояние: $($existing.Status))."
    Warn 'Переустановка: повторите с ключом -Force. Снять совсем: .\uninstall-service.ps1'
    exit 1
}

# ── 2. Копирование файлов ───────────────────────────────────────────────────────────────────────

Say 'Шаг 1. Копирую файлы.'

# Запущенная программа держит свои файлы: копирование поверх падало бы с «файл занят», а человек
# видел бы «установка не удалась» без причины. Закрываем её заранее и говорим об этом.
$running = @(Get-Process -Name 'CustomTweakByDoxaiz' -ErrorAction SilentlyContinue)
if ($running.Count -gt 0) {
    Say "  Закрываю запущенную программу (процессов: $($running.Count))…"
    foreach ($process in $running) {
        $process.CloseMainWindow() | Out-Null
        Start-Sleep -Milliseconds 400
        if (-not $process.HasExited) { Stop-Process -Id $process.Id -Force -ErrorAction SilentlyContinue }
    }
    Start-Sleep -Seconds 1
    Ok 'Программа закрыта.'
}

if (-not (Test-Path $InstallDir)) {
    New-Item -ItemType Directory -Path $InstallDir -Force | Out-Null
}

# Скрипт зовут из двух мест: из распакованного архива (тогда файлы надо скопировать) и из установщика,
# который уже положил файлы на место. Во втором случае копировать файл сам в себя нельзя.
$sameFolder = ($scriptDir.TrimEnd('\') -ieq $InstallDir.TrimEnd('\'))
if ($sameFolder) {
    Ok 'Скрипт запущен из папки установки: файлы уже на месте.'
} else {
    Get-ChildItem -Path $scriptDir -File | Where-Object { $_.Extension -in '.exe', '.dll', '.json', '.ps1', '.md' } |
        ForEach-Object { Copy-Item $_.FullName -Destination $InstallDir -Force }
}

# Внешняя библиотека SQLite нужна только сборке, которая зависит от рантайма: рядом с ней лежит
# CustomTweakByDoxaiz.deps.json. В однофайловой сборке (её и кладёт установщик) никакого
# e_sqlite3.dll нет, и предупреждение о нём было ложной тревогой на каждой установке.
$frameworkDependent = Test-Path (Join-Path $InstallDir 'CustomTweakByDoxaiz.deps.json')
if ($frameworkDependent -and -not (Test-Path (Join-Path $InstallDir 'e_sqlite3.dll'))) {
    Warn 'Похоже, архив распакован не полностью: не хватает библиотеки SQLite.'
}

$appPath = Join-Path $InstallDir 'CustomTweakByDoxaiz.exe'
$servicePath = Join-Path $InstallDir 'CustomTweakByDoxaiz.Service.exe'
Ok "Файлы на месте: $InstallDir"

if ($SkipService) {
    Warn 'Ключ -SkipService: служба не регистрируется. Программа запустится, но менять настройки не сможет.'
    Say ''
    Say "Запуск программы: $appPath"
    exit 0
}

if (-not (Test-Path $servicePath)) {
    Fail "Не найден файл службы: $servicePath"
    exit 1
}

# ── 3. Регистрация службы ───────────────────────────────────────────────────────────────────────

Say ''
Say 'Шаг 2. Регистрирую службу Windows.'

if ($existing) {
    Say "  Останавливаю прежнюю службу «$ServiceName»…"
    Stop-Service -Name $ServiceName -Force -ErrorAction SilentlyContinue
    Start-Sleep -Seconds 2
    sc.exe delete $ServiceName | Out-Null
    Start-Sleep -Seconds 2
}

# Кавычки вокруг пути обязательны: в пути есть пробелы.
$binaryPath = '"' + $servicePath + '"'
# Видимое имя службы — имя программы, и техническое имя тоже: в списке служб не должно
# остаться второго имени. Прежнее имя (PingForge) снимается ниже, а данные из его папки
# переносит сама программа при первом запуске.
$displayName = 'Custom Tweak By Doxaiz — служба'
$description = 'Служба программы Custom Tweak By Doxaiz. Оптимизация соединения для игр: маршрут до игрового сервера, приоритет пакетов, твики Windows. Работает от LocalSystem, команды принимает от окна программы.'

# Прежнее имя службы: после переименования она обязана уйти, иначе в списке служб окажется
# две программы, и человек не поймёт, какая из них работает.
$legacyName = 'PingForge'
if (Get-Service -Name $legacyName -ErrorAction SilentlyContinue) {
    Say "  Останавливаю службу прежнего имени «$legacyName»…"
    Stop-Service -Name $legacyName -Force -ErrorAction SilentlyContinue
    Start-Sleep -Seconds 2
    sc.exe delete $legacyName | Out-Null
    Start-Sleep -Seconds 2
    Ok "Служба прежнего имени снята. Данные из %ProgramData%\PingForge перенесутся при первом запуске."
}

# Описание службы передаём, только если эта версия PowerShell его умеет: у старых
# Windows PowerShell параметра -Description у New-Service может не быть, а падать
# из-за подписи к службе нельзя.
$newService = @{
    Name           = $ServiceName
    BinaryPathName = $binaryPath
    DisplayName    = $displayName
    StartupType    = 'Automatic'
}
if ((Get-Command New-Service).Parameters.ContainsKey('Description')) {
    $newService['Description'] = $description
}

try {
    New-Service @newService -ErrorAction Stop | Out-Null
} catch {
    Fail "Не удалось зарегистрировать службу: $($_.Exception.Message)"
    Fail "Вручную то же самое: sc.exe create $ServiceName binPath= `"$servicePath`" start= auto"
    exit 1
}
Ok 'Служба зарегистрирована, запуск: автоматически.'

# Проверка «служба смотрит туда же, куда ярлыки»: именно этого не хватило в первом прогоне,
# когда служба оказалась в Program Files (x86), а всё остальное — в Program Files.
$registered = (Get-CimInstance Win32_Service -Filter "Name='$ServiceName'" -ErrorAction SilentlyContinue).PathName
$expected = [char]34 + $servicePath + [char]34
if ($registered -and ($registered.Trim() -ine $expected)) {
    Fail "Служба зарегистрирована не на ту папку: «$registered» вместо «$expected»."
    Fail 'Остановите и удалите службу (sc.exe delete CustomTweakByDoxaiz), затем повторите установку.'
    exit 1
}
Ok "Служба смотрит в папку установки: $servicePath"

# Перезапуск при сбое: три попытки с минутой между ними. Служба не должна «умереть молча».
sc.exe failure $ServiceName reset= 86400 actions= restart/60000/restart/60000/restart/60000 | Out-Null
Ok 'Настроен перезапуск при сбое (3 попытки).'

try {
    Start-Service -Name $ServiceName -ErrorAction Stop
} catch {
    Fail "Служба зарегистрирована, но не запустилась: $($_.Exception.Message)"
    Say '  Что говорит Windows:'
    sc.exe query $ServiceName | ForEach-Object { Say "    $_" }
    exit 1
}

Start-Sleep -Seconds 3
$state = (Get-Service -Name $ServiceName).Status
if ($state -eq 'Running') {
    Ok "Служба работает (состояние: $state)."
} else {
    Warn "Служба в состоянии «$state» — это не норма. Посмотрите журнал:"
    Warn "%ProgramData%\CustomTweakByDoxaiz\service.log"
}

# ── 4. Ярлык в меню «Пуск» ──────────────────────────────────────────────────────────────────────

if (-not $NoShortcut) {
    Say ''
    Say 'Шаг 3. Ярлык в меню «Пуск».'
    $startMenu = Join-Path $env:ProgramData 'Microsoft\Windows\Start Menu\Programs'
    $shortcutPath = Join-Path $startMenu 'Custom Tweak By Doxaiz.lnk'
    $shell = New-Object -ComObject WScript.Shell
    $shortcut = $shell.CreateShortcut($shortcutPath)
    $shortcut.TargetPath = $appPath
    $shortcut.WorkingDirectory = $InstallDir
    $shortcut.Description = 'Оптимизация соединения для игр'
    $shortcut.Save()
    Ok "Ярлык создан: $shortcutPath"
}


# ── 4б. Права на папку данных ────────────────────────────────────────────────────────────────────
#
# C:\ProgramData наследует запись группе «Пользователи», поэтому папка данных программы была
# открыта на запись всем: служба честно предупреждала об этом при каждом запуске, а закрывать
# права было некому. Здесь права ставятся один раз и защищаются от наследования: система и
# администраторы — полные, пользователи — только чтение. Окно читает настройки через службу,
# а собственные журналы пишет в свою папку (%LOCALAPPDATA%), поэтому чтения ему хватает.
Say ''
Say 'Шаг 2б. Права на папку данных.'
$dataDir = Join-Path $env:ProgramData 'CustomTweakByDoxaiz'
try {
    if (-not (Test-Path $dataDir)) { New-Item -ItemType Directory -Path $dataDir -Force | Out-Null }

    # Права собираются через icacls, а не через RemoveAccessRule: записи «Пользователи: запись»
    # приходят из C:\ProgramData наследованием, и снять их правкой уже прочитанного списка нельзя —
    # они возвращаются. /inheritance:r убирает унаследованные, /grant:r заменяет наши три записи.
    # SID вместо имён: на английской Windows нет «Пользователей», а SID одинаков везде.
    & icacls "$dataDir" /inheritance:r `
        /grant:r '*S-1-5-18:(OI)(CI)F' '*S-1-5-32-544:(OI)(CI)F' '*S-1-5-32-545:(OI)(CI)RX' | Out-Null
    if ($LASTEXITCODE -ne 0) { throw "icacls вернул код $LASTEXITCODE" }

    # Своими глазами: если запись на запись широкой группе всё же осталась — это не тихий успех.
    # Составные права (Modify, FullControl) сюда не входят: в них есть Synchronize, а он есть и
    # у «только чтения» — с ним чтение принималось за запись.
    $writes = 'WriteData, AppendData, WriteAttributes, WriteExtendedAttributes, CreateFiles, CreateDirectories, Delete, DeleteSubdirectoriesAndFiles, ChangePermissions, TakeOwnership'
    $broad = @((Get-Acl -Path $dataDir).Access | Where-Object {
        $_.AccessControlType -eq 'Allow' -and
        $_.IdentityReference.Value -match '(BUILTIN\\Users|Everyone|Пользователи|Все)' -and
        (($_.FileSystemRights -band [System.Security.AccessControl.FileSystemRights]($writes -join ', ')) -ne 0)
    })
    if ($broad.Count -gt 0) {
        throw ("запись осталась у широкой группы: " +
            (($broad | ForEach-Object { "$($_.IdentityReference)=$($_.FileSystemRights)" }) -join '; '))
    }

    Ok 'Права на папку данных: система и администраторы — полные, пользователи — только чтение.'
} catch {
    Warn "Права на папку данных выставить не удалось: $($_.Exception.Message)"
    Warn 'Вручную то же самое: icacls "%ProgramData%\CustomTweakByDoxaiz" /inheritance:r /grant:r *S-1-5-18:(OI)(CI)F *S-1-5-32-544:(OI)(CI)F *S-1-5-32-545:(OI)(CI)RX'
}

# ── 4в. Вторая копия в Program Files (x86) ──────────────────────────────────────────────────────
#
# Если прежняя установка шла из 32-разрядного окружения, рядом лежит вторая копия программы.
# Две копии по 243 МБ — это место на диске и путаница: какая из них работает. Убираем ту,
# что не является папкой установки, но только если в ней лежат наши файлы.
$otherRoot = $null
if ($env:ProgramW6432 -and ($env:ProgramFiles -ine $env:ProgramW6432)) {
    $otherRoot = Join-Path $env:ProgramFiles 'Custom Tweak By Doxaiz'
}

if ($otherRoot -and (Test-Path $otherRoot) -and
    ($otherRoot.TrimEnd('\') -ine $InstallDir.TrimEnd('\')) -and
    (Test-Path (Join-Path $otherRoot 'CustomTweakByDoxaiz.exe'))) {
    try {
        Remove-Item -Path $otherRoot -Recurse -Force -ErrorAction Stop
        Ok "Убрана лишняя вторая копия: $otherRoot"
    } catch {
        Warn "Вторая копия осталась: $otherRoot ($($_.Exception.Message))"
        Warn 'Удалите её вручную: она не используется, но занимает место.'
    }
}

# ── 5. Итог ─────────────────────────────────────────────────────────────────────────────────────

Say ''
Say 'Готово. Что дальше:'
Say "  1) Запустите программу: $appPath"
Say '  2) Нажмите «Оптимизировать соединение» — до нажатия программа ничего не меняет.'
Say '  3) Вернуть прежние настройки можно кнопкой «Вернуть как было» или пунктом в трее.'
Say ''
Say "Журнал службы: %ProgramData%\CustomTweakByDoxaiz\service.log"
Say "Файл настроек: %ProgramData%\CustomTweakByDoxaiz\settings.json"
Say "Снять программу: .\uninstall-service.ps1"
Say ''
Say 'Важное: программа не трогает анти-читы, не влезает в игру, не отключает Защитник и не меняет'
Say 'настройки роутера. Подробности — в разделе «О программе».'
Say ''

# Успех называется числом: этот код возврата и увидит установщик.
exit 0
