#!/usr/bin/env bash
set -euo pipefail
umask 077
for name in MAC_APP_CERT_BASE64 MAC_INSTALLER_CERT_BASE64 MAC_CERT_PASSWORD MAC_NOTARY_KEY_BASE64 MAC_NOTARY_KEY_ID MAC_NOTARY_ISSUER MAC_APP_IDENTITY MAC_INSTALLER_IDENTITY; do
  [[ -n "${!name:-}" ]] || { echo "::error::Missing Mac signing configuration: $name"; exit 1; }
done
work="$(mktemp -d "$RUNNER_TEMP/music-sorter-signing.XXXXXX")"
keychain="$work/signing.keychain-db"
pass="$(openssl rand -hex 24)"
trap 'security delete-keychain "$keychain" >/dev/null 2>&1 || true; rm -rf "$work"' EXIT
printf '%s' "$MAC_APP_CERT_BASE64" | base64 -D >"$work/app.p12"
printf '%s' "$MAC_INSTALLER_CERT_BASE64" | base64 -D >"$work/installer.p12"
printf '%s' "$MAC_NOTARY_KEY_BASE64" | base64 -D >"$work/notary.p8"
security create-keychain -p "$pass" "$keychain"
security set-keychain-settings -lut 3600 "$keychain"
security unlock-keychain -p "$pass" "$keychain"
security import "$work/app.p12" -P "$MAC_CERT_PASSWORD" -T /usr/bin/codesign -t cert -f pkcs12 -k "$keychain"
security import "$work/installer.p12" -P "$MAC_CERT_PASSWORD" -T /usr/bin/productsign -t cert -f pkcs12 -k "$keychain"
security set-key-partition-list -S apple-tool:,apple: -s -k "$pass" "$keychain" >/dev/null
security list-keychains -d user -s "$keychain"
xcrun notarytool store-credentials music-sorter-notary --key "$work/notary.p8" \
  --key-id "$MAC_NOTARY_KEY_ID" --issuer "$MAC_NOTARY_ISSUER" --keychain "$keychain" >/dev/null
dotnet tool install vpk --tool-path "$work/tool" --version 1.2.161
version="${RELEASE_VERSION#v}"
"$work/tool/vpk" pack --packId MusicSorter.Mac --packTitle MusicSorter --packVersion "$version" \
  --packDir artifacts/publish --mainExe MusicSorter --channel osx --runtime osx-arm64 \
  --bundleId app.music-sorter.desktop --outputDir "$work/packages" \
  --signAppIdentity "$MAC_APP_IDENTITY" --signInstallIdentity "$MAC_INSTALLER_IDENTITY" \
  --notaryProfile music-sorter-notary --keychain "$keychain"
shopt -s nullglob
installers=("$work/packages/"*.pkg)
(( ${#installers[@]} == 1 ))
pkgutil --check-signature "${installers[0]}"
xcrun stapler validate "${installers[0]}"
mkdir -p artifacts/update
cp "${installers[0]}" artifacts/update/music-sorter-macos-arm64-installer.pkg
cp "$work/packages/MusicSorter.Mac-$version-full.nupkg" "$work/packages/releases.osx.json" artifacts/update/
