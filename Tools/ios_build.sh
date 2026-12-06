#!/usr/bin/env bash
set -euo pipefail

: "${IOS_PROJECT:?Set IOS_PROJECT to the extracted Unity Xcode project folder}"
: "${IOS_OUTPUT:?Set IOS_OUTPUT to the build output folder}"
project="$IOS_PROJECT/Unity-iPhone.xcodeproj"
plist="$IOS_PROJECT/Info.plist"
if ! plutil -lint "$plist"; then
    # Some Unity exports contain an empty XML DTD subset rejected by Xcode.
    python3 - "$plist" <<'PY'
import plistlib
from pathlib import Path
import sys

path = Path(sys.argv[1])
path.write_bytes(plistlib.dumps(plistlib.loads(path.read_bytes()), sort_keys=False))
PY
    plutil -lint "$plist"
fi

build=(xcodebuild -project "$project" -scheme Unity-iPhone -configuration Release
       -destination "generic/platform=iOS" -derivedDataPath "$IOS_OUTPUT/DerivedData")

if [[ "${1:-}" == check ]]; then
    "${build[@]}" CODE_SIGNING_ALLOWED=NO build
    exit
fi
if [[ "${1:-}" == ipa ]]; then
    products="$IOS_OUTPUT/DerivedData/Build/Products/Release-iphoneos"
    "${build[@]}" CODE_SIGNING_ALLOWED=NO build
    apps=("$products/"*.app)
    [[ ${#apps[@]} -eq 1 && -f "${apps[0]}/Info.plist" ]] ||
        { echo "Expected exactly one built iPhone app." >&2; exit 1; }
    scratch="$(mktemp -d)"
    trap 'rm -rf -- "$scratch"' EXIT
    mkdir "$scratch/Payload"
    ditto "${apps[0]}" "$scratch/Payload/${apps[0]##*/}"
    ditto -c -k --keepParent "$scratch/Payload" "$scratch/Sakura-Mobile-iOS-Unsigned.ipa"
    unzip -tq "$scratch/Sakura-Mobile-iOS-Unsigned.ipa"
    mkdir -p "$IOS_OUTPUT/export"
    mv "$scratch/Sakura-Mobile-iOS-Unsigned.ipa" "$IOS_OUTPUT/export/"
    exit
fi
if [[ "${1:-}" != testflight ]]; then
    echo "Usage: ios_build.sh check|ipa|testflight" >&2
    exit 2
fi

: "${IOS_TEAM_ID:?Set the Apple Developer Team ID}"
: "${IOS_SIGNING_P12:?Set the base64 Apple Distribution certificate and private key}"
: "${IOS_SIGNING_PASSWORD:?Set the certificate password}"
: "${IOS_PROVISIONING_PROFILE:?Set the base64 App Store Connect profile}"
: "${ASC_KEY_ID:?Set the App Store Connect API key ID}"
: "${ASC_ISSUER_ID:?Set the App Store Connect API issuer ID}"
: "${ASC_PRIVATE_KEY:?Set the App Store Connect API private key}"
[[ "$IOS_TEAM_ID" =~ ^[A-Z0-9]{10}$ && "$ASC_KEY_ID" =~ ^[A-Z0-9]+$ ]]
build_number="${GITHUB_RUN_NUMBER:-1}.${GITHUB_RUN_ATTEMPT:-1}"
scratch="$(mktemp -d)"
keychain="$scratch/sakura.keychain-db"
keychain_password="$(openssl rand -hex 24)"
profile_path=""
api_key_path=""
cleanup() {
    security delete-keychain "$keychain" >/dev/null 2>&1 || true
    if [[ -n "$profile_path" ]]; then rm -f -- "$profile_path"; fi
    if [[ -n "$api_key_path" ]]; then rm -f -- "$api_key_path"; fi
    rm -f -- "$scratch/distribution.p12" "$scratch/profile.mobileprovision" "$scratch/profile.plist" "$scratch/export.plist"
    rmdir -- "$scratch" || true
}
trap cleanup EXIT
umask 077

printf '%s' "$IOS_SIGNING_P12" | base64 -D > "$scratch/distribution.p12"
printf '%s' "$IOS_PROVISIONING_PROFILE" | base64 -D > "$scratch/profile.mobileprovision"
security cms -D -i "$scratch/profile.mobileprovision" > "$scratch/profile.plist"
profile_uuid="$(/usr/libexec/PlistBuddy -c 'Print UUID' "$scratch/profile.plist")"
profile_app="$(/usr/libexec/PlistBuddy -c 'Print Entitlements:application-identifier' "$scratch/profile.plist")"
[[ "$profile_uuid" =~ ^[0-9A-Fa-f-]{36}$ && "$profile_app" == "$IOS_TEAM_ID.app.sakura.mobile" ]] ||
    { echo "Use an App Store Connect profile for app.sakura.mobile on the configured team." >&2; exit 1; }
profiles="$HOME/Library/Developer/Xcode/UserData/Provisioning Profiles"
mkdir -p "$profiles"
profile_path="$profiles/$profile_uuid.mobileprovision"
cp "$scratch/profile.mobileprovision" "$profile_path"

security create-keychain -p "$keychain_password" "$keychain"
security set-keychain-settings -lut 3600 "$keychain"
security unlock-keychain -p "$keychain_password" "$keychain"
security import "$scratch/distribution.p12" -P "$IOS_SIGNING_PASSWORD" -T /usr/bin/codesign -k "$keychain"
security set-key-partition-list -S apple-tool:,apple: -s -k "$keychain_password" "$keychain"
security list-keychains -d user -s "$keychain"

/usr/libexec/PlistBuddy -c "Set CFBundleVersion $build_number" "$IOS_PROJECT/Info.plist"
"${build[@]}" -archivePath "$IOS_OUTPUT/Sakura.xcarchive" DEVELOPMENT_TEAM="$IOS_TEAM_ID" \
    CODE_SIGN_STYLE=Manual CODE_SIGN_IDENTITY="Apple Distribution" \
    PROVISIONING_PROFILE_APP="$profile_uuid" archive

cat > "$scratch/export.plist" <<EOF
<?xml version="1.0" encoding="UTF-8"?>
<plist version="1.0"><dict>
  <key>method</key><string>app-store-connect</string>
  <key>destination</key><string>export</string>
  <key>signingStyle</key><string>manual</string>
  <key>teamID</key><string>$IOS_TEAM_ID</string>
  <key>provisioningProfiles</key><dict><key>app.sakura.mobile</key><string>$profile_uuid</string></dict>
  <key>manageAppVersionAndBuildNumber</key><false/>
</dict></plist>
EOF
xcodebuild -exportArchive -archivePath "$IOS_OUTPUT/Sakura.xcarchive" \
    -exportPath "$IOS_OUTPUT/export" -exportOptionsPlist "$scratch/export.plist"
ipas=("$IOS_OUTPUT/export/"*.ipa)
[[ ${#ipas[@]} -eq 1 && -f "${ipas[0]}" ]]
mkdir -p "$HOME/.appstoreconnect/private_keys"
api_key_path="$HOME/.appstoreconnect/private_keys/AuthKey_$ASC_KEY_ID.p8"
printf '%s\n' "$ASC_PRIVATE_KEY" > "$api_key_path"
xcrun altool --upload-app --type ios --file "${ipas[0]}" --apiKey "$ASC_KEY_ID" --apiIssuer "$ASC_ISSUER_ID"
