[CmdletBinding(DefaultParameterSetName = 'Probe')]
param(
    [Parameter(Mandatory = $true)] [ValidatePattern('^[a-zA-Z0-9][a-zA-Z0-9_-]*$')] [string] $RunName,
    [Parameter(Mandatory = $true, ParameterSetName = 'Probe')] [string[]] $ProbeSource = @(),
    [Parameter(Mandatory = $true, ParameterSetName = 'Probe')] [string[]] $ProbeType = @(),
    [Parameter(Mandatory = $true, ParameterSetName = 'Startup')] [switch] $StartupOnly,
    [string[]] $ReferencePath = @(),
    [string] $GameExePath,
    [string] $EvidenceRoot,
    [string] $PlayerLogPath,
    [string] $NativePreferencesInputDirectory,
    [ValidateSet('UserContent', 'TempSessionData')] [AllowEmptyCollection()]
    [string[]] $NativeContentInputs = @('UserContent', 'TempSessionData'),
    [switch] $DedicatedPlayerLog,
    [switch] $ShowGameWindow,
    [switch] $RunInBackground,
    [switch] $RequireOtherAppForeground,
    [switch] $RequireNonInputDesktop,
    [switch] $RequireNativeActionProof,
    [ValidatePattern('^[a-fA-F0-9]{64}$')] [string] $ExpectedUbSha256,
    [switch] $InstalledBaseline,
    [ValidateRange(15, 1800)] [int] $TimeoutSeconds = 120,
    [switch] $SkipBuild,
    [switch] $Sync,
    [Parameter(ParameterSetName = 'Probe')] [switch] $ValidateOnly
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'NativeDisplaySettings.ps1')
. (Join-Path $PSScriptRoot 'EvidencePaths.ps1')
if ($RequireOtherAppForeground -and $RequireNonInputDesktop) { throw 'Choose either strict other-app foreground or owned non-input desktop proof.' }
$requirePrivateDesktop=[bool]($RequireOtherAppForeground -or $RequireNonInputDesktop)
if ($RequireNonInputDesktop -and ($StartupOnly -or $ShowGameWindow)) { throw 'RequireNonInputDesktop requires the hidden probe harness.' }
if ($RequireNonInputDesktop -and -not $RunInBackground) { throw 'RequireNonInputDesktop requires RunInBackground.' }
if ($RunInBackground -and $StartupOnly) { throw 'RunInBackground requires the temporary probe harness and cannot be combined with StartupOnly.' }
if ($RequireOtherAppForeground -and $StartupOnly) { throw 'RequireOtherAppForeground requires the temporary probe harness and cannot be combined with StartupOnly.' }
if ($RequireOtherAppForeground -and $ShowGameWindow) { throw 'RequireOtherAppForeground cannot be combined with ShowGameWindow.' }
if ($RequireNativeActionProof -and (-not $requirePrivateDesktop -or $StartupOnly)) { throw 'Native action proof requires the background probe harness.' }
if ($InstalledBaseline -and (!$SkipBuild -or $Sync -or !$ExpectedUbSha256)) {
    throw 'An installed baseline requires SkipBuild and its expected SHA256.'
}
$repoRoot = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..\..'))
$probeId = 'UBRuntimeVerification'

function Get-FullPath([string] $Path) {
    return [IO.Path]::GetFullPath($Path).TrimEnd('\', '/')
}

function Test-IsWithin([string] $Path, [string] $Parent) {
    $normalized = Get-FullPath $Path
    $normalizedParent = Get-FullPath $Parent
    return $normalized.Equals($normalizedParent, [StringComparison]::OrdinalIgnoreCase) -or
        $normalized.StartsWith($normalizedParent + '\', [StringComparison]::OrdinalIgnoreCase)
}

function Assert-File([string] $Path) {
    if (-not (Test-Path -LiteralPath $Path -PathType Leaf)) { throw "Missing file: $Path" }
}

function Resolve-VerificationAssemblyReference([string[]] $Paths) {
    $byName = [Collections.Generic.Dictionary[string,object]]::new([StringComparer]::OrdinalIgnoreCase)
    foreach ($value in $Paths) {
        $path = Get-FullPath $value
        Assert-File $path
        $assemblyName = [Reflection.AssemblyName]::GetAssemblyName($path)
        $identity = $assemblyName.FullName
        $sha256 = (Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash
        if ($byName.ContainsKey($assemblyName.Name)) {
            $previous = $byName[$assemblyName.Name]
            if ($identity -cne $previous.fullIdentity -or $sha256 -ne $previous.sha256) {
                throw "Conflicting compiler reference assembly '$($assemblyName.Name)': '$($previous.path)' and '$path'."
            }
            continue
        }
        $reference = [pscustomobject]@{ path = $path; fullIdentity = $identity; sha256 = $sha256 }
        $byName.Add($assemblyName.Name, $reference)
        $reference
    }
}

function Read-SharedText([string] $Path) {
    if (-not (Test-Path -LiteralPath $Path)) { return '' }
    $stream = [IO.FileStream]::new($Path, [IO.FileMode]::Open, [IO.FileAccess]::Read,
        ([IO.FileShare]::ReadWrite -bor [IO.FileShare]::Delete))
    $reader = [IO.StreamReader]::new($stream)
    try { return $reader.ReadToEnd() } finally { $reader.Dispose(); $stream.Dispose() }
}

function Get-RunLogSegment([string] $Content, [string] $Baseline) {
    if ($Baseline.Length -gt 0 -and $Content.StartsWith($Baseline, [StringComparison]::Ordinal)) {
        return $Content.Substring($Baseline.Length)
    }
    return $Content
}

function Get-CurrentRunLog {
    return Get-RunLogSegment (Read-SharedText $PlayerLogPath) $originalLogContent
}

function Test-StartupMarker([string] $Content) {
    $ubStarted = $Content -match '\[SolastaUnfinishedBusiness\]\s+Version .*Loading\.' -and
        $Content -match '\[SolastaUnfinishedBusiness\]\s+Active\.' -and
        $Content -match '\[SolastaUnfinishedBusiness\]\s+enabled in '
    $managerMatch = [regex]::Match($Content, 'SUCCESSFUL LOADED (\d+)/(\d+) MODS')
    return $ubStarted -and $managerMatch.Success -and
        [int] $managerMatch.Groups[1].Value -gt 0 -and
        $managerMatch.Groups[1].Value -eq $managerMatch.Groups[2].Value
}

function Get-RuntimeError([string] $Content) {
    $errors = @($Content -split '\r?\n' | Where-Object {
        $_ -match '^\[[^\]]+\].*\[(Error|Exception)\]' -or
        $_ -match '^(?:[\w.]+)?(?:Exception|Error):|^Uploading Crash Report|HarmonyException'
    })
    $managerMatch = [regex]::Match($Content, 'SUCCESSFUL LOADED (\d+)/(\d+) MODS')
    if ($managerMatch.Success -and ([int] $managerMatch.Groups[2].Value -eq 0 -or
        $managerMatch.Groups[1].Value -ne $managerMatch.Groups[2].Value)) {
        $errors += "Unity Mod Manager loaded $($managerMatch.Groups[1].Value)/$($managerMatch.Groups[2].Value) mods."
    }
    return $errors
}

function Write-Json([string] $Path, [object] $Value) {
    [IO.File]::WriteAllText($Path, ($Value | ConvertTo-Json -Depth 8), [Text.UTF8Encoding]::new($false))
}

function Get-VerificationModLoadPlan([object[]] $ModInfos, [string] $VerificationId = 'UBRuntimeVerification') {
    # Match UMM's case-sensitive dependency IDs and version suffix parser.
    function DependencyId([string] $Value) {
        $match = [regex]::Match($Value, '(.*)-(\d+\.\d+\.\d+).*')
        if ($match.Success) { return $match.Groups[1].Value }
        return $Value
    }
    function Dependencies($Info) {
        foreach ($name in @('Requirements', 'LoadAfter')) {
            if ($Info.PSObject.Properties[$name]) {
                foreach ($value in @($Info.$name)) {
                    if (!$value) { continue }
                    if ($name -eq 'Requirements') { DependencyId ([string]$value) }
                    else { [string]$value }
                }
            }
        }
    }
    $infos = $ModInfos | ConvertTo-Json -Depth 30 | ConvertFrom-Json
    $byId = [Collections.Generic.Dictionary[string,object]]::new([StringComparer]::Ordinal)
    foreach ($info in $infos) {
        if (!$info.Id -or $byId.ContainsKey([string]$info.Id)) { throw 'Installed mod IDs must be present and unique.' }
        $byId.Add([string]$info.Id, $info)
    }
    if (!$byId.ContainsKey('SolastaUnfinishedBusiness') -or !$byId.ContainsKey($VerificationId)) {
        throw 'The native isolation load plan requires UB and its temporary verification mod.'
    }
    if (@(Dependencies $byId[$VerificationId]).Count -ne 0) {
        throw 'The native isolation mod must load without dependencies or LoadAfter edges.'
    }
    $ub = $byId['SolastaUnfinishedBusiness']
    $requirements = @()
    if ($ub.PSObject.Properties['Requirements']) { $requirements = @($ub.Requirements) }
    $existing = @($requirements | Where-Object { (DependencyId ([string]$_)) -ceq $VerificationId })
    foreach ($requirement in $existing) {
        $match = [regex]::Match([string]$requirement, '(.*)-(\d+\.\d+\.\d+).*')
        if ($match.Success -and [version]$match.Groups[2].Value -gt [version]$byId[$VerificationId].Version) {
            throw 'The temporary isolation mod does not meet an existing UB version requirement.'
        }
    }
    if ($existing.Count -eq 0) { $requirements += $VerificationId }
    if ($ub.PSObject.Properties['Requirements']) { $ub.Requirements = $requirements }
    else { $ub | Add-Member -NotePropertyName Requirements -NotePropertyValue $requirements }
    $colors = [Collections.Generic.Dictionary[string,int]]::new([StringComparer]::Ordinal)
    $visit = {
        param([string]$Id)
        if ($colors.ContainsKey($Id)) {
            if ($colors[$Id] -eq 1) { throw "Cyclic UMM dependency or LoadAfter edge: $Id" }
            return
        }
        $colors[$Id] = 1
        foreach ($dependency in @(Dependencies $byId[$Id])) {
            if ($byId.ContainsKey($dependency)) { & $visit $dependency }
        }
        $colors[$Id] = 2
    }
    foreach ($id in $byId.Keys) { & $visit $id }
    return $ub
}

function New-VerificationNativeUserData {
    [CmdletBinding(SupportsShouldProcess, ConfirmImpact = 'Low')]
    param([string] $SourceDirectory, [string] $Destination, [string] $PreferencesDirectory, [string] $Owner,
        [ValidateSet('UserContent', 'TempSessionData')] [AllowEmptyCollection()]
        [string[]] $ContentInputs = @('UserContent', 'TempSessionData'), [switch] $MuteAudio)

    if (Test-Path -LiteralPath $Destination) { throw 'The isolated native data directory already exists.' }
    if (!$PSCmdlet.ShouldProcess($Destination, 'Stage isolated native verification inputs')) { return }
    [void][IO.Directory]::CreateDirectory($Destination)
    [IO.File]::WriteAllText((Join-Path $Destination '.ub-runtime-userdata'), $Owner)
    $inputs = @()
    foreach ($name in @('UserPreferences.xml', 'PlatformPreferences.xml')) {
        $source = Join-Path $PreferencesDirectory $name
        if (Test-Path -LiteralPath $source -PathType Leaf) {
            $inputs += @{ source = $source; relative = $name }
        }
    }
    # These are read inputs for loading custom locations and cross-campaign lore.
    # Saves and character output directories start empty and remain process-owned.
    foreach ($name in ($ContentInputs | Select-Object -Unique)) {
        $source = Join-Path $SourceDirectory $name
        if (!(Test-Path -LiteralPath $source -PathType Container)) { continue }
        foreach ($item in @(Get-Item -LiteralPath $source) + @(Get-ChildItem -LiteralPath $source -Recurse -Force)) {
            if ($item.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw 'Native data staging does not follow reparse points.' }
            if (!$item.PSIsContainer) {
                $relative = $item.FullName.Substring((Get-FullPath $SourceDirectory).Length).TrimStart('\', '/')
                $inputs += @{ source = $item.FullName; relative = $relative }
            }
        }
    }
    $receipt = @()
    foreach ($inputFile in $inputs) {
        $target = Join-Path $Destination $inputFile.relative
        if (!(Test-IsWithin $target $Destination)) { throw 'Native input escapes the isolated directory.' }
        [void][IO.Directory]::CreateDirectory((Split-Path -Parent $target))
        $hash = (Get-FileHash -LiteralPath $inputFile.source -Algorithm SHA256).Hash
        [IO.File]::Copy($inputFile.source, $target, $false)
        if ((Get-FileHash -LiteralPath $target -Algorithm SHA256).Hash -ne $hash -or
            (Get-FileHash -LiteralPath $inputFile.source -Algorithm SHA256).Hash -ne $hash) {
            throw 'A native input changed while being copied into isolation.'
        }
        $receipt += @{ source = $inputFile.source; relative = $inputFile.relative; sha256 = $hash }
    }
    if ($MuteAudio) {
        $path = Join-Path $Destination 'UserPreferences.xml'
        $document = [Xml.XmlDocument]::new()
        $document.XmlResolver = $null
        if ([IO.File]::Exists($path)) {
            $settings = [Xml.XmlReaderSettings]::new()
            $settings.DtdProcessing = [Xml.DtdProcessing]::Prohibit
            $settings.XmlResolver = $null
            $reader = [Xml.XmlReader]::Create($path, $settings)
            try { $document.Load($reader) } finally { $reader.Dispose() }
        } else { $document.LoadXml('<UserPreferences />') }
        $node = $document.DocumentElement
        if ($node.Name -cne 'UserPreferences') { throw 'Expected a native UserPreferences document for background audio.' }
        foreach ($name in @('Settings', 'Audio', 'MasterVolume')) {
            $child = $node.SelectSingleNode($name)
            if (!$child) { $child = $node.AppendChild($document.CreateElement($name)) }
            $node = $child
        }
        $node.InnerText = '0'
        $document.Save($path)
    }
    return $receipt
}

function Get-VerificationNativeUserFile([string] $Directory) {
    $paths = [Collections.Generic.SortedSet[string]]::new([StringComparer]::Ordinal)
    foreach ($name in @('UserPreferences.xml', 'PlatformPreferences.xml')) { [void]$paths.Add((Join-Path $Directory $name)) }
    foreach ($name in @('Saves', 'Characters')) {
        $folder = Join-Path $Directory $name
        if (Test-Path -LiteralPath $folder -PathType Container) {
            foreach ($file in Get-ChildItem -LiteralPath $folder -File -Recurse -Force) { [void]$paths.Add($file.FullName) }
        }
    }
    foreach ($path in $paths) {
        $exists = Test-Path -LiteralPath $path -PathType Leaf
        $entry = [ordered]@{ path = $path; exists = $exists; size = $null; lastWriteUtcTicks = $null; sha256 = $null }
        if ($exists) {
            $file = Get-Item -LiteralPath $path
            $entry.size = $file.Length
            $entry.lastWriteUtcTicks = $file.LastWriteTimeUtc.Ticks
            $entry.sha256 = (Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash
        }
        $entry
    }
}

function Remove-OwnedDirectory {
    [CmdletBinding(SupportsShouldProcess, ConfirmImpact = 'Low')]
    param([string] $Path, [string] $Parent)

    $resolved = Get-FullPath $Path
    if (-not (Test-IsWithin $resolved $Parent) -or $resolved -eq (Get-FullPath $Parent)) {
        throw "Refusing to remove a path outside its owned parent: $resolved"
    }
    if (Test-Path -LiteralPath $resolved) {
        $item = Get-Item -LiteralPath $resolved
        if (($item.Attributes -band [IO.FileAttributes]::ReparsePoint) -ne 0) {
            throw "Refusing recursive removal of a reparse point: $resolved"
        }
        if (Get-ChildItem -LiteralPath $resolved -Recurse -Force |
                Where-Object { ($_.Attributes -band [IO.FileAttributes]::ReparsePoint) -ne 0 }) {
            throw "Refusing recursive removal through a reparse point: $resolved"
        }
        if ($PSCmdlet.ShouldProcess($resolved, 'Remove the owned verification directory')) {
            Remove-Item -LiteralPath $resolved -Recurse -Force -Confirm:$false
        }
    }
}

function Assert-NoGameProcess {
    Assert-VerificationGameStopped
}

if (-not $GameExePath -and $env:SolastaInstallDir) {
    $GameExePath = Join-Path $env:SolastaInstallDir 'Solasta.exe'
}
if (-not $GameExePath) { throw 'Specify -GameExePath or SolastaInstallDir.' }
$GameExePath = Get-FullPath $GameExePath
$gameDirectory = Split-Path -Parent $GameExePath
if (Test-IsWithin $gameDirectory (Join-Path $repoRoot 'SolastaFiles')) {
    throw 'The repository reference snapshot is not an installed game.'
}
if (-not $EvidenceRoot) { $EvidenceRoot = Join-Path $repoRoot 'tools\game-test\artifacts\runtime' }
$EvidenceRoot = Get-FullPath $EvidenceRoot
$allowedEvidenceRoot = Join-Path $repoRoot 'tools\game-test\artifacts'
if (-not (Test-IsWithin $EvidenceRoot $allowedEvidenceRoot)) {
    throw "EvidenceRoot must be within $allowedEvidenceRoot."
}
$evidencePathPlan = Get-VerificationEvidencePath -Root $EvidenceRoot -Name $RunName -ArtifactRoot $allowedEvidenceRoot -Layout Runtime
$runDirectory = $evidencePathPlan.directory
if ($DedicatedPlayerLog) {
    if ($PlayerLogPath) { throw 'DedicatedPlayerLog and PlayerLogPath cannot be combined.' }
    # Unity writes only this new run log; the existing user Player.log is never read or copied.
    $PlayerLogPath = Join-Path $runDirectory 'Native-Player.log'
}
if (-not $PlayerLogPath) {
    $PlayerLogPath = Join-Path $env:USERPROFILE 'AppData\LocalLow\Tactical Adventures\Solasta\Player.log'
}
$PlayerLogPath = Get-FullPath $PlayerLogPath
New-Item -ItemType Directory -Path $runDirectory | Out-Null
Write-Json (Join-Path $runDirectory 'Directory.json') $evidencePathPlan
Write-Information "Verification evidence: $runDirectory" -InformationAction Continue
$workDirectory = Join-Path $runDirectory 'Build'
$modsDirectory = Join-Path $gameDirectory 'Mods'
$probeDirectory = Join-Path $modsDirectory $probeId
$installedUbDirectory = Join-Path $modsDirectory 'SolastaUnfinishedBusiness'
$managedDirectory = Join-Path $gameDirectory 'Solasta_Data\Managed'
$outputDirectory = Join-Path $repoRoot 'tools\CustomBuildLocal\Output\SolastaUnfinishedBusiness'
$settingsPath = Join-Path $installedUbDirectory 'Settings.xml'
$paramsPath = Join-Path $managedDirectory 'UnityModManager\Params.xml'
$managerLogPath = Join-Path $managedDirectory 'UnityModManager\Log.txt'
$nativePreferencesDirectory = Join-Path $env:USERPROFILE 'AppData\LocalLow\Tactical Adventures\Solasta'
$nativeUserDataOwner = [guid]::NewGuid().ToString('N')
$nativeUserDataRoot = Join-Path $allowedEvidenceRoot '.native'
$nativeUserDataDirectory = Join-Path $nativeUserDataRoot $nativeUserDataOwner
$nativeUserFilesBefore = $null
if ($NativePreferencesInputDirectory) {
    if ($StartupOnly) { throw 'Isolated preference inputs require the temporary probe harness, not StartupOnly.' }
    $NativePreferencesInputDirectory = (Resolve-Path -LiteralPath $NativePreferencesInputDirectory).ProviderPath
} else { $NativePreferencesInputDirectory = $nativePreferencesDirectory }
$backupDirectory = Join-Path $runDirectory 'SettingsBackup'
$settingsBackups = @()
$nativeDisplayBackup = $null
$probeCreated = $false
$process = $null
$backgroundLease = $null
$expectedDesktopName=$(if ($requirePrivateDesktop) { 'UBGameTest_' + [guid]::NewGuid().ToString('N') } else { '' })
$processStartTime = $null
$failure = $null
$foregroundUnavailable = $false
$script:lastForegroundPid = $null
$script:lastForegroundWriteUtc = [datetime]::MinValue
$originalLogContent = ''
$result = [ordered]@{
    status = 'incomplete'; reason = 'Verification has not completed.'; runName = $RunName
    evidenceDirectory = $runDirectory; startedUtc = [datetime]::UtcNow.ToString('O')
    evidencePathPlan = $evidencePathPlan
    validationOnly = [bool] $ValidateOnly; startupOnly = [bool] $StartupOnly; compilationSucceeded = $false
    dedicatedPlayerLog = [bool] $DedicatedPlayerLog
    showGameWindow = [bool] $ShowGameWindow; runInBackground = [bool] $RunInBackground
    requireOtherAppForeground = [bool] $RequireOtherAppForeground
    requireNonInputDesktop = [bool] $RequireNonInputDesktop
    requireNativeActionProof = [bool] $RequireNativeActionProof
    batchModeRequested = $false
    desktop = @{name=$expectedDesktopName;launchWindowStation=$null;proofMode=$(if($RequireNonInputDesktop){'owned-non-input-desktop'}elseif($RequireOtherAppForeground){'strict-other-app-foreground'}else{'not-required'});before=$null;after=$null;receipt=$null;history='Runtime-Desktop.jsonl';released=$false}
    foreground = @{ before = $null; after = $null; history = 'Runtime-Foreground.jsonl'; primaryThreadId = $null; released = $false }
    probes = $ProbeType; sources = @(); hashes = @{}; assemblyVersions = @{}; processId = $null
    settingsRestored = $false; displaySettingsRestored = $false; probeRemoved = $false; passed = 0; failed = 0; incomplete = 0
}
$result['execution']=[ordered]@{
    validationOnly=[bool]$ValidateOnly;requestedDeployment=[bool](-not $ValidateOnly -and (-not $StartupOnly -or $Sync));requestedLaunch=[bool](-not $ValidateOnly)
    effectiveDeployment=$false;effectiveLaunch=$false;validationComplete=$false;sideEffectsStarted=$false
}

function Save-OwnedProcessCleanupEvidence {
    try { Write-Json (Join-Path $runDirectory 'Runtime-ProcessCleanup.json') $result.processCleanup }
    catch {
        $result.processCleanup.observationErrors+= $_.Exception.Message
        $result.status='failed'
        $message=' Process cleanup evidence failed: ' + $_.Exception.Message
        if (-not $result.reason.Contains($message)) { $result.reason+= $message }
    }
}

function Save-OwnedProcessObservation([string] $Phase) {
    $sample=[ordered]@{utc=[datetime]::UtcNow.ToString('O');phase=$Phase;processId=$null;startTimeUtc=$null;path=$null;hasExited=$null;errors=@{}}
    try { $sample.processId=$process.Id } catch { $sample.errors['processId']=$_.Exception.Message }
    try { $process.Refresh(); $sample.hasExited=$process.HasExited } catch { $sample.errors['hasExited']=$_.Exception.Message }
    try { $sample.startTimeUtc=$process.StartTime.ToUniversalTime().ToString('O') } catch { $sample.errors['startTimeUtc']=$_.Exception.Message }
    if ($sample.hasExited -is [bool] -and -not $sample.hasExited) {
        try { $sample.path=$process.MainModule.FileName } catch { $sample.errors['path']=$_.Exception.Message }
    } else { $sample.errors['path']='Not queried after exit or when exit state is unknown.' }
    $result.processCleanup.observations+= $sample
    Save-OwnedProcessCleanupEvidence
}

function Wait-OwnedProcessExit([string] $Kind, [int] $TimeoutMilliseconds) {
    $wait=[ordered]@{kind=$Kind;startedUtc=[datetime]::UtcNow.ToString('O');timeoutMilliseconds=$TimeoutMilliseconds;result=$null;error=$null;elapsedMilliseconds=$null}
    $result.processCleanup.waits+= $wait
    Save-OwnedProcessCleanupEvidence
    $timer=[Diagnostics.Stopwatch]::StartNew()
    try { $wait.result=$process.WaitForExit($TimeoutMilliseconds); return $wait.result }
    catch { $wait.error=$_.Exception.Message; throw }
    finally {
        $timer.Stop(); $wait.elapsedMilliseconds=$timer.Elapsed.TotalMilliseconds
        Save-OwnedProcessCleanupEvidence
    }
}

function Save-ForegroundObservation([string] $Phase, [switch] $Force, [switch] $ObserveOnly) {
    for ($attempt = 0; $attempt -le 5; $attempt++) {
        try { $sample=Get-VerificationForeground }
        catch {
            if (-not $ObserveOnly) { $script:foregroundUnavailable=$true; throw }
            $sample=[pscustomobject]@{capturedUtc=[datetime]::UtcNow.ToString('O');processId=$null;nativeThreadId=$null;windowHandle=$null;queryError=$_.Exception.Message}
        }
        $now=[datetime]::UtcNow
        $row=[ordered]@{utc=$sample.capturedUtc;observationSource='host-runner';phase=$Phase;
            processId=$sample.processId;nativeThreadId=$sample.nativeThreadId;windowHandle=$sample.windowHandle;foregroundAttempt=$attempt;observationOnly=[bool]$ObserveOnly}
        if ($Force -or $null -eq $sample.processId -or $sample.processId -eq 0 -or $sample.processId -ne $script:lastForegroundPid -or $now -ge $script:lastForegroundWriteUtc.AddSeconds(1)) {
            try { $row['desktop']=Get-VerificationDesktop }
            catch {
                if (-not $ObserveOnly) { $script:foregroundUnavailable=$true; throw }
                $row['desktop']=$null;$row['desktopError']=$_.Exception.Message
            }
            if ($ObserveOnly) {
                $row['foregroundRequirement']='not-required'
                $row['foregroundObservationKnown']=($null -ne $sample.processId -and $sample.processId -gt 0 -and $null -ne $row.desktop -and
                    $row.desktop.complete -eq $true -and $row.desktop.runnerReceivesInput -eq $true -and $row.desktop.runnerDesktop -eq $row.desktop.inputDesktop)
                if ('queryError' -in $sample.PSObject.Properties.Name) { $row['queryError']=$sample.queryError }
            }
            [IO.File]::AppendAllText((Join-Path $runDirectory 'Runtime-Foreground.jsonl'), ($row | ConvertTo-Json -Depth 8 -Compress) + [Environment]::NewLine, [Text.UTF8Encoding]::new($false))
            $script:lastForegroundWriteUtc=$now
            if (-not $ObserveOnly -and (-not $row.desktop.complete -or $row.desktop.runnerReceivesInput -ne $true -or
                $row.desktop.runnerDesktop -ne $row.desktop.inputDesktop)) {
                $script:foregroundUnavailable=$true
                throw 'The host input desktop could not be verified as active.'
            }
        }
        $script:lastForegroundPid=$sample.processId
        if ($ObserveOnly -and $null -ne $process -and $sample.processId -eq $process.Id) {
            $script:foregroundUnavailable=$true; throw 'The game became the foreground application; background verification stopped.'
        }
        if ($ObserveOnly) { return $row }
        if ($sample.processId -eq 0) {
            # Windows can report no foreground window briefly while switching apps.
            # Every unknown sample retains the desktop checks and is written above.
            if ($attempt -lt 5) { Start-Sleep -Milliseconds 50; continue }
            $script:foregroundUnavailable=$true; throw 'The foreground application could not be identified; background verification stopped.'
        }
        if ($null -ne $process -and $sample.processId -eq $process.Id) { $script:foregroundUnavailable=$true; throw 'The game became the foreground application; background verification stopped.' }
        return $row
    }
}

try {
    if ($requirePrivateDesktop -and -not $ValidateOnly) {
        try {
            . (Join-Path $PSScriptRoot 'WindowsDesktop.ps1')
            [void](Get-Command Start-VerificationBackgroundProcess -ErrorAction Stop)
            $result.foreground.before=Save-ForegroundObservation 'before-launch' -Force -ObserveOnly:$RequireNonInputDesktop
            $result.desktop.before=$result.foreground.before.desktop
        } catch { $foregroundUnavailable = $true; throw }
    }
    Assert-File $GameExePath
    Assert-File (Join-Path $gameDirectory 'winhttp.dll')
    Assert-File (Join-Path $gameDirectory 'doorstop_config.ini')
    Assert-File $paramsPath
    $sourceInfoPath = Join-Path $repoRoot 'SolastaUnfinishedBusiness\Info.json'
    Assert-File $sourceInfoPath
    $sourceInfo = [IO.File]::ReadAllText($sourceInfoPath) | ConvertFrom-Json
    $minimumManagerVersion = [version] $sourceInfo.ManagerVersion
    $result['minimumManagerVersion'] = $minimumManagerVersion.ToString()
    foreach ($assemblyName in @('UnityModManager', '0Harmony', 'dnlib')) {
        $assemblyPath = Join-Path $managedDirectory "UnityModManager\$assemblyName.dll"
        Assert-File $assemblyPath
        $assemblyVersion = [Reflection.AssemblyName]::GetAssemblyName($assemblyPath).Version
        $result.assemblyVersions[$assemblyName] = $assemblyVersion.ToString()
        $result.hashes[$assemblyName] = (Get-FileHash -LiteralPath $assemblyPath -Algorithm SHA256).Hash
    }
    $managerVersion = [version] $result.assemblyVersions['UnityModManager']
    Write-Information "Unity Mod Manager runtime: $managerVersion (minimum $minimumManagerVersion)" -InformationAction Continue
    if ($managerVersion -lt $minimumManagerVersion) {
        throw "Unity Mod Manager $minimumManagerVersion or newer is required; installed runtime is $managerVersion."
    }
    if (-not $ValidateOnly) {
        Assert-NoGameProcess
        if (Test-Path -LiteralPath $probeDirectory) {
            throw "A verification mod already exists. Inspect it before proceeding: $probeDirectory"
        }
    }
    if (-not $StartupOnly) {
        if ($ProbeSource.Count -eq 0 -or $ProbeType.Count -eq 0) { throw 'At least one probe is required.' }
        $sources = @($ProbeSource | ForEach-Object {
            $source = (Resolve-Path -LiteralPath $_).Path
            Assert-File $source
            if ([IO.Path]::GetExtension($source) -ne '.cs') { throw "Not a C# probe source: $source" }
            $source
        })
        $sourceArchiveDirectory = Join-Path $runDirectory 'InputSources'
        New-Item -ItemType Directory -Path $sourceArchiveDirectory | Out-Null
        $archivedSources = @()
        $sourceIndex = 0
        $result.sources = @($sources | ForEach-Object {
            $source = $_
            $sourceHash = (Get-FileHash -LiteralPath $source -Algorithm SHA256).Hash
            $sourceIndex++
            $archivePath = Join-Path $sourceArchiveDirectory (
                '{0:D3}-{1}' -f $sourceIndex, [IO.Path]::GetFileName($source))
            Copy-Item -LiteralPath $source -Destination $archivePath
            $archiveHash = (Get-FileHash -LiteralPath $archivePath -Algorithm SHA256).Hash
            if ($archiveHash -ne $sourceHash -or
                (Get-FileHash -LiteralPath $source -Algorithm SHA256).Hash -ne $sourceHash) {
                throw "Probe source changed while being archived: $source"
            }
            $archivedSources += $archivePath
            @{ path = $source; sha256 = $sourceHash; archivePath = $archivePath }
        })
        $sources = $archivedSources
        $result['runnerSources']=@('RuntimeVerificationHarness.cs','WindowsDesktop.cs','WindowsDesktop.ps1','Invoke-RuntimeVerification.ps1','NativeDisplaySettings.ps1','EvidencePaths.ps1' | ForEach-Object {
            $source=Join-Path $PSScriptRoot $_
            $sourceHash=(Get-FileHash -LiteralPath $source -Algorithm SHA256).Hash
            $archivePath=Join-Path $sourceArchiveDirectory ('runtime-' + $_)
            Copy-Item -LiteralPath $source -Destination $archivePath
            if ((Get-FileHash -LiteralPath $archivePath -Algorithm SHA256).Hash -ne $sourceHash -or
                (Get-FileHash -LiteralPath $source -Algorithm SHA256).Hash -ne $sourceHash) {
                throw "Runner source changed while being archived: $source"
            }
            @{path=$source;sha256=$sourceHash;archivePath=$archivePath}
        })
    }
    if (-not $SkipBuild -and -not $ValidateOnly) {
        & (Join-Path $repoRoot 'tools\CustomBuildLocal\BuildCustomLocalPackage.cmd') *> (Join-Path $runDirectory 'Build.log')
        if ($LASTEXITCODE -ne 0) { throw "Package build failed with exit code $LASTEXITCODE." }
    }
    $targetDirectory = if ($InstalledBaseline) { $installedUbDirectory } else { $outputDirectory }
    $targetAssembly = Join-Path $targetDirectory 'SolastaUnfinishedBusiness.dll'
    Assert-File $targetAssembly
    Assert-File (Join-Path $targetDirectory 'Info.json')
    $targetHash = (Get-FileHash -LiteralPath $targetAssembly -Algorithm SHA256).Hash
    if ($InstalledBaseline) { $result.hashes['installedBaselineUb'] = $targetHash }
    else { $result.hashes['builtUb'] = $targetHash }
    if (-not $ExpectedUbSha256) { $ExpectedUbSha256 = $targetHash }
    if ($ExpectedUbSha256 -ne $targetHash) { throw 'ExpectedUbSha256 does not match the selected UB assembly.' }
    $result['expectedUb']=[ordered]@{sha256=$ExpectedUbSha256;location=(Join-Path $installedUbDirectory 'SolastaUnfinishedBusiness.dll');moduleVersionId=$null}
    [void] [Reflection.Assembly]::LoadFrom((Join-Path $repoRoot 'lib\Mono.Cecil.dll'))
    $ubMetadata=[Mono.Cecil.AssemblyDefinition]::ReadAssembly($targetAssembly)
    try { $result.expectedUb.moduleVersionId=$ubMetadata.MainModule.Mvid.ToString('D') }
    finally { $ubMetadata.Dispose() }
    $result.hashes['gameAssembly'] = (Get-FileHash (Join-Path $managedDirectory 'Assembly-CSharp.dll') -Algorithm SHA256).Hash

    if (-not $StartupOnly) {
        Assert-File (Join-Path $managedDirectory 'Assembly-CSharp.dll')
        $result.hashes['probeGameAssembly'] = $result.hashes['gameAssembly']
        # Resolve an installed compiler instead of pinning a developer's SDK patch version.
        $sdks = @(& dotnet --list-sdks | ForEach-Object {
            if ($_ -match '^(\d+\.\d+\.\d+)[^ ]* \[(.+)\]$') {
                $sdkVersion = [version] $Matches[1]
                $sdkFolder = ($_ -split ' ')[0]
                if ($sdkVersion.Major -ge 9) {
                    [pscustomobject]@{ Version = $sdkVersion; Path = Join-Path $Matches[2] "$sdkFolder\Roslyn\bincore\csc.dll" }
                }
            }
        } | Sort-Object Version -Descending)
        if ($sdks.Count -eq 0) { throw 'An installed .NET SDK 9 or newer is required.' }
        $compiler = $sdks[0].Path
        Assert-File $compiler
        $result['compiler'] = $compiler
        New-Item -ItemType Directory -Path $workDirectory | Out-Null
        $configurationPath = Join-Path $workDirectory 'RuntimeVerificationConfiguration.cs'
        $configuration = @"
    internal static class RuntimeVerificationConfiguration
    {
        internal const string EvidenceDirectory = $($runDirectory | ConvertTo-Json -Compress);
        internal const string NativeUserDataDirectory = $($nativeUserDataDirectory | ConvertTo-Json -Compress);
        internal const string NativeUserDataRoot = $($nativeUserDataRoot | ConvertTo-Json -Compress);
        internal const string NativeUserDataOwner = $($nativeUserDataOwner | ConvertTo-Json -Compress);
        internal const string NativeOriginalGameDirectory = $($nativePreferencesDirectory | ConvertTo-Json -Compress);
        internal const int TimeoutSeconds = $TimeoutSeconds;
        internal static readonly bool RunInBackground = $($RunInBackground.ToString().ToLowerInvariant());
        internal static readonly bool RequireOtherAppForeground = $($RequireOtherAppForeground.ToString().ToLowerInvariant());
        internal static readonly bool RequireNonInputDesktop = $($RequireNonInputDesktop.ToString().ToLowerInvariant());
        internal const string ExpectedDesktopName = $($expectedDesktopName | ConvertTo-Json -Compress);
        internal const string ExpectedUbLocation = $($result.expectedUb.location | ConvertTo-Json -Compress);
        internal const string ExpectedUbSha256 = $($ExpectedUbSha256 | ConvertTo-Json -Compress);
        internal const string ExpectedUbModuleVersionId = $($result.expectedUb.moduleVersionId | ConvertTo-Json -Compress);
        internal const string ExpectedManagerSha256 = $($result.hashes['UnityModManager'] | ConvertTo-Json -Compress);
        internal static readonly string[] ProbeTypes = { $(($ProbeType | ForEach-Object { $_ | ConvertTo-Json -Compress }) -join ', ') };
    }
"@
        [IO.File]::WriteAllText($configurationPath, $configuration, [Text.UTF8Encoding]::new($false))
        $frameworkDirectory = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
        $references = @('mscorlib.dll', 'System.dll', 'System.Core.dll', 'System.Xml.dll', 'System.Runtime.Serialization.dll' |
            ForEach-Object { Join-Path $frameworkDirectory $_ })
        $references += Join-Path $managedDirectory 'Assembly-CSharp.dll'
        $references += $targetAssembly
        $references += Join-Path $managedDirectory 'UnityModManager\UnityModManager.dll'
        $references += @(Get-ChildItem -LiteralPath $managedDirectory -Filter 'Unity*.dll' | Select-Object -ExpandProperty FullName)
        $references += @($ReferencePath | ForEach-Object { (Resolve-Path -LiteralPath $_).Path })
        $result['compilationReferences'] = @(Resolve-VerificationAssemblyReference $references)
        $references = @($result.compilationReferences | ForEach-Object { $_.path })
        $probeDll = Join-Path $workDirectory "$probeId.dll"
        $arguments = @('/nologo', '/target:library', '/nostdlib', '/langversion:latest', "/out:$probeDll")
        $arguments += @($references | ForEach-Object { "/reference:$_" })
        $arguments += Join-Path $sourceArchiveDirectory 'runtime-RuntimeVerificationHarness.cs'
        $arguments += Join-Path $sourceArchiveDirectory 'runtime-WindowsDesktop.cs'
        $arguments += $configurationPath
        $arguments += $sources
        foreach ($source in @($result.sources) + @($result.runnerSources)) {
            if ((Get-FileHash -LiteralPath $source.archivePath -Algorithm SHA256).Hash -ne $source.sha256) {
                throw "Archived probe source changed before compilation: $($source.archivePath)"
            }
        }
        & dotnet $compiler @arguments *> (Join-Path $runDirectory 'Compile.log')
        if ($LASTEXITCODE -ne 0) { throw "Probe compilation failed with exit code $LASTEXITCODE. See Compile.log." }
        # Validate the public contract without loading Unity/game assemblies into PowerShell.
        $metadata = [Mono.Cecil.AssemblyDefinition]::ReadAssembly($probeDll)
        try {
            foreach ($typeName in $ProbeType) {
                $probeMetadata = $metadata.MainModule.GetType($typeName)
                if ($null -eq $probeMetadata) { throw "Probe type was not compiled: $typeName" }
                $entryMethods = @($probeMetadata.Methods | Where-Object {
                    $_.Name -eq 'Run' -and $_.IsStatic -and $_.Parameters.Count -eq 1 -and
                    $_.Parameters[0].ParameterType.FullName -eq 'System.Action`1<System.String>' -and
                    $_.ReturnType.FullName -in @('System.Void', 'System.Collections.IEnumerator')
                })
                if ($entryMethods.Count -ne 1) {
                    throw "Probe $typeName must define static void/IEnumerator Run(Action<string> log)."
                }
            }
        }
        finally { $metadata.Dispose() }
        $result.compilationSucceeded = $true
        $result.hashes['probe'] = (Get-FileHash -LiteralPath $probeDll -Algorithm SHA256).Hash
    }
    $result.execution.validationComplete=$true
    if ($ValidateOnly) {
        $result.reason = 'Probe compiled. Runtime checks were not requested (-ValidateOnly).'
    }
    else {
        Assert-NoGameProcess
        $result.execution.sideEffectsStarted=$true
        if (-not $StartupOnly) {
            $nativeUserFilesBefore = @(Get-VerificationNativeUserFile $nativePreferencesDirectory)
            Write-Json (Join-Path $runDirectory 'Native-OriginalFiles-Before.json') $nativeUserFilesBefore
            $nativeInputs = @(New-VerificationNativeUserData $nativePreferencesDirectory $nativeUserDataDirectory `
                $NativePreferencesInputDirectory $nativeUserDataOwner -ContentInputs $NativeContentInputs -MuteAudio:$RunInBackground)
            $result['nativeContentInputs'] = @($NativeContentInputs)
            if ($RunInBackground) {
                $isolatedPreferences = Join-Path $nativeUserDataDirectory 'UserPreferences.xml'
                $result['backgroundAudio'] = @{ masterVolume = 0; preferenceSha256 = (Get-FileHash -LiteralPath $isolatedPreferences -Algorithm SHA256).Hash }
            }
            [IO.File]::WriteAllText((Join-Path $nativeUserDataDirectory '.ub-runtime-evidence'), $runDirectory)
            Write-Json (Join-Path $runDirectory 'Native-UserDataInputs.json') $nativeInputs
            Write-Json (Join-Path $runDirectory 'Native-UserDataLocation.json') @{ path = $nativeUserDataDirectory; owner = $nativeUserDataOwner; evidenceDirectory = $runDirectory }
        }
        New-Item -ItemType Directory -Path $backupDirectory | Out-Null
        $nativeDisplayBackup=Get-NativeDisplaySettingsSnapshot
        Assert-NativeDisplaySettingsSnapshot $nativeDisplayBackup
        Write-Json (Join-Path $backupDirectory 'Native-DisplaySettings.json') $nativeDisplayBackup
        foreach ($entry in @(
            @{ Path = $settingsPath; Name = 'UB-Settings.xml' },
            @{ Path = $paramsPath; Name = 'UMM-Params.xml' },
            @{ Path = (Join-Path $installedUbDirectory 'Info.json'); Name = 'UB-Info.json' },
            @{ Path = (Join-Path $nativePreferencesDirectory 'CrashCheckFile.txt'); Name = 'Native-CrashCheckFile.txt' }
        )) {
            $exists = Test-Path -LiteralPath $entry.Path
            $backup = @{ Path = $entry.Path; Exists = $exists; Bytes = $null; LastWriteTimeUtc = $null }
            if ($exists) {
                $backup.LastWriteTimeUtc = [IO.File]::GetLastWriteTimeUtc($entry.Path)
                $backup.Bytes = [IO.File]::ReadAllBytes($entry.Path)
                [IO.File]::WriteAllBytes((Join-Path $backupDirectory $entry.Name), $backup.Bytes)
            }
            $settingsBackups += $backup
        }
        $result['settingsBackups'] = @($settingsBackups | ForEach-Object {
            @{ path = $_.Path; exists = $_.Exists; lastWriteUtc = $_.LastWriteTimeUtc
                sha256 = $(if ($_.Exists) { (Get-FileHash -LiteralPath $_.Path -Algorithm SHA256).Hash } else { $null }) }
        })
        if (Test-Path -LiteralPath $PlayerLogPath) {
            $originalLogContent = Read-SharedText $PlayerLogPath
            Copy-Item -LiteralPath $PlayerLogPath -Destination (Join-Path $runDirectory 'Original-Player.log')
        }
        if ($Sync) {
            $result.execution.effectiveDeployment=$true
            & (Join-Path $repoRoot 'tools\runtime-verification\Invoke-SolastaSemiAutoTest.ps1') -SkipBuild -Sync -GameExePath $GameExePath *> (Join-Path $runDirectory 'Sync.log')
        }
        Assert-File (Join-Path $installedUbDirectory 'SolastaUnfinishedBusiness.dll')
        $result.hashes['installedUb'] = (Get-FileHash (Join-Path $installedUbDirectory 'SolastaUnfinishedBusiness.dll') -Algorithm SHA256).Hash
        if ($ExpectedUbSha256 -ne $result.hashes['installedUb']) {
            if ($InstalledBaseline) { throw 'The installed UB DLL changed after verifying its SHA256.' }
            throw 'The installed UB DLL differs from the build output. Use -Sync after reviewing the build.'
        }
        [xml] $ummParams = [IO.File]::ReadAllText($paramsPath)
        $ummParams.Param.ShowOnStart = '0'
        $ummParams.Save($paramsPath)
        if (-not $StartupOnly) {
            New-Item -ItemType Directory -Path $probeDirectory | Out-Null
            $result.execution.effectiveDeployment=$true
            $probeCreated = $true
            Copy-Item -LiteralPath $probeDll -Destination $probeDirectory
            Write-Json (Join-Path $probeDirectory 'Info.json') @{
                Id = $probeId; DisplayName = 'Temporary UB Runtime Verification'; Version = '1.0.0'
                ManagerVersion = $sourceInfo.ManagerVersion; AssemblyName = "$probeId.dll"
                EntryMethod = 'RuntimeVerificationHarness.Load'; Requirements = @()
            }
            $modInfos = @(Get-ChildItem -LiteralPath $modsDirectory -Directory | ForEach-Object {
                $infoPath = Join-Path $_.FullName 'Info.json'
                if (Test-Path -LiteralPath $infoPath -PathType Leaf) { [IO.File]::ReadAllText($infoPath) | ConvertFrom-Json }
            })
            $loadPlan = Get-VerificationModLoadPlan $modInfos $probeId
            Write-Json (Join-Path $installedUbDirectory 'Info.json') $loadPlan
            $result['nativeIsolationLoadOrder'] = @{ before = $probeId; after = 'SolastaUnfinishedBusiness'; cyclesChecked = $true }
        }
        Assert-NoGameProcess
        $managerLogBaseline = Read-SharedText $managerLogPath
        $managerStartupFinished = $false
        $launchParameters = @{
            FilePath = $GameExePath; WorkingDirectory = $gameDirectory
            WindowStyle = $(if ($ShowGameWindow) { 'Normal' } else { 'Hidden' }); PassThru = $true
        }
        if ($DedicatedPlayerLog) {
            $launchParameters.ArgumentList = @('-logFile', ('"{0}"' -f $PlayerLogPath))
        }
        $previousNativeOwner = [Environment]::GetEnvironmentVariable('UB_RUNTIME_VERIFICATION_OWNER', 'Process')
        try {
            if (-not $StartupOnly) { [Environment]::SetEnvironmentVariable('UB_RUNTIME_VERIFICATION_OWNER', $nativeUserDataOwner, 'Process') }
            if ($requirePrivateDesktop) {
                try {
                    $backgroundArguments=@()
                    if ($DedicatedPlayerLog) { $backgroundArguments+=@('-logFile',$PlayerLogPath) }
                    $backgroundLease=Start-VerificationBackgroundProcess -FilePath $GameExePath -WorkingDirectory $gameDirectory -ArgumentList $backgroundArguments -DesktopName $expectedDesktopName
                    $process=$backgroundLease.Process
                    $result.foreground.primaryThreadId=$backgroundLease.PrimaryThreadId
                    $result.desktop.launchWindowStation=$backgroundLease.WindowStationName
                } catch { $foregroundUnavailable=$true; throw }
            } else { $process = Start-Process @launchParameters }
        }
        finally { [Environment]::SetEnvironmentVariable('UB_RUNTIME_VERIFICATION_OWNER', $previousNativeOwner, 'Process') }
        $result.execution.effectiveLaunch=$true
        $processStartTime = $process.StartTime
        $result.processId = $process.Id
        $result['processStartedUtc']=$processStartTime.ToUniversalTime().ToString('O')
        if ($requirePrivateDesktop) { [void](Save-ForegroundObservation 'launched' -Force -ObserveOnly:$RequireNonInputDesktop) }
        $deadline = (Get-Date).AddSeconds($TimeoutSeconds)
        $harnessResultPath = Join-Path $runDirectory 'HarnessResult.json'
        $startupStableSince = $null
        $completed = $false
        while ((Get-Date) -lt $deadline) {
            $process.Refresh()
            if ($process.HasExited) {
                $exitObservation=[ordered]@{utc=[datetime]::UtcNow.ToString('O');processId=$process.Id;hasExited=$true;exitSignalObserved=$null;exitCode=$null;errors=@{}}
                try { $exitObservation.exitSignalObserved=$process.WaitForExit(0) }
                catch { $exitObservation.errors['exitSignalObserved']=$_.Exception.Message }
                try { $exitObservation.exitCode=$process.ExitCode }
                catch { $exitObservation.errors['exitCode']=$_.Exception.Message }
                $result['earlyExitObservation']=$exitObservation
                throw "Game exited before verification completed (exit code $($exitObservation.exitCode))."
            }
            if ($requirePrivateDesktop) { [void](Save-ForegroundObservation 'running' -ObserveOnly:$RequireNonInputDesktop) }
            if (-not $managerStartupFinished -and [IO.File]::GetLastWriteTimeUtc($managerLogPath) -ge $processStartTime.ToUniversalTime()) {
                $managerLog = ''
                try {
                    $managerContent = Read-SharedText $managerLogPath
                    $managerLog = if ($managerContent -ceq $managerLogBaseline) { $managerContent }
                        else { Get-RunLogSegment $managerContent $managerLogBaseline }
                }
                catch [IO.IOException] { Write-Verbose "Unity Mod Manager log is temporarily unavailable: $($_.Exception.Message)" }
                if ($managerLog -match '(?m)^\[Manager\] FINISH\. SUCCESSFUL LOADED \d+/\d+ MODS\.') {
                    $managerStartupFinished = $true
                    if (@(Get-RuntimeError $managerLog).Count -gt 0) {
                        [IO.File]::WriteAllText((Join-Path $runDirectory 'Runtime-ManagerStartup.log'), $managerLog)
                        throw 'Unity Mod Manager reported a startup error. See Runtime-ManagerStartup.log.'
                    }
                }
            }
            if ($StartupOnly) {
                $currentLog = Get-CurrentRunLog
                if (@(Get-RuntimeError $currentLog).Count -gt 0) {
                    throw 'An error was reported during startup; see Runtime-Player.log.'
                }
                if (Test-StartupMarker $currentLog) {
                    if ($null -eq $startupStableSince) { $startupStableSince = Get-Date }
                    elseif ((Get-Date) -ge $startupStableSince.AddSeconds(5)) {
                        $result.status = 'success'
                        $result.passed = 1
                        $result.reason = 'Normal startup remained stable for 5 seconds; gameplay behavior was not tested.'
                        $completed = $true
                        break
                    }
                }
                else { $startupStableSince = $null }
            }
            elseif (Test-Path -LiteralPath $harnessResultPath) {
                # Keep the game alive briefly to catch deferred UI callbacks and late errors.
                for ($settleIndex=0; $settleIndex -lt 4; $settleIndex++) {
                    Start-Sleep -Milliseconds 500
                    if ($requirePrivateDesktop) { [void](Save-ForegroundObservation 'settling' -ObserveOnly:$RequireNonInputDesktop) }
                }
                # Unity may update the result after a deferred error. Retry a locked
                # or partially written result within the existing overall deadline.
                try {
                    $harnessResult = Read-SharedText $harnessResultPath | ConvertFrom-Json
                }
                catch [IO.IOException] { continue }
                catch [ArgumentException] { continue }
                if ($null -eq $harnessResult -or
                    @('status', 'passed', 'failed', 'incomplete' | Where-Object {
                        $_ -notin $harnessResult.PSObject.Properties.Name
                    }).Count -gt 0) { continue }
                $result.status = $harnessResult.status
                $result.passed = $harnessResult.passed
                $result.failed = $harnessResult.failed
                $result.incomplete = $harnessResult.incomplete
                $result.reason = 'Native verification harness completed; see Probe.log.'
                $completed = $true
                break
            }
            Start-Sleep -Milliseconds 500
        }
        if (-not $completed) {
            $result.reason = "Timed out after $TimeoutSeconds seconds; runtime verification is incomplete."
        }
    }
}
catch {
    $failure = $_
    $result.status = $(if ($foregroundUnavailable) { 'incomplete' } else { 'failed' })
    $result.reason = $_.Exception.Message
    $_ | Out-String | Set-Content -LiteralPath (Join-Path $runDirectory 'Runner-error.log') -Encoding UTF8
}
finally {
    $gameStopped = $true
    if ($null -ne $process) {
        $result['processCleanup']=[ordered]@{expectedProcessId=$result.processId;expectedStartTimeUtc=$(if($null -ne $processStartTime){$processStartTime.ToUniversalTime().ToString('O')}else{$null});expectedPath=$GameExePath;observations=@();waits=@();observationErrors=@();alreadyExited=$false;closeMainWindowRequested=$false;closeMainWindowResult=$null;forcedTerminationRequested=$false;completed=$false;error=$null}
        if ($requirePrivateDesktop) {
            try { [void](Save-ForegroundObservation 'before-exit' -Force -ObserveOnly:$RequireNonInputDesktop) }
            catch {
                if ($result.status -ne 'failed') { $result.status='incomplete' }
                if (-not $result.reason.Contains($_.Exception.Message)) { $result.reason+=' ' + $_.Exception.Message }
            }
        }
        try {
            Save-OwnedProcessObservation 'cleanup-started'
            $process.Refresh()
            if (-not $process.HasExited) {
                if ($process.StartTime -ne $processStartTime -or
                    (Get-FullPath $process.MainModule.FileName) -ne $GameExePath) {
                    throw 'The launched process identity changed. Refusing to stop another process.'
                }
                $result.processCleanup.closeMainWindowRequested=$true
                $result.processCleanup.closeMainWindowResult=$process.CloseMainWindow()
                Save-OwnedProcessObservation 'close-requested'
                if (-not (Wait-OwnedProcessExit 'graceful' 5000)) {
                    $result.processCleanup.forcedTerminationRequested=$true
                    Stop-Process -InputObject $process -Force
                    if (-not (Wait-OwnedProcessExit 'after-force' 5000)) { throw 'The launched game did not exit.' }
                }
            } else {
                $result.processCleanup.alreadyExited=$true
                if (-not (Wait-OwnedProcessExit 'already-exited' 5000)) { throw 'The exited game process did not signal termination.' }
            }
            $result.processCleanup.completed=$true
            Save-OwnedProcessObservation 'cleanup-completed'
        }
        catch {
            $gameStopped = $false
            $result.status = 'failed'
            $result.processCleanup.error=$_.Exception.Message
            Save-OwnedProcessObservation 'cleanup-failed'
            $result.reason += " Process cleanup failed: $($_.Exception.Message)"
        }
        try {
            $runtimeLog = Read-SharedText $PlayerLogPath
            [IO.File]::WriteAllText((Join-Path $runDirectory 'Runtime-Player.log'), $runtimeLog)
            $currentRunLog = Get-CurrentRunLog
            $errors = @(Get-RuntimeError $currentRunLog)
            if ($errors.Count -gt 0) {
                $result.status = 'failed'
                $result.reason += ' Runtime errors detected; see Runtime-errors.log.'
                $errors | Set-Content (Join-Path $runDirectory 'Runtime-errors.log') -Encoding UTF8
            }
            $startupSucceeded = Test-StartupMarker $currentRunLog
            $result['startupSucceeded'] = [bool] $startupSucceeded
            if ($result.status -eq 'success' -and -not $startupSucceeded) {
                $result.status = 'failed'
                $result.reason += ' Required UMM/UB startup markers were missing.'
            }
        }
        catch {
            $result.status = 'failed'
            $result.reason += " Runtime evidence capture failed: $($_.Exception.Message)"
        }
    }
    if ($requirePrivateDesktop -and $null -ne $process -and $gameStopped) {
        try {
            $result.foreground.after=Save-ForegroundObservation 'after-exit' -Force -ObserveOnly:$RequireNonInputDesktop
            $result.desktop.after=$result.foreground.after.desktop
            if ($RequireOtherAppForeground -and ($result.desktop.before.inputDesktop -ne $result.desktop.after.inputDesktop -or
                $result.desktop.before.runnerDesktop -ne $result.desktop.after.runnerDesktop)) { throw 'The parent input or runner desktop changed during verification.' }
            $receiptPath=Join-Path $runDirectory 'Runtime-Desktop.json'
            if (-not (Test-Path -LiteralPath $receiptPath -PathType Leaf)) { throw 'The game did not provide a main-thread desktop receipt.' }
            $receipt=Read-SharedText $receiptPath | ConvertFrom-Json
            $result.desktop.receipt=$receipt
            if ($receipt.capturedUtc -is [datetime]) { $receiptUtc=$receipt.capturedUtc.ToUniversalTime() }
            else { $receiptUtc=[datetime]::Parse($receipt.capturedUtc,[Globalization.CultureInfo]::InvariantCulture,[Globalization.DateTimeStyles]::RoundtripKind).ToUniversalTime() }
            $desktopChecks=[ordered]@{
                observationSource=($receipt.observationSource -eq 'game-main-thread')
                processId=($receipt.processId -eq $result.processId)
                mainThread=($receipt.nativeThreadId -eq $result.foreground.primaryThreadId)
                expectedDesktop=($receipt.expectedDesktop -eq $expectedDesktopName)
                actualDesktop=($receipt.runnerDesktop -eq $expectedDesktopName)
                windowStation=($receipt.windowStation -eq $result.desktop.launchWindowStation)
                inputQuerySucceeded=($receipt.runnerInputQuery.succeeded -is [bool] -and $receipt.runnerInputQuery.succeeded -and
                    $receipt.runnerInputQuery.errorCode -eq 0 -and $receipt.runnerInputQuery.bytesNeeded -eq 4)
                inputQueryValue=($receipt.runnerInputQuery.rawValue -eq 0 -and $receipt.runnerInputQuery.value -is [bool] -and
                    -not $receipt.runnerInputQuery.value)
                inactiveInput=($receipt.runnerReceivesInput -is [bool] -and -not $receipt.runnerReceivesInput)
                capturedAfterLaunch=($receiptUtc -ge $processStartTime.ToUniversalTime())
                capturedBeforeCheck=($receiptUtc -le [datetime]::UtcNow)
            }
            $desktopChecks['ownedNonInputProof']=Test-VerificationNonInputDesktopEvidence -Snapshot $receipt -ExpectedDesktop $expectedDesktopName -ExpectedProcessId $result.processId -ExpectedMainThreadId $result.foreground.primaryThreadId -ExpectedWindowStation $result.desktop.launchWindowStation
            if ($RequireOtherAppForeground) {
                $desktopChecks['acquisitionComplete']=($receipt.complete -is [bool] -and $receipt.complete)
                $desktopChecks['inputDesktopKnown']=($receipt.inputDesktopQuerySucceeded -is [bool] -and $receipt.inputDesktopQuerySucceeded -and $receipt.inputDesktop -eq $result.desktop.before.inputDesktop)
                $desktopChecks['isolated']=($receipt.isolated -is [bool] -and $receipt.isolated)
            }
            $result.desktop['checks']=$desktopChecks
            $mismatches=@($desktopChecks.Keys | Where-Object { -not $desktopChecks[$_] })
            if ($mismatches.Count) { throw ('The main-thread desktop receipt does not match the launch: ' + ($mismatches -join ', ')) }
            $desktopSamples=@(Get-Content -LiteralPath (Join-Path $runDirectory 'Runtime-Desktop.jsonl') | ForEach-Object { $_ | ConvertFrom-Json })
            $unverifiedSamples=@($desktopSamples | Where-Object {
                $owned=Test-VerificationNonInputDesktopEvidence -Snapshot $_ -ExpectedDesktop $expectedDesktopName -ExpectedProcessId $result.processId -ExpectedMainThreadId $result.foreground.primaryThreadId -ExpectedWindowStation $result.desktop.launchWindowStation
                $_.observationSource -ne 'game-main-thread' -or -not $owned -or
                    ($RequireOtherAppForeground -and ($_.complete -ne $true -or $_.isolated -ne $true -or
                        $_.inputDesktopQuerySucceeded -ne $true -or $_.inputDesktop -ne $result.desktop.before.inputDesktop))
            })
            $result.desktop['remoteInputIdentityUnavailableSamples']=@($desktopSamples | Where-Object { $_.inputDesktopQuerySucceeded -ne $true }).Count
            $result.foreground['requirement']=$(if($RequireOtherAppForeground){'other-app-foreground'}else{'observation-only'})
            if ($RequireNonInputDesktop) {
                $hostSamples=@(Get-Content -LiteralPath (Join-Path $runDirectory 'Runtime-Foreground.jsonl') | ForEach-Object { $_ | ConvertFrom-Json })
                $result.foreground['unknownObservationSamples']=@($hostSamples | Where-Object { $_.foregroundObservationKnown -ne $true }).Count
            }
            $result.desktop['samples']=$desktopSamples.Count
            $result.desktop['unverifiedSamples']=$unverifiedSamples.Count
            if ($desktopSamples.Count -eq 0 -or $unverifiedSamples.Count -gt 0) { throw 'The game desktop history contains missing or unsuccessful acquisition.' }
        }
        catch {
            if ($result.status -ne 'failed') { $result.status='incomplete' }
            if (-not $result.reason.Contains($_.Exception.Message)) { $result.reason+=' Foreground observation failed: ' + $_.Exception.Message }
        }
    }
    if ($null -ne $backgroundLease -and $gameStopped) {
        try { $backgroundLease.Dispose(); $result.foreground.released=$true; $result.desktop.released=$true }
        catch { $result.status='failed'; $result.reason+=" Process handle cleanup failed: $($_.Exception.Message)" }
    }
    if (-not $StartupOnly -and -not $ValidateOnly -and $null -ne $process) {
        try {
            $assemblyReceipt=Read-SharedText (Join-Path $runDirectory 'Runtime-Assembly.json') | ConvertFrom-Json
            $result['loadedUb']=$assemblyReceipt
            $loaded=@($assemblyReceipt.assemblies)
            if ($assemblyReceipt.observationSource -ne 'game-main-thread' -or $assemblyReceipt.processId -ne $result.processId -or
                $loaded.Count -ne 1 -or $assemblyReceipt.matches -ne $true -or
                $assemblyReceipt.originLocation -ne $result.expectedUb.location -or $assemblyReceipt.originSha256 -ne $ExpectedUbSha256 -or
                $assemblyReceipt.modEntryAssemblyMatches -ne $true -or $assemblyReceipt.managerSha256 -ne $result.hashes['UnityModManager'] -or
                $loaded[0].location -notin @($result.expectedUb.location,$assemblyReceipt.expectedCacheLocation) -or
                $loaded[0].sha256 -ne $ExpectedUbSha256 -or
                $loaded[0].moduleVersionId -ne $result.expectedUb.moduleVersionId -or
                [string]::IsNullOrWhiteSpace($loaded[0].fullName)) { throw 'The loaded UB assembly receipt does not match the expected build.' }
            if ($requirePrivateDesktop -and $assemblyReceipt.nativeThreadId -ne $result.foreground.primaryThreadId) { throw 'The loaded UB assembly receipt is not from the game main thread.' }
        } catch {
            if ($result.status -ne 'failed') { $result.status='incomplete' }
            $result.reason+=' Loaded assembly observation failed: ' + $_.Exception.Message
        }
    }
    if ($RequireNativeActionProof -and $result.status -eq 'success') {
        try {
            $samples=@(Get-Content -LiteralPath (Join-Path $runDirectory 'Runtime-Execution.jsonl') | ForEach-Object { $_ | ConvertFrom-Json })
            $proofCase=Read-SharedText ([Environment]::GetEnvironmentVariable('UB_GAME_TEST_CASE_PATH','Process')) | ConvertFrom-Json
            $verifyFocusLoss=$false
            if ('verifyFocusLoss' -in $proofCase.operation.PSObject.Properties.Name) {
                if ($proofCase.operation.verifyFocusLoss -isnot [bool]) { throw 'verifyFocusLoss must be a Boolean.' }
                $verifyFocusLoss=$proofCase.operation.verifyFocusLoss
            }
            $action=@($samples | Where-Object { $_.processId -eq $result.processId -and $_.eventName -eq 'operation' -and $_.phase -eq 'action' })
            $end=@($samples | Where-Object { $_.processId -eq $result.processId -and $_.eventName -eq 'operation' -and $_.phase -eq 'action-completed' })
            if ($action.Count -ne 1 -or $end.Count -ne 1) { throw 'The native action interval has no unique main-thread observations.' }
            $actionIndex=[Array]::IndexOf($samples,$action[0])
            $endIndex=[Array]::IndexOf($samples,$end[0])
            if ($endIndex -le $actionIndex) { throw 'The native action observations are out of order.' }
            $interval=@($samples[$actionIndex..$endIndex] | Where-Object { $_.processId -eq $result.processId })
            $actionUtc=[datetime]$action[0].utc
            $endUtc=[datetime]$end[0].utc
            if ($action[0].screenWidth -le 0 -or $action[0].screenHeight -le 0 -or
                $end[0].screenWidth -ne $action[0].screenWidth -or $end[0].screenHeight -ne $action[0].screenHeight) {
                throw 'The native action has no stable, positive main-thread Screen dimensions.'
            }
            $actionDesktops=@($desktopSamples | Where-Object {
                ([datetime]$_.capturedUtc) -ge $actionUtc -and ([datetime]$_.capturedUtc) -le $endUtc.AddMilliseconds(250)
            })
            $unmapped=@($actionDesktops | Where-Object {
                @($_.ownedWindows | Where-Object { $_.processId -eq $result.processId -and $_.windowHandle -ne 0 -and
                    $_.nativeThreadId -eq $result.foreground.primaryThreadId -and $_.desktopQuerySucceeded -eq $true -and
                    $_.desktop -eq $expectedDesktopName -and $_.inputQuery.succeeded -eq $true -and
                    $_.inputQuery.rawValue -eq 0 -and $_.visible -eq $true -and $_.clientRectQuerySucceeded -eq $true -and
                    $_.clientWidth -eq $action[0].screenWidth -and $_.clientHeight -eq $action[0].screenHeight }).Count -ne 1
            })
            $proof=[ordered]@{
                actionObserved=$true; startFrame=$action[0].frame; endFrame=$end[0].frame
                framesAdvanced=($end[0].frame -gt $action[0].frame)
                remainedUnfocused=(@($interval | Where-Object { $_.focused -isnot [bool] -or $_.focused }).Count -eq 0)
                backgroundEnabled=($action[0].runInBackground -and $end[0].runInBackground)
                batchMode=($action[0].batchMode -is [bool] -and $action[0].batchMode -and $end[0].batchMode -is [bool] -and $end[0].batchMode)
                graphicsDeviceAvailable=($action[0].graphicsDeviceAvailable -is [bool] -and $action[0].graphicsDeviceAvailable -and $end[0].graphicsDeviceAvailable -is [bool] -and $end[0].graphicsDeviceAvailable)
                graphicsDeviceType=$action[0].graphicsDeviceType; graphicsDeviceName=$action[0].graphicsDeviceName
                samples=$interval.Count; hostInputUsed=$false; uiAcceptanceVerified=$false
                desktopSamples=$actionDesktops.Count; ownedRenderWindowsMapped=($actionDesktops.Count -gt 0 -and $unmapped.Count -eq 0)
                renderWidth=$action[0].screenWidth; renderHeight=$action[0].screenHeight
                unityFocusLossRequested=$verifyFocusLoss; unityFocusTransitionVerified=$false
            }
            if ($verifyFocusLoss -and $proof.remainedUnfocused -and $proof.framesAdvanced) {
                $proof.unityFocusTransitionVerified=(@($samples | Where-Object { $_.processId -eq $result.processId -and $_.frame -lt $action[0].frame -and $_.focused -is [bool] -and $_.focused }).Count -gt 0)
            }
            $result['backgroundActionProof']=$proof
            if (-not $proof.framesAdvanced -or -not $proof.backgroundEnabled) { throw 'The native action did not demonstrate background frame progression.' }
            if (-not $proof.graphicsDeviceAvailable) { throw 'The native action has no active graphics device.' }
            if (-not $proof.ownedRenderWindowsMapped) { throw 'The native action has no verified game PID/window/thread/desktop correspondence.' }
            if ($verifyFocusLoss -and -not $proof.remainedUnfocused) { throw 'The requested native action did not remain unfocused.' }
            if ($verifyFocusLoss -and -not $proof.unityFocusTransitionVerified) { throw 'The requested native action did not demonstrate an actual Unity focus transition.' }
        } catch { $result.status='incomplete'; $result.reason+=' Background proof unavailable: ' + $_.Exception.Message }
    }
    if ($gameStopped) {
        if ($null -ne $nativeUserFilesBefore) {
            try {
                $nativeUserFilesAfter = @(Get-VerificationNativeUserFile $nativePreferencesDirectory)
                Write-Json (Join-Path $runDirectory 'Native-OriginalFiles-After.json') $nativeUserFilesAfter
                if (($nativeUserFilesBefore | ConvertTo-Json -Depth 8 -Compress) -cne
                    ($nativeUserFilesAfter | ConvertTo-Json -Depth 8 -Compress)) {
                    throw 'Original native preferences, saves or characters changed. No automatic overwrite was attempted.'
                }
                $result['originalNativeFilesUnchanged'] = $true
                if ($null -ne $process) {
                    $isolation = Read-SharedText (Join-Path $runDirectory 'Native-UserData.json') | ConvertFrom-Json
                    if (!$isolation.isolated -or $isolation.processId -ne $result.processId -or
                        $isolation.originalDirectory -ne $nativePreferencesDirectory -or
                        $isolation.isolatedDirectory -ne $nativeUserDataDirectory) {
                        throw 'The game did not prove process-lifetime native user data isolation.'
                    }
                    $result['nativeUserDataIsolation'] = $isolation
                }
            }
            catch {
                $result.status = 'failed'
                $result.reason += ' Native user data protection failed: ' + $_.Exception.Message
            }
        }
        $settingsCleanupErrors=@()
        foreach ($backup in $settingsBackups) {
            try {
                if ($backup.Exists) {
                    [IO.File]::WriteAllBytes($backup.Path, $backup.Bytes)
                    $restored = [IO.File]::ReadAllBytes($backup.Path)
                    if ([Convert]::ToBase64String($restored) -ne [Convert]::ToBase64String($backup.Bytes)) {
                        throw "Byte-for-byte settings restoration failed: $($backup.Path)"
                    }
                    [IO.File]::SetLastWriteTimeUtc($backup.Path, $backup.LastWriteTimeUtc)
                    if ([IO.File]::GetLastWriteTimeUtc($backup.Path) -ne $backup.LastWriteTimeUtc) {
                        throw "Settings modification-time restoration failed: $($backup.Path)"
                    }
                }
                elseif (Test-Path -LiteralPath $backup.Path) {
                    Remove-Item -LiteralPath $backup.Path -Force
                }
            } catch {
                $settingsCleanupErrors += "$($backup.Path): $($_.Exception.Message)"
            }
        }
        $result.settingsRestored=($settingsCleanupErrors.Count -eq 0)
        if ($settingsCleanupErrors.Count) {
            $result.status='failed'
            $result['settingsCleanupErrors']=$settingsCleanupErrors
            $result.reason += ' Settings cleanup failed: ' + ($settingsCleanupErrors -join '; ')
        }
        try {
            if ($null -ne $nativeDisplayBackup) {
                $result['displayRestoration']=Restore-NativeDisplaySettings $nativeDisplayBackup
                $result.displaySettingsRestored=$result.displayRestoration.succeeded
            } else {
                $result.displaySettingsRestored=$true
            }
        }
        catch {
            $result.status='failed'
            $result.reason += " Display settings cleanup failed: $($_.Exception.Message)"
        }
        try {
            if ($probeCreated) { Remove-OwnedDirectory $probeDirectory $modsDirectory }
            $result.probeRemoved = -not $probeCreated -or -not (Test-Path -LiteralPath $probeDirectory)
        }
        catch {
            $result.status = 'failed'
            $result.reason += " Probe cleanup failed: $($_.Exception.Message)"
        }
    }
    else {
        $result.reason += " Settings and the temporary mod were retained for recovery after the game exits: $backupDirectory"
    }
    try { Remove-OwnedDirectory $workDirectory $runDirectory }
    catch { $result.status = 'failed'; $result.reason += " Build cleanup failed: $($_.Exception.Message)" }
    $result['completedUtc'] = [datetime]::UtcNow.ToString('O')
    Write-Json (Join-Path $runDirectory 'Result.json') $result
    Write-Information "Status: $($result.status); passed=$($result.passed), failed=$($result.failed), incomplete=$($result.incomplete)" -InformationAction Continue
    Write-Information $result.reason -InformationAction Continue
    Write-Information "Evidence: $runDirectory" -InformationAction Continue
}

if ($failure) { throw $failure }
if ($result.status -eq 'failed') { throw "Runtime verification failed. See $runDirectory" }
if (-not $ValidateOnly -and $result.status -eq 'incomplete') {
    throw "Runtime verification incomplete. See $runDirectory"
}
