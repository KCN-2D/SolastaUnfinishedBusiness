[CmdletBinding()]
param([string]$PlanPath, [string]$HookPath)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$scriptPath = Join-Path $PSScriptRoot 'Invoke-RequiredChecks.ps1'
$temporary = Join-Path ([IO.Path]::GetTempPath()) ('ub-codex-hook-' + [guid]::NewGuid().ToString('N'))
[void][IO.Directory]::CreateDirectory($temporary)
$missing = Join-Path $temporary 'missing.json'
$cases = @(
    @{name='read-only command';event='PreToolUse';command='git status --short';expected='allow'},
    @{name='Japanese read-only command';event='PreToolUse';command=('Write-Output "'+[char]0x65e5+[char]0x672c+[char]0x8a9e+'"');expected='allow'},
    @{name='quoted prose';event='PreToolUse';command='Write-Output "git commit --amend"';expected='allow'},
    @{name='commit';event='PreToolUse';command='git commit -m "test"';expected='deny'},
    @{name='push with global options';event='PreToolUse';command='git -C "E:\sample project" -c core.quotepath=false push';expected='deny'},
    @{name='explicit executable';event='PreToolUse';command='& "C:\Program Files\Git\cmd\git.exe" commit --amend';expected='deny'},
    @{name='stop';event='Stop';expected='block'},
    @{name='continued stop';event='Stop';active=$true;expected='allow'}
)
if ($PlanPath) { $cases += @{name='verified project';event='Stop';expected='allow';plan=$PlanPath} }
$results = [Collections.Generic.List[object]]::new()
try {
    . (Join-Path $PSScriptRoot '../game-test/GameTest.Common.ps1')
    . (Join-Path $PSScriptRoot '../game-test/GameTest.Build.ps1')
    . (Join-Path $PSScriptRoot 'internal/PackagedBlenderModels.ps1')
    $absentEvidence = Join-Path $script:GameTestArtifactRoot ('stop-fixture-' + [guid]::NewGuid().ToString('N'))
    $emptyPlan = Join-Path $temporary 'WithoutEvidence.json'
    Write-GtJson $emptyPlan @{schemaVersion=1;artifactRoot=$absentEvidence}
    $cases += @{name='stop with no verification receipt';event='Stop';expected='block';plan=$emptyPlan}
    $modelCatalog = 'SolastaUnfinishedBusiness/BlenderModels/CharacterModels/CharacterModels.manifest.json'
    $modelPacks = 'SolastaUnfinishedBusiness/BlenderModels/CharacterModels/CharacterModels.packs.json'
    $artInput = 'tools/blender-models/CharacterFaces/face-designs.json'
    $faceShader = 'tools/blender-models/CharacterFaces/FaceAgeColor.shader'
    $faceBundle = 'SolastaUnfinishedBusiness/BlenderModels/FaceAge/face_age.materials.bundle'
    $groomShader = 'tools/blender-models/CharacterHair/SourceGroomProgram.cginc'
    $groomBundle = 'SolastaUnfinishedBusiness/BlenderModels/Groom/source_groom_native_hair_clean.materials.bundle'
    foreach ($scenario in @(
        @{name='authoring tool refactor';files=@('tools/blender-models/CharacterFaces/build_models.py');allowed=$true},
        @{name='release configuration';files=@('tools/blender-models/CharacterFaces/resource-package.json');allowed=$true},
        @{name='unpublished appearance';files=@($artInput);allowed=$false},
        @{name='catalog without packs';files=@($artInput,$modelCatalog);allowed=$false},
        @{name='packs without catalog';files=@($modelPacks);allowed=$false},
        @{name='face shader without a resource release';files=@($faceShader);allowed=$false},
        @{name='groom shader without a resource release';files=@($groomShader);allowed=$false},
        @{name='face bundle cannot be added to the mod package';files=@($faceShader,$faceBundle,$modelCatalog,$modelPacks);allowed=$false},
        @{name='groom bundle cannot be added to the mod package';files=@($groomShader,$groomBundle,$modelCatalog,$modelPacks);allowed=$false},
        @{name='appearance and shader distribution';files=@($artInput,$faceShader,$groomShader,$modelCatalog,$modelPacks);allowed=$true}
    )) {
        $allowed = $true
        try { Assert-GtModelDistributionChange $scenario.files -PackageInputs $scenario.files } catch { $allowed = $false }
        if ($allowed -ne $scenario.allowed) { throw "Model distribution check failed: $($scenario.name)" }
        $results.Add([pscustomobject]@{name=('model distribution: '+$scenario.name);passed=$true})
    }
    $pendingRelease = @($artInput,$groomShader,$modelCatalog,$modelPacks)
    $rejected = $false
    try { Assert-GtModelDistributionChange $pendingRelease -PackageInputs $pendingRelease -RequirePublishedCommit }
    catch { $rejected = $_.Exception.Message -like '*awaiting a game-verified, published release*' }
    if (-not $rejected) { throw 'The completion check accepted unpublished model changes with staged metadata.' }
    Assert-GtModelDistributionChange @('tools/blender-models/CharacterFaces/build_models.py') -RequirePublishedCommit
    $results.Add([pscustomobject]@{name='completion requires publication of pending appearance changes';passed=$true})
    $releaseIndex = [pscustomobject]@{schemaVersion=1;files=@([pscustomobject]@{file='face.bundle'});packs=@(
        [pscustomobject]@{file='CharacterModels-01.zip';files=@('face.bundle')}
    )}
    Assert-GtSelfContainedModelPacks $releaseIndex
    $releaseIndex.packs[0] | Add-Member -NotePropertyName sourceVersion -NotePropertyValue '2026.11.01.1'
    $rejected = $false
    try { Assert-GtSelfContainedModelPacks $releaseIndex } catch { $rejected = $_.Exception.Message -like '*current release*' }
    if (-not $rejected) { throw 'The model distribution check accepted an archive in an older release.' }
    $results.Add([pscustomobject]@{name='model pack index requires all archives in its own release';passed=$true})
    $declared = @(Get-PackagedBlenderModelPath (Join-Path $script:GameTestRepo 'SolastaUnfinishedBusiness'))
    Assert-PackagedBlenderModel ($declared + 'Info.json') $declared
    foreach ($unexpected in @('BlenderModels/CharacterModels/unpublished.bundle', 'BlenderModels/Elsewhere/face.obj',
        'Resources/unpublished.bundle', 'BlenderModels/ArcaneFocusOrb/unlisted.png', $declared[0])) {
        $rejected = $false
        try { Assert-PackagedBlenderModel ($declared + $unexpected) $declared } catch { $rejected = $true }
        if (-not $rejected) { throw "The package accepted an unexpected model entry: $unexpected" }
    }
    $rejected = $false
    try { Assert-PackagedBlenderModel @($declared | Where-Object { $_ -ne $declared[0] }) $declared } catch { $rejected = $true }
    if (-not $rejected) { throw 'The package accepted an incomplete model inventory.' }
    $results.Add([pscustomobject]@{name='package model inventory rejects unexpected, duplicate and missing files';passed=$true})
    $modelFixture = Join-Path $temporary 'ModelOwnership'
    $remoteModels = Join-Path $modelFixture 'BlenderModels/CharacterModels'
    $localModels = Join-Path $modelFixture 'BlenderModels/Equipment'
    [void][IO.Directory]::CreateDirectory($remoteModels)
    [void][IO.Directory]::CreateDirectory($localModels)
    $renamed = Join-Path $localModels 'renamed.bundle'
    [IO.File]::WriteAllText($renamed, 'distributed content')
    Write-GtJson (Join-Path $remoteModels 'CharacterModels.packs.json') @{
        files=@(@{file='distributed.bundle';sha256=(Get-GtHash $renamed)})
    }
    $inventory = Join-Path $modelFixture 'BlenderModels.Packaging.props'
    foreach ($name in 'distributed.bundle','renamed.bundle') {
        [IO.File]::WriteAllText($inventory, ('<Project><ItemGroup><PackagedBlenderModel Include="BlenderModels/Equipment/{0}" /></ItemGroup></Project>' -f $name))
        $rejected = $false
        try { Get-PackagedBlenderModelPath $modelFixture | Out-Null }
        catch { $rejected = $_.Exception.Message -like 'A distributed character model bundle*' }
        if (-not $rejected) { throw "An externally distributed bundle was approved for the main package: $name" }
    }
    $results.Add([pscustomobject]@{name='an external bundle cannot be declared as a local asset under its name or copied bytes';passed=$true})
    $stage = Join-Path $temporary 'Stage'
    $formalOutput = Join-Path $temporary 'Output'
    $archive = Join-Path $temporary 'Package.zip'
    $file = 'fixture.dll'
    foreach ($directory in @($stage,$formalOutput)) {
        [void][IO.Directory]::CreateDirectory($directory)
        [IO.File]::WriteAllText((Join-Path $directory $file),'original')
    }
    [IO.File]::WriteAllText($archive,'package')
    $build = [pscustomobject]@{stage='Stage';manifest=@(Get-GtManifest $stage);zipSha256=Get-GtHash $archive}
    if (-not (Test-GtBuildPayload $build $temporary $formalOutput $archive)) { throw 'A matching build was not reused.' }
    foreach ($changedFile in @($archive,(Join-Path $stage $file),(Join-Path $formalOutput $file))) {
        $original = [IO.File]::ReadAllText($changedFile)
        [IO.File]::WriteAllText($changedFile,('x' * $original.Length))
        if (Test-GtBuildPayload $build $temporary $formalOutput $archive) { throw "A stale build was reused: $changedFile" }
        [IO.File]::WriteAllText($changedFile,$original)
    }
    $results.Add([pscustomobject]@{name='build reuse requires matching staged files, output and archive';passed=$true})
    $buildEnvironment = [ordered]@{
        source = [ordered]@{state=[ordered]@{head='head';targetCommit='head';branch='branch';overlayFiles=@()}}
        gameExe = 'Solasta.exe'; gameSha256 = 'game'; assemblies = @(); sdks = @('9.0')
        buildInputs = @([ordered]@{path='BuildCustomLocalPackage.cmd';sha256='wrapper'})
    }
    $recorded = ($buildEnvironment | ConvertTo-Json -Depth 8) | ConvertFrom-Json
    if (-not (Test-GtBuildEnvironment $recorded $buildEnvironment)) { throw 'A matching build environment was rejected.' }
    $recorded.buildInputs[0].sha256 = 'different'
    if (Test-GtBuildEnvironment $recorded $buildEnvironment) { throw 'A build with a different wrapper was reused.' }
    $results.Add([pscustomobject]@{name='manual and required checks share build input validation';passed=$true})
    $registeredWork = Join-Path $temporary 'StorageReferences.json'
    Write-GtJson $registeredWork ([ordered]@{schemaVersion=1;paths=@()})
    $completed = [DateTime]::UtcNow.AddMinutes(-2)
    [IO.File]::SetLastWriteTimeUtc($registeredWork, $completed.AddSeconds(-5))
    $activityFiles = @($registeredWork)
    foreach ($name in @('LastCompletedBuild.json','VerificationActivity.json','AuthoringActivity.json')) {
        $activityFile = Join-Path $temporary $name
        Write-GtJson $activityFile ([ordered]@{schemaVersion=1})
        [IO.File]::SetLastWriteTimeUtc($activityFile, $completed.AddSeconds(-5))
        $activityFiles += $activityFile
    }
    $work = Join-Path $temporary 'Work'
    $kept = Join-Path $work 'Previous'
    $additional = Join-Path $temporary 'Additional'
    $owners = @([ordered]@{path=(Join-Path $temporary 'Cleanup.ps1');sha256='same'})
    $cache = [pscustomobject]@{
        status='PASS'
        cleanupSources=@([ordered]@{path=$scriptPath;sha256='previous-wrapper'}) + $owners
        cleanupCompletedUtc=$completed.ToString('O')
        workDirectories=@($kept)
    }
    foreach ($scenario in @(
        @{name='unchanged retention';directories=@($kept);expected=$true},
        @{name='additional retention';directories=@($kept,$additional);expected=$true},
        @{name='parent retention covers its previous child';directories=@($work);expected=$true},
        @{name='removed retention';directories=@();expected=$false},
        @{name='narrowed retention';directories=@((Join-Path $kept 'Child'));expected=$false},
        @{name='path prefix does not cover a sibling';directories=@($kept+'-other');expected=$false}
    )) {
        if ((Test-GtStorageCleanupCurrent $cache $scriptPath $owners $scenario.directories $activityFiles) -ne $scenario.expected) {
            throw "Storage cleanup reuse failed: $($scenario.name)"
        }
        $results.Add([pscustomobject]@{name=('storage cleanup: '+$scenario.name);passed=$true})
    }
    $changedOwners = @([ordered]@{path=$owners[0].path;sha256='changed'})
    if (Test-GtStorageCleanupCurrent $cache $scriptPath $changedOwners @($kept) $activityFiles) {
        throw 'A changed cleanup owner reused the workspace cleanup result.'
    }
    foreach ($activityFile in $activityFiles) {
        [IO.File]::SetLastWriteTimeUtc($activityFile, $completed.AddSeconds(5))
        if (Test-GtStorageCleanupCurrent $cache $scriptPath $owners @($kept,$additional) $activityFiles) {
            throw "New activity reused the workspace cleanup result: $activityFile"
        }
        $results.Add([pscustomobject]@{name=('storage activity: '+[IO.Path]::GetFileName($activityFile));passed=$true})
        [IO.File]::SetLastWriteTimeUtc($activityFile, $completed.AddSeconds(-5))
    }
    $tokens = $null; $errors = $null
    $entry = [Management.Automation.Language.Parser]::ParseFile($scriptPath,[ref]$tokens,[ref]$errors)
    if ($errors) { throw 'The required checks script contains parse errors.' }
    $selector = $entry.Find({
        param($node)
        $node -is [Management.Automation.Language.FunctionDefinitionAst] -and $node.Name -ceq 'Get-RequiredCleanupScope'
    },$true)
    . ([scriptblock]::Create($selector.Extent.Text))
    $workspaceActivity = @($activityFiles | Where-Object { [IO.Path]::GetFileName($_) -in @('StorageReferences.json','AuthoringActivity.json') })
    $verificationActivity = @($activityFiles | Where-Object { $_ -notin $workspaceActivity })
    foreach ($scenario in @(
        @{name='unchanged workspace'; expected='None'; activity=$null},
        @{name='new formal build'; expected='Verification'; activity='LastCompletedBuild.json'},
        @{name='new game run'; expected='Verification'; activity='VerificationActivity.json'},
        @{name='new resource work'; expected='Workspace'; activity='StorageReferences.json'},
        @{name='new authoring work'; expected='Workspace'; activity='AuthoringActivity.json'}
    )) {
        $path = if ($scenario.activity) { Join-Path $temporary $scenario.activity }
        if ($path) { [IO.File]::SetLastWriteTimeUtc($path,$completed.AddSeconds(5)) }
        $workspaceCurrent = Test-GtStorageCleanupCurrent $cache $scriptPath $owners @($kept) $workspaceActivity
        $scope = Get-RequiredCleanupScope $workspaceCurrent $completed $verificationActivity
        if ($scope -cne $scenario.expected) { throw "Wrong cleanup scope: $($scenario.name) -> $scope" }
        $results.Add([pscustomobject]@{name=('cleanup scope: '+$scenario.name);passed=$true})
        if ($path) { [IO.File]::SetLastWriteTimeUtc($path,$completed.AddSeconds(-5)) }
    }
    $results.Add([pscustomobject]@{name='changed cleanup owners and new producer work require cleanup';passed=$true})
    $cache.cleanupCompletedUtc = $null
    if (Test-GtStorageCleanupCurrent $cache $scriptPath $owners @($kept) $activityFiles) {
        throw 'An incomplete cleanup was reused.'
    }
    $results.Add([pscustomobject]@{name='incomplete cleanup stays eligible for retry';passed=$true})
    foreach ($scenario in @(
        @{name='completed with evidence retained';lifecycle='references-closed-payloads-planned';receipts='planned';applied=$true;completed=$true;expected=$true},
        @{name='producer active';lifecycle='retained-active-resource-producer';receipts='retained-active-resource-producer';applied=$true;completed=$true;expected=$false},
        @{name='receipt evaluation deferred';lifecycle='references-closed-payloads-planned';receipts='retained-active-resource-producer';applied=$true;completed=$true;expected=$false},
        @{name='metadata operation unfinished';lifecycle='references-closed-payloads-planned';receipts='planned';applied=$true;completed=$false;expected=$false},
        @{name='preview only';lifecycle='references-closed-payloads-planned';receipts='planned';applied=$false;completed=$true;expected=$false}
    )) {
        $cleanup = [pscustomobject]@{status='INCOMPLETE';applied=$scenario.applied;completedUtc=$completed.ToString('O');
            resourceLifecycle=[pscustomobject]@{status=$scenario.lifecycle};assemblyReceiptLifecycle=[pscustomobject]@{status=$scenario.receipts};
            resourceCleanup=@([pscustomobject]@{applied=$true;completed=$true});testCleanup=[pscustomobject]@{applied=$true;completed=$true};
            metadataCleanup=[pscustomobject]@{applied=$true;completed=$scenario.completed}}
        if ([bool](Get-GtStorageCleanupCompletedUtc $cleanup) -ne $scenario.expected) {
            throw "Storage cleanup result classification failed: $($scenario.name)"
        }
        $results.Add([pscustomobject]@{name=('storage cleanup result: '+$scenario.name);passed=$true})
    }
    $reportPath = Join-Path $temporary 'Checks.json'
    $requirements = [pscustomobject]@{reportFile='Checks.json';checks=@([pscustomobject]@{name='resource recovery';minimumCount=1},[pscustomobject]@{name='localized display';minimumCount=2})}
    $validChecks = @([pscustomobject]@{name='resource recovery';passed=$true},[pscustomobject]@{name='localized display';passed=$true},[pscustomobject]@{name='localized display';passed=$true})
    foreach ($mode in @('valid','missing-report','missing-requirement','insufficient-count','failed-check','string-status','duplicate-report','path-escape')) {
        $rows = @($validChecks | ForEach-Object { [pscustomobject]@{name=$_.name;passed=$_.passed} })
        if ($mode -eq 'missing-requirement') { $rows = @($rows | Where-Object name -NE 'resource recovery') }
        if ($mode -eq 'insufficient-count') { $rows = @($rows | Select-Object -First 2) }
        if ($mode -eq 'failed-check') { $rows[0].passed = $false }
        if ($mode -eq 'string-status') { $rows[0].passed = 'true' }
        Write-GtJson $reportPath ([ordered]@{checks=$rows})
        if ($mode -eq 'missing-report') { Remove-Item -LiteralPath $reportPath }
        if ($mode -eq 'duplicate-report') { [void][IO.Directory]::CreateDirectory((Join-Path $temporary 'Duplicate')); Copy-Item -LiteralPath $reportPath -Destination (Join-Path $temporary 'Duplicate/Checks.json') }
        $requirements.reportFile = if ($mode -eq 'path-escape') { '../Checks.json' } else { 'Checks.json' }
        $passed = $false
        try { Assert-GtRequiredEvidence $temporary $requirements; $passed = $true } catch { if ($mode -eq 'valid') { throw } }
        if ($passed -ne ($mode -eq 'valid')) { throw "Evidence requirement contract failed: $mode" }
        $results.Add([pscustomobject]@{name=('evidence requirements: ' + $mode);passed=$true})
        $duplicatePath = Join-Path $temporary 'Duplicate/Checks.json'
        if ([IO.File]::Exists($duplicatePath)) { Remove-Item -LiteralPath $duplicatePath }
    }
    foreach ($case in $cases) {
        $inputObject = @{hook_event_name=$case.event;stop_hook_active=($case.ContainsKey('active') -and $case.active);tool_input=@{command=$(if($case.ContainsKey('command')){$case.command}else{''})}}
        $casePlan = if ($case.ContainsKey('plan')) { $case.plan } else { $missing }
        $start = [Diagnostics.ProcessStartInfo]::new('powershell.exe',('-NoLogo -NoProfile -NonInteractive -ExecutionPolicy Bypass -File "' + $scriptPath + '" -CodexHook -PlanPath "' + $casePlan + '"'))
        $start.UseShellExecute=$false;$start.CreateNoWindow=$true
        $start.RedirectStandardInput=$true;$start.RedirectStandardOutput=$true;$start.RedirectStandardError=$true
        $start.StandardOutputEncoding=[Text.UTF8Encoding]::new($false)
        $process=[Diagnostics.Process]::Start($start)
        $inputBytes=[Text.UTF8Encoding]::new($false).GetBytes(($inputObject|ConvertTo-Json -Depth 5 -Compress)+[Environment]::NewLine)
        # Keep the JSON bytes independent of the parent console's code page.
        $process.StandardInput.BaseStream.Write($inputBytes,0,$inputBytes.Length);$process.StandardInput.BaseStream.Close()
        $outputRead=$process.StandardOutput.ReadToEndAsync();$errorRead=$process.StandardError.ReadToEndAsync()
        if (-not $process.WaitForExit(30000)) {
            $process.Kill()
            $process.Dispose()
            throw "Hook protocol timed out: $($case.name)"
        }
        $output=$outputRead.GetAwaiter().GetResult();$errorText=$errorRead.GetAwaiter().GetResult()
        if($process.ExitCode-ne0){throw "Hook protocol failed: $($case.name) : $errorText"}
        $response=$output|ConvertFrom-Json
        $actual=if($response.PSObject.Properties['decision']){$response.decision}elseif($response.PSObject.Properties['hookSpecificOutput']){$response.hookSpecificOutput.permissionDecision}else{'allow'}
        if($actual-cne$case.expected){throw "Hook decision failed: $($case.name) : $actual; $output"}
        $results.Add([pscustomobject]@{name=$case.name;passed=$true})
        $process.Dispose()
    }
    if ([IO.Directory]::Exists($absentEvidence)) { throw 'Stop created an evidence directory while checking a missing receipt.' }
    $previousErrorPreference = $ErrorActionPreference
    try {
        $ErrorActionPreference = 'Continue'
        $invalidPlan = @(& powershell.exe -NoLogo -NoProfile -NonInteractive -ExecutionPolicy Bypass -File $scriptPath -GitCommit -PlanPath $missing 2>&1)
        $exitCode = $LASTEXITCODE
    } finally { $ErrorActionPreference = $previousErrorPreference }
    if ($exitCode -ne 1 -or -not ($invalidPlan -match 'missing\.json')) {
        throw 'The Git hook ignored an explicitly configured verification plan.'
    }
    $results.Add([pscustomobject]@{name='Git hook rejects a missing explicit plan';passed=$true})
    if ($HookPath) {
        $configuration = Get-Content -LiteralPath $HookPath -Raw | ConvertFrom-Json
        foreach ($hookEvent in @('PreToolUse','Stop')) {
            if (@($configuration.hooks.$hookEvent).Count -ne 1 -or $configuration.hooks.$hookEvent[0].hooks[0].type -ne 'command') { throw 'Hook configuration failed.' }
        }
    }
    Write-Output "PASS: $($results.Count) Codex hook protocol cases."
} finally {
    $resolved=[IO.Path]::GetFullPath($temporary)
    $expectedBase=[IO.Path]::GetFullPath([IO.Path]::GetTempPath()).TrimEnd('\')+'\ub-codex-hook-'
    if(-not$resolved.StartsWith($expectedBase,[StringComparison]::OrdinalIgnoreCase)){throw 'Temporary path escaped its owner.'}
    Remove-Item -LiteralPath $resolved -Recurse -Force
}
