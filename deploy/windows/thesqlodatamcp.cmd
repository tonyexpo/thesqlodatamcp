@echo off
rem Starts the gateway from the directory it is installed in, so appsettings.json, sample\ and data\ resolve.
cd /d "%~dp0"
TheSqlODataMcp.Web.exe %*
