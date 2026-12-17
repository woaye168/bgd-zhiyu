param([string]$Version = '0.1.0', [switch]$NoArchive, [string]$IsccPath = $env:ISCC)
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
if ($Version -notmatch '^\d+\.\d+\.\d+$') { throw 'Expected a numeric version, e.g. 0.1.0' }
Set-Location (Join-Path $PSScriptRoot '..')
$out = Join-Path $PWD "artifacts/$Version/win-x64"
if (Test-Path -LiteralPath $out) {
    # A stale Vite asset or old runtime must never enter a new installer.
    $out = Join-Path $PWD "artifacts/$Version/build-$([guid]::NewGuid().ToString('N'))/win-x64"
}
$run = Join-Path $PWD "artifacts/test-$([guid]::NewGuid().ToString('N'))"
npm run build -- --logLevel warn
dotnet publish src/App/Zhiyu.csproj -c Release --self-contained true -r win-x64 -p:Version=$Version -p:DebugType=None -p:SatelliteResourceLanguages=zh-Hans -o $out
$test = Start-Process -FilePath "$out/Zhiyu.exe" -ArgumentList "--smoke `"$run`"" -Wait -PassThru
if ($test.ExitCode -ne 0) {
    if (Test-Path "$run/error.log") { Write-Error ([IO.File]::ReadAllText("$run/error.log")) }
    throw "Smoke test failed with code $($test.ExitCode)"
}
Write-Host "Smoke test passed: $run"
if (!$NoArchive) {
    & ./installer/build.ps1 -Version $Version -PublishDir $out -OutputDir "$PWD/artifacts" -IsccPath $IsccPath
}
