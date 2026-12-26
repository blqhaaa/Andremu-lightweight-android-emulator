#!/usr/bin/env bash
# Run in a separate, initially empty AOSP checkout on Linux. See docs/setup.md.
set -eo pipefail
tag=android-14.0.0_r43
profile=${1:-lowram}
case "$profile" in
  lowram|stock) target=sdk_phone64_x86_64 ;;
  slim) target=sdk_slim_x86_64 ;;
  *) echo "Use lowram, stock or slim" >&2; exit 2 ;;
esac
jobs=${JOBS:-8}
[[ "$jobs" =~ ^[1-9][0-9]*$ ]] || exit 2
[[ "$(uname -sm)" == "Linux x86_64" ]] || { echo "Requires Linux x86_64" >&2; exit 1; }
command -v repo >/dev/null
if [[ ! -e .andremu-build-tag ]]; then
    [[ -z "$(ls -A)" ]] || { echo "Start in an empty build directory." >&2; exit 1; }
    printf '%s\n' "$tag" > .andremu-build-tag
fi
[[ "$(cat .andremu-build-tag)" == "$tag" ]] || exit 1
repo init -u https://android.googlesource.com/platform/manifest -b "$tag" --depth=1
repo sync -c -j"$jobs" --fail-fast
repo manifest -r -o "manifest-$profile.xml"

product=device/generic/goldfish/64bitonly/product/$target.mk
test -f "$product"
if [[ "$profile" == lowram ]]; then
    # Inherit Android's own LMK, ART and framework defaults. Keep the emulator kernel and vendor HALs.
    test -f build/make/target/product/go_defaults.mk
    backup="$PWD/.andremu-original.mk"
    [[ ! -e "$backup" ]] || { echo "Inspect backup from interrupted run: $backup" >&2; exit 1; }
    cp -- "$product" "$backup"
    product="$PWD/$product"
    trap 'mv -- "$backup" "$product"' EXIT
    printf '\n%s\n' '$(call inherit-product, build/make/target/product/go_defaults.mk)' >> "$product"
fi
export OUT_DIR=out-$profile
source build/envsetup.sh
lunch "$target-userdebug" || lunch "$target-trunk_staging-userdebug"
m -j"$jobs"
m -j"$jobs" emu_img_zip
find "$OUT_DIR" -type f -name '*system-images*.zip' -exec sha256sum {} + > "images-$profile.sha256"
test -s "images-$profile.sha256" || { echo "No system image archive found. Inspect build outputs." >&2; exit 1; }
cat "images-$profile.sha256"
