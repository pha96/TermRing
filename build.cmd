@echo off
rem Builds TermRing.exe with the C# compiler that is part of Windows (.NET Framework 4). No other tools are needed.
rem The word lists (words\*.txt) and the reader of PDF files (tools\extract_text.py) go into the exe, so the exe runs from any folder.
setlocal enabledelayedexpansion
cd /d "%~dp0"
set CSC=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe
if not exist "%CSC%" set CSC=%WINDIR%\Microsoft.NET\Framework\v4.0.30319\csc.exe
if not exist "%CSC%" (echo The C# compiler of .NET Framework 4 was not found. & exit /b 1)
set RES=/resource:tools\extract_text.py,extract_text.py
for %%f in (words\*.txt) do set RES=!RES! /resource:%%f,words.%%~nxf
"%CSC%" /nologo /optimize+ /target:winexe /platform:anycpu /out:TermRing.exe /r:System.Web.Extensions.dll /r:System.Windows.Forms.dll /r:System.Drawing.dll /r:System.Xml.dll %RES% src\*.cs
if errorlevel 1 exit /b 1
echo Built TermRing.exe
