#!/bin/zsh
# Runs install-macos.sh against a built archive, in a throwaway HOME and install folder.
# Usage: tests/install-test-macos.sh dist/vaultbar-osx-arm64.tar.gz
set -uo pipefail
archive=${1:A}
script=${0:A:h:h}/install/install-macos.sh
sandbox=${$(mktemp -d):A}
apps=$sandbox/Apps
exe=$apps/Vaultbar.app/Contents/MacOS/vaultbar
export HOME=$sandbox VAULTBAR_CONFIG_DIR=$sandbox/cfg BITWARDEN_APPDATA_DIR=$sandbox/none
plist=$HOME/Library/LaunchAgents/vaultbar.plist
link=$HOME/.local/bin/vaultbar
failures=0

# A build by hand or from a run without the signing secrets is unsigned, and the installer only takes one when told so.
mkdir -p "$sandbox/peek" && tar -xzf "$archive" -C "$sandbox/peek"
if ! codesign -dv "$sandbox/peek/Vaultbar.app" 2>&1 | grep -q '^TeamIdentifier=[A-Z0-9]\{10\}$'; then
  export VAULTBAR_EXPECT_TEAM_ID=""
  print "note: an unsigned build, so the installer's signed path is only tested by refusing it"
fi
rm -rf "$sandbox/peek"

check() {
  local name=$1; shift
  local out
  if out=$("$@" 2>&1); then print "PASS  $name"; else print "FAIL  $name"; print -r -- "$out" | sed 's/^/      /'; failures=$((failures + 1)); fi
}
stop() { "$exe" quit >/dev/null 2>&1; sleep 1; }
trap 'stop; rm -rf "$sandbox"' EXIT

check "a wrong checksum is refused" zsh -c "! zsh '$script' --archive '$archive' --sha256 $(printf '0%.0s' {1..64}) --dir '$apps' --no-start"
check "nothing is installed after a refused checksum" test ! -e "$apps/Vaultbar.app"
check "with a Team ID set, an unsigned build is refused" zsh -c "! VAULTBAR_EXPECT_TEAM_ID=ABCDE12345 zsh '$script' --archive '$archive' --dir '$apps' --no-start"
check "nothing is installed after a refused signature" test ! -e "$apps/Vaultbar.app"
zsh "$script" --archive "$archive" --sha256 "$(shasum -a 256 "$archive" | cut -d" " -f1)" --dir "$apps" --no-start >/dev/null
check "install succeeds" test -x "$exe"
check "bundle signature verifies" codesign --verify --deep --strict "$apps/Vaultbar.app"
check "no quarantine left" zsh -c "! xattr -lr '$apps/Vaultbar.app' | grep -q com.apple.quarantine"
check "Info.plist is valid" plutil -lint "$apps/Vaultbar.app/Contents/Info.plist"
check "CLI link runs" "$link" version
check "Touch ID library is in the bundle for this CPU" zsh -c "lipo -archs '$apps/Vaultbar.app/Contents/MacOS/libvaultbar-touchid.dylib' | grep -qx '$(uname -m)'"
check "login item plist is valid" plutil -lint "$plist"
check "login item points at the app" zsh -c "plutil -extract ProgramArguments.0 raw '$plist' | grep -qx '$exe'"
check "login item starts in the background" zsh -c "plutil -extract ProgramArguments.1 raw '$plist' | grep -qx background"

mkdir -p "$VAULTBAR_CONFIG_DIR"
print '{ "dataPath": "'$sandbox'/none/data.json", "showFavicons": false }' > "$VAULTBAR_CONFIG_DIR/config.json"
"$link" background &!
for i in {1..40}; do "$link" lock >/dev/null 2>&1 && break; sleep 0.25; done
check "app starts and answers" "$link" lock
check "its folders are private" zsh -c "[[ \$(stat -f %Lp '$VAULTBAR_CONFIG_DIR') == 700 && \$(stat -f %Lp '$VAULTBAR_CONFIG_DIR/cache') == 700 ]]"

zsh "$script" --archive "$archive" --dir "$apps" --no-start >/dev/null
check "update stops the running app" zsh -c "! '$link' lock"
check "update leaves a working app" "$link" version

"$link" background &!
for i in {1..40}; do "$link" lock >/dev/null 2>&1 && break; sleep 0.25; done
zsh "$script" --uninstall --dir "$apps" >/dev/null
check "uninstall removes the app" test ! -e "$apps/Vaultbar.app"
check "uninstall removes the CLI link" test ! -L "$link"
check "uninstall removes the login item" test ! -e "$plist"
check "uninstall stops the app" zsh -c "! pgrep -x vaultbar"

# The published release, so the digest check runs against what GitHub records for a real asset.
check "a release download is verified and installs" env -u VAULTBAR_EXPECT_TEAM_ID zsh "$script" --dir "$sandbox/download" --no-start
check "the downloaded app runs" "$sandbox/download/Vaultbar.app/Contents/MacOS/vaultbar" version
zsh "$script" --uninstall --dir "$sandbox/download" >/dev/null

print "$failures failed"
exit $((failures > 0))
