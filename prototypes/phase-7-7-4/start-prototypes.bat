@echo off
title Nexus3PL - Phase 7.7.4 Interactive Prototypes (Port 4180)
cd /d "%~dp0"
echo Starting Nexus3PL Phase 7.7.4 isolated prototype server on http://127.0.0.1:4180 ...
start "" "http://127.0.0.1:4180/"
node server.mjs
