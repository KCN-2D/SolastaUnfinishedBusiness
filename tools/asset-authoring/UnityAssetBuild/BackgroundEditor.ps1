[Diagnostics.CodeAnalysis.SuppressMessageAttribute('PSUseSingularNouns','',Justification='Shared helpers name the process and storage collections they return.')]
[Diagnostics.CodeAnalysis.SuppressMessageAttribute('PSUseShouldProcessForStateChangingFunctions','',Justification='Owned background sessions verify identity and always restore their processes.')]
param([string]$Configuration)

function Get-AssetWorkerIdentitySource([string]$SourceSha256) {
    if ($SourceSha256 -cnotmatch '^[a-f0-9]{64}$') { throw 'A lowercase SHA256 is required for the compiled worker identity.' }
    return '[assembly: System.Reflection.AssemblyMetadata("SolastaAssetAuthoring.SourceSha256", "' + $SourceSha256 + '")]' + [Environment]::NewLine
}

function Test-AssetWorkerIdentity($Receipt, [string]$SourceSha256) {
    if (!$Receipt -or !$Receipt.PSObject.Properties['sourceSha256'] -or
        !$Receipt.PSObject.Properties['compiledSourceSha256'] -or $Receipt.sourceSha256 -isnot [string] -or
        $Receipt.compiledSourceSha256 -isnot [string]) { return $false }
    return $Receipt.sourceSha256 -ceq $SourceSha256 -and $Receipt.compiledSourceSha256 -ceq $SourceSha256
}

function Get-AssetOwnedWorkerShutdownRequest($Receipt, $EditorIdentity, [string]$OwnerId,
    [string]$Project, [string]$Desktop, [DateTime]$LaunchedUtc, [DateTime]$ObservedUtc = [DateTime]::UtcNow) {
    if (!$Receipt -or !$EditorIdentity -or [string]::IsNullOrEmpty($OwnerId) -or
        [string]::IsNullOrEmpty($Project) -or [string]::IsNullOrEmpty($Desktop)) { return $null }
    foreach ($name in @('schemaVersion','processId','processStartedUtc','ownerId','projectPath','unityVersion',
        'mainThread','nativeMainThread','desktopQuerySucceeded','desktopReceivesInput','desktop','inputDesktop','updatedUtc')) {
        if (!$Receipt.PSObject.Properties[$name]) { return $null }
    }
    foreach ($name in @('pid','startTimeUtc')) {
        if ($EditorIdentity -is [Collections.IDictionary]) {
            if (!$EditorIdentity.Contains($name)) { return $null }
        }
        elseif (!$EditorIdentity.PSObject.Properties[$name]) { return $null }
    }
    foreach ($name in @('schemaVersion','processId','mainThread','nativeMainThread')) {
        if (($Receipt.$name -isnot [int] -and $Receipt.$name -isnot [long]) -or $Receipt.$name -le 0) { return $null }
    }
    if ($Receipt.schemaVersion -ne 2 -or $Receipt.processId -gt [int]::MaxValue -or
        $Receipt.mainThread -gt [int]::MaxValue -or $Receipt.nativeMainThread -gt [uint32]::MaxValue -or
        $Receipt.processId -ne $EditorIdentity.pid -or
        $Receipt.ownerId -isnot [string] -or $Receipt.ownerId -cne $OwnerId -or
        $Receipt.projectPath -isnot [string] -or ![string]::Equals($Receipt.projectPath,$Project,[StringComparison]::OrdinalIgnoreCase) -or
        $Receipt.unityVersion -isnot [string] -or $Receipt.unityVersion -cne '2019.4.37f1' -or $Receipt.desktopQuerySucceeded -isnot [bool] -or
        !$Receipt.desktopQuerySucceeded -or $Receipt.desktopReceivesInput -isnot [bool] -or $Receipt.desktopReceivesInput -or
        $Receipt.desktop -isnot [string] -or ![string]::Equals($Receipt.desktop,$Desktop,[StringComparison]::OrdinalIgnoreCase) -or
        $Receipt.inputDesktop -isnot [string] -or [string]::IsNullOrEmpty($Receipt.inputDesktop) -or
        [string]::Equals($Receipt.desktop,$Receipt.inputDesktop,[StringComparison]::OrdinalIgnoreCase)) { return $null }
    try {
        $started = ([DateTimeOffset]$Receipt.processStartedUtc).ToUniversalTime()
        $expectedStart = ([DateTimeOffset]$EditorIdentity.startTimeUtc).ToUniversalTime()
        $updated = ([DateTimeOffset]$Receipt.updatedUtc).ToUniversalTime()
        $launched = [DateTimeOffset]$LaunchedUtc.ToUniversalTime()
        $observed = [DateTimeOffset]$ObservedUtc.ToUniversalTime()
        if ([Math]::Abs(($started-$expectedStart).TotalSeconds) -ge 1 -or $expectedStart -lt $launched -or
            $expectedStart -gt $observed -or $updated -lt $launched -or $updated -lt $expectedStart -or
            $updated -gt $observed -or ($observed-$updated).TotalSeconds -ge 10) { return $null }
    }
    catch { return $null }
    # Ownership permits graceful cleanup even when the compiled worker is stale.
    # Source identity remains a separate, mandatory job-readiness condition.
    return [ordered]@{ownerId=$OwnerId;processId=$Receipt.processId;processStartedUtc=$started.ToString('o')}
}

function ConvertTo-AssetWorkerJson($Value, [switch]$Compress) {
    # Windows PowerShell 5 can silently stringify values beyond ConvertTo-Json's depth.
    $pending=[Collections.Generic.Stack[object]]::new()
    $pending.Push([pscustomobject]@{value=$Value;depth=0})
    while($pending.Count){
        $entry=$pending.Pop();$item=$entry.value
        if($null -eq $item){continue}
        $scalar=[Convert]::GetTypeCode($item) -ne [TypeCode]::Object -or
            $item -is [DateTimeOffset] -or $item -is [guid] -or $item -is [uri] -or
            $item -is [System.Numerics.BigInteger] -or $item -is [Management.Automation.SwitchParameter]
        $properties=$false;$dictionary=$false
        $extensions=$item.PSObject.Properties.Match('*',[Management.Automation.PSMemberTypes]::NoteProperty -bor
            [Management.Automation.PSMemberTypes]::AliasProperty -bor [Management.Automation.PSMemberTypes]::ScriptProperty -bor
            [Management.Automation.PSMemberTypes]::CodeProperty)
        if($scalar){$children=@();if(-not $extensions.Count){continue}}
        elseif($item -is [Collections.IDictionary]){$children=$item.GetEnumerator();$dictionary=$true}
        elseif($item -is [Management.Automation.PSCustomObject]){$children=$item.PSObject.Properties;$properties=$true}
        elseif($item -is [Collections.IEnumerable] -and $item -isnot [string]){$children=$item}
        else{$children=$item.PSObject.Properties;$properties=$true}
        if($entry.depth -gt 100){throw [FormatException]::new('Authoring JSON exceeds the supported depth of 100.')}
        foreach($childEntry in $children){
            $child=$childEntry
            if($properties -or $dictionary){$child=$childEntry.Value}
            if($null -ne $child){
                $pending.Push([pscustomobject]@{value=$child;depth=$entry.depth+1})
            }
        }
        if($scalar -or $dictionary -or ($item -is [Collections.IEnumerable] -and -not $properties)){
            foreach($property in $extensions){
                $child=$property.Value
                if($null -ne $child){$pending.Push([pscustomobject]@{value=$child;depth=$entry.depth+1})}
            }
        }
    }
    $Value|ConvertTo-Json -Depth 100 -Compress:$Compress -WarningAction Stop
}

function Write-AssetWorkerJson([string]$Path, $Value) {
    $temporary=$Path+'.writing-'+[guid]::NewGuid().ToString('N')
    $previous=$Path+'.previous-'+[guid]::NewGuid().ToString('N')
    try{
        [IO.File]::WriteAllText($temporary, (ConvertTo-AssetWorkerJson $Value), [Text.UTF8Encoding]::new($false))
        for($attempt=0;;$attempt++){
            try{
                if([IO.File]::Exists($Path)){[IO.File]::Replace($temporary,$Path,$previous)}else{[IO.File]::Move($temporary,$Path)}
                break
            }catch{
                $cause=$_.Exception.GetBaseException()
                $code=$cause.HResult -band 0xffff
                if($cause -isnot [IO.IOException] -or $code -notin @(32,33) -or $attempt -ge 40){
                    throw [IO.IOException]::new("Unable to publish authoring JSON '$Path'.",$cause)
                }
                Start-Sleep -Milliseconds 25
            }
        }
    }finally{foreach($owned in @($temporary,$previous)){if([IO.File]::Exists($owned)){[IO.File]::Delete($owned)}}}
}

function Read-AssetWorkerJson([string]$Path,[switch]$IncludeHash) {
    for($attempt=0;;$attempt++){
        $stream=$null;$copy=$null
        try{
            # Atomic publication replaces the directory entry while an earlier
            # complete snapshot can still be read through its open handle.
            $stream=[IO.File]::Open($Path,[IO.FileMode]::Open,[IO.FileAccess]::Read,
                ([IO.FileShare]::ReadWrite -bor [IO.FileShare]::Delete))
            $copy=[IO.MemoryStream]::new();$stream.CopyTo($copy);$bytes=$copy.ToArray()
            break
        }catch{
            $cause=$_.Exception.GetBaseException();$code=$cause.HResult -band 0xffff
            $publishing=$false
            if($cause -is [IO.FileNotFoundException]){
                $publishing=[IO.File]::Exists($Path)
                $directory=[IO.Path]::GetDirectoryName([IO.Path]::GetFullPath($Path))
                if(-not $publishing -and [IO.Directory]::Exists($directory)){
                    $name=[IO.Path]::GetFileName($Path)
                    $publishing=@([IO.Directory]::EnumerateFiles($directory,($name+'.writing-*'))).Count -gt 0 -or
                        @([IO.Directory]::EnumerateFiles($directory,($name+'.previous-*'))).Count -gt 0
                }
            }
            if($cause -isnot [IO.IOException] -or ($code -notin @(32,33) -and -not $publishing) -or $attempt -ge 40){
                throw [IO.IOException]::new("Unable to read authoring JSON '$Path'.",$cause)
            }
            Start-Sleep -Milliseconds 25
        }finally{if($copy){$copy.Dispose()};if($stream){$stream.Dispose()}}
    }
    $value=[Text.Encoding]::UTF8.GetString($bytes).TrimStart([char]0xFEFF)|ConvertFrom-Json -ErrorAction Stop
    if(-not $IncludeHash){return $value}
    $sha=[Security.Cryptography.SHA256]::Create()
    try{$hash=([BitConverter]::ToString($sha.ComputeHash($bytes))).Replace('-','')}finally{$sha.Dispose()}
    return [pscustomobject]@{value=$value;sha256=$hash}
}

function Get-AssetOwnedProcess($Identity) {
    if (!$Identity) { return $null }
    try { $process = Get-Process -Id $Identity.pid -ErrorAction Stop }
    catch {
        if ($_.FullyQualifiedErrorId.Split(',')[0] -eq 'NoProcessFoundForGivenId' -and
            $_.CategoryInfo.Category -eq [Management.Automation.ErrorCategory]::ObjectNotFound) { return $null }
        throw "The owned process identity cannot be queried: PID $($Identity.pid). $($_.Exception.Message)"
    }
    $path=$process.Path
    if ([string]::IsNullOrEmpty($path)) { throw "The executable path of PID $($Identity.pid) is unavailable; its ownership is unknown." }
    $started=$process.StartTime.ToUniversalTime()
    if ($path -eq $Identity.path -and
        [Math]::Abs(($started - ([DateTime]$Identity.startTimeUtc).ToUniversalTime()).TotalSeconds) -lt 1) { return $process }
    return $null
}

function Get-AssetProjectLock([string]$Project) {
    $path=Join-Path $Project 'Temp/UnityLockfile'
    $stream=$null
    try {
        # Open only an existing native lock. Never create, truncate or write it.
        $stream=[IO.File]::Open($path,[IO.FileMode]::Open,[IO.FileAccess]::Read,[IO.FileShare]::None)
        return [ordered]@{path=$path;state='unlocked';observedUtc=[DateTime]::UtcNow.ToString('O')}
    }
    catch {
        $failure=$_.Exception.GetBaseException()
        if($failure -is [IO.FileNotFoundException] -or $failure -is [IO.DirectoryNotFoundException]) {
            return [ordered]@{path=$path;state='absent';observedUtc=[DateTime]::UtcNow.ToString('O')}
        }
        if($failure -is [IO.IOException]) {
            if(($failure.HResult -band 65535) -in @(32,33)) {
                throw 'The selected project is already open (native UnityLockfile is locked). No CLI request was sent.'
            }
            throw "The native Unity project lock state is unknown. No CLI request was sent. $($failure.Message)"
        }
        throw "The native Unity project lock cannot be read. No CLI request was sent. $($failure.Message)"
    }
    finally { if ($stream) { $stream.Dispose() } }
}

function Find-AssetEditorChild([int]$CliPid, [string]$Editor, [DateTime]$LaunchedUtc) {
    $LaunchedUtc=$LaunchedUtc.ToUniversalTime()
    $children=@(Get-CimInstance Win32_Process -Filter "ParentProcessId = $CliPid AND Name = 'Unity.exe'" -Property ProcessId,ParentProcessId,ExecutablePath,CreationDate)
    $child=$children | Where-Object { $_.ExecutablePath -eq $Editor -and $_.CreationDate.ToUniversalTime() -ge $LaunchedUtc } | Select-Object -First 1
    if ($child) {
        try { $process=Get-Process -Id $child.ProcessId -ErrorAction Stop }
        catch { if ($_.FullyQualifiedErrorId.Split(',')[0] -eq 'NoProcessFoundForGivenId') { return $null }; throw }
        $started=$process.StartTime.ToUniversalTime()
        if($process.Path -ne $Editor -or $started -lt $LaunchedUtc -or
            [Math]::Abs(($started-$child.CreationDate.ToUniversalTime()).TotalSeconds) -ge 1){return $null}
        return [ordered]@{pid=$process.Id;path=$process.Path;startTimeUtc=$started.ToString('O');parentPid=$CliPid}
    }
    return $null
}

function Find-AssetCliChildren([int]$CliPid, [string]$Cli, [DateTime]$LaunchedUtc, [array]$KnownIdentities=@()) {
    $LaunchedUtc=$LaunchedUtc.ToUniversalTime()
    $identities=[Collections.Generic.List[object]]::new()
    foreach($identity in $KnownIdentities){if($identity){$identities.Add($identity)}}
    foreach ($child in @(Get-CimInstance Win32_Process -Filter "ParentProcessId = $CliPid AND Name = 'unity.exe'" -Property ProcessId,ExecutablePath,CreationDate)) {
        if ($child.ExecutablePath -ne $Cli -or $child.CreationDate.ToUniversalTime() -lt $LaunchedUtc) { continue }
        try { $process=Get-Process -Id $child.ProcessId -ErrorAction Stop }
        catch { if ($_.FullyQualifiedErrorId.Split(',')[0] -eq 'NoProcessFoundForGivenId') { continue }; throw }
        $started=$process.StartTime.ToUniversalTime()
        if($process.Path -ne $Cli -or $started -lt $LaunchedUtc -or
            [Math]::Abs(($started-$child.CreationDate.ToUniversalTime()).TotalSeconds) -ge 1){continue}
        $identities.Add([ordered]@{pid=$process.Id;path=$process.Path;startTimeUtc=$started.ToString('O');parentPid=$CliPid})
    }
    # OrderedDictionary keys are not PSObject properties. Use their values and
    # the complete identity so a later companion or reused PID is not lost.
    $identities | Sort-Object { [int]$_.pid },{ [string]$_.path },{ ([DateTime]$_.startTimeUtc).ToUniversalTime().Ticks } -Unique
}

function Protect-AssetBackgroundLog([string]$RunDirectory,[string]$OwnerId,$ReleasedState=$null) {
    $directory=Get-AssetStoragePath $RunDirectory
    $sessions=Split-Path -Parent $directory;$jobs=Split-Path -Parent $sessions
    if($OwnerId -cnotmatch '^[a-f0-9]{32}$' -or (Split-Path -Leaf $directory) -cne $OwnerId -or
        (Split-Path -Leaf $sessions) -cne 'BackgroundSessions' -or (Split-Path -Leaf $jobs) -cne '.asset-authoring-jobs'){
        throw 'Authentication log redaction requires its exact owned authoring session.'
    }
    $context=Get-AssetStorageProject (Split-Path -Parent $jobs)
    if(-not $directory.Equals((Join-Path $context.jobs ('BackgroundSessions/'+$OwnerId)),[StringComparison]::OrdinalIgnoreCase)){throw 'Authentication log redaction escaped its authoring owner.'}
    if($null -eq $ReleasedState){$ReleasedState=Read-AssetWorkerJson (Join-Path $directory 'session.json')}
    foreach($name in @('ownerId','editor','cli','cliChildren','editorReleased','cliReleased','cliChildrenReleased')){
        $present=if($ReleasedState -is [Collections.IDictionary]){$ReleasedState.Contains($name)}else{$null -ne $ReleasedState.PSObject.Properties[$name]}
        if(-not $present){throw 'Authentication log redaction requires a complete release receipt.'}
    }
    if($ReleasedState.ownerId -cne $OwnerId){throw 'Authentication log redaction has a different session owner.'}
    foreach($name in @('editorReleased','cliReleased','cliChildrenReleased')){
        if($ReleasedState.$name -isnot [bool] -or -not $ReleasedState.$name){throw 'Authentication log redaction requires released native processes.'}
    }
    foreach($identity in @($ReleasedState.editor,$ReleasedState.cli)+@($ReleasedState.cliChildren)){
        if($identity -and (Get-AssetOwnedProcess $identity)){throw 'Authentication log redaction cannot change a live native process log.'}
    }
    $encoding=[Text.UTF8Encoding]::new($false,$true)
    $patterns=@(
        '(?im)(?<prefix>^[\t ]*--?accessToken[\t ]*\r?\n[\t ]*)(?<value>[^\r\n]+)',
        '(?i)(?<prefix>--?accessToken(?:[\t ]*=[\t ]*|[\t ]+))(?<value>"[^"\r\n]*"|''[^''\r\n]*''|[^\t \r\n]+)',
        '(?i)(?<prefix>"accessToken"\s*:\s*")(?<value>(?:\\.|[^"\\])*)(?<suffix>")',
        '(?i)(?<prefix>"--?accessToken"\s*,\s*")(?<value>(?:\\.|[^"\\])*)(?<suffix>")'
    )
    $files=[Collections.Generic.List[object]]::new();$total=0
    foreach($name in @('Editor.log','CLI.json','CLI.stderr.txt')){
        $path=Join-Path $directory $name
        if(-not [IO.File]::Exists($path)){continue}
        [void](Get-AssetStoragePath $path)
        for($attempt=0;;$attempt++){
            $stream=$null;$copy=$null
            try{
                $stream=[IO.File]::Open($path,[IO.FileMode]::Open,[IO.FileAccess]::Read,
                    ([IO.FileShare]::ReadWrite -bor [IO.FileShare]::Delete))
                $copy=[IO.MemoryStream]::new();$stream.CopyTo($copy);$content=$encoding.GetString($copy.ToArray());break
            }
            catch{
                $cause=$_.Exception.GetBaseException();$code=$cause.HResult -band 0xffff
                if($cause -isnot [IO.IOException] -or $code -notin @(32,33) -or $attempt -ge 40){throw}
                Start-Sleep -Milliseconds 25
            }finally{if($copy){$copy.Dispose()};if($stream){$stream.Dispose()}}
        }
        $redacted=$content
        $counter=[pscustomobject]@{Redactions=0}
        $replacement=[Text.RegularExpressions.MatchEvaluator]({param($entry)
            $value=$entry.Groups['value'].Value
            if($value -in @('[REDACTED]','"[REDACTED]"',"'[REDACTED]'" ) -or $value.Trim('"',"'") -match '^\*+$'){return $entry.Value}
            $counter.Redactions++
            $masked='[REDACTED]'
            if($value.Length -ge 2 -and $value.Substring(0,1) -in @('"',"'") -and $value.Substring(0,1) -ceq $value.Substring($value.Length-1)){
                $masked=$value.Substring(0,1)+$masked+$value.Substring($value.Length-1)
            }
            return $entry.Groups['prefix'].Value+$masked+$entry.Groups['suffix'].Value
        }.GetNewClosure())
        foreach($pattern in $patterns){$redacted=[regex]::Replace($redacted,$pattern,$replacement)}
        if($redacted -cne $content){
            $temporary=$path+'.redacted-'+[guid]::NewGuid().ToString('N')
            try{
                [IO.File]::WriteAllBytes($temporary,$encoding.GetBytes($redacted))
                # The temporary contains only redacted text. Never create a raw backup.
                for($attempt=0;;$attempt++){
                    try{[IO.File]::Replace($temporary,$path,[Management.Automation.Language.NullString]::Value);break}
                    catch{
                        $cause=$_.Exception.GetBaseException();$code=$cause.HResult -band 0xffff
                        # Windows may report a reader-held rename as access
                        # denied. Retry only this owned atomic replacement;
                        # persistent ACL failures still terminate the operation.
                        if(($cause -isnot [IO.IOException] -and $cause -isnot [UnauthorizedAccessException]) -or $code -notin @(5,32,33)){throw}
                        if($attempt -ge 120){
                            if($code -notin @(32,33)){throw}
                            # An auxiliary process can inherit the released
                            # Editor's append handle without sharing deletion.
                            # Mask only the observed argument byte spans; retain
                            # file length, append offsets and every other byte.
                            $original=$encoding.GetBytes($content);$expected=[byte[]]$original.Clone();$spans=@{}
                            foreach($pattern in $patterns){foreach($match in [regex]::Matches($content,$pattern)){
                                $value=$match.Groups['value'];$start=$value.Index;$length=$value.Length
                                if($value.Value -in @('[REDACTED]','"[REDACTED]"',"'[REDACTED]'" ) -or $value.Value.Trim('"',"'") -match '^\*+$'){continue}
                                if($length -ge 2 -and $value.Value.Substring(0,1) -in @('"',"'") -and
                                    $value.Value.Substring(0,1) -ceq $value.Value.Substring($length-1)){$start++;$length-=2}
                                $offset=$encoding.GetByteCount($content.Substring(0,$start));$bytes=$encoding.GetByteCount($content.Substring($start,$length))
                                if($bytes){$spans[($offset.ToString()+':'+$bytes)]=@{offset=$offset;bytes=$bytes}}
                            }}
                            foreach($span in $spans.Values){for($index=0;$index -lt $span.bytes;$index++){$expected[$span.offset+$index]=42}}
                            $shared=$null
                            try{
                                $shared=[IO.File]::Open($path,[IO.FileMode]::Open,[IO.FileAccess]::ReadWrite,([IO.FileShare]::ReadWrite -bor [IO.FileShare]::Delete))
                                if($shared.Length -lt $original.Length){throw 'The owned log shrank before argument redaction.'}
                                $observed=[byte[]]::new($original.Length);$read=0
                                while($read -lt $observed.Length){$count=$shared.Read($observed,$read,$observed.Length-$read);if(!$count){throw 'The owned log prefix ended early.'};$read+=$count}
                                if(-not[Collections.StructuralComparisons]::StructuralEqualityComparer.Equals($original,$observed)){throw 'The owned log prefix changed before argument redaction.'}
                                foreach($span in $spans.Values){$shared.Position=$span.offset;$masked=[byte[]]::new($span.bytes);for($index=0;$index -lt $masked.Length;$index++){$masked[$index]=42};$shared.Write($masked,0,$masked.Length)}
                                $shared.Flush($true);$shared.Position=0;$read=0
                                while($read -lt $observed.Length){$count=$shared.Read($observed,$read,$observed.Length-$read);if(!$count){throw 'The redacted log prefix ended early.'};$read+=$count}
                                if(-not[Collections.StructuralComparisons]::StructuralEqualityComparer.Equals($expected,$observed)){throw 'The argument spans or unrelated log bytes changed during redaction.'}
                            }finally{if($shared){$shared.Dispose()}}
                            break
                        }
                        Start-Sleep -Milliseconds 25
                    }
                }
            }finally{if([IO.File]::Exists($temporary)){[IO.File]::Delete($temporary)}}
        }
        $total+=$counter.Redactions
        $files.Add([ordered]@{path=$path;redactedArgumentValues=$counter.Redactions})
    }
    return [ordered]@{completed=$true;argumentKinds=@('accessToken');redactedArgumentValues=$total;files=@($files.ToArray())}
}

function Invoke-AssetBackgroundHost([string]$ConfigPath) {
    $ErrorActionPreference = 'Stop'
    $cfg = Read-AssetWorkerJson $ConfigPath
    . (Join-Path $cfg.repoRoot 'tools/runtime-verification/WindowsDesktop.ps1')
    $desktop = Get-VerificationDesktop
    $statePath = Join-Path $cfg.run 'session.json'
    $state = [ordered]@{status='starting';ownerId=$cfg.ownerId;startedUtc=[DateTime]::UtcNow.ToString('O');desktop=$cfg.desktop;
        wrapperPid=$PID;wrapperDesktop=$desktop;worker=$null;shutdownWorker=$null;shutdownRequest=$null;editor=$null;cli=$null;editorReleased=$false;cliReleased=$false;cliChildren=@();cliChildrenReleased=$false;forcedExit=$false;
        shutdownRequestedUtc=$null;shutdownExitObservedUtc=$null;shutdownForcedUtc=$null;editorExitCode=$null}
    $cli = $null
    try {
        # A console host can own no windows. Its desktop/input queries still
        # establish isolation independently of the empty window enumeration.
        if (!$desktop.currentDesktopQuerySucceeded -or !$desktop.inputDesktopQuerySucceeded -or
            !$desktop.runnerInputQuery.succeeded -or $desktop.runnerInputQuery.bytesNeeded -ne 4 -or
            $desktop.runnerInputQuery.rawValue -ne 0 -or $desktop.runnerDesktop -ne $cfg.desktop -or
            $desktop.runnerDesktop -eq $desktop.inputDesktop) { throw 'The background host is not on the owned non-input desktop.' }
        $extraArgs = '-noUpm -ubAuthoringOwner ' + $cfg.ownerId + ' -logFile "' + (Join-Path $cfg.run 'Editor.log') + '"'
        $start = [Diagnostics.ProcessStartInfo]::new()
        $start.FileName=$cfg.cli; $start.WorkingDirectory=$cfg.project; $start.UseShellExecute=$false; $start.CreateNoWindow=$true
        $start.RedirectStandardOutput=$true; $start.RedirectStandardError=$true
        $start.StandardOutputEncoding=[Text.Encoding]::UTF8; $start.StandardErrorEncoding=[Text.Encoding]::UTF8
        foreach ($arg in @('open',$cfg.project,'--editor-version','2019.4.37f1','--editor-path',$cfg.editor,'--json','--args',$extraArgs)) {
            $start.ArgumentList.Add($arg)
        }
        [void]$start.Environment.Remove('ELECTRON_RUN_AS_NODE')
        $launchedUtc=[DateTime]::UtcNow
        $cli=[Diagnostics.Process]::Start($start)
        $output=$cli.StandardOutput.ReadToEndAsync(); $errors=$cli.StandardError.ReadToEndAsync()
        $state.cli=[ordered]@{pid=$cli.Id;path=$cfg.cli;startTimeUtc=$cli.StartTime.ToUniversalTime().ToString('O');waitRequested=$false;batchMode=$false}
        Write-AssetWorkerJson $statePath $state
        if (!$cli.WaitForExit(20000)) { throw 'The Unity CLI did not return a launch receipt within 20 seconds.' }
        [IO.File]::WriteAllText((Join-Path $cfg.run 'CLI.json'),$output.Result,[Text.UTF8Encoding]::new($false))
        [IO.File]::WriteAllText((Join-Path $cfg.run 'CLI.stderr.txt'),$errors.Result,[Text.UTF8Encoding]::new($false))
        $state.cli.exitCode=$cli.ExitCode
        $state.cliChildren=@(Find-AssetCliChildren $cli.Id $cfg.cli $launchedUtc)
        if ($cli.ExitCode -ne 0) { throw 'The Unity CLI rejected the owned project launch. Inspect CLI.json.' }
        $launchReceipt=$output.Result | ConvertFrom-Json
        if (!$launchReceipt.success -or $launchReceipt.data.editorPath -ne $cfg.editor -or $launchReceipt.data.projectPath -ne $cfg.project) {
            throw 'The Unity CLI launch receipt identifies a different project or Editor.'
        }
        $deadline=[DateTime]::UtcNow.AddSeconds($cfg.timeoutSeconds)
        $firstUpdate=$null
        while ([DateTime]::UtcNow -lt $deadline) {
            if (!(Get-AssetOwnedProcess $cfg.parent)) { throw 'The authoring caller ended before its Editor became ready.' }
            if (Test-Path -LiteralPath (Join-Path $cfg.run 'release.request')) { throw 'The authoring caller cancelled before its Editor became ready.' }
            # Query only identity fields, never a process command line: Hub may
            # pass existing credentials internally to the Editor.
            if (!$state.editor) {
                $state.editor=Find-AssetEditorChild $cli.Id $cfg.editor $launchedUtc
            }
            $readyPath=Join-Path $cfg.project '.asset-authoring-jobs/worker.json'
            if ($state.editor -and (Test-Path -LiteralPath $readyPath)) {
                try { $ready=Read-AssetWorkerJson $readyPath }
                catch { Start-Sleep -Milliseconds 250; continue }
                $shutdown = Get-AssetOwnedWorkerShutdownRequest $ready $state.editor $cfg.ownerId $cfg.project $cfg.desktop $launchedUtc
                if ($null -ne $shutdown) {
                    $state.shutdownWorker=$ready
                    $state.shutdownRequest=$shutdown
                    if (Test-AssetWorkerIdentity $ready $cfg.sourceSha256) {
                        if ($firstUpdate -and $firstUpdate -ne $ready.updatedUtc) { $state.worker=$ready; break }
                        $firstUpdate=$ready.updatedUtc
                    }
                }
            }
            if ($state.editor -and !(Get-AssetOwnedProcess $state.editor)) { throw 'The owned Editor ended before its worker became ready.' }
            Write-AssetWorkerJson $statePath $state
            Start-Sleep -Milliseconds 250
        }
        if (!$state.worker) { throw 'The owned Editor did not establish an isolated main-thread worker before timeout.' }
        $state.status='ready'; Write-AssetWorkerJson $statePath $state
        while (!(Test-Path -LiteralPath (Join-Path $cfg.run 'release.request'))) {
            if (!(Get-AssetOwnedProcess $cfg.parent)) { throw 'The authoring caller ended before releasing its owned Editor.' }
            if (!(Get-AssetOwnedProcess $state.editor)) { throw 'The owned Editor ended before release.' }
            Start-Sleep -Milliseconds 250
        }
        $state.status='complete'
    }
    catch { $state.status='failed'; $state.error=$_.Exception.Message }
    finally {
        # A timed-out launcher can spawn the Editor later. Stop the exact CLI
        # we created before looking for its final set of child processes.
        if ($cli -and !$cli.HasExited) {
            $ownedCli=Get-AssetOwnedProcess $state.cli
            if (!$ownedCli) { throw 'The running CLI ownership could not be verified for cleanup.' }
            $ownedCli.Kill()
            if (!$ownedCli.WaitForExit(10000)) { throw 'The owned CLI did not exit during cleanup.' }
            $state.cliTerminatedAfterFailure=$true
        }
        $state.cliReleased=(!$cli -or $cli.HasExited)
        if (!$state.editor -and $cli) { $state.editor=Find-AssetEditorChild $cli.Id $cfg.editor $launchedUtc }
        $owned=Get-AssetOwnedProcess $state.editor
        if ($owned) {
            if ($state.shutdownRequest) {
                Write-AssetWorkerJson (Join-Path $cfg.project '.asset-authoring-jobs/shutdown-request.json') $state.shutdownRequest
                $state.shutdownRequestedUtc=[DateTime]::UtcNow.ToString('O')
                Write-AssetWorkerJson $statePath $state
            }
            if (!$owned.WaitForExit(30000)) {
                $state.shutdownForcedUtc=[DateTime]::UtcNow.ToString('O');$state.forcedExit=$true
                $owned.Kill();[void]$owned.WaitForExit(10000)
            }
            if($owned.HasExited){$state.shutdownExitObservedUtc=[DateTime]::UtcNow.ToString('O');$state.editorExitCode=$owned.ExitCode}
        }
        $state.editorReleased=!(Get-AssetOwnedProcess $state.editor)
        # Unity CLI can leave a per-launch companion after its Editor has exited.
        # Release only same-executable children captured from our exact launcher.
        if ($cli) {
            $state.cliChildren=@(Find-AssetCliChildren $cli.Id $cfg.cli $launchedUtc $state.cliChildren)
            foreach ($identity in $state.cliChildren) {
                $companion=Get-AssetOwnedProcess $identity
                if ($companion -and !$companion.WaitForExit(3000)) { $companion.Kill(); if (!$companion.WaitForExit(10000)) { throw 'The owned CLI companion did not exit during cleanup.' } }
            }
        }
        $state.cliChildrenReleased=@($state.cliChildren | Where-Object { Get-AssetOwnedProcess $_ }).Count -eq 0
        if($state.editorReleased -and $state.cliReleased -and $state.cliChildrenReleased){
            try{$state.logSanitization=Protect-AssetBackgroundLog $cfg.run $cfg.ownerId $state}
            catch{$state.status='failed';if(-not $state.Contains('error') -or -not $state.error){$state.error='Owned authoring authentication log redaction failed.'};$state.logSanitization=@{completed=$false;errorType=$_.Exception.GetType().FullName}}
        }
        $state.finishedUtc=[DateTime]::UtcNow.ToString('O')
        Write-AssetWorkerJson $statePath $state
        if ($cli) { $cli.Dispose() }
    }
}

function Start-AssetBackgroundEditor([string]$Project, [string]$Editor, [string]$Cli, [string]$SourceSha256, [int]$TimeoutSeconds) {
    if ($PSVersionTable.PSEdition -ne 'Core' -or $PSVersionTable.PSVersion.Major -lt 7) { throw 'Background Editor startup requires PowerShell 7 (pwsh). Existing GUI and batch modes are unchanged.' }
    if (!(Test-Path -LiteralPath $Cli -PathType Leaf)) { throw 'Unity CLI is missing. Supply -UnityCliPath; this tool does not install it.' }
    $storageOperation=Enter-AssetStorageOperation $Project;$session=$null
    try {
    $lockObservation=Get-AssetProjectLock $Project
    $existing=Join-Path $Project '.asset-authoring-jobs/worker.json'
    if (Test-Path -LiteralPath $existing) {
        $ready=Read-AssetWorkerJson $existing
        $identity=[pscustomobject]@{pid=$ready.processId;path=$Editor;startTimeUtc=$ready.processStartedUtc}
        if (Get-AssetOwnedProcess $identity) { throw 'The selected project already has a running Editor. Reuse its worker without -StartBackgroundEditor.' }
    }
    $repo=[IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..\..\..'))
    . (Join-Path $repo 'tools/runtime-verification/WindowsDesktop.ps1')
    $owner=[guid]::NewGuid().ToString('N')
    $run=Join-Path $Project ('.asset-authoring-jobs/BackgroundSessions/'+$owner)
    [IO.Directory]::CreateDirectory($run) | Out-Null
    $parent=Get-Process -Id $PID
    $cfg=[ordered]@{repoRoot=$repo;run=$run;ownerId=$owner;desktop=('UBGameTest_'+[guid]::NewGuid().ToString('N'));
        project=$Project;editor=$Editor;cli=$Cli;sourceSha256=$SourceSha256;timeoutSeconds=$TimeoutSeconds;projectLockBefore=$lockObservation;
        parent=[ordered]@{pid=$PID;path=$parent.Path;startTimeUtc=$parent.StartTime.ToUniversalTime().ToString('O')}}
    $config=Join-Path $run 'configuration.json'; Write-AssetWorkerJson $config $cfg
    $session=[pscustomobject]@{RunDirectory=$run;OwnerId=$owner;Lease=$null;Ready=$null;ForegroundBefore=(Get-VerificationForeground);ForegroundAfter=$null;StorageOperation=$storageOperation}
    $returnedReady=$false;$startupError=$null
    try {
        $hostScript=(Get-Command Invoke-AssetBackgroundHost).ScriptBlock.File
        $session.Lease=Start-VerificationBackgroundProcess -FilePath $parent.Path -WorkingDirectory $repo -DesktopName $cfg.desktop -ArgumentList @('-NoProfile','-File',$hostScript,'-Configuration',$config)
        $deadline=[DateTime]::UtcNow.AddSeconds($TimeoutSeconds+25)
        while ([DateTime]::UtcNow -lt $deadline -and !$session.Lease.Process.HasExited) {
            $path=Join-Path $run 'session.json'
            if (Test-Path -LiteralPath $path) {
                $state=Read-AssetWorkerJson $path
                if ($state.status -eq 'ready') { $session.Ready=$state; $returnedReady=$true; return $session }
                if ($state.status -eq 'failed') { throw "Background Editor startup failed. Inspect $path" }
            }
            Start-Sleep -Milliseconds 250
        }
        throw "Background Editor startup did not complete. Inspect $run"
    }
    catch { $startupError=$_; throw }
    finally {
        if (!$returnedReady) {
            try { Stop-AssetBackgroundEditor $session -AllowFailedSession:($null -ne $startupError) }
            catch {
                if (!$startupError) { throw }
                $failure=[AggregateException]::new(
                    "Background Editor startup failed: $($startupError.Exception.Message) Cleanup also failed: $($_.Exception.Message)",
                    [Exception[]]@($startupError.Exception,$_.Exception))
                $failure.Data['StartupErrorRecord']=$startupError
                $failure.Data['CleanupErrorRecord']=$_
                throw $failure
            }
        }
    }
    }catch{if(-not $session){$storageOperation.ReleaseMutex();$storageOperation.Dispose()};throw}
}

function Stop-AssetBackgroundEditor($Session, [switch]$AllowFailedSession) {
    try {
    if (!$Session -or !$Session.Lease) { return }
    [IO.File]::WriteAllText((Join-Path $Session.RunDirectory 'release.request'),'release owned authoring worker')
    if (!$Session.Lease.Process.WaitForExit(60000)) {
        $path=Join-Path $Session.RunDirectory 'session.json'
        if (Test-Path -LiteralPath $path) {
            $state=Read-AssetWorkerJson $path
            $cfg=Read-AssetWorkerJson (Join-Path $Session.RunDirectory 'configuration.json')
            $ownedCli=Get-AssetOwnedProcess $state.cli
            if ($ownedCli) { $ownedCli.Kill(); [void]$ownedCli.WaitForExit(10000) }
            if (!$state.editor -and $state.cli) { $state.editor=Find-AssetEditorChild $state.cli.pid $cfg.editor ([DateTime]$state.cli.startTimeUtc) }
            $owned=Get-AssetOwnedProcess $state.editor
            if ($owned) {
                $state.shutdownForcedUtc=[DateTime]::UtcNow.ToString('O');$state.forcedExit=$true
                $owned.Kill();[void]$owned.WaitForExit(10000)
                if($owned.HasExited){$state.shutdownExitObservedUtc=[DateTime]::UtcNow.ToString('O');$state.editorExitCode=$owned.ExitCode}
            }
            if($state.cli){$state.cliChildren=@(Find-AssetCliChildren $state.cli.pid $state.cli.path ([DateTime]$state.cli.startTimeUtc) $state.cliChildren)}
            foreach ($identity in $state.cliChildren) { $companion=Get-AssetOwnedProcess $identity; if ($companion) { $companion.Kill();[void]$companion.WaitForExit(10000) } }
            $state.editorReleased=!(Get-AssetOwnedProcess $state.editor)
            $state.cliReleased=!(Get-AssetOwnedProcess $state.cli)
            $state.cliChildrenReleased=@($state.cliChildren | Where-Object { Get-AssetOwnedProcess $_ }).Count -eq 0
            if($state.editorReleased -and $state.cliReleased -and $state.cliChildrenReleased){
                try{$state.logSanitization=Protect-AssetBackgroundLog $Session.RunDirectory $Session.OwnerId $state}
                catch{$state.error='Owned authoring authentication log redaction failed.';$state.logSanitization=@{completed=$false;errorType=$_.Exception.GetType().FullName}}
            }
            $state.forcedExit=$true;$state.status='failed';$state.finishedUtc=[DateTime]::UtcNow.ToString('O')
            Write-AssetWorkerJson $path $state
        }
        $Session.Lease.Process.Kill(); [void]$Session.Lease.Process.WaitForExit(10000)
        $Session.Lease.Dispose()
        throw "The background host required forced cleanup. Inspect $($Session.RunDirectory)"
    }
    $Session.ForegroundAfter=[UBVerification.DesktopReader]::ReadForeground()
    Write-AssetWorkerJson (Join-Path $Session.RunDirectory 'foreground.json') ([ordered]@{before=$Session.ForegroundBefore;after=$Session.ForegroundAfter})
    $Session.Lease.Dispose()
    $state=Read-AssetWorkerJson (Join-Path $Session.RunDirectory 'session.json')
    if (!$state.editorReleased -or !$state.cliReleased -or !$state.cliChildrenReleased -or $state.forcedExit) { throw "Background Editor did not finish a normal owned shutdown. Inspect $($Session.RunDirectory)" }
    if ($state.status -ne 'complete' -and !($AllowFailedSession -and $state.status -eq 'failed')) { throw "Background Editor session did not complete. Inspect $($Session.RunDirectory)" }
    }finally{if($Session -and $Session.PSObject.Properties['StorageOperation'] -and $Session.StorageOperation){$Session.StorageOperation.ReleaseMutex();$Session.StorageOperation.Dispose();$Session.StorageOperation=$null}}
}

function Get-AssetStoragePath([string]$Path,[switch]$ReadOnlyReference,[Collections.Generic.HashSet[string]]$CheckedAncestors) {
    $full=[IO.Path]::GetFullPath($Path).TrimEnd('\','/')
    if ($full.StartsWith('\\') -or $full -notmatch '^[A-Za-z]:\\' -or $full -eq [IO.Path]::GetPathRoot($full).TrimEnd('\')) { throw 'A local non-root storage path is required.' }
    if ($null -ne $CheckedAncestors -and -not $ReadOnlyReference) { throw 'Ancestor reuse is limited to one read-only reference collection.' }
    for ($cursor=$full;$cursor;$cursor=[IO.Path]::GetDirectoryName($cursor)) {
        if ($null -ne $CheckedAncestors -and $CheckedAncestors.Contains($cursor)) { break }
        $exists=[IO.File]::Exists($cursor) -or [IO.Directory]::Exists($cursor)
        if ($exists) {
            if ([IO.File]::GetAttributes($cursor) -band [IO.FileAttributes]::ReparsePoint) { throw "Storage paths cannot contain reparse points: $cursor" }
        }
        if (-not $ReadOnlyReference -and [IO.File]::Exists((Join-Path $cursor 'Solasta.exe'))) { throw 'A game installation is not authoring storage.' }
        if ($exists -and $null -ne $CheckedAncestors) { [void]$CheckedAncestors.Add($cursor) }
    }
    return $full
}
function Enter-AssetStorageOperation([string]$Scope) {
    $path=Get-AssetStoragePath $Scope;$sha=[Security.Cryptography.SHA256]::Create()
    try{$key=([BitConverter]::ToString($sha.ComputeHash([Text.Encoding]::UTF8.GetBytes($path.ToLowerInvariant())))).Replace('-','')}finally{$sha.Dispose()}
    $mutex=[Threading.Mutex]::new($false,('Local\SolastaUBAuthoring_'+$key))
    try{$acquired=$mutex.WaitOne(0)}catch [Threading.AbandonedMutexException]{$acquired=$true}
    if(-not $acquired){$mutex.Dispose();throw 'Another authoring operation owns this storage scope.'}
    return $mutex
}
function Test-AssetStorageWithin([string]$Path,[string]$Parent) {
    return $Path.Equals($Parent,[StringComparison]::OrdinalIgnoreCase) -or $Path.StartsWith($Parent.TrimEnd('\')+'\',[StringComparison]::OrdinalIgnoreCase)
}
function Read-AssetStorageJson([string]$Path,[switch]$ReadOnlyReference) {
    $resolved=Get-AssetStoragePath $Path -ReadOnlyReference:$ReadOnlyReference
    return Read-AssetWorkerJson $resolved -IncludeHash
}
function Get-AssetStorageProject([string]$Project) {
    $projectPath=Get-AssetStoragePath $Project
    $marker=Join-Path $projectPath '.solasta-asset-authoring-project'
    if (-not [IO.File]::Exists($marker) -or [IO.File]::ReadAllText($marker).Trim() -cne 'SolastaUBAssetAuthoring:UnityProject:1') { throw 'The authoring project is unmarked.' }
    $workspace=$null
    for ($cursor=[IO.Path]::GetDirectoryName($projectPath);$cursor;$cursor=[IO.Path]::GetDirectoryName($cursor)) {
        $marker=Join-Path $cursor '.solasta-asset-authoring-workspace'
        if ([IO.File]::Exists($marker)) {
            if ([IO.File]::ReadAllText($marker).Trim() -cne 'SolastaUBAssetAuthoring:UnityWorkspace:1') { throw 'The authoring workspace marker is invalid.' }
            $workspace=$cursor;break
        }
    }
    if (-not $workspace) { throw 'The project has no marked authoring workspace.' }
    return [pscustomobject]@{project=$projectPath;workspace=$workspace;jobs=(Join-Path $projectPath '.asset-authoring-jobs');assets=(Join-Path $projectPath 'Assets')}
}
function Get-AssetStorageReferences([string[]]$ReferencePath) {
    $paths=[Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
    $checkedAncestors=[Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
    $inputs=@(foreach ($path in $ReferencePath) {
        $resolved=Get-AssetStoragePath $path -ReadOnlyReference -CheckedAncestors $checkedAncestors
        $snapshot=Read-AssetStorageJson $resolved -ReadOnlyReference;$data=$snapshot.value
        if ($data.schemaVersion -ne 1 -or $data.paths -isnot [array] -or @($data.PSObject.Properties.Name|Where-Object{$_ -notin @('schemaVersion','paths')}).Count) { throw 'Invalid storage reference manifest.' }
        [void]$paths.Add($resolved)
        foreach ($entry in $data.paths) {
            if ($entry -isnot [string] -or [string]::IsNullOrWhiteSpace($entry)) { throw 'Storage references must be paths.' }
            $item=if ([IO.Path]::IsPathRooted($entry)) { Get-AssetStoragePath $entry -ReadOnlyReference -CheckedAncestors $checkedAncestors } else { Get-AssetStoragePath (Join-Path (Split-Path -Parent $resolved) $entry) -ReadOnlyReference -CheckedAncestors $checkedAncestors }
            [void]$paths.Add($item)
        }
        [ordered]@{path=$resolved;sha256=$snapshot.sha256}
    })
    return [pscustomobject]@{paths=$paths;inputs=$inputs}
}
function Assert-AssetStorageReferences($References) {
    foreach ($entry in $References.inputs) {
        if ((Get-FileHash -LiteralPath (Get-AssetStoragePath $entry.path -ReadOnlyReference) -Algorithm SHA256).Hash -cne $entry.sha256) { throw 'A storage reference manifest changed during cleanup.' }
    }
}
function Write-AssetStorageEvent([string]$Path,$Value) {
    $bytes=[Text.UTF8Encoding]::new($false).GetBytes((ConvertTo-AssetWorkerJson $Value -Compress)+[Environment]::NewLine)
    $stream=[IO.File]::Open($Path,[IO.FileMode]::Append,[IO.FileAccess]::Write,[IO.FileShare]::Read)
    try {$stream.Write($bytes,0,$bytes.Length);$stream.Flush($true)}finally{$stream.Dispose()}
}
function Get-AssetStorageFiles([string[]]$Roots,[string]$Exclude) {
    $files=[Collections.Generic.Dictionary[string,object]]::new([StringComparer]::OrdinalIgnoreCase)
    foreach ($root in $Roots) {
        $path=Get-AssetStoragePath $root
        $items=if ([IO.File]::Exists($path)) {@(Get-Item -LiteralPath $path -Force)} elseif ([IO.Directory]::Exists($path)) {@(Get-ChildItem -LiteralPath $path -Recurse -Force)} else {@()}
        foreach ($item in $items) {
            if ($item.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw 'Authoring output contains a reparse point.' }
            if ($item.PSIsContainer -or $item.FullName -eq $Exclude) { continue }
            $files[$item.FullName]=[pscustomobject][ordered]@{path=$item.FullName;bytes=[long]$item.Length;sha256=(Get-FileHash -LiteralPath $item.FullName -Algorithm SHA256).Hash}
        }
    }
    return @($files.Values|Sort-Object path)
}
function Test-AssetStorageFiles([string[]]$Roots,[string]$Exclude,[array]$Recorded) {
    $current=@(Get-AssetStorageFiles $Roots $Exclude)
    $expected=@($Recorded|Where-Object{$expectedFile=$_;@($Roots|Where-Object{([IO.Directory]::Exists($_)-or [IO.File]::Exists($_))-and(Test-AssetStorageWithin $expectedFile.path $_)}).Count}|Sort-Object path)
    return (ConvertTo-AssetWorkerJson $current -Compress)-ceq(ConvertTo-AssetWorkerJson $expected -Compress)
}
function Get-AssetStorageGeneratedMetadata([string[]]$Roots,[string]$Exclude,[array]$Recorded,[string]$Assets) {
    $current=@(Get-AssetStorageFiles $Roots $Exclude)
    $expected=[Collections.Generic.Dictionary[string,object]]::new([StringComparer]::OrdinalIgnoreCase)
    foreach($row in $Recorded){
        $recordedPath=$row.path
        if(@($Roots|Where-Object{([IO.Directory]::Exists($_)-or[IO.File]::Exists($_))-and(Test-AssetStorageWithin $recordedPath $_)}).Count){$expected[$recordedPath]=$row}
    }
    $seen=[Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
    $generated=[Collections.Generic.List[object]]::new()
    foreach($row in $current){
        [void]$seen.Add($row.path)
        if($expected.ContainsKey($row.path)){
            if($expected[$row.path].sha256 -cne $row.sha256 -or $expected[$row.path].bytes -ne $row.bytes){return $null}
            continue
        }
        # Unity may create import metadata after a launcher records completion.
        # Only a valid GUID sidecar of an already declared asset/directory can
        # extend that record. Added content and changed metadata stay retained.
        if(-not$row.path.EndsWith('.meta',[StringComparison]::Ordinal) -or $row.bytes -gt 65536){return $null}
        $paired=$row.path.Substring(0,$row.path.Length-5)
        if(-not(Test-AssetStorageWithin $paired $Assets)){return $null}
        $declared=$expected.ContainsKey($paired)
        if(-not$declared -and [IO.Directory]::Exists($paired)){
            $declared=@($expected.Keys|Where-Object{Test-AssetStorageWithin $_ $paired}).Count -gt 0
        }
        if(-not$declared){return $null}
        $text=[IO.File]::ReadAllText($row.path)
        if(@([regex]::Matches($text,'(?m)^fileFormatVersion: 2\r?$')).Count -ne 1 -or @([regex]::Matches($text,'(?m)^guid: [a-f0-9]{32}\r?$')).Count -ne 1){return $null}
        $generated.Add($row)
    }
    if(@($expected.Keys|Where-Object{-not$seen.Contains($_)}).Count){return $null}
    return [pscustomobject]@{files=$current;generated=$generated.ToArray()}
}
function Assert-AssetStorageOwner($Data,[string]$Path) {
    $context=Get-AssetStorageProject $Data.project
    if($Data.schemaVersion -ne 1 -or $Data.ownerId -cnotmatch '^[a-f0-9]{32}$' -or $Data.disposableProject -isnot [bool] -or
        $Data.state -cnotin @('running','completed') -or $Data.dependencies -isnot [array] -or $Data.files -isnot [array]){throw 'Unknown job ownership.'}
    $job=Get-AssetStoragePath $Data.jobDirectory;$assets=Get-AssetStoragePath $Data.assetDirectory;$result=Get-AssetStoragePath $Data.resultPath
    if($Data.disposableProject){
        if($context.project -ne (Join-Path $job 'Project') -or $job -eq $context.workspace -or -not(Test-AssetStorageWithin $job $context.workspace) -or
            $Path -ne (Join-Path $context.jobs ('StorageOwners/'+$Data.ownerId+'/storage-owner.json'))){throw 'Invalid disposable project ownership.'}
    }elseif($job -eq $context.jobs -or -not(Test-AssetStorageWithin $job $context.jobs) -or $Path -ne (Join-Path $job 'storage-owner.json')){throw 'Invalid job directory ownership.'}
    if(-not(Test-AssetStorageWithin $assets $context.assets)-or ($assets -eq $context.assets -and -not $Data.disposableProject)-or
        (Test-AssetStorageWithin $assets (Join-Path $context.assets 'Editor')) -or -not(Test-AssetStorageWithin $result $job)){throw 'Invalid generated asset ownership.'}
    foreach($dependency in $Data.dependencies){if($dependency -isnot [string]){throw 'Invalid job dependency.'};[void](Get-AssetStoragePath $dependency -ReadOnlyReference)}
    return $context
}
function Register-AssetAuthoringJob {
    param([Parameter(Mandatory)][string]$Project,[Parameter(Mandatory)][string]$JobDirectory,
        [Parameter(Mandatory)][string]$AssetDirectory,[Parameter(Mandatory)][string]$ResultPath,
        [string[]]$DependencyPath=@(),$Session,[switch]$DisposableProject,[string]$ActivityFile)
    $storageOperation=Enter-AssetStorageOperation $Project
    try{

    $context=Get-AssetStorageProject $Project
    $job=Get-AssetStoragePath $JobDirectory;$assets=Get-AssetStoragePath $AssetDirectory;$result=Get-AssetStoragePath $ResultPath
    if ($DisposableProject) {
        if ($context.project -ne (Join-Path $job 'Project') -or $job -eq $context.workspace -or -not (Test-AssetStorageWithin $job $context.workspace)) { throw 'Disposable project ownership does not match its generated job directory.' }
    } elseif ($job -eq $context.jobs -or -not (Test-AssetStorageWithin $job $context.jobs)) { throw 'The job is outside its authoring project.' }
    if (-not (Test-AssetStorageWithin $assets $context.assets) -or ($assets -eq $context.assets -and -not $DisposableProject) -or
        (Test-AssetStorageWithin $assets (Join-Path $context.assets 'Editor')) -or -not (Test-AssetStorageWithin $result $job)) { throw 'The declared output directories do not belong to this job.' }
    $owner=[guid]::NewGuid().ToString('N')
    $directory=if ($DisposableProject) {Join-Path $context.jobs ('StorageOwners/'+$owner)}else{$job}
    [void][IO.Directory]::CreateDirectory($directory)
    $path=Join-Path $directory 'storage-owner.json'
    if ([IO.File]::Exists($path)) { throw 'This authoring job is already registered.' }
    $process=Get-Process -Id $PID
    $dependencies=@($DependencyPath|ForEach-Object{Get-AssetStoragePath $_ -ReadOnlyReference}|Sort-Object -Unique)
    $data=[ordered]@{schemaVersion=1;ownerId=$owner;project=$context.project;jobDirectory=$job;assetDirectory=$assets;resultPath=$result;
        disposableProject=[bool]$DisposableProject;dependencies=$dependencies;registeredUtc=[DateTime]::UtcNow.ToString('O');completedUtc=$null;state='running';outcome=$null;
        creator=@{pid=$PID;path=$process.Path;startTimeUtc=$process.StartTime.ToUniversalTime().ToString('O')};
        sessionDirectory=$(if($Session){$Session.RunDirectory}else{$null});resultSha256=$null;failure=$null;files=@()}
    [void](Assert-AssetStorageOwner ([pscustomobject]$data) $path)
    if([IO.Directory]::Exists($context.jobs)){
        foreach($other in Get-ChildItem -LiteralPath $context.jobs -Filter storage-owner.json -File -Recurse){
            $claim=Read-AssetWorkerJson $other.FullName
            [void](Assert-AssetStorageOwner $claim $other.FullName)
            if((Test-AssetStorageWithin $assets $claim.assetDirectory)-or(Test-AssetStorageWithin $claim.assetDirectory $assets)-or
                (Test-AssetStorageWithin $job $claim.jobDirectory)-or(Test-AssetStorageWithin $claim.jobDirectory $job)){throw 'Authoring output is already owned by another job.'}
        }
    }
    if ($ActivityFile) {
        $activity = Get-AssetStoragePath $ActivityFile
        [void][IO.Directory]::CreateDirectory((Split-Path -Parent $activity))
        Write-AssetWorkerJson $activity ([ordered]@{schemaVersion=1;directory=$job})
    }
    Write-AssetWorkerJson $path $data
    return [pscustomobject]@{path=$path;ownerId=$owner;project=$context.project}

    }finally{$storageOperation.ReleaseMutex();$storageOperation.Dispose()}
}
function Complete-AssetAuthoringJob {
    param([Parameter(Mandatory)]$Ownership,[bool]$Succeeded=$false,[string]$Failure)
    $storageOperation=Enter-AssetStorageOperation $Ownership.project
    try{

    $path=Get-AssetStoragePath $Ownership.path
    $data=Read-AssetWorkerJson $path
    if ($data.schemaVersion -ne 1 -or $data.ownerId -cne $Ownership.ownerId -or $data.state -cne 'running') { throw 'Authoring ownership does not match its completion.' }
    $context=Assert-AssetStorageOwner $data $path
    if ($data.sessionDirectory) {
        $sessionDirectory=Get-AssetStoragePath $data.sessionDirectory
        if(-not(Test-AssetStorageWithin $sessionDirectory (Join-Path $context.jobs 'BackgroundSessions'))){throw 'The session is outside the authoring project.'}
        $sessionPath=Join-Path $sessionDirectory 'session.json'
        $session=Read-AssetWorkerJson $sessionPath
        foreach ($identity in @(Get-AssetStorageSessionIdentity $session)) {
            if ($identity -and (Get-AssetOwnedProcess $identity)) { throw 'The authoring session still owns a live process.' }
        }
        if (-not(Test-AssetStorageSessionRelease $session)) { throw 'The authoring session has not verified process release.' }
    }
    $data.files=@(Get-AssetStorageFiles @($data.jobDirectory,$data.assetDirectory,($data.assetDirectory+'.meta')) $path)
    $data.resultSha256=if ([IO.File]::Exists($data.resultPath)) {(Get-FileHash -LiteralPath $data.resultPath -Algorithm SHA256).Hash}else{$null}
    $data.state='completed';$data.outcome=if($Succeeded){'passed'}else{'failed'};$data.failure=$Failure;$data.completedUtc=[DateTime]::UtcNow.ToString('O')
    Write-AssetWorkerJson $path $data

    }finally{$storageOperation.ReleaseMutex();$storageOperation.Dispose()}
}
function Select-AssetStorageUnits {
    param([array]$Units,$References,[int]$KeepLatest=2,[double]$MaxAgeDays=0,[long]$MaxRetainedBytes=0,[long]$FixedRetainedBytes=0)
    $reasons=@{};$owners=[Collections.Generic.Dictionary[string,object]]::new([StringComparer]::OrdinalIgnoreCase)
    $referencePaths=[Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
    $referenceAncestors=[Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
    foreach($reference in $References.paths){
        [void]$referencePaths.Add($reference.TrimEnd('\'))
        for($cursor=$reference;$cursor;$cursor=[IO.Path]::GetDirectoryName($cursor)){
            [void]$referenceAncestors.Add($cursor.TrimEnd('\'))
        }
    }
    foreach ($unit in $Units) {
        $unit.completedUtc=if($unit.completedUtc){([DateTimeOffset]$unit.completedUtc).UtcDateTime}
            else{[DateTime]::SpecifyKind([DateTime]::MinValue,[DateTimeKind]::Utc)}
        foreach ($root in $unit.roots) {$owners[$root]=$unit}
        if ($unit.hardReason) {$reasons[$unit.path]=$unit.hardReason}
        foreach($root in $unit.roots){
            $referenced=$referenceAncestors.Contains($root.TrimEnd('\'))
            for($cursor=$root;-not $referenced -and $cursor;$cursor=[IO.Path]::GetDirectoryName($cursor)){
                $referenced=$referencePaths.Contains($cursor.TrimEnd('\'))
            }
            if($referenced){$reasons[$unit.path]='explicit-reference';break}
        }
    }
    foreach ($group in @($Units|Where-Object{-not $_.PSObject.Properties['kind'] -or $_.kind -ne 'session'}|Group-Object {if($_.PSObject.Properties['kind']){$_.kind}else{'output'}})) {
        foreach ($unit in @($group.Group|Sort-Object completedUtc -Descending|Select-Object -First $KeepLatest)) {
            if (-not $reasons.ContainsKey($unit.path) -and ($MaxAgeDays -eq 0 -or ([DateTime]$unit.completedUtc).ToUniversalTime() -ge [DateTime]::UtcNow.AddDays(-$MaxAgeDays))) {$reasons[$unit.path]='latest'}
        }
    }
    function Get-DependencyClosure {
        $kept=@{};foreach($key in $reasons.Keys){$kept[$key]=$reasons[$key]}
        $pending=[Collections.Generic.Queue[object]]::new();foreach($unit in $Units){if($kept.ContainsKey($unit.path)){$pending.Enqueue($unit)}}
        while($pending.Count){
            $unit=$pending.Dequeue()
            foreach($dependency in $unit.dependencies){
                for($cursor=$dependency;$cursor;$cursor=[IO.Path]::GetDirectoryName($cursor)){
                    if($owners.ContainsKey($cursor)){
                        $owner=$owners[$cursor]
                        if(-not $kept.ContainsKey($owner.path)){$kept[$owner.path]='retained-input';$pending.Enqueue($owner)}
                        break
                    }
                }
            }
        }
        return ,$kept
    }
    while($true){
        $kept=Get-DependencyClosure
        $bytes=$FixedRetainedBytes+[long]($Units|Where-Object{$kept.ContainsKey($_.path)}|Measure-Object bytes -Sum|ForEach-Object{$_.Sum})
        if($MaxRetainedBytes -eq 0 -or $bytes -le $MaxRetainedBytes){break}
        $next=@($Units|Where-Object{$reasons.ContainsKey($_.path)-and $reasons[$_.path] -eq 'latest'}|Sort-Object completedUtc,path|Select-Object -First 1)
        if(-not $next.Count){break};[void]$reasons.Remove($next[0].path)
    }
    return [pscustomobject]@{reasons=$kept;retainedBytes=$bytes;budgetSatisfied=$(if($MaxRetainedBytes -gt 0){$bytes -le $MaxRetainedBytes}else{$null})}
}
function Get-AssetStorageConsumers([array]$Units) {
    $owners=[Collections.Generic.Dictionary[string,string]]::new([StringComparer]::OrdinalIgnoreCase)
    $consumers=@{}
    foreach($unit in $Units){foreach($root in $unit.roots){$owners[$root]=$unit.path};$consumers[$unit.path]=[Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)}
    foreach($unit in $Units){foreach($dependency in $unit.dependencies){
        for($cursor=$dependency;$cursor;$cursor=[IO.Path]::GetDirectoryName($cursor)){
            if(-not $owners.ContainsKey($cursor)){continue}
            $owner=$owners[$cursor];if($owner -ne $unit.path){[void]$consumers[$owner].Add($unit.path)};break
        }
    }}
    return ,$consumers
}
function Get-AssetStorageRemainingBytes([array]$Units,$Planned,[bool]$Apply,[string[]]$Roots=@()) {
    if(-not $Roots.Count){
        $remaining=[long]0
        foreach($unit in $Units){if(([IO.File]::Exists($unit.path)-or[IO.Directory]::Exists($unit.path))-and ($Apply -or -not $Planned.Contains($unit.path))){$remaining+=$unit.bytes}}
        return $remaining
    }
    $excluded=@(if(-not $Apply){foreach($unit in $Units){if($Planned.Contains($unit.path)){$unit.roots}}})
    $excludedExact=[Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
    $excludedAncestors=[Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
    foreach($root in $excluded){[void]$excludedExact.Add($root);[void]$excludedAncestors.Add($root.TrimEnd('\'))}
    $seen=[Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
    $pending=[Collections.Generic.Stack[string]]::new();foreach($root in $Roots){$pending.Push((Get-AssetStoragePath $root))}
    $remaining=[long]0
    while($pending.Count){
        $path=$pending.Pop()
        $excludedPath=$excludedExact.Contains($path)
        if(-not $excludedPath -and $path.EndsWith('\')){$excludedPath=$excludedAncestors.Contains($path.TrimEnd('\'))}
        for($cursor=[IO.Path]::GetDirectoryName($path);-not $excludedPath -and $cursor;$cursor=[IO.Path]::GetDirectoryName($cursor)){
            $excludedPath=$excludedAncestors.Contains($cursor.TrimEnd('\'))
        }
        if($excludedPath){continue}
        if(-not $seen.Add($path)){continue}
        try{$item=Get-Item -LiteralPath $path -Force -ErrorAction Stop}catch [Management.Automation.ItemNotFoundException]{continue}
        if($item.Attributes -band [IO.FileAttributes]::ReparsePoint){throw 'Storage accounting cannot measure a reparse point.'}
        if($item.PSIsContainer){foreach($child in Get-ChildItem -LiteralPath $path -Force -ErrorAction Stop){$pending.Push($child.FullName)}}
        else{$remaining+=[long]$item.Length}
    }
    return $remaining
}
function Test-AssetStorageProcess($Identity,$Snapshot) {
    if(-not $Identity){return $false}
    if(-not $Snapshot.ContainsKey([int]$Identity.pid)){return $false}
    $process=$Snapshot[[int]$Identity.pid]
    if($process.HasExited){return $false}
    $path=$process.Path;$started=$process.StartTime
    if([string]::IsNullOrEmpty($path) -or $started -isnot [DateTime]){throw 'A live authoring process identity is unavailable.'}
    $started=$started.ToUniversalTime()
    return $path -eq $Identity.path -and [Math]::Abs(($started-([DateTime]$Identity.startTimeUtc).ToUniversalTime()).TotalSeconds) -lt 1
}
function Test-AssetStorageLegacySession($State) {
    $legacy=$false
    if($State.PSObject.Properties['worker'] -and $State.worker -and $State.PSObject.Properties['finishedUtc'] -and $State.PSObject.Properties['editor'] -and $State.editor){
        $worker=$State.worker;$ended=[datetime]::MinValue
        $legacy=$State.PSObject.Properties['status'] -and $State.status -in @('complete','failed') -and
            $State.PSObject.Properties['ownerId'] -and $worker.PSObject.Properties['ownerId'] -and $worker.ownerId -ceq $State.ownerId -and
            $worker.PSObject.Properties['schemaVersion'] -and $worker.schemaVersion -eq 2 -and
            $worker.PSObject.Properties['processId'] -and $worker.processId -eq $State.editor.pid -and
            [datetime]::TryParse([string]$State.finishedUtc,[ref]$ended)
    }
    return $legacy
}
function Get-AssetStorageSessionIdentity($State) {
    $required=@('editor','cli','cliChildren','editorReleased','cliReleased','cliChildrenReleased')
    if(@($required|Where-Object{-not$State.PSObject.Properties[$_]}).Count -and -not(Test-AssetStorageLegacySession $State)){
        throw 'Unknown authoring session lifecycle.'
    }
    foreach($name in @('editor','cli','cliChildren')){
        if($State.PSObject.Properties[$name]){foreach($identity in @($State.$name)){if($identity){$identity}}}
    }
}
function Test-AssetStorageSessionRelease($State) {
    if(-not$State.PSObject.Properties['editorReleased'] -or $State.editorReleased -ne $true){return $false}
    $legacy=Test-AssetStorageLegacySession $State
    if($State.PSObject.Properties['cliReleased']){
        if($State.cliReleased -ne $true){return $false}
    }elseif(-not$legacy){return $false}
    elseif($State.PSObject.Properties['cli'] -and $State.cli){
        # Older CLI sessions recorded terminal exitCode before release flags
        # were introduced. The caller also verifies the recorded process birth.
        if(-not$State.cli.PSObject.Properties['exitCode'] -or $State.cli.exitCode -isnot [int]){return $false}
    }
    if($State.PSObject.Properties['cliChildrenReleased']){return $State.cliChildrenReleased -eq $true}
    return $legacy -and -not($State.PSObject.Properties['cliChildren'] -and @($State.cliChildren).Count)
}
function Get-AssetLegacyStorageOwner($Context,[string]$Path,$Request,$Processes) {
    # These requests predate storage-owner.json. The native worker declares both
    # output roots from jobId and never resumes a request with started.json.
    $job=Get-AssetStoragePath ([IO.Path]::GetDirectoryName($Path));$id=[IO.Path]::GetFileName($job)
    if([IO.FileInfo]::new($Path).Length -gt 4096 -or [IO.Path]::GetDirectoryName($job) -ne $Context.jobs -or $id -cnotmatch '^[a-f0-9]{32}$' -or
        $Request.schemaVersion -ne 1 -or $Request.jobId -cne $id -or $Request.inputSha256 -cnotmatch '^[a-f0-9]{64}$') {throw 'Unknown legacy job request.'}
    $marker=Get-AssetStoragePath (Join-Path $job '.solasta-asset-authoring-job')
    if(-not[IO.File]::Exists($marker) -or [IO.File]::ReadAllText($marker).Trim() -cne 'SolastaUBAssetAuthoring:UnityJob:1' -or
        -not[IO.File]::Exists((Get-AssetStoragePath (Join-Path $job 'started.json')))){throw 'Legacy job ownership is incomplete.'}
    if(@($Processes.Values|Where-Object ProcessName -eq 'Unity').Count){throw 'Legacy job cleanup requires a stopped Unity editor.'}
    $inputs=@{'rig'='SampleRig.fbx';'materials'='recipe.json';'material-identity-contracts'='recipe.json';
        'mesh-templates'='mesh-recipe.json';'mesh-template-contracts'='mesh-recipe.json';
        'mesh-batch-templates'='mesh-batch.json';'mesh-batch-template-contracts'='mesh-batch.json'}
    $kind=if($Request.PSObject.Properties['kind'] -and $Request.kind){[string]$Request.kind}else{'rig'}
    if(-not$inputs.ContainsKey($kind)){throw 'Unknown legacy job kind.'}
    $assets=Get-AssetStoragePath (Join-Path $Context.assets ('AuthoringJobs/'+$id))
    $inputPath=Get-AssetStoragePath (Join-Path $assets ('Input/'+$inputs[$kind]))
    if(-not[IO.File]::Exists($inputPath) -or (Get-FileHash -LiteralPath $inputPath -Algorithm SHA256).Hash -ine $Request.inputSha256){throw 'The legacy job input differs from its request.'}
    $files=@(Get-AssetStorageFiles @($job,$assets,($assets+'.meta')) $Path)
    $modified=@(@($Path)+@($files|ForEach-Object path)|ForEach-Object{[IO.File]::GetLastWriteTimeUtc($_)}|Sort-Object -Descending)[0]
    return [pscustomobject]@{schemaVersion=1;ownerId=$id;project=$Context.project;jobDirectory=$job;assetDirectory=$assets;
        resultPath=(Join-Path $job 'Output/unity-report.json');disposableProject=$false;dependencies=@();state='completed';completedUtc=$modified.ToString('O');
        sessionDirectory=$null;files=$files;outcome='legacy-terminal';failure=$null;resultSha256=$null}
}
function Clear-AssetAuthoringJobs {
    param([Parameter(Mandatory)][string[]]$Project,[string[]]$ReferencePath=@(),[string[]]$PreserveDirectory=@(),
        [ValidateRange(0,100)][int]$KeepLatest=2,[ValidateRange(0,36500)][double]$MaxAgeDays=0,
        [ValidateRange(0,9223372036854775807)][long]$MaxRetainedBytes=0,[switch]$Apply)
    $references=Get-AssetStorageReferences $ReferencePath
    foreach($path in $PreserveDirectory){[void]$references.paths.Add((Get-AssetStoragePath $path))}
    foreach($directory in $Project){
        $projectReferences=[pscustomobject]@{
            inputs=$references.inputs
            paths=[Collections.Generic.HashSet[string]]::new($references.paths,[StringComparer]::OrdinalIgnoreCase)
        }
        Clear-AssetAuthoringProject -Project $directory -References $projectReferences -KeepLatest $KeepLatest `
            -MaxAgeDays $MaxAgeDays -MaxRetainedBytes $MaxRetainedBytes -Apply:$Apply
    }
}

function Clear-AssetAuthoringProject {
    param([string]$Project,$References,[int]$KeepLatest,[double]$MaxAgeDays,[long]$MaxRetainedBytes,[switch]$Apply)
    $storageOperation=Enter-AssetStorageOperation $Project
    try{

    $context=Get-AssetStorageProject $Project
    [void](Get-AssetProjectLock $context.project)
    $processSnapshot=@{};foreach($process in [Diagnostics.Process]::GetProcesses()){$processSnapshot[$process.Id]=$process}
    Assert-AssetStorageReferences $References
    $directory=Join-Path $context.workspace ('StorageCleanup/'+[guid]::NewGuid().ToString('N'));[void][IO.Directory]::CreateDirectory($directory)
    $journal=Join-Path $directory 'Journal.jsonl';$reportPath=Join-Path $directory 'Result.json'
    $units=[Collections.Generic.List[object]]::new();$retained=[Collections.Generic.List[object]]::new();$actions=[Collections.Generic.List[object]]::new()
    $accountingRoots=[Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase);$unresolvedOwners=0
    $planned=[Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
    $report=[ordered]@{schemaVersion=1;status='planning';scope='Declared Unity jobs and imported copies, including abandoned producers and terminal legacy worker requests. Other project data is retained.';
        project=$context.project;applied=[bool]$Apply;referenceInputs=$references.inputs;retainedBytes=$null;budgetSatisfied=$null;maxRetainedBytes=$MaxRetainedBytes;
        budgetScope='Registered job/import/session roots, including outputs retained before lifecycle verification; project cache and unregistered data are outside the budget.';
        registeredRetainedBytes=$null;unverifiedRetainedBytes=$null;storageScope='Project and registered job/import/session roots.';storageBytes=$null;projectCacheBytes=$null;unmanagedRetainedBytes=$null;storageAccountingComplete=$false;actions=@();retained=@();journal='Journal.jsonl'}
    try {
        if([IO.Directory]::Exists($context.jobs)){
            $owners=@(Get-ChildItem -LiteralPath $context.jobs -Filter storage-owner.json -Recurse -File)
            $owners+=@(Get-ChildItem -LiteralPath $context.jobs -Directory|Where-Object {
                $_.Name -cmatch '^[a-f0-9]{32}$' -and -not[IO.File]::Exists((Join-Path $_.FullName 'storage-owner.json')) -and
                [IO.File]::Exists((Join-Path $_.FullName 'request.json'))
            }|ForEach-Object{Get-Item -LiteralPath (Join-Path $_.FullName 'request.json')})
            foreach($file in $owners){
                $data=$null;$accounted=$false
                try{
                    [void](Get-AssetStoragePath $file.FullName)
                    $snapshot=Read-AssetStorageJson $file.FullName;$data=$snapshot.value
                    if($file.Name -ceq 'request.json'){$data=Get-AssetLegacyStorageOwner $context $file.FullName $data $processSnapshot}
                    else{[void](Assert-AssetStorageOwner $data $file.FullName)}
                    if($data.project -ne $context.project){throw 'Unknown job ownership.'}
                    foreach($root in @($data.jobDirectory,$data.assetDirectory,($data.assetDirectory+'.meta'))){[void]$accountingRoots.Add((Get-AssetStoragePath $root))};$accounted=$true
                    $job=Get-AssetStoragePath $data.jobDirectory;$assets=Get-AssetStoragePath $data.assetDirectory
                    if($data.disposableProject){if($context.project -ne (Join-Path $job 'Project') -or $job -eq $context.workspace -or -not(Test-AssetStorageWithin $job $context.workspace)){throw 'Invalid disposable project ownership.'}}
                    elseif($job -eq $context.jobs -or -not(Test-AssetStorageWithin $job $context.jobs) -or $file.DirectoryName -ne $job){throw 'Invalid job directory ownership.'}
                    if(-not(Test-AssetStorageWithin $assets $context.assets)-or ($assets -eq $context.assets -and -not $data.disposableProject)-or(Test-AssetStorageWithin $assets (Join-Path $context.assets 'Editor'))){throw 'Invalid generated asset ownership.'}
                    $hard=if($data.state -cne 'completed' -or -not $data.completedUtc){'incomplete'}else{$null}
                    if($data.sessionDirectory){$state=Read-AssetWorkerJson (Join-Path (Get-AssetStoragePath $data.sessionDirectory) 'session.json');foreach($identity in @(Get-AssetStorageSessionIdentity $state)){if(Test-AssetStorageProcess $identity $processSnapshot){throw 'The authoring worker remains active.'}}}
                    if($hard -eq 'incomplete' -and $data.creator -and -not(Test-AssetStorageProcess $data.creator $processSnapshot)){
                        $released=-not$data.sessionDirectory -or (Test-AssetStorageSessionRelease $state)
                        if($released){
                            $data.files=@(Get-AssetStorageFiles @($job,$assets,($assets+'.meta')) $file.FullName)
                            $modified=@(@($file.FullName)+@($data.files|ForEach-Object path)|ForEach-Object{[IO.File]::GetLastWriteTimeUtc($_)}|Sort-Object -Descending)[0]
                            $data.completedUtc=$modified.ToString('O');$data.outcome='abandoned';$data.failure='The registered producer exited before completion.';$hard=$null
                        }
                    }
                    $dependencies=@($data.dependencies);if($data.sessionDirectory){$dependencies+= $data.sessionDirectory}
                    $roles=@([pscustomobject]@{kind='job';path=$file.FullName;roots=@($job);dependencies=$dependencies})
                    if(-not $data.disposableProject -and ([IO.Directory]::Exists($assets)-or[IO.File]::Exists($assets+'.meta'))){
                        $importIdentity=if([IO.Directory]::Exists($assets)){$assets}else{$assets+'.meta'}
                        $roles+= [pscustomobject]@{kind='import';path=$importIdentity;roots=@($assets,($assets+'.meta'));dependencies=@($job)}
                    }
                    $verificationRoots=if($data.disposableProject){@($job)}else{@($assets,($assets+'.meta'),$job)}
                    $ownerUnits=[Collections.Generic.List[object]]::new()
                    foreach($role in $roles){
                        $bytes=[long]0
                        foreach($root in $role.roots){if([IO.Directory]::Exists($root)){$bytes+=[long](Get-ChildItem -LiteralPath $root -Recurse -Force -File|Measure-Object Length -Sum|ForEach-Object{$_.Sum})}elseif([IO.File]::Exists($root)){$bytes+=(Get-Item -LiteralPath $root).Length}}
                        $unit=[pscustomobject]@{kind=$role.kind;path=$role.path;identityPath=$file.FullName;identityHash=$snapshot.sha256;
                            roots=$role.roots;verificationRoots=$verificationRoots;dependencies=$role.dependencies;completedUtc=$data.completedUtc;
                            bytes=$bytes;hardReason=$hard;data=$data}
                        $ownerUnits.Add($unit)
                    }
                    foreach($unit in $ownerUnits){$units.Add($unit)}
                }catch{
                    $failure=$_.Exception.Message;if(-not $accounted){$unresolvedOwners++}
                    if($null -ne (Get-Variable -Name data -ErrorAction SilentlyContinue)-and $data -and $data.PSObject.Properties['dependencies']){
                        foreach($dependency in @($data.dependencies)){try{[void]$references.paths.Add((Get-AssetStoragePath $dependency -ReadOnlyReference))}catch{$failure+=" Dependency reference could not be resolved: $($_.Exception.Message)"}}
                    }
                    $retained.Add([ordered]@{path=$file.FullName;reason=$failure})
                }
            }
        }
        $sessionRoot=Join-Path $context.jobs 'BackgroundSessions'
        if([IO.Directory]::Exists($sessionRoot)){
            foreach($sessionDirectory in Get-ChildItem -LiteralPath $sessionRoot -Directory){
                $statePath=Join-Path $sessionDirectory.FullName 'session.json'
                [void]$accountingRoots.Add($sessionDirectory.FullName)
                try{
                    [void](Get-AssetStoragePath $statePath)
                    $state=Read-AssetWorkerJson $statePath
                    $configuration=Read-AssetWorkerJson (Join-Path $sessionDirectory.FullName 'configuration.json')
                    if($sessionDirectory.Name -cnotmatch '^[a-f0-9]{32}$' -or $state.ownerId -cne $sessionDirectory.Name -or
                        $configuration.ownerId -cne $state.ownerId -or $configuration.project -ne $context.project){throw 'Unknown background session ownership.'}
                    $hard=if(-not(Test-AssetStorageSessionRelease $state)){'incomplete-session'}else{$null}
                    foreach($identity in @(Get-AssetStorageSessionIdentity $state)){if(Test-AssetStorageProcess $identity $processSnapshot){$hard='active-session'}}
                    $files=@(Get-AssetStorageFiles @($sessionDirectory.FullName) $statePath)
                    $data=[pscustomobject]@{ownerId=$state.ownerId;jobDirectory=$sessionDirectory.FullName;assetDirectory=$null;files=$files;
                        outcome=$state.status;failure=$(if($state.PSObject.Properties['error']){$state.error}else{$null});resultSha256=(Get-FileHash -LiteralPath $statePath -Algorithm SHA256).Hash}
                    $units.Add([pscustomobject]@{kind='session';path=$statePath;identityPath=$statePath;identityHash=$data.resultSha256;roots=@($sessionDirectory.FullName);verificationRoots=@($sessionDirectory.FullName);dependencies=@();
                        completedUtc=(Get-Item -LiteralPath $statePath).LastWriteTimeUtc.ToString('O');bytes=[long](($files|Measure-Object bytes -Sum).Sum)+(Get-Item -LiteralPath $statePath).Length;hardReason=$hard;data=$data})
                }catch{$retained.Add([ordered]@{path=$statePath;reason=$_.Exception.Message})}
            }
        }
        $protected=Select-AssetStorageUnits $units.ToArray() $references 0
        $checkedOwners=[Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
        foreach($unit in $units){
            if($unit.kind -eq 'session' -or $protected.reasons.ContainsKey($unit.path) -or -not $checkedOwners.Add($unit.identityPath)){continue}
            # Acquisition failures still go through the deletion guard below.
            try{
                $unchanged=Test-AssetStorageFiles $unit.verificationRoots $unit.identityPath $unit.data.files
                if(-not$unchanged){
                    $metadata=Get-AssetStorageGeneratedMetadata $unit.verificationRoots $unit.identityPath $unit.data.files $unit.data.assetDirectory
                    if($metadata){$unit.data.files=$metadata.files;$unit.data|Add-Member -NotePropertyName generatedMetadata -NotePropertyValue $metadata.generated -Force;$unchanged=$true}
                }
            }catch{continue}
            if(-not $unchanged){
                foreach($owned in $units){if($owned.identityPath -eq $unit.identityPath){$owned.hardReason='Authoring outputs changed after completion.'}}
            }
        }
        $allPlanned=[Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
        $unverifiedBytes=0L
        try{$unverifiedBytes=[Math]::Max(0L,[long]((Get-AssetStorageRemainingBytes $units.ToArray() $allPlanned $true @($accountingRoots))-[long]($units|Measure-Object bytes -Sum|ForEach-Object{$_.Sum})))}
        catch{$report['storageAccountingError']=$_.Exception.Message}
        $selection=Select-AssetStorageUnits $units.ToArray() $references $KeepLatest $MaxAgeDays $MaxRetainedBytes $unverifiedBytes
        $report.retainedBytes=$selection.retainedBytes;$report.budgetSatisfied=$selection.budgetSatisfied
        foreach($unit in $units){if($selection.reasons.ContainsKey($unit.path)){$retained.Add([ordered]@{path=$unit.path;reason=$selection.reasons[$unit.path]})}}
        $pending=[Collections.Generic.List[object]]::new();foreach($unit in @($units|Where-Object{-not $selection.reasons.ContainsKey($_.path)}|Sort-Object completedUtc,path)){$pending.Add($unit)}
        $consumers=Get-AssetStorageConsumers $units.ToArray()
        while($pending.Count){
            $next=@($pending|Where-Object{
                $candidate=$_
                -not @($consumers[$candidate.path]|Where-Object{([IO.File]::Exists($_)-or[IO.Directory]::Exists($_))-and ($Apply -or -not $planned.Contains($_))}).Count
            }|Select-Object -First 1)
            if(-not $next.Count){foreach($unit in $pending){$retained.Add([ordered]@{path=$unit.path;reason='remaining-input-consumer'})};break}
            $unit=$next[0];[void]$pending.Remove($unit)
            $data=$unit.data
            $action=[ordered]@{kind=$unit.kind;ownerId=$data.ownerId;jobDirectory=$data.jobDirectory;assetDirectory=$(if($unit.kind -eq 'import'){$data.assetDirectory}else{$null});roots=$unit.roots;bytes=$unit.bytes;applied=$false}
            try {
                [void](Get-AssetProjectLock $context.project);Assert-AssetStorageReferences $references
                if((Get-FileHash -LiteralPath (Get-AssetStoragePath $unit.identityPath) -Algorithm SHA256).Hash -cne $unit.identityHash){throw 'Job ownership changed during cleanup.'}
                if(-not(Test-AssetStorageFiles $unit.verificationRoots $unit.identityPath $data.files)){throw 'Authoring outputs changed after completion.'}
                $generatedMetadata=@(if($data.PSObject.Properties['generatedMetadata']){$data.generatedMetadata})
                Write-AssetStorageEvent $journal ([ordered]@{event='retire-job';kind=$unit.kind;ownerId=$data.ownerId;ownershipSha256=$unit.identityHash;resultSha256=$data.resultSha256;outcome=$data.outcome;failure=$data.failure;generatedMetadata=$generatedMetadata;roots=$unit.roots;action=$action})
                $actions.Add($action)
                if($Apply){foreach($root in $unit.roots){
                    [void](Get-AssetProjectLock $context.project);Assert-AssetStorageReferences $references
                    if((Get-FileHash -LiteralPath (Get-AssetStoragePath $unit.identityPath) -Algorithm SHA256).Hash -cne $unit.identityHash){throw 'Job ownership changed before deletion.'}
                    $path=Get-AssetStoragePath $root
                    if($path -eq $context.workspace -or $path -eq $directory){throw 'The cleanup receipt root cannot be deleted.'}
                    Write-AssetStorageEvent $journal ([ordered]@{event='delete-planned';ownerId=$data.ownerId;path=$path})
                    if([IO.Directory]::Exists($path)){Remove-Item -LiteralPath $path -Recurse -Force}elseif([IO.File]::Exists($path)){Remove-Item -LiteralPath $path -Force}
                    Write-AssetStorageEvent $journal ([ordered]@{event='delete-complete';ownerId=$data.ownerId;path=$path})
                };$action.applied=$true}
                [void]$planned.Add($unit.path)
            }catch{$retained.Add([ordered]@{path=$unit.path;reason=$_.Exception.Message});if($Apply){throw}}
        }
        $report.status='complete'
    }catch{$report.status='failed';$report['error']=$_.Exception.Message;throw}
    finally{
        try{
            $report.registeredRetainedBytes=Get-AssetStorageRemainingBytes $units.ToArray() $planned ([bool]$Apply) @($units|ForEach-Object roots)
            $report.retainedBytes=if($accountingRoots.Count){Get-AssetStorageRemainingBytes $units.ToArray() $planned ([bool]$Apply) @($accountingRoots)}else{0L}
            $report.unverifiedRetainedBytes=[Math]::Max(0L,[long]($report.retainedBytes-$report.registeredRetainedBytes))
            $report.storageBytes=Get-AssetStorageRemainingBytes $units.ToArray() $planned ([bool]$Apply) (@($context.project)+@($accountingRoots))
            $report.projectCacheBytes=Get-AssetStorageRemainingBytes $units.ToArray() $planned ([bool]$Apply) @((Join-Path $context.project 'Library'))
            $report.unmanagedRetainedBytes=[Math]::Max(0L,[long]($report.storageBytes-$report.retainedBytes))
            $report.storageAccountingComplete=$unresolvedOwners -eq 0 -and -not $report.Contains('storageAccountingError')
            $report.budgetSatisfied=if($MaxRetainedBytes -gt 0){if($report.retainedBytes -gt $MaxRetainedBytes){$false}elseif($report.storageAccountingComplete){$true}else{$null}}else{$null}
        }catch{$report['storageAccountingError']=$_.Exception.Message;$report.retainedBytes=$null;$report.budgetSatisfied=$null}
        $report['unresolvedOwners']=$unresolvedOwners
        $report.actions=@($actions.ToArray());$report.retained=@($retained.ToArray());Write-AssetWorkerJson $reportPath $report
        foreach($process in $processSnapshot.Values){$process.Dispose()}
    }
    return $reportPath

    }finally{$storageOperation.ReleaseMutex();$storageOperation.Dispose()}
}

if ($Configuration) { Invoke-AssetBackgroundHost $Configuration }
