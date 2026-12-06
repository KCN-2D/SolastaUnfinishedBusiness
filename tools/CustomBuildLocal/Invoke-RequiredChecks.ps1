[CmdletBinding(DefaultParameterSetName='Manual')]
param(
    [Parameter(Mandatory,ParameterSetName='CodexHook')][switch]$CodexHook,
    [Parameter(Mandatory,ParameterSetName='GitCommit')][switch]$GitCommit,
    [string]$PlanPath
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
[Console]::OutputEncoding = [Text.UTF8Encoding]::new($false)
$repositoryRoot = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../..'))
$eventName = 'Manual'
$eventInput = $null
$gitWrite = $null
$lease = $null
$script:logPath = $null

function Get-GitWrite([string]$Command) {
    $tokens = $null; $errors = $null
    $tree = [Management.Automation.Language.Parser]::ParseInput($Command,[ref]$tokens,[ref]$errors)
    foreach ($call in $tree.FindAll({param($node) $node -is [Management.Automation.Language.CommandAst]},$true)) {
        $name = $call.GetCommandName()
        if (-not $name -or [IO.Path]::GetFileName($name) -notmatch '^git(?:\.exe)?$') { continue }
        $words = @($call.CommandElements | Select-Object -Skip 1 | ForEach-Object {
            if ($_ -is [Management.Automation.Language.StringConstantExpressionAst]) { $_.Value } else { $_.Extent.Text }
        })
        $index = 0
        while ($index -lt $words.Count -and $words[$index].StartsWith('-')) {
            if ($words[$index] -in @('-C','-c','--git-dir','--work-tree','--namespace','--config-env')) { $index += 2 } else { $index++ }
        }
        if ($index -lt $words.Count -and $words[$index] -in @('commit','push')) {
            $refspecs = @($words | Select-Object -Skip ($index + 1) | Where-Object { -not $_.StartsWith('-') } | Select-Object -Skip 1)
            $tagOnly = $refspecs.Count -gt 0 -and -not ($refspecs -notmatch '^(?:[^:]+:)?refs/tags/[^:]+$')
            return @{action=$words[$index];amend=('--amend' -in $words);tagOnly=$tagOnly}
        }
    }
}

function Invoke-CheckProcess([string]$File, [string[]]$Arguments) {
    $previousPreference = $ErrorActionPreference
    try {
        $ErrorActionPreference = 'Continue'
        $output = @(& $File @Arguments 2>&1 | ForEach-Object { $_.ToString() })
        $code = $LASTEXITCODE
    } finally { $ErrorActionPreference = $previousPreference }
    if ($script:logPath) { [IO.File]::AppendAllText($script:logPath,($output -join "`r`n") + "`r`n",[Text.UTF8Encoding]::new($false)) }
    if ($code -ne 0) { throw (($output | Select-Object -Last 10) -join "`n") }
    return $output
}

function Test-PackageMatch($First, $Second) {
    if (@($First.manifest).Count -ne @($Second.manifest).Count) { return $false }
    $expected = @{}
    foreach ($entry in $First.manifest) { $expected[$entry.path] = $entry.sha256 }
    foreach ($entry in $Second.manifest) {
        if (-not $expected.ContainsKey($entry.path) -or $expected[$entry.path] -ine $entry.sha256) { return $false }
    }
    return $true
}

function Read-StorageCleanupEvidence([string]$Path, [string]$StorageRoot) {
    if (-not $Path) { return }
    $Path = Get-GtPath $Path
    if (-not (Test-GtWithin $Path $StorageRoot) -or [IO.Path]::GetFileName($Path) -cne 'Result.json' -or
        -not [IO.File]::Exists($Path)) { return }
    Assert-GtFile $Path
    $result = Read-GtObject $Path
    if ($result.kind -cne 'tool-storage' -or $result.evidenceDirectory -ine (Split-Path -Parent $Path)) { return }

    $catalog = if ($result.resourceLifecycle -and $result.resourceLifecycle.PSObject.Properties['adoptedManifestSha256']) {
        $result.resourceLifecycle.adoptedManifestSha256
    }
    $verificationLimit = if ($result.PSObject.Properties['testRetention']) { $result.testRetention.limitBytes }
    [pscustomobject]@{path=$Path;status=$result.status;catalogSha256=$catalog;startedUtc=$result.startedUtc;
        completedUtc=$result.completedUtc;reusableUtc=(Get-GtStorageCleanupCompletedUtc $result);
        verificationLimitBytes=$verificationLimit}
}

function Read-VerificationCleanupEvidence([string]$Path, [string]$ArtifactRoot, [long]$Limit) {
    if (-not $Path) { return }
    $Path = Get-GtPath $Path
    if ((Split-Path -Parent $Path) -ine $ArtifactRoot -or
        [IO.Path]::GetFileName($Path) -notmatch '^Storage-Cleanup-\d{8}-\d{6}-\d{3}-[a-f0-9]{8}\.json$' -or
        -not [IO.File]::Exists($Path)) { return }
    Assert-GtFile $Path
    $result = Read-GtObject $Path
    if ($result.schemaVersion -eq 1 -and $result.completed -eq $true -and $result.applied -eq $true -and
        $result.policy.maxRetainedBytes -eq $Limit -and $result.policy.retainedByteBasis -ceq 'unique-file-storage') {
        [pscustomobject]@{path=$Path;utc=$result.utc;budgetSatisfied=$result.policy.budgetSatisfied}
    }
}

function Get-RequiredCleanupScope([bool]$WorkspaceCurrent, $VerificationCompletedUtc, [string[]]$VerificationActivity) {
    if (-not $WorkspaceCurrent) { return 'Workspace' }
    $completed = ConvertTo-GtUtcDate $VerificationCompletedUtc
    foreach ($path in $VerificationActivity) {
        if (-not [IO.File]::Exists($path)) { continue }
        Assert-GtPlainPath $path
        if ([IO.File]::GetLastWriteTimeUtc($path) -gt $completed) { return 'Verification' }
    }
    return 'None'
}

try {
    if ($GitCommit) {
        $eventName = 'GitCommit'
        $gitWrite = @{action='commit';amend=$false;tagOnly=$false}
    } elseif ($CodexHook) {
        $inputReader = [IO.StreamReader]::new([Console]::OpenStandardInput(),[Text.UTF8Encoding]::new($false),$true)
        try { $eventInput = $inputReader.ReadToEnd() | ConvertFrom-Json } finally { $inputReader.Dispose() }
        $eventName = [string]$eventInput.hook_event_name
        if ($eventName -eq 'PreToolUse') {
            $gitWrite = Get-GitWrite ([string]$eventInput.tool_input.command)
            if (-not $gitWrite) {
                Write-Output '{}'
                exit 0
            }
        } elseif ($eventName -ne 'Stop' -or
            ($eventInput.PSObject.Properties['stop_hook_active'] -and $eventInput.stop_hook_active -eq $true)) {
            Write-Output '{}'
            exit 0
        }
    }
    $reviewOnly = $eventName -eq 'Stop'
    $explicitPlan = [bool]$PlanPath
    if (-not $PlanPath) { $PlanPath = Join-Path $repositoryRoot '.codex/verification.json' }
    $plan = $null
    if ($explicitPlan -or -not $GitCommit -or [IO.File]::Exists($PlanPath)) {
        $plan = [IO.File]::ReadAllText($PlanPath) | ConvertFrom-Json
        if (-not $plan -or $plan.schemaVersion -ne 1) { throw '必須検証の設定形式が不正です。' }
    }
    . (Join-Path $repositoryRoot 'tools/game-test/GameTest.Common.ps1')
    . (Join-Path $repositoryRoot 'tools/game-test/GameTest.Build.ps1')
    $commitCheck = $gitWrite -and $gitWrite.action -eq 'commit'
    $workDirectories = @()
    if (-not $reviewOnly -and $plan -and $plan.PSObject.Properties['workDirectories']) {
        $workRoots = @($script:GameTestArtifactRoot,(Join-Path $repositoryRoot 'tools/asset-authoring/workspace'))
        foreach ($directory in @($plan.workDirectories)) {
            $directory = Get-GtPath $directory
            if (-not @($workRoots | Where-Object { $directory -ne $_ -and (Test-GtWithin $directory $_) }).Count) {
                throw '継続作業の保持先は、生成物の管理フォルダー内へ指定してください。'
            }
            Assert-GtPlainPath $directory
            if (-not [IO.Directory]::Exists($directory)) { throw "継続作業の保持先が存在しません：$directory" }
            $workDirectories += $directory
        }
        $workDirectories = @($workDirectories | Sort-Object -Unique)
    }
    if ($plan) {
        $evidenceRoot = Get-GtPath $plan.artifactRoot
        if (-not (Test-GtWithin $evidenceRoot $script:GameTestArtifactRoot) -or $evidenceRoot -eq $script:GameTestArtifactRoot) { throw '必須検証の証跡先が不正です。' }
        Assert-GtPlainPath $evidenceRoot
        $cachePath = Join-Path $evidenceRoot 'RequiredChecks.json'
        if (-not $reviewOnly) {
            [void][IO.Directory]::CreateDirectory($evidenceRoot)
            $script:logPath = Join-Path $evidenceRoot 'RequiredChecks.log'
            $lease = [IO.File]::Open((Join-Path $evidenceRoot 'RequiredChecks.lock'),[IO.FileMode]::OpenOrCreate,[IO.FileAccess]::ReadWrite,[IO.FileShare]::None)
        }
        $cached = if ([IO.File]::Exists($cachePath)) { Read-GtObject $cachePath } else { $null }
        if ($reviewOnly -and (-not $cached -or $cached.status -ne 'PASS')) {
            throw '正式ビルドと実機検証の成功記録がありません。'
        }
    }
    Push-Location -LiteralPath $repositoryRoot
    try {
        [void](Invoke-CheckProcess 'git' @('diff','--cached','--check'))
        $head = [string](Invoke-GtGit @('rev-parse','HEAD'))
        $previousPreference = $ErrorActionPreference
        try { $ErrorActionPreference = 'Continue'; & git rev-parse --verify '@{upstream}' 2>$null | Out-Null; $hasUpstream = $LASTEXITCODE -eq 0 }
        finally { $ErrorActionPreference = $previousPreference }
        $base = if ($hasUpstream) { [string](Invoke-GtGit @('merge-base','HEAD','@{upstream}')) } else { $head }
        if ($commitCheck) {
            $comparison = if ($gitWrite.amend) { 'HEAD^' } else { 'HEAD' }
            Assert-GtStagedModelDistribution $comparison
        } elseif ($gitWrite -and $gitWrite.action -eq 'push') {
            $publishedCommit = if (-not $gitWrite.tagOnly) { $head } else { '' }
            Assert-GtModelDistributionChange @(Invoke-GtGit @('diff','--name-only',$base,$head,'--')) $publishedCommit `
                -PackageInputs @(Invoke-GtGit @('diff','--name-only','--diff-filter=ACMRT',$base,$head,'--','SolastaUnfinishedBusiness/'))
        }
        $translationArguments = @('-NoLogo','-NoProfile','-NonInteractive','-ExecutionPolicy','Bypass','-File',
            (Join-Path $repositoryRoot 'tools/localization/Test-Translations.ps1'),'-RepositoryRoot',$repositoryRoot,'-BaseCommit',$base)
        if ($plan -and $plan.PSObject.Properties['translations']) {
            Assert-GtProperties $plan.translations @('japaneseGlossaryPath','terminologyReportPath') @('japaneseGlossaryPath','terminologyReportPath')
            $translationArguments += @('-JapaneseGlossaryPath',$plan.translations.japaneseGlossaryPath,
                '-TerminologyReportPath',$plan.translations.terminologyReportPath)
        }
        if ($commitCheck) {
            [void](Invoke-CheckProcess 'powershell.exe' ($translationArguments + '-Staged'))
        }
        # Clones without a local game plan still check the actual staged content.
        if (-not $plan) { exit 0 }
        if ($commitCheck) {
            $buildPaths = @('SolastaUnfinishedBusiness/','lib/','SolastaFiles/','*.sln','Directory.Build.*','Directory.Packages.props',
                'tools/CustomBuildLocal/BuildCustomLocalPackage.cmd','tools/CustomBuildLocal/internal/')
            $stagedInputs = @(Invoke-GtGit (@('diff','--cached','--name-only',$comparison,'--') + $buildPaths))
            if ($stagedInputs.Count) {
                $outsideIndex = @(Invoke-GtGit (@('diff','--name-only','--') + $buildPaths))
                $outsideIndex += @(Invoke-GtGit (@('ls-files','--others','--exclude-standard','--') + $buildPaths))
                if ($outsideIndex.Count) {
                    throw ("正式ビルドの入力に未ステージの変更があります。" + [Environment]::NewLine +
                        ($outsideIndex -join [Environment]::NewLine))
                }
            }
            if ($GitCommit) {
                # The worktree build opens another checkout. Do not pass the
                # pre-commit index or other repository-local Git environment to it.
                foreach ($variable in @(Invoke-GtGit @('rev-parse','--local-env-vars'))) {
                    [Environment]::SetEnvironmentVariable($variable,$null,'Process')
                }
            }
        }
        [void](Invoke-CheckProcess 'git' @('-c','core.safecrlf=false','diff','--check'))
        $scriptFiles = @(Invoke-GtGit @('diff',$base,'--name-only','--diff-filter=ACMR','--','*.ps1'))
        $scriptFiles += @(Invoke-GtGit @('ls-files','--others','--exclude-standard','--','*.ps1'))
        $maintainedScripts = @('tools/CustomBuildLocal/Invoke-RequiredChecks.ps1','tools/CustomBuildLocal/Test-RequiredChecks.ps1',
            'tools/localization/Test-Translations.ps1','tools/localization/Test-TranslationChecks.ps1')
        $scriptFiles += $maintainedScripts
        $scriptInputs = @(foreach ($scriptFile in @($scriptFiles | Sort-Object -Unique)) {
            $fullPath = Join-Path $repositoryRoot $scriptFile
            if ([IO.File]::Exists($fullPath)) { [ordered]@{path=$scriptFile;sha256=(Get-GtHash $fullPath)} }
        })
        $contractFiles = $maintainedScripts + 'tools/game-test/GameTest.Common.ps1' + 'tools/game-test/GameTest.Build.ps1' +
            'tools/CustomBuildLocal/internal/PackagedBlenderModels.ps1' + 'SolastaUnfinishedBusiness/BlenderModels.Packaging.props' +
            @(Invoke-GtGit @('ls-files','--','tools/localization/*.py'))
        $contractSources = @($contractFiles | Sort-Object -Unique | ForEach-Object { [ordered]@{path=$_;sha256=(Get-GtHash (Join-Path $repositoryRoot $_))} })
        $analyzer = if ($plan.PSObject.Properties['scriptAnalyzer']) { $plan.scriptAnalyzer } else { 'PSScriptAnalyzer' }
        $glossaryHash = if ($plan.PSObject.Properties['translations']) { Get-GtHash $plan.translations.japaneseGlossaryPath }
        $staticInputs = [ordered]@{translations=$translationArguments;glossarySha256=$glossaryHash;analyzer=$analyzer;
            scripts=$scriptInputs;contracts=$contractSources}
        $environment = Get-GtEnvironment $plan.gameExe
        $cachedSourceCurrent = $cached -and $cached.status -eq 'PASS' -and (Test-GtSourceContent $cached.source $environment.source)
        $staticCurrent = $cachedSourceCurrent -and $cached.PSObject.Properties['staticInputs'] -and
            ($cached.staticInputs | ConvertTo-Json -Depth 6 -Compress) -ceq ($staticInputs | ConvertTo-Json -Depth 6 -Compress)
        if (-not $staticCurrent) {
            if ($reviewOnly) { throw '現在の検証入力に対応する静的検証の成功記録がありません。' }
            [void](Invoke-CheckProcess 'powershell.exe' $translationArguments)
            Import-Module $analyzer -ErrorAction Stop
            $analysis = @(foreach ($scriptFile in $scriptInputs.path) {
                Invoke-ScriptAnalyzer -Path (Join-Path $repositoryRoot $scriptFile) -Severity Warning,Error
            })
            Write-GtJson (Join-Path $evidenceRoot 'ScriptAnalysis.json') ([ordered]@{warningsAndErrors=$analysis.Count;files=@($scriptInputs.path);findings=@($analysis | Select-Object ScriptName,Line,RuleName,Message)})
            if ($analysis.Count -gt 0) { throw (($analysis | ForEach-Object { "$($_.ScriptName):$($_.Line) $($_.RuleName): $($_.Message)" }) -join "`n") }
            $contractPath = Join-Path $evidenceRoot 'VerificationContracts.json'
            $contracts = if ([IO.File]::Exists($contractPath)) { Read-GtObject $contractPath } else { $null }
            if (-not $contracts -or $contracts.status -ne 'PASS' -or
                ($contracts.sources | ConvertTo-Json -Compress) -cne ($contractSources | ConvertTo-Json -Compress)) {
                foreach ($testScript in @('tools/CustomBuildLocal/Test-RequiredChecks.ps1','tools/localization/Test-TranslationChecks.ps1')) {
                    [void](Invoke-CheckProcess 'powershell.exe' @('-NoLogo','-NoProfile','-NonInteractive','-ExecutionPolicy','Bypass','-File',(Join-Path $repositoryRoot $testScript)))
                }
                Write-GtJson $contractPath ([ordered]@{status='PASS';sources=$contractSources;utc=[datetime]::UtcNow.ToString('O')})
            }
        }
        $zipPath = Join-Path $script:GameTestBuildRoot 'SolastaUnfinishedBusiness.zip'
        if ($reviewOnly) {
            if (-not $cachedSourceCurrent -or -not $cached.PSObject.Properties['buildReceiptSha256']) {
                throw '現在のソースに対応する正式ビルドの成功記録がありません。'
            }
            $buildDirectory = $cached.buildDirectory
            $buildPath = Join-Path $buildDirectory 'Build.json'
            if (-not [IO.File]::Exists($buildPath) -or (Get-GtHash $buildPath) -ine $cached.buildReceiptSha256) {
                throw '正式ビルドの成功記録が移動または変更されています。'
            }
            $build = Read-GtObject $buildPath
            if (-not (Test-GtBuildEnvironment $build.environment $environment)) {
                throw '正式ビルド時からゲームまたはビルド入力が変更されています。'
            }
        } else {
            $lastCompleted = Get-GtLastCompletedBuild (Join-Path $script:GameTestArtifactRoot 'LastCompletedBuild.json') '' ([datetime]::UtcNow)
            $candidates = @(if ($cachedSourceCurrent) { $cached.buildDirectory }
                if ($lastCompleted) { $lastCompleted.path }
                $plan.buildDirectory)
            $reusable = Find-GtVerifiedBuild $environment $candidates
            if ($reusable) {
                $build = $reusable.receipt
                $buildDirectory = $reusable.path
            } else {
                $output = Invoke-CheckProcess 'powershell.exe' @('-NoLogo','-NoProfile','-NonInteractive','-ExecutionPolicy','Bypass','-File',
                    (Join-Path $repositoryRoot 'tools/game-test/New-GameTestBuild.ps1'),'-GameExePath',$plan.gameExe,'-EvidenceRoot',(Join-Path $evidenceRoot 'Builds'))
                $buildDirectory = [string]($output | Select-Object -Last 1)
                $build = Read-GtObject (Join-Path $buildDirectory 'Build.json')
                if ($build.status -ne 'PASS') { throw '正式ビルドが成功していません。' }
            }
        }
        $nativePath = $plan.native.result
        if ($cachedSourceCurrent) { $nativePath = $cached.nativeResult }
        $inputCase = Read-GtObject $plan.native.casePath
        $saveScenario = $true
        if ($plan.native.PSObject.Properties['saveScenario']) {
            $saveScenario = $plan.native.saveScenario
            if ($saveScenario -isnot [bool]) { throw 'Save scenario selection must be a Boolean.' }
        }
        $observation = $inputCase.observation.enabled
        if ($observation -isnot [bool]) { throw 'Observation selection must be a Boolean.' }
        $nativeFiles = @($plan.native.casePath,$plan.native.validator) + @($plan.native.sources) + @($plan.native.references)
        if ($inputCase.operation.PSObject.Properties['inventoryInputsPath']) {
            $inventoryInputs = Get-GtPath $inputCase.operation.inventoryInputsPath
            if ((Get-GtHash $inventoryInputs) -ine $inputCase.operation.inventoryInputsSha256) {
                throw '実ゲーム検証の入力がケースに記録された内容と一致していません。'
            }
            $nativeFiles += $inventoryInputs
        }
        if ($inputCase.initialState.PSObject.Properties['settingsFile']) { $nativeFiles += $inputCase.initialState.settingsFile }
        if ($inputCase.initialState.PSObject.Properties['savePath']) { $nativeFiles += $inputCase.initialState.savePath }
        if ($inputCase.initialState.PSObject.Properties['nativePreferences']) { $nativeFiles += @($inputCase.initialState.nativePreferences | ForEach-Object path) }
        $nativeInputs = [ordered]@{adapter=$plan.native.adapter;type=$plan.native.type;saveScenario=$saveScenario;observation=$observation;files=@($nativeFiles | Sort-Object -Unique | ForEach-Object { [ordered]@{path=$_;sha256=(Get-GtHash $_)} })}
        if ($plan.native.PSObject.Properties['requirements']) { $nativeInputs['requirements'] = $plan.native.requirements }
        $native = if ([IO.File]::Exists($nativePath)) { Read-GtObject $nativePath } else { $null }
        $nativeBuildPath = if ($native) { Join-Path (Split-Path -Parent $nativePath) 'Build.json' } else { $null }
        $testedBuild = if ($nativeBuildPath -and [IO.File]::Exists($nativeBuildPath)) { Read-GtObject $nativeBuildPath } else { $null }
        $nativeValid = $native -and $native.status -eq 'PASS' -and $native.restored -and $testedBuild -and (Test-PackageMatch $testedBuild $build) -and
            $testedBuild.environment.gameSha256 -ieq $environment.gameSha256 -and
            ($testedBuild.environment.assemblies | ConvertTo-Json -Depth 8 -Compress) -ceq ($environment.assemblies | ConvertTo-Json -Depth 8 -Compress)
        $nativeValid = $nativeValid -and $cached -and $cached.PSObject.Properties['nativeInputs'] -and
            ($cached.nativeInputs | ConvertTo-Json -Depth 6 -Compress) -ceq ($nativeInputs | ConvertTo-Json -Depth 6 -Compress)
        if ($nativeValid) {
            foreach ($source in $native.toolSources) {
                if (-not [IO.File]::Exists($source.path) -or (Get-GtHash $source.path) -ine $source.sha256) { $nativeValid = $false; break }
            }
        }
        if (-not $nativeValid) {
            if ($reviewOnly) { throw '現在のビルドと検証入力に対応する実機検証の成功記録がありません。' }
            $gameDirectory = Split-Path -Parent $plan.gameExe
            # Array parameters are bound in a child PowerShell script, not flattened by -File.
            $runnerPath = Join-Path $evidenceRoot 'RunRequiredNative.ps1'
            $runner = @'
$ErrorActionPreference = 'Stop'
try {
    $plan = Get-Content -LiteralPath $args[0] -Raw | ConvertFrom-Json
    $native = @{
        CasePath = $plan.casePath
        BuildDirectory = $plan.buildDirectory
        GameExePath = $plan.gameExe
        AuthorizedGameDirectory = $plan.gameDirectory
        EvidenceRoot = $plan.evidenceRoot
        ScenarioAdapter = $plan.adapter
        ScenarioSource = @($plan.sources)
        ScenarioType = $plan.type
        ScenarioValidator = $plan.validator
        ScenarioReferencePath = @($plan.references)
        ScenarioObservation = $plan.observation
        ScenarioSaveScenario = $plan.saveScenario
        StorageReferencePath = $plan.storageReference
        Deploy = $true
        Launch = $true
        RequireNonInputDesktop = $true
    }
    & $plan.runner @native
} catch {
    [Console]::Error.WriteLine(($_ | Out-String).Trim())
    exit 1
}
'@
            [IO.File]::WriteAllText($runnerPath,$runner,[Text.UTF8Encoding]::new($true))
            $runPlanPath = Join-Path $evidenceRoot 'RequiredNative.json'
            $storageReference = Join-Path $evidenceRoot 'NativeStorageReferences.json'
            Write-GtJson $storageReference ([ordered]@{schemaVersion=1;paths=$workDirectories})
            Write-GtJson $runPlanPath ([ordered]@{
                runner=(Join-Path $repositoryRoot 'tools/game-test/Invoke-GameTest.ps1')
                casePath=$plan.native.casePath;buildDirectory=$buildDirectory;gameExe=$plan.gameExe
                gameDirectory=$gameDirectory;evidenceRoot=$plan.native.evidenceRoot;adapter=$plan.native.adapter
                sources=$plan.native.sources;type=$plan.native.type;validator=$plan.native.validator
                references=$plan.native.references;observation=$observation;saveScenario=$saveScenario
                storageReference=$storageReference
            })
            $output = Invoke-CheckProcess 'powershell.exe' @('-NoLogo','-NoProfile','-NonInteractive','-ExecutionPolicy','Bypass','-File',$runnerPath,$runPlanPath)
            $nativeDirectory = [string]($output | Select-Object -Last 1)
            $nativePath = Join-Path $nativeDirectory 'Result.json'
            $native = Read-GtObject $nativePath
            if ($native.status -ne 'PASS' -or -not $native.restored) { throw '実ゲーム検証または復元が完了していません。' }
        }
        if ($plan.native.PSObject.Properties['requirements']) {
            Assert-GtRequiredEvidence (Split-Path -Parent $nativePath) $plan.native.requirements
        }
        if ((Get-GtHash $zipPath) -ine $build.zipSha256) { throw '配布ZIPと正式ビルドの内容が一致していません。' }
        if ($reviewOnly) {
            $modelRoots = @('tools/blender-models/', 'SolastaUnfinishedBusiness/BlenderModels/',
                'SolastaUnfinishedBusiness/Resources/')
            $staged = @(Invoke-GtGit (@('diff','--cached','--name-only','--') + $modelRoots))
            $modified = @(Invoke-GtGit (@('diff','--name-only','--') + $modelRoots))
            $untracked = @(Invoke-GtGit (@('ls-files','--others','--exclude-standard','--') + $modelRoots))
            $pending = @($staged + $modified + $untracked | Sort-Object -Unique)
            $packageInputs = @($pending | Where-Object { [IO.File]::Exists((Join-Path $repositoryRoot $_)) })
            Assert-GtModelDistributionChange $pending -PackageInputs $packageInputs -RequirePublishedCommit
            Assert-GtModelDistributionChange @(Invoke-GtGit @('diff','--name-only',$base,$head,'--')) $head `
                -PackageInputs @(Invoke-GtGit @('diff','--name-only','--diff-filter=ACMRT',$base,$head,'--','SolastaUnfinishedBusiness/'))
            Write-Output '{}'
            exit 0
        }
        $resourceBaseline = if ($plan.PSObject.Properties['resourceBaseline'] -and $plan.resourceBaseline) {
            Get-GtPath $plan.resourceBaseline
        }
        $cleanupPlan = Join-Path $evidenceRoot 'RequiredCleanup.json'
        $cleanupSourcePaths = @($PSCommandPath,(Join-Path $repositoryRoot 'tools/Clear-ToolStorage.ps1'),
            (Join-Path $repositoryRoot 'tools/game-test/Clear-GameTestArtifacts.ps1'),
            (Join-Path $repositoryRoot 'tools/game-test/GameTest.Common.ps1'),
            (Join-Path $repositoryRoot 'tools/asset-authoring/resource_storage.py'),
            (Join-Path $repositoryRoot 'tools/asset-authoring/UnityAssetBuild/BackgroundEditor.ps1'))
        if ($resourceBaseline) { $cleanupSourcePaths += $resourceBaseline }
        $cleanupSources = @($cleanupSourcePaths | ForEach-Object { [ordered]@{path=$_;sha256=(Get-GtHash $_)} })
        # Wrapper changes revalidate the check contracts; cleanup reuse follows its own owners.
        $cleanupOwners = @($cleanupSources | Where-Object { $_.path -ine $PSCommandPath })
        $workspaceActivity = @('StorageReferences.json','AuthoringActivity.json' |
            ForEach-Object { Join-Path $script:GameTestArtifactRoot $_ })
        $verificationActivity = @('LastCompletedBuild.json','VerificationActivity.json' |
            ForEach-Object { Join-Path $script:GameTestArtifactRoot $_ })
        $storageRoot = Join-Path $script:GameTestArtifactRoot 'ToolStorage'
        $storageCatalog = if ($resourceBaseline) { Get-GtHash $resourceBaseline } else {
            $modelDirectory = Join-Path $repositoryRoot 'SolastaUnfinishedBusiness/BlenderModels/CharacterModels'
            $packIndex = Join-Path $modelDirectory 'CharacterModels.packs.json'
            $modelManifest = Join-Path $modelDirectory 'CharacterModels.manifest.json'
            if ([IO.File]::Exists($packIndex)) { (Read-GtObject $packIndex).catalogSha256 }
            elseif ([IO.File]::Exists($modelManifest)) { Get-GtHash $modelManifest }
        }
        $cleanupResult = $null
        if ($cached -and $cached.PSObject.Properties['cleanupResult'] -and $cached.cleanupResult -and
            $cached.cleanupResult.PSObject.Properties['path']) {
            $cleanupResult = Read-StorageCleanupEvidence $cached.cleanupResult.path $storageRoot
        }
        if (-not $cleanupResult -and $cached -and [IO.File]::Exists($cleanupPlan)) {
            # Earlier gates logged the applied report without keeping its identity in the cache.
            $loggedReport = Get-Content -LiteralPath $script:logPath -Tail 300 | Where-Object {
                $_.StartsWith($storageRoot + [IO.Path]::DirectorySeparatorChar,[StringComparison]::OrdinalIgnoreCase) -and
                $_.EndsWith([IO.Path]::DirectorySeparatorChar + 'Result.json',[StringComparison]::Ordinal)
            } | Select-Object -Last 1
            $previousResult = Read-StorageCleanupEvidence $loggedReport $storageRoot
            if ($previousResult -and $previousResult.reusableUtc -and
                (ConvertTo-GtUtcDate $previousResult.startedUtc) -ge [IO.File]::GetLastWriteTimeUtc($cleanupPlan) -and
                (ConvertTo-GtUtcDate $previousResult.completedUtc) -le (ConvertTo-GtUtcDate $cached.utc)) {
                $cleanupResult = $previousResult
                $cached.cleanupCompletedUtc = $cleanupResult.reusableUtc
            }
        }
        $cleanupCurrent = $storageCatalog -and $cleanupResult -and $cleanupResult.reusableUtc -and $cleanupResult.verificationLimitBytes -gt 0 -and
            $cleanupResult.catalogSha256 -ieq $storageCatalog -and
            (Test-GtStorageCleanupCurrent $cached $PSCommandPath $cleanupOwners $workDirectories $workspaceActivity)
        $cleanupCompletedUtc = if ($cleanupCurrent) { $cached.cleanupCompletedUtc } else { $null }
        $verificationCleanup = $null
        if ($cleanupCurrent -and $cached.PSObject.Properties['verificationCleanup'] -and $cached.verificationCleanup -and
            $cached.verificationCleanup.PSObject.Properties['path']) {
            $verificationCleanup = Read-VerificationCleanupEvidence $cached.verificationCleanup.path $script:GameTestArtifactRoot $cleanupResult.verificationLimitBytes
        }
        $verificationCompletedUtc = if ($verificationCleanup) { $verificationCleanup.utc } else { $cleanupCompletedUtc }
        $cleanupScope = Get-RequiredCleanupScope $cleanupCurrent $verificationCompletedUtc $verificationActivity
        $receipt = [ordered]@{schemaVersion=1;status='PASS';utc=[datetime]::UtcNow.ToString('O');buildDirectory=$buildDirectory;
            buildReceiptSha256=(Get-GtHash (Join-Path $buildDirectory 'Build.json'));staticInputs=$staticInputs;
            nativeResult=$nativePath;nativeInputs=$nativeInputs;source=$environment.source;packageSha256=$build.zipSha256;
            event=$eventName;workDirectories=$workDirectories;cleanupSources=$cleanupSources;
            cleanupCompletedUtc=$cleanupCompletedUtc;cleanupResult=$cleanupResult;verificationCleanup=$verificationCleanup}
        # Keep successful build and runtime receipts if cleanup is interrupted.
        Write-GtJson $cachePath $receipt
        if ($eventName -eq 'Manual' -and $cleanupScope -ne 'None') {
            $cleanupPath = Join-Path $evidenceRoot 'RunRequiredCleanup.ps1'
            $cleanup = @'
$p = Get-Content -LiteralPath $args[0] -Raw | ConvertFrom-Json
$arguments = @{PreserveDirectory = @($p.preserve); Apply = $true; PassThru = $true}
if ($p.verificationOnly) {
    $result = & $p.verificationRunner @arguments -PruneSuperseded -MaxRetainedBytes $p.verificationLimitBytes
    $result.path
} else {
    if ($p.resourceBaseline) { $arguments.ResourceBaseline = $p.resourceBaseline }
    & $p.workspaceRunner @arguments
}
'@
            [IO.File]::WriteAllText($cleanupPath,$cleanup,[Text.UTF8Encoding]::new($true))
            $preserve = @($buildDirectory,(Split-Path -Parent $nativePath)) + $workDirectories
            if ($cleanupResult -and $cleanupResult.reusableUtc) { $preserve += Split-Path -Parent $cleanupResult.path }
            Write-GtJson $cleanupPlan ([ordered]@{workspaceRunner=(Join-Path $repositoryRoot 'tools/Clear-ToolStorage.ps1');
                verificationRunner=(Join-Path $repositoryRoot 'tools/game-test/Clear-GameTestArtifacts.ps1');
                verificationOnly=($cleanupScope -eq 'Verification');
                verificationLimitBytes=$(if ($cleanupCurrent) { $cleanupResult.verificationLimitBytes });
                preserve=$preserve;resourceBaseline=$resourceBaseline})
            $cleanupOutput = @(Invoke-CheckProcess 'powershell.exe' @('-NoLogo','-NoProfile','-NonInteractive','-ExecutionPolicy','Bypass','-File',$cleanupPath,$cleanupPlan))
            $reportPath = $cleanupOutput | Select-Object -Last 1
            if ($cleanupScope -eq 'Verification') {
                $receipt.verificationCleanup = Read-VerificationCleanupEvidence $reportPath $script:GameTestArtifactRoot $cleanupResult.verificationLimitBytes
                if (-not $receipt.verificationCleanup) { throw "実機検証の生成物の整理が未完了です。$reportPath" }
            } else {
                $receipt.cleanupResult = Read-StorageCleanupEvidence $reportPath $storageRoot
                if ($storageCatalog -and $receipt.cleanupResult -and $receipt.cleanupResult.catalogSha256 -ieq $storageCatalog) {
                    $receipt.cleanupCompletedUtc = $receipt.cleanupResult.reusableUtc
                }
            }
            Write-GtJson $cachePath $receipt
            if (-not $receipt.cleanupCompletedUtc) {
                $reportPath = if ($receipt.cleanupResult) { $receipt.cleanupResult.path } else { $script:logPath }
                throw "生成物の整理が未完了です。$reportPath"
            }
        }
        if ($CodexHook) { Write-Output '{}' } else { Write-Output "必須検証成功: $cachePath" }
    } finally { Pop-Location }
    exit 0
} catch {
    $reason = '必須検証に失敗しました。' + $_.Exception.Message
    if ($CodexHook -and $eventName -eq 'PreToolUse') {
        @{hookSpecificOutput=@{hookEventName='PreToolUse';permissionDecision='deny';permissionDecisionReason=$reason}} | ConvertTo-Json -Depth 5 -Compress
    } elseif ($CodexHook) { @{decision='block';reason=$reason} | ConvertTo-Json -Compress }
    else { [Console]::Error.WriteLine($reason) }
    if ($CodexHook) { exit 0 }
    exit 1
} finally { if ($lease) { $lease.Dispose() } }
