param(
    [string]$CompilerBin = 'D:\application\Windhawk\Compiler\bin',
    [string]$WindhawkModsDir = 'C:\ProgramData\Windhawk\Engine\Mods\64'
)
$ErrorActionPreference = 'Stop'
$native = $PSScriptRoot
$mh = Join-Path $native 'third_party\minhook'
$obj = Join-Path $native 'obj'
$bin = Join-Path $native 'bin'
$stub = Join-Path $native 'stub\windhawk_stub.cpp'
New-Item -ItemType Directory -Force -Path $obj, $bin | Out-Null

$clang = Join-Path $CompilerBin 'clang-20.exe'
$cxx = Join-Path $CompilerBin 'clang++.exe'
if (-not (Test-Path $clang)) { throw "clang not found: $clang" }

# 1. MinHook (x64, C)
$cflags = @('--target=x86_64-w64-mingw32', '-O2', '-DUNICODE', '-D_UNICODE', '-DWINVER=0x0A00', '-D_WIN32_WINNT=0x0A00',
            '-I', (Join-Path $mh 'include'), '-I', (Join-Path $mh 'src'), '-c')
foreach ($name in @('buffer.c', 'hook.c', 'trampoline.c', 'hde\hde64.c')) {
    $src = Join-Path $mh "src\$name"
    $out = Join-Path $obj ((Split-Path $name -Leaf) + '.o')
    & $clang @cflags $src -o $out
    if ($LASTEXITCODE -ne 0) { throw "compile failed: $src" }
}

# 2. The host stub (C++, no C++ runtime / exceptions)
$cxxflags = @('--target=x86_64-w64-mingw32', '-O2', '-std=c++17', '-fno-exceptions', '-fno-rtti',
              '-DUNICODE', '-D_UNICODE', '-DWINVER=0x0A00', '-D_WIN32_WINNT=0x0A00',
              '-I', (Join-Path $mh 'include'), '-c', $stub, '-o', (Join-Path $obj 'windhawk_stub.o'))
& $cxx @cxxflags
if ($LASTEXITCODE -ne 0) { throw 'stub compile failed' }

# 3. Link the stub DLL
$stubOut = Join-Path $bin 'windhawk.dll'
$linkArgs = @('--target=x86_64-w64-mingw32', '-shared', '-nostdlib++', '-o', $stubOut,
    (Join-Path $obj 'windhawk_stub.o'), (Join-Path $obj 'buffer.c.o'), (Join-Path $obj 'hde64.c.o'),
    (Join-Path $obj 'hook.c.o'), (Join-Path $obj 'trampoline.c.o'), '-lkernel32', '-luser32')
& $cxx @linkArgs
if ($LASTEXITCODE -ne 0) { throw 'stub link failed' }
Write-Host "built $stubOut"

# 4. Bring in the taskbar styling module and its runtime libraries (once; they are
#    kept in bin so the build still works after Windhawk is uninstalled).
$modSrc = Join-Path $WindhawkModsDir 'windows-11-taskbar-styler_1.11.2_180518.dll'
$libs = @('libc++.whl', 'libunwind.whl')
if (Test-Path $modSrc) {
    Copy-Item $modSrc (Join-Path $bin 'taskbar-styler.dll') -Force
    foreach ($l in $libs) { Copy-Item (Join-Path $WindhawkModsDir $l) (Join-Path $bin $l) -Force }
    Write-Host "copied module + runtime libraries from $WindhawkModsDir"
}
foreach ($f in @('windhawk.dll', 'taskbar-styler.dll', 'libc++.whl', 'libunwind.whl')) {
    $p = Join-Path $bin $f
    if (-not (Test-Path $p)) { throw "missing output: $p" }
    $item = Get-Item $p
    Write-Host ("{0,-20} {1,10}" -f $item.Name, $item.Length)
}
