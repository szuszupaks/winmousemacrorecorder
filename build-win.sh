#!/bin/bash
# Lefordítja a WinMacro.exe-t a win10 gépen (SSH, VS 2022 Build Tools Roslyn csc), és visszamásolja a dist/ mappába.
# A távoli útvonalak a Windows-felhasználó saját mappájához (home) képest értendők: ~\WinMacro.
set -e
cd "$(dirname "$0")"
HOST="${1:-win10}"
ssh -o BatchMode=yes "$HOST" "mkdir WinMacro 2>nul " 2>/dev/null || true
scp -q WinMacro/*.cs "$HOST":WinMacro/ 2>/dev/null
ps='$ProgressPreference="SilentlyContinue"; cd $HOME\WinMacro; & "${env:ProgramFiles(x86)}\Microsoft Visual Studio\2022\BuildTools\MSBuild\Current\Bin\Roslyn\csc.exe" /nologo /target:winexe /optimize+ /langversion:latest /out:WinMacro.exe /r:System.Windows.Forms.dll /r:System.Drawing.dll /r:System.Core.dll Program.cs Native.cs Macro.cs MainForm.cs; exit $LASTEXITCODE'
enc=$(printf '%s' "$ps" | iconv -f UTF-8 -t UTF-16LE | base64 | tr -d '\n')
ssh -o BatchMode=yes "$HOST" "powershell -NoProfile -NonInteractive -EncodedCommand $enc" 2>&1 | grep -v -E "post-quantum|store now|pq.html" || true
mkdir -p dist
scp -q "$HOST":WinMacro/WinMacro.exe dist/WinMacro.exe 2>/dev/null
ls -la dist/WinMacro.exe
