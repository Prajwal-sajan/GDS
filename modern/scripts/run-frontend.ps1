#requires -Version 7
# Starts the React dev server (Vite) on 5173 with the portable Node 20; logs to modern/.vite.log.
$node = Get-ChildItem "$env:TEMP\node20" -Recurse -Filter node.exe -ErrorAction SilentlyContinue | Select-Object -First 1
if (-not $node) { throw "portable Node 20 not found under $env:TEMP\node20" }
$env:PATH = "$($node.DirectoryName);$env:PATH"
Set-Location D:\GDS\modern\frontend
& node node_modules/vite/bin/vite.js --port 5173 --strictPort *> D:\GDS\modern\.vite.log
