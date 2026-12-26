@echo off
setlocal
pushd "%~dp0" || exit /b 1
echo Deal or Force ^| Room server ^| Press Ctrl+C to stop.
if not defined DOF_RELAY_PORT echo Local health: http://127.0.0.1:7271/health
"%~dp0DealOrForce.RoomRelay.exe"
set "relayExit=%errorlevel%"
popd
exit /b %relayExit%
