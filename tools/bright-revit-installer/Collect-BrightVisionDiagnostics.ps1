#requires -Version 5.1
<#
Read-only local deployment diagnostics. Does not open models, load plugin code,
change registrations, require administrator rights, or stop/start Revit.
Only the newly created report directory is written. Dot-sourcing defines the
functions without collecting data, for isolated fixture tests.
#>
[CmdletBinding()]
param(
    [ValidateRange(2015, 2099)][int[]]$RevitYear = @(2015..2026),
    [string]$OutputDirectory,
    [string]$KnownBuildManifest,
    [string]$UserAddinsRoot
)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

function New-BvDiagnosticContext {
    $session = $null
    try { $session = [Diagnostics.Process]::GetCurrentProcess().SessionId } catch { }
    return @{
        AppData = [Environment]::GetFolderPath('ApplicationData')
        LocalAppData = [Environment]::GetFolderPath('LocalApplicationData')
        ProgramData = [Environment]::GetFolderPath('CommonApplicationData')
        UserProfile = [Environment]::GetFolderPath('UserProfile')
        CurrentSessionId = $session
    }
}

function Get-BvFullPath([string]$Path) {
    if ([string]::IsNullOrWhiteSpace($Path)) { throw '路径不能为空。' }
    $full = [IO.Path]::GetFullPath($Path)
    if ($full.Substring([IO.Path]::GetPathRoot($full).Length).Contains(':')) { throw '路径不能包含备用数据流。' }
    return $full.TrimEnd([IO.Path]::DirectorySeparatorChar)
}

function Test-BvPathWithin([string]$Path, [string]$Root) {
    if (!$Root) { return $false }
    $rootPath = Get-BvFullPath $Root
    $full = Get-BvFullPath $Path
    return $full.Equals($rootPath, [StringComparison]::OrdinalIgnoreCase) -or $full.StartsWith($rootPath + '\', [StringComparison]::OrdinalIgnoreCase)
}

function ConvertTo-BvDisplayPath([string]$Path, [hashtable]$Context) {
    if (!$Path) { return $null }
    $value = $Path
    foreach ($key in @('LocalAppData','AppData','ProgramData','UserProfile')) {
        $root = [string]$Context[$key]
        if ($root -and (Test-BvPathWithin $value $root)) {
            $value = '%' + $key.ToUpperInvariant() + '%' + $value.Substring((Get-BvFullPath $root).Length)
            break
        }
    }
    return $value
}

function Test-BvPlainReadPath([string]$Path) {
    # Do not traverse directory junctions or symbolic links during collection.
    $cursor = Get-BvFullPath $Path
    while ($cursor) {
        if (Test-Path -LiteralPath $cursor) {
            if ((Get-Item -LiteralPath $cursor -Force).Attributes -band [IO.FileAttributes]::ReparsePoint) { return $false }
        }
        $parent = [IO.Path]::GetDirectoryName($cursor)
        if ($parent -eq $cursor) { break }
        $cursor = $parent
    }
    return $true
}

function Read-BvSmallJson([string]$Path) {
    if (!(Test-BvPlainReadPath $Path)) { throw '不读取链接路径。' }
    if ((Get-Item -LiteralPath $Path -Force).Length -gt 1048576) { throw 'JSON 超过读取限额。' }
    return ([IO.File]::ReadAllText($Path) | ConvertFrom-Json)
}

function Read-BvManifest([string]$Path) {
    if (!(Test-BvPlainReadPath $Path)) { throw '不读取链接路径。' }
    if ((Get-Item -LiteralPath $Path -Force).Length -gt 1048576) { throw '注册清单超过读取限额。' }
    $settings = New-Object Xml.XmlReaderSettings
    $settings.DtdProcessing = [Xml.DtdProcessing]::Prohibit
    $settings.XmlResolver = $null
    $reader = [Xml.XmlReader]::Create($Path, $settings)
    try {
        $xml = New-Object Xml.XmlDocument
        $xml.XmlResolver = $null
        $xml.Load($reader)
        return ,$xml
    }
    finally { $reader.Dispose() }
}

function Get-BvKnownBuild([string]$Path) {
    if (!$Path) { return $null }
    $manifest = Read-BvSmallJson $Path
    if (!$manifest.PSObject.Properties['packageId'] -or $manifest.packageId -ne 'BrightVision.RevitExporter' -or !$manifest.PSObject.Properties['variants']) { throw '已知版本清单不是 BV 构建清单。' }
    $hashes = @()
    foreach ($variant in @($manifest.variants)) {
        foreach ($file in @($variant.files)) {
            if ($file.name -eq 'Bright.Vision.Revit.dll' -and [string]$file.sha256 -match '^[a-fA-F0-9]{64}$') {
                $hashes += [pscustomobject]@{ Year = [string]$variant.year; Variant = [string]$variant.id; Sha256 = ([string]$file.sha256).ToLowerInvariant() }
            }
        }
    }
    return [pscustomobject]@{ PackageVersion = [string]$manifest.packageVersion; Hashes = @($hashes) }
}

function Get-BvDllObservation([string]$Path, [string]$Year, $KnownBuild, [hashtable]$Context) {
    $row = [ordered]@{ ActualPath = $Path; DisplayPath = (ConvertTo-BvDisplayPath $Path $Context); Exists = $false; ReadStatus = 'Missing'; FileVersion = $null; AssemblyVersion = $null; Sha256 = $null; ZoneId = $null; ZoneStatus = 'NotChecked'; KnownBuildVersion = $null; KnownBuildMatch = $null }
    if (!(Test-Path -LiteralPath $Path -PathType Leaf)) { return [pscustomobject]$row }
    $row.Exists = $true
    if (!(Test-BvPlainReadPath $Path)) { $row.ReadStatus = 'SkippedReparsePoint'; return [pscustomobject]$row }
    try {
        $row.Sha256 = (Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash.ToLowerInvariant()
        $row.FileVersion = [Diagnostics.FileVersionInfo]::GetVersionInfo($Path).FileVersion
        # AssemblyName reads PE metadata; never Assembly.Load/LoadFrom or execute.
        try { $row.AssemblyVersion = [Reflection.AssemblyName]::GetAssemblyName($Path).Version.ToString() }
        catch { $row.ReadStatus = 'NotManagedAssembly' }
        if ($row.ReadStatus -ne 'NotManagedAssembly') { $row.ReadStatus = 'Read' }
        if ($KnownBuild) {
            $expected = @($KnownBuild.Hashes | Where-Object { $_.Year -eq $Year })
            if ($expected.Count) { $row.KnownBuildVersion = $KnownBuild.PackageVersion; $row.KnownBuildMatch = ($row.Sha256 -in @($expected.Sha256)) }
        }
    }
    catch { $row.ReadStatus = 'ReadFailed'; $row['ErrorType'] = $_.Exception.GetType().Name }
    try {
        $zoneText = @(Get-Content -LiteralPath $Path -Stream Zone.Identifier -TotalCount 16 -ErrorAction Stop) -join "`n"
        if ($zoneText -match '(?im)^ZoneId\s*=\s*([0-4])\s*$') { $row.ZoneId = [int]$Matches[1]; $row.ZoneStatus = 'Present' }
        else { $row.ZoneStatus = 'PresentWithoutRecognizedZone' }
        # HostUrl/ReferrerUrl are intentionally never copied into the report.
    }
    catch { $row.ZoneStatus = 'AbsentOrUnavailable' }
    return [pscustomobject]$row
}

function Get-BvStateObservation([string]$Path, [hashtable]$Context) {
    $row = [ordered]@{ DisplayPath = (ConvertTo-BvDisplayPath $Path $Context); Exists = (Test-Path -LiteralPath $Path -PathType Leaf); Status = 'Missing'; PackageVersion = $null; VariantId = $null; OwnedFileCount = $null }
    if ($row.Exists) {
        try {
            $state = Read-BvSmallJson $Path
            if (!$state.PSObject.Properties['packageId'] -or $state.packageId -ne 'BrightVision.RevitExporter') { $row.Status = 'UnexpectedIdentity' }
            else {
                $row.Status = 'Read'
                if ($state.PSObject.Properties['packageVersion'] -and [string]$state.packageVersion -match '^\d{1,4}\.\d{1,4}\.\d{1,4}(?:\.\d{1,4})?$') { $row.PackageVersion = [string]$state.packageVersion }
                if ($state.PSObject.Properties['variantId'] -and [string]$state.variantId -match '^\d{4}-net(?:45|48|8|10)$') { $row.VariantId = [string]$state.variantId }
                if ($state.PSObject.Properties['files']) { $row.OwnedFileCount = @($state.files).Count }
            }
        }
        catch { $row.Status = 'ReadFailed'; $row['ErrorType'] = $_.Exception.GetType().Name }
    }
    return [pscustomobject]$row
}

function Get-BvRegistrationScope([string]$Root, [string]$Scope, [string]$Year, $KnownBuild, [hashtable]$Context) {
    $directory = Join-Path $Root $Year
    $records = @(); $status = 'Missing'
    if (Test-Path -LiteralPath $directory -PathType Container) {
        $status = 'Read'
        if (!(Test-BvPlainReadPath $directory)) { $status = 'SkippedReparsePoint' }
        else {
            try {
                $files = @(Get-ChildItem -LiteralPath $directory -Filter '*.addin' -File -Force | Sort-Object Name | Select-Object -First 500)
                foreach ($file in $files) {
                    $row = [ordered]@{ FileName = $file.Name; DisplayPath = (ConvertTo-BvDisplayPath $file.FullName $Context); ParseStatus = 'Read'; EntryCount = 0; HasBrightVision = $false; BrightVisionEntries = @(); EffectiveForCurrentUser = $true }
                    try {
                        $xml = Read-BvManifest $file.FullName
                        $entries = @($xml.SelectNodes('/RevitAddIns/AddIn'))
                        $row.EntryCount = $entries.Count
                        foreach ($entry in $entries) {
                            $idNode = $entry.SelectSingleNode('AddInId | ClientId')
                            $classNode = $entry.SelectSingleNode('FullClassName')
                            $isBv = ($idNode -and $idNode.InnerText.Trim() -eq '6F12FA44-368B-4E47-9197-3DE316D5392A') -or ($classNode -and $classNode.InnerText.Trim() -match '^BrightVision\.Revit\.')
                            if (!$isBv) { continue }
                            $row.HasBrightVision = $true
                            $assembly = $entry.SelectSingleNode('Assembly')
                            $dll = $null
                            if ($assembly -and ![string]::IsNullOrWhiteSpace($assembly.InnerText)) {
                                $raw = $assembly.InnerText.Trim()
                                $path = if ([IO.Path]::IsPathRooted($raw)) { Get-BvFullPath $raw } else { Get-BvFullPath ([IO.Path]::Combine($directory, $raw)) }
                                $dll = Get-BvDllObservation $path $Year $KnownBuild $Context
                            }
                            $row.BrightVisionEntries += [pscustomobject]@{ Kind = $(if ($classNode -and $classNode.InnerText.Trim() -eq 'BrightVision.Revit.LegacyMaskApp') { 'LegacyMask' } else { 'Application' }); Assembly = $dll }
                        }
                    }
                    catch { $row.ParseStatus = 'ReadFailed'; $row['ErrorType'] = $_.Exception.GetType().Name }
                    $records += [pscustomobject]$row
                }
                if ($files.Count -eq 500) { $status = 'ReadLimitedTo500' }
            }
            catch { $status = 'ReadFailed' }
        }
    }
    return [pscustomobject]@{ Scope = $Scope; Directory = (ConvertTo-BvDisplayPath $directory $Context); Status = $status; Registrations = @($records); State = (Get-BvStateObservation (Join-Path $directory '.BrightVision.RevitExporter.install.json') $Context) }
}

function Read-BvBoundedTail([string]$Path, [int]$MaximumBytes = 1048576, [int]$MaximumLines = 5000) {
    if (!(Test-BvPlainReadPath $Path)) { throw '不读取链接路径。' }
    $stream = New-Object IO.FileStream($Path, [IO.FileMode]::Open, [IO.FileAccess]::Read, ([IO.FileShare]::ReadWrite -bor [IO.FileShare]::Delete))
    $reader = $null
    try {
        $header = New-Object byte[] 3
        $read = $stream.Read($header, 0, 3)
        $encoding = [Text.Encoding]::UTF8; $wide = $false
        if ($read -ge 2 -and $header[0] -eq 255 -and $header[1] -eq 254) { $encoding = [Text.Encoding]::Unicode; $wide = $true }
        elseif ($read -ge 2 -and $header[0] -eq 254 -and $header[1] -eq 255) { $encoding = [Text.Encoding]::BigEndianUnicode; $wide = $true }
        $offset = [Math]::Max(0, $stream.Length - $MaximumBytes)
        if ($wide -and $offset % 2) { $offset++ }
        $stream.Position = $offset
        $reader = New-Object IO.StreamReader($stream, $encoding, $true, 4096)
        if ($offset -gt 0) { $null = $reader.ReadLine() }
        $queue = New-Object 'System.Collections.Generic.Queue[string]'
        while (!$reader.EndOfStream) {
            $line = $reader.ReadLine()
            if ($queue.Count -eq $MaximumLines) { $null = $queue.Dequeue() }
            $queue.Enqueue($line)
        }
        return [pscustomobject]@{ Lines = @($queue.ToArray()); TailOnly = ($offset -gt 0); BytesLimit = $MaximumBytes; LineLimit = $MaximumLines }
    }
    finally { if ($reader) { $reader.Dispose() } else { $stream.Dispose() } }
}

function Get-BvJournalObservation([string]$Directory, [hashtable]$Context) {
    $items = @(); $status = 'Missing'
    if ((Test-Path -LiteralPath $Directory -PathType Container) -and (Test-BvPlainReadPath $Directory)) {
        try {
            $status = 'Read'
            $files = @(Get-ChildItem -LiteralPath $Directory -Filter 'journal*.txt' -File | Sort-Object LastWriteTimeUtc -Descending | Select-Object -First 2)
            foreach ($file in $files) {
                $hits = @(); $tail = $null; $readStatus = 'Read'
                try {
                    $tail = Read-BvBoundedTail $file.FullName
                    $index = 0
                    foreach ($line in $tail.Lines) {
                        $index++
                        $bv = $line -match '(?i)\bBV\b|Bright[.\s_-]?Vision|6F12FA44-368B-4E47-9197-3DE316D5392A'
                        $load = $line -match '(?i)(?:could not|cannot|failed to|unable to)\s+load|(?:add.?in|external application).*(?:fail|error|exception)|API_ERROR|加载.*(?:失败|异常)|无法加载'
                        if (!$bv -and !$load) { continue }
                        $markers = @(); if ($bv) { $markers += 'BrightVisionMention' }; if ($load) { $markers += 'PossibleAddinLoadFailure' }
                        $types = @('FileNotFoundException','FileLoadException','BadImageFormatException','TypeLoadException','MissingMethodException','ReflectionTypeLoadException','SecurityException','UnauthorizedAccessException','ArgumentException','NullReferenceException') | Where-Object { $line.Contains($_) }
                        $hits += [pscustomobject]@{ LineWithinTail = $index; Association = $(if ($bv) { 'BrightVisionExplicit' } else { 'GenericMayConcernAnotherAddin' }); Markers = @($markers); ExceptionTypes = @($types) }
                        if ($hits.Count -eq 30) { break }
                    }
                }
                catch { $readStatus = 'ReadFailed' }
                # Never copy journal text or original filenames: model paths can
                # occur even on lines that mention BV or an assembly exception.
                $items += [pscustomobject]@{ Index = ($items.Count + 1); LastWriteUtc = $file.LastWriteTimeUtc.ToString('o'); ReadStatus = $readStatus; TailOnly = $(if ($tail) { $tail.TailOnly } else { $null }); Matches = @($hits) }
            }
        }
        catch { $status = 'ReadFailed' }
    }
    return [pscustomobject]@{ Directory = (ConvertTo-BvDisplayPath $Directory $Context); Status = $status; FileLimit = 2; BytesPerFileLimit = 1048576; MatchLimitPerFile = 30; RawTextIncluded = $false; Files = @($items) }
}

function Get-BvEventLogs([string]$Directory, [hashtable]$Context) {
    $items = @(); $status = 'Missing'
    if ((Test-Path -LiteralPath $Directory -PathType Container) -and (Test-BvPlainReadPath $Directory)) {
        try {
            $status = 'Read'
            foreach ($file in @(Get-ChildItem -LiteralPath $Directory -Filter '*.log' -File | Sort-Object LastWriteTimeUtc -Descending | Select-Object -First 3)) {
                $events = @(); $readStatus = 'Read'
                try {
                    $tail = Read-BvBoundedTail $file.FullName 65536 50
                    foreach ($line in $tail.Lines) {
                        try {
                            $event = $line | ConvertFrom-Json
                            $safe = [ordered]@{}
                            foreach ($name in @('utc','timestampUtc','action','stage','status','hostNumber','pluginVersion','entryLocation','errorType')) {
                                if (!$event.PSObject.Properties[$name]) { continue }
                                $value = [string]$event.$name
                                if ($name -in @('utc','timestampUtc')) {
                                    $date = [DateTimeOffset]::MinValue
                                    if ([DateTimeOffset]::TryParse($value, [ref]$date)) { $safe[$name] = $date.ToUniversalTime().ToString('o') }
                                }
                                elseif ($value -match '^[A-Za-z0-9_.-]{1,160}$') { $safe[$name] = $value }
                            }
                            if ($safe.Count) { $events += [pscustomobject]$safe }
                        }
                        catch { }
                    }
                }
                catch { $readStatus = 'ReadFailed' }
                $items += [pscustomobject]@{ Index = ($items.Count + 1); LastWriteUtc = $file.LastWriteTimeUtc.ToString('o'); ReadStatus = $readStatus; Events = @($events) }
            }
        }
        catch { $status = 'ReadFailed' }
    }
    return [pscustomobject]@{ Directory = (ConvertTo-BvDisplayPath $Directory $Context); Status = $status; FileLimit = 3; BytesPerFileLimit = 65536; EventsPerFileLimit = 50; ErrorMessagesIncluded = $false; Files = @($items) }
}

function Get-BvRevitProcesses([hashtable]$Context) {
    $rows = @(); $status = 'Observed'
    try {
        foreach ($process in @(Get-Process -Name Revit -ErrorAction SilentlyContinue)) {
            $start = $null; $session = $null; $procPath = $null; $company = $null; $windowTitle = $null
            try { $start = $process.StartTime.ToUniversalTime().ToString('o') } catch { }
            try { $session = $process.SessionId } catch { }
            try { $procPath = $process.Path } catch { }
            try { $windowTitle = $process.MainWindowTitle } catch { }
            if ($procPath -and (Test-Path -LiteralPath $procPath -PathType Leaf)) {
                try { $company = (Get-Item -LiteralPath $procPath).VersionInfo.CompanyName } catch { }
            }
            $rows += [pscustomobject]@{
                ProcessId = $process.Id; SessionId = $session
                SameSessionAsCollector = ($null -ne $session -and $session -eq $Context.CurrentSessionId)
                StartedUtc = $start; Company = $company
                HasWindow = (![string]::IsNullOrWhiteSpace($windowTitle))
                Path = $(if ($procPath) { ConvertTo-BvDisplayPath $procPath $Context } else { $null })
            }
        }
    }
    catch { $status = 'QueryFailed' }
    return [pscustomobject]@{ Status = $status; Count = $rows.Count; Processes = @($rows); Limitation = '仅为当前权限可见的进程快照；不能证明其他账户没有运行 Revit，也不能判断其已加载的 BV 版本。' }
}

function Get-BvDiagnosticReport([hashtable]$Context, [int[]]$Years, $KnownBuild) {
    $userRoot = if ($Context.ContainsKey('UserAddinsRoot') -and $Context.UserAddinsRoot) { Get-BvFullPath $Context.UserAddinsRoot } else { Join-Path $Context.AppData 'Autodesk\Revit\Addins' }
    $machineRoot = Join-Path $Context.ProgramData 'Autodesk\Revit\Addins'
    $rows = @(); $findings = @(); $inputs = @($userRoot, $machineRoot)
    foreach ($year in @($Years | Sort-Object -Unique)) {
        $user = Get-BvRegistrationScope $userRoot 'CurrentUser' ([string]$year) $KnownBuild $Context
        $machine = Get-BvRegistrationScope $machineRoot 'AllUsers' ([string]$year) $KnownBuild $Context
        foreach ($registration in $machine.Registrations) {
            if ($registration.FileName -in @($user.Registrations | ForEach-Object { $_.FileName })) { $registration.EffectiveForCurrentUser = $false }
        }
        $active = @($user.Registrations) + @($machine.Registrations | Where-Object EffectiveForCurrentUser)
        $bv = @($active | Where-Object HasBrightVision | ForEach-Object { $_.BrightVisionEntries } | Where-Object { $_.Kind -eq 'Application' })
        if (!$bv.Count) { $findings += [pscustomobject]@{ RevitYear = $year; Code = 'NoCurrentUserEffectiveBvRegistration'; Message = "Revit $year：当前账户与机器级有效注册中未发现 BV；未检查其他用户的个人安装。" } }
        if ($bv.Count -gt 1) { $findings += [pscustomobject]@{ RevitYear = $year; Code = 'MultipleBvRegistrations'; Message = "Revit $year：发现多条 BV 应用注册，请核对重复入口。" } }
        foreach ($entry in $bv) {
            if (!$entry.Assembly -or !$entry.Assembly.Exists) { $findings += [pscustomobject]@{ RevitYear = $year; Code = 'BvAssemblyMissing'; Message = "Revit $year：BV 注册指向的 DLL 不存在或缺少 Assembly 字段。" } }
            elseif ($entry.Assembly.ReadStatus -ne 'Read') { $findings += [pscustomobject]@{ RevitYear = $year; Code = 'BvAssemblyMetadataUnavailable'; Message = "Revit $year：无法完整读取 BV DLL 的程序集元数据。" } }
            if ($entry.Assembly) {
                $inputs += [IO.Path]::GetDirectoryName($entry.Assembly.ActualPath)
                if ($entry.Assembly.ZoneId -in @(3,4)) { $findings += [pscustomobject]@{ RevitYear = $year; Code = 'BvAssemblyInternetZone'; Message = "Revit $year：BV DLL 带有下载区域标记；这不是已确认的加载失败原因。" } }
            }
        }
        if (@($active | Where-Object { $_.ParseStatus -ne 'Read' }).Count) { $findings += [pscustomobject]@{ RevitYear = $year; Code = 'ManifestUnreadable'; Message = "Revit $year：部分插件注册清单无法解析，详见本地 JSON。" } }
        $journals = Join-Path $Context.LocalAppData "Autodesk\Revit\Autodesk Revit $year\Journals"
        $startupLogs = Join-Path $Context.LocalAppData "Bright.Vision\Logs\Revit-$year"
        $inputs += @($journals, $startupLogs)
        $rows += [pscustomobject]@{ RevitYear = $year; CurrentUser = $user; AllUsers = $machine; EffectiveBvApplicationCount = $bv.Count; Journals = (Get-BvJournalObservation $journals $Context); StartupLogs = (Get-BvEventLogs $startupLogs $Context) }
    }
    $setupLogs = Join-Path $Context.LocalAppData 'Bright.Vision\Logs\Setup'
    $inputs += $setupLogs
    $report = [pscustomobject][ordered]@{
        SchemaVersion = 1; Product = 'Bright.Vision'; Action = 'Diagnose'; CollectedUtc = [DateTime]::UtcNow.ToString('o')
        CollectionScope = '当前运行账户的 APPDATA、ProgramData 机器级注册和当前权限可见的进程；未枚举其他用户配置文件。'
        PrivacyNotice = '本地 JSON 含插件注册的实际 DLL 路径，可能含账户名；分享前请核对。未读取模型、未复制原始 Journal、未收集日志 errorMessage 或 URL。'
        KnownBuildComparison = $(if ($KnownBuild) { '仅与显式提供的构建清单比较；不匹配也可能是其他合法版本，不据此判损坏。' } else { '未提供已知构建清单；未将未知或未来版本判为损坏。' })
        ProcessObservation = (Get-BvRevitProcesses $Context); Years = @($rows); SetupLogs = (Get-BvEventLogs $setupLogs $Context); Findings = @($findings)
        Limitations = @('注册存在、散列可读不代表 Revit 已成功加载插件。','未提供持久启动日志的旧版本，只能从有限 Journal 标记辅助判断。','Journal 仅扫描最近两份文件各末尾 1 MiB，每份最多保留 30 条类别标记；通用加载错误可能属于其他插件。','权限不足、链接目录、读取限额及无法识别的日志格式会限制结果；不会修改文件或解除阻止。')
    }
    return [pscustomobject]@{ Report = $report; InputDirectories = @($inputs | Sort-Object -Unique) }
}

function Write-BvDiagnosticReport($Collected, [string]$Destination, [hashtable]$Context, [string[]]$AdditionalInputs = @()) {
    $output = Get-BvFullPath $Destination
    if (Test-Path -LiteralPath $output) { throw '报告目录已存在，请选择新的目录，避免覆盖现有内容。' }
    if (!(Test-BvPlainReadPath $output)) { throw '报告目录不能通过链接或目录联接写入。' }
    foreach ($inputPath in @($Collected.InputDirectories) + @($AdditionalInputs)) {
        if ($inputPath -and ((Test-BvPathWithin $output $inputPath) -or (Test-BvPathWithin $inputPath $output))) { throw '报告目录不能位于诊断输入目录中，也不能包含诊断输入目录。' }
    }
    $summary = New-Object 'System.Collections.Generic.List[string]'
    $summary.Add('BV 插件安装与加载诊断（只读）')
    $summary.Add('仅检查运行本工具的当前 Windows 账户与 ProgramData 机器级注册。未检查其他用户，不能据此认定其他用户未安装。')
    $summary.Add('没有读取模型、运行 DLL、修改注册或启动／关闭 Revit。')
    foreach ($year in $Collected.Report.Years) {
        $u = @($year.CurrentUser.Registrations | Where-Object HasBrightVision).Count
        $m = @($year.AllUsers.Registrations | Where-Object HasBrightVision).Count
        $summary.Add(('Revit {0}：当前账户 BV 注册 {1}，机器级 BV 注册 {2}，当前账户有效 BV 应用 {3}。' -f $year.RevitYear,$u,$m,$year.EffectiveBvApplicationCount))
    }
    foreach ($finding in $Collected.Report.Findings) { $summary.Add($finding.Message) }
    if (!$Collected.Report.Findings.Count) { $summary.Add('本次检查未发现上述部署问题；这不等于已在 Revit 内成功加载。') }
    $summary.Add(('当前权限可见 Revit 进程数：{0}；进程快照不能确认已加载版本或其他账户状态。' -f $Collected.Report.ProcessObservation.Count))
    $summary.Add('若刚安装，请核对安装器“注册完成”结果，并在保存工程、退出所有 Revit 后重开。')
    $summary.Add('JSON 仅保留有限 Journal 类别与结构化日志事件，不含原始行或模型路径。')
    $summary.Add('分享前请检查 diagnostics.json：其中必要的注册 DLL 实际路径可能包含账户名。')
    $summary.Add('详细报告：diagnostics.json；本摘要不包含实际用户名和注册路径。')
    [void][IO.Directory]::CreateDirectory($output)
    $encoding = New-Object Text.UTF8Encoding($true)
    $reportPath = Join-Path $output 'diagnostics.json'
    $summaryPath = Join-Path $output '诊断摘要.txt'
    [IO.File]::WriteAllText($reportPath, ($Collected.Report | ConvertTo-Json -Depth 18), $encoding)
    [IO.File]::WriteAllLines($summaryPath, $summary, $encoding)
    return [pscustomobject]@{ success = $true; product = 'Bright.Vision'; action = 'Diagnose'; reportDirectory = $output; summaryPath = $summaryPath; reportPath = $reportPath; findings = @($Collected.Report.Findings) }
}

if ($MyInvocation.InvocationName -ne '.') {
    $context = New-BvDiagnosticContext
    if ($UserAddinsRoot) { $context.UserAddinsRoot = Get-BvFullPath $UserAddinsRoot }
    if (!$OutputDirectory) { $OutputDirectory = Join-Path $context.LocalAppData ('Bright.Vision\Diagnostics\' + [DateTime]::UtcNow.ToString('yyyyMMdd-HHmmss') + '-' + [Guid]::NewGuid().ToString('N')) }
    $known = Get-BvKnownBuild $KnownBuildManifest
    $collected = Get-BvDiagnosticReport $context $RevitYear $known
    $extraInputs = @(); if ($KnownBuildManifest) { $extraInputs += [IO.Path]::GetDirectoryName((Get-BvFullPath $KnownBuildManifest)) }
    $result = Write-BvDiagnosticReport $collected $OutputDirectory $context $extraInputs
    [Console]::OutputEncoding = New-Object Text.UTF8Encoding($false)
    $result | ConvertTo-Json -Depth 6 -Compress
}
