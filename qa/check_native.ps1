$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$windows = [Environment]::GetFolderPath('Windows')
$csc = Join-Path $windows 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
if (-not (Test-Path -LiteralPath $csc)) {
    $csc = Join-Path $windows 'Microsoft.NET\Framework\v4.0.30319\csc.exe'
}
$work = Join-Path ([IO.Path]::GetTempPath()) ('RoverNativeQA-' + [Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $work | Out-Null
$probe = Join-Path $work 'RoverNativeQA.exe'
$manifest = Join-Path $root 'source\Rover.manifest'
try {
    & $csc /nologo /codepage:65001 /target:exe /reference:System.Windows.Forms.dll /reference:System.Drawing.dll "/win32manifest:$manifest" "/out:$probe" (Join-Path $PSScriptRoot 'NativeRegression.cs')
    if ($LASTEXITCODE -ne 0) { throw 'Native test compilation failed.' }
    & $probe (Join-Path $root 'Rover.exe') $work
    if ($LASTEXITCODE -ne 0) { throw 'A native regression check failed.' }
}
finally {
    foreach ($name in @('RoverNativeQA.exe', 'settings.ini', 'settings.ini.tmp', 'native-results.txt')) {
        $path = Join-Path $work $name
        if (Test-Path -LiteralPath $path) { Remove-Item -LiteralPath $path }
    }
    Remove-Item -LiteralPath $work
}
