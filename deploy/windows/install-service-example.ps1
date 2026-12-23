# Example only: registers the gateway as a Windows service through a service wrapper that sets the working
# directory and environment (WinSW or NSSM). The gateway itself is a console application and does not speak the
# Windows service protocol, so `sc.exe create` on TheSqlODataMcp.Web.exe alone does not work.
#
# 1. Extract the archive to C:\thesqlodatamcp and create C:\thesqlodatamcp\data.
# 2. Put the settings in machine-level environment variables for the service account (DataSource__ConnectionString,
#    Admin__BootstrapToken, Hosting__PublicBaseUrl, ...), or in C:\thesqlodatamcp\appsettings.Production.json restricted
#    with icacls to the service account and Administrators.
# 3. With NSSM (https://nssm.cc) installed:
#
#   nssm install thesqlodatamcp C:\thesqlodatamcp\TheSqlODataMcp.Web.exe
#   nssm set thesqlodatamcp AppDirectory C:\thesqlodatamcp
#   nssm set thesqlodatamcp AppEnvironmentExtra ASPNETCORE_ENVIRONMENT=Production ASPNETCORE_URLS=http://127.0.0.1:8080 "ControlStore__ConnectionString=Data Source=C:\thesqlodatamcp\data\gateway.db"
#   nssm set thesqlodatamcp AppExit 78 Exit   # a configuration error will not fix itself: do not restart-loop
#   nssm start thesqlodatamcp
Write-Host "See the comments in this file: it documents the steps, it does not change the machine."
