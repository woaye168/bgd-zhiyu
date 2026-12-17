param(
    [Parameter(Mandatory)][string]$Version,
    [Parameter(Mandatory)][string]$PublishDir,
    [Parameter(Mandatory)][string]$OutputDir,
    [string]$IsccPath = $env:ISCC,
    [switch]$TestInstall
)
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
if ($Version -notmatch '^\d+\.\d+\.\d+$') { throw 'Expected a numeric version' }
$PublishDir = (Resolve-Path -LiteralPath $PublishDir).ProviderPath
node "$PSScriptRoot/../scripts/publish-check.mjs" $PublishDir
if ($LASTEXITCODE -ne 0) { throw 'Publish directory check failed' }
$relative = [IO.Path]::GetRelativePath($PublishDir, $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($OutputDir))
if (![IO.Path]::IsPathRooted($relative) -and $relative -notmatch '^\.\.([\\/]|$)') {
    throw 'Installer output and tools must be outside the publish directory'
}
$tools = New-Item -ItemType Directory -Path "$OutputDir/tools" -Force

function Get-VerifiedFile([string]$Name, [string]$Uri, [string]$Digest) {
    $file = Join-Path $tools.FullName $Name
    if (!(Test-Path -LiteralPath $file -PathType Leaf)) {
        Invoke-WebRequest -Uri $Uri -OutFile $file -MaximumRetryCount 2
    }
    if ((Get-FileHash -LiteralPath $file -Algorithm SHA256).Hash -ne $Digest) {
        throw "Unexpected SHA-256 for $file"
    }
    return $file
}

if (!$IsccPath) {
    # Portable mode leaves user-wide file associations and shortcuts untouched.
    $setup = Get-VerifiedFile 'innosetup-6.7.4.exe' `
        'https://github.com/jrsoftware/issrc/releases/download/is-6_7_4/innosetup-6.7.4.exe' `
        'a549929319f9120716677c685535ca4671e4b937b5fdc87e2585f32d8eb30e8c'
    $compiler = Join-Path $tools.FullName 'Inno-6.7.4'
    $proc = Start-Process $setup -ArgumentList "/PORTABLE=1 /CURRENTUSER /VERYSILENT /SUPPRESSMSGBOXES /NORESTART /DIR=`"$compiler`"" -PassThru -Wait
    if ($proc.ExitCode -ne 0) { throw "Inno Setup compiler install failed with code $($proc.ExitCode)" }
    $IsccPath = Join-Path $compiler 'ISCC.exe'
}
$messages = Get-VerifiedFile 'ChineseSimplified.isl' `
    'https://raw.githubusercontent.com/jrsoftware/issrc/is-6_7_4/Files/Languages/Unofficial/ChineseSimplified.isl' `
    '7d544b9bb1d142cfa11f2e5d3cc8abe2e55f8e066c5124e3772675aa236e1278'

$defines = @("/DAppVersion=$Version", "/DPublishDir=$PublishDir", "/DChineseMessages=$messages")
if ($TestInstall) { $defines += '/DTestInstall=1' }
& $IsccPath '/Q' @defines "/O$((Resolve-Path -LiteralPath $OutputDir).ProviderPath)" "$PSScriptRoot/Zhiyu.iss"
if ($LASTEXITCODE -ne 0) { throw 'Inno Setup compilation failed' }
$filename = "BGD-Zhiyu-v$Version-win-x64-Setup.exe"
$hash = (Get-FileHash -LiteralPath "$OutputDir/$filename" -Algorithm SHA256).Hash.ToLowerInvariant()
Set-Content -LiteralPath "$OutputDir/$filename.sha256" -Value "$hash  $filename`n" -NoNewline -Encoding ascii
Write-Host "Created $filename ($hash)"
