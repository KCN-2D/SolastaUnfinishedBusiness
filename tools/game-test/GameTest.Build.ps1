function Test-GtBuildEnvironment($Expected, $Actual) {
    try {
        return $Expected -and $Actual -and (Test-GtSourceContent $Expected.source $Actual.source) -and
            $Expected.gameExe -ieq $Actual.gameExe -and $Expected.gameSha256 -ieq $Actual.gameSha256 -and
            ($Expected.assemblies | ConvertTo-Json -Depth 8 -Compress) -ceq ($Actual.assemblies | ConvertTo-Json -Depth 8 -Compress) -and
            ($Expected.buildInputs | ConvertTo-Json -Depth 8 -Compress) -ceq ($Actual.buildInputs | ConvertTo-Json -Depth 8 -Compress) -and
            ($Expected.sdks | ConvertTo-Json -Compress) -ceq ($Actual.sdks | ConvertTo-Json -Compress)
    } catch { return $false }
}

function Find-GtVerifiedBuild($Environment, [string[]]$Candidates, [switch]$KeepPackageArchive) {
    $output = Join-Path $script:GameTestBuildRoot 'Output/SolastaUnfinishedBusiness'
    $zip = Join-Path $script:GameTestBuildRoot 'SolastaUnfinishedBusiness.zip'
    foreach ($directory in ($Candidates | Select-Object -Unique)) {
        if (-not $directory) { continue }
        $receipt = Join-Path $directory 'Build.json'
        if (-not [IO.File]::Exists($receipt)) { continue }
        $build = Read-GtObject $receipt
        if ($build.status -cne 'PASS' -or -not (Test-GtBuildEnvironment $build.environment $Environment) -or
            -not (Test-GtBuildPayload $build $directory $output $zip)) { continue }
        if ($KeepPackageArchive) {
            $archive = Join-Path $directory 'SolastaUnfinishedBusiness.zip'
            if (-not $build.PSObject.Properties['packageArchive'] -or $build.packageArchive -cne 'SolastaUnfinishedBusiness.zip' -or
                -not [IO.File]::Exists($archive) -or (Get-GtHash $archive) -ine $build.zipSha256) { continue }
        }
        return [pscustomobject]@{path=$directory; receipt=$build}
    }
}
