# Roda os testes e gera dist\HWBench-Setup.exe. Requer o .NET SDK 10 e o Inno Setup 6.
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot
$project = Join-Path $root 'src\HWBench.App\HWBench.App.csproj'
$dist = Join-Path $root 'dist'
$app = Join-Path $dist 'app'

$iscc = @(
    "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe"
    "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe"
    "$env:ProgramFiles\Inno Setup 6\ISCC.exe"
) | Where-Object { Test-Path $_ } | Select-Object -First 1
if (-not $iscc) { throw 'Inno Setup 6 não encontrado. Instale com: winget install JRSoftware.InnoSetup' }

# O runtime do .NET vai junto, para o programa abrir em qualquer PC.
dotnet publish $project -c Release -r win-x64 --self-contained true -o $app
if ($LASTEXITCODE) { throw 'A publicação falhou.' }

$version = "$(dotnet msbuild $project -getProperty:Version)".Trim()
$setup = Join-Path $dist 'HWBench-Setup.exe'
if (Test-Path $setup) { Remove-Item $setup }

# Compactar demora, então os testes rodam ao mesmo tempo.
$packing = Start-Process $iscc -NoNewWindow -PassThru -ArgumentList '/Qp', "/DAppVersion=$version", "`"/DSourceExe=$app\HWBench.exe`"", "`"/DOutputDir=$dist`"", "`"$root\installer\HWBench.iss`""
$null = $packing.Handle # sem isto o ExitCode vem vazio
dotnet test $root
$testsFailed = $LASTEXITCODE
$packing.WaitForExit()
if ($testsFailed) {
    if (Test-Path $setup) { Remove-Item $setup }
    throw 'Os testes falharam.'
}
if ($packing.ExitCode) { throw 'O Inno Setup falhou.' }

Get-Item $setup
