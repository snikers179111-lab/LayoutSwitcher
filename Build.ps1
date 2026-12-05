param([string]$OutputFile = 'LayoutSwitcher.exe')

$ErrorActionPreference = 'Stop'

$framework = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
$compiler = Join-Path $framework 'csc.exe'
$wpf = Join-Path $framework 'WPF'

Push-Location -LiteralPath $PSScriptRoot
try {
    & $compiler /nologo /target:winexe /platform:anycpu /optimize+ /codepage:65001 "/out:$OutputFile" `
        /reference:System.Drawing.dll /reference:System.Windows.Forms.dll /reference:Accessibility.dll `
        "/reference:$wpf\UIAutomationClient.dll" "/reference:$wpf\UIAutomationTypes.dll" `
        /win32icon:Assets\LayoutSwitcher.ico /resource:Assets\LayoutSwitcher.ico,LayoutSwitcher.ico `
        /resource:Data/en.txt,en.txt /resource:Data/ru.txt,ru.txt `
        /resource:Data/en-extra.txt,en-extra.txt /resource:Data/ru-extra.txt,ru-extra.txt `
        /resource:Data/Dictionary-notice.txt,Dictionary-notice.txt `
        Program.cs KeyboardSwitcher.cs EditableFocus.cs WindowsInput.cs CorrectionEngine.cs PersonalDictionary.cs AppExclusions.cs `
        AccessibleTextFocus.cs ClipboardConversion.cs MinecraftChatFrame.cs MinecraftChatDetector.cs
    if ($LASTEXITCODE -ne 0) {
        throw "Compilation failed ($LASTEXITCODE)."
    }
}
finally {
    Pop-Location
}
