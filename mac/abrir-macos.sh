#!/bin/sh
set -eu
bundle_dir="$(cd "$(dirname "$0")/.." && pwd -P)"
data_dir="$HOME/Library/Application Support/CreateIndustrialLauncher"
log_file="$data_dir/inicio-launcher.log"
/bin/mkdir -p "$data_dir"

if ! /bin/zsh "$bundle_dir/Resources/Jugar.command" > "$log_file" 2>&1; then
  /usr/bin/osascript - "$log_file" <<'APPLESCRIPT'
on run args
  set logFile to item 1 of args
  set answer to display dialog "Create Industrial no pudo iniciar. Abre el registro para ver el detalle." with title "Create Industrial" buttons {"Cerrar", "Abrir registro"} default button "Abrir registro" with icon caution
  if button returned of answer is "Abrir registro" then do shell script "/usr/bin/open -t " & quoted form of logFile
end run
APPLESCRIPT
fi
