<#
  HwpSaveHookProfiler 빌드 스크립트 (설계 §8-1).
  - 대상 Hwp.exe가 x86이므로 프로파일러도 x86으로 빌드한다.
  - 64비트 관리 Hwp.exe에 대비해 같은 소스로 x64도 bin\x64\에 빌드한다.
  - 저장소의 inc/에 동봉된 CLR 프로파일링 헤더를 사용한다.
    헤더 출처와 갱신 방법은 inc/README.md를 참조한다.
  사용법:  powershell.exe -NoProfile -ExecutionPolicy Bypass -File build.ps1
#>
[CmdletBinding()]
param(
    [string]$Configuration = 'Release'
)

$ErrorActionPreference = 'Stop'
$here = Split-Path -Parent $MyInvocation.MyCommand.Path
$incDir = Join-Path $here 'inc'
$binDir = Join-Path $here 'bin'
$objDir = Join-Path $here 'obj'

# --- 1. 벤더링한 CLR 프로파일링 헤더 확인 ---
# corprof.h provides the profiler interfaces. cor.h includes the metadata and IL header definitions.
$requiredHeaders = @('corprof.h', 'cor.h', 'corhdr.h', 'corerror.h')
$missing = @()
foreach ($h in $requiredHeaders) {
    if (-not (Test-Path (Join-Path $incDir $h))) { $missing += $h }
}
if ($missing.Count -gt 0) {
    Write-Host "[build] 누락된 CLR 프로파일링 헤더: $($missing -join ', ')" -ForegroundColor Yellow
    Write-Host "[build] inc/README.md 를 따라 dotnet/runtime 에서 inc/ 로 복사한 뒤 다시 실행하세요." -ForegroundColor Yellow
    exit 2
}

# --- 2. MSVC 환경 구성 (vswhere + vcvarsall) ---
$vswhere = "${env:ProgramFiles(x86)}\Microsoft Visual Studio\Installer\vswhere.exe"
if (-not (Test-Path $vswhere)) { throw "vswhere.exe를 찾을 수 없습니다: $vswhere" }

$vsPath = & $vswhere -latest -products * `
    -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 `
    -property installationPath
if (-not $vsPath) {
    # 구성요소 쿼리가 비면 설치 경로만이라도 받아본다.
    $vsPath = & $vswhere -latest -products * -property installationPath
}
if (-not $vsPath) { throw "MSVC(C++ 빌드 도구)가 설치되어 있지 않습니다." }

$vcvars = Join-Path $vsPath 'VC\Auxiliary\Build\vcvarsall.bat'
if (-not (Test-Path $vcvars)) { throw "vcvarsall.bat를 찾을 수 없습니다: $vcvars" }

# 아키텍처마다 vcvarsall 환경을 새로 흡수해 빌드한다. 원래 환경을 저장해 두고 빌드 사이에 되돌린다.
$baseEnvironment = @{}
foreach ($item in Get-ChildItem env:) { $baseEnvironment[$item.Name] = $item.Value }

function Restore-BaseEnvironment {
    foreach ($item in Get-ChildItem env:) {
        if (-not $baseEnvironment.ContainsKey($item.Name)) { Remove-Item -LiteralPath ("env:" + $item.Name) }
    }
    foreach ($name in $baseEnvironment.Keys) { Set-Item -LiteralPath ("env:" + $name) -Value $baseEnvironment[$name] }
}

function Invoke-ProfilerBuild([string]$VcArch, [string]$Machine, [string]$OutDir, [string]$ObjDirectory) {
    Restore-BaseEnvironment
    $envDump = & "${env:ComSpec}" /c "`"$vcvars`" $VcArch >nul 2>&1 && set"
    foreach ($line in $envDump) {
        if ($line -match '^(.*?)=(.*)$') {
            Set-Item -Path ("env:" + $matches[1]) -Value $matches[2]
        }
    }
    $cl = (Get-Command cl.exe -ErrorAction SilentlyContinue)
    if (-not $cl) { throw "cl.exe를 PATH에서 찾지 못했습니다(vcvars $VcArch 흡수 실패)." }
    Write-Host "[build] cl.exe ($VcArch): $($cl.Source)"

    New-Item -ItemType Directory -Force -Path $OutDir, $ObjDirectory | Out-Null
    $src = Join-Path $here 'HwpSaveHookProfiler.cpp'
    $def = Join-Path $here 'HwpSaveHookProfiler.def'
    $dll = Join-Path $OutDir 'HwpSaveHookProfiler.dll'
    $optFlags = if ($Configuration -eq 'Debug') { @('/Od', '/Zi', '/MTd') } else { @('/O2', '/MT') }

    # Use an explicit object filename so the closing quote of a spaced path follows a filename.
    $clArgs = @(
        '/nologo', '/LD', '/EHsc', '/std:c++17', '/W3', '/utf-8'
    ) + $optFlags + @(
        "/I$incDir",
        "/Fo$(Join-Path $ObjDirectory 'HwpSaveHookProfiler.obj')",
        "/Fe$dll",
        "$src"
    ) + @(
        '/link',
        "/DEF:$def",
        "/MACHINE:$Machine",
        'ole32.lib', 'oleaut32.lib', 'uuid.lib', 'user32.lib'
    )

    Write-Host "[build] compiling $VcArch -> $dll"
    & $cl.Source @clArgs
    if ($LASTEXITCODE -ne 0) { throw "cl.exe $VcArch 빌드 실패(exit $LASTEXITCODE)." }
    Write-Host "[build] OK: $dll" -ForegroundColor Green
}

# --- 3. 컴파일 ---
# x86: 검증된 한글(32비트 Hwp.exe)용 기본 프로파일러. bin\HwpSaveHookProfiler.dll
Invoke-ProfilerBuild -VcArch 'x86' -Machine 'X86' -OutDir $binDir -ObjDirectory $objDir
# x64: 한컴이 64비트 관리 Hwp.exe를 낼 때를 대비한 사전 빌드. 런처는 실험 적용(compatible)에서만 쓴다.
Invoke-ProfilerBuild -VcArch 'x64' -Machine 'X64' -OutDir (Join-Path $binDir 'x64') -ObjDirectory (Join-Path $objDir 'x64')
Restore-BaseEnvironment

Write-Host "[build] 런처는 --profiler `"$(Join-Path $binDir 'HwpSaveHookProfiler.dll')`" 로 가리키거나, 런처 exe 옆 profiler\ 에 두세요."
Write-Host "[build] 64비트 프로파일러는 profiler\x64\ 에 둡니다."
