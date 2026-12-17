# Run in an x64 PowerShell 7 process against a built, unpackaged Windows app.
# A fresh process for each case matters: the application caches its index on first use.
[CmdletBinding()]
param([Parameter(Mandatory)][string]$AppDirectory, [ValidateSet('all','missing','populated')][string]$Case='all')
$ErrorActionPreference = 'Stop'
$bin = (Resolve-Path -LiteralPath $AppDirectory).Path
foreach ($name in 'HentaiPark.dll','Park.Core.dll','Microsoft.WinUI.dll') {
    if (!(Test-Path -LiteralPath (Join-Path $bin $name) -PathType Leaf)) { throw "Not an unpackaged Windows app: $name" }
}
if ($Case -eq 'all') {
    foreach ($part in 'missing','populated') {
        & (Get-Process -Id $PID).Path -NoProfile -NonInteractive -File $PSCommandPath -AppDirectory $bin -Case $part
        if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
    }
    return
}
$root = [IO.Path]::GetTempPath()
$fixture = Join-Path $root ('park-dictionary-test-' + [Guid]::NewGuid().ToString('N'))
$assets = Join-Path $fixture 'assets'
[void][IO.Directory]::CreateDirectory($assets)
try {
    if ($Case -eq 'populated') {
        $site = Join-Path $assets 'tag_translations/synthetic'
        [void][IO.Directory]::CreateDirectory((Join-Path $site 'nested'))
        foreach ($file in 'en.json','en.txt','nested/fr.json') { [IO.File]::WriteAllText((Join-Path $site $file),'{}') }
    }
    $env:PATH = "$bin;$env:PATH"
    foreach ($name in 'WinRT.Runtime','Microsoft.Windows.SDK.NET','Microsoft.WinUI','Park.Core','HentaiPark') {
        [void][Reflection.Assembly]::LoadFrom((Join-Path $bin ($name + '.dll')))
    }
    [Park.Core.Configuration.AppPaths]::ConfigureForTesting((Join-Path $fixture 'data'), $assets)
    $t = [Reflection.Assembly]::LoadFrom((Join-Path $bin 'HentaiPark.dll')).GetType('Park.App.Views.DictionarySettings',$true)
    $offered = $t.GetMethod('Offered',[Reflection.BindingFlags]'NonPublic,Static')
    if ($offered.Invoke($null,@('synthetic','en')) -ne ($Case -eq 'populated')) { throw "Wrong availability in $Case" }
    foreach ($argsPair in ,@('synthetic','fr') + ,@('unrelated','en')) {
        if ($offered.Invoke($null,$argsPair)) { throw "Unrelated pack was offered: $argsPair" }
    }
    Write-Output "PASS $Case optional tag dictionary"
}
finally {
    $dir = Get-Item -LiteralPath $fixture
    if ($dir.Parent.FullName.TrimEnd('\') -eq [IO.Path]::GetFullPath($root).TrimEnd('\') -and
        $dir.Name -match '^park-dictionary-test-[a-f0-9]{32}$' -and !($dir.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
        Remove-Item -LiteralPath $dir.FullName -Recurse -Force
    }
}
