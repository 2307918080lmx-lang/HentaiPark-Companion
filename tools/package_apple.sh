#!/usr/bin/env bash
set -euo pipefail
root="$PWD"
out="$root/test"
project="$root/clients/apple/Park.xcodeproj"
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

build_app macOS ARCHS='arm64 x86_64' ONLY_ACTIVE_ARCH=NO CODE_SIGN_IDENTITY=- CODE_SIGN_STYLE=Manual DEVELOPMENT_TEAM=
mac="$derived/Build/Products/Release/HentaiPark.app"
lipo "$mac/Contents/MacOS/HentaiPark" -verify_arch arm64 x86_64
codesign --verify --deep --strict "$mac"
test "$(/usr/libexec/PlistBuddy -c 'Print CFBundleShortVersionString' "$mac/Contents/Info.plist")" = "$name"
test "$(/usr/libexec/PlistBuddy -c 'Print CFBundleVersion' "$mac/Contents/Info.plist")" = "$number"
ditto -c -k --keepParent "$mac" "$out/distribution/$prefix-macos-universal-adhoc.zip"
(
  cd "$out/distribution"
  for package in *.ipa *.zip; do
    shasum -a 256 "$package" > "$package.sha256"
  done
)
