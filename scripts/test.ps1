#requires -Version 7.3
param([ValidateSet('All','AI','Reader','Manager','Desktop','Files','Editor','Knowledge')][string]$Scope='All')
$ErrorActionPreference='Stop'
$PSNativeCommandUseErrorActionPreference=$true
Push-Location (Join-Path $PSScriptRoot '..')
try {
    if ($Scope -in 'All','Knowledge') { npm run check }
    if ($Scope -in 'All','AI') {
        foreach ($name in 'Tools','Search','Downloads') { dotnet run --project "tests/$name" -c Release }
    }
    if ($Scope -in 'All','Reader') { node web/site/smoke.mjs }
    if ($Scope -in 'All','Manager') { node web/manager/smoke.mjs }
    if ($Scope -in 'All','Editor') {
        node web/editor/smoke.mjs
        node web/editor/hybrid-test.mjs
        node web/editor/position-test.mjs
    }
    if ($Scope -in 'All','Files') {
        dotnet run --project tests/Content -c Release
        dotnet run --project tests/Files -c Release
    }
    if ($Scope -eq 'Desktop') {
        $id=[guid]::NewGuid().ToString('N')
        $out=Join-Path $PWD "artifacts/desktop-$id"
        $testProfile=Join-Path $PWD "artifacts/test-$id"
        npm run build -- --logLevel warn
        dotnet publish src/App/Zhiyu.csproj -c Release --self-contained true -r win-x64 -o $out
        $app=Join-Path $out 'Zhiyu.exe'
        $process=Start-Process $app -ArgumentList "--smoke `"$testProfile`"" -PassThru -Wait
        if ($process.ExitCode) { throw "Smoke test failed. Inspect $testProfile/error.log" }
        node scripts/desktop.mjs $app $testProfile
        Write-Host "Screenshots: $testProfile"
    }
} finally { Pop-Location }
