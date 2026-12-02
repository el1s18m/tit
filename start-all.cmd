@echo off
chcp 65001 >nul
setlocal EnableExtensions
title Tit - запуск всех сервисов
cd /d "%~dp0"

set "BANK=http://localhost:5080"
set "GATEWAY=http://localhost:5021"
set "AGENT=http://localhost:5000"
set "UI=http://localhost:5173"

rem Адрес, по которому UI доступен из локальной сети (если удалось определить).
set "UI_LAN="
for /f "delims=" %%i in ('powershell -NoProfile -Command "$list = Get-NetIPAddress -AddressFamily IPv4; $found = ''; foreach ($a in $list) { if ($a.PrefixOrigin -eq 'Dhcp' -and $a.IPAddress -notlike '169.254.*') { $found = $a.IPAddress; break } }; if ($found -eq '') { foreach ($a in $list) { if ($a.IPAddress -notlike '127.*' -and $a.IPAddress -notlike '169.254.*' -and $a.InterfaceAlias -notmatch 'vEthernet|VirtualBox|VMware|Hyper-V|Loopback|Bluetooth|Tailscale') { $found = $a.IPAddress; break } } }; if ($found -ne '') { 'http://' + $found + ':5173' }"') do set "UI_LAN=%%i"

where curl.exe >nul 2>&1
if errorlevel 1 (
    echo [!] Не найден curl.exe — он нужен для проверки, что сервисы поднялись.
    echo     Нужен Windows 10 1803+ или установленный curl.
    pause
    exit /b 1
)
where dotnet >nul 2>&1
if errorlevel 1 (
    echo [!] Не найден dotnet. Установите .NET SDK и повторите запуск.
    pause
    exit /b 1
)

echo ============================================================
echo  Tit: bank + gateway + agent + frontend
echo  LLM этим скриптом НЕ запускается — запустите модель вручную.
echo ============================================================
echo.

rem ---------- 1. Банк ----------
curl.exe -s -f %BANK%/health >nul 2>&1
if not errorlevel 1 (
    echo [1/4] Банк уже запущен: %BANK%
) else (
    echo [1/4] Запускаю Tit.BankMock на %BANK% ...
    start "Tit.BankMock :5080" cmd /k dotnet run --project src\Tit.BankMock --launch-profile http
    call :waithealth %BANK%/health "Банк" || goto :failed
)

rem ---------- 2. Gateway ----------
curl.exe -s -f %GATEWAY%/health >nul 2>&1
if not errorlevel 1 (
    echo [2/4] Gateway уже запущен: %GATEWAY%
) else (
    echo [2/4] Запускаю Tit.ToolGateway на %GATEWAY% ...
    start "Tit.ToolGateway :5021" cmd /k dotnet run --project src\Tit.ToolGateway --launch-profile http
    call :waithealth %GATEWAY%/health "Gateway" || goto :failed
)

rem ---------- 3. Agent ----------
curl.exe -s -f %AGENT%/health >nul 2>&1
if not errorlevel 1 (
    echo [3/4] Agent уже запущен: %AGENT%
) else (
    echo [3/4] Запускаю Tit.Agent на %AGENT% ...
    start "Tit.Agent :5000" cmd /k dotnet run --project src\Tit.Agent --launch-profile http
    call :waithealth %AGENT%/health "Agent" || goto :failed
)

rem ---------- 4. Frontend ----------
if exist "%~dp0frontend\node_modules" goto :frontend_deps_ok
echo [4/4] Устанавливаю npm-зависимости ^(первый запуск^) ...
pushd "%~dp0frontend" || goto :failed
call npm ci
if errorlevel 1 (
    popd
    echo.
    echo [!] Не удалось установить npm-зависимости.
    echo     Проверьте, что установлен Node.js, и выполните вручную:
    echo         cd frontend
    echo         npm ci
    goto :failed
)
popd
:frontend_deps_ok

curl.exe -s -f %UI% >nul 2>&1
if not errorlevel 1 (
    echo [4/4] Frontend уже запущен: %UI%
) else (
    echo [4/4] Запускаю фронтенд на %UI% ...
    start "Frontend :5173" /d "%~dp0frontend" cmd /k npm run dev
    call :waithealth %UI% "Frontend" || goto :failed
)

echo.
echo ============================================================
echo  Всё запущено
echo    UI:       %UI%
if defined UI_LAN echo    UI (LAN): %UI_LAN%
echo    Gateway:  %GATEWAY%
echo    Agent:    %AGENT%
echo    Bank:     %BANK%
echo.
echo  UI слушает 0.0.0.0:5173 — его можно открыть с другого устройства
echo  в той же сети по адресу UI (LAN) выше (если он определился).
echo  Все API тоже слушают 0.0.0.0, а CORS разрешает LAN-адреса.
echo.
echo  LLM не запускается этим скриптом. Запустите сервер модели
echo  отдельно; агент берёт адрес из Agent:Llm:* в
echo  src\Tit.Agent\appsettings.json (по умолчанию :8080).
echo  Пока модель не поднята, чат работать не будет —
echo  кабинет при этом полностью доступен.
echo.
echo  Каждый сервис живёт в своём окне: закройте окно, чтобы
echo  остановить сервис. Это окно можно закрыть.
echo ============================================================
start "" %UI%
pause
exit /b 0

:waithealth
rem %1 = URL, %2 = имя сервиса
for /l %%i in (1,1,120) do (
    curl.exe -s -f %1 >nul 2>&1 && exit /b 0
    ping -n 2 127.0.0.1 >nul
)
echo.
echo [!] %2 не ответил за 120 секунд. Откройте его окно с логами.
exit /b 1

:failed
echo.
echo [!] Запуск прерван: один из сервисов не поднялся.
echo     Проверьте его окно с логами и запустите скрипт снова.
echo     Уже запущенные сервисы повторно не стартуют.
pause
exit /b 1
