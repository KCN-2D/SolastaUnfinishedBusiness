[CmdletBinding(DefaultParameterSetName='Retirement')]
param(
    [string]$PythonPath,
    [string]$EvidenceRoot,
    [Parameter(ParameterSetName='Retirement')]
    [string]$ResourceBaseline,
    [Parameter(ParameterSetName='Retirement')]
    [string[]]$PreserveDirectory=@(),
    [Parameter(ParameterSetName='Retirement')]
    [ValidateRange(1,10)][int]$KeepAcceptedCatalogs=2,
    [Parameter(ParameterSetName='Retirement')]
    [ValidateRange(0,36500)][double]$MaxTestAgeDays=0,
    [Parameter(ParameterSetName='Retirement')]
    [ValidateRange(0,9223372036854775807)][long]$MaxTestBytes=40000000000,
    [Parameter(ParameterSetName='Retirement')]
    [switch]$Apply,
    [Parameter(Mandatory,ParameterSetName='Inventory')]
    [switch]$InventoryOnly,
    [Parameter(ParameterSetName='Inventory')]
    [string]$InventoryDirectory,
    [switch]$PassThru
)
$ErrorActionPreference='Stop'
. (Join-Path $PSScriptRoot 'game-test/GameTest.Common.ps1')

function Get-ToolAuthoringProject([string]$Root){
    if(-not[IO.Directory]::Exists($Root)){return}
    $pending=[Collections.Generic.Stack[string]]::new();$pending.Push((Get-GtPath $Root))
    while($pending.Count){
        $directory=$pending.Pop();Assert-GtPlainPath $directory
        $marker=Join-Path $directory '.solasta-asset-authoring-project'
        if([IO.File]::Exists($marker)){Assert-GtPlainPath $marker}
        if([IO.File]::Exists($marker) -and [IO.File]::ReadAllText($marker).Trim() -ceq 'SolastaUBAssetAuthoring:UnityProject:1'){
            $directory
            # Generated Assets and Library belong to this project. They cannot
            # declare additional cleanup roots inside the parent's ownership.
            continue
        }
        foreach($child in [IO.Directory]::EnumerateDirectories($directory)){
            if(([IO.File]::GetAttributes($child) -band [IO.FileAttributes]::ReparsePoint) -eq 0){$pending.Push($child)}
        }
    }
}
if(-not $PythonPath){$PythonPath=Join-Path $PSScriptRoot 'asset-authoring/workspace/Python/Scripts/python.exe'}
if(-not $EvidenceRoot){$EvidenceRoot=Join-Path $script:GameTestArtifactRoot 'ToolStorage'}
$evidence=Get-GtPath $EvidenceRoot
if(-not(Test-GtWithin $evidence $script:GameTestArtifactRoot)){throw 'Storage reports must be inside game-test/artifacts.'}
Assert-GtPlainPath $evidence
if($Apply){
    foreach($name in @('Solasta','Unity','blender')){
        $state=Get-VerificationProcessState -Name $name
        if(-not $state.querySucceeded -or $state.matches.Count){throw "Storage cleanup requires a verified stopped $name process."}
    }
}
$storageLock=Enter-GtLock
$operation=New-GtDirectory $evidence 'ToolStorage'
$pythonAvailable=Test-Path -LiteralPath $PythonPath -PathType Leaf
function Invoke-ResourceStorageStage([string]$LogName,[string[]]$StageArguments) {
    $ErrorActionPreference='Continue'
    & $PythonPath (Join-Path $PSScriptRoot 'asset-authoring/resource_storage.py') --output $operation @StageArguments *> (Join-Path $operation $LogName)
    if($LASTEXITCODE -ne 0){throw "Resource storage stage failed. See $LogName."}
}
$freeBefore=([IO.DriveInfo]::new([IO.Path]::GetPathRoot($script:GameTestRepo))).AvailableFreeSpace
$report=[ordered]@{schemaVersion=1;kind='tool-storage';evidenceDirectory=$operation;status='running';applied=[bool]$Apply;startedUtc=[datetime]::UtcNow.ToString('O');
    availableBytesBefore=$freeBefore;availableBytesAfter=$null;availableBytesChange=$null;resourceLifecycle=$null;resourceCleanup=@();testCleanup=$null}
function Invoke-ToolInventory([string]$Directory) {
    $arguments=@('--inventory-only')
    if($Directory){$arguments+=@('--inventory-directory',(Get-GtPath $Directory))}
    Invoke-ResourceStorageStage 'StorageInventory.log' $arguments
    $report['toolInventory']=Join-Path $operation 'StorageInventory.json'
}
function Invoke-ToolStorageRetirement {
    param(
        [string]$ResourceBaseline,
        [string[]]$PreserveDirectory,
        [int]$KeepAcceptedCatalogs,
        [double]$MaxTestAgeDays,
        [long]$MaxTestBytes,
        [switch]$Apply
    )
    $arguments=@('--keep-accepted',"$KeepAcceptedCatalogs")
    if($ResourceBaseline){$arguments+=@('--retirement-baseline',(Get-GtPath $ResourceBaseline))}
    foreach($directory in $PreserveDirectory){
        $arguments+=@('--retain-directory',(Get-GtPath $directory))
    }
    if($Apply){$arguments+='--apply'}
    if($pythonAvailable){
        Invoke-ResourceStorageStage 'ResourceStorage.log' $arguments
        $lifecyclePath=Join-Path $operation 'ResourceLifecycle.json'
        $lifecycle=Read-GtObject $lifecyclePath
        $report.resourceLifecycle=[ordered]@{
            status=$lifecycle.status;path=$lifecyclePath;sha256=Get-GtHash $lifecyclePath
        }
        if($lifecycle.PSObject.Properties['adoptedManifestSha256']){
            $report.resourceLifecycle.adoptedManifestSha256=$lifecycle.adoptedManifestSha256
        }
    }else{
        $lifecycle=[pscustomobject]@{status='retained-no-authoring-environment';reason='The optional authoring Python environment is not installed.';plans=@()}
        $report.resourceLifecycle=$lifecycle
    }
    $cleanup=Join-Path $PSScriptRoot 'game-test/Clear-GameTestArtifacts.ps1'
    $operationReferences=@(if(Test-Path -LiteralPath (Join-Path $operation 'RetainedInputs.json') -PathType Leaf){Join-Path $operation 'RetainedInputs.json'})
    function Invoke-ResourceRetirement($Plans) {
        foreach($plan in $Plans){
            if($plan.files -eq 0){continue}
            & $cleanup -ArtifactRoot $plan.root -GeneratedPayloadPlanPath $plan.plan -ReferencePath $operationReferences -PreserveDirectory $PreserveDirectory -Apply:$Apply -PassThru
        }
    }
    $report.resourceCleanup+=@(Invoke-ResourceRetirement $lifecycle.plans)
    $receipts=$null
    if($pythonAvailable -and $operationReferences.Count){
        Invoke-ResourceStorageStage 'AssemblyReceiptStorage.log' @('--retired-assembly-receipts')
        $receipts=Read-GtObject (Join-Path $operation 'AssemblyReceiptLifecycle.json')
        $report['assemblyReceiptLifecycle']=$receipts
        $report.resourceCleanup+=@(Invoke-ResourceRetirement $receipts.plans)
    }
    . (Join-Path $PSScriptRoot 'asset-authoring/UnityAssetBuild/BackgroundEditor.ps1')
    $unityRoot=Join-Path $script:AssetAuthoringWorkspace 'UnityWorkspace'
    $projects=@(Get-ToolAuthoringProject $unityRoot | Sort-Object -Unique)
    $authoringReferences=$operationReferences+@(if(Test-Path -LiteralPath (Join-Path $script:GameTestArtifactRoot 'StorageReferences.json')){Join-Path $script:GameTestArtifactRoot 'StorageReferences.json'})
    $authoringPreserve=@($PreserveDirectory | Where-Object {Test-GtWithin $_ $script:AssetAuthoringWorkspace})
    $report['authoringCleanup']=@(if($projects.Count){
        $operationPaths=Clear-AssetAuthoringJobs -Project $projects -ReferencePath $authoringReferences -PreserveDirectory $authoringPreserve -KeepLatest 2 -MaxRetainedBytes 20000000000 -Apply:$Apply
        foreach($path in $operationPaths){
            $result=Read-GtObject $path
            [pscustomobject]@{path=$path;sha256=Get-GtHash $path;status=$result.status;entries=$result.actions.Count;
                logicalBytes=[long]($result.actions | Measure-Object bytes -Sum | ForEach-Object {$_.Sum});retainedBytes=$result.retainedBytes;budgetSatisfied=$result.budgetSatisfied}
        }
    })
    $report.testCleanup=& $cleanup -ArtifactRoot $script:GameTestArtifactRoot -PruneSuperseded -MaxAgeDays $MaxTestAgeDays -MaxRetainedBytes $MaxTestBytes -KeepLatestPerCase 2 -ReferencePath $operationReferences -PreserveDirectory (@($operation)+$PreserveDirectory) -Apply:$Apply -PassThru
    $testPolicy=(Read-GtObject $report.testCleanup.path).policy
    $report['testRetention']=[ordered]@{limitBytes=$MaxTestBytes;retainedBytes=$testPolicy.retainedBytes;
        budgetSatisfied=$testPolicy.budgetSatisfied}
    $report['metadataCleanup']=& $cleanup -ArtifactRoot $script:GameTestArtifactRoot -PruneReports -PruneLooseFiles -ReferencePath $operationReferences -PreserveDirectory (@($operation)+$PreserveDirectory) -Apply:$Apply -PassThru
    if($pythonAvailable){
        Invoke-ToolInventory
    }
    $issues=@(if($lifecycle.status -like 'retained-*'){
        "Resource retirement was deferred ($($lifecycle.status))."
    }
    if($receipts -and ($receipts.status -like 'retained-*' -or $receipts.unverifiedRetained.Count)){
        'Some retired assembly receipts could not be verified. See AssemblyReceiptLifecycle.json.'
    }
    if($testPolicy.budgetSatisfied -eq $false){
        "Referenced or unresolved evidence exceeds the test retention budget ($($testPolicy.retainedBytes) bytes)."
    }
    foreach($authoring in $report.authoringCleanup | Where-Object { $_.budgetSatisfied -eq $false }){
        "Referenced or unresolved authoring jobs exceed their retention budget. See $($authoring.path)."
    })
    $report.status=if($issues.Count){'INCOMPLETE'}else{'PASS'}
    if($issues.Count){$report['issues']=$issues; Write-Warning ($issues -join ' ')}
}
try{
    if($InventoryOnly){
        $report.kind='tool-storage-inventory'
        if(-not $pythonAvailable){throw 'Tool storage inventory requires the authoring Python environment.'}
        Invoke-ToolInventory -Directory $InventoryDirectory
        $report.status='PASS'
    }else{
        Invoke-ToolStorageRetirement -ResourceBaseline $ResourceBaseline -PreserveDirectory $PreserveDirectory `
            -KeepAcceptedCatalogs $KeepAcceptedCatalogs -MaxTestAgeDays $MaxTestAgeDays -MaxTestBytes $MaxTestBytes -Apply:$Apply
    }
}catch{
    $report.status='ERROR';$report.reason=$_.Exception.Message
    throw
}finally{
    $report.availableBytesAfter=([IO.DriveInfo]::new([IO.Path]::GetPathRoot($script:GameTestRepo))).AvailableFreeSpace
    $report.availableBytesChange=$report.availableBytesAfter-$freeBefore
    $report.completedUtc=[datetime]::UtcNow.ToString('O')
    try{Write-GtJson (Join-Path $operation 'Result.json') $report}
    finally{$storageLock.ReleaseMutex();$storageLock.Dispose()}
}
if($PassThru){Write-Output (Join-Path $operation 'Result.json')}
else{Write-Output "Tool storage report: $operation"}
