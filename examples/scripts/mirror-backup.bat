@echo off
chcp 65001 >nul
setlocal
rem ───────────────────────────────────────────────────────────────
rem 鏡像備份（robocopy /MIR）：讓「備份資料夾」和「來源資料夾」一模一樣。
rem   注意：來源裡刪掉的檔案，備份裡也會被刪掉；備份資料夾裡你自己放的其他檔案也會被刪掉。
rem   請用一個專門的備份資料夾，不要指到放了別的東西的地方。
rem
rem 用法：mirror-backup.bat "來源資料夾" "備份資料夾"
rem   DesktopPet 流程的步驟：
rem     "%APPDATA%\DesktopPet\scripts\mirror-backup.bat" "{folder}" "D:\Backup\存檔"
rem   放在腳本資料夾、不給參數時：來源 = 寵物給的 {folder}（住在資料夾裡的寵物 = 牠的資料夾），
rem   備份 = 下面的 DEFAULT_DST（請改成你的備份資料夾）。
rem
rem DesktopPet 會把「robocopy /MIR」當成有風險的指令（流程自動開始時不執行）；
rem 寫在腳本裡就能定時自動跑，所以這個腳本自己多做了幾個保護（來源是空的、備份在來源裡面…就不做）。
rem ───────────────────────────────────────────────────────────────
set "DEFAULT_DST="

set "SRC=%~1"
set "DST=%~2"
if "%SRC%"=="" set "SRC=%PET_FOLDER%"
if "%DST%"=="" set "DST=%DEFAULT_DST%"
if "%SRC%"=="" set "MSG=沒有指定來源資料夾" & goto :fail
if "%DST%"=="" set "MSG=沒有指定備份資料夾（第二個參數，或腳本裡的 DEFAULT_DST）" & goto :fail
if not exist "%SRC%\" set "MSG=找不到來源資料夾：%SRC%" & goto :fail

rem 保護 1：來源是空的（存檔被搬走、網路磁碟沒連上…）就不鏡像，不然備份會被清空
dir /b /a "%SRC%" 2>nul | findstr "^" >nul || (set "MSG=來源資料夾是空的，為了保護備份這次不做：%SRC%" & goto :fail)

rem 保護 2：備份資料夾不能是來源本身、也不能在來源裡面
for %%I in ("%SRC%") do set "SRCF=%%~fI"
for %%I in ("%DST%") do set "DSTF=%%~fI"
if /i "%SRCF%"=="%DSTF%" set "MSG=備份資料夾不能和來源一樣" & goto :fail
call set "REST=%%DSTF:%SRCF%\=%%"
if /i not "%REST%"=="%DSTF%" set "MSG=備份資料夾不能在來源裡面" & goto :fail

rem 磁碟根目錄（D:\）結尾的 \ 會讓 robocopy 誤會引號：補一個 .
if "%SRCF:~-1%"=="\" set "SRCF=%SRCF%."
if "%DSTF:~-1%"=="\" set "DSTF=%DSTF%."

robocopy "%SRCF%" "%DSTF%" /MIR /R:1 /W:1 /NP /NFL /NDL /NJH /NJS
set "RC=%ERRORLEVEL%"
rem robocopy 的結束代碼：0 = 沒有變動，1～7 = 有複製或刪除（都算成功），8 以上 = 失敗
if %RC% GEQ 8 set "MSG=robocopy 失敗（代碼 %RC%）" & goto :fail
if %RC% EQU 0 echo ::pet skip 備份已經是最新的 & exit /b 0
echo 已鏡像備份到 %DST%
exit /b 0

:fail
echo ::pet text %MSG%
exit /b 1
