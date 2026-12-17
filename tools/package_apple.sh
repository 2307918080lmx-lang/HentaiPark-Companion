#!/usr/bin/env bash
set -euo pipefail
root="$PWD"
out="$root/test"
project="$root/clients/apple/Park.xcodeproj"
if [ -z "${DEVELOPER_DIR:-}" ]; then
  for candidate in /Applications/Xcode_26*.app/Contents/Developer; do
    if [ -d "$candidate" ]; then DEVELOPER_DIR="$candidate"; fi
  done
  export DEVELOPER_DIR
fi
echo "DEVELOPER_DIR=${DEVELOPER_DIR:-default}"
version=$(node tools/platform_build.mjs metadata)
name=$(sed -n 's/^version=//p' <<< "$version")
number=$(sed -n 's/^build_number=//p' <<< "$version")
prefix="HentaiPark-$name-$number"
derived="$out/apple-derived"
mkdir -p "$out/distribution" "$out/apple-payload/Payload"

build_app() {
  local platform=$1
  shift
  xcodebuild -project "$project" -scheme HentaiPark -configuration Release \
    -destination "generic/platform=$platform" -derivedDataPath "$derived" "$@" build
}

build_app iOS CODE_SIGNING_ALLOWED=NO
ios="$derived/Build/Products/Release-iphoneos/HentaiPark.app"
lipo "$ios/HentaiPark" -verify_arch arm64
test "$(/usr/libexec/PlistBuddy -c 'Print CFBundleIdentifier' "$ios/Info.plist")" = 'com.hentaipark.hentaiPark'
test "$(/usr/libexec/PlistBuddy -c 'Print CFBundleShortVersionString' "$ios/Info.plist")" = "$name"
test "$(/usr/libexec/PlistBuddy -c 'Print CFBundleVersion' "$ios/Info.plist")" = "$number"
test "$(/usr/libexec/PlistBuddy -c 'Print UIDeviceFamily:0' "$ios/Info.plist")" -eq 1
test "$(/usr/libexec/PlistBuddy -c 'Print UIDeviceFamily:1' "$ios/Info.plist")" -eq 2
ditto "$ios" "$out/apple-payload/Payload/HentaiPark.app"
ditto -c -k --keepParent "$out/apple-payload/Payload" "$out/distribution/$prefix-ios-arm64-unsigned.ipa"

# Personal iOS-only build: the macOS universal build is not part of this fork's
# deliverable. Upstream builds both targets; skipping macOS keeps the CI run
# comfortably inside the workflow timeout.
(
  cd "$out/distribution"
  for package in *.ipa; do
    shasum -a 256 "$package" > "$package.sha256"
  done
)
