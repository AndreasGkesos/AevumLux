@echo off
REM Republishes AevumLux.TestIdentityServer into the TestIdp\ folder the main app looks in.
REM Run this after changing TestIdentityServer code so the bundled copy picks up your changes.
REM The app's own auto-publish-on-first-run only fires when this folder is empty/missing, so
REM after the first run you must run this bat manually to pick up code changes.
REM Stop the test server first. The folder is emptied before publishing, so files from an older
REM version (a different .NET runtime, for example) can never be left mixed in with the new ones.

set TARGET=%~dp0AevumLux\bin\x64\Debug\net10.0-windows10.0.19041.0\TestIdp

if exist "%TARGET%" rmdir /s /q "%TARGET%"
dotnet publish "%~dp0AevumLux.TestIdentityServer\AevumLux.TestIdentityServer.csproj" -c Release -r win-x64 --self-contained true -o "%TARGET%"
