@echo off
cd /d "%~dp0"
set FW=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319
"%FW%\csc.exe" /nologo /codepage:65001 /target:winexe /optimize /out:BatteryBar.exe /win32manifest:app.manifest /lib:"%FW%\WPF" /r:UIAutomationClient.dll /r:UIAutomationTypes.dll /r:WindowsBase.dll /r:PresentationCore.dll /r:PresentationFramework.dll /r:WindowsFormsIntegration.dll /r:System.Xaml.dll /resource:Reglages.xaml *.cs
