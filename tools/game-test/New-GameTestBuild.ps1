[CmdletBinding()]
param(
    [Parameter(Mandatory=$true)][string]$GameExePath,
    [string]$TargetCommit='HEAD',
    [string]$EvidenceRoot,
    [switch]$ReuseVerifiedBuild,
    [switch]$KeepPackageArchive,
    [switch]$KeepStagedAssets,
    [string[]]$StorageReferencePath=@()
)
. (Join-Path $PSScriptRoot 'GameTest.Common.ps1')
. (Join-Path $PSScriptRoot 'GameTest.Build.ps1')
if (-not $EvidenceRoot) { $EvidenceRoot = $script:GameTestArtifactRoot }
$directory = $null
$result = [ordered]@{ schemaVersion=1; status='ERROR'; reason='Build has not completed.'; startedUtc=[datetime]::UtcNow.ToString('O'); stage='Stage/SolastaUnfinishedBusiness'; environment=$null; manifest=@() }
$operationLock = $null
$output = Join-Path $script:GameTestBuildRoot 'Output/SolastaUnfinishedBusiness'
$zip = Join-Path $script:GameTestBuildRoot 'SolastaUnfinishedBusiness.zip'
try {
    $operationLock = Enter-GtLock
    $result.environment = Get-GtEnvironment $GameExePath $TargetCommit
    if ($ReuseVerifiedBuild) {
        $index = Join-Path $script:GameTestArtifactRoot 'LastCompletedBuild.json'
        $previous = Get-GtLastCompletedBuild $index '' (ConvertTo-GtUtcDate $result.startedUtc)
        $reusable = if ($previous) {
            Find-GtVerifiedBuild $result.environment @($previous.path) -KeepPackageArchive:$KeepPackageArchive
        }
        if ($reusable) {
            Write-Information "Reused build directory: $($reusable.path)" -InformationAction Continue
            return $reusable.path
        }
    }
    $directory = New-GtDirectory $EvidenceRoot 'Build'
    # The formal wrapper overrides SolastaInstallDir with its disposable reference snapshot.
    $wrapper = Join-Path $script:GameTestBuildRoot 'BuildCustomLocalPackage.cmd'
    Assert-GtFile $wrapper
    # The child wrapper owns the same lock while it changes the formal output.
    $operationLock.ReleaseMutex()
    $operationLock.Dispose()
    $operationLock = $null
    $previousErrorPreference = $ErrorActionPreference
    try {
        # Windows PowerShell treats native stderr (including Git warnings) as errors.
        # Keep all diagnostics in the log and use the wrapper's exit code for failure.
        $ErrorActionPreference = 'Continue'
        & $wrapper *> (Join-Path $directory 'Build.log')
        $buildExitCode = $LASTEXITCODE
    }
    finally { $ErrorActionPreference = $previousErrorPreference }
    $operationLock = Enter-GtLock
    if ($buildExitCode -ne 0) { throw "Package build failed with exit code $buildExitCode. See Build.log." }
    $after = Get-GtSourceIdentity $TargetCommit
    if (-not (Test-GtSourceContent -Expected $result.environment.source -Actual $after)) { throw 'Source changed during the build. Build again after edits finish.' }
    foreach ($buildInput in $result.environment.buildInputs) { if ((Get-GtHash $buildInput.path) -ne $buildInput.sha256) { throw 'The build wrapper or runtime patch changed during the build.' } }
    Assert-GtFile (Join-Path $output 'SolastaUnfinishedBusiness.dll')
    $result.manifest = @(Get-GtManifest $output)
    $stage = Join-Path $directory $result.stage
    $result['stageStorage'] = Copy-GtBuildStage $output $directory $result.manifest (ConvertTo-GtUtcDate $result.startedUtc)
    Assert-GtManifest $stage $result.manifest
    $result['zipSha256'] = Get-GtHash $zip
    $result['packageArchive'] = $null
    if ($KeepPackageArchive) {
        Copy-GtFile $zip (Join-Path $directory 'SolastaUnfinishedBusiness.zip')
        $result.packageArchive = 'SolastaUnfinishedBusiness.zip'
    }
    $result['builtUbSha256'] = Get-GtHash (Join-Path $stage 'SolastaUnfinishedBusiness.dll')
    $result['packageInfo'] = Read-GtObject (Join-Path $stage 'Info.json')
    $result.status = 'PASS'; $result.reason = 'Formal package build and staging hash verification succeeded.'
}
catch {
    $result.reason = $_.Exception.Message
    if (-not $directory) { $directory = New-GtDirectory $EvidenceRoot 'Build' }
    $_ | Out-String | Set-Content -LiteralPath (Join-Path $directory 'Build-error.log') -Encoding UTF8
}
finally {
    try {
        if ($directory) {
            $result['completedUtc'] = [datetime]::UtcNow.ToString('O')
            $receipt = Join-Path $directory 'Build.json'
            Write-GtJson $receipt $result
            if ($result.status -eq 'PASS') {
                try {
                    Write-GtJson (Join-Path $script:GameTestArtifactRoot 'LastCompletedBuild.json') @{schemaVersion=1;
                        directory=$directory;receiptSha256=Get-GtHash $receipt}
                } catch { Write-Warning ('The completed build could not be registered for reuse. ' + $_.Exception.Message) }
            }
        }
    } finally {
        if ($null -ne $operationLock) { $operationLock.ReleaseMutex(); $operationLock.Dispose() }
    }
}
if ($result.status -ne 'PASS') { throw $result.reason }
if(-not $KeepStagedAssets){
    try { Write-GtJson (Join-Path $directory 'BuildAssetRetention.json') (Clear-GtSupersededBuildAssets -BuildDirectory $directory -ReferencePath $StorageReferencePath) }
    catch { Write-Warning ('Staged model assets were retained: '+$_.Exception.Message) }
}
Write-Information "Build directory: $directory" -InformationAction Continue
$directory
