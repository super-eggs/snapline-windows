param(
    [string]$SourceRoot = (Split-Path $PSScriptRoot),
    [int]$Rounds = 3,
    [switch]$Hover
)
$ErrorActionPreference = 'Stop'
$framework = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
$out = Join-Path (Split-Path $PSScriptRoot) ('artifacts\perf-' + [Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $out | Out-Null
Write-Host "Reports: $out"
$exe = Join-Path $out 'Measure.exe'
$compilerArgs = @('/nologo','/target:winexe','/platform:x64','/optimize+','/warn:4','/main:Snapline.Measure',
    "/out:$exe", ('/win32manifest:' + (Join-Path $SourceRoot 'src\app.manifest')),
    ('/resource:' + (Join-Path $SourceRoot 'assets\snapline.ico') + ',Snapline.AppIcon.ico'))
foreach ($lib in 'System','System.Core','System.Drawing','System.Net.Http','System.Windows.Forms','Accessibility','System.Runtime.Serialization','System.Xaml','WPF\WindowsBase','WPF\PresentationCore','WPF\PresentationFramework') {
    $compilerArgs += '/reference:' + (Join-Path $framework ($lib + '.dll'))
}
$compilerArgs += @(Get-ChildItem -LiteralPath (Join-Path $SourceRoot 'src') -Filter '*.cs' | ForEach-Object { $_.FullName })
$compilerArgs += Join-Path $PSScriptRoot 'Measure.cs'
& (Join-Path $framework 'csc.exe') @compilerArgs
if ($LASTEXITCODE -ne 0) { throw 'Could not compile performance probe.' }
Copy-Item -LiteralPath (Join-Path $SourceRoot 'src\Snapline.exe.config') -Destination ($exe + '.config')
function Invoke-SnaplineProbe([string]$Mode, [int]$Round) {
    $report = Join-Path $out "$Mode-$Round.txt"
    $probe = Start-Process -FilePath $exe -ArgumentList @($Mode, ('"' + $report + '"')) -WorkingDirectory $out -WindowStyle Hidden -PassThru
    if (!$probe.WaitForExit(120000)) { $probe.Kill(); throw "Timeout in $Mode" }
    Get-Content -LiteralPath $report
    if ($probe.ExitCode -ne 0) { throw "Failed in $Mode" }
}
if ($Hover) {
    for ($i = 1; $i -le $Rounds; $i++) { Invoke-SnaplineProbe hover $i }
    return
}
Invoke-SnaplineProbe fixture 0
for ($i = 1; $i -le $Rounds; $i++) {
    Invoke-SnaplineProbe idle $i
    Invoke-SnaplineProbe history $i
    Invoke-SnaplineProbe capture $i
    Invoke-SnaplineProbe collect $i
}
