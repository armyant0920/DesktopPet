@echo off
rem petkit：寵物內容工具（驗證、預覽、模擬）。用法：petkit help
dotnet run --project "%~dp0src\DesktopPet.Tools" -f net8.0 -v q -- %*
