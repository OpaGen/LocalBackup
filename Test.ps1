$ErrorActionPreference = 'Stop'
$compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$testExecutable = Join-Path ([System.IO.Path]::GetTempPath()) ('LocalBackupTests-' + [guid]::NewGuid().ToString('N') + '.exe')
$sources = @(Get-ChildItem -LiteralPath (Join-Path $PSScriptRoot 'src') -Filter '*.cs' -ErrorAction SilentlyContinue)
try {
    & $compiler /nologo /codepage:65001 /target:exe /main:LocalBackupTests "/out:$testExecutable" /reference:Microsoft.CSharp.dll /reference:System.Drawing.dll /reference:System.Windows.Forms.dll /reference:System.Xml.Linq.dll ($sources.FullName) (Join-Path $PSScriptRoot 'tests\LocalBackupTests.cs')
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
    & $testExecutable
    exit $LASTEXITCODE
}
finally {
    if (Test-Path -LiteralPath $testExecutable) { Remove-Item -LiteralPath $testExecutable }
}
