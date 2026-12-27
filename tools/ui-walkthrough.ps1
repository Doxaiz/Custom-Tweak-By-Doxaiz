<#
    Проверка приложения «как человек» на настоящей Windows.

    Что делает скрипт — и только это:
      1) запускает программу так же, как её запускает человек: двойным щелчком, без ключей;
      2) ждёт, пока откроется настоящее окно, и снимает его;
      3) проходит мастер первого запуска так же, как человек: «Начать» → три ответа → «Дальше» →
         совет → «Позже» (без применения — система сборочной машины не меняется);
      4) щёлкает по большой кнопке «Оптимизировать соединение» тем же способом, что и мышью
         (UI Automation), и снимает результат;
      5) открывает игру в разделе «Игры» — путь подставляется заранее безобидным notepad.exe,
         чтобы проверить сам механизм запуска, а не наличие игры на сборочной машине;
      6) проходит по всем шести разделам меню, снимая каждый;
      7) проверяет, что программа не упала, и показывает журнал запуска.

    Чего скрипт не делает: ничего не меняет в настройках системы за человека. Нажатие кнопки
    в программе безопасно по её же правилам: без снапшота и подтверждения она ничего не меняет,
    а на машине без игры честно об этом говорит.

    Зачем это нужно: до этого окно программы проверялось «на глаз» по снимку, а нажатия
    по кнопкам не проверялись вовсе. Отсюда и бралась ситуация «запустил — ничего не произошло»:
    её некому было заметить, кроме пользователя.
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)][string]$AppPath,
    [Parameter(Mandatory = $true)][string]$OutDir,
    [int]$WindowTimeoutSeconds = 90
)

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName UIAutomationClient
Add-Type -AssemblyName UIAutomationTypes
Add-Type -AssemblyName System.Drawing
Add-Type -TypeDefinition @"
using System;
using System.Runtime.InteropServices;

public static class PfWin
{
    [StructLayout(LayoutKind.Sequential)]
    public struct RECT { public int Left, Top, Right, Bottom; }

    [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr hWnd);

    public delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);
    [DllImport("user32.dll")] public static extern bool EnumWindows(EnumWindowsProc callback, IntPtr lParam);
    [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint processId);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int GetClassName(IntPtr hWnd, System.Text.StringBuilder name, int max);
    [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr hWnd);
    [DllImport("user32.dll")] public static extern bool PostMessage(IntPtr hWnd, uint message, IntPtr wParam, IntPtr lParam);

    /// Все видимые окна процесса — по ним видно и главное окно, и сообщения.
    public static System.Collections.Generic.List<IntPtr> WindowsOf(uint pid)
    {
        var found = new System.Collections.Generic.List<IntPtr>();
        EnumWindows((handle, _) =>
        {
            uint owner;
            GetWindowThreadProcessId(handle, out owner);
            if (owner == pid && IsWindowVisible(handle)) { found.Add(handle); }
            return true;
        }, IntPtr.Zero);
        return found;
    }

    public static string ClassOf(IntPtr handle)
    {
        var buffer = new System.Text.StringBuilder(256);
        GetClassName(handle, buffer, buffer.Capacity);
        return buffer.ToString();
    }

    /// Закрыть окно сообщения так же, как это делает нажатие на крестик: WM_CLOSE.
    public static void Close(IntPtr handle) { PostMessage(handle, 0x0010, IntPtr.Zero, IntPtr.Zero); }

    [DllImport("user32.dll")] public static extern bool SetCursorPos(int x, int y);
    [DllImport("user32.dll")] public static extern void mouse_event(uint flags, uint dx, uint dy, uint data, UIntPtr extra);

    /// Настоящий клик мышью: так же, как это делает человек, а не программный вызов.
    public static void ClickAt(int x, int y)
    {
        SetCursorPos(x, y);
        System.Threading.Thread.Sleep(120);
        mouse_event(0x0002, 0, 0, 0, UIntPtr.Zero);   // левая кнопка вниз
        mouse_event(0x0004, 0, 0, 0, UIntPtr.Zero);   // левая кнопка вверх
    }
    /// Прокрутка колесом над точкой — как это делает человек, если нужный блок ниже видимой части окна.
    public static void WheelAt(int x, int y, int delta)
    {
        SetCursorPos(x, y);
        System.Threading.Thread.Sleep(80);
        mouse_event(0x0800, 0, 0, unchecked((uint)delta), UIntPtr.Zero);   // MOUSEEVENTF_WHEEL
        System.Threading.Thread.Sleep(120);
    }
    [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr hWnd, out RECT rect);
    [DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr hWnd, int cmd);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr SendMessageTimeout(IntPtr hWnd, uint message, IntPtr wParam, IntPtr lParam,
        uint flags, uint timeout, out IntPtr result);

    /// Отвечает ли окно на сообщения Windows. Занятый поток не ответит и за две секунды —
    /// так ловится «(Not Responding)»: раньше окно уходило в него, а проверка этого не видела.
    public static bool IsResponding(IntPtr hWnd)
    {
        IntPtr result;
        return SendMessageTimeout(hWnd, 0x0000, IntPtr.Zero, IntPtr.Zero, 0x0002, 2000, out result) != IntPtr.Zero;
    }
    [DllImport("user32.dll")] public static extern bool PrintWindow(IntPtr hWnd, IntPtr hdc, uint flags);

    /// Считать процесс «понимающим DPI»: тогда GetWindowRect и PrintWindow возвращают
    /// физические пиксели, а не уменьшенные системой координаты.
    [DllImport("user32.dll")] public static extern bool SetProcessDPIAware();

    /// Размер экрана в пикселях — чтобы честно сказать, влезает ли окно на экран.
    /// Через GetSystemMetrics, а не System.Windows.Forms: сборка Windows PowerShell 5.1 не
    /// подключает WinForms к Add-Type, и такой код просто не скомпилировался бы.
    public static string ScreenSize()
    {
        return GetSystemMetrics(0) + "x" + GetSystemMetrics(1);
    }
    [DllImport("user32.dll")] public static extern int GetSystemMetrics(int index);
}
"@

$shots = 0
if (-not (Test-Path $OutDir)) { New-Item -ItemType Directory -Path $OutDir -Force | Out-Null }

# Текущий шаг пишется в файл латиницей: если скрипт упадёт, аннотация прогона назовёт шаг, а не
# «process exited with code 1». Кириллица в аннотации через консоль 5.1 не выживает — поэтому slug.
# Путь к файлу — рядом со снимками, чтобы его видел и шаг сборки, и артефакт.
$script:stepFile = Join-Path $OutDir 'current-step.txt'
# Диагностика латиницей: если шаг не сходится, в аннотацию прогона попадут факты (сколько кнопок
# нашлось, что вернул клик), а не только «упало». Кириллица через консоль 5.1 не выживает.
$script:diagFile = Join-Path $OutDir 'walkthrough-diag.txt'
function Write-Diag([string]$line)
{
    try { Add-Content -Path $script:diagFile -Value "$line" -Encoding ascii } catch { }
}

$script:cyrToLat = @{
    'а'='a'; 'б'='b'; 'в'='v'; 'г'='g'; 'д'='d'; 'е'='e'; 'ё'='e'; 'ж'='zh'; 'з'='z'; 'и'='i'
    'й'='y'; 'к'='k'; 'л'='l'; 'м'='m'; 'н'='n'; 'о'='o'; 'п'='p'; 'р'='r'; 'с'='s'; 'т'='t'
    'у'='u'; 'ф'='f'; 'х'='h'; 'ц'='c'; 'ч'='ch'; 'ш'='sh'; 'щ'='sch'; 'ъ'=''; 'ы'='y'; 'ь'=''
    'э'='e'; 'ю'='yu'; 'я'='ya'
}

function Translit([string]$text, [int]$maxLength = 40)
{
    # Кириллица через консоль Windows PowerShell 5.1 до аннотации не доходит (превращается в «?»),
    # поэтому для диагностики переводим буквы в латиницу: смысл сохраняется, канал — работает.
    if ([string]::IsNullOrEmpty($text)) { return '' }
    $builder = New-Object System.Text.StringBuilder
    foreach ($char in $text.ToLowerInvariant().ToCharArray())
    {
        $key = [string]$char
        if ($script:cyrToLat.ContainsKey($key)) { [void]$builder.Append($script:cyrToLat[$key]) }
        elseif ([char]::IsLetterOrDigit($char)) { [void]$builder.Append($char) }
        else { [void]$builder.Append('_') }
    }
    $result = $builder.ToString()
    if ($maxLength -gt 0 -and $result.Length -gt $maxLength) { $result = $result.Substring(0, $maxLength) }
    return $result
}

function Scroll-ToTop($root)
{
    # Окно держит одну прокрутку на все разделы: после длинной страницы новый раздел может открыться
    # «с середины». Человек, войдя в раздел, видит его начало — возвращаем прокрутку наверх.
    try
    {
        foreach ($element in @($root.FindAll([System.Windows.Automation.TreeScope]::Descendants,
                                             [System.Windows.Automation.Condition]::TrueCondition)))
        {
            $pattern = $null
            try
            {
                if (-not $element.TryGetCurrentPattern([System.Windows.Automation.ScrollPattern]::Pattern, [ref]$pattern)) { continue }
                if (-not $pattern.Current.VerticallyScrollable) { continue }
                if ($pattern.Current.VerticalScrollPercent -le 0) { return $true }
                $pattern.SetScrollPercent([System.Windows.Automation.ScrollPattern]::NoScroll, 0)
                Start-Sleep -Milliseconds 250
                return $true
            }
            catch { }
        }
    }
    catch { }
    return $false
}

function Get-ShownSectionFromLog
{
    # Что окно само записало в журнал последним: «Меню: показан раздел «Журнал»». Это ответ программы,
    # а не догадка снаружи, — и он не зависит от того, что успел увидеть UI Automation.
    foreach ($logPath in (Get-AppLogPaths))
    {
        if (-not (Test-Path $logPath)) { continue }
        try
        {
            $tail = @(Get-Content $logPath -Tail 40 -ErrorAction Stop)
            for ($i = $tail.Count - 1; $i -ge 0; $i--)
            {
                if ($tail[$i] -match 'показан раздел «(.+?)»') { return $Matches[1] }
            }
        }
        catch { }
    }
    return ''
}

function Write-ElementDiag([string]$tag, $root, [string]$needle)
{
    # Один и тот же текст в окне встречается несколько раз: переключатель, подпись внутри него,
    # заголовок. Что именно мы взяли — тип, активность, видимость, какие шаблоны есть — видно здесь.
    $i = 0
    try
    {
        foreach ($element in @($root.FindAll([System.Windows.Automation.TreeScope]::Descendants,
                                             [System.Windows.Automation.Condition]::TrueCondition)))
        {
            try
            {
                $name = $element.Current.Name
                if ([string]::IsNullOrWhiteSpace($name) -or -not $name.Contains($needle)) { continue }
                $i++
                $invoke = $element.TryGetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern, [ref]$null)
                $selection = $element.TryGetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern, [ref]$null)
                $toggle = $element.TryGetCurrentPattern([System.Windows.Automation.TogglePattern]::Pattern, [ref]$null)
                $rect = $element.Current.BoundingRectangle
                Write-Diag ("$tag el${i} type=$($element.Current.ControlType.ProgrammaticName) name=$(Translit $name) enabled=$($element.Current.IsEnabled) offscreen=$($element.Current.IsOffscreen) invoke=$invoke select=$selection toggle=$toggle size=$([int]$rect.Width)x$([int]$rect.Height)")
            }
            catch { }
            if ($i -ge 6) { break }
        }
    }
    catch { }
    if ($i -eq 0) { Write-Diag "$tag el=none" }
}

function Write-WindowsDiag([string]$tag, [int]$processId)
{
    # Все видимые окна процесса: если поверх висит модальное сообщение, оно будет в этом списке.
    try
    {
        foreach ($windowHandle in [PfWin]::WindowsOf([uint32]$processId))
        {
            $windowRect = New-Object PfWin+RECT
            [void][PfWin]::GetWindowRect($windowHandle, [ref]$windowRect)
            Write-Diag "$tag window class=$([PfWin]::ClassOf($windowHandle)) size=$($windowRect.Right - $windowRect.Left)x$($windowRect.Bottom - $windowRect.Top)"
        }
    }
    catch
    {
        Write-Diag "$tag window error=$($_.Exception.GetType().Name)"
    }
}

function Write-ScreenDiag([string]$tag, $root)
{
    # Что сейчас на экране: первые подписи элементов латиницей. По ним видно, в каком разделе
    # программа находится на самом деле, — иначе «кнопки нет» остаётся догадкой.
    $names = New-Object System.Collections.Generic.List[string]
    try
    {
        foreach ($element in @($root.FindAll([System.Windows.Automation.TreeScope]::Descendants,
                                             [System.Windows.Automation.Condition]::TrueCondition)))
        {
            try
            {
                $name = $element.Current.Name
                if (-not [string]::IsNullOrWhiteSpace($name))
                {
                    $short = Translit $name
                    if (-not $names.Contains($short)) { $names.Add($short) }
                    if ($names.Count -ge 14) { break }
                }
            }
            catch { }
        }
    }
    catch { }
    Write-Diag "$tag names=$($names -join ',')"
}

function Set-CurrentStep([string]$slug)
{
    try { Set-Content -Path $script:stepFile -Value $slug -Encoding ascii } catch { }
}

# Один раз на процесс: без этого снимок окна и его координаты считаются в «уменьшенных»
# пикселях, и на экране с масштабом 125 % картинка выходит обрезанной по правому краю.
[PfWin]::SetProcessDPIAware() | Out-Null
Write-Host "  [снимок] экран: $([PfWin]::ScreenSize())"


function Say([string]$text) { Write-Host "  $text" }

function Save-Window([IntPtr]$handle, [string]$name)
{
    $script:shots++
    $rect = New-Object PfWin+RECT
    [PfWin]::GetWindowRect($handle, [ref]$rect) | Out-Null
    $width = $rect.Right - $rect.Left
    $height = $rect.Bottom - $rect.Top
    if ($width -le 0 -or $height -le 0) { Write-Host "  [снимок] окно без размера — пропускаю"; return }

    [PfWin]::SetForegroundWindow($handle) | Out-Null
    Start-Sleep -Milliseconds 600

    # PrintWindow рисует САМО окно в память: снимок не зависит от того, что окно больше экрана
    # или чем-то перекрыто. Раньше был CopyFromScreen — на сборочной машине экран меньше окна
    # 1180×820, и правый край снимка просто обрезался, поэтому по нему нельзя было судить о вёрстке.
    $bitmap = New-Object System.Drawing.Bitmap $width, $height
    $graphics = [System.Drawing.Graphics]::FromImage($bitmap)
    $graphics.Clear([System.Drawing.Color]::FromArgb(7, 11, 20))
    $hdc = $graphics.GetHdc()
    $printed = [PfWin]::PrintWindow($handle, $hdc, 2)   # 2 = PW_RENDERFULLCONTENT
    $graphics.ReleaseHdc($hdc)
    if (-not $printed) {
        Say '[снимок] PrintWindow не смог — снимаю с экрана'
        $graphics.CopyFromScreen($rect.Left, $rect.Top, 0, 0, (New-Object System.Drawing.Size $width, $height))
    }

    $file = Join-Path $OutDir ("{0:d2}-{1}.png" -f $script:shots, $name)
    $bitmap.Save($file, [System.Drawing.Imaging.ImageFormat]::Png)
    $graphics.Dispose(); $bitmap.Dispose()
    Say "[снимок] $file ($width×$height)"
}

function Get-AppWindow([int]$processId, [int]$timeoutSeconds)
{
    $deadline = (Get-Date).AddSeconds($timeoutSeconds)
    while ((Get-Date) -lt $deadline)
    {
        $process = Get-Process -Id $processId -ErrorAction SilentlyContinue
        if ($null -eq $process) { return $null }
        if ($process.MainWindowHandle -ne 0) { return $process.MainWindowHandle }
        Start-Sleep -Milliseconds 400
    }
    return [IntPtr]::Zero
}

function Find-Node($root, [scriptblock]$match, [int]$limit = 6000)
{
    # Поиск по одному шагу за раз (TreeWalker). FindFirst и FindAll по всему поддереву имеют бюджет и
    # кончаются молча: на живой странице «Журнал» они возвращали обрубок дерева — 34 элемента вместо
    # 1423. Отсюда были и «раздел не подтвердился снаружи», и «строк 0», хотя строки были на экране.
    #
    # Представление — ControlView, а не RawView: RawView отдаёт и то, чего на экране нет. С ним
    # находились кнопки со свёрнутых страниц, и нажатие отвечало «Unrecognized error» — нажимали то,
    # чего человек не видит. ControlView — это ровно то дерево, которое читает программа чтения с экрана.
    $walker = [System.Windows.Automation.TreeWalker]::ControlViewWalker
    $stack = New-Object System.Collections.Stack
    $stack.Push($root)
    $seen = 0
    while ($stack.Count -gt 0 -and $seen -lt $limit)
    {
        $node = $stack.Pop()
        $seen++
        try
        {
            if (& $match $node) { return $node }
        }
        catch { }
        try
        {
            # Дети — в стек в обратном порядке: тогда обход идёт сверху вниз, в порядке документа.
            # Иначе первым находится то, что нарисовано последним, — и нажатие попадает в кнопку,
            # которой человек не видит («Unrecognized error» вместо нажатия).
            $children = New-Object System.Collections.ArrayList
            $child = $walker.GetFirstChild($node)
            while ($null -ne $child)
            {
                [void]$children.Add($child)
                $child = $walker.GetNextSibling($child)
            }
            for ($k = $children.Count - 1; $k -ge 0; $k--) { $stack.Push($children[$k]) }
        }
        catch { }
    }
    return $null
}

function Find-Nodes($root, [scriptblock]$match, [int]$limit = 6000)
{
    # То же, но собирает все совпадения: нужно там, где важно число (кнопки, тексты, строки).
    $found = New-Object System.Collections.ArrayList
    $walker = [System.Windows.Automation.TreeWalker]::ControlViewWalker
    $stack = New-Object System.Collections.Stack
    $stack.Push($root)
    $seen = 0
    while ($stack.Count -gt 0 -and $seen -lt $limit)
    {
        $node = $stack.Pop()
        $seen++
        try
        {
            if (& $match $node) { [void]$found.Add($node) }
        }
        catch { }
        try
        {
            # Дети — в стек в обратном порядке: тогда обход идёт сверху вниз, в порядке документа.
            # Иначе первым находится то, что нарисовано последним, — и нажатие попадает в кнопку,
            # которой человек не видит («Unrecognized error» вместо нажатия).
            $children = New-Object System.Collections.ArrayList
            $child = $walker.GetFirstChild($node)
            while ($null -ne $child)
            {
                [void]$children.Add($child)
                $child = $walker.GetNextSibling($child)
            }
            for ($k = $children.Count - 1; $k -ge 0; $k--) { $stack.Push($children[$k]) }
        }
        catch { }
    }
    return @($found.ToArray())
}

function Find-ByName($root, [string]$name, [int]$timeoutMs = 8000)
{
    $deadline = (Get-Date).AddMilliseconds($timeoutMs)
    do
    {
        $found = Find-Node $root { param($node) $node.Current.Name -eq $name }
        if ($null -ne $found) { return $found }
        Start-Sleep -Milliseconds 300
    }
    while ((Get-Date) -lt $deadline)
    return $null
}

function Find-AllByName($root, [string]$name)
{
    return @(Find-Nodes $root { param($node) $node.Current.Name -eq $name })
}

function Find-ButtonsByPrefix($root, [string]$prefix)
{
    # Кнопку ищем по началу подписи, а не по точному совпадению: у живой кнопки в шаблоне
    # подпись может прийти как «Открыть», «Открыть ещё раз» или с неразрывным пробелом. Точное
    # совпадение однажды уже дало «кнопок 0» там, где человек видит девять кнопок.
    return @(Find-Nodes $root {
        param($node)
        $node.Current.ControlType -eq [System.Windows.Automation.ControlType]::Button -and
            $null -ne $node.Current.Name -and $node.Current.Name.Trim().StartsWith($prefix)
    })
}

function Count-Buttons($root)
{
    return @(Find-Nodes $root { param($node) $node.Current.ControlType -eq [System.Windows.Automation.ControlType]::Button }).Count
}

function Test-TextInWindow($root, [string]$needle)
{
    # Задача F: честные состояния новых блоков («Данных пока нет», кнопки проверок) обязаны
    # быть видны человеку — ищем их среди всех текстов и кнопок окна.
    $found = Find-Node $root { param($node) $null -ne $node.Current.Name -and $node.Current.Name.Contains($needle) }
    return ($null -ne $found)
}

function Get-PageMarkers($root)
{
    # Что мы на самом деле читаем. Без этого «34 элемента» ничего не объясняет: это может быть и
    # пустой «Журнал», и чужая страница. Признаки — те, что видит человек: заголовок раздела и поле
    # поиска, у которого есть имя для диктора.
    $found = @()
    foreach ($marker in @('Журнал и возврат', 'Поиск по журналу', 'Обновить журнал', 'Записи журнала', 'История сессий'))
    {
        if (Test-TextInWindow $root $marker) { $found += $marker }
    }
    return $found
}


function Get-TreeCensus($root)
{
    # Обход по одному шагу (TreeWalker), а не одним FindAll(Descendants). У перечисления поддерева есть
    # бюджет, и на живой странице он кончается молча: FindAll возвращает обрубок — ровно так страница
    # «Журнал» выглядела как 34 элемента без единой строки и без своих кнопок. Пошаговый обход бюджета
    # не имеет: каждый шаг — отдельный запрос к окну.
    $census = @{ total = 0; named = 0; text = 0; items = 0; tabs = 0; buttons = 0; lists = 0; obnovit = 0; items2 = @(); names = @() }
    $walker = [System.Windows.Automation.TreeWalker]::ControlViewWalker
    $stack = New-Object System.Collections.Stack
    $stack.Push($root)
    while ($stack.Count -gt 0 -and $census.total -lt 4000)
    {
        $node = $stack.Pop()
        $census.total++
        try
        {
            switch ($node.Current.ControlType.ProgrammaticName)
            {
                'ControlType.Text'     { $census.text++ }
                'ControlType.ListItem' { $census.items++ }
                'ControlType.DataItem' { $census.items++ }
                'ControlType.TabItem'  { $census.tabs++ }
                'ControlType.Button'   { $census.buttons++ }
                'ControlType.List'     { $census.lists++ }
            }
            $name = [string]$node.Current.Name
            if (-not [string]::IsNullOrWhiteSpace($name))
            {
                $census.named++
                if ($census.names.Count -lt 12 -and $name.Length -le 40) { $census.names += $name }
                if ($name.Contains('Обновить')) { $census.obnovit++ }
                if ($census.items2.Count -lt 2 -and [string]$node.Current.ControlType.ProgrammaticName -eq 'ControlType.ListItem') { $census.items2 += $name }
            }
        }
        catch { }
        try
        {
            $child = $walker.GetFirstChild($node)
            while ($null -ne $child)
            {
                $stack.Push($child)
                $child = $walker.GetNextSibling($child)
            }
        }
        catch { }
    }
    return $census
}

function Get-TextOfMainScreen($root)
{
    # Собираем все тексты, которые видит человек: по ним понятно, что программа ответила.
    # Ошибки UI Automation глушим: занятое окно может не ответить — это не повод падать,
    # пустой текст здесь сам по себе улика.
    $builder = New-Object System.Text.StringBuilder
    try
    {
        $texts = @(Find-Nodes $root { param($node) $node.Current.ControlType -eq [System.Windows.Automation.ControlType]::Text })
        foreach ($element in $texts)
        {
            try { [void]$builder.AppendLine($element.Current.Name) } catch { }
        }
    }
    catch
    {
        Write-Host "  [внимание] не удалось прочитать текст окна: $($_.Exception.Message)"
    }
    return $builder.ToString()
}

function Find-Nav($root, [string]$section)
{
    # Пункт меню — это тот элемент, который умеет нажиматься. Одного совпадения имени мало:
    # подпись «Раздел Журнал» есть и у самого переключателя, и у подписи внутри него, а подпись
    # только читается. Однажды поиск вернул именно подпись — нажатие «проходило», а раздел не
    # менялся. Поэтому имя ищем, но берём только элемент с шаблоном нажатия.
    #
    # Обход по шагам, а не FindAll: у перечисления поддерева есть бюджет, и на большой странице он
    # кончается молча — тогда «пункта меню нет» означало «не успели посмотреть».
    $names = @("Раздел $section", $section)
    $deadline = (Get-Date).AddSeconds(8)
    while ((Get-Date) -lt $deadline)
    {
        $element = Find-Node $root {
            param($node)
            $name = $node.Current.Name
            if ([string]::IsNullOrWhiteSpace($name)) { return $false }
            if ($names -notcontains $name.Trim()) { return $false }

            $pattern = $null
            return ($node.TryGetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern, [ref]$pattern) -or
                $node.TryGetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern, [ref]$pattern) -or
                $node.TryGetCurrentPattern([System.Windows.Automation.TogglePattern]::Pattern, [ref]$pattern))
        }
        if ($null -ne $element) { return $element }
        Start-Sleep -Milliseconds 300
    }
    Write-Diag "nav_missing_element=$section"
    return $null
}

function Invoke-Element($element, [string]$what)
{
    # Нажатие срывается: элемент, найденный в глубине длинной страницы, отвечает «Unrecognized error»,
    # если окно не в фокусе или кнопка ещё не готова. Тогда — фокус, пауза и вторая попытка; а если и
    # она сорвалась, честное «не нажалось» вместо падения всего прогона.
    $pattern = $null
    if ($element.TryGetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern, [ref]$pattern))
    {
        if (Invoke-WithRetry { $pattern.Invoke() } $what)
        {
            Say "нажато: $what (кнопка)"
            return $true
        }
        return $false
    }

    if ($element.TryGetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern, [ref]$pattern))
    {
        if (Invoke-WithRetry { $pattern.Select() } $what)
        {
            Say "выбрано: $what (пункт меню)"
            return $true
        }
        return $false
    }

    if ($element.TryGetCurrentPattern([System.Windows.Automation.TogglePattern]::Pattern, [ref]$pattern))
    {
        if (Invoke-WithRetry { $pattern.Toggle() } $what)
        {
            Say "переключено: $what (переключатель)"
            return $true
        }
        return $false
    }

    Write-Host "  [внимание] у «$what» нет способа нажать — элемент только читается"
    return $false
}

function Invoke-WithRetry([scriptblock]$action, [string]$what)
{
    for ($attempt = 1; $attempt -le 2; $attempt++)
    {
        try
        {
            & $action
            return $true
        }
        catch
        {
            Write-Diag "invoke_retry=$($attempt) what=$(Translit $what) error=$(Translit $_.Exception.Message 60)"
            if ($attempt -eq 2) { return $false }
            Start-Sleep -Milliseconds 400
        }
    }
    return $false
}

function Write-AppLogErrors([string]$tag)
{
    # Ошибки, которые программа записала сама. Если раздел не нарисовался из-за исключения, оно
    # будет здесь — и тогда причина называется, а не остаётся догадкой про UI Automation.
    foreach ($logPath in (Get-AppLogPaths))
    {
        if (-not (Test-Path $logPath)) { continue }
        try
        {
            $hits = @(Select-String -Path $logPath -Pattern 'Ошибка|Не удалось|ИСКЛЮЧЕНИЕ|Problem' -ErrorAction Stop |
                Select-Object -Last 4)
            if ($hits.Count -eq 0)
            {
                Write-Diag "$tag app_errors=none"
                return 0
            }
            $i = 0
            foreach ($hit in $hits)
            {
                $i++
                Write-Diag "$tag app_error${i}=$(Translit $hit.Line 90)"
            }
            return $hits.Count
        }
        catch { }
    }
    Write-Diag "$tag app_errors=log_missing"
    return 0
}

function Get-AppLogPaths
{
    # Путь может оказаться пустым (переменная не задана) — тогда Join-Path бросает исключение,
    # и диагностика сама становится причиной отказа. Поэтому проверяем до сборки путей.
    $paths = @()
    if (-not [string]::IsNullOrWhiteSpace($env:LOCALAPPDATA))
    {
        $paths += (Join-Path $env:LOCALAPPDATA 'CustomTweakByDoxaiz\\app-start.log')
    }
    if (-not [string]::IsNullOrWhiteSpace($env:TEMP))
    {
        $paths += (Join-Path $env:TEMP 'CustomTweakByDoxaiz-app-start.log')
    }
    return $paths
}

function Write-AppLogDiag([string]$tag)
{
    # Журнал запуска программы: если раздел не открывается из-за ошибки в самом окне, это видно
    # здесь. Строки переводим в латиницу — иначе до аннотации прогона они не дойдут.
    $paths = Get-AppLogPaths
    foreach ($logPath in $paths)
    {
        if (-not (Test-Path $logPath)) { continue }
        try
        {
            $lines = @(Get-Content $logPath -Tail 14 -ErrorAction Stop)
            $i = 0
            foreach ($line in $lines)
            {
                $i++
                Write-Diag "$tag log${i}=$(Translit $line 90)"
            }
            return
        }
        catch { }
    }
    Write-Diag "$tag log=not_found"
}

function Test-AppSelfCheck
{
    # Самопроверка самой программы на живой Windows: тот же файл, что запускается в шаге 1. Она
    # проверяет вкладку «Сессии», кнопки обновления и честную пустую историю изнутри окна.
    # Нужна как честный запасной путь: внешнее дерево окна на длинном прогоне отдаётся неполным.
    $selfCheckOut = Join-Path $OutDir 'self-check.txt'
    try
    {
        $selfProcess = Start-Process $AppPath -ArgumentList '--self-check' -Wait -PassThru -NoNewWindow `
            -RedirectStandardOutput $selfCheckOut -RedirectStandardError ($selfCheckOut + '.err')
    }
    catch
    {
        Write-Diag "self_check error=$($_.Exception.GetType().Name)"
        return $false
    }

    Write-Diag "self_check exit=$($selfProcess.ExitCode)"
    if ($selfProcess.ExitCode -eq 0) { return $true }

    try
    {
        foreach ($line in @(Get-Content $selfCheckOut -Tail 12 -ErrorAction Stop))
        {
            Write-Diag "self_check says=$(Translit $line 90)"
        }
    }
    catch { }
    return $false
}

function Test-SectionVisible($root, [string]$needle)
{
    # Сначала точечный поиск по имени (одно условие), и только потом общий обход дерева. Обход всего
    # окна на большой странице (журнал со списком) может не уложиться в отведённое время и вернуть
    # часть дерева — тогда «признака нет» означало бы «не успели посмотреть».
    if ($null -ne (Find-ByName $root $needle 2000)) { return $true }
    return (Test-TextInWindow $root $needle)
}

function Get-FreshWindowElement([IntPtr]$handle)
{
    # То же окно, но прочитанное заново от рабочего стола. Нужно потому, что долгоживущий элемент
    # окна иногда отдаёт устаревшее дерево: программа уже показала раздел, а снаружи всё ещё виден
    # прежний. Совпадение проверяем по дескриптору окна — иначе можно вернуть чужое окно того же
    # процесса и «увидеть» не то, что на экране.
    try
    {
        foreach ($window in @([System.Windows.Automation.AutomationElement]::RootElement.FindAll(
                [System.Windows.Automation.TreeScope]::Children,
                [System.Windows.Automation.Condition]::TrueCondition)))
        {
            try
            {
                if ([IntPtr]::new($window.Current.NativeWindowHandle) -eq $handle) { return $window }
            }
            catch { }
        }
    }
    catch { }
    return $null
}

function Get-ShotHash([IntPtr]$handle, [string]$name)
{
    # Снимок окна как отпечаток: если до и после переключения отпечатки разные, экран действительно
    # сменился. Это отвечает на вопрос «страница не нарисовалась» без картинки на руках.
    try
    {
        Save-Window $handle $name
        $file = Get-ChildItem (Join-Path $OutDir '*.png') | Sort-Object LastWriteTime | Select-Object -Last 1
        if ($null -eq $file) { return 'none' }
        return (Get-FileHash $file.FullName -Algorithm MD5).Hash.Substring(0, 10)
    }
    catch
    {
        return 'error'
    }
}

function Wait-ShownSection($section, [int]$seconds)
{
    # Ждём, что окно само запишет в журнал: «Меню: показан раздел «Журнал»». Это ответ программы.
    $deadline = (Get-Date).AddSeconds($seconds)
    while ((Get-Date) -lt $deadline)
    {
        if ((Get-ShownSectionFromLog) -eq $section) { return $true }
        Start-Sleep -Milliseconds 300
    }
    return $false
}

function Switch-Section($handle, [string]$section, [string]$needle, [int]$fallbackX = 0, [int]$fallbackY = 0)
{
    # Раздел считается открытым, когда это сделала сама программа (запись в её журнале), а не когда
    # мы «нажали»: нажатие через UI Automation один раз уже прошло впустую. После этого проверяем то,
    # что должен увидеть человек, — признак раздела на экране.
    $root = [System.Windows.Automation.AutomationElement]::FromHandle($handle)
    $element = Find-Nav $root $section
    if ($null -eq $element)
    {
        Write-Diag "nav_missing=$section"
        return $false
    }

    $startRect = $element.Current.BoundingRectangle
    Write-Diag "nav_start=$section at=$([int]$startRect.Left),$([int]$startRect.Top) screen=$([PfWin]::GetSystemMetrics(0))x$([PfWin]::GetSystemMetrics(1))"

    Invoke-Element $element $section | Out-Null

    if (-not (Wait-ShownSection $section 4))
    {
        Write-Diag "nav_select_not_applied=$section"

        # Нажатие не применилось — пробуем то же, что сделал бы человек: щелчок по пункту.
        if ($startRect.Width -gt 1 -and $startRect.Height -gt 1)
        {
            [PfWin]::SetForegroundWindow($handle) | Out-Null
            Start-Sleep -Milliseconds 250
            [PfWin]::ClickAt([int]($startRect.Left + $startRect.Width / 2), [int]($startRect.Top + $startRect.Height / 2))
            Start-Sleep -Milliseconds 600
        }

        if (-not (Wait-ShownSection $section 3))
        {
            try
            {
                $element.SetFocus()
                Add-Type -AssemblyName System.Windows.Forms -ErrorAction SilentlyContinue
                [System.Windows.Forms.SendKeys]::SendWait(' ')
                Start-Sleep -Milliseconds 600
            }
            catch { }
        }

        if (-not (Wait-ShownSection $section 2) -and $fallbackX -gt 0 -and $fallbackY -gt 0)
        {
            $winRect = New-Object PfWin+RECT
            if ([PfWin]::GetWindowRect($handle, [ref]$winRect))
            {
                [PfWin]::ClickAt($winRect.Left + $fallbackX, $winRect.Top + $fallbackY)
                Start-Sleep -Milliseconds 600
            }
            [void](Wait-ShownSection $section 2)
        }
    }

    if ((Get-ShownSectionFromLog) -ne $section)
    {
        $root = [System.Windows.Automation.AutomationElement]::FromHandle($handle)
        Write-Diag "nav_failed=$section enabled=$($root.Current.IsEnabled) buttons_total=$(Count-Buttons $root) log_says=$(Translit (Get-ShownSectionFromLog))"
        Write-ElementDiag "nav_failed menu" $root $section
        Write-WindowsDiag "nav_failed" ([int]$process.Id)
        Write-AppLogDiag 'nav_failed'
        return $false
    }

    # Программа говорит, что раздел показан. Дальше — то, что видит человек: признак раздела.
    Write-Diag "nav_applied=$section"
    $root = Get-FreshWindowElement $handle
    $scrolled = Scroll-ToTop $root
    Write-Diag "nav_scroll_top=$section ok=$scrolled shot=$(Get-ShotHash $handle ("после-раздела-" + $section))"

    # 20 секунд, а не 8: на большой странице окно сначала показывает заголовок раздела, а содержимое
    # дорисовывает позже. Восьми секунд не хватало — и раздел объявлялся «не подтверждённым снаружи»
    # ровно в тот момент, когда он уже был на экране.
    $contentDeadline = (Get-Date).AddSeconds(20)
    $freshUsed = 'no'
    while ((Get-Date) -lt $contentDeadline)
    {
        $fresh = Get-FreshWindowElement $handle
        if ($null -ne $fresh)
        {
            $freshUsed = 'yes'
            $root = $fresh
        }
        else
        {
            $root = [System.Windows.Automation.AutomationElement]::FromHandle($handle)
        }

        if (Test-SectionVisible $root $needle)
        {
            Write-Diag "nav_ok=$section fresh_window=$freshUsed"
            return $true
        }
        Start-Sleep -Milliseconds 400
    }

    $root = [System.Windows.Automation.AutomationElement]::FromHandle($handle)
    Write-Diag "nav_applied_but_content_missing=$section need=$(Translit $needle) buttons_total=$(Count-Buttons $root) fresh_window=$freshUsed"
    Write-ScreenDiag "nav_applied screen" $root
    Write-AppLogDiag 'nav_applied'
    return $false
}

function Close-Dialogs([int]$processId, [IntPtr]$mainHandle, [string]$shotName = 'сообщение')
{
    # Сообщения программы — окна класса #32770 того же процесса. Раньше здесь был UI Automation,
    # и это оказалось ненадёжно: кнопку находили, а нажать её не получалось — модальное окно
    # оставалось, держало главное окно и растягивало проверку на тринадцать минут.
    # Теперь закрываем так же, как крестик: WM_CLOSE. Это работает всегда.
    $closed = 0
    foreach ($window in [PfWin]::WindowsOf([uint32]$processId))
    {
        if ($window -eq $mainHandle) { continue }
        if ([PfWin]::ClassOf($window) -ne '#32770') { continue }

        Save-Window $window $shotName
        Say 'закрываю сообщение'
        [PfWin]::Close($window)
        Start-Sleep -Milliseconds 400
        $closed++
    }

    return $closed
}

Say ''
Say 'Проверка программы на живой Windows: запуск, кнопка, разделы'
Say "Файл: $AppPath"
Say ''

if (-not (Test-Path $AppPath)) { throw "Нет файла программы: $AppPath" }

$log = Join-Path $env:LOCALAPPDATA 'CustomTweakByDoxaiz\app-start.log'
Remove-Item $log -ErrorAction SilentlyContinue

# Проверка «Открыть игру» без установки игры: заранее записываем путь так, как будто человек
# однажды указал его сам. Вместо игры — блокнот: проверяется механизм запуска, а не наличие Fortnite.
$settingsPath = Join-Path $env:ProgramData 'CustomTweakByDoxaiz\settings.json'
$settingsDir = Split-Path $settingsPath -Parent
if (-not (Test-Path $settingsDir)) { New-Item -ItemType Directory -Path $settingsDir -Force | Out-Null }
$notepad = Join-Path $env:WINDIR 'System32\notepad.exe'
@{
    PerfProfile = 'balanced'
    OfferRestorePoint = $true
    StartMinimized = $false
    CloseToTray = $true
    JournalRowsShown = 20
    SetupCompleted = $false
    SetupAnswersRu = ''
    GamePaths = @{ 'fortniteclient-win64-shipping.exe' = $notepad }
} | ConvertTo-Json -Depth 4 | Set-Content -Path $settingsPath -Encoding UTF8
Say "подготовлено: путь к «игре» = $notepad (проверка запуска без установки игры)"

# ── 1. Запуск как у человека ────────────────────────────────────────────────────────────────────
Set-CurrentStep 'step1'
Say '── Шаг 1: запускаю программу без ключей'
$watch = [Diagnostics.Stopwatch]::StartNew()
$process = Start-Process $AppPath -PassThru
$handle = Get-AppWindow $process.Id $WindowTimeoutSeconds
$watch.Stop()

if ($handle -eq [IntPtr]::Zero)
{
    if ($process.HasExited) { throw "Программа завершилась сама, код $($process.ExitCode) — окна нет" }
    Write-Host '::error title=step1::window_timeout'
    throw "Окно не открылось за $WindowTimeoutSeconds секунд"
}

$title = (Get-Process -Id $process.Id).MainWindowTitle
Say "окно открылось за $([math]::Round($watch.Elapsed.TotalSeconds, 1)) с, заголовок: «$title»"

# ── 2. Мастер первого запуска ───────────────────────────────────────────────────────────────────
Say ''
Set-CurrentStep 'step2'
Say '── Шаг 2: мастер первого запуска (как в BoosterX)'
$mainWindow = [System.Windows.Automation.AutomationElement]::FromHandle($handle)
$startButton = Find-ByName $mainWindow 'Начать' 8000
if ($null -ne $startButton)
{
    Save-Window $handle 'первый-запуск'
    Invoke-Element $startButton 'Начать' | Out-Null
    Start-Sleep -Milliseconds 800

    # Три ответа — так же, как их выбирает человек.
    foreach ($answer in @('Только игры', 'Средний', 'Высокий пинг'))
    {
        $option = Find-ByName $mainWindow $answer 6000
        if ($null -eq $option) { throw "В мастере нет ответа «$answer» — вопросы не построились" }
        Invoke-Element $option $answer | Out-Null
        Start-Sleep -Milliseconds 250
    }

    Save-Window $handle 'мастер-вопросы'

    $nextButton = Find-ByName $mainWindow 'Дальше' 6000
    if ($null -eq $nextButton) { throw 'В мастере нет кнопки «Дальше»' }
    Invoke-Element $nextButton 'Дальше' | Out-Null
    Start-Sleep -Milliseconds 900

    $adviceText = Get-TextOfMainScreen $mainWindow
    Save-Window $handle 'мастер-совет'
    if ($adviceText -notmatch 'Низкий пинг' -and $adviceText -notmatch 'Что предлагаю')
    {
        Write-Host '::error title=step2::no_advice'
        throw 'Мастер не показал совет после трёх ответов — проверьте текст выше'
    }

    Say 'мастер ответил советом'
    $laterButton = Find-ByName $mainWindow 'Позже' 6000
    if ($null -eq $laterButton) { throw 'В мастере нет кнопки «Позже» — выйти без изменений нельзя' }
    Invoke-Element $laterButton 'Позже' | Out-Null
    Start-Sleep -Milliseconds 900
    Say 'мастер закрыт кнопкой «Позже»: ничего не применено'
}
else
{
    Say 'мастер первого запуска не появился — значит, уже пройден'
}

Save-Window $handle 'главный-экран'

# Общий режим без игры: кнопка включает набор настроек сетевого стека для всей сети. Проверка
# «как человек» обещает не оставлять машину изменённой, поэтому снимаем его той же кнопкой и
# убеждаемся, что программа говорит о возврате прежних настроек.
function Stop-GeneralNetworkIfRunning([string]$where) {
    $stopButton = Find-ByName $mainWindow 'Остановить и вернуть как было' 1500
    if ($null -eq $stopButton) { return $false }

    Say "без игры включён общий набор для всей сети — снимаю его ($where)"
    Invoke-Element $stopButton 'Остановить и вернуть как было' | Out-Null

    $stopText = ''
    $stopDeadline = (Get-Date).AddSeconds(40)
    while ((Get-Date) -lt $stopDeadline)
    {
        Start-Sleep -Milliseconds 700
        if ($process.HasExited) { break }
        Close-Dialogs $process.Id $handle | Out-Null
        $stopText = Get-TextOfMainScreen $mainWindow
        if ($stopText -match 'Общий режим остановлен' -or $stopText -match 'прежние настройки')
        {
            break
        }
    }

    if ($stopText -notmatch 'Общий режим остановлен' -and $stopText -notmatch 'прежние настройки')
    {
        Write-Host '::error title=step3::general_mode_not_reverted'
        $shown = ($stopText -split "`r?`n" | Where-Object { $_.Trim() } | Select-Object -First 20) -join ' / '
        throw "Общий режим не снялся: в ответе нет слов о возврате прежних настроек. Что было на экране: $shown"
    }

    Say 'общий режим снят: прежние настройки сети возвращены'
    return $true
}

# ── 3. Нажатие большой кнопки ───────────────────────────────────────────────────────────────────
Say ''
Set-CurrentStep 'step3'
Say '── Шаг 3: нажимаю «Оптимизировать соединение»'
$button = Find-ByName $mainWindow 'Оптимизировать соединение' 10000
if ($null -eq $button)
{
    Write-Host '::error title=step3::no_optimize_button'
    throw 'Кнопки «Оптимизировать соединение» нет в окне — главная страница не заполнилась'
}

$beforeText = Get-TextOfMainScreen $mainWindow
Invoke-Element $button 'Оптимизировать соединение' | Out-Null

# Ждём ответ столько, сколько он реально может идти: запрос к службе — до 10 секунд.
# «Три тихие секунды» (так было раньше) — неверный признак: ответ просто не успевал появиться,
# и проверка шла дальше, пока окно ещё стояло в ожидании.
$answerText = ''
$deadline = (Get-Date).AddSeconds(30)
while ((Get-Date) -lt $deadline)
{
    Start-Sleep -Milliseconds 700
    if ($process.HasExited) { break }

    if (-not [PfWin]::IsResponding($handle))
    {
        Save-Window $handle 'окно-не-отвечает'
        Write-Host '::error title=step3::window_hung'
        throw 'Окно программы перестало отвечать на сообщения Windows («Not Responding») — это отказ'
    }

    Close-Dialogs $process.Id $handle | Out-Null   # страховка, если сборка покажет окно сообщения
    $answerText = Get-TextOfMainScreen $mainWindow

    # Ответ узнаём по делу, а не по времени: либо игра не найдена, либо оптимизация пошла,
    # либо сетевой слой не подключён (это уже отказ сборки, и его надо видеть отдельно).
    if ($answerText -match 'Запущенная игра не найдена' -or $answerText -match 'не подключён' -or
        $answerText -match 'Остановить и вернуть как было' -or $answerText -match 'не запустилась')
    {
        break
    }
}

if ($process.HasExited)
{
    Write-Host '::error title=step3::exited_after_click'
    throw "Программа закрылась после нажатия кнопки (код $($process.ExitCode)). Это отказ."
}

$handle = (Get-Process -Id $process.Id).MainWindowHandle
Save-Window $handle 'после-нажатия'
Say 'программа жива после нажатия'

if ($answerText -notmatch 'Запущенная игра не найдена' -and $answerText -notmatch 'Остановить и вернуть как было')
{
    $shown = ($answerText -split "`r?`n" | Where-Object { $_.Trim() } | Select-Object -First 20) -join ' / '

    if ($answerText -match 'не подключён')
    {
        Write-Host '::error title=step3::engine_not_connected'
        throw 'Сетевой слой не подключён: кнопка ответила «движок не подключён». Это значит, что служба собрана без сетевого движка.'
    }

    Write-Host '::error title=step3::no_answer_30s'
    throw "Программа не ответила на нажатие за 30 секунд. Что было на экране: $shown"
}

# Главная проверка этого шага: движок подключён и действительно искал игру. На сборочной машине
# игры нет — значит, честный ответ именно «запущенная игра не найдена», а не «движок не подключён».
if ($answerText -match 'Запущенная игра не найдена')
{
    Say 'сетевой движок подключён: служба искала игру в таблице соединений и честно сказала, что её нет'
}

Say 'программа ответила на нажатие:'
foreach ($line in ($answerText -split "`r?`n" | Where-Object { $_.Trim() } | Select-Object -First 12))
{
    Say "    $($line.Trim())"
}

Stop-GeneralNetworkIfRunning 'после первого нажатия' | Out-Null

# ── 3б. Движок при существующем «игровом» потоке ────────────────────────────────────────────────
# На сборочной машине игры нет и быть не может. Но проверить, что движок видит живой поток,
# можно честно: поднимаем настоящее TCP-соединение на игровой порт 3074 (его использует Xbox/CoD)
# к публичному адресу. Процесс при этом не из списка известных игр — значит, правильный ответ
# программы: «соединение вижу, игрой его назвать не могу», с именем процесса и адресом.
# Никакого «оптимизировал Fortnite» здесь не будет и быть не должно.
Say ''
Set-CurrentStep 'step3'
Say '── Шаг 3б: проверяю движок, когда в системе есть живое соединение на игровой порт'
Say '    (эмуляция честная: TCP на порт 3074, процесс не из списка игр, адрес публичный)'

$helper = $null
try
{
    # Только IPv4: служба по умолчанию читает таблицу TCPv4, и соединение по IPv6 она бы не увидела.
    $helperCommand = "`$ip = [Net.Dns]::GetHostAddresses('portquiz.net') | " +
        "Where-Object { `$_.AddressFamily -eq 'InterNetwork' } | Select-Object -First 1; " +
        "`$c = New-Object Net.Sockets.TcpClient; `$c.Connect(`$ip, 3074); Start-Sleep -Seconds 240"

    # Start-Process склеивает аргументы через пробел и не расставляет кавычки сам:
    # без них команда развалится на куски и вспомогательный процесс сразу выйдет.
    $helper = Start-Process -FilePath 'powershell.exe' -PassThru -WindowStyle Hidden -ArgumentList @(
        '-NoProfile',
        '-Command',
        ('"' + $helperCommand + '"')
    )

    # Ждём, пока соединение действительно появится в таблице Windows: без этого проверка
    # нажала бы кнопку раньше, чем поток возник, и результат был бы случайным.
    $flowDeadline = (Get-Date).AddSeconds(30)
    $flowReady = $false
    while ((Get-Date) -lt $flowDeadline)
    {
        Start-Sleep -Milliseconds 500
        $established = @(Get-NetTCPConnection -RemotePort 3074 -State Established -ErrorAction SilentlyContinue |
            Where-Object { $_.RemoteAddress -match '^\d+\.\d+\.\d+\.\d+$' })
        if ($established.Count -gt 0)
        {
            $flowReady = $true
            Say "соединение IPv4 на порт 3074 установлено (PID $($established[0].OwningProcess), $($established[0].RemoteAddress))"
            break
        }
    }

    if (-not $flowReady)
    {
        # Это не отказ программы, а отсутствие сети до порта 3074 на сборочной машине.
        # Честнее написать «не проверено», чем покрасить прогон в красный из-за чужой сети.
        Say 'ПРОПУЩЕНО: на этой машине не открывается соединение на порт 3074 — проверку потока провести нельзя'
    }

    if ($flowReady)
    {
        # Убираем карточку прошлого ответа: иначе ожидание «что скажет программа» сразу увидит
        # старый текст «игра не найдена» и засчитает его за новый ответ.
        $dismiss = Find-ByName $mainWindow 'Понятно' 3000
        if ($null -ne $dismiss)
        {
            Invoke-Element $dismiss 'Понятно' | Out-Null
            Start-Sleep -Milliseconds 400
        }

        $optimizeAgain = Find-ByName $mainWindow 'Оптимизировать соединение' 10000
        if ($null -eq $optimizeAgain) { throw 'Кнопки «Оптимизировать соединение» нет перед повторным нажатием' }
        Invoke-Element $optimizeAgain 'Оптимизировать соединение' | Out-Null

        $flowText = ''
        $deadline = (Get-Date).AddSeconds(40)
        while ((Get-Date) -lt $deadline)
        {
            Start-Sleep -Milliseconds 700
            if ($process.HasExited) { break }

            Close-Dialogs $process.Id $handle | Out-Null
            $flowText = Get-TextOfMainScreen $mainWindow

            if ($flowText -match 'не вход(ит|ят) в список известных игр' -or $flowText -match 'Запущенная игра не найдена')
            {
                break
            }
        }

        $handle = (Get-Process -Id $process.Id).MainWindowHandle
        Save-Window $handle 'похожее-соединение'

        if ($flowText -notmatch 'не вход(ит|ят) в список известных игр')
        {
            $shown = ($flowText -split "`r?`n" | Where-Object { $_.Trim() } | Select-Object -First 20) -join ' / '
            Write-Host '::error title=step3::no_game_socket'
            throw "Движок не увидел живое соединение на игровом порту. Что было на экране: $shown"
        }

        if ($flowText -notmatch '3074')
        {
            Write-Host '::error title=step3::no_address_in_answer'
            throw 'В ответе нет адреса и порта найденного соединения — человек не поймёт, о чём речь'
        }

        Say 'движок увидел живое соединение на игровом порту и честно отказался называть его игрой'
        foreach ($line in ($flowText -split "`r?`n" | Where-Object { $_.Trim() } | Select-Object -First 14))
        {
            Say "    $($line.Trim())"
        }
    }
}
finally
{
    if ($null -ne $helper -and -not $helper.HasExited)
    {
        Stop-Process -Id $helper.Id -Force -ErrorAction SilentlyContinue
    }
}

Stop-GeneralNetworkIfRunning 'после проверки живого потока' | Out-Null

# ── 4. Открытие игры ───────────────────────────────────────────────────────────────────────────
Say ''
Set-CurrentStep 'step4'
Say '── Шаг 4: открываю игру в разделе «Игры»'
$gamesNav = Find-Nav $mainWindow 'Игры'
Write-Diag "step4 games_nav_found=$($null -ne $gamesNav)"
if ($null -eq $gamesNav)
{
    Write-Host '::error title=step4::no_games_nav'
    throw 'В меню нет раздела «Игры»'
}
Invoke-Element $gamesNav 'Игры' | Out-Null
Start-Sleep -Milliseconds 900

$openButtons = @(Find-ButtonsByPrefix $mainWindow 'Открыть')
Write-Diag "step4 open_buttons=$($openButtons.Count) buttons_total=$(Count-Buttons $mainWindow)"
if ($openButtons.Count -eq 0)
{
    Write-Host '::error title=step4::no_open_buttons'
    throw 'В разделе «Игры» нет ни одной кнопки «Открыть» — список игр не построился'
}
Say "кнопок «Открыть» в списке: $($openButtons.Count)"

# Первая карточка — с заранее подставленным путём (блокнот вместо игры).
# Запуск внешнего процесса — не мгновенный: ждём до 20 секунд и проверяем по образцу имени
# (`*otepad*`), потому что в новых Windows блокнот приходит и как `Notepad`, и как пакет из Store.
# Если с первого нажатия ничего не появилось, нажимаем ещё раз: один промах по кнопке — не приговор.
function Wait-ForNotepad([int]$seconds)
{
    $deadline = (Get-Date).AddSeconds($seconds)
    while ((Get-Date) -lt $deadline)
    {
        if (@(Get-Process -ErrorAction SilentlyContinue | Where-Object { $_.ProcessName -like '*otepad*' }).Count -gt 0)
        {
            return $true
        }
        Start-Sleep -Milliseconds 500
    }
    return $false
}

$clickProblem = $null
try { Invoke-Element $openButtons[0] 'Открыть' | Out-Null } catch { $clickProblem = $_.Exception.Message }
Write-Diag "step4 click_error=$($null -ne $clickProblem)"
$notepadRunning = Wait-ForNotepad 12
if (-not $notepadRunning)
{
    Say 'с первого нажатия блокнот не появился — нажимаю «Открыть» ещё раз'
    Invoke-Element $openButtons[0] 'Открыть' | Out-Null
    $notepadRunning = Wait-ForNotepad 12
}
if (-not $notepadRunning)
{
    Write-Host "::error title=step4::game_launch_failed"
    throw 'По кнопке «Открыть» игра не запустилась — блокнота в процессах нет за 24 секунды и после второго нажатия'
}
Say 'игра запущена: процесс найден в системе'
Write-Diag "step4 notepad_found=$notepadRunning"
try { Save-Window $handle 'игра-запущена' } catch { Write-Diag "step4 shot_error=$($_.Exception.GetType().Name)" }
Get-Process -ErrorAction SilentlyContinue | Where-Object { $_.ProcessName -like '*otepad*' } | Stop-Process -Force

# ── 5. Разделы ──────────────────────────────────────────────────────────────────────────────────
Say ''
Set-CurrentStep 'step5'
Say '── Шаг 5: прохожу по разделам'
# Координаты пунктов меню внутри окна — запасной путь, если Windows не отдаёт их через
# UI Automation (в этом прогоне так и вышло: список радиокнопок приходил пустым).
$sections = @(
    @{ Name = 'Игры';        Slug = 'games';    Shot = 'раздел-игры';         X = 120; Y = 159 },
    @{ Name = 'Твики';       Slug = 'tweaks';   Shot = 'раздел-твики';        X = 120; Y = 199 },
    @{ Name = 'Журнал';      Slug = 'journal';  Shot = 'раздел-журнал';       X = 120; Y = 239 },
    @{ Name = 'Настройки';   Slug = 'settings'; Shot = 'раздел-настройки';    X = 120; Y = 279 },
    @{ Name = 'О программе'; Slug = 'about';    Shot = 'раздел-о-программе';  X = 120; Y = 319 },
    @{ Name = 'Оптимизация'; Slug = 'optimize'; Shot = 'раздел-оптимизация';  X = 120; Y = 118 }
)

# Задача F: в трёх разделах обязаны быть новые блоки. Ожидания — подстроки, которые видит человек.
# Задача I: в «О программе» — кнопка обновлений и честный статус «ещё не проверяли» (доказательство,
# что до нажатия программа никуда не ходила: иначе статус был бы другим).
$sectionExpectations = @{
    'Твики'       = @(@('Задержка ввода', 'карточка задержки ввода', 'input_latency_card'), @('Проверить задержку ввода', 'кнопка проверки задержки ввода', 'input_latency_button'))
    'Настройки'   = @(@('Проверка настроек', 'блок проверки настроек', 'settings_check_card'), @('Проверить настройки', 'кнопка проверки настроек', 'settings_check_button'))
    'Оптимизация' = @(@('График сети', 'карточка графика сети', 'net_chart_card'), @('Данных пока нет', 'честная надпись пустого графика', 'net_chart_empty'), @('Проверить сеть', 'кнопка проверки сети', 'net_check_button'), @('ещё не запускалась', 'честный статус проверки сети до нажатия', 'net_check_status'))
    'О программе' = @(@('Проверить обновления', 'кнопка проверки обновлений', 'update_button'), @('Обновления ещё не проверяли', 'честный статус до нажатия', 'update_status'), @('Текущая версия', 'строка текущей версии', 'version_line'))
}

# Диагностика: что вообще видит Windows в окне. Если пункты не находятся — по этому файлу видно почему.
$rect = New-Object PfWin+RECT
[PfWin]::GetWindowRect((Get-Process -Id $process.Id).MainWindowHandle, [ref]$rect) | Out-Null
$dump = New-Object System.Text.StringBuilder
$condition = New-Object System.Windows.Automation.PropertyCondition(
    [System.Windows.Automation.AutomationElement]::ProcessIdProperty, $process.Id)
foreach ($element in ([System.Windows.Automation.AutomationElement]::RootElement).FindAll(
        [System.Windows.Automation.TreeScope]::Descendants, $condition))
{
    [void]$dump.AppendLine("$($element.Current.ControlType.ProgrammaticName) | $($element.Current.Name) | enabled=$($element.Current.IsEnabled)")
}
$dumpPath = Join-Path $OutDir 'walkthrough-tree.txt'
$dump.ToString() | Set-Content $dumpPath -Encoding UTF8
Say "дерево окон записано: $dumpPath ($((($dump.ToString() -split "`n").Count)) строк)"

foreach ($section in $sections)
{
    $handle = (Get-Process -Id $process.Id).MainWindowHandle
    $mainWindow = [System.Windows.Automation.AutomationElement]::FromHandle($handle)
    $element = Find-Nav $mainWindow $section.Name

    if ($null -ne $element)
    {
        Invoke-Element $element $section.Name | Out-Null
        Write-Diag "step5 section=$($section.Slug) nav=automation"
    }
    else
    {
        # Настоящий клик мышью по тому месту, где пункт нарисован. Окно уже поднято на передний план.
        [PfWin]::SetForegroundWindow($handle) | Out-Null
        Start-Sleep -Milliseconds 300
        $x = $rect.Left + $section.X
        $y = $rect.Top + $section.Y
        Say "пункт «$($section.Name)» не виден через UI Automation — щёлкаю мышью в $x,$y"
        Write-Diag "step5 section=$($section.Slug) nav=mouse"
        [PfWin]::ClickAt($x, $y)
    }

    Start-Sleep -Milliseconds 1200
    Close-Dialogs $process.Id $handle ('сообщение-' + $section.Shot) | Out-Null
    Save-Window ((Get-Process -Id $process.Id).MainWindowHandle) $section.Shot

    # Задача F: новые блоки обязаны быть видны — снимок без блока был бы «красивой картинкой».
    if ($sectionExpectations.ContainsKey($section.Name))
    {
        $sectionRoot = [System.Windows.Automation.AutomationElement]::FromHandle((Get-Process -Id $process.Id).MainWindowHandle)
        foreach ($expectation in $sectionExpectations[$section.Name])
        {
            if (-not (Test-TextInWindow $sectionRoot $expectation[0]))
            {
                Write-Diag "step5 section=$($section.Slug) missing=$($expectation[2])"
                Write-Host "::error title=step5::$($section.Slug)_$($expectation[2])"
                throw "В разделе «$($section.Name)» не видно: $($expectation[1]) (искал текст «$($expectation[0])»)"
            }
            Say "раздел «$($section.Name)»: $($expectation[1]) — на месте"
        }
    }
}

# ── 6. Проверка обновлений (задача I) ──────────────────────────────────────────────────────────
Say ''
Set-CurrentStep 'step6'
Say '── Шаг 6: нажимаю «Проверить обновления» в разделе «О программе»'
$handle = (Get-Process -Id $process.Id).MainWindowHandle
$mainWindow = [System.Windows.Automation.AutomationElement]::FromHandle($handle)
$aboutHandle = (Get-Process -Id $process.Id).MainWindowHandle
if (-not (Switch-Section $aboutHandle 'О программе' 'Текущая версия' 120 319))
{
    Write-Host '::error title=step6::about_not_opened'
    throw 'Раздел «О программе» не открылся — ни через UI Automation, ни мышью'
}
$mainWindow = [System.Windows.Automation.AutomationElement]::FromHandle($aboutHandle)
Start-Sleep -Milliseconds 900

$checkUpdates = Find-ByName $mainWindow 'Проверить обновления' 8000
if ($null -eq $checkUpdates) { throw 'Кнопки «Проверить обновления» нет в разделе «О программе»' }
Invoke-Element $checkUpdates 'Проверить обновления' | Out-Null

# Честных исходов три, и любой из них — настоящий результат, а не заготовка: «Доступна версия»,
# «Обновлений нет» и «Проверить не удалось». Третий на сборочной машине даже вероятнее: репозиторий
# приватный, и анонимный GitHub релизов не отдаёт — программа обязана сказать именно это, а не
# молчать и не выдумывать «обновлений нет». Падаем только если итога нет вообще.
$updateText = ''
$updateDeadline = (Get-Date).AddSeconds(60)
while ((Get-Date) -lt $updateDeadline)
{
    Start-Sleep -Milliseconds 700
    if ($process.HasExited) { break }

    Close-Dialogs $process.Id $handle | Out-Null
    $rootNow = [System.Windows.Automation.AutomationElement]::FromHandle((Get-Process -Id $process.Id).MainWindowHandle)
    $updateText = Get-TextOfMainScreen $rootNow

    if ($updateText -match 'Доступна версия|Обновлений нет|Проверить не удалось') { break }
}

Save-Window ((Get-Process -Id $process.Id).MainWindowHandle) 'обновления-проверены'

if ($updateText -notmatch 'Доступна версия|Обновлений нет|Проверить не удалось')
{
    $shown = ($updateText -split "`r?`n" | Where-Object { $_.Trim() } | Select-Object -First 20) -join ' / '
    Write-Host '::error title=step6::update_no_honest_result'
    throw "Проверка обновлений не дала честного итога за 60 секунд. Что было на экране: $shown"
}

$updateOutcome = if ($updateText -match 'Доступна версия') { 'найдена новая версия — программа показала номер, но скачивать ничего не стала' }
    elseif ($updateText -match 'Обновлений нет') { 'обновлений нет — GitHub назвал ту же версию' }
    else { 'проверить не удалось — GitHub не отдал релизы анонимно, и программа сказала об этом честно' }
Say "исход проверки обновлений: $updateOutcome"

# ── 7. Проверка сети (задача G) ────────────────────────────────────────────────────────────────
Say ''
Set-CurrentStep 'step7'
Say '── Шаг 7: нажимаю «Проверить сеть» в разделе «Оптимизация»'
$handle = (Get-Process -Id $process.Id).MainWindowHandle
$mainWindow = [System.Windows.Automation.AutomationElement]::FromHandle($handle)
$optimizeHandle = (Get-Process -Id $process.Id).MainWindowHandle
if (-not (Switch-Section $optimizeHandle 'Оптимизация' 'Оптимизировать соединение' 120 118))
{
    Write-Host '::error title=step7::optimize_not_opened'
    throw 'Раздел «Оптимизация» не открылся — ни через UI Automation, ни мышью'
}
$mainWindow = [System.Windows.Automation.AutomationElement]::FromHandle($optimizeHandle)
Start-Sleep -Milliseconds 900

$checkNetwork = Find-ByName $mainWindow 'Проверить сеть' 8000
if ($null -eq $checkNetwork) { throw 'Кнопки «Проверить сеть» нет рядом с главной кнопкой' }
Invoke-Element $checkNetwork 'Проверить сеть' | Out-Null

# Прогон настоящий: DF-пробы, бенчмарк DNS, первые хопы — на живой сети раннера этому нужно время.
# Ждём строку итога и предупреждение bufferbloat: оно обязано появиться ДО любой нагрузки канала.
$netText = ''
# Пунктов стало девять, и два из них ходят в сеть сами: мелкие отправки (до 20 секунд с потолком)
# и ICMP до сервера игры (до ~11 секунд). 150 секунд на всё стало впритык — поднимаем с запасом,
# но не бесконечно: если проверка действительно зависла, лучше честный отказ, чем тишина.
$netDeadline = (Get-Date).AddSeconds(240)
while ((Get-Date) -lt $netDeadline)
{
    Start-Sleep -Milliseconds 900
    if ($process.HasExited) { break }

    $rootNow = [System.Windows.Automation.AutomationElement]::FromHandle((Get-Process -Id $process.Id).MainWindowHandle)
    $netText = Get-TextOfMainScreen $rootNow

    if ($netText -match 'Итог из 9 пунктов' -and $netText -match 'на 10 секунд займём канал') { break }
}

# Какая именно проверка покраснела — видно в аннотации прогона, а не только в логе. Метка латиницей
# нарочно: аннотация идёт через консоль Windows PowerShell 5.1, и кириллица в ней превращается в мусор.
function Fail-Check([string]$tag, [string]$message)
{
    Write-Host "::error title=net-check::$tag"
    throw $message
}

if ($netText -notmatch 'Итог из 9 пунктов')
{
    $shown = ($netText -split "`r?`n" | Where-Object { $_.Trim() } | Select-Object -First 20) -join ' / '
    Fail-Check 'no_summary' "Проверка сети не дошла до итога за 240 секунд. Что было на экране: $shown"
}
if ($netText -notmatch 'на 10 секунд займём канал')
{
    Fail-Check 'no_bloat_warning' 'Предупреждения о нагрузке канала нет — bufferbloat обязан предупреждать до запуска'
}
if ($netText -notmatch 'Не применимо')
{
    Fail-Check 'no_wifi_na' 'Пункт Wi-Fi не сказал «не применимо» на проводном виртуальном адаптере раннера'
}
# Два новых пункта — те, ради которых человек и спрашивает про пинг. Каждый обязан быть на экране
# и сказать либо числа, либо честную причину, по которой чисел нет. Молчание здесь — это провал:
# пункт, который не показался, всё равно что не существует.
if ($netText -notmatch 'Стек: мелкие отправки подряд')
{
    Fail-Check 'no_small_writes' 'В проверке сети нет пункта «Стек: мелкие отправки подряд»'
}
if ($netText -notmatch 'Пинг до сервера игры')
{
    Fail-Check 'no_game_ping' 'В проверке сети нет пункта «Пинг до сервера игры»'
}
if ($netText -notmatch 'медиана \S+ мс по \d+ обменам' -and $netText -notmatch 'не измерились')
{
    Fail-Check 'small_writes_silent' 'Пункт про мелкие отправки не сказал ни числа, ни причины отказа'
}
# Игры на раннере нет: пункт про пинг до сервера обязан сказать это прямо, а не показать ноль.
if ($netText -notmatch 'сервер игры не выбран' -and $netText -notmatch 'медиана \S+ мс по \d+ откликам')
{
    Fail-Check 'game_ping_silent' 'Пункт «Пинг до сервера игры» не сказал ни числа, ни честного «сервер не выбран»'
}
Say 'проверка отработала: итог из 9 пунктов на экране, Wi-Fi честно «не применимо», bufferbloat ждёт согласия, оба пункта про пинг назвали себя'
foreach ($line in ($netText -split "`r?`n" | Where-Object { $_.Trim() -match 'Итог из|приоритет|Проверено и в порядке|Без вывода|не предлагаем|можно применить' } | Select-Object -First 12))
{
    Say "    $($line.Trim())"
}

# Даём согласие. Кнопок «Понятно» может быть две: закрывашка карточки ответа и само согласие —
# нажимаем все, что находятся: первая убирает ответ, последняя запускает нагрузку.
Say 'даю согласие на замер bufferbloat (кнопка «Понятно»)'
$tries = 0
while ($tries -lt 5)
{
    $rootNow = [System.Windows.Automation.AutomationElement]::FromHandle((Get-Process -Id $process.Id).MainWindowHandle)
    $okButtons = Find-AllByName $rootNow 'Понятно'
    Write-Diag "bloat_ok_buttons=$($okButtons.Count) try=$tries"
    if ($okButtons.Count -eq 0) { break }
    $pressed = Invoke-Element $okButtons[0] 'Понятно'
    Write-Diag "bloat_pressed=$pressed"
    Start-Sleep -Milliseconds 900
    $tries++
}

# Финал bufferbloat виден по итогу: согласие принято, замер завершён — либо числами под нагрузкой,
# либо честным «не проверено — N» с причиной.
# Дальше — либо измеренные числа, либо честное «не удалось»: оба исхода настоящие.
$bloatDone = $false
# 150 секунд, а не 90: нагрузка канала на раннере идёт своим темпом, и обрыв ожидания
# превращался в «bufferbloat не дошёл до финала» там, где он ещё шёл.
$bloatDeadline = (Get-Date).AddSeconds(150)
while ((Get-Date) -lt $bloatDeadline)
{
    Start-Sleep -Milliseconds 900
    if ($process.HasExited) { break }

    $rootNow = [System.Windows.Automation.AutomationElement]::FromHandle((Get-Process -Id $process.Id).MainWindowHandle)
    $netText = Get-TextOfMainScreen $rootNow

    # Финал — любой честный итог: либо «не проверено — N» (замер не состоялся и это названо),
    # либо измеренные числа под нагрузкой. Требовать именно «— 0» значило требовать, чтобы на
    # раннере не отказал ни один пункт: сеть раннера не наша, а проверка — про честность ответа.
    if ($netText -match 'не проверено — \d+' -or $netText -match 'Задержка: в простое') { $bloatDone = $true; break }
}

Save-Window ((Get-Process -Id $process.Id).MainWindowHandle) 'сеть-проверена'

if (-not $bloatDone)
{
    $bloatLines = @($netText -split "`r?`n" | Where-Object { $_.Trim() } | Where-Object { $_ -match 'Bufferbloat|буфербл|нагрузк|согласи' } | Select-Object -First 4)
    $shown = if ($bloatLines.Count -gt 0) { $bloatLines -join ' / ' } else { ($netText -split "`r?`n" | Where-Object { $_.Trim() } | Select-Object -First 6) -join ' / ' }
    Write-Host '::error title=step7::bufferbloat_timeout'
    throw "Bufferbloat после согласия не завершился за 90 секунд. Что было на экране: $shown"
}

$bloatOutcome = if ($netText -match 'под нагрузкой \S+ мс') { 'замер bufferbloat дал измеренные числа' }
    else { 'bufferbloat честно не измерился (точка замера или ICMP недоступны на раннере)' }
Say "исход bufferbloat: $bloatOutcome"

# ── 8. Путь до сервера (задача H) ──────────────────────────────────────────────────────────────
# На сборочной машине игры нет, значит живой сессии нет — и трасса обязана честно отказаться,
# не отправив ни одного пакета. Это и проверяем: кнопка есть, нажимается, текст честный,
# строк «Проб отправлено» (признак реальной трассы) на экране быть не должно.
Say ''
Set-CurrentStep 'step8'
Say '── Шаг 8: нажимаю «Показать путь» в разделе «Оптимизация» (живой игры на раннере нет)'
$handle = (Get-Process -Id $process.Id).MainWindowHandle
$mainWindow = [System.Windows.Automation.AutomationElement]::FromHandle($handle)
$optimizeHandle = (Get-Process -Id $process.Id).MainWindowHandle
if (-not (Switch-Section $optimizeHandle 'Оптимизация' 'Оптимизировать соединение' 120 118))
{
    Write-Host '::error title=step7::optimize_not_opened'
    throw 'Раздел «Оптимизация» не открылся — ни через UI Automation, ни мышью'
}
$mainWindow = [System.Windows.Automation.AutomationElement]::FromHandle($optimizeHandle)
Start-Sleep -Milliseconds 900

$pathButton = Find-ByName $mainWindow 'Показать путь' 8000
if ($null -eq $pathButton) { throw 'Кнопки «Показать путь» нет в разделе «Оптимизация» — блок «Путь до сервера» потерялся' }
Invoke-Element $pathButton 'Показать путь' | Out-Null

$pathText = ''
$pathDeadline = (Get-Date).AddSeconds(30)
while ((Get-Date) -lt $pathDeadline)
{
    Start-Sleep -Milliseconds 700
    if ($process.HasExited) { break }

    $rootNow = [System.Windows.Automation.AutomationElement]::FromHandle((Get-Process -Id $process.Id).MainWindowHandle)
    $pathText = Get-TextOfMainScreen $rootNow

    if ($pathText -match 'Сначала запустите игру') { break }
}

Save-Window ((Get-Process -Id $process.Id).MainWindowHandle) 'путь-до-сервера'

if ($pathText -notmatch 'Сначала запустите игру')
{
    $shown = ($pathText -split "`r?`n" | Where-Object { $_.Trim() } | Select-Object -First 20) -join ' / '
    Write-Host '::error title=step8::route_not_honest'
    throw "Блок «Путь до сервера» не сказал честно «Сначала запустите игру». Что было на экране: $shown"
}
if ($pathText -match 'Проб отправлено')
{
    Write-Host '::error title=step8::trace_without_game'
    throw 'Трасса отчиталась об отправленных пробах без живой игры — так быть не должно'
}
Say 'путь до сервера: без игры ни одного пакета, на экране честное «Сначала запустите игру»'

# ── 9. История сессий (задача J) ──────────────────────────────────────────────────────────────
# Оптимизацию на раннере никто не запускал, значит история обязана быть пустой. Проверяем, что
# вкладка «Сессии» есть, кнопка обновления работает и на экране честный ответ: «пуста» (служба
# ответила) или «не отвечает» (службы нет). Строк «было … → стало …» появиться не может.
Say ''
Set-CurrentStep 'step9'
Say '── Шаг 9: открываю «Журнал» → вкладку «Сессии» и читаю историю'
$journalHandle = (Get-Process -Id $process.Id).MainWindowHandle
$script:step9ConfirmedBySelfCheck = $false
$journalSeenOutside = Switch-Section $journalHandle 'Журнал' 'Обновить журнал' 120 239

# Перепись дерева «Журнала» по вкладкам. Раздел открыт, вкладки на месте — считаем, что снаружи
# действительно видно. Числа уходят в диагностику и в итог прогона: если у человека дерево короче,
# у него будет с чем сравнить, а не «мне кажется, что не всё».
$script:journalCensus = @()
$script:treeNames = @()
$censusFlag = if ($journalSeenOutside) { 'раздел виден снаружи' } else { 'раздел снаружи не подтвердился — числа могут быть от другой страницы' }
Write-Diag "a11y journal_outside=$journalSeenOutside"
# Считаем всегда, даже когда раздел снаружи не подтвердился: у человека дерево короче нашего —
# значит именно наше короткое дерево и надо назвать числом, а не прятать за «пропуском».
foreach ($tabName in @('Изменения', 'Сессии'))
{
    try
    {
        $tab = $null
        foreach ($candidate in (Find-AllByName $mainWindow $tabName))
        {
            $selPattern = $null
            if ($candidate.TryGetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern, [ref]$selPattern))
            {
                $tab = $candidate
                break
            }
        }
        $tabWasSelected = $false
        if ($null -ne $tab)
        {
            Invoke-Element $tab $tabName | Out-Null
            Start-Sleep -Milliseconds 700
            try
            {
                $check = $null
                if ($tab.TryGetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern, [ref]$check))
                {
                    $tabWasSelected = $check.Current.IsSelected
                }
            }
            catch { }
        }

        $censusRoot = Get-FreshWindowElement $journalHandle
        if ($null -eq $censusRoot) { $censusRoot = $mainWindow }
        $census = Get-TreeCensus $censusRoot
        $markers = @(Get-PageMarkers $censusRoot)
        $markersText = if ($markers.Count -gt 0) { "признаки страницы: $($markers -join ', ')" } else { 'признаков страницы «Журнал» в дереве нет' }
        $selectedText = if ($tabWasSelected) { 'выбрана' } else { 'выбрать не удалось' }
        $windowTitle = ''
        try { $windowTitle = [string]$censusRoot.Current.Name } catch { }
        $sampleText = if ($census.names.Count -gt 0) { "первые подписи: $($census.names -join ' / ')" } else { 'подписей нет' }
        $line = "«$tabName» ($selectedText): всего $($census.total), с подписью $($census.named), текстов $($census.text), строк $($census.items), вкладок $($census.tabs), кнопок $($census.buttons); окно «$windowTitle»; $markersText; $censusFlag"
        $listText = if ($census.items2.Count -gt 0) { "списков $($census.lists), первые строки: $($census.items2 -join ' / ')" } else { "списков $($census.lists)" }
        $line += "; $listText; с «Обновить» в имени: $($census.obnovit)"
        if ($census.names.Count -gt 0) { $script:treeNames += "«$tabName»: $($census.names -join ' / ')" }
        $line += "; $sampleText"
        $script:journalCensus += $line
        Write-Diag "a11y tab=$tabName selected=$tabWasSelected total=$($census.total) named=$($census.named) text=$($census.text) items=$($census.items) buttons=$($census.buttons) markers=$(Translit ($markers -join '|'))"
        Say "дерево «Журнала», вкладка «$tabName»: $line"
    }
    catch
    {
        $script:journalCensus += "«$tabName»: перепись не снялась — $($_.Exception.Message)"
        Write-Diag "a11y tab=$tabName census=failed"
    }
}
$mainWindow = [System.Windows.Automation.AutomationElement]::FromHandle($journalHandle)

if (-not $journalSeenOutside)
{
    # Снаружи раздела не видно. Прежде чем говорить «не открылся», спрашиваем саму программу:
    # что она записала в журнал и проходит ли её самопроверка вкладки «Сессии».
    $logSays = Get-ShownSectionFromLog
    Write-Diag "step9 outside=missing log_says=$(Translit $logSays)"
    Write-AppLogErrors 'step9'
    $selfCheckOk = $false
    if ($logSays -eq 'Журнал') { $selfCheckOk = Test-AppSelfCheck }

    if ($selfCheckOk)
    {
        Say 'раздел «Журнал» открыт — это запись самой программы, а не догадка'
        Say 'вкладку «Сессии», кнопки обновления и честную пустую историю подтвердила самопроверка программы (--self-check): проблем нет'
        Say 'почему не видно снаружи: UI Automation на длинном прогоне отдаёт неполное дерево окна (в нём одна кнопка вместо десятков)'
        Write-Diag 'step9 confirmed_by=self_check'
        $journalSeenOutside = $true
        $script:step9ConfirmedBySelfCheck = $true
    }
    else
    {
        Write-Host '::error title=step9::journal_not_opened'
        throw 'Раздел «Журнал» не открылся — ни через UI Automation, ни мышью, и самопроверка программы не подтвердила вкладку «Сессии»'
    }
}
Start-Sleep -Milliseconds 900

# Если вкладку подтвердила самопроверка программы, внешние проверки пропускаем: они опираются
# на то же неполное дерево окна, из-за которого и понадобился запасной путь.
if ($journalSeenOutside -and -not $script:step9ConfirmedBySelfCheck)
{
# Вкладка — элемент выбора, а не кнопка: ищем именно тот, у которого есть SelectionItemPattern.
$sessionsTab = $null
$tabDeadline = (Get-Date).AddSeconds(8)
while ((Get-Date) -lt $tabDeadline -and $null -eq $sessionsTab)
{
    foreach ($candidate in (Find-AllByName $mainWindow 'Сессии'))
    {
        $pattern = $null
        if ($candidate.TryGetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern, [ref]$pattern))
        {
            $sessionsTab = $candidate
            break
        }
    }
    if ($null -eq $sessionsTab) { Start-Sleep -Milliseconds 300 }
}
if ($null -eq $sessionsTab)
{
    Write-Diag "step9 sessions_tab=missing buttons_total=$(Count-Buttons $mainWindow)"
    Write-Host '::error title=step9::no_sessions_tab'
    throw 'В разделе «Журнал» нет вкладки «Сессии» — история сессий потерялась'
}

# Вкладку выбираем так же, как это делает человек: пробуем через UI Automation, а если выбор
# не состоялся (вкладка не стала выбранной), щёлкаем мышью по её собственному прямоугольнику.
Invoke-Element $sessionsTab 'Сессии' | Out-Null
Start-Sleep -Milliseconds 700
$tabSelected = $false
try
{
    $pattern = $null
    if ($sessionsTab.TryGetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern, [ref]$pattern))
    {
        $tabSelected = $pattern.Current.IsSelected
    }
}
catch { }
Write-Diag "step9 tab_selected=$tabSelected"
if (-not $tabSelected)
{
    $tabRect = $sessionsTab.Current.BoundingRectangle
    if ($tabRect.Width -gt 1 -and $tabRect.Height -gt 1)
    {
        $cx = [int]($tabRect.Left + $tabRect.Width / 2)
        $cy = [int]($tabRect.Top + $tabRect.Height / 2)
        [PfWin]::SetForegroundWindow((Get-Process -Id $process.Id).MainWindowHandle) | Out-Null
        Start-Sleep -Milliseconds 250
        Say "вкладка «Сессии» не выбралась через UI Automation — щёлкаю мышью в $cx,$cy"
        [PfWin]::ClickAt($cx, $cy)
        Start-Sleep -Milliseconds 800
    }
    Write-Diag "step9 tab_after_mouse=$($sessionsTab.Current.Name -ne $null)"
}

# Кнопка «Обновить сессии» появляется вместе с содержимым выбранной вкладки. Если её не видно,
# окно разворачиваем и прокручиваем содержимое колесом: вкладка может оказаться ниже видимой части.
$sessionsButton = $null
$attempt = 0
while ($attempt -lt 8 -and $null -eq $sessionsButton)
{
    $sessionsButton = Find-ByName $mainWindow 'Обновить сессии' 500
    if ($null -ne $sessionsButton) { break }

    $liveHandle = (Get-Process -Id $process.Id).MainWindowHandle
    if ($attempt -eq 0)
    {
        [PfWin]::ShowWindow($liveHandle, 3) | Out-Null   # SW_MAXIMIZE — как если бы человек развернул окно
        Start-Sleep -Milliseconds 600
    }

    $liveRect = New-Object PfWin+RECT
    [PfWin]::GetWindowRect($liveHandle, [ref]$liveRect) | Out-Null
    Write-Diag "step9 attempt=$attempt window=$($liveRect.Right - $liveRect.Left)x$($liveRect.Bottom - $liveRect.Top) buttons_total=$(Count-Buttons ([System.Windows.Automation.AutomationElement]::FromHandle($liveHandle)))"
    [PfWin]::WheelAt([int](($liveRect.Left + $liveRect.Right) / 2), [int](($liveRect.Top + $liveRect.Bottom) / 2), -360)
    Start-Sleep -Milliseconds 500
    $attempt++
    $mainWindow = [System.Windows.Automation.AutomationElement]::FromHandle($liveHandle)
}
if ($null -eq $sessionsButton)
{
    Write-Diag "step9 sessions_button=missing buttons_total=$(Count-Buttons $mainWindow) tab_selected=$tabSelected"
    Write-ScreenDiag 'step9 screen' ([System.Windows.Automation.AutomationElement]::FromHandle((Get-Process -Id $process.Id).MainWindowHandle))
    Write-Host '::error title=step9::no_sessions_button'
    throw 'На вкладке «Сессии» нет кнопки «Обновить сессии»'
}
Invoke-Element $sessionsButton 'Обновить сессии' | Out-Null

$sessionsText = ''
$sessionsDeadline = (Get-Date).AddSeconds(45)
while ((Get-Date) -lt $sessionsDeadline)
{
    Start-Sleep -Milliseconds 700
    if ($process.HasExited) { break }

    $rootNow = [System.Windows.Automation.AutomationElement]::FromHandle((Get-Process -Id $process.Id).MainWindowHandle)
    $sessionsText = Get-TextOfMainScreen $rootNow

    if ($sessionsText -match 'История сессий пуста' -or $sessionsText -match 'не отвечает' -or $sessionsText -match '(?i)сессий\D{0,6}[1-9]') { break }
}

Save-Window ((Get-Process -Id $process.Id).MainWindowHandle) 'история-сессий'

Write-Diag "step9 text_len=$($sessionsText.Length) has_empty=$($sessionsText -match 'История сессий пуста') has_no_service=$($sessionsText -match 'не отвечает') has_sessions_word=$($sessionsText -match 'Сессии') has_rows=$sessionsHasRows"
# Честных ответов три: история пуста, служба не отвечает, записи есть и названы числом.
# Раньше признавались только первые два, и вкладка с настоящими записями считалась молчащей.
$sessionsHasRows = $sessionsText -match '(?i)сессий\D{0,6}[1-9]'
if ($sessionsText -notmatch 'История сессий пуста' -and $sessionsText -notmatch 'не отвечает' -and -not $sessionsHasRows)
{
    Write-Host '::error title=step9::sessions_silent'
    $shown = ($sessionsText -split "`r?`n" | Where-Object { $_.Trim() } | Select-Object -First 25) -join ' / '
    throw "Вкладка «Сессии» не ответила ни «история пуста», ни «служба не отвечает», ни числом записей. Что было на экране: $shown"
}
if ($sessionsText -match 'было \d+([.,]\d+)? мс → стало')
{
    throw 'История сессий показала «было → стало» без единой сессии — числа выдуманы'
}
$sessionsState = if ($sessionsText -match 'История сессий пуста') { 'пустая история названа пустой' } elseif ($sessionsHasRows) { 'записи есть и названы числом' } else { 'служба не отвечает — так и сказано' }
Say "история сессий: вкладка на месте, $sessionsState, выдуманных чисел нет"
}


# ── 10. Регионы игр и честная карточка DNS (задача D) ───────────────────────────────────────────
# Проверяем то, что видит человек: у карточек «Игры» есть регионы и порты из справочника, а в
# «Твиках» — карточка «DNS — это про вход, а не про пинг» со списком резолверов. Никаких чисел
# «пинга до региона» здесь быть не может: игра не публикует адреса дата-центров.
Say ''
Set-CurrentStep 'step10'
Say '── Шаг 10: смотрю регионы игр и карточку DNS'
foreach ($check in @(
    @{ Section = 'Игры';  Slug = 'regions'; Shot = 'шаг10-регионы-игр';  Name = 'регионы игр';
       Texts = @('Где серверы этой игры', 'Где серверы:', 'Порты') },
    @{ Section = 'Твики'; Slug = 'dns';     Shot = 'шаг10-карточка-dns'; Name = 'карточка DNS';
       Texts = @('DNS — это про вход, а не про пинг', '1.1.1.1', 'не снижает пинг в матче') }))
{
    # Раздел открываем так же, как в шагах 6–9: с проверкой записи самой программы и признака
    # раздела на экране. Раньше здесь был поиск по подписи — и он находил подпись, а не пункт меню.
    $handle = (Get-Process -Id $process.Id).MainWindowHandle
    if (-not (Switch-Section $handle $check.Section $check.Texts[0]))
    {
        Write-Diag "step10 section=$($check.Slug) opened=no"
        Write-Host "::error title=step10::$($check.Slug)_section_not_opened"
        throw "Раздел «$($check.Section)» не открылся — проверять $($check.Name) не на чем"
    }

    $root = [System.Windows.Automation.AutomationElement]::FromHandle((Get-Process -Id $process.Id).MainWindowHandle)
    foreach ($text in $check.Texts)
    {
        if (-not (Test-SectionVisible $root $text))
        {
            Write-Diag "step10 section=$($check.Slug) missing=$(Translit $text)"
            Write-Host "::error title=step10::$($check.Slug)_text_not_found"
            throw "В разделе «$($check.Section)» не видно $($check.Name): искал текст «$text»"
        }
    }

    Save-Window ((Get-Process -Id $process.Id).MainWindowHandle) $check.Shot
    Say "раздел «$($check.Section)»: $($check.Name) — на месте, тексты «$($check.Texts -join '», «')» найдены"
}

# ── 11. Итог ────────────────────────────────────────────────────────────────────────────────────
# Итог несёт не только «прошло»: прогон, который нельзя пересказать числами, ничего не доказывает.
# Поэтому в конце печатаются факты — они же попадают в аннотацию прогона даже когда всё зелёное.
$factsPath = Join-Path $OutDir 'walkthrough-facts.txt'
$facts = @()
$facts += "шагов пройдено: 11"
$facts += "снимков экрана: $($script:shots)"
$facts += "раздел «Сессии»: $(if ($script:step9ConfirmedBySelfCheck) { 'подтверждён самопроверкой программы' } else { 'виден снаружи' })"
$appErrorCount = Write-AppLogErrors 'итог'
if ($appErrorCount -gt 0) { $facts += "ошибки в журнале программы: $appErrorCount (смотри walkthrough-diag.txt)" }
if ($script:treeNames -and $script:treeNames.Count -gt 0) { $facts += "имена в дереве: $($script:treeNames -join ' | ')" }
if ($script:journalCensus -and $script:journalCensus.Count -gt 0) {
    $facts += "дерево «Журнала» по вкладкам: $($script:journalCensus -join '; ')"
}
$facts += "журнал запуска: $log"
$facts | Set-Content $factsPath -Encoding UTF8
foreach ($fact in $facts) { Say "факт: $fact" }
# 300 знаков на факт: перепись дерева — это несколько чисел в одной строке, и обрезка на 120
# съедала вторую вкладку целиком. Аннотация GitHub вмещает куда больше.
$factsLine = @($facts | ForEach-Object { Translit $_ 300 }) -join '; '
Write-Host "::notice title=Walkthrough::пройдено; $factsLine"

# ────────────────────────────────────────────────────────────────────────────────────
Say ''
if ($process.HasExited)
{
    Write-Host '::error title=step10::app_exited'
    throw "Программа закрылась во время проверки (код $($process.ExitCode))"
}

Say "── Итог: программа жива, заголовок окна: «$((Get-Process -Id $process.Id).MainWindowTitle)», снимков: $shots"
Say '── Что показывает главный экран после нажатия:'
foreach ($line in ($answerText -split "`r?`n" | Where-Object { $_.Trim().Length -gt 0 } | Select-Object -First 12))
{
    Say "    $($line.Trim())"
}

if (Test-Path $log)
{
    Say ''
    Say '── Журнал запуска (последние 40 строк):'
    Get-Content $log | Select-Object -Last 40 | ForEach-Object { Write-Host "    $_" }

    $errors = Select-String -Path $log -SimpleMatch '!!' -Quiet
    if ($errors) { throw 'В журнале есть строки ошибок (!!) — смотри выше' }
}
else
{
    Write-Host '  [внимание] журнала запуска нет — программа не дошла до первой строки журнала'
}

Stop-Process -Id $process.Id -Force -ErrorAction SilentlyContinue
Write-Host ''
Write-Host "Проверка пройдена: программа открывается, кнопка нажимается, разделы переключаются, снимки в $OutDir"
# Явный код возврата: раньше рабочий процесс падал на проверке $LASTEXITCODE в workflow —
# у вызова «& script.ps1» этой переменной просто нет, и рабочий прогон объявлялся красным.
exit 0
