#!/usr/bin/env sh
# petkit：寵物內容工具（驗證、預覽、模擬）。用法：./petkit.sh help
DIR="$(cd "$(dirname "$0")" && pwd)"
exec dotnet run --project "$DIR/src/DesktopPet.Tools" -f net8.0 -v q -- "$@"
