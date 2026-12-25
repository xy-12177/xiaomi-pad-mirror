$ErrorActionPreference = 'Stop'
Push-Location -LiteralPath $PSScriptRoot
try {
    $net = "$env:windir\Microsoft.NET\Framework64\v4.0.30319"
    $wpf = Join-Path $net 'WPF'
    & "$net\csc.exe" /nologo /target:winexe /platform:x64 /optimize+ /codepage:65001 /out:小米平板投屏.exe "/reference:$wpf\WindowsBase.dll" "/reference:$wpf\PresentationFramework.dll" "/reference:$wpf\PresentationCore.dll" /reference:System.Xaml.dll /reference:System.Xml.dll /resource:home.xaml,home.xaml /resource:tuna.png,qr.png /resource:nju.png,nju.png /resource:app.ico,app.ico /win32icon:app.ico Mirror.cs
    if ($LASTEXITCODE -ne 0) {throw "编译失败 $LASTEXITCODE"}
} finally {
    Pop-Location
}
