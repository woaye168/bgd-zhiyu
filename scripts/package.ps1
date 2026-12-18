param([string]$Version = '0.4.2', [switch]$NoArchive, [string]$IsccPath = $env:ISCC)
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
if ($Version -notmatch '^\d+\.\d+\.\d+$') { throw 'Expected a numeric version, e.g. 0.4.2' }
Push-Location (Join-Path $PSScriptRoot '..')
try {
    $owner = [guid]::NewGuid().ToString('N')
    $run = node scripts/artifacts.mjs begin $owner
    $state = 'failure'
    try {
        $out = Join-Path $run 'build'
        $profileDir = Join-Path $run 'profile'
        npm run build -- --logLevel warn
        dotnet publish src/App/Zhiyu.csproj -c Release --self-contained true -r win-x64 -p:Version=$Version -p:DebugType=None -p:SatelliteResourceLanguages=zh-Hans -o $out
        $test = Start-Process -FilePath "$out/Zhiyu.exe" -ArgumentList "--smoke `"$profileDir`"" -Wait -PassThru
        if ($test.ExitCode -ne 0) { throw "Smoke test failed with code $($test.ExitCode). Inspect $run/error.log" }
        if ($NoArchive) {
            node scripts/publish-check.mjs $out
            $target = Join-Path $PWD "artifacts/$Version/win-x64"
            if (Test-Path -LiteralPath $target) { $target = Join-Path $PWD "artifacts/$Version/build-$([guid]::NewGuid().ToString('N'))/win-x64" }
            New-Item -ItemType Directory -Path (Split-Path $target) -Force | Out-Null
            [IO.Directory]::Move($out, $target)
            Write-Host "Publish directory: $target"
        } else {
            & ./installer/build.ps1 -Version $Version -PublishDir $out -OutputDir "$PWD/artifacts" -IsccPath $IsccPath
        }
        $state = 'success'
    } finally {
        node scripts/artifacts.mjs finish $run $state $owner
    }
} finally { Pop-Location }
