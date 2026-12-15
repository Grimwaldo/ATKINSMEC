@echo off
REM Rebuilds the Atkins MEP Toolkit after a change. Double-click this file.
REM
REM Close Revit first. It gets the latest from GitHub, builds all six Revit
REM versions (2022-2027), updates the add-in on this PC and makes the
REM installer in installer\output. What it does, step by step, is at the
REM top of tools\rebuild.ps1. Log: %AppData%\ATKINSMEC\ATKINSMEC_rebuild_log.txt

title Atkins MEP Toolkit rebuild
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0tools\rebuild.ps1" %*

echo.
pause
