#!/bin/bash
# Optional local macOS speech samples for testing the match HUD.
set -eu
out=${1:?Pass a filesystem path for user://announcer}
locale=${2:-en}
case "$locale" in
    en) voice=Samantha ;;
    ru) voice=Milena; out="$out/ru" ;;
    *) echo "Use en or ru" >&2; exit 1 ;;
esac
mkdir -p "$out"
tmp=$(mktemp -d)
trap 'rm -f "$tmp/line.wav"; rmdir "$tmp"' EXIT
line() {
    local path="$out/$1.wav"
    if [[ -e "$path" ]]; then echo "Keeping $path"; return; fi
    say -v "$voice" -r 150 -o "$tmp/line.wav" --data-format=LEI16@24000 "$2"
    test "$(wc -c < "$tmp/line.wav")" -gt 8192 || { echo "No speech recorded in $path" >&2; exit 1; }
    mv -n "$tmp/line.wav" "$path"
    echo "$path"
}
if [[ "$locale" == ru ]]; then
    line BaseAttack "Внимание! Наша база атакована."
    line Attack "Наши войска под огнём."
    line BuildingLost "Здание уничтожено."
    line UnitLost "Боец потерян."
    line Captured "Объект захвачен."
    line Lost "Мы потеряли контроль над объектом."
    line Built "Строительство завершено."
    line Interception "Ракета перехвачена."
else
    line BaseAttack "Warning. Our base is under attack."
    line Attack "Our forces are under attack."
    line BuildingLost "Structure destroyed."
    line UnitLost "Unit lost."
    line Captured "Structure captured."
    line Lost "We have lost control of a structure."
    line Built "Construction complete."
    line Interception "Missile intercepted."
fi
