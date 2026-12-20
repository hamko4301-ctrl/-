@echo off
setlocal
chcp 65001 >nul
title Очистка данных Феникс-Баган

echo ============================================================
echo          ПОЛНАЯ ОЧИСТКА ДАННЫХ ФЕНИКС-БАГАН
echo ============================================================
echo.
echo Будут удалены:
echo   - основная база данных SQLite;
echo   - резервные копии и журнал резервирования;
echo   - журналы диагностики и временные файлы,
echo     находящиеся в папке данных программы.
echo.
echo Папка программы и драйверы АТОЛ удаляться НЕ будут.
echo.
echo ВНИМАНИЕ: ОПЕРАЦИЯ НЕОБРАТИМА!
echo Перед продолжением сохраните нужную резервную копию
echo на флешку или в другое безопасное место.
echo.

set "APPDATA_DIR=%LOCALAPPDATA%\FeniksBagan"
set "TEMP_DIR=%TEMP%\FeniksBagan"

tasklist /FI "IMAGENAME eq FeniksBagan.exe" 2>nul | find /I "FeniksBagan.exe" >nul
if not errorlevel 1 (
    echo ОШИБКА: FeniksBagan.exe сейчас запущена.
    echo Закройте программу и запустите этот файл снова.
    echo Никакие данные не удалены.
    echo.
    pause
    exit /b 1
)

if not exist "%APPDATA_DIR%" (
    echo Папка данных не найдена:
    echo "%APPDATA_DIR%"
    echo Возможно, данные уже удалены.
    echo.
    pause
    exit /b 0
)

echo Папка для очистки:
echo "%APPDATA_DIR%"
echo.
set "CONFIRM="
set /p "CONFIRM=Для безвозвратного удаления введите УДАЛИТЬ: "
if /I not "%CONFIRM%"=="УДАЛИТЬ" (
    echo.
    echo Отменено. Данные не изменены.
    pause
    exit /b 0
)

echo.
echo Выполняется очистка...
rmdir /S /Q "%APPDATA_DIR%"
if exist "%APPDATA_DIR%" (
    echo ОШИБКА: Не удалось полностью удалить папку данных.
    echo Возможно, некоторые файлы заняты или нет прав доступа.
    pause
    exit /b 1
)

if exist "%TEMP_DIR%" rmdir /S /Q "%TEMP_DIR%"

echo.
echo Очистка завершена.
echo Удалены база данных, резервные копии и файлы
echo из папки данных FeniksBagan.
echo При следующем запуске программа создаст новую базу.
echo.
pause
exit /b 0
