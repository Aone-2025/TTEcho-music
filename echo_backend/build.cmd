@echo off
setlocal
set CSC=C:\Users\Administrator\Documents\work\roslyn\tasks\net472\csc.exe
set FW=C:\Windows\Microsoft.NET\Framework\v4.0.30319
"%CSC%" /nologo /target:winexe /platform:x86 /unsafe /langversion:latest /out:EchoBackend.exe ^
 /r:"%FW%\mscorlib.dll" ^
 /r:"%FW%\System.dll" ^
 /r:"%FW%\System.Core.dll" ^
 /r:"%FW%\System.Drawing.dll" ^
 /r:"%FW%\System.Windows.Forms.dll" ^
 /r:"%FW%\System.Web.Extensions.dll" ^
 /r:"%FW%\System.IO.Compression.dll" ^
 /r:"%FW%\System.IO.Compression.FileSystem.dll" ^
 /r:"Microsoft.Web.WebView2.Core.dll" ^
 /r:"Microsoft.Web.WebView2.WinForms.dll" ^
 *.cs
if errorlevel 1 exit /b 1
copy /y "C:\Users\Administrator\Documents\work\webview2\build\native\x86\WebView2Loader.dll" "WebView2Loader.dll" >nul
