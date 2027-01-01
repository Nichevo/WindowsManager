@echo off
rem Rebuilds WindowDock.exe with the compiler that comes with Windows. Quit Window Dock first.
cd /d "%~dp0"
"%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /target:winexe /platform:x64 /win32manifest:app.manifest /out:..\WindowDock.exe /r:System.Windows.Forms.dll /r:System.Drawing.dll /r:System.Web.Extensions.dll /r:System.Core.dll Native.cs Model.cs Feeds.cs Dock.cs Preview.cs Cards.cs Tasks.cs Switches.cs Strip.cs
pause
